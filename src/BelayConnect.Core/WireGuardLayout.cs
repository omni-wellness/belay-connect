using System.Buffers.Binary;
using System.Net;

namespace BelayConnect.Core;

/// <summary>
/// The byte layout of <c>WIREGUARD_INTERFACE</c>, one <c>WIREGUARD_PEER</c> and one <c>WIREGUARD_ALLOWED_IP</c>, from the
/// MIT-licensed <c>wireguard.h</c> of WireGuardNT 1.1. Kept apart from the driver so it is checked without one.
/// </summary>
public static class WireGuardLayout
{
    public const int InterfaceSize = 80, PeerSize = 136, AllowedIpSize = 24;
    private const int HasPrivateKey = 2, ReplacePeers = 8;
    private const int PeerHasPublicKey = 1, PeerHasKeepalive = 4, PeerHasEndpoint = 8, PeerReplaceAllowedIps = 32;

    /// <summary>One peer, allowed exactly one address: the driver itself then drops anything else that arrives.</summary>
    public static byte[] Build(TunnelConfiguration tunnel, IPAddress endpoint)
    {
        var bytes = new byte[InterfaceSize + PeerSize + AllowedIpSize];
        var header = bytes.AsSpan(0, InterfaceSize);
        BinaryPrimitives.WriteInt32LittleEndian(header, HasPrivateKey | ReplacePeers);
        tunnel.PrivateKey.CopyTo(header[6..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[72..], 1);

        var peer = bytes.AsSpan(InterfaceSize, PeerSize);
        BinaryPrimitives.WriteInt32LittleEndian(peer, PeerHasPublicKey | PeerHasKeepalive | PeerHasEndpoint | PeerReplaceAllowedIps);
        tunnel.GatewayPublicKey.CopyTo(peer[8..]);
        BinaryPrimitives.WriteUInt16LittleEndian(peer[72..], (ushort)tunnel.KeepaliveSeconds);
        SocketAddress(endpoint, tunnel.GatewayPort).CopyTo(peer[76..]);
        BinaryPrimitives.WriteInt32LittleEndian(peer[128..], 1);

        var allowed = bytes.AsSpan(InterfaceSize + PeerSize, AllowedIpSize);
        tunnel.GatewayAddress.GetAddressBytes().CopyTo(allowed);
        BinaryPrimitives.WriteUInt16LittleEndian(allowed[16..], 2);
        allowed[18] = 32;
        return bytes;
    }

    /// <summary>A <c>SOCKADDR_INET</c> holding an IPv4 address.</summary>
    public static byte[] SocketAddress(IPAddress address, int port)
    {
        var bytes = new byte[28];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, 2);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)port);
        address.GetAddressBytes().CopyTo(bytes, 4);
        return bytes;
    }

    public static DateTimeOffset? LastHandshake(ReadOnlySpan<byte> configuration) =>
        configuration.Length >= InterfaceSize + PeerSize
        && BinaryPrimitives.ReadInt64LittleEndian(configuration[(InterfaceSize + 120)..]) is var ticks and > 0
            ? DateTimeOffset.FromFileTime(ticks)
            : null;
}
