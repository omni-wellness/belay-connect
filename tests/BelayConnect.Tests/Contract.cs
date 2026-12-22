using System.Text;
using System.Text.Json;
using BelayConnect.Core;
using BelayConnect.Protocol;
using Xunit;

namespace BelayConnect.Tests;

public sealed class Contract
{
    /// <summary>Signatures, digests and codes made by Belay's API code (<c>contracts/vectors.json</c>) are ours too.</summary>
    [Fact]
    public void What_Belay_signs_and_hashes_is_what_this_computer_checks()
    {
        var all = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "vectors.json"))).RootElement;
        string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;
        var key = new SigningKey(Wire.UnB64(Text(all, "seed")));
        Assert.Equal((Text(all, "public_key"), Text(all, "key_id")), (Wire.B64(key.PublicKey), key.KeyId));

        var envelope = all.GetProperty("command").Deserialize<SignedEnvelope>(Wire.Json)!;
        var command = Envelopes.Open<CommandBody>(Domains.Command, envelope, new Dictionary<string, byte[]> { [key.KeyId] = key.PublicKey });
        var digest = all.GetProperty("action_digest");
        var act = digest.GetProperty("act").Deserialize<ActTerms>(Wire.Json)!;
        Assert.Equal(act.Readback, command.Command.Act!.Readback);
        Assert.Equal(Text(digest, "digest"), Digests.Action(Text(digest, "endpoint_id"), Text(digest, "run_ref"), command.Command.Act));
        // Nothing typed and an empty text are different actions.
        Assert.Equal(Text(digest, "digest_with_empty_text"), Digests.Action("cep_1", "cls_1", act with { Text = "" }));

        var code = all.GetProperty("verification_code");
        Assert.Equal(Text(code, "code"), Digests.VerificationCode(
            Text(code, "device_key"), Text(code, "tunnel_key"), Text(code, "tls_certificate"), Text(code, "challenge")));
        var receipt = all.GetProperty("receipt_hash");
        Assert.Equal(Text(receipt, "hash"), Digests.Receipt(new SignedEnvelope("", Text(receipt, "payload"), "")));

        // The driver's configuration block, by the offsets of WireGuardNT's own header.
        var tunnel = TunnelConfiguration.From(
            new TunnelTerms("100.96.1.1", "100.96.0.1", Convert.ToBase64String(new byte[32]), "gw.test:51820", 25), new byte[32]);
        var block = WireGuardLayout.Build(tunnel, System.Net.IPAddress.Parse("203.0.113.5"));
        Assert.Equal(240, block.Length);
        Assert.Equal([2, 0, 0xCA, 0x6C, 203, 0, 113, 5], block[(80 + 76)..(80 + 84)]);
        Assert.Equal([100, 96, 0, 1], block[216..220]);
        Assert.Equal((2, 32), (block[216 + 16], block[216 + 18]));
        Assert.Throws<ProtocolException>(() => TunnelConfiguration.From(
            new TunnelTerms("8.8.8.8", "100.96.0.1", Convert.ToBase64String(new byte[32]), "gw.test:51820", 25), new byte[32]));
    }
}
