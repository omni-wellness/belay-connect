using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;
using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>
/// One authenticated connection between the service and the desktop app. Who is at the other end is settled before this is
/// made (docs/THREAT-MODEL.md, "IPC"); a frame that is too large or malformed ends the connection, and with it any lease.
/// </summary>
public sealed class IpcPeer(Stream stream, Func<string, JsonElement, CancellationToken, Task<object?>> handle) : IAsyncDisposable
{
    public const int MaxFrame = 8 * 1024 * 1024;
    private sealed record Frame(string Type, long Id, string Name, JsonElement Body);

    private static readonly JsonElement Nothing = JsonSerializer.SerializeToElement(new { });
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _waiting = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly CancellationTokenSource _closed = new();
    private long _next;

    /// <summary>Reads until the other side goes away. Ends every request still waiting with an <see cref="IOException"/>.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
        try
        {
            var size = new byte[4];
            while (true)
            {
                await stream.ReadExactlyAsync(size, stop.Token);
                var length = BinaryPrimitives.ReadInt32LittleEndian(size);
                if (length is < 2 or > MaxFrame) throw new IOException("ipc_frame_invalid");
                var bytes = new byte[length];
                await stream.ReadExactlyAsync(bytes, stop.Token);
                var frame = Wire.Decode<Frame>(bytes);
                switch (frame.Type)
                {
                    case "answer" or "error":
                        if (_waiting.TryRemove(frame.Id, out var waiter))
                        {
                            if (frame.Type == "answer") waiter.TrySetResult(frame.Body);
                            else waiter.TrySetException(new ProtocolException(frame.Name));
                        }
                        break;
                    case "request":
                        // Not awaited: a Stop must be read while an action is still running.
                        _ = ServeAsync(frame, stop.Token);
                        break;
                    default:
                        throw new IOException("ipc_frame_invalid");
                }
            }
        }
        catch (Exception e) when (e is IOException or ProtocolException or OperationCanceledException or ObjectDisposedException)
        {
            // The other side is gone or is not speaking this protocol. Both end the same way.
        }
        finally
        {
            await _closed.CancelAsync();
            foreach (var waiter in _waiting.Values) waiter.TrySetException(new IOException("ipc_closed"));
        }
    }

    public async Task<T> AskAsync<T>(string name, object? body, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _next);
        var waiter = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = waiter;
        try
        {
            if (_closed.IsCancellationRequested) throw new IOException("ipc_closed");
            await SendAsync(new Frame("request", id, name, Element(body)), ct);
            return (await waiter.Task.WaitAsync(ct)).Deserialize<T>(Wire.Json) ?? throw new ProtocolException("malformed");
        }
        catch (JsonException)
        {
            throw new ProtocolException("malformed");
        }
        finally
        {
            _waiting.TryRemove(id, out _);
        }
    }

    private async Task ServeAsync(Frame frame, CancellationToken ct)
    {
        Frame answer;
        try
        {
            answer = new Frame("answer", frame.Id, frame.Name, Element(await handle(frame.Name, frame.Body, ct)));
        }
        catch (ProtocolException e)
        {
            answer = new Frame("error", frame.Id, e.Code, Nothing);
        }
        catch (Exception)
        {
            answer = new Frame("error", frame.Id, "internal_error", Nothing);
        }
        try
        {
            await SendAsync(answer, ct);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
            await _closed.CancelAsync();
        }
    }

    private static JsonElement Element(object? body) =>
        body is null ? Nothing : JsonSerializer.SerializeToElement(body, body.GetType(), Wire.Json);

    private async Task SendAsync(Frame frame, CancellationToken ct)
    {
        var body = Wire.Encode(frame);
        if (body.Length > MaxFrame) throw new ProtocolException("too_large");
        var bytes = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, body.Length);
        body.CopyTo(bytes, 4);
        await _write.WaitAsync(ct);
        try
        {
            // Half a frame would corrupt every later one, so once begun it is finished or the connection is over.
            await stream.WriteAsync(bytes, _closed.Token);
            await stream.FlushAsync(_closed.Token);
        }
        finally
        {
            _write.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _closed.CancelAsync();
        await stream.DisposeAsync();
    }
}

/// <summary>What the desktop app is told, and what it may ask. Names are the whole surface of the IPC.</summary>
public static class IpcNames
{
    // Service to desktop.
    public const string Configure = "configure";
    public const string Execute = "execute";
    public const string Suspend = "suspend";
    public const string AskToStart = "ask_to_start";
    // Desktop to service. None of them can start or approve work, or widen what the clinic allows.
    public const string Status = "status";
    public const string Enroll = "enroll";
    public const string Consent = "consent";
    public const string Takeover = "takeover";
    public const string Pause = "pause";
    public const string Resume = "resume";
    public const string Checked = "checked";
    public const string Stop = "stop";
    public const string TurnOn = "turn_on";
    public const string InstallUpdate = "install_update";
    public const string Block = "block";
}

public sealed record DesktopConfiguration(string Address, int Port, bool MayRun);
public sealed record SuspendNotice(string Reason);
public sealed record BlockList(IReadOnlyList<Block> Blocks);
public sealed record ProgramName(string DisplayName, string ExecutableName);
public sealed record StartQuestion(string Purpose);
public sealed record Answer(bool Yes);
public sealed record EnrollRequest(string MachineLabel);
public sealed record EnrollmentView(string UserCode, string VerificationCode, string Link, int ExpiresInSeconds)
{
    /// <summary>What the QR code says: the link, and after its # the number on this screen. Capture reads both and the person taps
    /// Accept. A browser that opens the link never sends the part after #, and that page asks for the number.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Scanned => $"{Link}#{VerificationCode}";
}

public sealed record AgentStatus(
    string State, bool Connected, string? OrganizationName, bool ConsentGiven, string? Task, IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Apps, string Hold, bool CheckNeeded, EnrollmentView? Enrollment, string? EnrollmentProblem, string? Update,
    string? Person = null, IReadOnlyList<ProgramName>? Programs = null, IReadOnlyList<Block>? BlockedHere = null, IReadOnlyList<Block>? BlockedByClinic = null);
