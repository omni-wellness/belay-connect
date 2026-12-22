using System.Security.Cryptography;
using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>
/// Whether an offered update may be installed. Signed by the release key built into this app, newer than anything this
/// computer has ever accepted, not expired, and the exact file that was signed for. A person still has to say yes.
/// </summary>
public sealed class UpdateVerifier(ISecretStore store, IReadOnlyDictionary<string, byte[]> releaseKeys, Version running)
{
    private const string HighWater = "update-sequence";

    public UpdateManifest Check(SignedEnvelope envelope, long nowMs)
    {
        var manifest = Envelopes.Open<UpdateManifest>(Domains.Update, envelope, releaseKeys);
        if (manifest.V != 1) throw new ProtocolException("version_unsupported");
        if (manifest.ExpiresAt <= nowMs) throw new ProtocolException("update_expired");
        if (!Version.TryParse(manifest.Version, out var offered) || offered <= running || manifest.Sequence <= Accepted())
            throw new ProtocolException("update_not_newer");
        if (!Uri.TryCreate(manifest.MsiUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps
            || manifest.MsiSize is < 1 or > 1L << 30)
            throw new ProtocolException("malformed");
        return manifest;
    }

    /// <summary>Checks the file and then remembers its sequence, so an older signed update can never be offered again.</summary>
    public async Task AcceptAsync(UpdateManifest manifest, Stream file, CancellationToken ct)
    {
        if (file.Length != manifest.MsiSize) throw new ProtocolException("update_file_mismatch");
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
        if (!CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(hash), System.Text.Encoding.ASCII.GetBytes(manifest.MsiSha256)))
            throw new ProtocolException("update_file_mismatch");
        if (manifest.Sequence <= Accepted()) throw new ProtocolException("update_not_newer");
        store.Write(HighWater, BitConverter.GetBytes(manifest.Sequence));
    }

    private long Accepted() => store.Read(HighWater) is { } bytes ? BitConverter.ToInt64(bytes) : 0;
}
