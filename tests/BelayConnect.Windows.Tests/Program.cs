using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using BelayConnect.Core;
using BelayConnect.Protocol;
using BelayConnect.Windows;

// Checks against real Windows, as an ordinary program: no service, driver, firewall rule or setting is installed or changed.
// Usage: BelayConnect.Windows.Tests <folder with wireguard.dll and computer_controller.exe>
if (args is ["--pipe", var pipeName, var expectedPid])
{
    try
    {
        await using var pipe = await Pipes.ConnectAsync(new CancellationTokenSource(5000).Token, pipeName, () => int.Parse(expectedPid));
        await using var peer = new IpcPeer(pipe, (_, _, _) => Task.FromResult<object?>(null));
        _ = peer.RunAsync(CancellationToken.None);
        Console.WriteLine((await peer.AskAsync<Answer>("hello", null, new CancellationTokenSource(5000).Token)).Yes ? "answered" : "no");
    }
    catch (Exception e)
    {
        Console.WriteLine(e is UnauthorizedAccessException ? "wrong_server" : e.GetType().Name);
    }
    return 0;
}

var vendor = args[0];
var work = Path.Combine(Path.GetTempPath(), "belay-connect-check-" + Guid.NewGuid().ToString("N"));
var (failed, notRun) = (0, 0);
// Over ssh this is session 0 and a network logon. The pipe turns such a caller away and the controller will not start.
var interactive = Process.GetCurrentProcess().SessionId != 0;
async Task Check(string name, Func<Task<bool>> run, bool needsDesktop = false)
{
    if (needsDesktop && !interactive)
    {
        notRun++;
        Console.WriteLine($"NOT RUN {name} (needs a signed-in desktop)");
        return;
    }
    string result;
    try
    {
        result = await run() ? "pass" : "FAIL";
    }
    catch (Exception e)
    {
        result = $"FAIL {e.GetType().Name}: {e.Message}";
    }
    if (result != "pass") failed++;
    Console.WriteLine($"{result,-6} {name}");
}

await Check("a secret opens only under its own name and only this account may open its folder", () =>
{
    var store = new DpapiStore(work);
    store.Write("one", [1, 2, 3]);
    File.Copy(Path.Combine(work, "one.bin"), Path.Combine(work, "two.bin"));
    var moved = false;
    try { store.Read("two"); } catch (CryptographicException) { moved = true; }
    var rules = new DirectoryInfo(work).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
    using var me = WindowsIdentity.GetCurrent();
    var file = File.ReadAllBytes(Path.Combine(work, "one.bin"));
    return Task.FromResult(store.Read("one")!.SequenceEqual(new byte[] { 1, 2, 3 }) && moved && file.Length > 32
        && rules.Count == 1 && rules[0].IdentityReference.Equals(me.User));
});

await Check("the shipped WireGuard and controller files are the pinned ones, and a changed one is refused", () =>
{
    using (Components.Open("wireguard", Path.Combine(vendor, "wireguard.dll"))) { }
    using (Components.Open("noca", Path.Combine(vendor, "computer_controller.exe"))) { }
    var changed = Path.Combine(work, "wireguard.dll");
    File.WriteAllBytes(changed, [.. File.ReadAllBytes(Path.Combine(vendor, "wireguard.dll")), 0]);
    try { Components.Open("wireguard", changed).Dispose(); return Task.FromResult(false); }
    catch (InvalidOperationException) { return Task.FromResult(true); }
});

await Check("wireguard.dll is signed by its publisher and a Belay build is reported as unsigned", () =>
{
    var wireguard = Authenticode.Publisher(Path.Combine(vendor, "wireguard.dll"));
    Console.WriteLine($"       wireguard.dll publisher {wireguard}; computer_controller.exe publisher {Authenticode.Publisher(Path.Combine(vendor, "computer_controller.exe")) ?? "none"}");
    return Task.FromResult(wireguard is not null && Authenticode.Publisher(Environment.ProcessPath!) is null);
});

