using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Foundation.Metadata;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.System.WinRT.Direct3D11;
using Windows.Win32.System.WinRT.Graphics.Capture;
using WinRT;

namespace BelayConnect.Desktop;

/// <summary>
/// What Windows itself already has of single windows, so the clinic's program need not paint itself again for every picture.
/// Only a window somebody is being shown is captured, and only until five seconds after the last picture. Where Windows would
/// draw a coloured frame around the window for it (before Windows 11), or has no picture, the caller asks the program instead.
/// </summary>
internal sealed class WindowCapture : IDisposable
{
    private const long Linger = 5_000;

    private sealed class Watch(nint window, Direct3D11CaptureFramePool pool, GraphicsCaptureSession session, global::Windows.Graphics.SizeInt32 size) : IDisposable
    {
        public nint Window => window;
        public Lock Gate { get; } = new();
        public global::Windows.Graphics.SizeInt32 Size { get; set; } = size;
        public Direct3D11CaptureFrame? Latest { get; private set; }
        public long At { get; private set; }
        public long Version { get; private set; }
        private bool _over;

        public void Arrived()
        {
            lock (Gate)
            {
                while (!_over && pool.TryGetNextFrame() is { } frame)
                {
                    Latest?.Dispose();
                    (Latest, At, Version) = (frame, Environment.TickCount64, Version + 1);
                }
            }
        }

        /// <summary>The window has another size: the next picture comes in it.</summary>
        public void Resize(IDirect3DDevice device, global::Windows.Graphics.SizeInt32 size)
        {
            Latest?.Dispose();
            Latest = null;
            Size = size;
            pool.Recreate(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
        }

        public void Dispose()
        {
            lock (Gate)
            {
                _over = true;
                Latest?.Dispose();
                Latest = null;
            }
            session.Dispose();
            pool.Dispose();
        }
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<nint, Watch> _watches = [];
    private readonly HashSet<nint> _refused = [];
    private readonly Timer _idle;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDirect3DDevice? _shared;
    private long _used;
    private bool _off = !Able();

    public WindowCapture() => _idle = new Timer(_ => Idle(), null, Timeout.Infinite, Timeout.Infinite);

    private static bool Able() =>
        GraphicsCaptureSession.IsSupported() && ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired");

    /// <summary>Captures these windows from now on and no others.</summary>
    public void Only(IReadOnlyCollection<nint> windows)
    {
        lock (_gate)
        {
            if (_off) return;
            _used = Environment.TickCount64;
            _idle.Change(Linger, Timeout.Infinite);
            foreach (var gone in _watches.Keys.Except(windows).ToList())
            {
                _watches.Remove(gone, out var watch);
                watch!.Dispose();
            }
            _refused.IntersectWith(windows);
            foreach (var window in windows.Where(window => !_watches.ContainsKey(window) && !_refused.Contains(window)))
            {
                try
                {
                    _watches[window] = Start(window);
                }
                catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
                {
                    _refused.Add(window); // The program is asked for this one.
                }
            }
        }
    }

    /// <summary>Changes with every new picture of the window; null while Windows has none, or none newer than five seconds.</summary>
    public long? Version(nint window)
    {
        lock (_gate)
        {
            if (!_watches.TryGetValue(window, out var watch)) return null;
            // With the screen off Windows may stop composing. An old picture must not stand for what the window shows now.
            lock (watch.Gate) return watch.Latest is not null && Environment.TickCount64 - watch.At < Linger ? watch.Version : null;
        }
    }

    /// <summary>Draws Windows' latest picture of the window at its place. False when it has none that fits.</summary>
    public unsafe bool Draw(nint window, Graphics canvas, Rectangle place)
    {
        lock (_gate)
        {
            if (!_watches.TryGetValue(window, out var watch)) return false;
            lock (watch.Gate)
            {
                if (watch.Latest is not { } frame) return false;
                var size = frame.ContentSize;
                if (size.Width != watch.Size.Width || size.Height != watch.Size.Height)
                {
                    watch.Resize(_shared!, size);
                    return false;
                }
                try
                {
                    Copy(frame, size, canvas, place);
                    return true;
                }
                catch (COMException)
                {
                    Forget(); // The graphics card was reset or removed. The next picture starts over.
                    return false;
                }
            }
        }
    }

    private unsafe void Copy(Direct3D11CaptureFrame frame, global::Windows.Graphics.SizeInt32 size, Graphics canvas, Rectangle place)
    {
        void* raw;
        var kind = typeof(ID3D11Texture2D).GUID;
        frame.Surface.As<IDirect3DDxgiInterfaceAccess>().GetInterface(&kind, out raw);
        var texture = (ID3D11Texture2D)Marshal.GetObjectForIUnknown((nint)raw);
        Marshal.Release((nint)raw);
        ID3D11Texture2D? readable = null;
        try
        {
            texture.GetDesc(out var described);
            described.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
            described.BindFlags = 0;
            described.MiscFlags = 0;
            described.CPUAccessFlags = D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
            _device!.CreateTexture2D(described, null, out readable);
            _context!.CopyResource(readable, texture);
            D3D11_MAPPED_SUBRESOURCE mapped;
            _context.Map(readable, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped);
            try
            {
                using var picture = new Bitmap(size.Width, size.Height, (int)mapped.RowPitch, PixelFormat.Format32bppRgb, (nint)mapped.pData);
                canvas.DrawImage(picture, place);
            }
            finally
            {
                _context.Unmap(readable, 0);
            }
        }
        finally
        {
            if (readable is not null) Marshal.ReleaseComObject(readable);
            Marshal.ReleaseComObject(texture);
        }
    }

    private unsafe Watch Start(nint window)
    {
        if (_device is null) Open();
        var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem").AsInterface<IGraphicsCaptureItemInterop>();
        var kind = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        void* raw;
        factory.CreateForWindow((HWND)window, &kind, out raw);
        var item = GraphicsCaptureItem.FromAbi((nint)raw);
        Marshal.Release((nint)raw);
        var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_shared, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
        var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        session.IsBorderRequired = false;
        var watch = new Watch(window, pool, session, item.Size);
        pool.FrameArrived += (_, _) => watch.Arrived();
        session.StartCapture();
        return watch;
    }

    private unsafe void Open()
    {
        // Without a usable graphics card, Windows' own software renderer does the same.
        foreach (var kind in new[] { D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP })
        {
            var made = PInvoke.D3D11CreateDevice(
                null, kind, HMODULE.Null, D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0, 7, out _device, null, out _context);
            if (made.Succeeded) break;
            if (kind == D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP) made.ThrowOnFailure();
        }
        ((ID3D11Multithread)_context!).SetMultithreadProtected(true);
        PInvoke.CreateDirect3D11DeviceFromDXGIDevice((IDXGIDevice)_device!, out var shared).ThrowOnFailure();
        var pointer = Marshal.GetIUnknownForObject(shared);
        try
        {
            _shared = MarshalInterface<IDirect3DDevice>.FromAbi(pointer);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    private void Idle()
    {
        lock (_gate)
        {
            if (Environment.TickCount64 - _used >= Linger - 100) Forget();
        }
    }

    private void Forget()
    {
        foreach (var watch in _watches.Values) watch.Dispose();
        _watches.Clear();
        _refused.Clear();
        _shared?.Dispose();
        if (_context is not null) Marshal.ReleaseComObject(_context);
        if (_device is not null) Marshal.ReleaseComObject(_device);
        (_shared, _context, _device) = (null, null, null);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _off = true;
            Forget();
        }
        _idle.Dispose();
    }
}
