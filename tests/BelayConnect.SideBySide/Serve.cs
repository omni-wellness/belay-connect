using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using BelayConnect.Core;
using BelayConnect.Protocol;
using BelayConnect.Windows;

/// <summary>
/// The practice program and either hands, one command at a time, for whoever chooses the steps: tests/agent/windows.py puts a
/// model there. It listens on this computer alone, and only the made-up program can be reached through it.
///   {"op":"web","name":"a","address":"https://...","left":0}   then "web":"a" beside "send" (Web.cs)
///   {"op":"person","text":"..."}                                 what the person at the computer types themselves, then Enter
///   {"op":"reset","program":"wpf-new","hands":"own"}   {"op":"send","command":{...}}   {"op":"state"}   {"op":"quit"}
/// </summary>
internal static class Serve
{
    private const int Port = 18744;

    public static async Task RunAsync(string here, IReadOnlyDictionary<string, (string Folder, string Kind)> programs, Func<string, IHandsProcess> start, Presence presence)
    {
        var (hands, named, test) = ((IHandsProcess?)null, "", (Try?)null);
        var utf8 = new UTF8Encoding(false);
        var webs = new Dictionary<string, Web>();
        using var door = new TcpListener(IPAddress.Loopback, Port);
        door.Start();
        for (var on = true; on;)
        {
            using var caller = await door.AcceptTcpClientAsync();
            caller.NoDelay = true;
            var stream = caller.GetStream();
            using var asks = new StreamReader(stream, utf8, leaveOpen: true);
            await using var answers = new StreamWriter(stream, utf8, leaveOpen: true) { AutoFlush = true };
            try
            {
                while (on && await asks.ReadLineAsync() is { } line)
                {
                    object answer;
                    try
                    {
                        var ask = JsonDocument.Parse(line).RootElement;
                        switch (ask.GetProperty("op").GetString())
                        {
                            case "reset":
                                test?.Dispose();
                                var wanted = ask.GetProperty("hands").GetString()!;
                                if (named != wanted)
                                {
                                    hands?.Dispose();
                                    (hands, named) = (start(wanted), wanted);
                                    hands.MayAct(true);
                                    if (hands is NocaProcess noca)
                                        for (var i = 0; i < 150 && !await noca.LiveAsync(default); i++) await Task.Delay(200);
                                }
                                if (TopWindows.Title(TopWindows.Foreground()) != "Side by side") Person.Click(250, 120);
                                await Task.Delay(300);
                                var (folder, kind) = programs[ask.GetProperty("program").GetString()!];
                                test = new Try(here, folder, kind, hands!.Hands, presence);
                                await test.StartAsync();
                                answer = new { ok = true };
                                break;
                            case "web":
                                if (hands is null)
                                {
                                    (hands, named) = (start("own"), "own");
                                    hands.MayAct(true);
                                }
                                var web = ask.GetProperty("name").GetString()!;
                                if (webs.Remove(web, out var before)) before.Dispose();
                                Person.Click(250, 120);
                                await Task.Delay(300);
                                webs[web] = new Web(here, web, ask.GetProperty("address").GetString()!, ask.GetProperty("left").GetInt32(), hands.Hands, presence, !ask.TryGetProperty("bar", out _));
                                answer = new { ok = true };
                                break;
                            case "person":
                                webs[ask.GetProperty("web").GetString()!].Front();
                                await Task.Delay(300);
                                System.Windows.Forms.SendKeys.SendWait(ask.GetProperty("text").GetString()! + "{ENTER}");
                                answer = new { front = TopWindows.Title(TopWindows.Foreground()) };
                                break;
                            case "send":
                                var clock = Stopwatch.StartNew();
                                var command = ask.GetProperty("command").Deserialize<DesktopCommand>(Wire.Json)!;
                                var outcome = ask.TryGetProperty("web", out var which) ? await webs[which.GetString()!].SendAsync(command) : await test!.SendAsync(command);
                                answer = new { ms = clock.ElapsedMilliseconds, result = outcome };
                                break;
                            case "state":
                                answer = new { state = new { acts = test?.Judge().Did ?? [] } };
                                break;
                            default:
                                (on, answer) = (false, new { ok = true });
                                break;
                        }
                    }
                    catch (Exception e)
                    {
                        answer = new { error = e is ProtocolException refused ? refused.Code : e.GetType().Name, detail = e.Message };
                    }
                    var said = JsonSerializer.Serialize(answer, Wire.Json);
                    await File.AppendAllTextAsync(Path.Combine(here, "serve.log"), $"{DateTime.Now:HH:mm:ss.fff} {line[..Math.Min(160, line.Length)]}\n    {said[..Math.Min(240, said.Length)]}\n");
                    await answers.WriteLineAsync(said);
                }
            }
            catch (IOException)
            {
                // The other end went away. The next one starts afresh.
            }
        }
        foreach (var web in webs.Values) web.Dispose();
        test?.Dispose();
        hands?.Dispose();
    }
}
