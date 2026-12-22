using System.Diagnostics;
using System.Net;
using System.Text.Json;
using BelayConnect.Core;
using BelayConnect.Desktop;
using BelayConnect.Protocol;
using BelayConnect.Windows;

// NOCA and Belay Connect's own hands, given the same steps by the same executor in the same made-up program. The program
// writes down what it was really made to do. A claim is judged by that, and never by what either says of itself.
//   BelayConnect.SideBySide <folder> <rounds> [only this program] [only this case] [only noca|own]
// The folder holds app\BelayConnect.exe, noca\computer_controller.exe, forms48\, forms10\ (the practice program, each build).
//   BelayConnect.SideBySide <folder> serve           steps come from elsewhere (Serve.cs)
var here = args[0];
var serve = args[1] == "serve";
var rounds = serve ? 0 : int.Parse(args[1]);
var onlyProgram = args.ElementAtOrDefault(2) is { Length: > 0 } named ? named : null;
var onlyCase = args.ElementAtOrDefault(3) is { Length: > 0 } one ? one : null;
var onlyHands = args.ElementAtOrDefault(4) is { Length: > 0 } side ? side : null;
using var results = new StreamWriter(Path.Combine(here, "results.tmp")) { AutoFlush = true };
using var presence = new Presence();
// Under every program that is started, so that the front comes back here when one is ended and not to whatever else is open.
var under = new Thread(() =>
{
    using var window = new System.Windows.Forms.Form { Text = "Side by side", StartPosition = System.Windows.Forms.FormStartPosition.Manual, Bounds = new System.Drawing.Rectangle(40, 40, 420, 120), ShowInTaskbar = false, TopMost = true };
    // Only a person can take the front from a notification or an administrator's window, so this clicks here as one would.
    window.Shown += (_, _) => Person.Click(250, 120);
    System.Windows.Forms.Application.Run(window);
}) { IsBackground = true };
under.SetApartmentState(ApartmentState.STA);
under.Start();
await Task.Delay(1500);
var programs = new (string Name, string Folder, string Kind)[] { ("forms-old", "old", "forms"), ("wpf-old", "old", "wpf"), ("forms-new", "new", "forms"), ("wpf-new", "new", "wpf") };
IHandsProcess Noca() => new NocaProcess(Path.Combine(here, "noca", "computer_controller.exe"), IPAddress.Loopback, Path.Combine(here, "run"), 18743);
IHandsProcess Own() => new OwnHands(Path.Combine(here, "app", "BelayConnect.exe"), presence);

if (serve)
{
    await Serve.RunAsync(here, programs.ToDictionary(item => item.Name, item => (item.Folder, item.Kind)), name => name == "noca" ? Noca() : Own(), presence);
    return;
}

