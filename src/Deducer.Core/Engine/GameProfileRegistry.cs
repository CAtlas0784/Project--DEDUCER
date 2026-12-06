namespace Deducer.Core.Engine;

/// <summary>
/// Central registry of supported Game Profiles, Asset Adapters, and Renderer Backends.
/// Automatically resolves the appropriate Adapter and Renderer when a game is selected.
/// </summary>
public sealed class GameProfileRegistry
{
    private readonly List<GameProfile> _profiles = [];
    private readonly Dictionary<string, IAssetAdapter> _adapters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IRendererBackend> _renderers = new(StringComparer.OrdinalIgnoreCase);

    public string ActiveProfileId { get; private set; } = "silver-palace";
    public string ActiveRendererId { get; private set; } = "unreal-native";

    public void RegisterAdapter(IAssetAdapter adapter) => _adapters[adapter.Descriptor.Id] = adapter;
    public void RegisterRenderer(IRendererBackend renderer) => _renderers[renderer.Descriptor.Id] = renderer;
    public void RegisterProfile(GameProfile profile)
    {
        _profiles.RemoveAll(p => p.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase));
        _profiles.Add(profile);
    }

    public IReadOnlyList<GameProfile> Profiles => _profiles;
    public IReadOnlyList<AssetAdapterDescriptor> Adapters => _adapters.Values.Select(a => a.Descriptor).ToArray();
    public IReadOnlyList<RendererBackendDescriptor> Backends => _renderers.Values.Select(r => r.ProbeRuntime()).ToArray();

    public GameProfile? GetProfile(string id) =>
        _profiles.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public IAssetAdapter? GetAdapter(string id) => _adapters.GetValueOrDefault(id);
    public IRendererBackend? GetRenderer(string id) => _renderers.GetValueOrDefault(id);

    public GameProfile SelectProfile(string profileId)
    {
        var profile = GetProfile(profileId)
            ?? throw new ArgumentException($"Unknown game profile: {profileId}");
        ActiveProfileId = profile.Id;

        // Automatically select preferred renderer if available, else first available fallback, else preferred descriptor.
        if (_renderers.TryGetValue(profile.PreferredRendererId, out var pref) &&
            pref.ProbeRuntime().Availability == RendererAvailability.Available)
        {
            ActiveRendererId = pref.Descriptor.Id;
        }
        else
        {
            var fallback = profile.FallbackRendererIds
                .FirstOrDefault(fid => _renderers.TryGetValue(fid, out var fb) && fb.ProbeRuntime().Availability == RendererAvailability.Available);
            ActiveRendererId = fallback ?? profile.PreferredRendererId;
        }
        return profile;
    }

    public RendererBackendDescriptor SelectRenderer(string rendererId)
    {
        if (!_renderers.TryGetValue(rendererId, out var backend))
            throw new ArgumentException($"Unknown renderer backend: {rendererId}");
        ActiveRendererId = backend.Descriptor.Id;
        return backend.ProbeRuntime();
    }

    public static GameProfileRegistry CreateDefault(
        string? silverPalaceGameDir,
        string? silverPalaceBuild,
        IAssetAdapter? unrealAdapter = null,
        IEnumerable<IRendererBackend>? extraRenderers = null)
    {
        var reg = new GameProfileRegistry();
        if (unrealAdapter != null) reg.RegisterAdapter(unrealAdapter);
        reg.RegisterAdapter(new UnityAssetAdapter());
        reg.RegisterRenderer(new UnityRendererBackend());
        if (extraRenderers != null)
        {
            foreach (var r in extraRenderers) reg.RegisterRenderer(r);
        }

        var spDetected = !string.IsNullOrWhiteSpace(silverPalaceGameDir) && Directory.Exists(silverPalaceGameDir);
        reg.RegisterProfile(new GameProfile(
            Id: "silver-palace",
            GameName: "Silver Palace",
            Engine: GameEngineKind.Unreal,
            EngineVersion: string.IsNullOrWhiteSpace(silverPalaceBuild) ? "Unreal Engine 5.4" : $"Unreal Engine 5.4 (Build {silverPalaceBuild})",
            AdapterId: "unreal-asset-adapter",
            PreferredRendererId: "unreal-native",
            FallbackRendererIds: ["blender-native-gpu", "webgl-viewport"],
            GameDir: silverPalaceGameDir,
            GameDetected: spDetected,
            RuntimeDependencies:
            [
                "CUE4Parse + CUE4Parse-Natives.dll (ACL/Oodle)",
                "Unreal Engine 5.4 Editor/Runtime (optional for live UE5.4 execution; bundle export works offline)",
                "Blender 5.3 GPU Renderer (out-of-process native EEVEE Next / Cycles)",
                "WebView2 + Three.js WebGL2 (interactive viewport)",
            ],
            SupportedFeatures:
            [
                "IoStore (.utoc/.ucas) & .pak VFS with DPAPI SecureKeyStore",
                "SkeletalMesh, Morph Targets, ACL Animations",
                "Custom Silver Palace StaticMesh (ray tracing header) & USPFastGeoContainer",
                "Landscape 16-bit Heightmap Reconstruction",
                "World Partition Cells, StreamingLevels, LevelInstances",
                "MaterialInstance Parameter Inheritance & Diagnostics",
                "LevelSequence Camera/Transform/Animation/Shot/Niagara Tracks",
            ],
            UnsupportedFeatures:
            [
                "Stripped cooked UMaterial HLSL node graphs (compiled shaders only)",
                "Live Niagara VM GPU simulation in WebGL (approximated unless rendered via UE5.4)",
                "1 locked patch container (pakchunk51-Extra-WindowsClient_4_P) missing 1/377 AES key",
            ],
            KnownLimitations:
            [
                "Unreal Engine 5.4 Editor is not installed locally; UnrealRendererBackend exports complete UE 5.4 reconstruction bundles + Python import scripts.",
            ]));

        var giProbe = UnityInstallationProbe.ProbeGenshin();
        reg.RegisterProfile(new GameProfile(
            Id: "genshin-impact",
            GameName: "Genshin Impact",
            Engine: GameEngineKind.Unity,
            EngineVersion: giProbe.Found ? $"Unity {giProbe.UnityEngineVersion} (Game {giProbe.GameVersion})" : "Unity 2017.4 LTS (Target)",
            AdapterId: "unity-asset-adapter",
            PreferredRendererId: "unity-native",
            FallbackRendererIds: [],
            GameDir: giProbe.GameDir,
            GameDetected: giProbe.Found,
            RuntimeDependencies:
            [
                "Unity AssetBundle / SerializedFile Parser (Future)",
                "Unity Runtime / Editor (Not installed / Not validated)",
            ],
            SupportedFeatures:
            [
                "Read-only installation & Unity engine version detection",
                "Engine-agnostic GameProfile & Adapter/Renderer boundary",
            ],
            UnsupportedFeatures:
            [
                "Unity AssetBundle decryption & asset extraction (Not implemented)",
                "Unity Built-in/Custom NPR shader & ParticleSystem rendering (Not validated)",
            ],
            KnownLimitations:
            [
                "Future target only: Unity support is NOT complete until genuine Unity asset parsing and rendering tests pass.",
            ],
            RenderPipeline: giProbe.RenderPipelineGuess));

        reg.SelectProfile("silver-palace");
        return reg;
    }
}
