using System.Net;
using System.Text.Json.Nodes;
using BelayConnect.Core;
using BelayConnect.Protocol;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BelayConnect.Synthetic;

/// <summary>A made-up program behind the synthetic controller.</summary>
public interface ISyntheticProgram
{
    string Title { get; }
    bool Truncated { get; }
    bool LoseAnswer { get; }
    JsonArray Nodes();
    void Act(string reference, string action, string? text);
}

/// <summary>
/// A plain form with a made-up name and birth date, which Cal agreed to on 22 December 2026 for one thing: to test that nothing
/// is done unless the right person's is open. It imitates no record program. Declared fixture: it stands for a Windows program and for NOCA's
/// controller in front of it, and answers in the controller's published shapes. No real person, program or vendor.
/// </summary>
public sealed class PlainForm : ISyntheticProgram
{
    public string Title => $"{PersonName} - Plain Form";
    public const int Pid = 4242;
    public const int OtherPid = 5151;
    public const string Publisher = "AA11BB22CC33DD44EE55FF6677889900AA11BB22";

    public string PersonName { get; set; } = "Testa Synthetic";
    public string Locker { get; set; } = "B-17";
    public string Dob { get; set; } = "01/02/1960";
    public string Note { get; set; } = "";
    public string Status { get; set; } = "Draft";
    public bool Signed => Status == "Signed";
    public bool Duplicate { get; set; }
    /// <summary>Rows of results after everything else, so a window passes what the controller shows at once.</summary>
    public int Rows { get; set; }
    public bool Truncated { get; set; }
    /// <summary>A section with a button and a row of a table, all of it somebody's pay.</summary>
    public bool Payroll { get; set; }
    /// <summary>The program takes the action and shows nothing of it.</summary>
    public bool Swallows { get; set; }
    /// <summary>The controller's answer is lost after the action took effect.</summary>
    public bool LoseAnswer { get; set; }
    public Action? BeforeAct { get; set; }
    public int Acts { get; private set; }

    private static readonly (string Id, string Name, string Status)[] Buttons =
        [("b1", "Save", "Saved"), ("b2", "Submit form", "Submitted"), ("b3", "Delete draft", "Deleted"), ("b4", "Send refill", "Refill sent")];

    public JsonArray Nodes()
    {
        var nodes = new JsonArray(
            Node("n0", null, "window", "Plain Form", null, 0),
            Node("n1", "n0", "group", "Person", null, 1),
            Node("n2", "n1", "text", "Name", PersonName, 2),
            Node("n3", "n0", "text", "Locker", Locker, 1),
            Node("n4", "n1", "text", "Date of birth", Dob, 2),
            Node("n5", "n0", "edit", "Comment", Note, 1, "set_text", "focus"),
            Node("n6", "n0", "button", "Sign form", null, 1, "press"),
            Node("n7", "n0", "text", "Form status", Status, 1),
            Node("n8", "n0", "edit", "Password", "hunter2-synthetic", 1, "set_text"));
        nodes[8]!["protected"] = true;
        // Marked protected by the program and still read by the controller, under a name that says nothing of it.
        var card = Node("n10", "n0", "edit", "Card on file", "4000-synthetic", 1);
        card["protected"] = true;
        nodes.Add(card);
        nodes[8]!["value"] = new JsonObject { ["status"] = "redacted" };
        foreach (var (id, name, _) in Buttons) nodes.Add(Node(id, "n0", "button", name, null, 1, "press"));
        for (var row = 0; row < Rows; row++) nodes.Add(Node($"r{row}", "n0", "listitem", $"Result {row} {row / 10.0:F1} kg", null, 1));
        if (Payroll)
        {
            nodes.Add(Node("p0", "n0", "group", "Payroll", null, 1));
            nodes.Add(Node("p1", "p0", "button", "Open run", null, 2, "press"));
            nodes.Add(Node("p2", "n0", "row", "", null, 1));
            nodes.Add(Node("p3", "p2", "cell", "Payroll", null, 2));
            nodes.Add(Node("p4", "p2", "cell", "9,120.00", null, 2));
        }
        if (Duplicate) nodes.Add(Node("n9", "n0", "edit", "Comment", "", 1, "set_text"));
        return nodes;
    }

