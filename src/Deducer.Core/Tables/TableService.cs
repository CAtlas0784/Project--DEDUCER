using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Deducer.Core.Archives;

namespace Deducer.Core.Tables;

public sealed record TableItem(string Path, string Name, IReadOnlyList<PatchRef> Patches);
public sealed record TablePage(string Name, string Schema, IReadOnlyList<TableColumn> Columns, int Total,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    IReadOnlyList<string> ListColumns, int UnknownFields);
public sealed record LanguageTable(string Lang, string Path);

public sealed partial class TableService(GameLibrary library)
{
    private const int Cached = 16;
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    [GeneratedRegex(@"_([a-z]{2}(?:[-_]?[a-z]{2})?)$")] private static partial Regex LanguageSuffix();

    private readonly LinkedList<(FileCopy Copy, Table Table)> _recent = new();
    private readonly Lazy<IReadOnlyList<LanguageTable>> _languages = new(() => FindLanguages(library));

    public IReadOnlyList<LanguageTable> Languages => _languages.Value;

    public Page<TableItem> List(string? q = null, int offset = 0, int limit = 100)
    {
        var hits = library.Sorted.Where(f => f.Ext == "data" &&
            (string.IsNullOrEmpty(q) || f.Path.Contains(q, StringComparison.OrdinalIgnoreCase))).ToArray();
        return new Page<TableItem>(hits.Length,
            hits.Skip(offset).Take(limit).Select(f => new TableItem(f.Path, f.Name, f.PatchRefs)).ToArray());
    }

    public Table Load(string path, int? patch = null)
    {
        var copy = library.GetCopy(path, patch);
        lock (_recent)
        {
            var hit = _recent.FirstOrDefault(r => r.Copy == copy).Table;
            if (hit != null) return hit;
        }
        var table = TableDecoder.Decode(copy.Read());
        lock (_recent)
        {
            _recent.AddFirst((copy, table));
            if (_recent.Count > Cached) _recent.RemoveLast();
        }
        return table;
    }

    public TablePage Page(string path, int? patch = null, int offset = 0, int limit = 100, string? q = null)
    {
        var t = Load(path, patch);
        var rows = string.IsNullOrEmpty(q) ? t.Rows
            : t.Rows.Where(r => JsonSerializer.Serialize(r, Readable).Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();
        return new TablePage(t.Name, t.Schema, t.Columns, rows.Count, rows.Skip(offset).Take(limit).ToArray(), t.ListColumns, t.UnknownFields);
    }

    /// <summary>Rows <c>{table, id, text}</c> of every table in one language; <paramref name="lang"/> is a code from <see cref="Languages"/>.</summary>
    public Page<IReadOnlyDictionary<string, object?>> Text(string lang, string? q = null, int offset = 0, int limit = 100)
    {
        var tables = Languages.Where(l => l.Lang.Equals(lang, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (tables.Length == 0) throw new FileNotFoundException($"no language table: {lang}");
        var rows = tables.SelectMany(l => TextRows(l.Path)).Where(r => string.IsNullOrEmpty(q) ||
            r.Values.Any(v => v?.ToString()?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)).ToArray();
        return Page<IReadOnlyDictionary<string, object?>>.Of(rows, offset, limit);
    }

    private IEnumerable<IReadOnlyDictionary<string, object?>> TextRows(string path)
    {
        var t = Load(path);
        var name = library.Get(path).Name;
        return t.Rows.Select(r => new Dictionary<string, object?>
        {
            ["table"] = name,
            ["id"] = r.GetValueOrDefault(t.Columns[0].Name),
            ["text"] = r.GetValueOrDefault(t.Columns[1].Name),
        });
    }

    /// <summary>
    /// Tables named <c>*_lang</c> whose rows are exactly an integer id and one text. A suffix counts as a language
    /// when at least three such tables share the rest of their name, which keeps ordinary tables out.
    /// </summary>
    private static IReadOnlyList<LanguageTable> FindLanguages(GameLibrary library)
    {
        var found = library.Sorted
            .Where(f => f.Ext == "data" && LanguageSuffix().IsMatch(f.Name) && HasTextRows(f))
            .Select(f => (Path: f.Path, Lang: LanguageSuffix().Match(f.Name).Groups[1].Value)).ToArray();
        return PickLanguages(found);
    }

    internal static IReadOnlyList<LanguageTable> PickLanguages(IReadOnlyCollection<(string Path, string Lang)> candidates)
    {
        var codes = candidates.GroupBy(c => Path.ChangeExtension(c.Path, null)[..^c.Lang.Length].ToLowerInvariant())
            .Where(g => g.Count() >= 3).SelectMany(g => g.Select(c => c.Lang)).ToHashSet();
        return candidates.Where(c => codes.Contains(c.Lang)).Select(c => new LanguageTable(c.Lang, c.Path)).ToArray();
    }

    private static bool HasTextRows(GameFileEntry f)
    {
        try
        {
            var row = ProtoSchema.Parse(TableDecoder.ReadSchema(f.Latest.Read())).FindRows().Message!;
            return row.Fields is [{ Type: "uint32" or "uint64" or "int32" or "int64", Repeated: false }, { Type: "bytes" or "string", Repeated: false }];
        }
        catch (Exception e) when (e is FormatException or System.Text.DecoderFallbackException) { return false; }
    }
}
