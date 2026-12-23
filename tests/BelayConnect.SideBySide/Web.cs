using System.Diagnostics;
using BelayConnect.Core;
using BelayConnect.Desktop;
using BelayConnect.Protocol;
using BelayConnect.Windows;

/// <summary>
/// Chrome with an empty profile of its own, to see how Belay Connect does in a program it was not made for. It is known by its
/// real file name and its real publisher's certificate, as an administrator would allow it, and its address bar is on the list of
/// what is never pressed. Without <c>app</c> there is an address bar to try that on.
/// </summary>
internal sealed class Web : IDisposable
{
    private readonly Process _chrome;
    private readonly DesktopExecutor _executor;
    private readonly EndpointPolicy _policy;
    private static readonly string[] Verbs = ["press", "invoke", "focus", "select", "expand", "collapse", "set_text"];

    public Web(string here, string name, string address, int left, IHands hands, Presence presence, bool app)
    {
        var chrome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe");
        _policy = Policy(Authenticode.Publisher(chrome) ?? throw new InvalidOperationException("Chrome is not signed"));
        var start = new ProcessStartInfo(chrome) { UseShellExecute = false };
        foreach (var argument in new[]
        {
            $"--user-data-dir={Path.Combine(here, "chrome-" + name)}", "--no-first-run", "--no-default-browser-check", "--disable-sync", "--mute-audio",
            "--force-renderer-accessibility", "--disable-backgrounding-occluded-windows", "--disable-renderer-backgrounding",
            $"--window-position={left},20", "--window-size=960,980", app ? "--app=" + address : address,
        }) start.ArgumentList.Add(argument);
        _chrome = Process.Start(start)!;
        _executor = new DesktopExecutor(new WindowsScreen(presence), hands, new ProcessInspector(), presence, TimeProvider.System);
        _executor.Allow();
    }

    private static EndpointPolicy Policy(string publisher) => new(
        1, [new AppRule("records", "Showdown", "chrome.exe", publisher, false, [], Verbs, [], [new ControlLocator("button", "Address and search bar")])],
        new EgressRule(true, 500, 500, []), false, 3600);

    public void Front()
    {
        if (TopWindows.All().Find(window => window.ProcessId == _chrome.Id) is { } window) TopWindows.Front(window.Handle);
    }

    public async Task<DesktopOutcome> SendAsync(DesktopCommand command) => command.Kind.StartsWith("lease.", StringComparison.Ordinal)
        ? new DesktopOutcome(Outcomes.Ok, "ok")
        : await _executor.ExecuteAsync(new DesktopRequest($"step-{Guid.NewGuid():N}", "endpoint", "run", null, command, _policy, null, 25_000, true), default);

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
