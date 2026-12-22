using System.Text.RegularExpressions;
using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>Whose step it is: Belay's, Belay's once a person approves it, or only a person's.</summary>
public enum Judgement { Belay, Approval, PersonOnly }

/// <summary>
/// What needs a person's approval, and what is never done at all. Decided here, on the endpoint, from the control itself:
/// nothing a command says about itself makes an action less sensitive.
/// </summary>
public static partial class Sensitivity
{
    // Prescriptions follow Belay's own list (autonomy_mode.PRESCRIPTION_KEYWORDS), which is broad on purpose: a word too
    // many costs a person one step, a word too few an unattended prescription.
    [GeneratedRegex(@"prescri|medication|medicine|med\s+order|\be?rx\b|refill|\bsig\b|dispense|pharmacy|controlled\s+substance", Options)]
    private static partial Regex Prescription();

    [GeneratedRegex(@"\b(e-?sign|sign|co-?sign|counter-?sign|signature|attest|authenticate)\w*\b", Options)]
    private static partial Regex Signature();

    [GeneratedRegex(@"\b(order|approve|authori[sz]e|discharge)\w*\b", Options)]
    private static partial Regex Decision();

    [GeneratedRegex(@"\b(delete|remove|void|cancel|discontinue|merge|no[\s-]?show|unlock|purge|erase|overwrite|reset)\w*\b", Options)]
    private static partial Regex Destructive();

    [GeneratedRegex(
        @"\b(submit|send|transmit|file|fax|e-?mail|release|publish|post|pay|charge|refund|bill|finali[sz]e|complete|lock|close\s+(the\s+)?(encounter|visit|chart|case|claim|note|day|month|batch)|print|export|upload|appeal)\w*\b", Options)]
    private static partial Regex Submits();

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(
        @"pass\s*(word|code|phrase)|\bpin\b|\botp\b|one[\s-]*time|verification\s*code|security\s*(code|question|answer)|authenticator|two[\s-]*(factor|step)|\bmfa\b|\b2fa\b|\btoken\b|secret|user\s*(name|id)\b|log\s*[io]n|sign[\s-]*in\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SignIn();

    private static readonly HashSet<string> Commits = ["press", "invoke", "select"];
    private static readonly HashSet<string> Moves = ["focus", "expand", "collapse"];
    private static readonly HashSet<string> Tabs = new(StringComparer.OrdinalIgnoreCase) { "tab", "page tab", "tree_item", "treeitem", "tree item" };

    /// <summary>
    /// Programs that are a way into everything else: shells, system tools, browsers and remote desktops. No policy can allow
    /// them. Web records are Belay's own browser's work, where one site can be told from another.
    /// </summary>
    private static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "powershell.exe", "pwsh.exe", "powershell_ise.exe", "WindowsTerminal.exe", "wt.exe", "conhost.exe", "OpenConsole.exe",
        "wsl.exe", "bash.exe", "explorer.exe", "regedit.exe", "mmc.exe", "taskmgr.exe", "SystemSettings.exe", "control.exe",
        "rundll32.exe", "mshta.exe", "wscript.exe", "cscript.exe", "msiexec.exe", "Code.exe", "devenv.exe", "python.exe", "node.exe",
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "iexplore.exe", "vivaldi.exe",
        "mstsc.exe", "msrdc.exe", "TeamViewer.exe", "AnyDesk.exe", "KeePass.exe", "KeePassXC.exe", "1Password.exe", "Bitwarden.exe",
        "BelayConnect.exe", "BelayConnect.Service.exe",
    };

    public static bool NeverControlled(string executableName) => Never.Contains(executableName);

    /// <summary>Signing in is always the person's own. Belay neither fills nor presses anything that looks like it.</summary>
    public static bool IsSignIn(string name) => SignIn().IsMatch(name);

    /// <summary>
    /// Belay's autonomy ladder, applied to the control itself. The mode only ever takes away: no mode presses a signature or a
    /// prescription, and none makes a destructive or unnamed button Belay's own.
    /// </summary>
    public static Judgement Judge(AppRule rule, ActTerms act)
    {
        if (Moves.Contains(act.Action) || (act.Action == "select" && Tabs.Contains(act.Control.Role))) return Judgement.Belay;
        var words = $"{act.Control.Name} {act.Control.Within}";
        if (Prescription().IsMatch(words) || Signature().IsMatch(act.Control.Name)) return Judgement.PersonOnly;
        if (Commits.Contains(act.Action))
        {
            var decides = Decision().IsMatch(act.Control.Name);
            if (act.Mode == Modes.AutoNoSubmit && (decides || Submits().IsMatch(act.Control.Name))) return Judgement.PersonOnly;
            if (decides || Destructive().IsMatch(act.Control.Name) || string.IsNullOrWhiteSpace(act.Control.Name)) return Judgement.Approval;
        }
        if (rule.Sensitive.Any(locator => Same(locator, act.Control))) return Judgement.Approval;
        // A mode this version does not know is Manual: every change waits.
        return act.Mode is Modes.AutoNoSubmit or Modes.AutoNoRx ? Judgement.Belay : Judgement.Approval;
    }

    public static bool Same(ControlLocator rule, ControlLocator control) =>
        string.Equals(rule.Role, control.Role, StringComparison.OrdinalIgnoreCase)
        && string.Equals(rule.Name.Trim(), control.Name.Trim(), StringComparison.OrdinalIgnoreCase)
        && (rule.Within is null || string.Equals(rule.Within.Trim(), control.Within?.Trim(), StringComparison.OrdinalIgnoreCase));
}
