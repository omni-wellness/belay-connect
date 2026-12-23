using Xunit;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Text;
using BelayConnect.Core;
using BelayConnect.Listener;
using BelayConnect.Protocol;
using BelayConnect.Synthetic;

namespace BelayConnect.Tests;

/// <summary>
/// One enrolled endpoint joined end to end: signed command, real HTTPS listener, agent, IPC, desktop executor, controller
/// client, synthetic controller and program, and back. Only Belay's four HTTP answers are a stand-in here; the same agent is
/// run against Belay's own API by the qa/belay scenario.
/// </summary>
public sealed class World : HttpMessageHandler, IAsyncLifetime
{
    public const string Organization = "7";
    public static readonly string[] Private = ["Testa Synthetic", "B-17", "01/02/1960", "1960-01-02", "First entry", "hunter2", "4000-synthetic"];

    public SigningKey Belay { get; } = new(Enumerable.Repeat((byte)7, 32).ToArray());
    public MemoryStore Store { get; init; } = new();
    public PlainForm Form { get; } = new();
    public SyntheticPerson Person { get; } = new();
    public SyntheticTunnel Tunnel { get; } = new();
    public SyntheticNoca Noca { get; private set; } = null!;
    public DesktopLink Desktop { get; private set; } = null!;
    public EndpointAgent Agent { get; private set; } = null!;
    public TrustedClock Clock { get; } = new(TimeProvider.System);
    public string Receipts { get; } = Path.Combine(Path.GetTempPath(), $"belay-connect-{Guid.NewGuid():N}.jsonl");
    public string EndpointId { get; private set; } = "";

    public string Status { get; set; } = "active";
    public bool Rotate { get; set; }
    public bool LoseRotationAnswer { get; set; }
    /// <summary>How many syncs fail before Belay can be reached.</summary>
    public int SyncsLost { get; set; }
    public bool AskFirst { get; set; }
    public bool Values { get; set; } = true;
    public string AllowedExecutable { get; set; } = "PlainForm.exe";
    public string Decision { get; set; } = "approve";
    public SignedEnvelope? Update { get; set; }
    public List<ReceiptBody> Kept { get; } = [];
    private EnrollmentBody _enrolled = null!;
    private string _deviceKey = "";
    private string _challenge = "";
    private int _port;
    private HttpClient? _tunnelClient;
    private static int _ids;

    public async Task InitializeAsync()
    {
        Noca = SyntheticNoca.Start(Form);
        Desktop = new DesktopLink(Noca, Person, new SyntheticLiveView(Form));
        Agent = NewAgent();
        await Agent.ConsentAsync(true, default);
        await Agent.EnrollAsync("Front desk", default);
        for (var i = 0; i < 100 && Agent.State == AgentStates.Enrolling; i++) await Task.Delay(50);
        // The poll that enrolled is still bringing the tunnel up.
        for (var i = 0; i < 40 && Agent.State == AgentStates.On && !Agent.Status().Connected; i++) await Task.Delay(50);
    }

    public EndpointAgent NewAgent()
    {
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        EndpointAgent? agent = null;
        agent = new EndpointAgent(
            Store, new BackendClient(new HttpClient(this, false) { BaseAddress = new Uri("https://belay.test/") }), Tunnel,
            new CommandListener(_port, (envelope, ct) => agent!.CommandAsync(envelope, ct), IPAddress.Loopback), Desktop, Clock,
            TimeProvider.System, new UpdateVerifier(Store, new Dictionary<string, byte[]> { [Belay.KeyId] = Belay.PublicKey }, new Version(0, 1, 0)),
            Receipts, "0.1.0");
        return agent;
    }

    /// <summary>Belay will take this computer as a new one.</summary>
    public void Unpaired() => EndpointId = "";

    public async Task RestartAsync()
    {
        await Agent.DisposeAsync();
        Agent = NewAgent();
        await Agent.StartAsync(default);
        await Agent.SyncAsync(default);
    }

