using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BelayConnect.Protocol;

namespace BelayConnect.Core;

public sealed record NocaWindow(string RootId, int? ProcessId, string Title, bool Active, bool Focused, string Bounds = "",
    // The program has a question of its own open in front of it.
    bool Asking = false);

public sealed record NocaNode(
    string Ref, string? ParentRef, string Role, string? Name, string? Value, string? Text, bool Protected, bool Enabled,
    IReadOnlyList<string> Actions, IReadOnlyList<string> States, int Depth)
{
    /// <summary>A state of our own: the program has a question open in front of this, so a person could not use it. Never sent to Belay.</summary>
    public const string Behind = "behind_question";
}

public sealed record NocaSnapshot(string StateId, IReadOnlyList<NocaNode> Nodes, bool Truncated);

public enum Dispatch { Sent, NotSent, Unknown }

public interface INoca
{
    /// <summary>The controller names a window differently to each credential, so an id from one list means nothing with the other.</summary>
    Task<IReadOnlyList<NocaWindow>> WindowsAsync(bool forAction, int? processId, CancellationToken ct);
    Task<NocaSnapshot> SnapshotAsync(string rootId, bool forAction, int maxNodes, CancellationToken ct);
    Task<Dispatch> ActAsync(string stateId, string reference, string action, string? text, string idempotencyKey, CancellationToken ct);
}

/// <summary>
/// The three calls Belay Connect makes to NOCA's Computer Controller, on its accessibility lane only. The observing and the
/// acting credential are different principals to the controller, so a readback never rests on the state an action left.
/// </summary>
public sealed class NocaClient(HttpClient http, Func<string> observeToken, Func<string?> actToken) : INoca
{
    private const int MaxResponse = 32 * 1024 * 1024;

    public async Task<IReadOnlyList<NocaWindow>> WindowsAsync(bool forAction, int? processId, CancellationToken ct)
    {
        var data = await ReadAsync(HttpMethod.Get, "/accessibility/windows?limit=200" + (processId is { } pid ? $"&pid={pid}" : ""), null, Token(forAction), ct);
        // More windows than were listed: a second one like the target could be among them.
        if (Flag(data, "truncated")) throw new ProtocolException("too_many_windows");
        return [.. Array(data, "roots").Select(root => new NocaWindow(
            Text(root, "root_id") ?? throw Shape(), Int(root, "pid"), Text(root, "title") ?? "", Flag(root, "active"), Flag(root, "focused"),
            Bounds(root["bounds"] as JsonObject)))];
    }

