using System.IO;
using System.Net;
using System.Text.Json;
using BelayConnect.Core;
using BelayConnect.Protocol;
using BelayConnect.Windows;

namespace BelayConnect.Desktop;

/// <summary>
/// The interactive half: keeps the pipe to the service, runs the hands while the service says it may run, reports a
/// person's input, and carries out the commands the service has verified. Losing the service stops everything here.
/// </summary>
public sealed class Controller : IAsyncDisposable
{
    private static readonly string Work = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Belay Connect", "Run");

    private readonly Presence _presence = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private IpcPeer? _peer;
    private IHandsProcess? _hands;
    private DesktopExecutor? _executor;
    private string _address = "";
    private bool _leave; // What the service last said, less what was stopped here. Hands started in the middle of a task get it too.
    private long _quietFrom;

    public AgentStatus? Status { get; private set; }
    public event Action<AgentStatus?>? Changed;
    /// <summary>Asks the person whether a task may start; answered by the tray.</summary>
    public Func<string, CancellationToken, Task<bool>> AskToStart { get; set; } = (_, _) => Task.FromResult(false);

    public Controller() => _presence.LockChanged += locked =>
    {
        if (locked) StopNow();
    };

    public void Start()
    {
        DpapiStore.Private(Work);
        // Left by a run that was cut off. Nothing here is used twice.
        foreach (var old in Directory.EnumerateDirectories(Work)) Directory.Delete(old, recursive: true);
        _ = ConnectAsync();
        _ = WatchAsync();
    }

    private async Task ConnectAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(10));
                await using var pipe = await Pipes.ConnectAsync(limit.Token);
                await using var peer = new IpcPeer(pipe, HandleAsync);
                _peer = peer;
                var beat = RefreshAsync(peer);
                await peer.RunAsync(_stop.Token);
                await beat;
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException or TimeoutException
                or System.ComponentModel.Win32Exception)
            {
                // Tried again below; until then the window says the service is not there.
            }
            _peer = null;
            StopNow();
            Set(null);
            await Task.Delay(1500);
        }
    }

    private async Task RefreshAsync(IpcPeer peer)
    {
        try
        {
            while (true)
            {
                var status = await peer.AskAsync<AgentStatus>(IpcNames.Status, null, _stop.Token);
                Match(await peer.AskAsync<DesktopConfiguration>(IpcNames.Configure, null, _stop.Token));
                Set(status);
                await Task.Delay(1000, _stop.Token);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ProtocolException)
        {
            await peer.DisposeAsync();
        }
    }

    private void Set(AgentStatus? status)
    {
        Status = status;
        Changed?.Invoke(status);
    }

    private void Match(DesktopConfiguration wanted)
    {
        lock (_gate)
        {
            var run = wanted.MayRun && !_presence.Locked;
            if (!run || wanted.Address != _address || _hands is { Running: false }) CloseController();
            if (!run || _hands is not null) return;
            try
            {
                _hands = !NocaChosen()
                    ? new OwnHands(Environment.ProcessPath!, _presence)
                    : new NocaProcess(Path.Combine(AppContext.BaseDirectory, "noca", "computer_controller.exe"), IPAddress.Parse(wanted.Address), Work);
                var processes = new ProcessInspector();
                _executor = new DesktopExecutor(
                    new WindowsScreen(_presence), _hands.Hands, processes, _presence, TimeProvider.System, new LiveView(processes, _presence));
                _address = wanted.Address;
                if (_leave) GiveLeave();
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
            {
                CloseController(); // Tried again at the next beat; commands are refused meanwhile.
            }
        }
    }

    /// <summary>
    /// Belay Connect's own hands, unless an administrator of this computer has chosen NOCA here (docs/OWN-HANDS.md). Only an
    /// administrator can write there. Neither ever stands in for the other within a step: that could do it twice.
    /// </summary>
    private static bool NocaChosen()
    {
        using var settings = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Belay Connect");
        return settings?.GetValue("Hands") as string == "noca";
    }

    private void CloseController()
    {
        lock (_gate)
        {
            _executor?.Suspend();
            _executor = null;
            _hands?.Dispose();
            _hands = null;
            _address = "";
        }
    }

    private void GiveLeave()
    {
        _hands?.MayAct(true);
        _executor?.Allow();
    }

    private async Task<object?> HandleAsync(string name, JsonElement body, CancellationToken ct)
    {
        switch (name)
        {
            case IpcNames.Suspend:
                // Runs to its end before the next frame is read, so the order they were sent in is the order they apply in.
                Suspend(Read<SuspendNotice>(body).Reason);
                return null;
            case IpcNames.Execute:
                var executor = _executor;
                return executor is null
                    ? DesktopOutcome.Refused("controller_unavailable")
                    : await executor.ExecuteAsync(Read<DesktopRequest>(body), ct);
            case IpcNames.AskToStart:
                return new Answer(await AskToStart(Read<StartQuestion>(body).Purpose, ct));
            default:
                throw new ProtocolException("unknown_request");
        }
    }

    private void Suspend(string reason)
    {
        if (reason.Length > 0) _executor?.Suspend(); // At once, whatever else is being done here.
        lock (_gate)
        {
            _leave = reason.Length == 0;
            if (!_leave)
            {
                _hands?.MayAct(false);
                return;
            }
            // The hand that pressed "Allow" is still on the mouse.
            _quietFrom = Environment.TickCount64 + 1500;
            GiveLeave();
        }
    }

    /// <summary>Stop, felt at once: the controller ends here before the service is even asked.</summary>
    public void StopNow()
    {
        lock (_gate)
        {
            _leave = false;
            CloseController();
        }
    }

    private async Task WatchAsync()
    {
        var last = _presence.TakeoverCount;
        while (!_stop.IsCancellationRequested)
        {
            await Task.Delay(100);
            if (_presence.Acting) continue;
            var now = _presence.TakeoverCount;
            if (now == last) continue;
            last = now;
            if (Status is not { Task: not null, Hold: "" or "used_from_belay" } || _presence.WasMine(now) || Environment.TickCount64 < _quietFrom) continue;
            _executor?.Suspend();
            await TellAsync(IpcNames.Takeover);
        }
    }

    public async Task<bool> TellAsync(string name, object? body = null)
    {
        if (_peer is not { } peer) return false;
        try
        {
            await peer.AskAsync<JsonElement>(name, body, _stop.Token);
            return true;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ProtocolException)
        {
            return false;
        }
    }

    private static T Read<T>(JsonElement body) => body.Deserialize<T>(Wire.Json) ?? throw new ProtocolException("malformed");

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        CloseController();
        _presence.Dispose();
    }
}
