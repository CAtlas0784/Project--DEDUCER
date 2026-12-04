namespace Deducer.Media;

/// <summary>Sorts sequence files by the folder the game keeps them in. Only folder words are used, never asset names.</summary>
public static class TimelineGroups
{
    /// <summary>
    /// The folder that says what a sequence is for: the chapter under <c>SeqRes</c>, the kind under <c>LevelSequence</c>
    /// or <c>LevelSequenceRes</c>, or else the folder under <c>ArtRes</c>.
    /// </summary>
    public static string Of(string path)
    {
        var parts = path.Replace((char)92, '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var content = Array.FindIndex(parts, p => p.Equals("Content", StringComparison.OrdinalIgnoreCase));
        var dirs = parts[(content + 1)..^1];
        string After(string word) => Array.FindIndex(dirs, d => d.Equals(word, StringComparison.OrdinalIgnoreCase)) is var i and >= 0 && i + 1 < dirs.Length ? dirs[i + 1] : "";
        var group = After("SeqRes") is { Length: > 0 } chapter ? chapter
            : After("LevelSequenceRes") is { Length: > 0 } res ? res
            : After("LevelSequence") is { Length: > 0 } kind ? kind
            : After("ArtRes") is { Length: > 0 } art ? art
            : dirs.FirstOrDefault() ?? "";
        return group.Equals("CharShow", StringComparison.OrdinalIgnoreCase) ? "CharacterShow" : group;
    }

    /// <summary>A scene folder ending in <c>_H</c> holds the hero's version of a scene.</summary>
    public static bool IsHero(string path) =>
        path.Replace((char)92, '/').Split('/').SkipLast(1).Any(d => d.EndsWith("_H", StringComparison.OrdinalIgnoreCase));
}
