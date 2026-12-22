using System.Net;
using System.Text.Json;
using BelayConnect.Core;
using BelayConnect.Listener;
using BelayConnect.Protocol;
using BelayConnect.Synthetic;

// The real endpoint (agent, command processor, HTTPS listener, IPC, executor, controller client) with a synthetic desktop,
// tunnel and store, for running against Belay's own API on any development machine. Never part of the installer.
// Reads one JSON object per line and answers with one: {"do": "enroll" | "status" | "sync" | "touch" | "resume" | "chart" | ...}.
var options = JsonDocument.Parse(args[0]).RootElement;
string Text(string name) => options.GetProperty(name).GetString()!;
var form = new PlainForm { PersonName = Text("name"), Dob = Text("dob") };
var person = new SyntheticPerson();
await using var noca = SyntheticNoca.Start(form);
await using var desktop = new DesktopLink(noca, person, new SyntheticLiveView(form));
var store = new MemoryStore();
var receipts = Path.Combine(Path.GetTempPath(), $"belay-connect-{Guid.NewGuid():N}.jsonl");
EndpointAgent? agent = null;
await using var made = agent = new EndpointAgent(
    store, new BackendClient(new HttpClient { BaseAddress = new Uri(Text("api")), Timeout = TimeSpan.FromSeconds(20) }), new SyntheticTunnel(),
    new CommandListener(options.GetProperty("port").GetInt32(), (envelope, ct) => agent!.CommandAsync(envelope, ct), IPAddress.Loopback),
    desktop, new TrustedClock(TimeProvider.System), TimeProvider.System,
    new UpdateVerifier(store, new Dictionary<string, byte[]>(), new Version(0, 1, 0)), receipts, "0.1.0");
await agent.ConsentAsync(true, default);

while (await Console.In.ReadLineAsync() is { } line)
{
    object answer;
    try
    {
        var ask = JsonDocument.Parse(line).RootElement;
        switch (ask.GetProperty("do").GetString())
        {
            case "enroll": answer = await agent.EnrollAsync("Front desk 2", default); break;
            case "sync": await agent.SyncAsync(default); answer = agent.Status(); break;
            case "touch": person.Touch(); agent.TakenOver(); answer = agent.Status(); break;
            case "resume": agent.Resume(); answer = agent.Status(); break;
            case "checked": agent.CheckedByPerson(); answer = agent.Status(); break;
            case "block":
                agent.BlockHere(ask.GetProperty("words").GetString() is { } words ? [new Block(Blocks.Words, words)] : []);
                answer = agent.Status();
                break;
            case "swallow": form.Swallows = ask.GetProperty("on").GetBoolean(); answer = agent.Status(); break;
            case "person": form.PersonName = ask.GetProperty("name").GetString()!; answer = agent.Status(); break;
            case "tamper":
                // Rewrites the computer's own record, as somebody with its files could.
                agent.Receipts!.Kept(long.MaxValue);
                agent.Receipts.Append("tampered", "ok", 0);
                agent.Receipts.Kept(long.MaxValue);
                agent.Receipts.Append("after", "ok", 0);
                answer = agent.Status();
                break;
            case "form": answer = new { note = form.Note, status = form.Status, acts = form.Acts }; break;
            case "quit": File.Delete(receipts); return 0;
            default: answer = agent.Status(); break;
        }
    }
    catch (Exception e) when (e is ProtocolException or HttpRequestException)
    {
        answer = new { problem = e.Message };
    }
    Console.WriteLine(JsonSerializer.Serialize(answer, answer.GetType(), Wire.Json));
}
File.Delete(receipts);
return 0;
