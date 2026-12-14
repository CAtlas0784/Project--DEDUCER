using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.VirtualFileSystem;

namespace Deducer.Media;

public enum PackageState { Readable, Locked, NotFound }

/// <summary>Package lookups over a mounted provider.</summary>
public sealed class Packages
{
    static Packages()
    {
        // Game classes that only add behaviour to an instanced static mesh store their instances like one: have the parser read
        // them as that (PCG water planes: the rivers), instead of as an untyped object without its instance data.
        foreach (var name in new[] { "PCGWaterISMComponent" })
            CUE4Parse.UE4.Assets.ObjectTypeRegistry.RegisterClass(name, typeof(CUE4Parse.UE4.Assets.Exports.Component.StaticMesh.UInstancedStaticMeshComponent));
    }

    private readonly Lazy<HashSet<ulong>> _locked;

    public Packages(DefaultFileProvider provider)
    {
        Provider = provider;
        _locked = new(() => provider.UnloadedVfs.OfType<IoStoreReader>()
            .SelectMany(r => r.TocResource.ChunkIds).Select(c => c.ChunkId).ToHashSet());
    }

    public DefaultFileProvider Provider { get; }

    /// <summary>Turns an object path (<c>/Game/Dir/Name.Object</c>) or file path into the provider's file path.</summary>
    public string? FilePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path == "None") return null;
        if (Find(path) is { } direct) return direct;
        var package = PackageName(path);
        // Engine plugin content mounts at /Niagara/ but sits under Engine/Plugins/FX/Niagara/Content/ in the archives.
        if (package.StartsWith("/Niagara/", StringComparison.OrdinalIgnoreCase))
            package = "Engine/Plugins/FX/Niagara/Content/" + package["/Niagara/".Length..];
        foreach (var ext in (string[])[".uasset", ".umap"])
            if (Find(Provider.FixPath(package + ext)) is { } found) return found;
        // A game plugin nested in another one (SilverPalace/Plugins/SPEngine/PCGToolLibrary) mounts at /PCGToolLibrary/ in the
        // object paths but the provider does not know that mount: the river plane mesh of the PCG water was "not found" for this.
        if (package.Length > 1 && package[0] == '/' && package.IndexOf('/', 1) is var cut and > 1
            && PluginRoots.Value.TryGetValue(package[1..cut], out var root))
            foreach (var ext in (string[])[".uasset", ".umap"])
                if (Find(root + package[(cut + 1)..] + ext) is { } viaPlugin) return viaPlugin;
        return null;
    }

    /// <summary>Plugin name to its content folder (<c>SilverPalace/Plugins/SPEngine/PCGToolLibrary/Content/</c>), from the file list.</summary>
    private Lazy<Dictionary<string, string>> PluginRoots => _pluginRoots ??= new(() =>
    {
        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Provider.Files.Keys)
        {
            var at = key.IndexOf("/Plugins/", StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            var content = key.IndexOf("/Content/", at, StringComparison.OrdinalIgnoreCase);
            if (content < 0) continue;
            var folder = key[..(content + "/Content/".Length)];
            var name = folder[..^"/Content/".Length];
            name = name[(name.LastIndexOf('/') + 1)..];
            roots.TryAdd(name, folder);
        }
        return roots;
    });
    private Lazy<Dictionary<string, string>>? _pluginRoots;

    private string? Find(string path) =>
        Provider.Files.TryGetValue(path, out var f) && f.Extension is "uasset" or "umap" ? f.Path : null;

    public static string PackageName(string path)
    {
        var slash = path.LastIndexOf('/');
        var dot = path.IndexOf('.', slash + 1);
        return dot < 0 ? path : path[..dot];
    }

    /// <summary>Locked means the package id is listed in the unencrypted chunk table of an archive that did not open.</summary>
    public PackageState State(string objectPath)
    {
        if (FilePath(objectPath) != null) return PackageState.Readable;
        return _locked.Value.Contains(FPackageId.FromName(PackageName(objectPath)).id) ? PackageState.Locked : PackageState.NotFound;
    }

    public GameFile File(string path) =>
        FilePath(path) is { } p ? Provider.Files[p] : throw new FileNotFoundException($"not in the opened archives: {path}");

    public IPackage Load(string path) => Provider.LoadPackage(File(path));

    public T? First<T>(string path) where T : UObject => Load(path).GetExports().OfType<T>().FirstOrDefault();

    /// <summary>Classes of the exports, read from the package header only.</summary>
    public HashSet<string> ClassNames(GameFile file) => Provider.LoadPackage(file) switch
    {
        IoPackage io => io.ExportMap.Select(e => io.ResolveObjectIndex(e.ClassIndex)?.Name.Text ?? "").ToHashSet(),
        Package p => p.ExportMap.Select(e => e.ClassName).ToHashSet(),
        _ => [],
    };

    /// <summary>Object path of an import or export, without loading it.</summary>
    public static string? ObjectPath(FPackageIndex? index)
    {
        if (index == null || index.IsNull) return null;
        try { return index.ResolvedObject?.GetPathName(); }
        catch { return null; }
    }

    public string? FilePath(FPackageIndex? index) => FilePath(ObjectPath(index));

    /// <summary>Changes when any opened archive changes.</summary>
    public string Stamp()
    {
        var text = string.Join("\n", Provider.MountedVfs.OfType<IAesVfsReader>()
            .Select(v => System.IO.File.Exists(v.Path) ? new FileInfo(v.Path) : null).Where(f => f != null)
            .Select(f => $"{f!.FullName}|{f.Length}|{f.LastWriteTimeUtc.Ticks}").Order(StringComparer.OrdinalIgnoreCase));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
    }
}