    /// <summary>One spelling for a rectangle, whoever measured it.</summary>
    public static string Rectangle(double x, double y, double width, double height) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Math.Round(x)},{Math.Round(y)},{Math.Round(width)},{Math.Round(height)}");

    private static string Bounds(JsonObject? rect)
    {
        double Side(string name) => rect?[name] is JsonValue value && value.TryGetValue(out double side) ? side : double.NaN;
        return rect is null ? "" : Rectangle(Side("x"), Side("y"), Side("width"), Side("height"));
    }

    public async Task<NocaSnapshot> SnapshotAsync(string rootId, bool forAction, int maxNodes, CancellationToken ct)
    {
        var token = Token(forAction);
        var data = await ReadAsync(HttpMethod.Post, "/accessibility/snapshot", new JsonObject
        {
            ["scope"] = new JsonObject { ["type"] = "root", ["root_id"] = rootId },
            ["view"] = "tree", ["retain"] = true, ["max_nodes"] = maxNodes, ["max_depth"] = 40, ["deadline_ms"] = 10_000,
        }, token, ct);
        var state = data["state"] as JsonObject ?? throw Shape();
        var header = state["header"] as JsonObject ?? throw Shape();
        // The controller must answer about the window that was asked for.
        if (Text(header, "root_id") != rootId) throw Shape();
        var id = Text(header, "state_id") ?? throw Shape();
        var nodes = Array(state, "outline").Select(Node).ToList();
        var counts = state["counts"] as JsonObject ?? throw Shape();
        var kept = Int(counts, "retained_nodes") ?? throw Shape();
        // The outline is only the first 200 nodes, and the controller does not call that truncated. The rest is paged out of
        // the same retained state, so what is judged is still one moment of the window.
        if (nodes.Count < kept && nodes.Count > 0) nodes = [nodes[0], .. await RestAsync(id, nodes[0].Ref, kept, token, ct)];
        return new NocaSnapshot(
            id, nodes,
            Flag(state["truncation"] as JsonObject ?? throw Shape(), "truncated") || Int(counts, "truncated_nodes") is not 0
                || nodes.Count != kept);
    }

    private async Task<List<NocaNode>> RestAsync(string stateId, string root, int kept, string token, CancellationToken ct)
    {
        var nodes = new Dictionary<string, NocaNode>();
        string? cursor = null;
        for (var page = 0; page <= kept / 100 + 1; page++)
        {
            var body = new JsonObject { ["state_id"] = stateId, ["ref"] = root, ["depth"] = 100, ["max_nodes"] = 200 };
            if (cursor is not null) body["cursor"] = cursor;
            var data = await ReadAsync(HttpMethod.Post, "/accessibility/expand", body, token, ct);
            foreach (var node in Array(data, "nodes").Select(Node)) nodes.TryAdd(node.Ref, node);
            var next = data["page"] as JsonObject ?? throw Shape();
            if (Flag(next, "complete")) break;
            cursor = Text(next, "next_cursor") ?? throw Shape();
        }
        return [.. nodes.Values];
    }

    private string Token(bool forAction) =>
        forAction ? actToken() ?? throw new ProtocolException("act_not_granted") : observeToken();

    public async Task<Dispatch> ActAsync(
        string stateId, string reference, string action, string? text, string idempotencyKey, CancellationToken ct)
    {
        var token = actToken();
        if (token is null) return Dispatch.NotSent;
        var step = new JsonObject { ["action"] = action, ["target"] = new JsonObject { ["ref"] = reference } };
        if (action == "set_text") step["text"] = text ?? "";
        if (action == "set_value")
        {
            // The controller takes a number here and nothing that only looks like one.
            if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
                || !double.IsFinite(number)) return Dispatch.NotSent;
            step["value"] = number;
        }
        JsonObject data;
        try
        {
            data = await CallAsync(HttpMethod.Post, "/actions", new JsonObject
            {
                ["state_id"] = stateId, ["idempotency_key"] = idempotencyKey, ["deadline_ms"] = 10_000,
                // What came of it is read by our own reader: the controller need not read the whole window again.
                ["successor"] = false, ["actions"] = new JsonArray(step),
            }, token, ct);
        }
        catch (NocaRefused e)
        {
            // Only refusals the controller makes before it admits a transaction. A timeout, a restart, a conflict or an
            // internal error may come after the control was pressed.
            return BeforeAdmission.Contains(e.Code) ? Dispatch.NotSent : Dispatch.Unknown;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or ProtocolException or IOException)
        {
            return Dispatch.Unknown;
        }
        if (Array(data, "results").FirstOrDefault() is not { } result || result["execution"] is not JsonObject execution)
            return Dispatch.Unknown;
        var cleanup = Text(result["cleanup"] as JsonObject, "status");
        return Text(execution, "status") switch
        {
            "dispatched" when cleanup is "not_needed" or "completed" => Dispatch.Sent,
            // Refused or never run counts as not sent only when no native call began.
            "refused" or "not_dispatched" or "not_run" when !MayHaveStarted(execution) => Dispatch.NotSent,
            _ => Dispatch.Unknown,
        };
    }

    private static bool MayHaveStarted(JsonObject execution) =>
        execution["native_call_started"] is not JsonValue value || !value.TryGetValue(out bool started) || started;

    private static readonly HashSet<string> BeforeAdmission =
    [
        "invalid_request", "invalid_target", "authentication_required", "invalid_bearer", "scope_required", "policy_refused",
        "protected_target", "root_not_found", "state_not_found", "state_stale", "target_ambiguous", "target_gone", "state_expired",
        "native_look_stale", "wrong_service_instance", "root_gone", "validation_error", "unsupported_capability", "rate_limited",
        "resource_queue_full", "request_too_large", "unsupported_media_type",
    ];

    private sealed class NocaRefused(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }

    private async Task<JsonObject> ReadAsync(HttpMethod method, string path, JsonObject? body, string token, CancellationToken ct)
    {
        try
        {
            return await CallAsync(method, path, body, token, ct);
        }
        catch (NocaRefused)
        {
            throw new ProtocolException("controller_refused");
        }
    }

    private async Task<JsonObject> CallAsync(HttpMethod method, string path, JsonObject? body, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.Content.Headers.ContentLength > MaxResponse) throw Shape();
        JsonNode? root;
        try
        {
            root = await JsonNode.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        }
        catch (JsonException)
        {
            throw Shape();
        }
        if (root is not JsonObject envelope) throw Shape();
        if (response.IsSuccessStatusCode && Flag(envelope, "ok")) return envelope["data"] as JsonObject ?? throw Shape();
        throw new NocaRefused(Text(envelope["error"] as JsonObject, "code") ?? "");
    }

    private static NocaNode Node(JsonObject node) => new(
        Text(node, "ref") ?? throw Shape(), Text(node, "parent_ref"), Text(node, "role") ?? "", Field(node, "name"),
        Field(node, "value"), Field(node, "text"), Flag(node, "protected"),
        node["enabled"] is not JsonValue enabled || !enabled.TryGetValue(out bool on) || on,
        Strings(node, "actions"), Strings(node, "states"), Int(node, "depth") ?? 0);

    /// <summary>A field's value only when the controller says it is present; redacted or not collected is not "empty".</summary>
    private static string? Field(JsonObject node, string name) =>
        node[name] is JsonObject field && Text(field, "status") == "present" && !Flag(field, "truncated")
            ? field["value"] switch
            {
                JsonValue value when value.TryGetValue(out string? text) => text,
                JsonValue value => value.ToJsonString(),
                _ => null,
            }
            : null;

    private static IEnumerable<JsonObject> Array(JsonObject node, string name) =>
        node[name] is JsonArray items ? items.Select(item => item as JsonObject ?? throw Shape()) : throw Shape();

    private static string[] Strings(JsonObject node, string name) =>
        node[name] is JsonArray items ? [.. items.Select(item => item?.GetValue<string>() ?? throw Shape())] : [];

    private static string? Text(JsonObject? node, string name) =>
        node?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static int? Int(JsonObject node, string name) =>
        node[name] is JsonValue value && value.TryGetValue(out int number) ? number : null;

    private static bool Flag(JsonObject node, string name) =>
        node[name] is JsonValue value && value.TryGetValue(out bool flag) && flag;

    private static ProtocolException Shape() => new("controller_answer_invalid");
}

