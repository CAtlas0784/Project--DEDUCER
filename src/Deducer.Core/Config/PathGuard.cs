namespace Deducer.Core.Config;

/// <summary>Decides where the app may write.</summary>
public static class PathGuard
{
    public static bool IsInside(string path, string folder)
    {
        var child = Normalize(path) + Path.DirectorySeparatorChar;
        var parent = Normalize(folder) + Path.DirectorySeparatorChar;
        return child.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }

    public static void RequireOutside(string path, string gameDir, string what)
    {
        if (IsInside(path, gameDir)) throw new ConfigException($"{what} must not be inside the game folder");
    }

    /// <summary>Joins an untrusted relative path to a root and refuses anything that would leave the root.</summary>
    public static string Resolve(string root, string relative)
    {
        var parts = relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || relative.StartsWith('/') || relative.StartsWith('\\') || parts.Any(p => !IsSafeName(p)))
            throw new ArgumentException($"not a safe relative path: {relative}");
        var full = Path.Combine([Path.GetFullPath(root), .. parts]);
        if (!IsInside(full, root)) throw new ArgumentException($"path leaves the output folder: {relative}");
        return full;
    }

    private static bool IsSafeName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        var device = stem is "CON" or "PRN" or "AUX" or "NUL" or "CLOCK$" ||
                     stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]);
        return !device && name[^1] is not ('.' or ' ') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    /// <summary>Full path with junctions, symlinks and 8.3 short names expanded for the part that exists.</summary>
    private static string Normalize(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(current, part);
            try
            {
                FileSystemInfo? info = Directory.Exists(next) ? new DirectoryInfo(next) : File.Exists(next) ? new FileInfo(next) : null;
                if (info?.ResolveLinkTarget(true) is { } target) next = target.FullName;
                else if (info != null && part.Contains('~'))
                    next = Directory.EnumerateFileSystemEntries(current, part).FirstOrDefault() ?? next;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            current = next;
        }
        return Path.TrimEndingDirectorySeparator(current);
    }
}
