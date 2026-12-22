namespace BelayConnect.Protocol;

// Desktop execution adapter, version 1. docs/PROTOCOL.md is the prose; contracts/ holds shared test vectors.

public static class AdapterVersion
{
    public const int Current = 1;
}

public static class Kinds
{
    public const string LeaseAcquire = "lease.acquire";
    public const string LeaseRenew = "lease.renew";
    public const string LeaseRelease = "lease.release";
    public const string Windows = "observe.windows";
    public const string Window = "observe.window";
    public const string Act = "act";
    // A signed-in person of the clinic, watching or doing a step themselves. Never sent for a model.
    public const string ViewFrame = "view.frame";
    public const string PersonBegin = "person.begin";
    public const string PersonInput = "person.input";
    public const string PersonEnd = "person.end";
}

/// <summary>Belay's own autonomy modes, by the names it stores. Anything else is read as Manual.</summary>
public static class Modes
{
    public const string Manual = "manual";
    public const string AutoNoSubmit = "auto_no_submit";
    public const string AutoNoRx = "auto_no_rx";
}

public static class Live
{
    public const string Off = "off";
    public const string Watch = "watch";
    public const string Control = "control";
}

public static class Scopes
{
    public const string Observe = "desktop.observe";
    public const string Act = "desktop.act";
}

/// <summary>
/// One control, by what a person sees: its role, its exact name and optionally the named group it is in. The role
/// <c>field</c> stands for whatever holds a value under that name, which a label of the same name does not. <c>any</c> is for a
/// readback that waits for something not seen before, and for nothing else.
/// </summary>
public sealed record ControlLocator(string Role, string Name, string? Within = null);

public sealed record LeaseTerms(string Purpose, string RunRef, IReadOnlyList<string> Scopes, int TtlSeconds, string? PatientRef = null);

/// <summary>
/// <c>Find</c> narrows what leaves the computer to the rows and controls that hold every one of its words. With
/// <c>Patient</c>, nothing leaves unless the open chart is that patient's.
/// </summary>
public sealed record ObserveTerms(
    string AppId, string WindowId, int MaxNodes = 400, string? Find = null, PatientCheck? Patient = null);

/// <summary>An identifier the open chart must show. Where it is shown, and how it is compared, comes from the endpoint's policy, never from here.</summary>
public sealed record IdentifierCheck(string Kind, string Expected);

public sealed record PatientCheck(string PatientRef, IReadOnlyList<IdentifierCheck> Identifiers);

/// <summary>
/// What must be true on screen afterwards. <c>Expect</c>: <c>value_equals</c>, <c>exists</c>, <c>absent</c>,
/// <c>asks</c> (the program has opened a question or a form in front of the control), or <c>has_state</c> with <c>selected</c>, <c>expanded</c>, <c>collapsed</c>, <c>checked</c> or <c>unchecked</c> as the value.
/// </summary>
public sealed record Readback(ControlLocator Control, string Expect, string? Value = null);

public sealed record ActTerms(
    string AppId, string WindowId, ControlLocator Control, string Action, Readback Readback,
    string? Text = null, PatientCheck? Patient = null, string Mode = Modes.Manual);

/// <summary>One thing a person does through the live view. <c>X</c> and <c>Y</c> are fractions of the picture named by <c>Frame</c>.</summary>
public sealed record InputTerms(string Type, string Frame, double X = 0, double Y = 0, string? Text = null, string? Key = null, int Amount = 0);

public sealed record DesktopCommand(
    string Kind, LeaseTerms? Lease = null, ObserveTerms? Observe = null, ActTerms? Act = null, InputTerms? Input = null);

/// <summary>
/// Belay's word that a signed-in person, and not a model, asks for this. <c>Name</c> is shown on the computer.
/// </summary>
public sealed record PersonBody(
    int V, string EndpointId, string OrganizationId, string LeaseId, string Person, string Name, long IssuedAt, long ExpiresAt);

/// <summary>A picture of the allowed program's own windows, never of the screen. For the person watching; never kept.</summary>
public sealed record FrameView(string Id, string Jpeg, int Width, int Height, string Holder);

/// <summary>What Belay signs. Times are Unix milliseconds. <c>Seq</c> rises by at least one within a lease.</summary>
public sealed record CommandBody(
    int V, string EndpointId, string OrganizationId, string LeaseId, long Seq, string Nonce,
    long IssuedAt, long ExpiresAt, DesktopCommand Command, SignedEnvelope? Approval = null, SignedEnvelope? Person = null);

/// <summary>A person's approval of one exact action, usable once.</summary>
public sealed record ApprovalBody(
    int V, string ApprovalId, string EndpointId, string OrganizationId, string ActionDigest, string ApprovedBy,
    long IssuedAt, long ExpiresAt);

public sealed record WindowView(string WindowId, string AppId, string Title, bool Active);