    public EndpointPolicy Policy() => new(
        1,
        [new AppRule(
            "form", "Plain Form", AllowedExecutable, PlainForm.Publisher, true,
            Checks,
            ["set_text", "press", "focus"], AskBefore, Never)],
        new EgressRule(Values, 500, 500, ["Locker"]), AskFirst, 600, LiveView, ClinicBlocks);

    public IReadOnlyList<Block> ClinicBlocks { get; set; } = [];
    public IReadOnlyList<ControlLocator> AskBefore { get; set; } = [];
    public IReadOnlyList<ControlLocator> Never { get; set; } = [];

    public static readonly ControlLocator Dob = new("text", "Date of birth", "Person"), Named = new("text", "Name", "Person");
    public IReadOnlyList<IdentityCheck> Checks { get; set; } = [new("a", "name", Named), new("b", "dob", Dob)];

    public string LiveView { get; set; } = Live.Control;

    // ---------------------------------------------------------------------------------------- Belay's side

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var text = await request.Content!.ReadAsStringAsync(cancellationToken);
        var form = System.Web.HttpUtility.ParseQueryString(text);
        switch (request.RequestUri!.AbsolutePath)
        {
            case "/device/authorize":
                var claim = Wire.Decode<SignedEnvelope>(Encoding.UTF8.GetBytes(form["enrollment"]!));
                _enrolled = Wire.Decode<EnrollmentBody>(Wire.UnB64(claim.Payload));
                _deviceKey = _enrolled.DevicePublicKey;
                Open<EnrollmentBody>(Domains.Enrollment, claim);
                _challenge = Guid.NewGuid().ToString("N");
                return Answer(new DeviceAuthorization("dc", "BCDF-GHJK", "https://b.test/c", "https://b.test/c?code=BCDF-GHJK", 60, 1, _challenge));
            case "/device/token":
                var proof = Open<EnrollmentProof>(Domains.Enrollment, Wire.Decode<SignedEnvelope>(Encoding.UTF8.GetBytes(form["proof"]!)));
                if (Decision != "approve" || proof.Challenge != _challenge) return Refuse("access_denied");
                if (EndpointId.Length > 0) return Refuse("expired_token");
                EndpointId = $"ep_{Interlocked.Increment(ref _ids)}";
                return Answer(new
                {
                    access_token = "enrolled", token_type = "none",
                    enrollment = new Enrollment(1, EndpointId, Organization, "Synthetic Clinic",
                        new TunnelTerms("100.96.0.9", "100.96.0.1", Convert.ToBase64String(new byte[32]), "gw.belay.test:51820", 25),
                        [new TrustedKey(Belay.KeyId, Wire.B64(Belay.PublicKey), ["command", "approval", "desired"])]),
                });
            default:
                if (SyncsLost-- > 0) throw new HttpRequestException("lost");
                var envelope = Wire.Decode<SignedEnvelope>(Encoding.UTF8.GetBytes(text));
                SyncRequest sync;
                try
                {
                    sync = Open<SyncRequest>(Domains.DeviceRequest, envelope);
                }
                catch (ProtocolException)
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                }
                Kept.AddRange(sync.Receipts.Select(item => Wire.Decode<ReceiptBody>(Wire.UnB64(item.Payload))));
                var accepted = false;
                if (sync.Rotation is { } rotation)
                {
                    _deviceKey = rotation.DevicePublicKey;
                    Open<RotationProof>(Domains.DeviceRequest, rotation.Proof);
                    _enrolled = _enrolled with { TlsCertificate = rotation.TlsCertificate };
                    (Rotate, accepted) = (false, true);
                    if (LoseRotationAnswer) throw new HttpRequestException("lost");
                }
                return Answer(Belay.Sign(Domains.Desired, new DesiredState(
                    1, EndpointId, sync.Nonce, Now, Status, Policy(), Rotate, sync.ReceiptSeq, accepted, Update)));
        }
    }

    private T Open<T>(string domain, SignedEnvelope envelope)
    {
        var key = Wire.UnB64(_deviceKey);
        return Envelopes.Open<T>(domain, envelope, new Dictionary<string, byte[]> { [KeyIds.For(key)] = key });
    }

    private static HttpResponseMessage Answer(object body) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(Wire.Encode(body)) };

    private static HttpResponseMessage Refuse(string error) =>
        new(HttpStatusCode.BadRequest) { Content = new ByteArrayContent(Wire.Encode(new { error })) };

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // ---------------------------------------------------------------------------------------- commands

    public static readonly DesktopCommand Acquire = new(Kinds.LeaseAcquire, Lease: new LeaseTerms(
        "Fill in the form", "run-1", [Scopes.Observe, Scopes.Act], 300, "patient-1"));

    public static readonly PatientCheck Patient = new("patient-1", [new("name", "Testa Synthetic"), new("dob", "1960-01-02")]);

    public static ActTerms Write(string text = "First entry", PatientCheck? patient = null) => new(
        "form", "root-form", new ControlLocator("edit", "Comment"), "set_text",
        new Readback(new ControlLocator("edit", "Comment"), "value_equals", text), text, patient ?? Patient, Modes.AutoNoRx);

    public static ActTerms Press(string button, string becomes, string mode = Modes.AutoNoRx) => new(
        "form", "root-form", new ControlLocator("button", button), "press",
        new Readback(new ControlLocator("text", "Form status"), "value_equals", becomes), Patient: Patient, Mode: mode);

    public SignedEnvelope As(string person, string name = "Dana Synthetic", string lease = "lease-1", string? endpoint = null, long life = 30_000) =>
        Belay.Sign(Domains.Person, new PersonBody(1, endpoint ?? EndpointId, Organization, lease, person, name, Now, Now + life));

    public SignedEnvelope Command(
        long seq, DesktopCommand command, string lease = "lease-1", string? endpoint = null, string organization = Organization,
        SigningKey? key = null, SignedEnvelope? approval = null, SignedEnvelope? person = null, long life = 30_000, long issued = 0) =>
        (key ?? Belay).Sign(Domains.Command, new CommandBody(
            1, endpoint ?? EndpointId, organization, lease, seq, Guid.NewGuid().ToString("N"), issued == 0 ? Now : issued,
            (issued == 0 ? Now : issued) + life, command, approval, person));

    public SignedEnvelope Approval(ActTerms act, string id, string? endpoint = null, long life = 60_000) =>
        Belay.Sign(Domains.Approval, new ApprovalBody(
            1, id, endpoint ?? EndpointId, Organization, Digests.Action(EndpointId, "run-1", act), "user:12", Now, Now + life));

    /// <summary>Over TLS, trusting only the certificate this endpoint enrolled with.</summary>
    public async Task<CommandResult> SendAsync(SignedEnvelope envelope)
    {
        _tunnelClient?.Dispose();
        _tunnelClient = new HttpClient(new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    Wire.B64(certificate!.GetRawCertData()) == _enrolled.TlsCertificate,
            },
        });
        using var answer = await _tunnelClient.PostAsJsonAsync($"https://127.0.0.1:{_port}/v1/commands", envelope, Wire.Json);
        if (!answer.IsSuccessStatusCode) throw new ProtocolException($"http_{(int)answer.StatusCode}");
        return Open<CommandResult>(Domains.Result, Wire.Decode<SignedEnvelope>(await answer.Content.ReadAsByteArrayAsync()));
    }

    public async Task<string> CodeAsync(SignedEnvelope envelope)
    {
        var result = await SendAsync(envelope);
        return $"{result.Outcome}:{result.Code}";
    }

    public Task<string> ActAsync(long seq, ActTerms act, SignedEnvelope? approval = null, string lease = "lease-1") =>
        CodeAsync(Command(seq, new DesktopCommand(Kinds.Act, Act: act), lease, approval: approval));

    public async Task DisposeAsync()
    {
        _tunnelClient?.Dispose();
        await Agent.DisposeAsync();
        await Desktop.DisposeAsync();
        await Noca.DisposeAsync();
        File.Delete(Receipts);
    }
}
