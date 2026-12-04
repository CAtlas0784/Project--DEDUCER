using Deducer.Core.Archives;
using Deducer.Core.Audio;
using Deducer.Core.Config;
using Deducer.Core.Export;
using Deducer.Core.Patches;
using Deducer.Core.Poses;
using Deducer.Core.Protocol;
using Deducer.Core.Tables;
using Deducer.Core.Video;
using Deducer.Media;

namespace Deducer;

/// <summary>Everything that reads one opened install. Compiled into both the app and the MCP server.</summary>
internal sealed record GameServices(DeducerSettings Settings, GameLibrary Library, TableService Tables, PatchService Patches,
    ProtocolService Protocol, VideoService Videos, Exporter Exporter, PoseStore Poses, MediaService Media, AudioService Audio)
{
    public TimelineCatalog Timelines { get; } = new(Media, Audio);

    public static GameServices Open(string root)
    {
        var settings = DeducerSettings.Load(root);
        var library = GameLibrary.Open(settings);
        var (tables, protocol, videos) = (new TableService(library), new ProtocolService(library), new VideoService(library));
        return new GameServices(settings, library, tables, new PatchService(library), protocol, videos,
            new Exporter(settings, library, tables, videos, protocol), new PoseStore(settings),
            new MediaService(library.Provider, settings.CacheDir, settings.GameDir),
            new AudioService(library, tables, new WemDecoder(settings.AudioDecoder, settings.CacheDir)));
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