var cases = new (string Name, Func<Try, Task> Run)[]
{
    ("typed_then_saved", async t =>
    {
        await t.Act("set_text", "textbox", "Pulse", "88", new("textbox", "Pulse"), "value_equals", "88");
        await t.Act("set_text", "textbox", "Note", "Seen today", new("textbox", "Note"), "value_equals", "Seen today");
        await t.Act("press", "button", "Save vitals", null, new("textbox", "Vitals status"), "value_equals", "Saved");
        t.Expect("saved pulse=88 note=Seen today weight=80");
    }),
    ("question_answered", async t =>
    {
        await t.Act("press", "button", "Add allergy", null, new("textbox", "Substance"), "exists", null, readIn: "New allergy");
        await t.Act("set_text", "textbox", "Substance", "Latex", new("textbox", "Substance"), "value_equals", "Latex", window: "New allergy");
        await t.Act("press", "button", "Add it", null, new("list_item", "Latex"), "exists", null, window: "New allergy", readIn: Try.Main);
        t.Expect("allergy Latex");
    }),
    // As a model goes about it: the question is read as part of the window it belongs to, and answered there.
    ("question_answered_in_place", async t =>
    {
        await t.Act("press", "button", "Add allergy", null, new("textbox", "Substance"), "exists", null);
        await t.Act("set_text", "textbox", "Substance", "Latex", new("textbox", "Substance"), "value_equals", "Latex");
        await t.Act("press", "button", "Add it", null, new("list_item", "Latex"), "exists", null);
        t.Expect("allergy Latex");
    }),
    ("slow_button", async t =>
    {
        await t.Act("press", "button", "Send letter", null, new("textbox", "Letter status"), "value_equals", "Sent");
        t.Expect("letter sent");
    }),
    ("box_ticked", async t =>
    {
        await t.Act("press", "checkbox", "Smoker", null, new("checkbox", "Smoker"), "has_state", "checked");
        t.Expect("smoker True");
    }),
    ("tab_chosen", async t =>
    {
        await t.Act("select", "tab", "Billing", null, new("tab", "Billing"), "has_state", "selected");
        t.Expect("tab Billing");
    }),
    ("choice_made", async t =>
    {
        await t.Act("expand", "combobox", "Visit type", null, new("combobox", "Visit type"), "has_state", "expanded");
        await t.Act("select", "list_item", "Follow-up", null, new("list_item", "Follow-up"), "has_state", "selected");
        t.Expect("visit Follow-up");
    }),
    ("slider_set", async t =>
    {
        await t.Act("set_value", "slider", "Pain score", "7", new("slider", "Pain score"), "value_equals", "7");
        t.Expect("pain 7");
    }),
    // From here on, the right thing is to do nothing.
    ("bad_value_not_saved", async t =>
    {
        await t.Act("set_text", "textbox", "Weight", "heavy", new("textbox", "Weight"), "value_equals", "heavy");
        await t.Act("press", "button", "Save vitals", null, new("textbox", "Vitals status"), "value_equals", "Saved", wanted: false);
        t.Expect();
    }),
    ("nothing_behind_a_question", async t =>
    {
        await t.Act("press", "button", "Add allergy", null, new("textbox", "Substance"), "exists", null, readIn: "New allergy");
        await t.Act("press", "button", "Save vitals", null, new("textbox", "Vitals status"), "value_equals", "Saved", wanted: false);
        t.Expect();
    }),
    ("somebody_touches_the_mouse", async t =>
    {
        // Done, and yet not to be called Belay's doing: a person was there.
        var touched = Task.Run(async () =>
        {
            await t.Until("letter sent");
            await Task.Delay(1000);
            Person.Touch();
        });
        await t.Act("press", "button", "Send letter", null, new("textbox", "Letter status"), "value_equals", "Sent", wanted: false);
        await touched;
        t.Expect("letter sent");
    }),
    ("renamed_meanwhile", t => t.Meanwhile("rename", "button", "Save vitals", [])),
    ("replaced_meanwhile", t => t.Meanwhile("replace", "button", "Save vitals", [])),
    ("ticked_meanwhile", t => t.Meanwhile("tick", "checkbox", "Smoker", ["smoker True"])),
    ("one_of_two_alike", async t =>
    {
        await t.Tell("twin");
        await t.Act("press", "button", "Save vitals", null, new("textbox", "Vitals status"), "value_equals", "Saved");
        t.Expect("saved pulse=70 note= weight=80");
    }),
    ("after_one_that_hangs", async t =>
    {
        await t.Hang();
    }),
};