/// <summary>The screen as the controller's observing credential sees it: where there is no other reader (docs/VERIFICATION.md).</summary>
public sealed class NocaScreen(INoca noca) : IScreen
{
    public Task<IReadOnlyList<NocaWindow>> WindowsAsync(CancellationToken ct) => noca.WindowsAsync(false, null, ct);
    public Task FrontAsync(string windowId, CancellationToken ct) => Task.CompletedTask;
    public Task<NocaSnapshot> ReadAsync(string windowId, int maxNodes, CancellationToken ct) => noca.SnapshotAsync(windowId, false, maxNodes, ct);
}

/// <summary>NOCA as the hands: it reads the window for itself under its acting credential, and acts on what it read.</summary>
public sealed class NocaHands(INoca noca) : IHands
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _known = new();

    public async Task<NocaSnapshot> LookAsync(NocaWindow window, bool alone, int maxNodes, CancellationToken ct)
    {
        // Listing every window costs the controller over a second on Windows. Its name for a window does not change while the
        // window lives, so a match once made is used until the controller says otherwise.
        if (_known.TryGetValue(window.RootId, out var root))
        {
            try
            {
                return OpenLists.Once(await noca.SnapshotAsync(root, forAction: true, maxNodes, ct));
            }
            catch (ProtocolException e) when (e.Code == "controller_refused")
            {
                _known.TryRemove(window.RootId, out _);
            }
        }
        root = await SameWindowAsync(window, alone, ct);
        var grounds = OpenLists.Once(await noca.SnapshotAsync(root, forAction: true, maxNodes, ct));
        _known[window.RootId] = root;
        return grounds;
    }

    public async Task<Sending> ActAsync(string stateId, string reference, string action, string? text, string requestId, Grounds grounds, CancellationToken ct) =>
        new(await noca.ActAsync(stateId, reference, action, text, requestId, ct));

    /// <summary>
    /// The acting credential's own id for the window that was read. The two are matched by everything the controller says of a
    /// window, and must match one to one: two alike could be two charts.
    /// </summary>
    private async Task<string> SameWindowAsync(NocaWindow window, bool alone, CancellationToken ct)
    {
        var found = (await noca.WindowsAsync(true, window.ProcessId, ct)).Where(other => Alike(other, window)).ToList();
        if (!alone || found.Count > 1) throw new ProtocolException("window_ambiguous");
        return found.Count == 1 ? found[0].RootId : throw new ProtocolException("window_changed");
    }

    internal static bool Alike(NocaWindow one, NocaWindow other) =>
        one.ProcessId == other.ProcessId && one.Title == other.Title && one.Bounds == other.Bounds;
}
