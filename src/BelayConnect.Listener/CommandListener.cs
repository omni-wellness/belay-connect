using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using BelayConnect.Core;
using BelayConnect.Protocol;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BelayConnect.Listener;

/// <summary>
/// The one route Belay reaches over the tunnel: <c>POST /v1/commands</c>, TLS only, on the tunnel's own address and for the
/// gateway's address only. It decides nothing; a command without Belay's signature gets a bare status and no words.
/// </summary>
public sealed class CommandListener(
    int port, Func<SignedEnvelope, CancellationToken, Task<SignedEnvelope>> process, IPAddress? bindOverride = null) : ICommandListener
{
    public const int DefaultPort = 7443;
    private WebApplication? _app;
    private X509Certificate2? _certificate;

    public async Task StartAsync(TunnelConfiguration tunnel, DeviceSecrets secrets, CancellationToken ct)
    {
        await StopAsync();
        var address = bindOverride ?? tunnel.Address;
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) throw new ProtocolException("bind_refused");
        _certificate = secrets.Tls();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore().ConfigureKestrel(server =>
        {
            server.AddServerHeader = false;
            server.Limits.MaxRequestBodySize = 256 * 1024;
            server.Limits.MaxConcurrentConnections = 16;
            server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            server.Listen(address, port, options => options.UseHttps(https =>
            {
                https.ServerCertificate = _certificate;
                https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
            }));
        });
        var app = builder.Build();
        app.MapPost("/v1/commands", async (HttpContext http) =>
        {
            if (bindOverride is null && !tunnel.GatewayAddress.Equals(http.Connection.RemoteIpAddress)) return Results.StatusCode(403);
            try
            {
                using var body = new MemoryStream();
                await http.Request.Body.CopyToAsync(body, http.RequestAborted);
                var envelope = Wire.Decode<SignedEnvelope>(body.ToArray());
                // Not the request's own token: a caller that hangs up must not leave an action half checked.
                var answer = await process(envelope, CancellationToken.None);
                return Results.Bytes(Wire.Encode(answer), "application/json");
            }
            catch (ProtocolException e)
            {
                return Results.StatusCode(e.Code is "endpoint_off" or "session_locked" ? 409 : 403);
            }
        });
        try
        {
            await app.StartAsync(ct);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
        _app = app;
    }

    public async Task StopAsync()
    {
        if (_app is { } app)
        {
            _app = null;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(limit.Token);
            await app.DisposeAsync();
        }
        _certificate?.Dispose();
        _certificate = null;
    }
}
