using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using BelayConnect.Core;

namespace BelayConnect.Windows;

/// <summary>
/// The tunnel, on WireGuard's own signed driver through <c>wireguard.dll</c>'s published API and nothing else. A split
/// tunnel in the narrowest sense: one address here, one route to the gateway's address, no DNS, no default route.
/// </summary>
public sealed unsafe class WireGuardTunnel(string libraryPath) : ITunnel, IDisposable
{
    private const string AdapterName = "Belay Connect";
    private static readonly Guid AdapterId = new("7c0f3a52-6e0b-4b27-9f0e-5b1e6f2c9d41");
    private readonly Lock _gate = new();
    private FileStream? _file;
    private nint _library, _adapter;
    private TunnelConfiguration? _configuration;

    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true, CharSet = CharSet.Unicode)]
    private delegate nint CreateAdapter(string name, string type, in Guid id);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void CloseAdapter(nint adapter);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GetAdapterLuid(nint adapter, out ulong luid);

    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)]
    private delegate int SetAdapterState(nint adapter, int state);

    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)]
    private delegate int SetConfiguration(nint adapter, byte* configuration, uint size);

    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)]
    private delegate int GetConfiguration(nint adapter, byte* configuration, ref uint size);

    private T Export<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

    public void Up(TunnelConfiguration configuration)
    {
        lock (_gate)
        {
            Down();
            if (_library == 0)
            {
                _file = Components.Open("wireguard", libraryPath);
                _library = NativeLibrary.Load(libraryPath);
            }
            _adapter = Export<CreateAdapter>("WireGuardCreateAdapter")(AdapterName, AdapterName, AdapterId);
            if (_adapter == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            try
            {
                Configure(configuration);
                Export<GetAdapterLuid>("WireGuardGetAdapterLUID")(_adapter, out var luid);
                Address(luid, configuration.Address);
                Route(luid, configuration.GatewayAddress);
                PacketSize(luid);
                Firewall.Apply(configuration.Address, configuration.GatewayAddress);
                if (Export<SetAdapterState>("WireGuardSetAdapterState")(_adapter, 1) == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                _configuration = configuration;
            }
            catch
            {
                Down();
                throw;
            }
        }
    }

    private void Configure(TunnelConfiguration configuration)
    {
        var endpoint = Dns.GetHostAddresses(configuration.GatewayHost, AddressFamily.InterNetwork).FirstOrDefault()
            ?? throw new SocketException((int)SocketError.HostNotFound);
        var bytes = WireGuardLayout.Build(configuration, endpoint);
        try
        {
            fixed (byte* start = bytes)
            {
                if (Export<SetConfiguration>("WireGuardSetConfiguration")(_adapter, start, (uint)bytes.Length) == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>The gateway may have moved. Looks its name up again when nothing has been heard from it for a while.</summary>
    public void Refresh()
    {
        lock (_gate)
        {
            if (_adapter != 0 && _configuration is { } configuration && !Connected) Configure(configuration);
        }
    }

    public bool Connected
    {
        get
        {
            lock (_gate)
            {
                if (_adapter == 0) return false;
                var bytes = new byte[4096];
                var size = (uint)bytes.Length;
                fixed (byte* start = bytes)
                {
                    if (Export<GetConfiguration>("WireGuardGetConfiguration")(_adapter, start, ref size) == 0)
                        return false;
                }
                var at = WireGuardLayout.LastHandshake(bytes.AsSpan(0, (int)size));
                CryptographicOperations.ZeroMemory(bytes);
                // WireGuard renews its keys every two minutes while it is in use; three without one is a dead tunnel.
                return at is { } last && DateTimeOffset.UtcNow - last < TimeSpan.FromMinutes(3);
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)]
    private delegate int DeleteDriver();

    /// <summary>
    /// For the uninstaller. WireGuard's driver is shared by every program that uses it: this takes it away only when no
    /// adapter is using it, and a program that needs it later brings its own copy again.
    /// </summary>
    public static bool RemoveDriver(string libraryPath)
    {
        using var file = Components.Open("wireguard", libraryPath);
        var library = NativeLibrary.Load(libraryPath);
        try
        {
            return Marshal.GetDelegateForFunctionPointer<DeleteDriver>(NativeLibrary.GetExport(library, "WireGuardDeleteDriver"))() != 0;
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    /// <summary>Closing the adapter removes it, and with it the address and the route.</summary>
    public void Down()
    {
        lock (_gate)
        {
            _configuration = null;
            if (_adapter == 0) return;
            Export<CloseAdapter>("WireGuardCloseAdapter")(_adapter);
            _adapter = 0;
            Firewall.Remove();
        }
    }

    // MIB_UNICASTIPADDRESS_ROW (80 bytes) and MIB_IPFORWARD_ROW2 (104 bytes), netioapi.h, 64-bit.
    private static void Address(ulong luid, IPAddress address)
    {
        var row = new byte[80];
        Native.InitializeUnicastIpAddressEntry(row);
        WireGuardLayout.SocketAddress(address, 0).CopyTo(row, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(row.AsSpan(32), luid);
        row[60] = 32;
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(64), 4); // Preferred at once: nobody else can hold it.
        Check(Native.CreateUnicastIpAddressEntry(row));
    }

    private static void Route(ulong luid, IPAddress gateway)
    {
        var row = new byte[104];
        Native.InitializeIpForwardEntry(row);
        BinaryPrimitives.WriteUInt64LittleEndian(row, luid);
        WireGuardLayout.SocketAddress(gateway, 0).CopyTo(row, 12);
        row[40] = 32;
        BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(44), 2); // Next hop 0.0.0.0: on this link.
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(84), 0);
        Check(Native.CreateIpForwardEntry2(row));
    }

    /// <summary>
    /// MIB_IPINTERFACE_ROW (168 bytes). Without this Windows offers the adapter packets of two gigabytes, and the driver's
    /// larger-than-the-road datagrams are split or lost on the way. 1420 leaves room for WireGuard's own header.
    /// </summary>
    private static void PacketSize(ulong luid)
    {
        var row = new byte[168];
        Native.InitializeIpInterfaceEntry(row);
        BinaryPrimitives.WriteUInt16LittleEndian(row, 2);
        BinaryPrimitives.WriteUInt64LittleEndian(row.AsSpan(8), luid);
        Check(Native.GetIpInterfaceEntry(row));
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(144), 0); // SitePrefixLength must be zero for IPv4.
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(152), 1420);
        Check(Native.SetIpInterfaceEntry(row));
    }

    private static void Check(int error)
    {
        const int alreadyThere = 5010;
        if (error is not 0 and not alreadyThere) throw new Win32Exception(error);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            Down();
            if (_library != 0) NativeLibrary.Free(_library);
            _library = 0;
            _file?.Dispose();
        }
    }
}
