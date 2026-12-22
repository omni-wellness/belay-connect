namespace BelayConnect.Core;

/// <summary>One line to the program that presses and types. <c>State</c> and <c>Ref</c> name a control it saw a moment ago.</summary>
public sealed record HandsAsk(
    long Id, string? Window = null, int MaxNodes = 0, string? State = null, string? Ref = null, string? Action = null, string? Text = null,
    int DeadlineMs = 0, Grounds? Grounds = null);

/// <summary>Its one line back: what it saw, whether it sent the action, or why it did neither.</summary>
/// <param name="Input">When Windows last noted input, if the action itself made some.</param>
public sealed record HandsAnswer(long Id, NocaSnapshot? Seen = null, Dispatch? Sent = null, string? Why = null, long? Input = null);
