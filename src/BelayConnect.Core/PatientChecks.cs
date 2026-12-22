using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>
/// Whether the open chart is the patient's, by the clinic's own checks in the clinic's order. Every check that applies has to
/// match, and at least one has to. Something shown that does not match always ends it: a condition can only skip a check, or
/// allow for something the program does not show.
/// </summary>
public static partial class PatientChecks
{
    private const string Matched = "matched";
    private const string NotShown = "not_shown";
    private const string Skipped = "skipped";
    private static readonly string[] DateFormats =
        ["M/d/yyyy", "MM/dd/yyyy", "yyyy-MM-dd", "M-d-yyyy", "MMM d, yyyy", "MMMM d, yyyy", "d MMM yyyy", "yyyyMMdd"];

    [GeneratedRegex(@"\d{4}-\d{1,2}-\d{1,2}|\d{1,2}[/-]\d{1,2}[/-]\d{4}|[A-Za-z]{3,9} \d{1,2}, \d{4}|\d{1,2} [A-Za-z]{3} \d{4}", RegexOptions.CultureInvariant)]
    private static partial Regex Dates();

    /// <returns>How many matched, or null for a program that shows no patients.</returns>
    public static int? Count(AppRule rule, PatientCheck? check, string? patientRef, IReadOnlyList<NocaNode> nodes)
    {
        if (check is not { } patient)
        {
            if (rule.PatientContext) throw new ProtocolException("patient_required");
            return null;
        }
        if (patient.PatientRef != patientRef) throw new ProtocolException("patient_not_leased");
        var results = new Dictionary<string, string>();
        var mayBeMissing = rule.PatientChecks.Where(item => item.Only == NotShown).Select(item => item.Of).ToHashSet();
        foreach (var item in rule.PatientChecks)
        {
            var result = Applies(item, results) ? Look(item, patient, nodes, mayBeMissing.Contains(item.Id)) : Skipped;
            if (!results.TryAdd(item.Id, result)) throw Invalid();
        }
        var matched = results.Values.Count(result => result == Matched);
        return matched > 0 ? matched : throw new ProtocolException("patient_identifiers_too_few");
    }

    /// <summary>The controls that say whose chart it is, by reference.</summary>
    public static IReadOnlyList<string> Places(AppRule rule, IReadOnlyList<NocaNode> nodes) =>
        rule.PatientContext ? [.. rule.PatientChecks.SelectMany(item => Controls.Find(nodes, item.Place)).Select(node => node.Ref).Distinct()] : [];

    private static bool Applies(IdentityCheck item, Dictionary<string, string> results)
    {
        if (item.Only is null) return true;
        // Only what has already been looked at can decide.
        if (item.Only is not (Matched or NotShown) || item.Of is null || !results.TryGetValue(item.Of, out var earlier)) throw Invalid();
        return earlier == item.Only;
    }

    private static string Look(IdentityCheck item, PatientCheck patient, IReadOnlyList<NocaNode> nodes, bool mayBeMissing)
    {
        var known = patient.Identifiers.Where(identifier => identifier.Kind == item.Field).Select(identifier => identifier.Expected).ToList();
        var expected = known.Count == 1 ? Normal(item.Field, known[0]) : "";
        if (expected.Length == 0) throw new ProtocolException("patient_identifiers_too_few");
        var found = Controls.Find(nodes, item.Place);
        if (found.Count > 1) throw new ProtocolException("control_ambiguous");
        var shown = found.Count == 1 ? found[0].Value ?? found[0].Text ?? found[0].Name : null;
        if (string.IsNullOrWhiteSpace(shown) && mayBeMissing) return NotShown;
        if (found.Count == 0) throw new ProtocolException("control_missing");
        if (found[0].Protected || shown is null || !Same(item, shown, expected)) throw new ProtocolException("patient_mismatch");
        return Matched;
    }

    private static bool Same(IdentityCheck item, string shown, string expected)
    {
        var text = Normal(item.Field, shown);
        var date = item.Field == "dob";
        return item.Match switch
        {
            "whole" => text == expected,
            "initial" when !date => text.Length > 0 && char.IsLetter(expected[0]) && text[0] == expected[0],
            "last4" when item.Field == "mrn" => expected.Length > 4 ? text.EndsWith(expected[^4..], StringComparison.Ordinal) && text.Length >= 4 : text == expected,
            "contains" when date => Dates().Matches(Plain(shown)).Any(part => Normal(item.Field, part.Value) == expected),
            "contains" => Regex.IsMatch(text, $@"(?<!\w){Regex.Escape(expected)}(?!\w)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)),
            _ => throw Invalid(),
        };
    }

    private static ProtocolException Invalid() => new("patient_checks_invalid");

    private static string Plain(string value) =>
        string.Join(' ', value.Normalize(NormalizationForm.FormKC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Normal(string field, string value)
    {
        if (field != "dob") return Plain(value).ToUpperInvariant();
        return DateOnly.TryParseExact(Plain(value), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "";
    }
}
