using System.Net;
using System.Reflection;
using System.ServiceProcess;
using System.Text.Json;
using BelayConnect.Core;
using BelayConnect.Listener;
using BelayConnect.Protocol;
using BelayConnect.Service;
using BelayConnect.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

if (args is ["--uninstalled"])
{
    // Run once by the installer as it removes the app. The keys go; the signed activity record stays for the clinic.
    Uninstall.Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Belay Connect", "Service"));
    return 0;
}

if (!WindowsServiceHelpers.IsWindowsService())
{
    Console.Error.WriteLine("Belay Connect runs as a Windows service. Open Belay Connect from the Start menu.");
    return 2;
}

var here = AppContext.BaseDirectory;
var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Belay Connect", "Service");
var version = Assembly.GetExecutingAssembly().GetName().Version!;
var release = Release.Load();
var publisher = Authenticode.Publisher(Environment.ProcessPath!);

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddEventLog(log => log.SourceName = ServiceProcess.Name);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

var store = new DpapiStore(data);
var desktop = new DesktopPipe(Path.Combine(here, Pipes.DesktopExecutable), publisher);
var tunnel = new WireGuardTunnel(Path.Combine(here, "wireguard.dll"));
var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
if (release.Pin is { } pin)
{
    // Set in builds for a private Belay that has no public certificate: that one certificate, and no other.
    handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
        certificate is not null && Digests.Sha256Hex(certificate.GetRawCertData()) == pin;
}
var http = new HttpClient(handler)
{
    BaseAddress = release.Api, Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 2 * 1024 * 1024,
};
EndpointAgent? agent = null;
var listener = new CommandListener(CommandListener.DefaultPort, (envelope, ct) => agent!.CommandAsync(envelope, ct));
var updates = new UpdateVerifier(store, release.UpdateKeys, new Version(version.Major, version.Minor, version.Build));
agent = new EndpointAgent(
    store, new BackendClient(http), tunnel, listener, desktop, new TrustedClock(TimeProvider.System), TimeProvider.System, updates,
    Path.Combine(data, "receipts.jsonl"), version.ToString(3));
desktop.Attach(agent, new Updater(updates, publisher, data));

builder.Services.AddSingleton(agent);
builder.Services.AddSingleton(desktop);
builder.Services.AddSingleton(tunnel);
builder.Services.AddHostedService<Worker>();
builder.Services.AddSingleton<IHostLifetime, SessionAwareLifetime>();
await builder.Build().RunAsync();
return 0;

namespace BelayConnect.Service
{
    /// <summary>What this build talks to and which keys may sign its updates. Compiled in, so no file on disk changes them.</summary>
    internal sealed record Release(Uri Api, string? Pin, IReadOnlyDictionary<string, byte[]> UpdateKeys)
    {
        public static Release Load()
        {
            using var stream = typeof(Release).Assembly.GetManifestResourceStream("release.json")!;
            using var json = JsonDocument.Parse(stream);
            var api = new Uri(json.RootElement.GetProperty("api").GetString()!);
            if (api.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("api_not_https");
            var keys = json.RootElement.GetProperty("update_keys").EnumerateArray().Select(key => Wire.UnB64(key.GetString()!));
            var pin = json.RootElement.TryGetProperty("api_certificate_sha256", out var value) ? value.GetString() : null;
            return new Release(api, pin, keys.ToDictionary(KeyIds.For));
        }
    }

    internal static class Uninstall
    {
        public static void Run(string directory)
        {
            Firewall.Remove();
            try
            {
                WireGuardTunnel.RemoveDriver(Path.Combine(AppContext.BaseDirectory, "wireguard.dll"));
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or DllNotFoundException or BadImageFormatException)
            {
                // Left in Windows' driver store, unused.
            }
            if (!Directory.Exists(directory)) return;
            foreach (var file in Directory.EnumerateFiles(directory).Where(file => !Path.GetFileName(file).StartsWith("receipts.jsonl", StringComparison.Ordinal)))
                File.Delete(file);
        }
    }

    /// <summary>Hears about locks, sign-outs and disconnects from Windows itself, whatever the desktop app says or does not.</summary>
    internal sealed class SessionAwareLifetime : WindowsServiceLifetime
    {
        private readonly EndpointAgent _agent;
        private readonly DesktopPipe _desktop;

        public SessionAwareLifetime(
            IHostEnvironment environment, IHostApplicationLifetime application, ILoggerFactory logging, IOptions<HostOptions> options,
            EndpointAgent agent, DesktopPipe desktop)
            : base(environment, application, logging, options, Options.Create(new WindowsServiceLifetimeOptions { ServiceName = ServiceProcess.Name }))
        {
            (_agent, _desktop) = (agent, desktop);
            // Windows takes this only before the service starts.
            CanHandleSessionChangeEvent = true;
        }

        protected override void OnSessionChange(SessionChangeDescription changeDescription)
        {
            switch (changeDescription.Reason)
            {
                case SessionChangeReason.SessionUnlock or SessionChangeReason.SessionLogon or SessionChangeReason.ConsoleConnect
                    or SessionChangeReason.RemoteConnect:
                    _agent.SessionUnlocked();
                    break;
                case SessionChangeReason.SessionRemoteControl:
                    break;
                case SessionChangeReason.ConsoleDisconnect or SessionChangeReason.SessionLogoff:
                    // Another person may be next at this screen. The app that connects then is theirs, and is checked again.
                    _agent.SessionLocked();
                    _desktop.Disconnect();
                    break;
                default:
                    _agent.SessionLocked();
                    break;
            }
            base.OnSessionChange(changeDescription);
        }
    }

    internal sealed class Worker(EndpointAgent agent, DesktopPipe desktop, WireGuardTunnel tunnel, ILogger<Worker> log) : BackgroundService
    {
        private static readonly TimeSpan Beat = TimeSpan.FromSeconds(3), Sync = TimeSpan.FromSeconds(15);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Yield();
            _ = desktop.RunAsync(stoppingToken);
            await TryAsync("start", () => agent.StartAsync(stoppingToken));
            var (nextSync, failures) = (0L, 0);
            using var timer = new PeriodicTimer(Beat);
            try
            {
                do
                {
                    agent.Tick();
                    if (Environment.TickCount64 < nextSync) continue;
                    failures = await TryAsync("sync", async () =>
                    {
                        await agent.SyncAsync(stoppingToken);
                        tunnel.Refresh();
                    }) ? 0 : failures + 1;
                    // Slower while Belay cannot be reached, never slower than the five minutes a command's clock may age.
                    nextSync = Environment.TickCount64 + (long)Math.Min(Sync.TotalMilliseconds * Math.Pow(2, Math.Min(failures, 4)), 120_000);
                }
                while (await timer.WaitForNextTickAsync(stoppingToken));
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                await agent.DisposeAsync();
                tunnel.Dispose();
            }
        }

        private async Task<bool> TryAsync(string step, Func<Task> run)
        {
            try
            {
                await run();
                return true;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // The type and a closed code only: a message could quote an address or an answer.
                log.LogWarning("{Step} failed: {Kind} {Code}", step, e.GetType().Name, (e as ProtocolException)?.Code ?? "");
                return false;
            }
        }
    }
}
