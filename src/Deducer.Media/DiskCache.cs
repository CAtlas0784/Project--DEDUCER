using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Deducer.Media;

/// <summary>Converted files under <c>folder/stamp-vN</c>. Sibling game stamps are preserved while older converters for the same stamp are removed.</summary>
public sealed class DiskCache
{
    /// <summary>Raise when any converter output changes.</summary>
    public const int ConverterVersion = 3;

    private readonly string _root;
    private readonly string _current;
    private readonly ConcurrentDictionary<string, Lazy<byte[]>> _making = new();

    public DiskCache(string folder, string stamp, string gameDir)
    {
        _root = Path.Combine(Path.GetFullPath(folder), "media");
        var game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDir)) + Path.DirectorySeparatorChar;
        if ((_root + Path.DirectorySeparatorChar).StartsWith(game, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("the cache folder must not be inside the game folder");
        _current = Path.Combine(_root, $"{stamp}-v{ConverterVersion}");
        Directory.CreateDirectory(_current);
        // Keep the cache from growing without limit: the oldest entries go first (they are never rewritten).
        _ = Task.Run(() => Trim(MaxBytes()));
        var prefix = $"{stamp}-v";
        foreach (var old in Directory.GetDirectories(_root))
        {
            var name = Path.GetFileName(old);
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !old.Equals(_current, StringComparison.OrdinalIgnoreCase))
                TryDelete(old);
        }
    }

    /// <summary>The size the cache may keep: 3 GB, or <c>DEDUCER_CACHE_MAX_MB</c> when set.</summary>
    private static long MaxBytes() =>
        long.TryParse(Environment.GetEnvironmentVariable("DEDUCER_CACHE_MAX_MB"), out var mb) && mb > 0 ? mb * 1024 * 1024 : 3L * 1024 * 1024 * 1024;

    /// <summary>Deletes the oldest entries until the cache is at most <paramref name="maxBytes"/> (down to 80% of it, so it does not trim on every start).</summary>
    private void Trim(long maxBytes)
    {
        try
        {
            var files = new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
            var total = files.Sum(f => f.Length);
            if (total <= maxBytes) return;
            var target = maxBytes / 10 * 8;
            foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= target) break;
                try { total -= f.Length; f.Delete(); } catch (IOException) { total += f.Length; } catch (UnauthorizedAccessException) { total += f.Length; }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The stored entry, or null when there is none (never makes one).</summary>
    public byte[]? TryGet(string kind, string key)
    {
        var safeKind = kind.Replace(':', '-').Replace('/', '-').Replace(Convert.ToChar(92), '-');
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())))[..32].ToLowerInvariant();
        try { return File.ReadAllBytes(Path.Combine(_current, safeKind, name[..2], name)); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public byte[] GetOrAdd(string kind, string key, Func<byte[]> make)
    {
        var safeKind = kind.Replace(':', '-').Replace('/', '-').Replace('\\', '-');
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())))[..32].ToLowerInvariant();
        var file = Path.Combine(_current, safeKind, name[..2], name);
        try { return File.ReadAllBytes(file); }
        catch (IOException) { }
        // One caller makes an entry; others asking for it meanwhile share the result.
        var job = _making.GetOrAdd(file, _ => new Lazy<byte[]>(() => Save(file, make())));
        try { return job.Value; }
        finally { _making.TryRemove(new KeyValuePair<string, Lazy<byte[]>>(file, job)); }
    }

    private static byte[] Save(string file, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = $"{file}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(temp, data);
        try { File.Move(temp, file, true); }
        // Another process wrote the same entry and it is being read.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { TryDeleteFile(temp); }
        return data;
    }

    public long Bytes() => Directory.Exists(_root)
        ? new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
        : 0;

    public long Clear()
    {
        var before = Bytes();
        TryDelete(_root);
        return before - Bytes();
    }

    private static void TryDelete(string folder)
    {
        try { Directory.Delete(folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFile(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