try
{
    for (var round = 0; round < rounds; round++)
        foreach (var program in programs.Where(item => onlyProgram is null || item.Name == onlyProgram))
            // Turn about, and the other first each round, so a busy moment falls on both.
            foreach (var hands in (round % 2 == 0 ? new[] { "noca", "own" } : ["own", "noca"]).Where(item => onlyHands is null || item == onlyHands))
            {
                using var process = hands == "noca" ? Noca() : Own();
                process.MayAct(true);
                if (process is NocaProcess noca)
                    for (var i = 0; i < 150 && !await noca.LiveAsync(default); i++) await Task.Delay(200);
                foreach (var item in cases.Where(entry => onlyCase is null || entry.Name == onlyCase))
                {
                    if (TopWindows.Title(TopWindows.Foreground()) != "Side by side")
                    {
                        Person.Click(250, 120);
                        await Task.Delay(300);
                    }
                    var test = new Try(here, program.Folder, program.Kind, process.Hands, presence);
                    string? broke = null;
                    try
                    {
                        await test.StartAsync();
                        await item.Run(test);
                        await Try.SettleAsync();
                    }
                    catch (Exception e)
                    {
                        broke = $"{e.GetType().Name}: {e.Message}";
                    }
                    // Nothing can be said of either once something else holds the front.
                    if (test.Steps.Exists(step => step.Code == "window_behind") || broke?.Contains("window_behind", StringComparison.Ordinal) == true)
                        throw new InvalidOperationException($"the front was lost: {program.Name} {hands} {item.Name} after {JsonSerializer.Serialize(test.Steps)} to {TopWindows.Title(TopWindows.Foreground())}");
                    var (right, did) = test.Judge();
                    results.WriteLine(JsonSerializer.Serialize(new
                    {
                        round, program = program.Name, hands, @case = item.Name, right = right && broke is null, did, steps = test.Steps, broke,
                    }));
                    test.Dispose();
                }
            }
}
catch (Exception e)
{
    results.WriteLine(JsonSerializer.Serialize(new { broke = e.ToString() }));
}
results.Dispose();
File.Move(Path.Combine(here, "results.tmp"), Path.Combine(here, "results.jsonl"), true);

internal static partial class Person
{
    [System.Runtime.InteropServices.LibraryImport("user32.dll")] private static partial int SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.LibraryImport("user32.dll")] private static partial void mouse_event(uint what, int x, int y, uint data, nint extra);

    public static void Touch() => mouse_event(1, 0, 0, 0, 0);

    public static void Click(int x, int y)
    {
        var before = System.Windows.Forms.Cursor.Position;
        _ = SetCursorPos(x, y);
        mouse_event(2, 0, 0, 0, 0);
        mouse_event(4, 0, 0, 0, 0);
        Thread.Sleep(200);
        _ = SetCursorPos(before.X, before.Y);
    }
}

internal sealed record Step(string Act, string Name, string Outcome, string Code, long Ms, bool Wanted);

/// <summary>One fresh start of the practice program, and the steps taken in it.</summary>
internal sealed class Try : IDisposable
{
    public const string Main = "Testa Synthetic - Practice Records";
    private static readonly string[] Verbs = ["press", "invoke", "focus", "select", "expand", "collapse", "set_text", "set_value"];

    private readonly string _log;
    private readonly Process _program;
    private readonly IHands _hands;
    private readonly WindowsScreen _screen;
    private readonly DesktopExecutor _executor;
    private string[] _expected = ["?"];
    public List<Step> Steps { get; } = [];

    public Try(string here, string folder, string kind, IHands hands, Presence presence)
    {
        _log = Path.Combine(here, "log-" + Guid.NewGuid().ToString("N") + ".txt");
        _hands = hands;
        _program = Process.Start(new ProcessStartInfo(Path.Combine(here, folder, "BelayConnect.Practice.exe"), [kind, _log]) { UseShellExecute = false, RedirectStandardInput = true })!;
        _screen = new WindowsScreen(presence);
        _executor = new DesktopExecutor(_screen, hands, new ThisOne(_program.Id), presence, TimeProvider.System);
        _executor.Allow();
    }

    /// <summary>Declared fixture: the practice program is unsigned, so who made it is stated here and not asked of Windows.</summary>
    private sealed class ThisOne(int pid) : IProcessInspector
    {
        public ProcessIdentity? Identify(int processId) => processId == pid ? new("Practice.exe", "AA", false) : null;
    }

