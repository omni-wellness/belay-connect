using BelayConnect.Core;
using Microsoft.Win32;

namespace BelayConnect.Windows;

/// <summary>
/// Whether a person is using this computer. Windows is asked only when input last happened: never which key, where or in
/// what program. Belay's own work sends no keys or mouse input, so any new input is a person, or something that should be
/// treated as one. Only a person's input through the live view does, and it is told apart here.
/// </summary>
public sealed class Presence : IPresence, IDisposable
{
    private volatile bool _locked;
    public event Action<bool>? LockChanged;

    public Presence() => SystemEvents.SessionSwitch += Switched;

    public bool Locked => _locked;

    private long _mine;
    private int _acting;

    /// <summary>
    /// Runs something that makes input of its own: a person's click through the live view, or Windows bringing a window
    /// forward. Whoever watches for a person looks away for that moment, some tens of milliseconds, and no longer.
    /// </summary>
    public void Mine(Action act)
    {
        Interlocked.Increment(ref _acting);
        try
        {
            act();
        }
        finally
        {
            Thread.Sleep(30); // Windows notes the time of input a moment after it is sent.
            Interlocked.Exchange(ref _mine, TakeoverCount);
            Interlocked.Decrement(ref _acting);
        }
    }

    public bool Acting => Volatile.Read(ref _acting) > 0;

    public bool WasMine(long count) => Interlocked.Read(ref _mine) == count;

    public long TakeoverCount
    {
        get
        {
            var info = new Native.LastInputInfo { Size = 8 };
            // Unknown is not "nobody": every reading then differs from the last.
            return Native.GetLastInputInfo(ref info) ? info.Time : Environment.TickCount64;
        }
    }

    private void Switched(object sender, SessionSwitchEventArgs e)
    {
        _locked = e.Reason is not (SessionSwitchReason.SessionUnlock or SessionSwitchReason.SessionLogon
            or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect);
        LockChanged?.Invoke(_locked);
    }

    public void Dispose() => SystemEvents.SessionSwitch -= Switched;
}
