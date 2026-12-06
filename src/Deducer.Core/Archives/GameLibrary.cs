using System.Text.RegularExpressions;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.VirtualFileSystem;
using Deducer.Core.Config;

namespace Deducer.Core.Archives;

public sealed record Page<T>(int Total, IReadOnlyList<T> Items)
{
    public static Page<T> Of(IReadOnlyList<T> all, int offset, int limit) => new(all.Count, all.Skip(offset).Take(limit).ToArray());
}

public sealed record Counts(int Paks, int Utocs, int LockedPaks, int LockedUtocs, int Files);
public sealed record PatchRef(int Patch, string Version, string Package);
public sealed record FileItem(string Path, long Size, string Ext, IReadOnlyList<PatchRef> Patches);
/// <param name="Packages">Unreal packages listed in the pack's unencrypted chunk table; 0 when it has no utoc.</param>
public sealed record LockedPack(string Name, string Package, string Category, long Bytes, int Packages);
public sealed record KnownName(string Pack, string Name);

public sealed class FileCopy
{
    internal FileCopy(GameFile file, CopyInfo info) => (File, Info) = (file, info);
    public GameFile File { get; }
    public CopyInfo Info { get; }
    public int Patch => Info.Patch;
    public PatchRef Ref => new(Info.Patch, Info.Version, Info.Package);
    public byte[] Read() => File.Read();
}

public sealed class GameFileEntry
{
    internal GameFileEntry(string path, IReadOnlyList<FileCopy> copies) => (Path, Copies) = (path, copies);
    public string Path { get; }
    /// <summary>Newest first, duplicates removed.</summary>
    public IReadOnlyList<FileCopy> Copies { get; }
    public FileCopy Latest => Copies[0];
    public string Ext => System.IO.Path.GetExtension(Path).TrimStart('.').ToLowerInvariant();
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    public FileItem ToItem() => new(Path, Latest.Info.Size, Ext, PatchRefs);
    public IReadOnlyList<PatchRef> PatchRefs =>
        Copies.Select(c => c.Ref).ToArray();
}

/// <summary>Every readable file of one install, opened read-only.</summary>
public sealed class GameLibrary : IDisposable
{
    private readonly Dictionary<string, GameFileEntry> _files = new(StringComparer.OrdinalIgnoreCase);

    public DefaultFileProvider Provider { get; }
    public string GameDir { get; }
    public string Version { get; }
    public Counts Counts { get; }
    public int RawCopiesBeforeDedupe { get; }
    public IReadOnlyDictionary<string, GameFileEntry> Files => _files;
    /// <summary>All entries ordered by path.</summary>
    public IReadOnlyList<GameFileEntry> Sorted { get; }
    public IReadOnlyList<LockedPack> Locked { get; }
    /// <summary>Archives that neither opened nor need a key of their own. Normally empty.</summary>
    public IReadOnlyList<string> Failed { get; }
    /// <summary>Patch number to game version, taken from package folder names.</summary>
    public IReadOnlyDictionary<int, string> PatchVersions { get; }

    public static GameLibrary Open(DeducerSettings settings, bool readShaderMaps = false)
    {
        if (string.IsNullOrEmpty(settings.GameDir))
            throw new ConfigException("Silver Palace was not found: set game_dir in config/settings.json");
        var keys = new Dictionary<FGuid, ArchiveKey>();
        if (settings.KeyOrNull != null) keys[new FGuid()] = settings.KeyOrNull;
        return Open(settings.GameDir, keys, readShaderMaps);
    }