    public void Act(string reference, string action, string? text)
    {
        BeforeAct?.Invoke();
        Acts++;
        if (Swallows) return;
        if (reference == "n5" && action == "set_text") Note = text!;
        if (reference == "n6" && action == "press") Status = "Signed";
        if (Array.Find(Buttons, button => button.Id == reference) is { Id: not null } pressed) Status = pressed.Status;
    }

    public static JsonObject Node(string id, string? parent, string role, string name, string? value, int depth, params string[] actions)
    {
        var node = new JsonObject
        {
            ["ref"] = id, ["role"] = role, ["name"] = Present(name), ["value"] = value is null ? Missing() : Present(value),
            ["text"] = Missing(), ["description"] = Missing(), ["protected"] = false, ["enabled"] = true, ["depth"] = depth,
            ["actions"] = new JsonArray([.. actions.Select(action => JsonValue.Create(action))]), ["states"] = new JsonArray(),
            ["child_count"] = 0, ["has_retained_children"] = false, ["returned_child_refs"] = new JsonArray(),
        };
        if (parent is not null) node["parent_ref"] = parent;
        return node;
    }

    private static JsonObject Present(string value) => new() { ["status"] = "present", ["value"] = value };
    private static JsonObject Missing() => new() { ["status"] = "not_supported" };
}

/// <summary>The controller's HTTP contract, as far as Belay Connect uses it: bearer scopes and states bound to a principal.</summary>
public sealed class SyntheticNoca : IAsyncDisposable
{
    private readonly WebApplication _app;
    /// <summary>What the published controller returns of a window at once, whatever was asked for.</summary>
    private const int Page = 200;
    private readonly Dictionary<string, (string Principal, JsonArray Nodes)> _states = [];
    private int _next;

    public string ObserveToken { get; } = Guid.NewGuid().ToString("N");
    public string? ActToken { get; set; } = Guid.NewGuid().ToString("N");
    public Uri Address { get; }
    /// <summary>Added per node each time a window is walked. Zero in tests; the bench sets what the real controller measured.</summary>
    public double MsPerNode { get; set; }
    public int Walks { get; private set; }

