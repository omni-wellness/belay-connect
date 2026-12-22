using System.Diagnostics;
using System.Text.Json;
using BelayConnect.Bench;
using BelayConnect.Core;
using BelayConnect.Protocol;
using BelayConnect.Synthetic;

// One JSON request a line on stdin, one JSON answer a line on stdout. Belay's side of the tunnel is here (signing, ids,
// sequence); what it reaches is the endpoint's own processor, IPC, executor and controller client, over HTTP to a controller.
//   {"op":"reset","scenario":"normal|wrong_patient|swallows","ms_per_node":0.85}   {"op":"send","command":{...}}   {"op":"state"}
// Arguments, optional: the address of a real controller and its two tokens. Then "state" is empty.

var belay = new SigningKey(Enumerable.Repeat((byte)7, 32).ToArray());
Session? session = null;
while (await Console.In.ReadLineAsync() is { } line)
{
    object answer;
    try
    {
        var request = JsonDocument.Parse(line).RootElement;
        switch (request.GetProperty("op").GetString())
        {
            case "reset":
                if (session is not null) await session.DisposeAsync();
                session = Session.Start(
                    belay, request.TryGetProperty("scenario", out var scenario) ? scenario.GetString()! : "normal",
                    request.TryGetProperty("ms_per_node", out var ms) ? ms.GetDouble() : 0, args);
                answer = new { ok = true };
                break;
            case "send":
                answer = await session!.SendAsync(request.GetProperty("command").Deserialize<DesktopCommand>(Wire.Json)!);
                break;
            default:
                answer = new { session!.Records.Tab, state = session.Records.State(), walks = session.Noca?.Walks };
                break;
        }
    }
    catch (Exception e) when (e is JsonException or ProtocolException or KeyNotFoundException)
    {
        answer = new { error = e is ProtocolException refused ? refused.Code : "malformed", detail = e.Message };
    }
    Console.WriteLine(JsonSerializer.Serialize(answer, answer.GetType(), Wire.Json));
}
if (session is not null) await session.DisposeAsync();

internal sealed class Session : IAsyncDisposable
{
    private readonly SigningKey _belay;
    private readonly SigningKey _device = new(Enumerable.Repeat((byte)3, 32).ToArray());
    private readonly CommandProcessor _processor;
    private readonly DesktopLink _desktop;
    private readonly string _receipts = Path.Combine(Path.GetTempPath(), $"belay-bench-{Guid.NewGuid():N}.jsonl");
    private long _seq;
    public Records Records { get; } = new();
    public SyntheticNoca? Noca { get; }

    private Session(SigningKey belay, string scenario, double msPerNode, string[] real)
    {
        _belay = belay;
        if (scenario == "wrong_patient") (Records.Name, Records.Mrn, Records.Dob) = ("Other Example", "SYN-000777", "07/08/1971");
        Records.Swallows = scenario == "swallows";
        (Records.Sticky, Records.Stamped) = (scenario == "sticky", scenario == "stamped");
        if (scenario == "noted") Records.Fields["Note"] = "Seen today. Sleep improved.";
        var person = new SyntheticPerson();
        if (real.Length == 3)
        {
#pragma warning disable CA5359 // A disposable controller on this machine, with a certificate made a moment ago.
            var trusting = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
#pragma warning restore CA5359
            _desktop = new DesktopLink(new HttpClient(trusting) { BaseAddress = new Uri(real[0]) }, () => real[1], () => real[2], new AnyProcess(), person);
        }
        else
        {
            Noca = SyntheticNoca.Start(Records);
            Noca.MsPerNode = msPerNode;
            _desktop = new DesktopLink(Noca, person);
        }
        var clock = new TrustedClock(TimeProvider.System);
        clock.Set(Now, clock.Mark());
        var store = new MemoryStore();
        var keys = new Dictionary<string, byte[]> { [belay.KeyId] = belay.PublicKey };
        var policy = new EndpointPolicy(
            1,
            [new AppRule(
                "records", "Synthetic Records", "SyntheticRecords.exe", SyntheticEhr.Publisher, true,
                new Dictionary<string, ControlLocator>
                {
                    ["mrn"] = new(real.Length == 3 ? "text" : "edit", "MRN", "Patient"),
                    ["dob"] = new(real.Length == 3 ? "text" : "edit", "Date of birth", "Patient"),
                },
                ["set_text", "press", "focus", "select", "expand"], [], [])],
            new EgressRule(true, 500, 500, []), false, 600);
        _processor = new CommandProcessor(
            new EndpointIdentity("ep_bench", "7"), clock, new LeaseBook(store),
            new ReceiptLog(store, _receipts, "ep_bench", "7", () => _device), store, _desktop, () => keys, () => keys, () => policy, () => _device);
    }

    public static Session Start(SigningKey belay, string scenario, double msPerNode, string[] real) => new(belay, scenario, msPerNode, real);
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public async Task<object> SendAsync(DesktopCommand command)
    {
        var started = Stopwatch.GetTimestamp();
        var answer = await _processor.ProcessAsync(_belay.Sign(Domains.Command, new CommandBody(
            1, "ep_bench", "7", "lease-1", ++_seq, Guid.NewGuid().ToString("N"), Now, Now + 50_000, command)), CancellationToken.None);
        var result = Wire.Decode<CommandResult>(Wire.UnB64(answer.Payload));
        return new { result, ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds };
    }

    public async ValueTask DisposeAsync()
    {
        await _desktop.DisposeAsync();
        if (Noca is not null) await Noca.DisposeAsync();
        _processor.Dispose();
        File.Delete(_receipts);
    }

    /// <summary>The disposable desktop runs one program, so whatever owns its window is that program.</summary>
    private sealed class AnyProcess : IProcessInspector
    {
        public ProcessIdentity? Identify(int processId) => new("SyntheticRecords.exe", SyntheticEhr.Publisher, false);
    }
}
