using System.IO.Pipes;
using System.Text.Json;
using BelayConnect.Core;
using BelayConnect.Protocol;
using BelayConnect.Windows;

namespace BelayConnect.Service;

/// <summary>The service's end of the pipe. One desktop app at a time, the installed one, in the session being used.</summary>
internal sealed class DesktopPipe(string executable, string? publisher) : IDesktopChannel
{
    private volatile IpcPeer? _peer;
    private EndpointAgent _agent = null!;
    private Updater _updater = null!;

    public void Attach(EndpointAgent agent, Updater updater) => (_agent, _updater) = (agent, updater);

    public bool Ready => _peer is not null;

    public async void Disconnect()
    {
        if (_peer is { } peer) await peer.DisposeAsync();
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = Pipes.Listen();
                await pipe.WaitForConnectionAsync(ct);
                if (!Pipes.IsDesktopApp(pipe, executable, Pipes.ConsoleSession(), publisher)) continue;
                await using var peer = new IpcPeer(pipe, HandleAsync);
                _peer = peer;
                try
                {
                    await peer.RunAsync(ct);
                }
                finally
                {
                    _peer = null;
                    _agent.DesktopLost();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(1000, ct).ContinueWith(_ => { }, TaskScheduler.Default);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public Task<DesktopOutcome> ExecuteAsync(DesktopRequest request, CancellationToken ct) =>
        (_peer ?? throw new IOException("ipc_closed")).AskAsync<DesktopOutcome>(IpcNames.Execute, request, ct);

    public void Allow() => Tell("");

    public void Suspend(string reason) => Tell(reason);

    /// <summary>
    /// Written in the order it is called in, never from another task: a Stop must not be overtaken by an earlier Allow. An app
    /// that does not confirm within a second is cut off, which stops its controller too.
    /// </summary>
    private async void Tell(string reason)
    {
        if (_peer is not { } peer) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            await peer.AskAsync<JsonElement>(IpcNames.Suspend, new SuspendNotice(reason), limit.Token);
        }
        catch (Exception)
        {
            await peer.DisposeAsync();
        }
    }

    public async Task<bool> AskToStartAsync(string purpose, CancellationToken ct)
    {
        if (_peer is not { } peer) return false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            return (await peer.AskAsync<Answer>(IpcNames.AskToStart, new StartQuestion(purpose), limit.Token)).Yes;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ProtocolException)
        {
            return false;
        }
    }

    private async Task<object?> HandleAsync(string name, JsonElement body, CancellationToken ct)
    {
        switch (name)
        {
            case IpcNames.Status: return _agent.Status();
            case IpcNames.Configure: return _agent.DesktopSettings();
            case IpcNames.Enroll: return await _agent.EnrollAsync(Read<EnrollRequest>(body).MachineLabel, ct);
            case IpcNames.Consent: await _agent.ConsentAsync(Read<Answer>(body).Yes, ct); return null;
            case IpcNames.Takeover: _agent.TakenOver(); return null;
            case IpcNames.Pause: _agent.Pause(); return null;
            case IpcNames.Resume: _agent.Resume(); return null;
            case IpcNames.Checked: _agent.CheckedByPerson(); return null;
            case IpcNames.Stop: await _agent.StopHereAsync(); return null;
            case IpcNames.TurnOn: await _agent.TurnOnAsync(ct); return null;
            case IpcNames.Block: _agent.BlockHere(Read<BlockList>(body).Blocks); return null;
            case IpcNames.InstallUpdate:
                await _updater.InstallAsync(_agent.Update ?? throw new ProtocolException("no_update"), _agent.UpdateStarted, ct);
                return null;
            default: throw new ProtocolException("unknown_request");
        }
    }

    private static T Read<T>(JsonElement body) => body.Deserialize<T>(Wire.Json) ?? throw new ProtocolException("malformed");
}
