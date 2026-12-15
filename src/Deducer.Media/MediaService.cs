using System.Collections.Concurrent;
using System.Text.Json;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets;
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

public sealed record UassetConversionResult(
    bool Supported,
    string Category,
    string Format,
    string RelativeSuffix,
    byte[]? Bytes,
    string PrimaryClass,
    string? Reason = null);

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
    private readonly AssetInspector _inspector;
    private readonly NiagaraGpuShaderExtractor _gpuShaders;
    private readonly NiagaraVfxReader _vfx;
    private readonly DiskCache _cache;
    private readonly Lazy<Dictionary<string, string>> _modelNames;
    private readonly Func<string, PackageDiagnostic?>? _diagnose;
    private readonly object _exportsGate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, Lazy<ISequenceExports?> Value)>> _exportsMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, Lazy<ISequenceExports?> Value)> _exportsLru = new();
    private const int MaxPackageExportsCache = 2;
    // Gates bound how many cache-miss conversions run at once (each holds a whole package in memory). A timeline opens
    // with hundreds of them, so the ceiling is two thirds of the cores, up to 8: it used to be half the cores, at most 4,
    // which left 8 of 12 threads idle during a load.
    private static readonly int ConvertSlots = Math.Clamp(Environment.ProcessorCount * 2 / 3, 4, 8);
    private readonly SemaphoreSlim _convertGate = new(ConvertSlots, ConvertSlots);
    private readonly SemaphoreSlim _seqGate = new(4, 4);
    // Resolving a sequence's environment can take over a minute; on the conversion gate it held a slot the whole time.
    private readonly SemaphoreSlim _envGate = new(1, 1);

    // Textures the converter refused, so the next request is answered without parsing the package again. Kept in memory
    // only: a build with a better converter starts empty and tries them again.
    private readonly ConcurrentDictionary<string, string> _textureFailures = new(StringComparer.OrdinalIgnoreCase);

    public MediaService(DefaultFileProvider provider, string cacheDir, string gameDir, Func<string, PackageDiagnostic?>? diagnose = null)
    {
        _packages = new Packages(provider);
        _materials = new MaterialReader(_packages);
        _static = new StaticMeshConverter(_packages, _materials);
        _skeletal = new SkeletalMeshConverter(_packages, _materials);
        _anims = new AnimSequenceConverter(_packages);
        _cache = new DiskCache(cacheDir, _packages.Stamp(), gameDir);
        _index = new AssetIndex(_packages, _cache);
        _inspector = new AssetInspector(_packages, ReadAnim);
        _gpuShaders = new NiagaraGpuShaderExtractor(_packages, _cache);
        _vfx = new NiagaraVfxReader(_packages, _materials, _gpuShaders);
        _modelNames = new(() => _index.Models.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Path, StringComparer.OrdinalIgnoreCase));
        _diagnose = diagnose;
    }

    public void ClearInMemoryCaches()
    {
        _materials.Clear();
        _textureFailures.Clear();
        WorldScene.ClearCache();
        lock (_exportsGate)
        {
            _exportsMap.Clear();
            _exportsLru.Clear();
        }
    }

    public T CachedIndexJson<T>(string key, Func<T> make) =>
        System.Text.Json.JsonSerializer.Deserialize<T>(_cache.GetOrAdd("index-v2", key,
            () => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(make(), Container.Json)), Container.Json)!;

    /// <summary><c>GET models</c>. The first call on a new game version scans all packages.</summary>
    public MediaPage<ModelItem> Models(string? q = null, string? kind = null, int offset = 0, int limit = 100) => MediaPage<ModelItem>.Of(
        _index.Models.Where(m => (string.IsNullOrEmpty(kind) || m.Kind == kind) && Matches(m.Path, q)), offset, limit);

    private T WithGate<T>(SemaphoreSlim gate, Func<T> work)
    {
        gate.Wait();
        try { return work(); }
        finally { gate.Release(); }
    }

    /// <summary><c>GET model</c>: DMDL.</summary>
    public byte[] Model(string path) => _cache.GetOrAdd("model-v20", Canonical(path), () => WithGate(_convertGate, () => ReadModel(path).ToDmdl()));

    public MeshData ReadModel(string path) => IsSkeletal(path) ? _skeletal.Convert(path) : _static.Convert(path);

    /// <summary><c>GET model/character</c>.</summary>
    public CharacterInfo Character(string path)
    {
        var file = Canonical(path);
        return IsSkeletal(file)
            ? new CharacterInfo(CharacterRules.Assemble(file, _index.Models.Where(m => m.Kind == "skeletal" && !CharacterAssemblyResolver.IsHelperMesh(m.Path)).Select(m => m.Path)),
                WithGate(_convertGate, () => Packages.ObjectPath(_packages.First<USkeletalMesh>(file)?.Skeleton)))
            : new CharacterInfo([new CharacterPart(file, "other")], null);
    }

    /// <summary><c>GET model/character/diagnostics</c>.</summary>
    public CharacterDiagnosticsReport CharacterDiagnostics(string path)
    {
        var file = Canonical(path);
        var skel = _index.Models.Where(m => m.Kind == "skeletal").Select(m => m.Path).ToArray();
        var stat = _index.Models.Where(m => m.Kind == "static").Select(m => m.Path).ToArray();
        return WithGate(_convertGate, () => CharacterAssemblyResolver.Resolve(_packages, _materials, skel, stat, file));
    }

    /// <summary><c>GET texture</c>: DTEX. Throws <see cref="TextureException"/> when the GPU cannot read the format; use <see cref="TexturePng"/> then.</summary>
    public byte[] Texture(string path, int maxSize = 0) =>
        TextureConverter.Smaller(CachedTexture("texture-v3", Canonical(path), () => TextureConverter.ToDtex(ReadTexture(path))), maxSize);

    /// <summary>A converted texture from disk or made now; a <see cref="TextureException"/> is remembered per kind and key.</summary>
    private byte[] CachedTexture(string kind, string key, Func<byte[]> convert)
    {
        var failureKey = $"{kind}|{key}";
        if (_textureFailures.TryGetValue(failureKey, out var message)) throw new TextureException(message);
        try { return _cache.GetOrAdd(kind, key, () => WithGate(_convertGate, convert)); }
        catch (TextureException e)
        {
            _textureFailures[failureKey] = e.Message;
            throw;
        }
    }

    /// <summary>A texture already converted on disk, or null. Never converts, never waits for a gate.</summary>
    public byte[]? TryCachedTexture(string path, int maxSize = 0) =>
        _cache.TryGet("texture-v3", Canonical(path)) is { } full ? TextureConverter.Smaller(full, maxSize) : null;

    /// <summary><c>GET texture.png</c>.</summary>
    public byte[] TexturePng(string path, int maxSize = 0) =>
        CachedTexture("png", $"{Canonical(path)}|{maxSize}", () => TextureConverter.ToPng(ReadTexture(path), maxSize));

    /// <summary>Decodes a texture directly to PNG without writing a duplicate copy into the UI media cache.</summary>
    public byte[] TexturePngUncached(string path, int maxSize = 0) =>
        TextureConverter.ToPng(ReadTexture(path), maxSize);

    /// <summary><c>GET anims</c>: clips made for the model's skeleton. Without a model, all clips.</summary>
    public MediaPage<AnimItem> Anims(string? model = null, string? q = null, int offset = 0, int limit = 100)
    {
        var skeletons = string.IsNullOrEmpty(model) ? null
            : IsSkeletal(model) ? _index.Skeletons(_packages.First<USkeletalMesh>(model)?.Skeleton) : new HashSet<string>();
        return MediaPage<AnimItem>.Of(_index.Anims.Where(a => a.Error == null && Matches(a.Path, q)
            && (skeletons == null || a.Skeleton != null && skeletons.Contains(a.Skeleton))), offset, limit);
    }

    /// <summary><c>GET anim</c>: DANM.</summary>
    public byte[] Anim(string path) => _cache.GetOrAdd("anim", Canonical(path), () => WithGate(_convertGate, () =>
    {
        var data = _anims.Convert(path);
        return data.IsFinite() ? data.ToDanm() : throw new AnimException("the clip holds values that are not numbers");
    }));

    public AnimData ReadAnim(string path) => _anims.Convert(path);

    /// <summary><c>GET sequences</c>.</summary>
    public MediaPage<SequenceItem> Sequences(string? q = null, int offset = 0, int limit = 5000) =>
        MediaPage<SequenceItem>.Of(_index.Sequences.Where(s => Matches(s.Path, q)), offset, limit);

    /// <summary><c>GET sequence</c>: JSON bytes.</summary>
    public byte[] Sequence(string path) => _cache.GetOrAdd("sequence-v29", Canonical(path),
        () => WithGate(_seqGate, () => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(ReadSequence(path), Container.Json)));

    private SequenceInfo SequenceMetadata(string path) =>
        System.Text.Json.JsonSerializer.Deserialize<SequenceInfo>(_cache.GetOrAdd("seqmeta-v2", Canonical(path),
            () => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new SequenceReader(new Source(this)).ReadMetadata(Canonical(path)), Container.Json)), Container.Json)!;

    /// <summary>
    /// Keys of the game's event tracks in the sequence's own time, also those inside its shots. Keys of the sequence
    /// itself come first, so they win when a shot repeats one.
    /// </summary>
    public (double Start, double Fps, List<(double Time, long Id)> Events) SequenceEvents(string path, int depth = 0)
    {
        var info = SequenceMetadata(path);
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
        return System.Text.Json.JsonSerializer.Deserialize<SceneMap>(_cache.GetOrAdd("index-v2", "scenes:" + key,
            () => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(BuildSceneMap(scenes), Container.Json)), Container.Json)!;
    }

    private SceneMap BuildSceneMap(IReadOnlyCollection<string> scenes)
    {
        var parts = new Dictionary<string, SceneLink>(StringComparer.OrdinalIgnoreCase);
        var anims = new Dictionary<string, SceneLink>(StringComparer.OrdinalIgnoreCase);
        void Walk(string path, string scene, Func<double, double> toScene, int depth)
        {
            SequenceInfo info;
            try { info = SequenceMetadata(path); }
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
                try { innerStart = SequenceMetadata(inner).Start; }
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

    /// <summary>Reads a level sequence using package-local/lightweight exports only (avoids loading full .umap worlds or scanning AssetIndex during bulk extraction).</summary>
    public SequenceInfo ReadSequenceLocal(string path)
    {
        var canonical = Canonical(path);
        return new SequenceReader(new LocalSequenceSource(this, canonical)).Read(canonical);
    }

    /// <summary>Binary glTF with embedded PNG textures. A clip is added when it is not additive.</summary>
    public byte[] Glb(string path, string? anim = null, bool textures = true) => GltfExport.ToGlb(ReadModel(path),
        textures ? TryPng : null, anim == null ? null : ReadAnim(anim));

    /// <summary>Binary glTF conversion bypassing the UI DiskCache to prevent double disk footprint during bulk extraction.</summary>
    public byte[] GlbUncached(string path, bool textures = true) => GltfExport.ToGlb(ReadModel(path),
        textures ? TryPngUncached : null, null);

    /// <summary>Classifies and structurally converts one .uasset in a single package inspection pass without double-caching.</summary>
    public UassetConversionResult ConvertUassetUncached(string path, bool includeAnimations = false) =>
        BulkAssetExtractor.ConvertUasset(_packages, _anims, p => TexturePngUncached(p), p => GlbUncached(p), ReadSequenceLocal, path, includeAnimations);

    /// <summary>Extracts a structured world/level summary JSON from one .umap without writing to UI DiskCache.</summary>
    public UassetConversionResult ConvertUmapUncached(string path) =>
        BulkAssetExtractor.ConvertUmap(_inspector, Canonical(path));

    /// <summary>Lazy per-asset UObject inspector for rich UI previewing without bulk loading.</summary>
    public AssetInspectorPayload InspectAsset(string path, int maxChars = 65_000) =>
        _inspector.InspectPackage(Canonical(path), maxChars);

    private MaterialPreviewReader? _materialPreview;
    private AnimSceneReader? _animScene;
    private PhysicsSceneReader? _physicsScene;
    private WorldSceneReader? _worldScene;
    private SequenceEnvironmentResolver? _seqEnvResolver;

    private MaterialPreviewReader MaterialPreview => _materialPreview ??= new MaterialPreviewReader(_packages, _materials);
    private AnimSceneReader AnimScene => _animScene ??= new AnimSceneReader(_packages, _cache);
    private PhysicsSceneReader PhysicsScene => _physicsScene ??= new PhysicsSceneReader(_packages, AnimScene);
    private WorldSceneReader WorldScene => _worldScene ??= new WorldSceneReader(_packages, _materials);
    private SequenceEnvironmentResolver SeqEnvResolver => _seqEnvResolver ??= new SequenceEnvironmentResolver(
        _packages, WorldScene, () => _packages.Provider.Files.Keys.Where(k => k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)).ToArray(),
        p => { try { var c = Canonical(p); return new SequenceReader(new LocalSequenceSource(this, c)).Read(c); } catch { return null; } },
        (map, scan) => System.Text.Json.JsonSerializer.Deserialize<List<LevelPlacement>>(
            _cache.GetOrAdd("liplace-v1", map, () => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(scan(), Container.Json)), Container.Json)!);

    public byte[]? ReadLandscapeDmdl(string umapPath, int exportIndex) =>
        LandscapeReader.ReadComponentDmdl(_packages, _materials, Canonical(umapPath), exportIndex);

    public Deducer.Core.Engine.GameProfileRegistry CreateMultiEngineRegistry(
        string root,
        string? gameBuild,
        string? gameDir = null,
        Deducer.Core.Config.DeducerSettings? settings = null)
    {
        var adapter = new Deducer.Media.Engine.UnrealAssetAdapter(
            _packages, WorldScene, _materials, _vfx, SeqEnvResolver,
            p => { try { return System.Text.Json.JsonSerializer.Deserialize<SequenceInfo>(Sequence(p), Container.Json); } catch { return null; } });
        var reg = Deducer.Core.Engine.GameProfileRegistry.CreateDefault(
            gameDir, gameBuild, adapter,
            [
                new Deducer.Media.Engine.UnrealRendererBackend(
                    root,
                    () => settings?.UnrealEnginePath,
                    () => settings?.UnrealProjectPath,
                    () => settings?.RenderTimeoutSeconds ?? 240),
                new Deducer.Media.Engine.BlenderNativeRendererBackend(
                    root,
                    () => settings?.RenderTimeoutSeconds ?? 240,
                    () => settings?.BlenderPath),
                new Deducer.Media.Engine.WebGlViewportBackend(),
            ]);
        if (!string.IsNullOrWhiteSpace(settings?.PreferredRenderer) &&
            reg.GetRenderer(settings.PreferredRenderer) != null)
        {
            reg.SelectRenderer(settings.PreferredRenderer);
        }
        return reg;
    }

    public TextureArrayInfo? InspectTextureArray(string path)
    {
        var canon = Canonical(path);
        var arr = _packages.First<CUE4Parse.UE4.Assets.Exports.Texture.UTexture2DArray>(canon);
        return arr == null ? null : TextureArrayConverter.Inspect(arr);
    }

    public byte[] TextureSlicePng(string path, int slice, int maxSize = 0)
    {
        var canon = Canonical(path);
        var arr = _packages.First<CUE4Parse.UE4.Assets.Exports.Texture.UTexture2DArray>(canon);
        if (arr == null) return TexturePng(canon, maxSize);
        return _cache.GetOrAdd("png-arr", $"{canon}|{slice}|{maxSize}", () =>
            TextureArrayConverter.ToPng(arr, slice, maxSize)
            ?? throw new InvalidDataException($"Unable to decode Texture2DArray slice {slice} from {canon}"));
    }

    public MaterialPreviewData? PreviewMaterial(string path) => MaterialPreview.ReadPreview(Canonical(path));

    public AnimResolveResult ResolveAnimation(string path) => AnimScene.Resolve(Canonical(path));

    public byte[] SkeletonRigDmdl(string path)
    {
        var canon = Canonical(path);
        return _cache.GetOrAdd("skelrig", canon, () => AnimScene.BuildSkeletonRigDmdl(canon));
    }

    public PhysicsPreviewData PreviewPhysics(string path) => PhysicsScene.Read(Canonical(path));

    public NiagaraVfxSystemData? ReadVfx(string path) => _vfx.Read(Canonical(path));

    /// <summary>
    /// Serialised <c>vfx</c> and <c>vfx/vm</c> answers on disk. Reading a Niagara system takes about a second each and
    /// a timeline asks for dozens, so a second open of the same scene no longer parses them again. The key holds the
    /// build id of this assembly: when the reader changes, the old entries are not used.
    /// </summary>
    public byte[]? CachedVfxJson(string kind, string path, Func<object?> read, System.Text.Json.JsonSerializerOptions options)
    {
        var key = Canonical(path) + "|" + typeof(MediaService).Module.ModuleVersionId;
        try
        {
            return _cache.GetOrAdd(kind, key, () =>
                read() is { } value ? System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, options) : throw new FileNotFoundException(path));
        }
        // Nothing to cache: not a Niagara system, or an unsupported one.
        catch (FileNotFoundException) { return null; }
    }

    /// <summary>
    /// <c>GET vfx/field</c>: the voxels of a 32³ <c>VectorFieldStatic</c> (half-float RGBA, x fastest), which sit in
    /// the package just before its closing tag.
    /// </summary>
    public byte[] VectorField(string path)
    {
        var file = _packages.File(Canonical(path));
        var raw = file.Read();
        // The voxel grid is SizeX*SizeY*SizeZ half-float RGBA; assets are not all 32³ (the Munin one is 20³).
        var n = 32;
        try
        {
            var e = _packages.Load(file.Path).GetExports().FirstOrDefault(x => x.ExportType.Contains("VectorField"));
            if (e != null && e.GetOrDefault("SizeX", 0) is var sx and > 0 && e.GetOrDefault("SizeY", 0) == sx && e.GetOrDefault("SizeZ", 0) == sx) n = sx;
        }
        catch { }
        var size = n * n * n * 8;
        return raw.Length >= size + 4 ? raw[^(size + 4)..^4] : [];
    }

    /// <summary><c>GET vfx/vm</c>: the system's VectorVM scripts, ready to run.</summary>
    public NiagaraVmProgramData? ReadVfxVm(string path) => _vfx.ReadVmProgram(Canonical(path));

    /// <summary><c>GET vfx/gpu-shader</c>: translated DXIL-to-JS compute shader module for a GPU Niagara emitter.</summary>
    public byte[]? ReadVfxGpuShader(string hash) => _gpuShaders.GetTranslatedJs(hash);

    public NiagaraVfxCoverageReport GetVfxCoverage(int sampleLimit = 200) =>
        CachedIndexJson($"vfx-coverage-{Math.Clamp(sampleLimit, 1, 500)}", () => _vfx.BuildCoverageReport(sampleLimit));

    public SequenceEnvironmentInfo ResolveSequenceEnvironment(string path)
    {
        var canon = Canonical(path);
        SequenceInfo? seq = null;
        try { seq = System.Text.Json.JsonSerializer.Deserialize<SequenceInfo>(Sequence(canon), Container.Json); } catch { }
        // Walking the child sequences takes 10-60 s, so the answer is kept on disk (keyed to the game build like the rest).
        // A run that could not read the sequence is not kept: a later call may succeed.
        if (seq == null) return WithGate(_envGate, () => SeqEnvResolver.Resolve(canon, seq));
        return System.Text.Json.JsonSerializer.Deserialize<SequenceEnvironmentInfo>(_cache.GetOrAdd("seqenv-v6", canon,
            () => WithGate(_envGate, () => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(SeqEnvResolver.Resolve(canon, seq), Container.Json))), Container.Json)!;
    }

    public object ListVfxCatalog(string? q = null, string? charFilter = null, int offset = 0, int limit = 100)
    {
        var all = CachedIndexJson("vfx-catalog", () => _vfx.BuildCatalog().ToArray());
        var filtered = all.Where(v =>
            (string.IsNullOrEmpty(charFilter) || v.Path.Contains(charFilter, StringComparison.OrdinalIgnoreCase)) &&
            Matches(v.Path, q)).ToArray();
        return new
        {
            total = filtered.Length,
            items = filtered.Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 500)).ToArray(),
        };
    }

    public object ListWorldMaps(string? q = null, string? category = null, bool includeGenerated = false, int offset = 0, int limit = 120)
    {
        var all = CachedIndexJson("world-maps", () => WorldScene.BuildMapCatalog().ToArray());
        var categories = all
            .GroupBy(m => m.Category, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { name = g.Key, count = g.Count() })
            .OrderByDescending(x => x.count)
            .ToArray();
        var filtered = all.Where(m =>
            (includeGenerated || !m.IsGenerated) &&
            (string.IsNullOrEmpty(category) || m.Category.Equals(category, StringComparison.OrdinalIgnoreCase)) &&
            Matches(m.Path, q)).ToArray();
        return new
        {
            total = filtered.Length,
            totalAllMaps = all.Length,
            categories,
            items = filtered.Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 500)).ToArray(),
        };
    }

    /// <summary>Every persistent map with streaming list, bounds and World Partition flag; built once, kept on disk.</summary>
    public IReadOnlyList<WorldLevelIndexEntry> WorldLevelIndex() =>
        CachedIndexJson("world-level-index-v1", () => WorldScene.BuildLevelIndex().ToArray());

    /// <summary>Kept on disk: SP_OW_Main's overview (17,418 cells) takes about 20 s to build, at every cutscene that opens it.</summary>
    public WorldOverview ReadWorldOverview(string path)
    {
        var canonical = Canonical(path);
        return CachedIndexJson($"world-overview-v4|{canonical}", () => WorldScene.ReadOverview(canonical));
    }

    private MapLightReader? _lights;
    /// <summary>Point, spot and rect lights placed in a level.</summary>
    public MapLighting ReadMapLights(string path) => (_lights ??= new MapLightReader(_packages)).Read(Canonical(path));
    /// <summary>Every frame of a geometry cache, decoded; see <see cref="GeometryCacheReader"/>.</summary>
    public byte[] GeometryCache(string path) => _cache.GetOrAdd("geocache-v1", Canonical(path), () => WithGate(_convertGate, () => GeometryCacheReader.Convert(_packages, Canonical(path))));
    /// <summary>A reflection source as an HDR equirectangular map; see <see cref="ReflectionCube"/>.</summary>
    public byte[] ReflectionMap(string path, float[] tint, float angle, bool blackBelow) =>
        ReflectionCube.Equirect(_packages.Load(Canonical(path)).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.Texture.UTextureCube>().FirstOrDefault()
            ?? throw new TextureException("not a cubemap"), tint, angle, blackBelow);
    public object DumpMapLights(string path) => (_lights ??= new MapLightReader(_packages)).Dump(Canonical(path));

    public WorldScenePage ReadWorldScene(string path, int offset = 0, int limit = 250) =>
        WorldScene.ReadPage(Canonical(path), offset, limit);

    public IReadOnlyDictionary<string, MaterialInfo> ResolveWorldMaterials(IEnumerable<string> paths) =>
        WorldScene.ResolveMaterialsBatch(paths);

    public byte[]? ReadEmbeddedWorldMeshDmdl(string umapPath, int exportIndex)
    {
        var canon = Canonical(umapPath);
        return _cache.GetOrAdd("wmesh-v15", $"{canon}|{exportIndex}", () =>
            WorldScene.ReadEmbeddedStaticMeshDmdl(canon, exportIndex) ?? []);
    }

    public long CacheBytes() => _cache.Bytes();
    public long ClearCache() => _cache.Clear();

    private byte[]? TryPng(string path)
    {
        try { return TexturePng(path); }
        catch (Exception) { return null; }
    }

    private byte[]? TryPngUncached(string path)
    {
        try { return TexturePngUncached(path); }
        catch (Exception) { return null; }
    }

    public bool IsTexture(string path)
    {
        try
        {
            var names = _packages.ClassNames(_packages.File(path));
            return names.Contains("Texture2D") || names.Contains("TextureCube");
        }
        catch (Exception) { return false; }
    }

    public bool IsModel(string path)
    {
        try
        {
            var names = _packages.ClassNames(_packages.File(path));
            return names.Contains("SkeletalMesh") || names.Contains("StaticMesh");
        }
        catch (Exception) { return false; }
    }

    private UTexture ReadTexture(string path) => _packages.First<UTexture>(path) ?? throw new TextureException("no texture in the package");
    private string Canonical(string path) => _packages.File(path).Path;
    private bool IsSkeletal(string path) => _packages.ClassNames(_packages.File(path)).Contains("SkeletalMesh");
    private static bool Matches(string path, string? q) => string.IsNullOrEmpty(q) || path.Contains(q, StringComparison.OrdinalIgnoreCase);

    private ISequenceExports? LoadExports(string key)
    {
        try
        {
            var file = _packages.File(key);
            if (file.Size > MaxLevelBytes) return null;
            var pkg = _packages.Load(key);
            return pkg is IoPackage or Package
                ? new LazyPackageExports(pkg)
                : SequenceReader.WrapExports(JArray.FromObject(pkg.GetExports()));
        }
        catch (Exception) { return null; }
    }

    private ISequenceExports? GetPackageExports(string packagePath)
    {
        var key = Canonical(packagePath);
        // Only world levels repeat across shots; keeping .uasset sequences in the LRU would evict them and pin memory.
        if (!key.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
            return LoadExports(key);
        Lazy<ISequenceExports?> loader;
        lock (_exportsGate)
        {
            if (_exportsMap.TryGetValue(key, out var node))
            {
                _exportsLru.Remove(node);
                _exportsLru.AddFirst(node);
                loader = node.Value.Value;
            }
            else
            {
                loader = new Lazy<ISequenceExports?>(() => LoadExports(key));
                var created = new LinkedListNode<(string, Lazy<ISequenceExports?>)>((key, loader));
                _exportsLru.AddFirst(created);
                _exportsMap[key] = created;
                while (_exportsMap.Count > MaxPackageExportsCache && _exportsLru.Last is { } last)
                {
                    _exportsMap.Remove(last.Value.Key);
                    _exportsLru.RemoveLast();
                }
            }
        }
        return loader.Value;
    }

    private sealed class LazyPackageExports : ISequenceExports
    {
        private readonly IPackage _pkg;
        private readonly int _count;
        private readonly Dictionary<string, int> _actors = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _types = new(StringComparer.Ordinal);
        private readonly Dictionary<int, List<int>> _children = new();
        private readonly ConcurrentDictionary<int, JToken?> _json = new();
        private readonly object _loadGate = new();

        public LazyPackageExports(IPackage pkg)
        {
            _pkg = pkg;
            if (pkg is IoPackage io)
            {
                _count = io.ExportMap.Length;
                for (var i = 0; i < _count; i++)
                {
                    var e = io.ExportMap[i];
                    var name = io.CreateFNameFromMappedName(e.ObjectName).Text;
                    var type = io.ResolveObjectIndex(e.ClassIndex)?.Name.Text ?? "";
                    var outer = e.OuterIndex.IsExport ? (int)e.OuterIndex.AsExport : -1;
                    IndexEntry(i, name, type, outer);
                }
            }
            else if (pkg is Package p)
            {
                _count = p.ExportMap.Length;
                for (var i = 0; i < _count; i++)
                {
                    var e = p.ExportMap[i];
                    var name = e.ObjectName.Text;
                    var type = e.ClassName ?? "";
                    var outer = e.OuterIndex is { IsExport: true } o ? o.Index - 1 : -1;
                    IndexEntry(i, name, type, outer);
                }
            }
        }

        private void IndexEntry(int i, string name, string type, int outer)
        {
            if (type.Length > 0) _types.TryAdd(type, i);
            if (name.Length > 0 && type is not ("Level" or "World"))
                _actors.TryAdd(name, i);
            if (outer >= 0 && outer < _count && outer != i)
            {
                if (!_children.TryGetValue(outer, out var list))
                    _children[outer] = list = [];
                list.Add(i);
            }
        }

        public int Count => _count;
        public int FindActor(string name) => _actors.GetValueOrDefault(name, -1);
        public int FindType(string type) => _types.GetValueOrDefault(type, -1);
        public IReadOnlyList<int> Children(int outerIndex) => _children.TryGetValue(outerIndex, out var list) ? list : Array.Empty<int>();

        public JToken? this[int index]
        {
            get
            {
                if (index < 0 || index >= _count) return null;
                return _json.GetOrAdd(index, i =>
                {
                    lock (_loadGate)
                    {
                        var uobj = _pkg.ExportsLazy[i].Value;
                        return uobj == null ? null : JToken.FromObject(uobj);
                    }
                });
            }
        }
    }

    private BlueprintStates? _states;
    private DirectorCalls? _directorCalls;
    private IReadOnlyList<DirectorCall>? Calls(string package, string entry)
    {
        try { return (_directorCalls ??= new DirectorCalls(_packages)).Of(package, entry); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private MeshStates? States(string blueprint, string component, string mesh)
    {
        try { return (_states ??= new BlueprintStates(_packages)).Of(blueprint, component, mesh); }
        catch (Exception) { return null; }
    }

    private sealed class Source(MediaService media) : ISequenceSource
    {
        public JArray? Exports(string packagePath)
        {
            try
            {
                var file = media._packages.File(packagePath);
                return file.Size > MaxLevelBytes ? null : JArray.FromObject(media._packages.Load(packagePath).GetExports());
            }
            catch (Exception) { return null; }
        }

        public ISequenceExports? OpenExports(string packagePath)
        {
            try { return media.GetPackageExports(packagePath); }
            catch (Exception) { return null; }
        }

        public PackageState State(string objectPath) => media._packages.State(objectPath);
        public string? FilePath(string objectPath) => media._packages.FilePath(objectPath);
        public string? ModelByName(string name) => media._modelNames.Value.GetValueOrDefault(name);
        public PackageDiagnostic? Diagnose(string objectPath) => media._diagnose?.Invoke(objectOrPath(objectPath));
        public MeshStates? States(string blueprint, string component, string mesh) => media.States(blueprint, component, mesh);
        public IReadOnlyList<DirectorCall>? DirectorCalls(string package, string entry) => media.Calls(package, entry);
        private static string objectOrPath(string p) => p;
    }

    private sealed class LocalSequenceSource(MediaService media, string rootPath) : ISequenceSource
    {
        public JArray? Exports(string packagePath)
        {
            try
            {
                var file = media._packages.File(packagePath);
                var isRoot = file.Path.Equals(rootPath, StringComparison.OrdinalIgnoreCase);
                var maxBytes = isRoot ? MaxLevelBytes : (8L << 20);
                if (file.Extension.Equals("umap", StringComparison.OrdinalIgnoreCase) || file.Size > maxBytes)
                    return null;
                if (!isRoot && media._packages.ClassNames(file).Contains("World"))
                    return null;
                return JArray.Parse(JsonConvert.SerializeObject(media._packages.Load(packagePath).GetExports()));
            }
            catch (Exception) { return null; }
        }

        public MeshStates? States(string blueprint, string component, string mesh) => media.States(blueprint, component, mesh);
        public IReadOnlyList<DirectorCall>? DirectorCalls(string package, string entry) => media.Calls(package, entry);
        public PackageState State(string objectPath) => media._packages.State(objectPath);
        public string? FilePath(string objectPath) => media._packages.FilePath(objectPath);
        public string? ModelByName(string name) => media._modelNames.IsValueCreated ? media._modelNames.Value.GetValueOrDefault(name) : null;
        public PackageDiagnostic? Diagnose(string objectPath) => media._diagnose?.Invoke(objectPath);
    }
}
