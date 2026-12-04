using System.Text.RegularExpressions;

namespace Deducer.Core.Archives;

/// <summary>One stored copy of a file, described by the archive it sits in.</summary>
public sealed record CopyInfo(int Patch, string Version, string Package, string Archive, long Size, string ArchivePath = "");

/// <summary>Pure rules for patch numbers, versions, duplicates and locked packs.</summary>
public static partial class CopyRules
{
    [GeneratedRegex(@"_(\d+)_P$", RegexOptions.IgnoreCase)] private static partial Regex PatchSuffix();
    [GeneratedRegex(@"-(\d+(?:\.\d+)+)(?=-|$)")] private static partial Regex PackageVersion();

    /// <summary><c>X_3_P</c> is patch 3. No suffix, or <c>X_0_P</c>, belongs to the base download.</summary>
    public static int PatchOf(string archiveStem) =>
        PatchSuffix().Match(archiveStem) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) ? n : 0;

    public static string VersionOf(string package) => PackageVersion().Match(package) is { Success: true } m ? m.Groups[1].Value : "";

    /// <summary>Package folder text before the version plus any tag after it: <c>DLC-1.2.3-English-001</c> is <c>DLC English</c>.</summary>
    public static string CategoryOf(string package)
    {
        if (PackageVersion().Match(package) is not { Success: true } m) return package;
        var tags = package[(m.Index + m.Length)..].Split('-', StringSplitOptions.RemoveEmptyEntries).Where(t => !t.All(char.IsDigit));
        return string.Join(' ', tags.Prepend(package[..m.Index]));
    }

    /// <summary>Most common version per patch number among packages that state one.</summary>
    public static Dictionary<int, string> VersionsByPatch(IEnumerable<(int Patch, string Version)> archives) =>
        archives.Where(a => a.Version != "").GroupBy(a => a.Patch).ToDictionary(g => g.Key,
            g => g.GroupBy(a => a.Version).OrderByDescending(v => v.Count()).ThenBy(v => v.Key, StringComparer.Ordinal).First().Key);

    /// <summary>
    /// Same archive name, patch and size is one copy stored in two folders; the one whose package states a version is kept.
    /// Result is ordered newest first; at the same patch number <c>X_0_P</c> overrides <c>X</c>.
    /// </summary>
    public static List<T> Dedupe<T>(IEnumerable<T> copies, Func<T, CopyInfo> info) => copies
        .GroupBy(c => (info(c).Archive.ToLowerInvariant(), info(c).Patch, info(c).Size))
        .Select(g => g.OrderByDescending(c => VersionOf(info(c).Package) != "").ThenBy(c => info(c).Package, StringComparer.Ordinal).First())
        .OrderByDescending(c => info(c).Patch)
        .ThenByDescending(c => Path.GetFileNameWithoutExtension(info(c).Archive).EndsWith("_P", StringComparison.OrdinalIgnoreCase))
        .ThenBy(c => info(c).Archive, StringComparer.Ordinal)
        .ToList();
}
