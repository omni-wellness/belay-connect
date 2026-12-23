using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BelayConnect.Core;
using Xunit;

namespace BelayConnect.Tests;

/// <summary>
/// Ties formal/ to the code. The table of moves TLC checks is written from the code's own, and everything in the app that can
/// change is either in it or named, with the reason it decides nothing, in formal/state.json.
/// </summary>
public sealed class Machines
{
    private static string Root()
    {
        var here = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(here, "global.json"))) here = Path.GetDirectoryName(here) ?? throw new DirectoryNotFoundException("global.json");
        return here;
    }

    /// <summary>Set BELAY_WRITE=1 to write it again after changing <see cref="Standing.Next"/> or <see cref="Leave.Next"/>.</summary>
    [Fact]
    public void The_table_that_is_checked_is_the_one_that_runs()
    {
        static string Word(object value) => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString()!);
        static string Of(Standing s) => $"<<\"{s.Life}\", {(s.Locked ? "TRUE" : "FALSE")}, \"{Word(s.Lease)}\", \"{Word(s.Hold)}\", \"{Word(s.Step)}\">>";

        var known = new List<Standing> { Standing.First(false), Standing.First(true) };
        var moves = Enum.GetValues<Happening>().ToDictionary(what => what, _ => new List<string>());
        for (var i = 0; i < known.Count; i++)
        {
            foreach (var what in moves.Keys)
            {
                if (known[i].Next(what) is not { } next) continue;
                moves[what].Add($"<<{Of(known[i])}, {Of(next)}>>");
                if (!known.Contains(next)) known.Add(next);
            }
        }
        var text = new StringBuilder("------------------------------ MODULE Moves ------------------------------\n");
        text.Append("(* Written by tests/BelayConnect.Tests/Machines.cs from Standing.Next and Leave.Next. Do not edit.\n");
        text.Append("   A standing is <<life, locked, lease, hold, step>>: every one that can be reached, and every move from it. *)\n");
        text.Append(CultureInfo.InvariantCulture, $"Standings == {{\n    {string.Join(",\n    ", known.Select(Of))} }}\n");
        text.Append(CultureInfo.InvariantCulture, $"HaveLeave == {{\n    {string.Join(",\n    ", known.Where(s => s.Leave).Select(Of))} }}\n");
        text.Append(CultureInfo.InvariantCulture, $"Happenings == {{ {string.Join(", ", moves.Keys.Select(what => $"\"{what}\""))} }}\n");
        text.Append("Moves == [ what \\in Happenings |-> CASE\n    ");
        text.Append(string.Join("\n [] ", moves.Select(item => $"what = \"{item.Key}\" -> {{\n    {string.Join(",\n    ", item.Value)} }}")));
        text.Append(" ]\n");
        var grips = from grip in Enum.GetValues<Grip>()
            from change in Enum.GetValues<GripChange>()
            where Leave.Next(grip, change) is not null
            select $"<<\"{Word(grip)}\", \"{Word(change)}\", \"{Word(Leave.Next(grip, change)!)}\">>";
        text.Append(CultureInfo.InvariantCulture, $"GripMoves == {{\n    {string.Join(",\n    ", grips)} }}\n");
        text.Append("=============================================================================\n");

        var file = Path.Combine(Root(), "formal", "Moves.tla");
        if (Environment.GetEnvironmentVariable("BELAY_WRITE") == "1") File.WriteAllText(file, text.ToString());
        Assert.Equal(File.ReadAllText(file).ReplaceLineEndings("\n"), text.ToString());
    }

    private static readonly JsonSerializerOptions Reading = new() { PropertyNameCaseInsensitive = true };

    private sealed record Kept(Dictionary<string, Dictionary<string, string>> Checked, Dictionary<string, Dictionary<string, string>> Decides_nothing_by_itself, Dictionary<string, string> Stored);

    /// <summary>
    /// Every field of every program of the app that can change after it is made, read from what was compiled, and everything that
    /// is kept on disk. A new one fails here until somebody has said what it is.
    /// </summary>
    [Fact]
    public void Nothing_that_can_change_is_left_unsaid()
    {
        var known = JsonSerializer.Deserialize<Kept>(File.ReadAllText(Path.Combine(Root(), "formal", "state.json")), Reading)!;
        var said = known.Checked.Concat(known.Decides_nothing_by_itself).SelectMany(type => type.Value.Keys.Select(field => $"{type.Key}.{field}")).ToList();
        Assert.Equal(said.Count, said.Distinct().Count());
        var found = new[] { "Desktop", "Service" }.SelectMany(Compiled).Distinct().SelectMany(Changing).Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.Contains("Desk._standing", found);
        Assert.Equal(said.Order(StringComparer.Ordinal), found);

        var stored = Directory.EnumerateFiles(Path.Combine(Root(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(file =>
            {
                var source = File.ReadAllText(file);
                return Regex.Matches(source, @"\b_?store\.Write\((?:""([^""]+)""|(\w+))").Select(match => match.Groups[1].Success
                    ? match.Groups[1].Value
                    : Regex.Match(source, $@"const string {match.Groups[2].Value} = ""([^""]+)""").Groups[1].Value);
            }).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(known.Stored.Keys.Order(StringComparer.Ordinal), stored);
    }

    /// <summary>The Windows programs too, on any system: they are only read here, never run.</summary>
    private static IEnumerable<string> Compiled(string part)
    {
        var project = Path.Combine(Root(), "src", $"BelayConnect.{part}");
        var start = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", ["build", project, "-c", "Debug", "--nologo", "-v", "q",
            // Nothing of the build stays behind: a helper of it that did would keep what is read below open for ever.
            "-nodeReuse:false", "-p:UseSharedCompilation=false"])
        {
            RedirectStandardOutput = true,
        };
        using var build = System.Diagnostics.Process.Start(start)!;
        var said = build.StandardOutput.ReadToEnd();
        build.WaitForExit();
        Assert.True(build.ExitCode == 0, said);
        var made = Directory.EnumerateFiles(Path.Combine(project, "bin", "Debug"), "BelayConnect*.dll", SearchOption.AllDirectories).ToList();
        return made.GroupBy(Path.GetFileName).Select(same => same.OrderByDescending(File.GetLastWriteTimeUtc).First());
    }

    private static readonly Regex Collection = new(@"^System\.Collections\.(Generic|Concurrent)\.(?!I)");

    private static IEnumerable<string> Changing(string file)
    {
        using var stream = File.OpenRead(file);
        using var image = new PEReader(stream);
        var reader = image.GetMetadataReader();
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            var name = reader.GetString(type.Name);
            // The compiler's own: a method in the middle of waiting, a function's captured names. And what Windows is called with.
            if (name.Contains('<', StringComparison.Ordinal) || (type.Attributes & TypeAttributes.LayoutMask) != 0 || Space(reader, type) is var space && (space.StartsWith("Windows.Win32", StringComparison.Ordinal) || !space.StartsWith("BelayConnect", StringComparison.Ordinal))) continue;
            foreach (var each in type.GetFields())
            {
                var field = reader.GetFieldDefinition(each);
                var called = reader.GetString(field.Name);
                var fixedOnce = (field.Attributes & (FieldAttributes.InitOnly | FieldAttributes.Literal)) != 0;
                // A parameter of the class itself ("<x>P"), or a control of a window, set once by WPF.
                if (called.EndsWith(">P", StringComparison.Ordinal) || called == "_contentLoaded" || called == "value__") continue;
                var sort = field.DecodeSignature(new Names(), null);
                // A list that is always the same list can still change inside.
                if (sort.StartsWith("System.Windows.", StringComparison.Ordinal) || (fixedOnce && !Collection.IsMatch(sort))) continue;
                if (called[0] == '<') called = called[1..called.IndexOf('>', StringComparison.Ordinal)];
                yield return $"{name}.{called}";
            }
        }
    }

    private static string Space(MetadataReader reader, TypeDefinition type)
    {
        while (type.GetDeclaringType() is { IsNil: false } outer) type = reader.GetTypeDefinition(outer);
        return reader.GetString(type.Namespace);
    }

    private sealed class Names : ISignatureTypeProvider<string, object?>
    {
        public string GetArrayType(string elementType, ArrayShape shape) => elementType;
        public string GetByReferenceType(string elementType) => elementType;
        public string GetFunctionPointerType(MethodSignature<string> signature) => "";
        public string GetGenericInstantiation(string genericType, System.Collections.Immutable.ImmutableArray<string> typeArguments) => genericType;
        public string GetGenericMethodParameter(object? genericContext, int index) => "";
        public string GetGenericTypeParameter(object? genericContext, int index) => "";
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => elementType;
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSZArrayType(string elementType) => elementType;
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => reader.GetString(reader.GetTypeDefinition(handle).Name);
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
            $"{reader.GetString(reader.GetTypeReference(handle).Namespace)}.{reader.GetString(reader.GetTypeReference(handle).Name)}";
        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => "";
    }
}
