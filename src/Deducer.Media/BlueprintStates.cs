using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Objects.UObject;
using Newtonsoft.Json.Linq;

namespace Deducer.Media;

/// <summary>
/// The sections a character blueprint hides per <c>Status</c> (weapons put away, a swapped collar). Its
/// <c>StatSwitch</c> function (some blueprints spell it <c>StatSwich</c>) compares <c>Status</c> with a number, sets a list of material slot names and passes it,
/// with one mesh component, to the game's "Hidden Mat Logic".
/// </summary>
/// <param name="Default">The class's own <c>Status</c>.</param>
/// <param name="Hidden">Material indices of the mesh hidden in each state; <see cref="Otherwise"/> for a state without its own.</param>
public sealed record MeshStates(int Default, IReadOnlyDictionary<int, int[]> Hidden)
{
    /// <summary>Key of an <c>else</c> branch: every state the switch does not name.</summary>
    public const int Otherwise = -1;
}

internal sealed class BlueprintStates(Packages packages)
{
    private sealed record Rules(int Default, List<(int State, string Component, string[] Names)> Entries);

    private readonly Dictionary<string, Rules?> _rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    /// <summary>The states of one mesh component, or null when the blueprint hides nothing of it.</summary>
    public MeshStates? Of(string blueprint, string component, string mesh)
    {
        Rules? rules;
        lock (_gate)
            if (!_rules.TryGetValue(blueprint, out rules)) _rules[blueprint] = rules = Read(blueprint, 0);
        var mine = rules?.Entries.Where(e => e.Component.Equals(component, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (mine is not { Length: > 0 }) return null;
        if (packages.Load(mesh).GetExports().OfType<USkeletalMesh>().FirstOrDefault()?.SkeletalMaterials is not { } slots) return null;
        bool Named(int i, string name) => (slots[i].MaterialSlotName?.Text.Equals(name, StringComparison.OrdinalIgnoreCase) ?? false)
                                          || (slots[i].MaterialInterface?.Name.ToString().Equals(name, StringComparison.OrdinalIgnoreCase) ?? false);
        var hidden = mine.GroupBy(e => e.State).ToDictionary(g => g.Key,
            g => Enumerable.Range(0, slots.Length).Where(i => g.Any(e => e.Names.Any(n => Named(i, n)))).ToArray());
        return hidden.Values.Any(v => v.Length > 0) ? new MeshStates(rules!.Default, hidden) : null;
    }

    private Rules? Read(string blueprint, int depth)
    {
        if (depth > 3 || packages.FilePath(blueprint) is not { } file) return null;
        UObject[] exports;
        // Function bytecode is only parsed when asked for.
        var provider = packages.Provider;
        var before = provider.ReadScriptData;
        provider.ReadScriptData = true;
        try { exports = packages.Load(file).GetExports().ToArray(); }
        finally { provider.ReadScriptData = before; }

        var defaults = exports.FirstOrDefault(e => e.Name.StartsWith("Default__", StringComparison.Ordinal));
        var status = defaults?.Properties.FirstOrDefault(p => p.Name.Text == "Status")?.Tag?.GenericValue is int s ? s : (int?)null;
        var function = exports.FirstOrDefault(e => e.ExportType == "Function" && e.Name is "StatSwitch" or "StatSwich");
        if (function == null)
        {
            // A child blueprint without its own switch uses its parent's.
            var parent = exports.OfType<UStruct>().FirstOrDefault(e => e.ExportType.EndsWith("GeneratedClass", StringComparison.Ordinal))?.SuperStruct;
            var from = parent?.ResolvedObject?.Package.Name;
            var inherited = from != null && from.StartsWith("/Game/", StringComparison.Ordinal) ? Read(from, depth + 1) : null;
            return inherited == null ? null : inherited with { Default = status ?? inherited.Default };
        }

        var entries = new List<(int, string, string[])>();
        int? state = null;
        var compared = false;
        string[] names = [];
        // A function is written as an object reference or as a bare name.
        static string? Called(JToken? f) => f is JObject j ? (string?)j["ObjectName"] : f?.ToString();
        void Visit(JToken token)
        {
            if (token is JObject o && (string?)o["Token"] is { } op)
            {
                if ((Called(o["Function"]) ?? Called(o["StackNode"]))?.Contains("EqualEqual_IntInt") == true)
                    {
                    state = o.Descendants().OfType<JObject>().Where(d => (string?)d["Token"] == "EX_IntConst").Select(d => (int?)d["Value"]).FirstOrDefault();
                    compared = true;
                }
                // Leaving a branch: what follows without a new comparison is its `else`.
                else if (op == "EX_Jump" && compared) state = MeshStates.Otherwise;
                else if (op == "EX_SetArray")
                    names = o.Descendants().OfType<JObject>().Where(d => (string?)d["Token"] == "EX_NameConst").Select(d => (string)d["Value"]!).ToArray();
                else if (Called(o["Function"])?.Contains("Hidden Mat Logic") == true && state is { } at)
                {
                    var component = o.Descendants().OfType<JObject>().Where(d => (string?)d["Token"] == "EX_InstanceVariable")
                        .Select(d => (d["Variable"] as JObject)?["Property"] as JObject).FirstOrDefault(p => (string?)p?["Type"] == "ObjectProperty");
                    if ((string?)component?["Name"] is { } name) entries.Add((at, name, names));
                }
            }
            foreach (var child in token.Children()) Visit(child);
        }
        if (JObject.FromObject(function)["ScriptBytecode"] is { } code) Visit(code);
        return new Rules(status ?? 0, entries);
    }
}