public sealed record NodeView(
    string Role, string? Name, string? Value, IReadOnlyList<string> Actions, IReadOnlyList<string> States,
    int Depth, bool Withheld);

/// <summary>
/// <c>Outcome</c>: ok, verified, refused or uncertain. <c>Code</c> says why, from a closed set. After a verified action
/// <c>Nodes</c> is what is new on the screen; after <c>control_missing</c> or <c>control_ambiguous</c>, the controls most like it.
/// </summary>
public sealed record CommandResult(
    int V, string EndpointId, string LeaseId, long Seq, string Nonce, string Outcome, string Code, long At,
    string ReceiptHash, IReadOnlyList<WindowView>? Windows = null, IReadOnlyList<NodeView>? Nodes = null, bool? Truncated = null,
    FrameView? Frame = null);

/// <summary>One step of the endpoint's own record. Closed words, ids and counts only: never a name, value or window title.</summary>
public sealed record ReceiptBody(
    int V, string EndpointId, string OrganizationId, long Seq, string PreviousHash, long At, string Event, string Code,
    string? LeaseId = null, string? CommandHash = null, string? AppId = null, string? Action = null,
    string? ApprovalId = null, int? IdentifiersMatched = null, string? Person = null);

// Enrollment (RFC 8628) and sync.

public sealed record EnrollmentBody(
    int V, string ClientId, string DevicePublicKey, string TunnelPublicKey, string TlsCertificate, string MachineLabel,
    string AppVersion, long IssuedAt, string Nonce);

public sealed record DeviceAuthorization(
    string DeviceCode, string UserCode, string VerificationUri, string VerificationUriComplete, int ExpiresIn, int Interval,
    string Challenge);

/// <summary>Proves the device that asks for its enrollment holds the keys that were approved, and answers that challenge once.</summary>
public sealed record EnrollmentProof(int V, string DeviceCodeHash, string Challenge, long IssuedAt);

public sealed record TunnelTerms(
    string Address, string GatewayAddress, string GatewayPublicKey, string GatewayEndpoint, int KeepaliveSeconds);

public sealed record TrustedKey(string KeyId, string PublicKey, IReadOnlyList<string> Uses);

public sealed record Enrollment(
    int V, string EndpointId, string OrganizationId, string OrganizationName, TunnelTerms Tunnel, IReadOnlyList<TrustedKey> Keys);

/// <summary>
/// One thing on the screen that tells whose chart is open. <c>Field</c>: dob, mrn, first_name, last_name, name or
/// name_last_first. <c>Match</c>: whole, contains, initial or last4. With <c>Only</c> (matched or not_shown) it counts only
/// when the earlier check <c>Of</c> ended that way.
/// </summary>
public sealed record IdentityCheck(string Id, string Field, ControlLocator Place, string Match = "whole", string? Only = null, string? Of = null);

public sealed record AppRule(
    string AppId, string DisplayName, string ExecutableName, string PublisherThumbprint, bool PatientContext,
    IReadOnlyList<IdentityCheck> PatientChecks, IReadOnlyList<string> Actions,
    IReadOnlyList<ControlLocator> Sensitive, IReadOnlyList<ControlLocator> Denied);

/// <summary>What may leave this computer when Belay reads a window.</summary>
public sealed record EgressRule(bool Values, int MaxNodes, int MaxTextLength, IReadOnlyList<string> WithheldNames);

/// <summary>Something Belay must leave alone. <c>Kind</c>: <c>program</c>, by its file name, or <c>words</c>, wherever a name holds them.</summary>
public sealed record Block(string Kind, string Text);

public sealed record EndpointPolicy(
    long Version, IReadOnlyList<AppRule> Apps, EgressRule Egress, bool AskBeforeEachTask, int MaxLeaseSeconds,
    string Live = Live.Off, IReadOnlyList<Block>? Blocked = null);

public sealed record SyncRequest(
    int V, string EndpointId, string Nonce, long IssuedAt, string AppVersion, string State, long PolicyVersion,
    long ReceiptSeq, string ReceiptHash, IReadOnlyList<SignedEnvelope> Receipts, RotationRequest? Rotation = null);

/// <summary>New keys, signed by the old device key (the request) and by the new one (<c>Proof</c>).</summary>
public sealed record RotationRequest(string DevicePublicKey, string TunnelPublicKey, string TlsCertificate, SignedEnvelope Proof);

public sealed record RotationProof(int V, string EndpointId, string Nonce);

/// <summary>Belay's signed answer to one sync. <c>Status</c>: active, suspended or revoked.</summary>
public sealed record DesiredState(
    int V, string EndpointId, string Nonce, long ServerTime, string Status, EndpointPolicy? Policy, bool RotateKeys,
    long ReceiptsKept, bool RotationAccepted = false, SignedEnvelope? Update = null);

public sealed record UpdateManifest(
    int V, string Version, long Sequence, string MsiUrl, string MsiSha256, long MsiSize, string PublisherThumbprint, long ExpiresAt,
    string Notes);
