using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Deducer.Mcp;

using Row = IReadOnlyDictionary<string, object?>;

/// <summary>Short plain-text output.</summary>
internal static partial class Format
{
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    [GeneratedRegex(@"^\s*([\w.]+)\s*(=|~|>|<)\s*(.*?)\s*$", RegexOptions.Singleline)] private static partial Regex Condition();

    public static string Cell(object? value) => value switch
    {
        null => "",
        float f => f.ToString("0.####", CultureInfo.InvariantCulture),
        double d => d.ToString("0.####", CultureInfo.InvariantCulture),
        bool b => b ? "1" : "0",
        string s => s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "").Replace("\n", "\\n"),
        IFormattable n => n.ToString(null, CultureInfo.InvariantCulture),
        _ => Unwrap(JsonSerializer.Serialize(value, Compact)),
    };

    // Lists are stored inside a message whose only field is "items".
    private static string Unwrap(string json) => json.StartsWith("{\"items\":[") && json.EndsWith("]}") ? json[9..^1] : json;

    public static string Join(params object?[] cells) => string.Join('\t', cells.Select(Cell)).TrimEnd('\t');

    /// <summary>Head, as many rows as fit, then where to continue.</summary>
    public static string Page(string head, IReadOnlyList<string> rows, int offset, int total, int maxChars)
    {
        var room = maxChars - 50;
        if (head.Length > room) return Cut(head, room) + "\nmore: raise maxChars";
        var text = new StringBuilder(head);
        var shown = 0;
        foreach (var row in rows)
        {
            // A single row that is too long is cut, so every call moves forward.
            var line = shown == 0 ? Cut(row, Math.Max(1, room - text.Length - 1)) : row;
            if (shown > 0 && text.Length + 1 + line.Length > room) break;
            if (text.Length > 0) text.Append('\n');
            text.Append(line);
            shown++;
        }
        if (offset + shown < total) text.Append($"\nmore: offset={offset + shown} total={total}");
        else if (total == 0) text.Append(text.Length > 0 ? "\n(none)" : "(none)");
        return text.ToString();
    }

    public static string Cut(string s, int length) =>
        s.Length <= length ? s : s[..(char.IsHighSurrogate(s[length - 1]) ? length - 1 : length)] + "…";

    public static (string Head, List<string> Rows) Table(IReadOnlyList<Row> rows, IReadOnlyList<string> columns)
    {
        var cells = rows.Select(r => columns.Select(c => Cell(r.GetValueOrDefault(c))).ToArray()).ToArray();
        var used = Enumerable.Range(0, columns.Count).Where(i => cells.Any(c => c[i] is not ("" or "[]" or "{}"))).ToArray();
        return (string.Join('\t', used.Select(i => columns[i])), cells.Select(c => string.Join('\t', used.Select(i => c[i]))).ToList());
    }

    public static Func<Row, bool> Filter(string? text, IReadOnlyCollection<string> columns)
    {
        if (string.IsNullOrWhiteSpace(text)) return _ => true;
        var tests = new List<Func<Row, bool>>();
        foreach (var part in text.Split('&'))
        {
            if (Condition().Match(part) is not { Success: true } m) throw new ArgumentException($"bad filter: {part.Trim()}");
            var (name, op, value) = (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
            var column = columns.FirstOrDefault(c => c.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"no column: {name}");
            double limit = 0;
            if (op is ">" or "<" && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out limit)) throw new ArgumentException($"not a number: {value}");
            bool Number(Row r, out double n) => double.TryParse(Cell(r.GetValueOrDefault(column)), NumberStyles.Float, CultureInfo.InvariantCulture, out n);
            tests.Add(op switch
            {
                "=" => r => Cell(r.GetValueOrDefault(column)).Equals(value, StringComparison.OrdinalIgnoreCase),
                "~" => r => Cell(r.GetValueOrDefault(column)).Contains(value, StringComparison.OrdinalIgnoreCase),
                ">" => r => Number(r, out var n) && n > limit,
                _ => r => Number(r, out var n) && n < limit,
            });
        }
        return r => tests.All(t => t(r));
    }

    /// <summary>One message definition with its braces balanced, or null.</summary>
    public static string? Message(string proto, string name)
    {
        var m = Regex.Match(proto, $@"^[ \t]*message\s+{Regex.Escape(name)}\b", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var depth = 0;
        for (var i = m.Index; i < proto.Length; i++)
        {
            if (proto[i] == '{') depth++;
            else if (proto[i] == '}' && --depth == 0) return proto[m.Index..(i + 1)];
        }
        return null;
    }
}
