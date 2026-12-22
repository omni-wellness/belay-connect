using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace BelayConnect.Protocol;

public static class Digests
{
    /// <summary>Each field is written with its length first, so no two different actions share a digest input.</summary>
    private static byte[] Hash(string domain, params ReadOnlySpan<string?> fields)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes(domain));
        Span<byte> size = stackalloc byte[4];
        foreach (var field in fields)
        {
            // An absent field and an empty one are different things.
            var bytes = field is null ? [] : Encoding.UTF8.GetBytes(field);
            BinaryPrimitives.WriteUInt32BigEndian(size, field is null ? uint.MaxValue : (uint)bytes.Length);
            hash.AppendData(size);
            hash.AppendData(bytes);
        }
        return hash.GetHashAndReset();
    }

    /// <summary>What an approval is of: this action, on this endpoint, in this run, for this patient, with this readback.</summary>
    public static string Action(string endpointId, string runRef, ActTerms act) => Convert.ToHexStringLower(Hash(
        "belay-connect/action-digest/v1\0", endpointId, runRef, act.AppId, act.Control.Role, act.Control.Name, act.Control.Within,
        act.Action, act.Text, act.Patient?.PatientRef, act.Readback.Control.Role, act.Readback.Control.Name,
        act.Readback.Control.Within, act.Readback.Expect, act.Readback.Value));

    /// <summary>The six digits shown on the computer and typed by the administrator: both sides derive it from the keys.</summary>
    public static string VerificationCode(string devicePublicKey, string tunnelPublicKey, string tlsCertificate, string challenge)
    {
        var hash = Hash("belay-connect/verification-code/v1\0", devicePublicKey, tunnelPublicKey, tlsCertificate, challenge);
        return (BinaryPrimitives.ReadUInt64BigEndian(hash) % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string Receipt(SignedEnvelope receipt) =>
        Sha256Hex([.. Encoding.ASCII.GetBytes(Domains.Receipt), .. Wire.UnB64(receipt.Payload)]);
}
