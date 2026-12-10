namespace Deducer.Core.Pipeline;

public sealed record AssetCatalogClassification(
    string PrimaryClass,
    string SupportTier,
    bool HasParentPackage,
    string? ParentPackagePath,
    string PreviewCapability = AssetCatalogClassifier.CapStructuredMetadata);

/// <summary>
/// Classifies non-extracted / on-demand inventory records by actual Unreal UObject / export class,
/// container sidecar parent relationship, parser availability, and honest preview capability
/// (distinguishing 3D/image/audio/plot/disassembly/metadata/raw-hex without inflating preview claims).
/// </summary>
public static class AssetCatalogClassifier
{
    public const string TierOnDemandViewable = "ON_DEMAND_VIEWABLE";
    public const string TierNoParser = "NO_PARSER";

    public const string CapVisual3D = "Visual3D";
    public const string CapVisualImage = "VisualImage";
    public const string CapInteractiveAudio = "InteractiveAudio";
    public const string CapCurvePlot = "CurvePlot";
    public const string CapDisassembly = "Disassembly";
    public const string CapStructuredMetadata = "StructuredMetadata";
    public const string CapRawHex = "RawHex";

    private static readonly string[] PriorityUObjectClasses =
    [
        "AnimSequence", "AnimMontage", "BlendSpace", "BlendSpace1D", "AimOffsetBlendSpace",
        "MaterialInstanceConstant", "Material", "MaterialFunction",
        "CurveVector", "CurveFloat", "CurveLinearColor", "CurveLinearColorAtlas",
        "PhysicsAsset", "Skeleton", "AkAudioEvent", "Texture2DArray",
        "NiagaraSystem", "NiagaraEmitter", "PlotAvatarDataAsset", "PlotAnimDataAsset",
        "BlueprintGeneratedClass", "AnimBlueprintGeneratedClass", "WidgetBlueprintGeneratedClass",
        "Font", "FontFace", "MapBuildDataRegistry",
    ];

    public static AssetCatalogClassification ClassifyUnsupported(UnsupportedExtractionItem item) =>
        Classify(item.SourcePath, item.Category, item.Format, item.Reason);

    public static AssetCatalogClassification Classify(string sourcePath, string category, string format, string reason)
    {
        var fmt = format.ToLowerInvariant();
        if (fmt == "uasset")
        {
            if (category.Equals("Animations", StringComparison.OrdinalIgnoreCase) ||
                reason.Contains("AnimSequence", StringComparison.OrdinalIgnoreCase) ||
                reason.Contains("3D animation", StringComparison.OrdinalIgnoreCase))
            {
                return new AssetCatalogClassification("AnimSequence", TierOnDemandViewable, false, null, CapVisual3D);
            }

            var parsedClass = ExtractPrimaryUObjectClass(reason);
            return new AssetCatalogClassification(parsedClass, TierOnDemandViewable, false, null, CapabilityForUObjectClass(parsedClass));
        }

        if (fmt is "ubulk" or "uptnl")
        {
            var parentPath = TryParentUassetPath(sourcePath);
            return new AssetCatalogClassification("BulkStreamBuffer", TierOnDemandViewable, parentPath != null, parentPath, CapVisual3D);
        }

        if (fmt == "umap")
            return new AssetCatalogClassification("WorldLevel", TierOnDemandViewable, false, null, CapVisual3D);

        if (fmt == "bnk")
            return new AssetCatalogClassification("WwiseSoundBank", TierOnDemandViewable, false, null, CapInteractiveAudio);

        if (fmt is "ttf" or "otf" or "ufont")
            return new AssetCatalogClassification("FontResource", TierOnDemandViewable, false, null, CapVisualImage);

        if (fmt == "luac")
            return new AssetCatalogClassification("LuaBytecode", TierOnDemandViewable, false, null, CapDisassembly);

        if (fmt is "res" or "brk" or "icu" or "nrm" or "cfu")
            return new AssetCatalogClassification($"IcuResource (.{fmt})", TierOnDemandViewable, false, null, CapStructuredMetadata);

        if (fmt == "locmeta")
            return new AssetCatalogClassification("LocMeta", TierOnDemandViewable, false, null, CapStructuredMetadata);

        if (fmt == "bgiddata")
            return new AssetCatalogClassification("BgidRegistry", TierOnDemandViewable, false, null, CapStructuredMetadata);

        return new AssetCatalogClassification(
            string.IsNullOrEmpty(fmt) ? "RawBinary" : $"RawBinary (.{fmt})",
            TierNoParser,
            false,
            null,
            CapRawHex);
    }

    public static bool IsOnDemandPreviewable(UnsupportedExtractionItem item) =>
        ClassifyUnsupported(item).SupportTier == TierOnDemandViewable;

    public static string CapabilityForUObjectClass(string cls) => cls switch
    {
        "AnimSequence" or "AnimMontage" or "BlendSpace" or "BlendSpace1D" or "AimOffsetBlendSpace"
            or "MaterialInstanceConstant" or "Material" or "PhysicsAsset" or "Skeleton" or "World" or "WorldLevel"
            or "StaticMesh" or "SkeletalMesh" => CapVisual3D,
        "Texture2D" or "TextureCube" or "Texture2DArray" or "Font" or "FontFace" or "FontResource" => CapVisualImage,
        "AkAudioEvent" or "WwiseSoundBank" => CapInteractiveAudio,
        "CurveVector" or "CurveFloat" or "CurveLinearColor" or "CurveLinearColorAtlas" => CapCurvePlot,
        "LuaBytecode" => CapDisassembly,
        _ => CapStructuredMetadata,
    };

    public static string? TryParentUassetPath(string path)
    {
        foreach (var suffix in (string[])[".m.ubulk", ".ubulk", ".uptnl"])
        {
            if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return path[..^suffix.Length] + ".uasset";
        }
        return null;
    }

    public static IReadOnlyList<string> TryParentPackagePaths(string path)
    {
        foreach (var suffix in (string[])[".m.ubulk", ".ubulk", ".uptnl"])
        {
            if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                var stem = path[..^suffix.Length];
                return [stem + ".uasset", stem + ".umap"];
            }
        }
        return [];
    }

    private static string ExtractPrimaryUObjectClass(string reason)
    {
        const string prefix = "Unsupported Unreal asset class:";
        var idx = reason.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return "UnrealAsset";

        var listPart = reason[(idx + prefix.Length)..].Trim();
        if (string.IsNullOrEmpty(listPart))
            return "UnrealAsset";

        var tokens = listPart.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var prio in PriorityUObjectClasses)
        {
            if (tokens.Any(t => t.Equals(prio, StringComparison.OrdinalIgnoreCase)))
                return prio;
        }
        return tokens[0];
    }
}
