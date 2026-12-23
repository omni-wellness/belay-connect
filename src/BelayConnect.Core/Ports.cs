using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>Durable state only this service may read. The Windows implementation is DPAPI under LocalSystem plus an ACL.</summary>
public interface ISecretStore
{
    byte[]? Read(string name);
    void Write(string name, byte[] value);
    void Delete(string name);
}

/// <summary>The interactive side, reached over authenticated IPC. Anything but a definite answer is a failure.</summary>
public interface IDesktopChannel
{
    bool Ready { get; }
    Task<DesktopOutcome> ExecuteAsync(DesktopRequest request, CancellationToken ct);
    /// <summary>
    /// Lets the controller act again after <see cref="Suspend"/>. Both are called by <see cref="Desk"/> alone, under its lock, in
    /// the order things happened. Never on the way to an action: a Stop that arrives between the check and the action stays one.
    /// </summary>
    void Allow();
    /// <summary>Withdraws the controller's authority to act, now. Must not wait for a running action.</summary>
    void Suspend(string reason);
    Task<bool> AskToStartAsync(string purpose, CancellationToken ct);
}

/// <summary>
/// A command the service has already verified. <c>ApprovedDigest</c> is set only for a verified, unused approval;
/// <c>MayShow</c> only when the lease may observe, so an action's answer never shows what a read would not.
/// </summary>
public sealed record DesktopRequest(
    string RequestId, string EndpointId, string RunRef, string? PatientRef, DesktopCommand Command, EndpointPolicy Policy,
    string? ApprovedDigest, int DeadlineMs, bool MayShow = false);

public sealed record DesktopOutcome(
    string Outcome, string Code, IReadOnlyList<WindowView>? Windows = null, IReadOnlyList<NodeView>? Nodes = null,
    bool? Truncated = null, int? IdentifiersMatched = null, FrameView? Frame = null)
{
    public static DesktopOutcome Refused(string code) => new(Outcomes.Refused, code);
    public static DesktopOutcome Uncertain(string code) => new(Outcomes.Uncertain, code);
}

public static class Outcomes
{
    public const string Ok = "ok";
    public const string Verified = "verified";
    public const string Refused = "refused";
    public const string Uncertain = "uncertain";
}

/// <summary>
/// Reads the allowed program's windows. On Windows this is this app's own reading and not the controller's, so what a change
/// is checked by never rests on the word of what made it.
/// </summary>
public interface IScreen
{
    Task<IReadOnlyList<NocaWindow>> WindowsAsync(CancellationToken ct);
    Task<NocaSnapshot> ReadAsync(string windowId, int maxNodes, CancellationToken ct);
    /// <summary>
    /// Brings a window to the front before it is used. Windows does this with a key press of its own when it must, which
    /// would otherwise come in the middle of the action and look like a person.
    /// </summary>
    Task FrontAsync(string windowId, CancellationToken ct);
}

/// <summary>
/// What presses and types. It looks at the window for itself first, and acts on one control of what it then saw. It never
/// says that an action worked, only whether it was sent: <see cref="IScreen"/> reads what came of it.
/// </summary>
public interface IHands
{
    /// <param name="alone">No other window is just like this one, for hands that know windows by how they look.</param>
    Task<NocaSnapshot> LookAsync(NocaWindow window, bool alone, int maxNodes, CancellationToken ct);
    /// <param name="grounds">What the action rests on besides its control.</param>
    Task<Sending> ActAsync(string stateId, string reference, string action, string? text, string requestId, Grounds grounds, CancellationToken ct);
}

/// <summary>
/// <c>Takeovers</c> is <see cref="IPresence.TakeoverCount"/> when a person was last looked for. <c>Patient</c> is where the chart
/// said whose it is: hands that can must see the same there a moment before they act.
/// </summary>
public sealed record Grounds(long Takeovers, IReadOnlyList<string> Patient);

/// <summary>
/// <c>Why</c> is the refusal's code when nothing was sent. <c>Input</c> is <see cref="IPresence.TakeoverCount"/> as the action
/// itself left it, when it made input of its own: without it, that would be taken for a person's.
/// </summary>
public readonly record struct Sending(Dispatch Dispatch, string Why = "not_sent", long? Input = null);

/// <summary>Hands that run as a program of their own, which ends when this is disposed of.</summary>
public interface IHandsProcess : IDisposable
{
    IHands Hands { get; }
    bool Running { get; }
    /// <summary>Nothing is sent after this was called with false. One already under way is not taken back.</summary>
    void MayAct(bool allowed);
}

/// <summary>The live view: a picture of the allowed program, and one person's input into it.</summary>
public interface ILiveView
{
    FrameView Picture(EndpointPolicy policy);
    /// <summary>Refuses, by code, anything that would land outside the allowed program or in a sign-in field.</summary>
    void Input(InputTerms input, EndpointPolicy policy);
}

/// <summary>Who owns a window, established by Windows and never by the controller's own description of it.</summary>
public sealed record ProcessIdentity(string ExecutableName, string? PublisherThumbprint, bool Elevated);

public interface IProcessInspector
{
    /// <summary>Null when the process is gone, in another session, or cannot be read: all of them refusals.</summary>
    ProcessIdentity? Identify(int processId);
}

/// <summary>The person at the computer. <c>TakeoverCount</c> rises with every physical key, click or wheel turn.</summary>
public interface IPresence
{
    bool Locked { get; }
    long TakeoverCount { get; }
}
