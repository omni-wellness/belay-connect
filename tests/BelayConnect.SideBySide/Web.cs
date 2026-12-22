using System.Diagnostics;
using BelayConnect.Core;
using BelayConnect.Desktop;
using BelayConnect.Protocol;
using BelayConnect.Windows;

/// <summary>
/// Chrome with an empty profile of its own, to see how Belay Connect does in a program it was not made for. Only here: the app
/// refuses every browser (Sensitivity.NeverControlled), and no policy changes that. This runner says the window is of another
/// program, which is the one thing about it that is not real.
/// </summary>
internal sealed class Web : IDisposable
{
    private readonly Process _chrome;
    private readonly DesktopExecutor _executor;
    private static readonly string[] Verbs = ["press", "invoke", "focus", "select", "expand", "collapse", "set_text"];

    public Web(string here, string name, string address, int left, IHands hands, Presence presence)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe")) { UseShellExecute = false };
        foreach (var argument in new[]
        {
            $"--user-data-dir={Path.Combine(here, "chrome-" + name)}", "--no-first-run", "--no-default-browser-check", "--disable-sync", "--mute-audio",
            "--force-renderer-accessibility", "--disable-backgrounding-occluded-windows", "--disable-renderer-backgrounding",
            $"--window-position={left},20", "--window-size=960,980", "--app=" + address,
        }) start.ArgumentList.Add(argument);
        _chrome = Process.Start(start)!;
        _executor = new DesktopExecutor(new WindowsScreen(presence), hands, new Declared(_chrome.Id), presence, TimeProvider.System);
        _executor.Allow();
    }

    private sealed class Declared(int pid) : IProcessInspector
    {
        public ProcessIdentity? Identify(int processId) => processId == pid ? new("Showdown.exe", "AA", false) : null;
    }

    private static EndpointPolicy Policy { get; } = new(
        1, [new AppRule("records", "Showdown", "Showdown.exe", "AA", false, [], Verbs, [], [])], new EgressRule(true, 500, 500, []), false, 3600);

    public void Front()
    {
        if (TopWindows.All().Find(window => window.ProcessId == _chrome.Id) is { } window) TopWindows.Front(window.Handle);
    }

    public async Task<DesktopOutcome> SendAsync(DesktopCommand command) => command.Kind.StartsWith("lease.", StringComparison.Ordinal)
        ? new DesktopOutcome(Outcomes.Ok, "ok")
        : await _executor.ExecuteAsync(new DesktopRequest($"step-{Guid.NewGuid():N}", "endpoint", "run", null, command, Policy, null, 25_000, true), default);

    public void Dispose()
    {
        try
        {
            _chrome.Kill(entireProcessTree: true);
            _chrome.WaitForExit(5000);
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
        _chrome.Dispose();
    }
}
