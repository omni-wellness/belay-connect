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

    [LibraryImport("user32.dll")] private static partial int IsWindowEnabled(nint window);
    [LibraryImport("user32.dll")] private static partial nint GetLastActivePopup(nint window);
    [LibraryImport("user32.dll")] private static partial int IsWindow(nint window);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint window, uint which);
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")] private static partial int PostMessage(nint window, uint message, nint first, nint second);
    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] private static partial nint SendMessageTimeout(nint window, uint message, nint first, nint second, uint how, uint ms, out nint answer);
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetClassName(nint window, [Out] char[] text, int most);

    public static nint Foreground() => GetForegroundWindow();

    /// <summary>The whole window that something is in.</summary>
    public static nint Whole(nint inside)
    {
        const uint root = 2;
        return GetAncestor(inside, root) is var window and not 0 ? window : inside;
    }

    /// <summary>Whether the window has the front, itself or by a question of its own that is open.</summary>
    public static bool InFront(nint window)
    {
        const uint owner = 4;
        // Asked for one at a time: Windows' own search for the outermost owner passes over windows that can be resized.
        var front = GetForegroundWindow();
        for (var i = 0; i < 16 && front != 0 && front != window; i++) front = GetWindow(front, owner);
        return front == window && window != 0;
    }

    /// <summary>
    /// Whether it is one of Windows' own buttons, whatever the program was built with. Those take a click as a message.
    /// </summary>
    public static bool IsButton(nint control)
    {
        var name = new char[128];
        return new string(name, 0, Math.Max(0, GetClassName(control, name, name.Length))).Contains("button", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Leaves a click with a button and waits until the program has seen to it. Automation's own press is answered only when the
    /// program is done, and older programs answer no one at all while a question that press opened is waiting.
    /// </summary>
    public static bool Click(nint button)
    {
        const uint click = 0xF5;
        if (PostMessage(button, click, 0, 0) == 0) return false;
        // Asked twice: the first answer can come just before the click is taken up, the second only after.
        var until = Environment.TickCount64 + 60_000;
        for (var answered = 0; answered < 2 && Environment.TickCount64 < until;)
        {
            Thread.Sleep(20);
            if (SendMessageTimeout(button, 0, 0, 0, 0, 250, out _) != 0) answered++;
            else if (IsWindow(button) == 0) break; // It closed its own window.
        }
        return true;
    }

    /// <summary>
    /// Whether a person could use the window: a program turns one off while a question of its own is open in front of it. One
    /// that has closed is not one that waits.
    /// </summary>
    public static bool Usable(nint window) => IsWindowEnabled(window) != 0 || IsWindow(window) == 0;

    public static bool Exists(nint window) => IsWindow(window) != 0;

    /// <summary>The title of the window that something is in.</summary>
    public static string Title(nint inside)
    {
        var text = new char[512];
        var length = GetWindowText(Whole(inside), text, text.Length);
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
        _ = SetForegroundWindow(GetLastActivePopup(window) is var question and not 0 ? question : window);
        // Windows can wait a while on the program that has the front before it takes it away.
        for (var i = 0; i < 60; i++)
        {
            if (InFront(window)) return true;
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