    public static GameLibrary Open(string gameDir, IReadOnlyDictionary<FGuid, ArchiveKey>? keys, bool readShaderMaps = false)
    {
        var provider = new DefaultFileProvider(Path.Combine(gameDir, "SilverPalace"), SearchOption.AllDirectories,
            new VersionContainer(EGame.GAME_UE5_4), StringComparer.OrdinalIgnoreCase);
        provider.ReadShaderMaps = readShaderMaps;
        try
        {
            provider.Initialize();
            // Populate provider.Keys and unlock encrypted archives BEFORE Mount(), so unencrypted-index .paks
            // containing per-entry encrypted files (e.g. Base-Ini patches) still receive their bound AesKey.
            if (keys != null && keys.Count > 0)
            {
                provider.SubmitKeys(keys.Select(kv => new KeyValuePair<FGuid, FAesKey>(kv.Key, new FAesKey(kv.Value.Reveal()))));
            }
            provider.Mount();
            provider.PostMount();
            IoStoreCompatibility.PatchSilverPalaceContainerHeaders(provider);
            return new GameLibrary(provider, gameDir);
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    private GameLibrary(DefaultFileProvider provider, string gameDir)
    {
        (Provider, GameDir) = (provider, gameDir);
        var mounted = provider.MountedVfs.ToArray();
        PatchVersions = CopyRules.VersionsByPatch(mounted.Select(v =>
            (CopyRules.PatchOf(Path.GetFileNameWithoutExtension(v.Name)), CopyRules.VersionOf(PackageOf(v.Path)))));

        var copies = mounted.SelectMany(v =>
        {
            var package = PackageOf(v.Path);
            var patch = CopyRules.PatchOf(Path.GetFileNameWithoutExtension(v.Name));
            var version = CopyRules.VersionOf(package) is { Length: > 0 } own ? own
                : patch == 0 && ReadVersion(Path.Combine(Path.GetDirectoryName(v.Path)!, "version.txt")) is { } installed ? installed
                : PatchVersions.GetValueOrDefault(patch, "");
            return v.Files.Values.Select(f => new FileCopy(f, new CopyInfo(patch, version, package, v.Name, f.Size, v.Path)));
        });
        foreach (var g in copies.GroupBy(c => c.File.Path, StringComparer.OrdinalIgnoreCase))
            _files[g.Key] = new GameFileEntry(g.First().File.Path, CopyRules.Dedupe(g, c => c.Info));
        Sorted = _files.Values.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray();

        // Locked archives name a key of their own. global.utoc opens but lists no files, so it is never mounted.
        var unloaded = provider.UnloadedVfs.ToArray();
        var locked = unloaded.Where(v => v.IsEncrypted).ToArray();
        var fileless = unloaded.Where(v => !v.IsEncrypted && v is IoStoreReader { HasDirectoryIndex: false }).ToArray();
        Failed = unloaded.Except(locked).Except(fileless).Select(v => v.Path).ToArray();
        Locked = locked.GroupBy(v => Path.ChangeExtension(v.Path, null), StringComparer.OrdinalIgnoreCase)
            .Select(ToLockedPack).OrderBy(p => p.Package, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();
        RawCopiesBeforeDedupe = mounted.Sum(v => v.Files.Count);
        Counts = new Counts(mounted.Count(IsPak), mounted.Count(v => !IsPak(v)) + fileless.Length,
            locked.Count(IsPak), locked.Count(v => !IsPak(v)), _files.Count);
        Version = ReadVersion(Path.Combine(gameDir, "SilverPalace", "Saved", "Version", "Version.txt"))
            ?? PatchVersions.OrderBy(p => p.Key).LastOrDefault().Value
            ?? GuessVersionFromLocked(Locked)
            ?? "";
    }

    public GameFileEntry Get(string path) => _files.GetValueOrDefault(path) ?? throw new FileNotFoundException($"not in the readable archives: {path}");

    /// <summary>The copy of one patch, or the newest when <paramref name="patch"/> is null.</summary>
    public FileCopy GetCopy(string path, int? patch = null)
    {
        var entry = Get(path);
        return patch == null ? entry.Latest : entry.Copies.FirstOrDefault(c => c.Patch == patch)
            ?? throw new FileNotFoundException($"no copy from patch {patch}: {path}");
    }

    public byte[] Read(string path, int? patch = null) => GetCopy(path, patch).Read();

    public Page<FileItem> Search(string? q = null, string? ext = null, string? dir = null, int? patch = null, int offset = 0, int limit = 100)
    {
        var folder = string.IsNullOrEmpty(dir) ? null : dir.TrimEnd('/') + "/";
        var hits = Sorted.Where(f =>
            (string.IsNullOrEmpty(q) || f.Path.Contains(q, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrEmpty(ext) || f.Ext.Equals(ext.TrimStart('.'), StringComparison.OrdinalIgnoreCase)) &&
            (folder == null || f.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) &&
            (patch == null || f.Copies.Any(c => c.Patch == patch))).ToArray();
        return new Page<FileItem>(hits.Length, hits.Skip(offset).Take(limit).Select(f => f.ToItem()).ToArray());
    }

    public IReadOnlyList<LockedPack> SearchLocked(string? q) => string.IsNullOrEmpty(q) ? Locked : Locked.Where(p =>
        p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Package.Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();

    /// <summary>Names recovered for locked packs: <c>pack TAB name</c> lines. Null when the report does not exist.</summary>
    public static Page<KnownName>? KnownLockedNames(string outputDir, string? q = null, int offset = 0, int limit = 500)
    {
        var file = Path.Combine(outputDir, "reports", "locked_known_names.tsv");
        if (!File.Exists(file)) return null;
        var rows = File.ReadLines(file).Select(l => l.Split('\t')).Where(c => c.Length >= 2 && !(c[0] == "pack" && c[1] == "name"))
            .Select(c => new KnownName(c[0], c[1]))
            .Where(n => string.IsNullOrEmpty(q) || n.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || n.Pack.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return Page<KnownName>.Of(rows, offset, limit);
    }

    public void Dispose() => Provider.Dispose();

    private static LockedPack ToLockedPack(IGrouping<string, IAesVfsReader> parts)
    {
        var name = Path.GetFileName(parts.Key);
        var package = PackageOf(parts.Key);
        var bytes = Directory.EnumerateFiles(Path.GetDirectoryName(parts.Key)!, name + "*")
            .Where(f => BelongsTo(Path.GetFileName(f), name)).Sum(f => new FileInfo(f).Length);
        var packages = parts.OfType<IoStoreReader>().Sum(r => r.TocResource.ChunkIds.Count(c =>
            c.ChunkType == (byte)EIoChunkType5.ExportBundleData));
        return new LockedPack(name, package, CopyRules.CategoryOf(package), bytes, packages);
    }

    private static bool BelongsTo(string file, string stem) =>
        Regex.IsMatch(file[stem.Length..], @"^(_s\d+)?\.(pak|utoc|ucas|sig)$", RegexOptions.IgnoreCase);

    private static bool IsPak(IVfsReader v) => v.Name.EndsWith(".pak", StringComparison.OrdinalIgnoreCase);
    private static string PackageOf(string archivePath) => Path.GetFileName(Path.GetDirectoryName(archivePath)) ?? "";

    private static string? GuessVersionFromLocked(IReadOnlyList<LockedPack> locked) =>
        locked.Select(l => CopyRules.VersionOf(l.Package)).Where(v => v != "").OrderDescending(StringComparer.Ordinal).FirstOrDefault();

    private static string? ReadVersion(string file)
    {
        if (!File.Exists(file)) return null;
        var m = Regex.Match(File.ReadAllText(file), @"\d+(\.\d+){2,}");
        return m.Success ? m.Value : null;
    }
}
