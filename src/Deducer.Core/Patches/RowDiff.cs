using System.Text.Encodings.Web;
using System.Text.Json;
using Deducer.Core.Tables;

namespace Deducer.Core.Patches;

using Row = IReadOnlyDictionary<string, object?>;

public sealed record FieldChange(string Name, object? Before, object? After);
public sealed record ChangedRow(object? Key, IReadOnlyList<FieldChange> Fields);

/// <param name="Key">Column that matches rows, or null when no column is unique and rows are matched by position.</param>
public sealed record RowDiffResult(string? Key, IReadOnlyList<Row> Added, IReadOnlyList<Row> Removed, IReadOnlyList<ChangedRow> Changed);

public static class RowDiff
{
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static RowDiffResult Compare(Table? before, Table? after)
    {
        var (a, b) = (before?.Rows ?? [], after?.Rows ?? []);
        var key = ChooseKey(before, after);
        Func<Row, int, string> id = key == null ? (_, i) => i.ToString() : (r, _) => Canonical(r[key]);
        var old = a.Select((r, i) => (Id: id(r, i), Row: r)).ToDictionary(x => x.Id, x => x.Row);
        var added = new List<Row>();
        var changed = new List<ChangedRow>();
        for (var i = 0; i < b.Count; i++)
        {
            if (!old.Remove(id(b[i], i), out var match))
            {
                added.Add(b[i]);
                continue;
            }
            var fields = Changes(match, b[i]);
            if (IsRealChange(match, b[i], fields)) changed.Add(new ChangedRow(key == null ? i : b[i][key], fields));
        }
        return new RowDiffResult(key, added, old.Values.ToArray(), changed);
    }

    /// <summary>Decides whether two rows with the same key count as really changed.</summary>
    /// <param name="changes">Every field whose value differs. Empty when the rows are identical.</param>
    public static bool IsRealChange(Row before, Row after, IReadOnlyList<FieldChange> changes)
    {
        // TODO(human): choose which differences matter, for example ignore edits that only change spaces in a text.
        return changes.Count > 0;
    }

    /// <summary>First single-value column that is filled in and unique in both versions.</summary>
    public static string? ChooseKey(Table? before, Table? after)
    {
        var tables = new[] { before, after }.OfType<Table>().ToArray();
        return tables.Length == 0 ? null : tables[^1].Columns
            .Where(c => !c.Repeated && ProtoSchema.Scalars.Contains(c.Type) && c.Type is not ("float" or "double" or "bool"))
            .Select(c => c.Name).FirstOrDefault(name => tables.All(t => IsUnique(t, name)));
    }

    private static bool IsUnique(Table t, string column)
    {
        var seen = new HashSet<string>();
        return t.Rows.All(r => r.TryGetValue(column, out var v) && seen.Add(Canonical(v)));
    }

    private static List<FieldChange> Changes(Row before, Row after) => before.Keys.Union(after.Keys)
        .Select(k => new FieldChange(k, before.GetValueOrDefault(k), after.GetValueOrDefault(k)))
        .Where(c => Canonical(c.Before) != Canonical(c.After)).ToList();

    /// <summary>Text that is equal exactly when two decoded values are equal.</summary>
    private static string Canonical(object? value) => JsonSerializer.Serialize(value, Readable);
}
