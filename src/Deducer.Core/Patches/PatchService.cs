using Deducer.Core.Archives;
using Deducer.Core.Tables;

namespace Deducer.Core.Patches;

/// <param name="Kind"><c>added</c>: no older readable copy. <c>changed</c>: an older readable copy exists.</param>
public sealed record PatchFile(string Path, string Kind);
public sealed record PatchInfo(int Patch, string Version, IReadOnlyList<PatchFile> Files);

/// <param name="Kind"><c>table</c>, <c>text</c> or <c>binary</c>; only the matching members are filled.</param>
/// <param name="From">Older copy, or null when the file is new in this patch.</param>
public sealed record PatchDiff(string Path, string Kind, PatchRef? From, PatchRef To, long FromSize, long ToSize, bool Identical)
{
    public string? Key { get; init; }
    public IReadOnlyList<IReadOnlyDictionary<string, object?>>? Added { get; init; }
    public IReadOnlyList<IReadOnlyDictionary<string, object?>>? Removed { get; init; }
    public IReadOnlyList<ChangedRow>? Changed { get; init; }
    public IReadOnlyList<Hunk>? Hunks { get; init; }
}

public sealed class PatchService(GameLibrary library)
{
    public IReadOnlyList<PatchInfo> List() => library.Sorted
        .SelectMany(f => f.Copies.Select(c => c.Patch).Where(p => p > 0).Distinct()
            .Select(p => (Patch: p, File: new PatchFile(f.Path, f.Copies.Any(o => o.Patch < p) ? "changed" : "added"))))
        .GroupBy(x => x.Patch).OrderBy(g => g.Key)
        .Select(g => new PatchInfo(g.Key, library.PatchVersions.GetValueOrDefault(g.Key, ""), g.Select(x => x.File).ToArray()))
        .ToArray();

    /// <summary>Compares the copy of one patch with the newest older copy.</summary>
    public PatchDiff Diff(string path, int patch)
    {
        var entry = library.Get(path);
        var to = library.GetCopy(path, patch);
        var from = entry.Copies.Where(c => c.Patch < patch).MaxBy(c => c.Patch);
        var (b, a) = (to.Read(), from?.Read());
        var result = new PatchDiff(entry.Path, "binary", from?.Ref, to.Ref, a?.Length ?? 0, b.Length, a != null && a.AsSpan().SequenceEqual(b));
        if (entry.Ext == "data")
        {
            var rows = RowDiff.Compare(a == null ? null : TableDecoder.Decode(a), TableDecoder.Decode(b));
            return result with { Kind = "table", Key = rows.Key, Added = rows.Added, Removed = rows.Removed, Changed = rows.Changed };
        }
        return TextDiff.Decode(a ?? []) is { } before && TextDiff.Decode(b) is { } after
            ? result with { Kind = "text", Hunks = TextDiff.Compare(before, after) } : result;
    }
}
