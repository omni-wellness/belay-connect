using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using BelayConnect.Core;
using BelayConnect.Protocol;
using Microsoft.Win32.SafeHandles;

namespace BelayConnect.Windows;

/// <summary>
/// NOCA's Computer Controller, and only that one of its three: the terminal and browser controllers are not installed.
/// Started for the signed-in person, on the tunnel address, with a certificate and two credentials made for this one start.
/// The acting credential is in the file it reads only while a run may act; taking it out takes effect on its next request.
/// </summary>
public sealed class NocaProcess : IDisposable
{
    public const int Port = 8000;
    private const string ObserveScope = "computer.observe.semantic";
    private const string ActScopes = "computer.observe.semantic,computer.act.semantic";

    private readonly string _directory;
    private readonly string _observe = Wire.B64(RandomNumberGenerator.GetBytes(32));
    private readonly string _act = Wire.B64(RandomNumberGenerator.GetBytes(32));
    private readonly FileStream _file;
    private readonly SafeFileHandle _job;
    private readonly Process _process;
    private readonly HttpClient _http;
    private readonly Lock _gate = new();
    private volatile bool _mayAct;

    public INoca Client { get; }
    public bool Running => !_process.HasExited;

    public NocaProcess(string executable, IPAddress address, string workDirectory, int port = Port)
    {
        if (address.Equals(IPAddress.Any)) throw new ProtocolException("bind_refused");
        _directory = Path.Combine(workDirectory, Guid.NewGuid().ToString("N"));
        DpapiStore.Private(_directory);
        _file = Components.Open("noca", executable);
        _job = Job();
        byte[] certificate;
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            var request = new CertificateRequest("CN=belay-connect-controller", key, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(address);
            request.CertificateExtensions.Add(names.Build());
            using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(30));
            certificate = made.RawData;
            File.WriteAllText(Path.Combine(_directory, "cert.pem"), made.ExportCertificatePem());
            File.WriteAllText(Path.Combine(_directory, "key.pem"), key.ExportPkcs8PrivateKeyPem());
        }
        WriteTokens(mayAct: false);

        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _directory };
        // Nothing of the person's environment is passed on beyond what Windows programs need to start.
        var keep = new[] { "SystemRoot", "SystemDrive", "windir", "TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "USERNAME", "COMPUTERNAME", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE" };
        var kept = keep.Select(name => (name, value: Environment.GetEnvironmentVariable(name))).Where(item => item.value is not null).ToList();
        start.Environment.Clear();
        foreach (var (name, value) in kept) start.Environment[name] = value;
        start.Environment["PATH"] = Environment.SystemDirectory;
        start.Environment["COMPUTER_INTERACTION_HOST"] = address.ToString();
        start.Environment["COMPUTER_INTERACTION_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["COMPUTER_INTERACTION_RELOAD"] = "false";
        start.Environment["NOCA_SERVICE_TLS_CERT_FILE"] = Path.Combine(_directory, "cert.pem");
        start.Environment["NOCA_SERVICE_TLS_KEY_FILE"] = Path.Combine(_directory, "key.pem");
        start.Environment["NOCA_SERVICE_AUTH_TOKEN_FILE"] = Path.Combine(_directory, "tokens");
        start.Environment["NOCA_SERVICE_AUTH_PUBLIC_DOCS"] = "false";
        start.Environment["NOCA_SERVICE_CREDENTIAL_FORMAT"] = "sha256-v1";
        _process = Process.Start(start) ?? throw new InvalidOperationException("controller_not_started");
        if (!Native.AssignProcessToJobObject(_job, _process.SafeHandle))
        {
            var error = Marshal.GetLastPInvokeError();
            _process.Kill(entireProcessTree: true);
            throw new Win32Exception(error);
        }

        _http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                // This start's own certificate, byte for byte: another program on the port is not talked to.
                RemoteCertificateValidationCallback = (_, theirs, _, _) => theirs is not null && theirs.GetRawCertData().AsSpan().SequenceEqual(certificate),
            },
        }) { BaseAddress = new Uri($"https://{address}:{port}"), Timeout = TimeSpan.FromSeconds(20) };
        Client = new NocaClient(_http, () => _observe, () => _mayAct ? _act : null);
    }

    public void MayAct(bool allowed)
    {
        lock (_gate)
        {
            if (!allowed) _mayAct = false; // First here, then in the file: no request leaves with it in between.
            WriteTokens(allowed);
            _mayAct = allowed;
        }
    }

    public async Task<bool> LiveAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.Authorization = new("Bearer", _observe);
        try
        {
            using var answer = await _http.SendAsync(request, ct);
            return answer.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>The file holds fingerprints, not the credentials: reading it does not let anybody call the controller.</summary>
    private void WriteTokens(bool mayAct)
    {
        static string Line(string token, string scopes) =>
            $"sha256:{Digests.Sha256Hex(Encoding.UTF8.GetBytes(token))}\t{scopes}\n";
        var path = Path.Combine(_directory, "tokens");
        File.WriteAllText(path + ".new", Line(_observe, ObserveScope) + (mayAct ? Line(_act, ActScopes) : ""));
        File.Move(path + ".new", path, overwrite: true);
    }

    private static SafeFileHandle Job()
    {
        var job = Native.CreateJobObject(0, 0);
        if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        const uint killOnClose = 0x2000;
        var limits = new Native.ExtendedLimits { LimitFlags = killOnClose };
        if (!Native.SetInformationJobObject(job, 9, limits, Marshal.SizeOf<Native.ExtendedLimits>()))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        return job;
    }

    public void Dispose()
    {
        _mayAct = false;
        _http.Dispose();
        _job.Dispose(); // Ends the controller and everything it started.
        _process.WaitForExit(3000);
        _process.Dispose();
        _file.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // The credentials in it died with the process.
        }
    }
}
