using Deducer.Core.Archives;
using Deducer.Core.Audio;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Export;
using Deducer.Core.Patches;
using Deducer.Core.Pipeline;
using Deducer.Core.Poses;
using Deducer.Core.Protocol;
using Deducer.Core.Security;
using Deducer.Core.Tables;
using Deducer.Core.Video;
using Deducer.Media;

namespace Deducer;

internal sealed class MediaConverterBridge(MediaService media) : IMediaConverterBridge
{
    public bool IsTextureAsset(string path) => media.IsTexture(path);
    public bool IsModelAsset(string path) => media.IsModel(path);
    public byte[] ConvertTexturePng(string path) => media.TexturePngUncached(path);
    public byte[] ConvertModelGlb(string path) => media.GlbUncached(path);

    public MediaUassetConversion? ConvertUasset(string path)
    {
        var r = media.ConvertUassetUncached(path, includeAnimations: false);
        return new MediaUassetConversion(r.Supported, r.Category, r.Format, r.RelativeSuffix, r.Bytes, r.Reason);
    }

    public MediaUassetConversion? ConvertUmap(string path)
    {
        var r = media.ConvertUmapUncached(path);
        return new MediaUassetConversion(r.Supported, r.Category, r.Format, r.RelativeSuffix, r.Bytes, r.Reason);
    }
}

/// <summary>Everything that reads one opened install. Compiled into both the app and the MCP server.</summary>
internal sealed record GameServices(
    DeducerSettings Settings,
    GameLibrary Library,
    TableService Tables,
    PatchService Patches,
    ProtocolService Protocol,
    VideoService Videos,
    Exporter Exporter,
    PoseStore Poses,
    MediaService Media,
    AudioService Audio,
    KnownAssetIndex? KnownIndex = null,
    ContainerScanResult? Scan = null,
    Func<string, PackageAvailabilityDetail>? Diagnose = null)
{
    public TimelineCatalog Timelines { get; } = new(Media, Audio);

    public void ClearInMemoryCaches()
    {
        Media.ClearInMemoryCaches();
        Audio.ClearInMemoryCaches();
    }

    public static GameServices Open(string root)
    {
        var settings = DeducerSettings.Load(root);
        var store = new SecureKeyStore();
        var discovery = KeyDiscoveryService.DiscoverAll(root, settings, store);
        var prelimScan = ContainerScanner.Scan(settings.GameDir, discovery);
        var library = GameLibrary.Open(settings.GameDir, prelimScan.ValidatedKeys);

        var knownIndex = KnownAssetIndexStore.TryLoad(settings.OutputDir, settings.GameDir, library.Version, library.Version);
        if (knownIndex == null && KnownAssetIndexStore.LocateSourceTsv(root, settings.OutputDir) is { } tsv)
        {
            var (loaded, preview) = KnownAssetImporter.ImportFile(tsv, library.Version);
            if (preview.CanImport && loaded != null) knownIndex = loaded;
        }
        var finalScan = ContainerScanner.Scan(settings.GameDir, discovery, knownIndex, library.Version);
        return FromLibrary(settings, library, knownIndex, finalScan);
    }

    public static GameServices FromLibrary(
        DeducerSettings settings,
        GameLibrary library,
        KnownAssetIndex? knownIndex = null,
        ContainerScanResult? scan = null,
        Func<string, PackageAvailabilityDetail>? diagnose = null)
    {
        var (tables, protocol, videos) = (new TableService(library), new ProtocolService(library), new VideoService(library));
        Func<string, PackageDiagnostic?>? mediaDiagnose = diagnose == null ? null : p =>
        {
            var d = diagnose(p);
            var reason = d.Status switch
            {
                AssetAvailabilityStatus.KEY_MISSING or AssetAvailabilityStatus.INDEX_LOCKED => "locked",
                AssetAvailabilityStatus.KNOWN_PATH_ONLY => "knownPathOnly",
                _ => "notFound",
            };
            return new PackageDiagnostic(reason, d.Status.ToString(), d.ContainerName, d.Reason);
        };
        var media = new MediaService(library.Provider, settings.CacheDir, settings.GameDir, mediaDiagnose);
        Func<string, string?>? audioDiagnose = diagnose == null ? null : p =>
        {
            var d = diagnose(p);
            return d.ContainerName != null ? $"{d.Status} ({d.ContainerName}): {d.Reason}" : $"{d.Status}: {d.Reason}";
        };
        return new GameServices(
            settings,
            library,
            tables,
            new PatchService(library),
            protocol,
            videos,
            new Exporter(settings, library, tables, videos, protocol),
            new PoseStore(settings),
            media,
            new AudioService(library, tables, new WemDecoder(settings.AudioDecoder, settings.CacheDir), audioDiagnose),
            knownIndex,
            scan,
            diagnose);
    }

    /// <summary>Nearest folder above the program that holds <paramref name="marker"/>.</summary>
    public static string? FindRoot(string marker)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Path.Exists(Path.Combine(d.FullName, marker))) return d.FullName;
        return null;
    }

    /// <summary>The kinds of <see cref="Exporter"/> plus <c>glb</c> and <c>png</c>.</summary>
    public ExportResult Export(IReadOnlyList<string> paths, string kind, string? anim = null)
    {
        if (kind is not ("glb" or "png")) return Exporter.Export(paths, kind);
        var written = new List<string>();
        var errors = new List<ExportError>();
        foreach (var path in paths)
        {
            try
            {
                written.Add(kind == "png"
                    ? Exporter.Write($"textures/{path}.png", Media.TexturePng(path))
                    : Exporter.Write($"models/{path}.glb", Media.Glb(path, anim)));
            }
            catch (Exception e) { errors.Add(new ExportError(path, e.Message)); }
        }
        return new ExportResult(written, errors);
    }
}
