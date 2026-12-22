using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using BelayConnect.Core;
using BelayConnect.Protocol;
using BelayConnect.Windows;

namespace BelayConnect.Desktop;

/// <summary>
/// What a signed-in person of the clinic sees and does from Belay. Each window of the allowed program is pictured by itself, so nothing else on the screen can be in it, whatever overlaps. Input goes only where that same program is, and
/// never into a sign-in field. This is the only code here that can press a key or a mouse button, and nothing a model
/// sends reaches it: the service passes on only what a person's own grant came with.
/// </summary>
public sealed partial class LiveView(IProcessInspector processes, Presence presence) : ILiveView
{
    private const int MostWidth = 1366;
    private sealed record Shot(string Id, int ProcessId, long Started, int Left, int Top, int Width, int Height, long At);

    private static readonly Dictionary<string, ushort> Keys = new()
    {
        ["Enter"] = 0x0D, ["Tab"] = 0x09, ["Escape"] = 0x1B, ["Backspace"] = 0x08, ["Delete"] = 0x2E, ["ArrowLeft"] = 0x25, ["ArrowUp"] = 0x26,
        ["ArrowRight"] = 0x27, ["ArrowDown"] = 0x28, ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Space"] = 0x20,
    };

    private readonly Lock _gate = new();
    private readonly List<Shot> _shots = [];
    private readonly WindowCapture _capture = new();
    private (string Of, byte[] Jpeg, int Width, int Height)? _last;
    private long _next;

