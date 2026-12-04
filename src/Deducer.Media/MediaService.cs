using System.Text.Json;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Deducer.Media;

public sealed record MediaPage<T>(int Total, IReadOnlyList<T> Items)
{
    public static MediaPage<T> Of(IEnumerable<T> all, int offset, int limit)
    {
        var list = all.ToArray();
        return new MediaPage<T>(list.Length, list.Skip(offset).Take(limit).ToArray());
    }
}

/// <summary>One method per media route. Byte results are cached on disk until the game files change.</summary>
public sealed class MediaService
{
    private const long MaxLevelBytes = 64 << 20;

    private readonly Packages _packages;
    private readonly MaterialReader _materials;
    private readonly StaticMeshConverter _static;
    private readonly SkeletalMeshConverter _skeletal;
    private readonly AnimSequenceConverter _anims;
    private readonly AssetIndex _index;
    private readonly DiskCache _cache;
    private readonly Lazy<Dictionary<string, string>> _modelNames;

    public MediaService(DefaultFileProvider provider, string cacheDir, string gameDir)
    {
        _packages = new Packages(provider);
        _materials = new MaterialReader(_packages);
        _static = new StaticMeshConverter(_packages, _materials);
        _skeletal = new SkeletalMeshConverter(_packages, _materials);
        _anims = new AnimSequenceConverter(_packages);
        _cache = new DiskCache(cacheDir, _packages.Stamp(), gameDir);
        _index = new AssetIndex(_packages, _cache);
        _modelNames = new(() => _index.Models.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Path, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary><c>GET models</c>. The first call on a new game version scans all packages.</summary>
    public MediaPage<ModelItem> Models(string? q = null, string? kind = null, int offset = 0, int limit = 100) => MediaPage<ModelItem>.Of(
        _index.Models.Where(m => (string.IsNullOrEmpty(kind) || m.Kind == kind) && Matches(m.Path, q)), offset, limit);

    /// <summary><c>GET model</c>: DMDL.</summary>
    public byte[] Model(string path) => _cache.GetOrAdd("model", Canonical(path), () => ReadModel(path).ToDmdl());

    public MeshData ReadModel(string path) => IsSkeletal(path) ? _skeletal.Convert(path) : _static.Convert(path);

    /// <summary><c>GET model/character</c>.</summary>
    public CharacterInfo Character(string path)
    {
        var file = Canonical(path);
        return IsSkeletal(file)
            ? new CharacterInfo(CharacterRules.Assemble(file, _index.Models.Where(m => m.Kind == "skeletal").Select(m => m.Path)),
                Packages.ObjectPath(_packages.First<USkeletalMesh>(file)?.Skeleton))
            : new CharacterInfo([new CharacterPart(file, "other")], null);
    }

    /// <summary><c>GET texture</c>: DTEX. Throws <see cref="TextureException"/> when the GPU cannot read the format; use <see cref="TexturePng"/> then.</summary>
    public byte[] Texture(string path, int maxSize = 0) =>
        _cache.GetOrAdd("texture", $"{Canonical(path)}|{maxSize}", () => TextureConverter.ToDtex(ReadTexture(path), maxSize));

    /// <summary><c>GET texture.png</c>.</summary>
    public byte[] TexturePng(string path, int maxSize = 0) =>
        _cache.GetOrAdd("png", $"{Canonical(path)}|{maxSize}", () => TextureConverter.ToPng(ReadTexture(path), maxSize));

    /// <summary><c>GET anims</c>: clips made for the model's skeleton. Without a model, all clips.</summary>
    public MediaPage<AnimItem> Anims(string? model = null, string? q = null, int offset = 0, int limit = 100)
    {
        var skeletons = string.IsNullOrEmpty(model) ? null
            : IsSkeletal(model) ? _index.Skeletons(_packages.First<USkeletalMesh>(model)?.Skeleton) : new HashSet<string>();
        return MediaPage<AnimItem>.Of(_index.Anims.Where(a => a.Error == null && Matches(a.Path, q)
            && (skeletons == null || a.Skeleton != null && skeletons.Contains(a.Skeleton))), offset, limit);
    }

    /// <summary><c>GET anim</c>: DANM.</summary>
    public byte[] Anim(string path) => _cache.GetOrAdd("anim", Canonical(path), () =>
    {
        var data = _anims.Convert(path);
        return data.IsFinite() ? data.ToDanm() : throw new AnimException("the clip holds values that are not numbers");
    });

    public AnimData ReadAnim(string path) => _anims.Convert(path);

    /// <summary><c>GET sequences</c>.</summary>
    public MediaPage<SequenceItem> Sequences(string? q = null, int offset = 0, int limit = 5000) =>
        MediaPage<SequenceItem>.Of(_index.Sequences.Where(s => Matches(s.Path, q)), offset, limit);

    /// <summary><c>GET sequence</c>: JSON bytes.</summary>
    public byte[] Sequence(string path) => _cache.GetOrAdd("sequence", Canonical(path), () => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(ReadSequence(path), Container.Json));

    /// <summary>
    /// Keys of the game's event tracks in the sequence's own time, also those inside its shots. Keys of the sequence
    /// itself come first, so they win when a shot repeats one.
    /// </summary>
    public (double Start, double Fps, List<(double Time, long Id)> Events) SequenceEvents(string path, int depth = 0)
    {
        var info = System.Text.Json.JsonSerializer.Deserialize<SequenceInfo>(Sequence(path), Container.Json)
                   ?? throw new InvalidDataException("the sequence could not be read");
        var events = info.Tracks.Where(t => t.Type == "event").SelectMany(t => t.Sections)
            .SelectMany(s => s.Channels?.GetValueOrDefault("event") ?? []).Select(k => (k.T, (long)k.V)).ToList();
        if (depth >= 2) return (info.Start, info.Fps, events);
        foreach (var shot in info.Tracks.Where(t => t.Type == "shot").SelectMany(t => t.Sections))
        {
            if (shot.Sequence is not { } inner || _packages.FilePath(inner) == null) continue;
            (double Start, double Fps, List<(double Time, long Id)> Events) child;
            try { child = SequenceEvents(inner, depth + 1); }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException) { continue; }
            var rate = shot.PlayRate is > 0 ? shot.PlayRate.Value : 1;
            foreach (var (time, id) in child.Events)
            {
                var at = shot.Start + (time - child.Start - (shot.StartOffset ?? 0)) / rate;
                if (at >= shot.Start - 1e-6 && at <= shot.End + 1e-6) events.Add((at, id));
            }
        }
        return (info.Start, info.Fps, events);
    }

    /// <summary>
    /// Where each inner sequence and clip plays in the given scenes: the scene and the scene time of its first use.
    /// Scenes are walked through their shot tracks three levels deep; ones that cannot be read are left out.
    /// </summary>
    public SceneMap MapScenes(IReadOnlyCollection<string> scenes)
    {
        var key = string.Join("|", scenes.Order(StringComparer.OrdinalIgnoreCase));
        return System.Text.Json.JsonSerializer.Deserialize<SceneMap>(_cache.GetOrAdd("index", "scenes:" + key,
            () => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(BuildSceneMap(scenes), Container.Json)), Container.Json)!;
    }

    private SceneMap BuildSceneMap(IReadOnlyCollection<string> scenes)
    {
        var parts = new Dictionary<string, SceneLink>(StringComparer.OrdinalIgnoreCase);
        var anims = new Dictionary<string, SceneLink>(StringComparer.OrdinalIgnoreCase);
        void Walk(string path, string scene, Func<double, double> toScene, int depth)
        {
            SequenceInfo info;
            try { info = System.Text.Json.JsonSerializer.Deserialize<SequenceInfo>(Sequence(path), Container.Json)!; }
            // One unreadable sequence must not hide the rest of the scene.
            catch (Exception e) when (e is not OutOfMemoryException) { return; }
            foreach (var section in info.Tracks.SelectMany(t => t.Sections))
            {
                if (section.Anim is { } anim && _packages.FilePath(anim) != null) anims.TryAdd(anim, new SceneLink(scene, toScene(section.Start)));
                if (section.Sequence is not { } inner || _packages.FilePath(inner) == null || depth >= 3) continue;
                if (!parts.TryAdd(inner, new SceneLink(scene, toScene(section.Start)))) continue;
                var rate = section.PlayRate is > 0 ? section.PlayRate.Value : 1;
                var (start, offset) = (section.Start, section.StartOffset ?? 0);
                double innerStart;
                try { innerStart = System.Text.Json.JsonSerializer.Deserialize<SequenceInfo>(Sequence(inner), Container.Json)!.Start; }
                catch (Exception e) when (e is not OutOfMemoryException) { continue; }
                Walk(inner, scene, t => toScene(start + (t - innerStart - offset) / rate), depth + 1);
            }
        }
        foreach (var scene in scenes.Order(StringComparer.OrdinalIgnoreCase))
            if (_packages.FilePath(scene) != null) Walk(scene, scene, t => t, 0);
        foreach (var scene in scenes) parts.Remove(scene);
        return new SceneMap(parts, anims);
    }

    public SequenceInfo ReadSequence(string path) => new SequenceReader(new Source(this)).Read(Canonical(path));

    /// <summary>Binary glTF with embedded PNG textures. A clip is added when it is not additive.</summary>
    public byte[] Glb(string path, string? anim = null, bool textures = true) => GltfExport.ToGlb(ReadModel(path),
        textures ? TryPng : null, anim == null ? null : ReadAnim(anim));

    public long CacheBytes() => _cache.Bytes();
    public long ClearCache() => _cache.Clear();

    private byte[]? TryPng(string path)
    {
        try { return TexturePng(path); }
        catch (Exception) { return null; }
    }

    private UTexture ReadTexture(string path) => _packages.First<UTexture>(path) ?? throw new TextureException("no texture in the package");
    private string Canonical(string path) => _packages.File(path).Path;
    private bool IsSkeletal(string path) => _packages.ClassNames(_packages.File(path)).Contains("SkeletalMesh");
    private static bool Matches(string path, string? q) => string.IsNullOrEmpty(q) || path.Contains(q, StringComparison.OrdinalIgnoreCase);

    private sealed class Source(MediaService media) : ISequenceSource
    {
        public JArray? Exports(string packagePath)
        {
            try
            {
                var file = media._packages.File(packagePath);
                return file.Size > MaxLevelBytes ? null : JArray.Parse(JsonConvert.SerializeObject(media._packages.Load(packagePath).GetExports()));
            }
            catch (Exception) { return null; }
        }

        public PackageState State(string objectPath) => media._packages.State(objectPath);
        public string? FilePath(string objectPath) => media._packages.FilePath(objectPath);
        public string? ModelByName(string name) => media._modelNames.Value.GetValueOrDefault(name);
    }
}