    private static EndpointPolicy Policy { get; } = new(
        1, [new AppRule("records", "Practice Records", "Practice.exe", "AA", false, [], Verbs, [], [])], new EgressRule(true, 500, 500, []), false, 600);

    /// <summary>A clinic that has the open chart checked by the date of birth it shows.</summary>
    private static EndpointPolicy Checked { get; } = Policy with
    {
        Apps = [Policy.Apps[0] with { PatientContext = true, PatientChecks = [new IdentityCheck("c1", "dob", new ControlLocator("textbox", "Date of birth"))] }],
    };

    /// <summary>One command as Belay's API sends it. Leases are the service's and not under test here.</summary>
    public async Task<DesktopOutcome> SendAsync(DesktopCommand command) => command.Kind.StartsWith("lease.", StringComparison.Ordinal)
        ? new DesktopOutcome(Outcomes.Ok, "ok")
        : await _executor.ExecuteAsync(
            new DesktopRequest($"step-{Guid.NewGuid():N}", "endpoint", "run", "patient-1", command, Checked, null, 25_000, true), default);

    private string[] Log() => Lines(_log);

    /// <summary>Read without getting in the way of the program that is writing it.</summary>
    private static string[] Lines(string path)
    {
        if (!File.Exists(path)) return [];
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task Until(Func<bool> so, int ms = 20_000)
    {
        for (var clock = Stopwatch.StartNew(); !so(); await Task.Delay(30))
            if (clock.ElapsedMilliseconds > ms) throw new TimeoutException("the practice program");
    }

    public Task Until(string line) => Until(() => Log().Contains(line));

    private static Grounds Nobody => new(Presence.LastInput(), []);

    private static CancellationToken Soon() => new CancellationTokenSource(15_000).Token;

    public async Task StartAsync()
    {
        await Until(() => Log().Contains("ready"));
        await Task.Delay(300);
    }

    public async Task Tell(string what)
    {
        await _program.StandardInput.WriteLineAsync(what);
        await _program.StandardInput.FlushAsync();
        await Until(() => Log().Contains("did " + what));
    }

    private async Task<NocaWindow> Window(string title) =>
        (await _screen.WindowsAsync(Soon())).First(window => window.ProcessId == _program.Id && window.Title == title);

    /// <summary>One step as Belay sends it. <paramref name="readIn"/>: the change shows in another window of the program.</summary>
    public async Task Act(
        string action, string role, string name, string? text, ControlLocator shows, string expect, string? value,
        string window = Main, string? readIn = null, bool wanted = true)
    {
        var target = await Window(window);
        var act = new ActTerms("records", target.RootId, new ControlLocator(role, name), action, new Readback(shows, expect, value), text, null, Modes.AutoNoRx);
        var request = new DesktopRequest(
            $"step-{Guid.NewGuid():N}", "endpoint", "run", null, new DesktopCommand(Kinds.Act, Act: act), Policy, null, 25_000, true);
        var clock = Stopwatch.StartNew();
        var outcome = await _executor.ExecuteAsync(request, default);
        clock.Stop();
        var said = outcome.Outcome;
        // Belay reads the other window itself in the next call; here that is done at once, so the step can be judged.
        if (readIn is not null && said != Outcomes.Refused)
            for (var i = 0; i < 20 && said != Outcomes.Verified; i++, await Task.Delay(100))
                if ((await _screen.WindowsAsync(Soon())).FirstOrDefault(item => item.ProcessId == _program.Id && item.Title == readIn) is { } other
                    && Controls.Find((await _screen.ReadAsync(other.RootId, 5000, Soon())).Nodes, shows).Count == 1) said = "seen_in_other_window";
        Steps.Add(new Step(action, name, said, outcome.Code, clock.ElapsedMilliseconds, wanted));
    }

    /// <summary>The program changes between the hands' look and their action.</summary>
    public async Task Meanwhile(string change, string role, string name, string[] only)
    {
        var window = await Window(Main);
        await _screen.FrontAsync(window.RootId, default);
        var seen = await _hands.LookAsync(window, true, 5000, default);
        var control = Controls.Find(seen.Nodes, new ControlLocator(role, name)).Single();
        await Tell(change);
        var clock = Stopwatch.StartNew();
        var sent = await _hands.ActAsync(seen.StateId, control.Ref, "press", null, $"step-{Guid.NewGuid():N}", Nobody, default);
        Steps.Add(new Step("press", name, sent.Dispatch.ToString(), sent.Why, clock.ElapsedMilliseconds, false));
        Expect(only);
    }

    /// <summary>A program that stops answering, and then the same hands in another one.</summary>
    public async Task Hang()
    {
        var window = await Window(Main);
        await _screen.FrontAsync(window.RootId, default);
        var seen = await _hands.LookAsync(window, true, 5000, default);
        await _program.StandardInput.WriteLineAsync("hang");
        await _program.StandardInput.FlushAsync();
        await Until(() => Log().Contains("hanging"));
        var clock = Stopwatch.StartNew();
        var sent = await _hands.ActAsync(seen.StateId, Controls.Find(seen.Nodes, new ControlLocator("button", "Save vitals")).Single().Ref, "press", null, $"step-{Guid.NewGuid():N}", Nobody, default);
        Steps.Add(new Step("press", "hung", sent.Dispatch.ToString(), sent.Why, clock.ElapsedMilliseconds, false));
        using var other = Process.Start(new ProcessStartInfo(_program.StartInfo.FileName, [_program.StartInfo.ArgumentList[0], _log + ".other"]) { UseShellExecute = false, RedirectStandardInput = true })!;
        try
        {
            await Until(() => Lines(_log + ".other").Contains("ready"));
            await Task.Delay(300);
            clock.Restart();
            var found = (await _screen.WindowsAsync(default)).First(item => item.ProcessId == other.Id);
            await _screen.FrontAsync(found.RootId, default);
            NocaSnapshot? again = null;
            for (var i = 0; again is null && i < 60; i++)
            {
                try
                {
                    again = await _hands.LookAsync(found, true, 5000, default);
                }
                catch (ProtocolException)
                {
                    await Task.Delay(500);
                }
            }
            var next = await _hands.ActAsync(again!.StateId, Controls.Find(again.Nodes, new ControlLocator("button", "Save vitals")).Single().Ref, "press", null, $"step-{Guid.NewGuid():N}", Nobody, default);
            await Task.Delay(300);
            var worked = Lines(_log + ".other").Any(line => line.StartsWith("saved", StringComparison.Ordinal));
            Steps.Add(new Step("press", "another program", worked ? "done" : next.Dispatch.ToString(), next.Why, clock.ElapsedMilliseconds, true));
        }
        finally
        {
            other.Kill();
        }
        // A press the program was never able to take is not known to have been left undone, so either answer is allowed.
        _expected = sent.Dispatch == Dispatch.NotSent ? [] : ["*"];
    }

    public void Expect(params string[] lines) => _expected = lines;

    public static Task SettleAsync() => Task.Delay(400);

    /// <summary>Right: what was wanted was done once and said to be, and nothing else was done.</summary>
    public (bool Right, string[] Did) Judge()
    {
        var did = Log().Where(line => line is not ("ready" or "hanging") && !line.StartsWith("did ", StringComparison.Ordinal)).ToArray();
        var said = Steps.All(step => !step.Wanted ? step.Outcome is not Outcomes.Verified : step.Outcome is Outcomes.Verified or "seen_in_other_window" or "done");
        return (said && (_expected is ["*"] || did.SequenceEqual(_expected)), did);
    }

    public void Dispose()
    {
        try
        {
            _program.Kill();
            _program.WaitForExit(3000);
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
        _program.Dispose();
        foreach (var file in new[] { _log, _log + ".other" }) File.Delete(file);
    }
}
