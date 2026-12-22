using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using BelayConnect.Core;
using BelayConnect.Protocol;
using Microsoft.Win32.SafeHandles;

namespace BelayConnect.Windows;

/// <summary>
/// Belay Connect's own hands, beside NOCA: this same program started once more, with nothing to do but look at a window and
/// press or type in it. A program that does not answer can hold it up for ever, so it is apart from the app and can be ended.
/// It is spoken to over its own standard input and output: there is no port, and nothing else can reach it.
/// </summary>
public sealed class OwnHands(string executable, Presence presence) : IHandsProcess, IHands
{
    /// <summary>The argument that makes the desktop program this and nothing else.</summary>
    public const string Argument = "--hands";
    private const int LookMs = 15_000;
    private const int ActMs = 10_000;

    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Lock _gate = new();
    private Helper? _helper;
    private long _next;
    private volatile bool _mayAct;
    private volatile bool _acting;
    private int _turn; // Goes up each time leave to act is taken away, so leave given again is not leave for what was seen before.
    private volatile int _seenIn;
    private volatile bool _over;

    public IHands Hands => this;
    /// <summary>One that ended is started again when it is next needed.</summary>
    public bool Running => !_over;
    public void MayAct(bool allowed)
    {
        _mayAct = allowed;
        if (!allowed)
        {
            Interlocked.Increment(ref _turn);
            // It may still be on its way to pressing. Ended here, it does not; and if it just has, the step is uncertain.
            if (_acting) lock (_gate) End();
            return;
        }
        // Started before it is needed, so the first step does not wait for it.
        _ = ReadyAsync();
    }

    private async Task ReadyAsync()
    {
        try
        {
            await AskAsync(new HandsAsk(Interlocked.Increment(ref _next)), LookMs, () => true, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException or Win32Exception)
        {
            // Started again by the first step, which says so if it cannot.
        }
    }

    public async Task<NocaSnapshot> LookAsync(NocaWindow window, bool alone, int maxNodes, CancellationToken ct)
    {
        if (!_mayAct) throw new ProtocolException("act_not_granted");
        HandsAnswer answer;
        _seenIn = Volatile.Read(ref _turn);
        try
        {
            answer = await AskAsync(new HandsAsk(Interlocked.Increment(ref _next), window.RootId, maxNodes), LookMs, () => true, ct);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException or Win32Exception)
        {
            throw new ProtocolException("controller_unavailable");
        }
        return answer.Seen ?? throw new ProtocolException(answer.Why ?? "controller_unavailable");
    }

    public Task<Sending> ActAsync(string stateId, string reference, string action, string? text, string requestId, Grounds grounds, CancellationToken ct) =>
        presence.MineAsync(() => SendAsync(stateId, reference, action, text, grounds, ct), sending => sending.Input);

    private async Task<Sending> SendAsync(string stateId, string reference, string action, string? text, Grounds grounds, CancellationToken ct)
    {
        var sent = false;
        try
        {
            // Looked at once more in the turn itself: a Stop while another call was being answered stays a Stop.
            var answer = await AskAsync(
                new HandsAsk(Interlocked.Increment(ref _next), State: stateId, Ref: reference, Action: action, Text: text, DeadlineMs: ActMs, Grounds: grounds), ActMs + 2000,
                () =>
                {
                    _acting = true; // Before the look at whether it may: whoever takes that away then sees one of the two.
                    Interlocked.MemoryBarrier();
                    return sent = _mayAct && Volatile.Read(ref _turn) == _seenIn;
                }, ct);
            return new Sending(answer.Sent ?? Dispatch.Unknown, answer.Why ?? "not_sent", answer.Input);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException or Win32Exception)
        {
            return new Sending(sent ? Dispatch.Unknown : Dispatch.NotSent);
        }
        finally
        {
            _acting = false;
        }
    }

    private async Task<HandsAnswer> AskAsync(HandsAsk ask, int most, Func<bool> goOn, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(most);
        await _one.WaitAsync(limit.Token);
        Helper? helper = null;
        try
        {
            lock (_gate)
            {
                if (_over) throw new IOException("ended");
                if (_helper is { Ended: true }) End();
                helper = _helper ??= new Helper(executable);
            }
            // The last moment before anything is on its way.
            if (!goOn()) throw new IOException("not_allowed");
            return await helper.AskAsync(ask, limit.Token);
        }
        catch (Exception) when (helper is not null)
        {
            // What it is doing is no longer known, and an answer that comes late must not be taken for the next one's.
            lock (_gate) End();
            throw;
        }
        finally
        {
            _one.Release();
        }
    }

    private void End()
    {
        _helper?.Dispose();
        _helper = null;
    }

    public void Dispose()
    {
        _mayAct = false;
        _over = true;
        lock (_gate) End();
    }

    private sealed class Helper : IDisposable
    {
        private readonly SafeFileHandle _job = NocaProcess.Job();
        private readonly Process _process;

        public Helper(string executable)
        {
            var utf8 = new UTF8Encoding(false);
            var start = new ProcessStartInfo(executable, [OwnHands.Argument])
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = utf8, StandardOutputEncoding = utf8, WorkingDirectory = Environment.SystemDirectory,
            };
            _process = Process.Start(start) ?? throw new IOException("not_started");
            if (Native.AssignProcessToJobObject(_job, _process.SafeHandle)) return;
            var error = Marshal.GetLastPInvokeError();
            _process.Kill(entireProcessTree: true);
            throw new Win32Exception(error);
        }

        public bool Ended => _process.HasExited;

        public async Task<HandsAnswer> AskAsync(HandsAsk ask, CancellationToken ct)
        {
            await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(ask, Wire.Json).AsMemory(), ct);
            await _process.StandardInput.FlushAsync(ct);
            var line = await _process.StandardOutput.ReadLineAsync(ct) ?? throw new IOException("ended");
            var answer = JsonSerializer.Deserialize<HandsAnswer>(line, Wire.Json);
            return answer?.Id == ask.Id ? answer : throw new IOException("out_of_step");
        }

        public void Dispose()
        {
            _job.Dispose(); // Ends it, whatever it is waiting for.
            _process.WaitForExit(2000);
            _process.Dispose();
        }
    }
}