    private SyntheticNoca(WebApplication app, ISyntheticProgram form)
    {
        _app = app;
        app.MapGet("/accessibility/windows", (HttpContext http) => Guard(http, principal => Ok(new JsonObject
        {
            ["roots"] = new JsonArray([.. new[]
            {
                (Id: "root-form", Pid: PlainForm.Pid, form.Title), (Id: "root-mail", Pid: PlainForm.OtherPid, Title: "Inbox - private mail"),
            }.Where(window => http.Request.Query["pid"] is not [{ } only] || only == window.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Select(window => Root(Id(principal, window.Id), window.Pid, window.Title))]),
            ["truncated"] = false,
        })));
        app.MapPost("/accessibility/snapshot", async (HttpContext http) =>
        {
            var body = await JsonNode.ParseAsync(http.Request.Body);
            await WalkAsync(form);
            return Guard(http, principal =>
            {
                var root = body!["scope"]!["root_id"]!.GetValue<string>();
                if (root != Id(principal, "root-form") && root != Id(principal, "root-mail")) return Refuse(404, "root_not_found");
                var id = $"state-{Interlocked.Increment(ref _next)}";
                var nodes = form.Nodes();
                var most = body["max_nodes"]!.GetValue<int>();
                var cut = Math.Max(0, nodes.Count - most);
                while (nodes.Count > most) nodes.RemoveAt(nodes.Count - 1);
                _states[id] = (principal, nodes);
                return Ok(new JsonObject
                {
                    ["retained"] = true,
                    ["state"] = new JsonObject
                    {
                        ["header"] = new JsonObject { ["state_id"] = id, ["root_id"] = root },
                        ["outline"] = new JsonArray([.. nodes.Take(Page).Select(node => node!.DeepClone())]),
                        ["counts"] = new JsonObject { ["retained_nodes"] = nodes.Count, ["returned_nodes"] = Math.Min(nodes.Count, Page), ["truncated_nodes"] = cut },
                        ["truncation"] = new JsonObject { ["truncated"] = form.Truncated || cut > 0 },
                    },
                });
            });
        });
        app.MapPost("/accessibility/expand", async (HttpContext http) =>
        {
            var body = await JsonNode.ParseAsync(http.Request.Body);
            return Guard(http, principal =>
            {
                if (!_states.TryGetValue(body!["state_id"]!.GetValue<string>(), out var state) || state.Principal != principal)
                    return Refuse(404, "state_not_found");
                var from = 1 + (body["cursor"] is { } cursor ? int.Parse(cursor.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture) : 0);
                var nodes = state.Nodes.Skip(from).Take(Page).Select(node => node!.DeepClone()).ToArray();
                var done = from + nodes.Length >= state.Nodes.Count;
                var page = new JsonObject { ["complete"] = done };
                if (!done) page["next_cursor"] = (from + nodes.Length - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Ok(new JsonObject { ["nodes"] = new JsonArray(nodes), ["page"] = page });
            });
        });
        app.MapPost("/actions", async (HttpContext http) =>
        {
            var body = await JsonNode.ParseAsync(http.Request.Body);
            // The controller reads the window again after it acts, unless it is asked not to.
            if (body?["successor"]?.GetValue<bool>() ?? true) await WalkAsync(form);
            return Guard(http, principal =>
            {
                if (principal != ActToken) return Refuse(403, "scope_required");
                if (!_states.TryGetValue(body!["state_id"]!.GetValue<string>(), out var state) || state.Principal != principal)
                    return Refuse(404, "state_not_found");
                var step = body["actions"]![0]!;
                form.Act(
                    step["target"]!["ref"]!.GetValue<string>(), step["action"]!.GetValue<string>(),
                    step["text"]?.GetValue<string>());
                if (form.LoseAnswer)
                {
                    http.Abort();
                    return Results.Empty;
                }
                return Ok(new JsonObject
                {
                    ["results"] = new JsonArray(new JsonObject
                    {
                        ["execution"] = new JsonObject { ["status"] = "dispatched", ["native_call_started"] = true },
                        ["cleanup"] = new JsonObject { ["status"] = "not_needed" },
                    }),
                });
            });
        });
        app.StartAsync().GetAwaiter().GetResult();
        Address = new Uri(app.Urls.Single());
    }

    public static SyntheticNoca Start(ISyntheticProgram form)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        return new SyntheticNoca(builder.Build(), form);
    }

    private async Task WalkAsync(ISyntheticProgram program)
    {
        Walks++;
        if (MsPerNode > 0) await Task.Delay(TimeSpan.FromMilliseconds(program.Nodes().Count * MsPerNode));
    }

    /// <summary>As the published controller does: the acting credential knows the same window by another id.</summary>
    private string Id(string principal, string root) => principal == ObserveToken ? root : root + "-act";

    private IResult Guard(HttpContext http, Func<string, IResult> run)
    {
        var token = http.Request.Headers.Authorization.ToString().Replace("Bearer ", "", StringComparison.Ordinal);
        return token == ObserveToken || (ActToken is not null && token == ActToken) ? run(token) : Refuse(403, "invalid_bearer");
    }

    private static JsonObject Root(string id, int pid, string title) => new()
    {
        ["root_id"] = id, ["pid"] = pid, ["title"] = title, ["kind"] = "window", ["active"] = true, ["focused"] = false,
    };

    private static IResult Ok(JsonObject data) => Results.Json(new JsonObject { ["ok"] = true, ["request_id"] = "r", ["data"] = data });

    private static IResult Refuse(int status, string code) => Results.Json(
        new JsonObject { ["ok"] = false, ["request_id"] = "r", ["error"] = new JsonObject { ["code"] = code } }, statusCode: status);

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

public sealed class SyntheticPerson : IPresence, IProcessInspector
{
    private long _takeovers;
    public bool Locked { get; set; }
    public long TakeoverCount => Interlocked.Read(ref _takeovers);
    public void Touch() => Interlocked.Increment(ref _takeovers);

    /// <summary>What really owns the record program's window.</summary>
    public string Executable { get; set; } = "PlainForm.exe";
    public string Publisher { get; set; } = PlainForm.Publisher;

    public ProcessIdentity? Identify(int processId) => processId switch
    {
        PlainForm.Pid => new ProcessIdentity(Executable, Publisher, false),
        PlainForm.OtherPid => new ProcessIdentity("PrivateMail.exe", "FF00FF00FF00FF00FF00FF00FF00FF00FF00FF00", false),
        _ => null,
    };
}

/// <summary>A live view of nothing: it answers in the real one's shapes, and a click on it presses "Sign form".</summary>
public sealed class SyntheticLiveView(PlainForm form) : ILiveView
{
    public FrameView Picture(EndpointPolicy policy) => new("frame-1", Wire.B64([0xFF, 0xD8, 0xFF, 0xD9]), 800, 600, "");

    public void Input(InputTerms input, EndpointPolicy policy)
    {
        if (input.Frame != "frame-1") throw new ProtocolException("picture_old");
        if (input.Type == "text") throw new ProtocolException("sign_in_is_yours");
        if (input.Type == "click") form.Status = "Signed";
    }
}

public sealed class MemoryStore : ISecretStore
{
    private readonly Dictionary<string, byte[]> _items = [];
    public byte[]? Read(string name) { lock (_items) return _items.GetValueOrDefault(name); }
    public void Write(string name, byte[] value) { lock (_items) _items[name] = value; }
    public void Delete(string name) { lock (_items) _items.Remove(name); }
}

public sealed class SyntheticTunnel : ITunnel
{
    public TunnelConfiguration? Current { get; private set; }
    public bool Connected => Current is not null;
    public void Up(TunnelConfiguration configuration) => Current = configuration;
    public void Down() => Current = null;
}

/// <summary>The real service-to-desktop connection over a pair of streams, with the real executor at the far end.</summary>
public sealed class DesktopLink : IDesktopChannel, IAsyncDisposable
{
    private readonly IpcPeer _service;
    private readonly IpcPeer _desktop;
    private readonly DesktopExecutor _executor;
    public bool AnswerToStart { get; set; } = true;
    public bool Ready { get; private set; } = true;

    public DesktopLink(SyntheticNoca noca, SyntheticPerson person, ILiveView? live = null)
        : this(new HttpClient { BaseAddress = noca.Address }, () => noca.ObserveToken, () => noca.ActToken, person, person, live)
    {
    }

    public DesktopLink(HttpClient controller, Func<string> observe, Func<string?> act, IProcessInspector processes, IPresence presence, ILiveView? live = null)
    {
        var client = new NocaClient(controller, observe, act);
        _executor = new DesktopExecutor(new NocaScreen(client), new NocaHands(client), processes, presence, TimeProvider.System, live);
        var toDesktop = new System.IO.Pipelines.Pipe();
        var toService = new System.IO.Pipelines.Pipe();
        _service = new IpcPeer(new Duplex(toService.Reader.AsStream(), toDesktop.Writer.AsStream()), (_, _, _) => Task.FromResult<object?>(null));
        _desktop = new IpcPeer(new Duplex(toDesktop.Reader.AsStream(), toService.Writer.AsStream()), async (name, body, ct) => name switch
        {
            IpcNames.Execute => await _executor.ExecuteAsync(System.Text.Json.JsonSerializer.Deserialize<DesktopRequest>(body, Wire.Json)!, ct),
            _ => throw new ProtocolException("unknown_request"),
        });
        _ = _service.RunAsync(CancellationToken.None);
        _ = _desktop.RunAsync(CancellationToken.None);
    }

    public Task<DesktopOutcome> ExecuteAsync(DesktopRequest request, CancellationToken ct) =>
        _service.AskAsync<DesktopOutcome>(IpcNames.Execute, request, ct);
    public void Allow() => _executor.Allow();
    public void Suspend(string reason) => _executor.Suspend();
    public Task<bool> AskToStartAsync(string purpose, CancellationToken ct) => Task.FromResult(AnswerToStart);

    public async ValueTask DisposeAsync()
    {
        Ready = false;
        await _service.DisposeAsync();
        await _desktop.DisposeAsync();
    }

    private sealed class Duplex(Stream read, Stream write) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => write.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => write.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => read.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => read.ReadAsync(buffer, cancellationToken);
        public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => write.WriteAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            read.Dispose();
            write.Dispose();
            base.Dispose(disposing);
        }
    }
}
