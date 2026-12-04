using System.Text;
using System.Text.RegularExpressions;

namespace Deducer.Core.Protocol;

/// <param name="Direction"><c>CS</c> client to server, <c>SC</c> server to client, empty when the name does not say.</param>
/// <param name="Message">Best guess from names only; the game does not ship a command-to-message table.</param>
/// <param name="Match"><c>name</c>: same name apart from case and underscores. <c>words</c>: same words in another order.
/// <c>loose</c>: same words when request/response/notify markers are ignored. Null when there is no single candidate.</param>
public sealed record Command(int Id, string Name, string Direction, string Comment, string? Message, string? Match);

/// <summary>Pure text parsing of the protocol files.</summary>
public static partial class ProtocolIndex
{
    [GeneratedRegex(@"\benum\s+\w+\s*\{(.*?)\}", RegexOptions.Singleline)] private static partial Regex EnumBody();
    [GeneratedRegex(@"^\s*(\w+)\s*=\s*(-?\d+)\s*(?:\[[^\]]*\])?\s*;\s*(?://(.*))?$")] private static partial Regex EnumValue();
    [GeneratedRegex(@"^\s*message\s+(\w+)", RegexOptions.Multiline)] private static partial Regex MessageName();
    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z][a-z]*|[a-z]+|\d+")] private static partial Regex Word();

    private static readonly Dictionary<string, string> Roles = new()
    {
        ["req"] = "req", ["res"] = "rsp", ["rsp"] = "rsp", ["ack"] = "rsp", ["ntf"] = "ntf", ["notify"] = "ntf",
    };

    public static IReadOnlyList<string> Messages(string proto) =>
        MessageName().Matches(proto).Select(m => m.Groups[1].Value).ToArray();

    public static IReadOnlyList<Command> Commands(string cmdProto, IEnumerable<string> messages)
    {
        var names = messages.Distinct().ToArray();
        (string Kind, ILookup<string, string> Index, Func<string, string> Key)[] passes =
        [
            ("name", names.ToLookup(Plain), Plain),
            ("words", names.ToLookup(Words), Words),
            ("loose", names.ToLookup(LooseWords), LooseWords),
        ];
        var result = new List<Command>();
        foreach (Match body in EnumBody().Matches(cmdProto))
        {
            var above = new StringBuilder();
            foreach (var line in body.Groups[1].Value.Split('\n'))
            {
                var text = line.Trim();
                if (text.StartsWith("//")) { above.Append(above.Length > 0 ? " " : "").Append(text.TrimStart('/', ' ')); continue; }
                if (EnumValue().Match(text) is { Success: true } m)
                {
                    var name = m.Groups[1].Value;
                    var comment = m.Groups[3].Value.Trim();
                    var (message, kind) = Find(name, passes);
                    result.Add(new Command(int.Parse(m.Groups[2].Value), name, Direction(name),
                        comment != "" ? comment : above.ToString(), message, kind));
                }
                above.Clear();
            }
        }
        return result;
    }

    private static (string?, string?) Find(string command, (string Kind, ILookup<string, string> Index, Func<string, string> Key)[] passes)
    {
        foreach (var (kind, index, key) in passes)
        {
            var hits = index[key(command)].ToArray();
            if (hits.Length == 1) return (hits[0], kind);
            if (hits.Length > 1) break;
        }
        return (null, null);
    }

    private static string Direction(string name) =>
        name.StartsWith("CS", StringComparison.OrdinalIgnoreCase) ? "CS" : name.StartsWith("SC", StringComparison.OrdinalIgnoreCase) ? "SC" : "";

    private static string Plain(string name) => name.Replace("_", "").ToLowerInvariant();
    private static string Words(string name) => string.Join('_', Split(name).Order(StringComparer.Ordinal));

    // Prefixed so that a name made only of role words cannot match everything.
    private static string LooseWords(string name) =>
        Direction(name) + "_" + string.Join('_', Split(name).Where(w => !Roles.ContainsValue(w)).Order(StringComparer.Ordinal));

    private static IEnumerable<string> Split(string name)
    {
        // The direction prefix may be glued to the next word.
        var prefix = Direction(name).ToLowerInvariant();
        if (prefix != "") yield return prefix;
        foreach (Match w in Word().Matches(name[prefix.Length..]))
        {
            var word = w.Value.ToLowerInvariant();
            yield return Roles.GetValueOrDefault(word, word);
        }
    }
}
