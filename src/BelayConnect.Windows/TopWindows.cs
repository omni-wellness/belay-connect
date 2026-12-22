using System.Runtime.InteropServices;

namespace BelayConnect.Windows;

public sealed record TopWindow(nint Handle, int ProcessId, long Started, int Left, int Top, int Right, int Bottom);

/// <summary>The windows a person can see, front to back.</summary>
public static partial class TopWindows
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Visit(nint window, nint state);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Box
    {
        public int Left, Top, Right, Bottom;
    }

    [LibraryImport("user32.dll")] private static partial int EnumWindows(nint visit, nint state);
    [LibraryImport("user32.dll")] private static partial int IsWindowVisible(nint window);
    [LibraryImport("user32.dll")] private static partial int IsIconic(nint window);
    [LibraryImport("user32.dll")] private static partial int IsHungAppWindow(nint window);
    [LibraryImport("user32.dll")] private static partial int GetWindowRect(nint window, out Box box);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint window, out int process);
    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] private static partial nint GetAncestor(nint window, uint which);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetWindowText(nint window, [Out] char[] text, int most);
    [LibraryImport("dwmapi.dll")] private static partial int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [LibraryImport("kernel32.dll")] private static partial int GetProcessTimes(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);

    [LibraryImport("user32.dll")] private static partial int SetForegroundWindow(nint window);
    [LibraryImport("user32.dll")] private static partial uint SendInput(uint count, byte[] events, int size);

    public static nint Foreground() => GetForegroundWindow();

    /// <summary>The title of the window that something is in.</summary>
    public static string Title(nint inside)
    {
        const uint root = 2;
        var text = new char[512];
        var length = GetWindowText(GetAncestor(inside, root) is var window and not 0 ? window : inside, text, text.Length);
        return new string(text, 0, Math.Max(0, length));
    }

    /// <summary>
    /// Brings a window to the front. Windows lets only the program that had the last input do so, and an empty mouse event,
    /// which moves and presses nothing, makes this that program. False when something else kept the front.
    /// </summary>
    public static bool Front(nint window)
    {
        const int inputSize = 40;
        _ = SendInput(1, new byte[inputSize], inputSize);
        _ = SetForegroundWindow(window);
        for (var i = 0; i < 20; i++)
        {
            if (GetForegroundWindow() == window) return true;
            Thread.Sleep(15);
        }
        return false;
    }

    public static List<TopWindow> All()
    {
        var handles = new List<nint>();
        Visit visit = (window, _) =>
        {
            handles.Add(window);
            return 1;
        };
        _ = EnumWindows(Marshal.GetFunctionPointerForDelegate(visit), 0);
        GC.KeepAlive(visit);
        var found = new List<TopWindow>();
        foreach (var window in handles)
        {
            const int cloaked = 14;
            // A window that does not answer Windows would hold up every reading, and cannot be judged anyway.
            if (IsWindowVisible(window) == 0 || IsIconic(window) != 0 || IsHungAppWindow(window) != 0
                || (DwmGetWindowAttribute(window, cloaked, out var hidden, sizeof(int)) == 0 && hidden != 0)
                || GetWindowRect(window, out var box) == 0 || box.Right <= box.Left || box.Bottom <= box.Top
                || GetWindowThreadProcessId(window, out var process) == 0) continue;
            using var handle = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, process);
            if (handle.IsInvalid || GetProcessTimes(handle, out var created, out _, out _, out _) == 0) continue;
            found.Add(new TopWindow(window, process, created, box.Left, box.Top, box.Right, box.Bottom));
        }
        return found;
    }
}
