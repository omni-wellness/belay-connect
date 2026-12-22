using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math.EC.Rfc8032;

namespace BelayConnect.Protocol;

/// <summary>A refusal with a closed code. Codes are safe to log, send and show; they never carry a value.</summary>
public sealed class ProtocolException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>What a signature is for. A signature made for one purpose never verifies for another.</summary>
public static class Domains
{
    public const string Command = "belay-connect/command/v1\0";
    public const string Approval = "belay-connect/approval/v1\0";
    public const string Person = "belay-connect/person/v1\0";
    public const string Desired = "belay-connect/desired/v1\0";
    public const string Enrollment = "belay-connect/enrollment/v1\0";
    public const string DeviceRequest = "belay-connect/device-request/v1\0";
    public const string Result = "belay-connect/result/v1\0";
    public const string Receipt = "belay-connect/receipt/v1\0";
    public const string Update = "belay-connect/update/v1\0";
}

/// <summary>The exact bytes that were signed travel as <c>payload</c>; nothing is re-encoded to verify.</summary>
public sealed record SignedEnvelope(string KeyId, string Payload, string Signature);

public static class Wire
{
    /// <summary>Unknown, duplicate and missing members, and nulls where none belong, are refused. A null is written out.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        MaxDepth = 32,
    };

    public static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);

    public static T Decode<T>(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new ProtocolException("malformed");
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
        {
            throw new ProtocolException("malformed");
        }
    }

    public static string B64(ReadOnlySpan<byte> bytes) => Base64Url.EncodeToString(bytes);

    public static byte[] UnB64(string text)
    {
        try
        {
            var raw = Base64Url.DecodeFromChars(text);
            // One spelling per value: padding and stray low bits are refused.
            return B64(raw) == text ? raw : throw new ProtocolException("malformed");
        }
        catch (FormatException)
        {
            throw new ProtocolException("malformed");
        }
    }
}

/// <summary>An Ed25519 key pair. Holds the private seed; callers persist it only through an <c>ISecretStore</c>.</summary>
public sealed class SigningKey
{
    private readonly Ed25519PrivateKeyParameters _private;

    public SigningKey(byte[] seed)
    {
        if (seed.Length != 32) throw new ProtocolException("key_invalid");
        _private = new Ed25519PrivateKeyParameters(seed);
        PublicKey = _private.GeneratePublicKey().GetEncoded();
        KeyId = KeyIds.For(PublicKey);
    }

    public byte[] PublicKey { get; }
    public string KeyId { get; }

    public SignedEnvelope Sign<T>(string domain, T body) => SignBytes(domain, Wire.Encode(body));

    public SignedEnvelope SignBytes(string domain, byte[] payload)
    {
        var message = Envelopes.Message(domain, payload);
        var signature = new byte[Ed25519.SignatureSize];
        _private.Sign(Ed25519.Algorithm.Ed25519, null, message, 0, message.Length, signature, 0);
        return new SignedEnvelope(KeyId, Wire.B64(payload), Wire.B64(signature));
    }
}

public static class KeyIds
{
    public static string For(byte[] publicKey) =>
        "k1-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(publicKey))[..32];
}

public static class Envelopes
{
    public const int MaxPayload = 1024 * 1024;

    internal static byte[] Message(string domain, byte[] payload)
    {
        if (!domain.EndsWith('\0')) throw new ProtocolException("domain_invalid");
        return [.. Encoding.ASCII.GetBytes(domain), .. payload];
    }

    /// <summary>The signed bytes, or a refusal. <paramref name="keys"/> is the closed set of keys trusted here.</summary>
    public static byte[] Open(string domain, SignedEnvelope envelope, IReadOnlyDictionary<string, byte[]> keys)
    {
        if (!keys.TryGetValue(envelope.KeyId, out var publicKey)) throw new ProtocolException("key_unknown");
        if (envelope.Payload.Length > MaxPayload * 4 / 3 + 4) throw new ProtocolException("too_large");
        var payload = Wire.UnB64(envelope.Payload);
        var signature = Wire.UnB64(envelope.Signature);
        if (signature.Length != Ed25519.SignatureSize || publicKey.Length != Ed25519.PublicKeySize)
            throw new ProtocolException("signature_invalid");
        var message = Message(domain, payload);
        if (!Ed25519.Verify(signature, 0, publicKey, 0, message, 0, message.Length))
            throw new ProtocolException("signature_invalid");
        return payload;
    }

    public static T Open<T>(string domain, SignedEnvelope envelope, IReadOnlyDictionary<string, byte[]> keys) =>
        Wire.Decode<T>(Open(domain, envelope, keys));
}