    [LibraryImport("user32.dll")] private static partial int PrintWindow(nint window, nint canvas, uint flags);
    [LibraryImport("dwmapi.dll")] private static partial int DwmGetWindowAttribute(nint window, int attribute, out Edges value, int size);
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetClassName(nint window, [Out] char[] name, int most);
    [LibraryImport("user32.dll")] private static partial uint GetDpiForWindow(nint window);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromWindow(nint window, uint nearest);
    [LibraryImport("shcore.dll")] private static partial int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);
    [LibraryImport("user32.dll")] private static partial nint WindowFromPoint(Spot point);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint window, out int process);
    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll", SetLastError = true)] private static partial uint SendInput(uint count, [In] Event[] events, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Spot
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Edges
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Event
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(16)] public int Data;
        [FieldOffset(20)] public uint MouseFlags;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint KeyFlags;
    }

    /// <summary>
    /// The program's windows, back in the order they are in, without any whose title somebody has blocked. The shadow of a menu
    /// is a window too, with nothing in it but black.
    /// </summary>
    private static List<TopWindow> Of(int process, long started, EndpointPolicy policy) => TopWindows.All().FindAll(window =>
        window.ProcessId == process && window.Started == started && !Blocks.HasWords(policy, TopWindows.Title(window.Handle)) && !IsShadow(window.Handle));

    private static bool IsShadow(nint window)
    {
        var name = new char[64];
        return new string(name, 0, Math.Max(0, GetClassName(window, name, name.Length))) == "SysShadow";
    }

    private bool Allowed(int process, EndpointPolicy policy) =>
        processes.Identify(process) is { PublisherThumbprint: { } publisher, Elevated: false } identity
        && !Sensitivity.NeverControlled(identity.ExecutableName) && !Blocks.HasProgram(policy, identity.ExecutableName)
        && policy.Apps.Any(app => string.Equals(app.ExecutableName, identity.ExecutableName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(app.PublisherThumbprint, publisher, StringComparison.OrdinalIgnoreCase));

    public FrameView Picture(EndpointPolicy policy)
    {
        var front = TopWindows.All().Find(window => Allowed(window.ProcessId, policy) && !Blocks.HasWords(policy, TopWindows.Title(window.Handle))) ?? throw new ProtocolException("window_gone");
        // The program's dialogs, menus and lists are windows of their own: all of them, at their places, back to front.
        var windows = Of(front.ProcessId, front.Started, policy);
        if (windows.Count == 0) throw new ProtocolException("window_gone");
        var (left, top) = (windows.Min(item => item.Left), windows.Min(item => item.Top));
        var (width, height) = (windows.Max(item => item.Right) - left, windows.Max(item => item.Bottom) - top);
        if (width is < 1 or > 16000 || height is < 1 or > 16000) throw new ProtocolException("window_too_large");
        _capture.Only([.. windows.Select(window => window.Handle)]);
        // Nothing has changed since the last picture: it is the picture. Any window Windows has none of is drawn afresh.
        var versions = windows.ConvertAll(window => _capture.Version(window.Handle));
        var of = versions.Contains(null) ? null : string.Join(';', windows.Zip(versions, (window, version) => $"{window}/{version}"));
        if (of is null || _last is not { } last || last.Of != of) last = Drawn(windows, versions, of ?? "", left, top, width, height);
        // A title can change while its window is being drawn. What it says now decides.
        if (windows.Exists(window => Blocks.HasWords(policy, TopWindows.Title(window.Handle)))) throw new ProtocolException("window_gone");
        _last = last;
        lock (_gate)
        {
            var id = $"f{++_next}";
            _shots.Add(new Shot(id, front.ProcessId, front.Started, left, top, width, height, Environment.TickCount64));
            if (_shots.Count > 12) _shots.RemoveAt(0);
            return new FrameView(id, Wire.B64(last.Jpeg), last.Width, last.Height, "");
        }
    }

    private (string Of, byte[] Jpeg, int Width, int Height) Drawn(
        List<TopWindow> windows, List<long?> versions, string of, int left, int top, int width, int height)
    {
        using var whole = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var canvas = Graphics.FromImage(whole))
        {
            canvas.Clear(Color.FromArgb(0xE6, 0xEA, 0xE9));
            for (var i = windows.Count - 1; i >= 0; i--)
            {
                var place = new Rectangle(windows[i].Left - left, windows[i].Top - top, windows[i].Right - windows[i].Left, windows[i].Bottom - windows[i].Top);
                if (versions[i] is null || !_capture.Draw(windows[i].Handle, canvas, Seen(windows[i], left, top) ?? place)) Paint(windows[i].Handle, canvas, place);
            }
        }
        var scale = Math.Min(1.0, (double)MostWidth / width);
        using var small = new Bitmap(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)), PixelFormat.Format24bppRgb);
        using (var canvas = Graphics.FromImage(small))
        {
            canvas.InterpolationMode = InterpolationMode.HighQualityBilinear;
            canvas.DrawImage(whole, 0, 0, small.Width, small.Height);
        }
        using var jpeg = new MemoryStream();
        using (var quality = new EncoderParameters(1) { Param = [new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 72L)] })
            small.Save(jpeg, ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid), quality);
        return (of, jpeg.ToArray(), small.Width, small.Height);
    }

    /// <summary>Where the window can be seen to be. Windows pictures it without the invisible edge it is resized by.</summary>
    private static Rectangle? Seen(TopWindow window, int left, int top)
    {
        const int extendedFrame = 9;
        return DwmGetWindowAttribute(window.Handle, extendedFrame, out var edges, Marshal.SizeOf<Edges>()) == 0 && edges.Right > edges.Left && edges.Bottom > edges.Top
            ? Rectangle.FromLTRB(edges.Left - left, edges.Top - top, edges.Right - left, edges.Bottom - top)
            : null;
    }

    /// <summary>The program paints itself once more, into the picture.</summary>
    private static void Paint(nint window, Graphics canvas, Rectangle place)
    {
        // A program that knows nothing of display scaling draws itself small and Windows enlarges it. It is drawn small
        // here too, and enlarged to the place it really takes, so a click on the picture lands where it was meant.
        var share = Share(window);
        using var one = new Bitmap(
            Math.Max(1, (int)Math.Round(place.Width * share)), Math.Max(1, (int)Math.Round(place.Height * share)), PixelFormat.Format24bppRgb);
        using (var own = Graphics.FromImage(one))
        {
            var target = own.GetHdc();
            const uint fullContent = 2;
            var drawn = PrintWindow(window, target, fullContent);
            own.ReleaseHdc(target);
            if (drawn == 0) return;
        }
        canvas.DrawImage(one, place);
    }

    private static double Share(nint window)
    {
        const uint nearest = 2;
        return GetDpiForMonitor(MonitorFromWindow(window, nearest), 0, out var screen, out _) == 0 && screen > 0 && GetDpiForWindow(window) is > 0 and var own
            ? Math.Clamp((double)own / screen, 0.2, 1.0)
            : 1.0;
    }

    public void Input(InputTerms input, EndpointPolicy policy)
    {
        Shot shot;
        lock (_gate) shot = _shots.Find(item => item.Id == input.Frame) ?? throw new ProtocolException("picture_old");
        // What the person saw must be about what is there: an old picture or a moved window is asked for again.
        var now = Of(shot.ProcessId, shot.Started, policy);
        if (Environment.TickCount64 - shot.At > 5_000 || now.Count == 0 || now.Min(item => item.Left) != shot.Left || now.Min(item => item.Top) != shot.Top)
            throw new ProtocolException("picture_old");
        if (!Allowed(shot.ProcessId, policy)) throw new ProtocolException("app_not_allowed");
        var events = input.Type switch
        {
            "click" => Click(At(input, shot, policy), 0x0002, 0x0004, 1),
            "double" => Click(At(input, shot, policy), 0x0002, 0x0004, 2),
            "right" => Click(At(input, shot, policy), 0x0008, 0x0010, 1),
            "scroll" => [Move(At(input, shot, policy)), new Event { MouseFlags = 0x0800, Data = Math.Clamp(input.Amount, -10, 10) * 120 }],
            "text" => Typed(input.Text, shot, policy),
            "key" => Pressed(input.Key, shot, policy),
            _ => throw new ProtocolException("malformed"),
        };
        uint sent = 0;
        presence.Mine(() => sent = SendInput((uint)events.Length, events, Marshal.SizeOf<Event>()));
        if (sent != events.Length) throw new ProtocolException("input_blocked");
    }

    private static Spot At(InputTerms input, Shot shot, EndpointPolicy policy)
    {
        if (input.X is not (>= 0 and <= 1) || input.Y is not (>= 0 and <= 1)) throw new ProtocolException("malformed");
        var spot = new Spot { X = shot.Left + (int)(input.X * (shot.Width - 1)), Y = shot.Top + (int)(input.Y * (shot.Height - 1)) };
        // Whatever is really in front at that place gets the click, so it must be the program itself.
        var hit = WindowFromPoint(spot);
        if (GetWindowThreadProcessId(hit, out var process) == 0 || process != shot.ProcessId || Blocks.HasWords(policy, TopWindows.Title(hit)))
            throw new ProtocolException("covered");
        return spot;
    }

    private static Event Move(Spot spot)
    {
        var (left, top, width, height) = (GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));
        const uint moveAbsoluteOverAllScreens = 0x0001 | 0x8000 | 0x4000;
        return new Event
        {
            X = (int)Math.Ceiling((spot.X - left) * 65536.0 / width), Y = (int)Math.Ceiling((spot.Y - top) * 65536.0 / height), MouseFlags = moveAbsoluteOverAllScreens,
        };
    }

    private static Event[] Click(Spot spot, uint down, uint up, int times) =>
        [Move(spot), .. Enumerable.Range(0, times).SelectMany(_ => new[] { new Event { MouseFlags = down }, new Event { MouseFlags = up } })];

    private static Event[] Typed(string? text, Shot shot, EndpointPolicy policy)
    {
        if (text is null or { Length: 0 or > 500 } || text.Any(character => char.IsControl(character))) throw new ProtocolException("malformed");
        KeyboardIsIn(shot, policy);
        const uint unicode = 0x0004, up = 0x0002;
        return [.. text.SelectMany(character => new[]
        {
            new Event { Type = 1, Scan = character, KeyFlags = unicode }, new Event { Type = 1, Scan = character, KeyFlags = unicode | up },
        })];
    }

    private static Event[] Pressed(string? key, Shot shot, EndpointPolicy policy)
    {
        // Named keys only: no Windows key, no Alt and no Ctrl, which lead out of the program.
        if (key is null || !Keys.TryGetValue(key, out var code)) throw new ProtocolException("key_not_allowed");
        KeyboardIsIn(shot, policy);
        return [new Event { Type = 1, Key = code }, new Event { Type = 1, Key = code, KeyFlags = 0x0002 }];
    }

    /// <summary>The keyboard goes where Windows says it does; that has to be the program, and not a sign-in field.</summary>
    private static void KeyboardIsIn(Shot shot, EndpointPolicy policy)
    {
        var front = TopWindows.Foreground();
        if (GetWindowThreadProcessId(front, out var process) == 0 || process != shot.ProcessId || Blocks.HasWords(policy, TopWindows.Title(front)))
            throw new ProtocolException("click_first");
        try
        {
            var focused = WindowsScreen.Automation().GetFocusedElement();
            if (focused.CurrentProcessId != shot.ProcessId) throw new ProtocolException("click_first");
            if (focused.CurrentIsPassword || Sensitivity.IsSignIn(focused.CurrentName.ToString() ?? "")) throw new ProtocolException("sign_in_is_yours");
        }
        catch (Exception e) when (e is COMException or InvalidCastException or NullReferenceException)
        {
            throw new ProtocolException("click_first");
        }
    }
}
