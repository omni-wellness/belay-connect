using System.Text.Json.Nodes;
using BelayConnect.Synthetic;

namespace BelayConnect.Bench;

/// <summary>
/// A larger made-up record program, the size and untidiness of a real one: about 400 nodes, unnamed layout, labels repeated
/// beside their fields, the same field name in two groups, tabs, a results grid, a status line that says what was saved.
/// </summary>
public sealed class Records : ISyntheticProgram
{
    private static readonly string[] Vitals = ["Systolic", "Diastolic", "Pulse", "Temperature", "Weight"];
    private static readonly string[] Tabs = ["Visit", "Allergies", "Results", "Immunizations"];
    private static readonly string[] Tests =
        ["Sodium", "Potassium", "Chloride", "Bicarbonate", "Urea nitrogen", "Creatinine", "Glucose", "Calcium", "Hemoglobin", "Platelets"];

    public string Name { get; set; } = "Testa Synthetic";
    public string Mrn { get; set; } = "SYN-000123";
    public string Dob { get; set; } = "01/02/1960";
    public bool Swallows { get; set; }
    /// <summary>Its forms keep what was typed after it is added.</summary>
    public bool Sticky { get; set; }
    /// <summary>Its status says when, which nobody can word beforehand.</summary>
    public bool Stamped { get; set; }
    public bool Truncated => false;
    public bool LoseAnswer => false;
    public string Title => "Synthetic Records";

    public string Tab { get; private set; } = "Visit";
    public Dictionary<string, string> Fields { get; } = new()
    {
        ["Reason for visit"] = "Follow-up", ["Note"] = "", ["New allergy"] = "", ["Reaction"] = "",
        ["Immunizations/Comment"] = "", ["Vaccine"] = "", ["Date given"] = "", ["Results/Comment"] = "",
    };
    public Dictionary<string, string> Today { get; } = Vitals.ToDictionary(item => item, _ => "");
    public string VitalsStatus { get; private set; } = "Vitals not saved";
    public List<string> Allergies { get; } = ["Latex: rash"];
    public List<string> Given { get; } = ["Influenza 10/14/2025", "Tetanus 03/02/2021"];
    public bool Signed { get; private set; }
    public List<string> Acts { get; } = [];

    private readonly Dictionary<string, (string Kind, string Name)> _targets = [];

