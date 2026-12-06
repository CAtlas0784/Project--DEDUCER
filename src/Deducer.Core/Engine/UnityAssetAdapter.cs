namespace Deducer.Core.Engine;

/// <summary>
/// Future Unity asset adapter contract for Unity titles (e.g. Genshin Impact).
/// Never fabricates fake meshes/materials; reports NotValidated until real Unity AssetBundle
/// parsing and serialized asset validation succeed.
/// </summary>
public sealed class UnityAssetAdapter : IAssetAdapter
{
    public AssetAdapterDescriptor Descriptor { get; } = new(
        Id: "unity-asset-adapter",
        DisplayName: "UnityAssetAdapter (Future Target)",
        Engine: GameEngineKind.Unity,
        VersionSupport: "Unity 2017.4 LTS / 2021-2023 / Unity 6 (Contract Ready)",
        Status: FeatureSupportStatus.NotValidated,
        SupportedAssetKinds:
        [
            "Unity AssetBundle / SerializedFile Metadata",
            "Mesh & SkinnedMeshRenderer",
            "Material & Shader Property Tables",
            "Texture2D",
            "Animator / AnimationClip",
            "GameObject Scene Hierarchy",
            "ParticleSystem",
        ],
        Limitations:
        [
            "Genuine Unity asset parsing and rendering have NOT been validated yet.",
            "Genshin Impact uses custom encrypted/XOR'd Unity 2017.4 AssetBundles (blk/AssetBundle formats) requiring dedicated Unity parser integration.",
            "Built-in, URP, and HDRP shader pipelines are not interchangeable and must be handled per-pipeline.",
        ]);

    public bool CanHandle(string gameDir) =>
        !string.IsNullOrWhiteSpace(gameDir) &&
        Directory.Exists(gameDir) &&
        (Directory.Exists(Path.Combine(gameDir, "GenshinImpact_Data")) ||
         File.Exists(Path.Combine(gameDir, "UnityPlayer.dll")));

    public string? DetectGameVersion(string gameDir) =>
        UnityInstallationProbe.ProbeGenshin(gameDir).GameVersion;

    public Task<NormalizedSceneGraph> BuildNormalizedSceneAsync(AssetAdapterQuery query, CancellationToken ct = default)
    {
        throw new NotSupportedException(
            "UnityAssetAdapter is not validated for live asset extraction yet. " +
            "A genuine Unity AssetBundle parser + UnityRendererBackend PoC must be validated before enabling Unity scene loading.");
    }
}
