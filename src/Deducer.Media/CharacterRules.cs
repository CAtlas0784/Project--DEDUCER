using System.Text.RegularExpressions;

namespace Deducer.Media;

public sealed record CharacterPart(string Path, string Role);
public sealed record CharacterInfo(IReadOnlyList<CharacterPart> Parts, string? Skeleton);

/// <summary>Finds the meshes that make up one character, from file names in the same folder.</summary>
public static partial class CharacterRules
{
    [GeneratedRegex(@"^(?<stem>.+)_(?<part>Body|Face|Hair|Hat|Fur)(?<number>\d*)$", RegexOptions.IgnoreCase)]
    private static partial Regex PartName();

    [GeneratedRegex(@"_State\d+$", RegexOptions.IgnoreCase)] private static partial Regex StateName();
    [GeneratedRegex(@"_U(_V\d+)?$", RegexOptions.IgnoreCase)] private static partial Regex ShowName();

    private static string FileName(string path) => System.IO.Path.GetFileNameWithoutExtension(path);
    private static string Folder(string path) => path[..(path.LastIndexOf('/') + 1)];

    public static string Role(string path) => PartName().Match(FileName(path)) is not { Success: true } m ? "other" : m.Groups["part"].Value.ToLowerInvariant() switch
    {
        "body" => "body", "face" => "face", "hair" => "hair", "hat" => "hat", _ => "other",
    };

    /// <summary>
    /// A body gets one face, its hair (only the first when there is a hat), one hat and fur with the same stem. Alternative bodies (<c>_StateNN</c>) reuse the parts of
    /// the plain set, and a show set (<c>_U</c>) with missing pieces borrows them from the combat set (<c>_C</c>). Any other part stands alone.
    /// </summary>
    public static IReadOnlyList<CharacterPart> Assemble(string path, IEnumerable<string> models)
    {
        var parts = new List<CharacterPart> { new(path, Role(path)) };
        if (Role(path) != "body") return parts;
        var all = models.Where(m => Role(m) != "body" && PartName().IsMatch(FileName(m))).ToArray();
        var stem = PartName().Match(FileName(path)).Groups["stem"].Value;
        var plain = StateName().Replace(stem, "");
        var candidates = new List<(string Folder, string Stem)> { (Folder(path), stem), (Folder(path), plain) };
        if (ShowName().IsMatch(plain))
        {
            var parent = Folder(Folder(path).TrimEnd('/'));
            candidates.Add((parent + "*", ShowName().Replace(plain, "_C")));
        }
        foreach (var group in (string[])["face", "hair", "hat", "fur"])
            foreach (var (folder, wanted) in candidates)
            {
                var found = all.Where(m => InFolder(m, folder) && PartName().Match(FileName(m)) is var p
                        && p.Groups["stem"].Value.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                        && p.Groups["part"].Value.Equals(group, StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.OrdinalIgnoreCase).ToArray();
                if (found.Length == 0) continue;
                parts.AddRange((group is "face" or "hat" ? found.Take(1) : found).Select(f => new CharacterPart(f, Role(f))));
                break;
            }
        // The second hair is the version without a hat; it would stick out through one.
        var hairs = parts.Where(p => p.Role == "hair").Skip(1).ToArray();
        return parts.Any(p => p.Role == "hat") ? parts.Except(hairs).ToArray() : parts;
    }

    private static bool InFolder(string path, string folder) => folder.EndsWith('*')
        ? Folder(Folder(path).TrimEnd('/')).Equals(folder[..^1], StringComparison.OrdinalIgnoreCase)
        : Folder(path).Equals(folder, StringComparison.OrdinalIgnoreCase);
}