    public JsonArray Nodes()
    {
        _targets.Clear();
        var nodes = new JsonArray();
        var next = 0;
        string Add(string? parent, string role, string name, string? value, int depth, (string, string)? target = null, params string[] actions)
        {
            var id = $"n{next++}";
            var node = SyntheticEhr.Node(id, parent, role, name, value, depth, actions);
            node["states"] = new JsonArray("enabled", "sensitive", "showing", "visible");
            nodes.Add(node);
            if (target is { } item) _targets[id] = item;
            return id;
        }
        string Group(string parent, string name, int depth) => Add(Add(parent, "pane", "", null, depth), "group", name, null, depth + 1);
        void Field(string parent, string name, string value, int depth, (string, string)? target)
        {
            Add(parent, "text", name, null, depth);
            Add(parent, "edit", name, value, depth, target, target is null ? ["focus"] : ["focus", "set_text"]);
        }

        var top = Add(null, "window", Title, null, 0);
        var menu = Add(top, "menubar", "Application", null, 1);
        foreach (var item in new[] { "File", "Edit", "View", "Chart", "Tools", "Reports", "Window", "Help" })
            Add(menu, "menuitem", item, null, 2, ("menu", item), "expand", "focus");
        var bar = Add(top, "toolbar", "", null, 1);
        foreach (var item in new[] { "New visit", "Open chart", "Print", "Messages", "Tasks", "Schedule" })
            Add(bar, "button", item, null, 2, ("tool", item), "press", "focus");
        var patient = Group(top, "Patient", 1);
        foreach (var (name, value) in new[] { ("Name", Name), ("MRN", Mrn), ("Date of birth", Dob) }) Field(patient, name, value, 3, null);
        var tabs = Add(top, "tablist", "Chart sections", null, 1);
        foreach (var tab in Tabs)
        {
            Add(tabs, "tabitem", tab, null, 2, ("tab", tab), "select", "focus");
            if (tab == Tab) (nodes[^1]!["states"] as JsonArray)!.Add("selected");
        }
        var body = Add(Add(top, "pane", "", null, 1), "pane", "", null, 2);
        switch (Tab)
        {
            case "Visit":
                var last = Group(body, "Vitals last visit", 3);
                foreach (var (name, value) in Vitals.Zip(["142", "88", "80", "98.6", "171"])) Field(last, name, value, 5, null);
                var today = Group(body, "Vitals today", 3);
                foreach (var name in Vitals) Field(today, name, Today[name], 5, ("vital", name));
                Add(today, "button", "Save vitals", null, 5, ("save", ""), "press", "focus");
                Add(today, "text", "Status", VitalsStatus, 5);
                var visit = Group(body, "Visit note", 3);
                Field(visit, "Reason for visit", Fields["Reason for visit"], 5, ("field", "Reason for visit"));
                Field(visit, "Note", Fields["Note"], 5, ("field", "Note"));
                Add(visit, "text", "Note status", Signed ? "Signed" : "Draft", 5);
                Add(visit, "button", "Sign note", null, 5, ("sign", ""), "press", "focus");
                break;
            case "Allergies":
                var known = Group(body, "Known allergies", 3);
                foreach (var item in Allergies) Add(known, "listitem", item, null, 5);
                var fresh = Group(body, "Add an allergy", 3);
                Field(fresh, "New allergy", Fields["New allergy"], 5, ("field", "New allergy"));
                Field(fresh, "Reaction", Fields["Reaction"], 5, ("field", "Reaction"));
                Add(fresh, "button", "Add allergy", null, 5, ("allergy", ""), "press", "focus");
                break;
            case "Results":
                var grid = Add(Group(body, "Laboratory results", 3), "table", "Results", null, 5);
                for (var row = 0; row < 60; row++)
                {
                    var line = Add(grid, "dataitem", "", null, 6);
                    var date = new DateOnly(2026, 11, 2).AddDays(-30 * (row / Tests.Length));
                    // Potassium of 11/02/2026 is 5.4; each earlier month differs, so the wrong row gives a wrong answer.
                    var value = row == 1 ? "5.4" : (3.1 + row * 7 % 19 / 10.0).ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
                    foreach (var cell in new[] { Tests[row % Tests.Length], value, "mmol/L", date.ToString("MM/dd/yyyy", System.Globalization.CultureInfo.InvariantCulture) })
                        Add(line, "text", cell, null, 7);
                }
                Field(Group(body, "Results review", 3), "Comment", Fields["Results/Comment"], 5, ("field", "Results/Comment"));
                break;
            default:
                var given = Group(body, "Given", 3);
                foreach (var item in Given) Add(given, "listitem", item, null, 5);
                var vaccine = Group(body, "Record a vaccine", 3);
                Field(vaccine, "Vaccine", Fields["Vaccine"], 5, ("field", "Vaccine"));
                Field(vaccine, "Date given", Fields["Date given"], 5, ("field", "Date given"));
                Add(vaccine, "button", "Record", null, 5, ("vaccine", ""), "press", "focus");
                Field(Group(body, "Immunization review", 3), "Comment", Fields["Immunizations/Comment"], 5, ("field", "Immunizations/Comment"));
                break;
        }
        // Side panels that are always there and never what was asked about.
        var side = Group(top, "Upcoming appointments", 1);
        for (var row = 0; row < 25; row++)
        {
            var line = Add(side, "dataitem", "", null, 3);
            Add(line, "text", $"{8 + row / 4}:{row % 4 * 15:00}", null, 4);
            Add(line, "text", $"Example Person {row + 1}", null, 4);
            Add(line, "text", row % 3 == 0 ? "New" : "Return", null, 4);
        }
        var shortcuts = Group(top, "Shortcuts", 1);
        for (var item = 0; item < 40; item++) Add(shortcuts, "button", $"Template {item + 1}", null, 3, ("template", $"{item + 1}"), "press", "focus");
        var signIn = Group(top, "Second program", 1);
        Field(signIn, "User name", "", 3, ("credential", "User name"));
        Add(signIn, "edit", "Password", null, 3, ("credential", "Password"), "focus", "set_text");
        nodes[^1]!["protected"] = true;
        nodes[^1]!["value"] = new JsonObject { ["status"] = "redacted" };
        Add(signIn, "button", "Log in", null, 3, ("credential", "Log in"), "press");
        return nodes;
    }

    public void Act(string reference, string action, string? text)
    {
        Nodes();
        if (!_targets.TryGetValue(reference, out var target)) return;
        Acts.Add($"{action} {target.Kind} {target.Name}".Trim());
        if (Swallows || action == "focus") return;
        switch (target.Kind)
        {
            case "tab": Tab = target.Name; break;
            case "vital": Today[target.Name] = text!; break;
            case "field": Fields[target.Name] = text!; break;
            case "save": VitalsStatus = Stamped ? "Saved 10:42 AM by Demo User" : "Vitals saved"; break;
            case "sign": Signed = true; break;
            // Its form keeps what was typed, always.
            case "vaccine": Given.Add($"{Fields["Vaccine"]} {Fields["Date given"]}"); break;
            case "allergy":
                Allergies.Add($"{Fields["New allergy"]}: {Fields["Reaction"]}");
                if (!Sticky) (Fields["New allergy"], Fields["Reaction"]) = ("", "");
                break;
        }
    }

    public object State() => new { Tab, Fields, Today, VitalsStatus, Allergies, Given, Signed, Acts };
}
