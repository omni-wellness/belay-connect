using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BelayConnect.Protocol;
using Org.BouncyCastle.Math.EC.Rfc7748;

namespace BelayConnect.Core;

/// <summary>Everything secret about this device, made here and never sent: its signing seed, tunnel key and TLS key.</summary>
public sealed record DeviceSecrets(byte[] SigningSeed, byte[] TunnelPrivateKey, byte[] TlsPkcs8, byte[] TlsCertificate)
{
    public static DeviceSecrets Create()
    {
        var tunnel = RandomNumberGenerator.GetBytes(X25519.ScalarSize);
        X25519.ClampPrivateKey(tunnel);
        using var tls = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        // Belay pins this exact certificate, so its name and dates carry no trust.
        var request = new CertificateRequest("CN=belay-connect-endpoint", tls, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], true));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("endpoint.belay-connect.internal");
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        return new DeviceSecrets(RandomNumberGenerator.GetBytes(32), tunnel, tls.ExportPkcs8PrivateKey(), certificate.RawData);
    }

    public SigningKey Signing() => new(SigningSeed);

    public string TunnelPublicKey()
    {
        var publicKey = new byte[X25519.PointSize];
        X25519.GeneratePublicKey(TunnelPrivateKey, 0, publicKey, 0);
        return Convert.ToBase64String(publicKey);
    }

    public string TlsCertificateText() => Wire.B64(TlsCertificate);

    public X509Certificate2 Tls()
    {
        using var certificate = X509CertificateLoader.LoadCertificate(TlsCertificate);
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(TlsPkcs8, out _);
        using var both = certificate.CopyWithPrivateKey(key);
        // SChannel cannot serve a key that was only ever in memory; this import gives it a key container of its own.
        return X509CertificateLoader.LoadPkcs12(both.Export(X509ContentType.Pkcs12), null);
    }
}

/// <summary>What the tunnel is made from. One peer, one route: the gateway's own address and nothing else.</summary>
public sealed record TunnelConfiguration(
    byte[] PrivateKey, IPAddress Address, IPAddress GatewayAddress, byte[] GatewayPublicKey, string GatewayHost, int GatewayPort,
    int KeepaliveSeconds)
{
    public static TunnelConfiguration From(TunnelTerms terms, byte[] privateKey)
    {
        var separator = terms.GatewayEndpoint.LastIndexOf(':');
        if (!Private(terms.Address, out var address) || !Private(terms.GatewayAddress, out var gateway) || address.Equals(gateway)
            || separator < 1 || !ushort.TryParse(terms.GatewayEndpoint[(separator + 1)..], out var port) || port == 0
            || Uri.CheckHostName(terms.GatewayEndpoint[..separator]) is not (UriHostNameType.Dns or UriHostNameType.IPv4)
            || terms.KeepaliveSeconds is < 10 or > 120)
            throw new ProtocolException("tunnel_terms_invalid");
        var key = Convert.FromBase64String(terms.GatewayPublicKey);
        if (key.Length != 32) throw new ProtocolException("tunnel_terms_invalid");
        return new TunnelConfiguration(privateKey, address, gateway, key, terms.GatewayEndpoint[..separator], port, terms.KeepaliveSeconds);
    }

    /// <summary>Only a private or carrier-grade address: a bad answer must not take over a route to a public one.</summary>
    private static bool Private(string text, out IPAddress address)
    {
        if (!IPAddress.TryParse(text, out address!) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || address.ToString() != text) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and < 32) || (bytes[0] == 100 && bytes[1] is >= 64 and < 128);
    }
}