await Check("the pipe tells the installed app from another program, and the app tells the service from another process", async () =>
{
    var name = "BelayConnect.Check." + Guid.NewGuid().ToString("N");
    async Task<(bool App, bool Other, string Said)> Connect(int claimedServer)
    {
        await using var server = Pipes.Listen(name);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in new[] { "--pipe", name, claimedServer.ToString() }) start.ArgumentList.Add(argument);
        using var client = Process.Start(start)!;
        await server.WaitForConnectionAsync(new CancellationTokenSource(10000).Token);
        var session = Process.GetCurrentProcess().SessionId;
        var app = Pipes.IsDesktopApp(server, Environment.ProcessPath!, session, null);
        var other = Pipes.IsDesktopApp(server, @"C:\Windows\System32\notepad.exe", session, null);
        await using var peer = new IpcPeer(server, (_, _, _) => Task.FromResult<object?>(new Answer(true)));
        var run = peer.RunAsync(CancellationToken.None);
        var said = (await client.StandardOutput.ReadToEndAsync()).Trim();
        return (app, other, said);
    }
    var right = await Connect(Environment.ProcessId);
    var wrong = await Connect(4);
    Console.WriteLine($"       session {Process.GetCurrentProcess().SessionId}, app accepted {right.App}, said {right.Said} / {wrong.Said}");
    return right.App && !right.Other && right.Said == "answered" && wrong.Said == "wrong_server";
}, needsDesktop: true);

await Check("a second listener cannot take the pipe's name", async () =>
{
    var name = "BelayConnect.Check." + Guid.NewGuid().ToString("N");
    await using var first = Pipes.Listen(name);
    try { await using var second = Pipes.Listen(name); return false; }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
});

await Check("the real controller starts on one address, needs its credential, and acts only while allowed", async () =>
{
    int port;
    using (var probe = new TcpListener(IPAddress.Loopback, 0)) { probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; }
    var run = Path.Combine(work, "run");
    using var noca = new NocaProcess(Path.Combine(vendor, "computer_controller.exe"), IPAddress.Loopback, run, port);
    var listening = false;
    for (var i = 0; i < 120 && !listening; i++)
    {
        await Task.Delay(500);
        listening = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(end => end.Port == port);
        if (!noca.Running) throw new InvalidOperationException("controller exited");
    }
    var ends = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(end => end.Port == port).ToList();
    using var http = new HttpClient(new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true } });
    using var bare = await http.GetAsync($"https://127.0.0.1:{port}/accessibility/windows");
    var tokens = await File.ReadAllTextAsync(Directory.EnumerateFiles(run, "tokens", SearchOption.AllDirectories).Single());
    noca.MayAct(true);
    var both = (await File.ReadAllLinesAsync(Directory.EnumerateFiles(run, "tokens", SearchOption.AllDirectories).Single())).Length;
    // With no such state the controller must refuse before it admits anything; with the credential withdrawn, nothing is sent.
    var refused = await noca.Client.ActAsync("missing", "missing", "press", null, "check-1", default);
    noca.MayAct(false);
    var withdrawn = await noca.Client.ActAsync("missing", "missing", "press", null, "check-2", default);
    Console.WriteLine($"       listening on {string.Join(", ", ends)}; without a credential {(int)bare.StatusCode}; ready {await noca.LiveAsync(default)}; act {refused}/{withdrawn}");
    return listening && ends.All(end => end.Address.Equals(IPAddress.Loopback)) && bare.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
        && tokens.StartsWith("sha256:", StringComparison.Ordinal) && !tokens.Contains("act.semantic") && both == 2
        && refused == Dispatch.NotSent && withdrawn == Dispatch.NotSent;
}, needsDesktop: true);

await Check("ending the app ends the controller and removes its credentials", () => Task.FromResult(
    Process.GetProcessesByName("computer_controller").Length == 0
    && !Directory.EnumerateFiles(Path.Combine(work, "run"), "*", SearchOption.AllDirectories).Any()), needsDesktop: true);

Directory.Delete(work, recursive: true);
Console.WriteLine($"{failed} failed, {notRun} not run");
return failed;
