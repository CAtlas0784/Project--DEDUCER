using System.Globalization;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Deducer.Media;

public sealed record AssetExportSummary(int Index, string Name, string Type);

public sealed record CurveKeyPoint(double Time, double Value, string InterpMode);

public sealed record CurveChannelData(string Name, string Color, IReadOnlyList<CurveKeyPoint> Keys);

public sealed record AssetMaterialTextureRef(string ParameterName, string ObjectPath, string? FilePath, bool Previewable);

public sealed record AssetMaterialScalarRef(string Name, float Value);

public sealed record AssetMaterialVectorRef(string Name, float R, float G, float B, float A, string Hex);

public sealed record AssetMaterialInfo(
    string? ParentObjectPath,
    string? ParentFilePath,
    string BlendMode,
    bool TwoSided,
    float? OpacityMaskClipValue,
    IReadOnlyList<AssetMaterialScalarRef> Scalars,
    IReadOnlyList<AssetMaterialVectorRef> Vectors,
    IReadOnlyList<AssetMaterialTextureRef> Textures);

public sealed record AssetMontageSegment(
    string SlotOrGroup,
    string? SectionName,
    double StartTime,
    double Length,
    double PlayRate,
    string? AnimObjectPath,
    string? AnimFilePath,
    double? SampleX = null,
    double? SampleY = null);

public sealed record AssetAnimationLink(
    string? BlendXName,
    double? BlendXMin,
    double? BlendXMax,
    string? BlendYName,
    double? BlendYMin,
    double? BlendYMax,
    double? Duration,
    int? Frames,
    double? Fps,
    string? Additive,
    int? BoneCount,
    int? CurveCount,
    IReadOnlyList<AssetMontageSegment> Segments);

public sealed record AssetPhysicsInfo(
    int BodyCount,
    int ConstraintCount,
    int SphereCount,
    int BoxCount,
    int CapsuleCount,
    int ConvexCount,
    IReadOnlyList<string> Bones);

public sealed record AssetSkeletonInfo(
    int BoneCount,
    int SocketCount,
    IReadOnlyList<string> Bones,
    IReadOnlyList<string> Sockets);

public sealed record AssetAudioMediaRef(
    string Language,
    uint MediaId,
    string RelativePath,
    string? FilePath,
    bool Readable,
    string? SoundBankPath);

public sealed record AssetWorldClassCount(string ClassName, int Count);

public sealed record AssetWorldInfo(
    int TotalExports,
    IReadOnlyList<AssetWorldClassCount> ClassHistogram,
    IReadOnlyList<AssetExportSummary> Actors,
    IReadOnlyList<string> Sublevels);

public sealed record AssetInspectorPayload(
    string Path,
    string PrimaryClass,
    string PreviewKind,
    IReadOnlyList<AssetExportSummary> Exports,
    IReadOnlyList<CurveChannelData>? CurveChannels = null,
    AssetMaterialInfo? Material = null,
    AssetAnimationLink? Animation = null,
    AssetPhysicsInfo? Physics = null,
    AssetSkeletonInfo? Skeleton = null,
    IReadOnlyList<AssetAudioMediaRef>? AudioRefs = null,
    AssetWorldInfo? World = null,
    string? TexturePreviewPath = null,
    string? ModelPreviewPath = null,
    string? FontResourcePath = null,
    string? ReferencedSourceFilename = null,
    string? JsonText = null,
    int TotalJsonChars = 0,
    bool Truncated = false,
    string? Note = null,
    TextureArrayInfo? TextureArray = null,
    AssetNiagaraInfo? Niagara = null);

/// <summary>
/// Lazy, single-package CUE4Parse UObject inspector for Unreal Engine assets
/// (<c>Curve*</c>, <c>Material*</c>, <c>Anim*</c>, <c>BlendSpace*</c>, <c>PhysicsAsset</c>,
/// <c>Skeleton</c>, <c>AkAudioEvent</c>, <c>Font*</c>, <c>Texture2DArray</c>, <c>World</c>, and generic packages).
/// </summary>
internal sealed class AssetInspector(
    Packages packages,
    Func<string, AnimData> readAnim)
{
    private const long MaxInspectPackageBytes = 128L * 1024 * 1024;
    private const int MaxCurveKeysPerChannel = 600;
    private const int MaxWorldActors = 200;

    private static readonly JsonSerializer SafeWriter = JsonSerializer.Create(new JsonSerializerSettings
    {
        ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
    });

    private static readonly JsonSerializerSettings SafeJsonSettings = new()
    {
        ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
    };

    private static readonly string[] PrimaryClassPriority =
    [
        "Texture2D", "TextureCube", "StaticMesh", "SkeletalMesh", "LevelSequence",
        "DataTable", "StringTable", "CurveTable",
        "AnimSequence", "AnimMontage", "BlendSpace", "BlendSpace1D", "AimOffsetBlendSpace",
        "MaterialInstanceConstant", "Material", "MaterialFunction",
        "CurveVector", "CurveFloat", "CurveLinearColor", "CurveLinearColorAtlas",
        "PhysicsAsset", "Skeleton", "AkAudioEvent", "Texture2DArray",
        "World", "Font", "FontFace",
        "NiagaraSystem", "NiagaraEmitter",
        "PlotAvatarDataAsset", "PlotAnimDataAsset",
        "WidgetBlueprintGeneratedClass", "AnimBlueprintGeneratedClass", "BlueprintGeneratedClass",
    ];

    public AssetInspectorPayload InspectPackage(string path, int maxChars = 65_000)
    {
        var file = packages.File(path);
        if (file.Size > MaxInspectPackageBytes)
        {
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: file.Extension.Equals("umap", StringComparison.OrdinalIgnoreCase) ? "World" : "LargePackage",
                PreviewKind: "tooLarge",
                Exports: [],
                Note: $"Package size ({file.Size:N0} bytes) exceeds on-demand inspect limit ({MaxInspectPackageBytes:N0} bytes).");
        }

        var pkg = packages.Load(file.Path);
        var exports = pkg.GetExports().ToArray();
        var exportSummaries = exports.Take(200)
            .Select((e, i) => new AssetExportSummary(i, e.Name, e.ExportType))
            .ToArray();

        var primaryExport = PickPrimaryExport(file, exports);
        var primaryClass = ResolvePrimaryClass(file, exports, primaryExport);

        // World (.umap) can hold 20,000+ actors: avoid serializing all exports to JSON.
        if (file.Extension.Equals("umap", StringComparison.OrdinalIgnoreCase) || primaryClass == "World")
        {
            return InspectWorld(file, exports, exportSummaries, maxChars);
        }

        var primaryObj = TryToJObject(primaryExport);
        var props = primaryObj?["Properties"] as JObject;
        var (jsonText, totalChars, truncated) = SerializeBoundedExports(exports, maxChars);

        if (primaryClass is "Texture2D" or "TextureCube" or "Texture2DArray")
        {
            var texArray = primaryExport is UTexture2DArray t2da ? TextureArrayConverter.Inspect(t2da) : null;
            var canPng = texArray is { SliceCount: > 0 } || CanDecodeTexturePreview(primaryExport);
            var previewKind = texArray is { SliceCount: > 0 } ? "textureArray" : canPng ? "texture" : "json";
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: primaryClass,
                PreviewKind: previewKind,
                Exports: exportSummaries,
                TexturePreviewPath: canPng ? file.Path : null,
                JsonText: jsonText,
                TotalJsonChars: totalChars,
                Truncated: truncated,
                Note: canPng ? null : "Texture pixel format or slice layout cannot be PNG-decoded on CPU.",
                TextureArray: texArray);
        }

        if (primaryClass is "StaticMesh" or "SkeletalMesh")
        {
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: primaryClass,
                PreviewKind: "model",
                Exports: exportSummaries,
                ModelPreviewPath: file.Path,
                JsonText: jsonText,
                TotalJsonChars: totalChars,
                Truncated: truncated);
        }

        if (primaryClass is "CurveFloat" or "CurveVector" or "CurveLinearColor" or "CurveLinearColorAtlas")
        {
            var channels = props != null ? ExtractCurveChannels(props, primaryClass) : [];
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: primaryClass,
                PreviewKind: channels.Count > 0 ? "curve" : "json",
                Exports: exportSummaries,
                CurveChannels: channels,
                JsonText: jsonText,
                TotalJsonChars: totalChars,
                Truncated: truncated);
        }

        if (primaryClass is "MaterialInstanceConstant" or "Material" or "MaterialFunction")
        {
            var matInfo = BuildMaterialInfo(primaryExport, props);
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: primaryClass,
                PreviewKind: "material",
                Exports: exportSummaries,
                Material: matInfo,
                JsonText: jsonText,
                TotalJsonChars: totalChars,
                Truncated: truncated);
        }

        if (primaryClass == "AnimSequence")
        {
            var animInfo = TryReadAnimMeta(file.Path);
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: primaryClass,
                PreviewKind: animInfo != null ? "animSequence" : "json",
                Exports: exportSummaries,
                Animation: animInfo,
                JsonText: jsonText,
                TotalJsonChars: totalChars,
                Truncated: truncated);
        }

        if (primaryClass is "AnimMontage" or "BlendSpace" or "BlendSpace1D" or "AimOffsetBlendSpace")
        {
            var animLink = props != null ? BuildAnimLinkInfo(props, primaryClass) : null;
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: primaryClass,
                PreviewKind: animLink != null ? "animation" : "json",
                Exports: exportSummaries,
                Animation: animLink,
                JsonText: jsonText,
                TotalJsonChars: totalChars,
                Truncated: truncated);
        }

        if (primaryClass == "PhysicsAsset")
        {
            var phys = BuildPhysicsInfo(exports);
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: primaryClass,
                PreviewKind: "physics",
                Exports: exportSummaries,
                Physics: phys,
                JsonText: jsonText,
                TotalJsonChars: totalChars,
                Truncated: truncated);
        }

        if (primaryClass == "Skeleton")
        {
            var skel = BuildSkeletonInfo(primaryExport, props);
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: primaryClass,
                PreviewKind: skel != null ? "skeleton" : "json",
                Exports: exportSummaries,
                Skeleton: skel,
                JsonText: jsonText,
                TotalJsonChars: totalChars,
                Truncated: truncated);
        }

        if (primaryClass == "AkAudioEvent")
        {
            var audioRefs = ExtractAudioEventRefs(primaryObj);
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: primaryClass,
                PreviewKind: "audioEvent",
                Exports: exportSummaries,
                AudioRefs: audioRefs,
                JsonText: jsonText,
                TotalJsonChars: totalChars,
                Truncated: truncated);
        }

        if (primaryClass is "Font" or "FontFace")
        {
            var (fontPath, sourceFilename) = ResolveFontResource(file.Path, primaryClass, props);
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: primaryClass,
                PreviewKind: fontPath != null ? "font" : "json",
                Exports: exportSummaries,
                FontResourcePath: fontPath,
                ReferencedSourceFilename: sourceFilename,
                JsonText: jsonText,
                TotalJsonChars: totalChars,
                Truncated: truncated);
        }

        if (primaryClass is "NiagaraSystem" or "NiagaraEmitter")
        {
            var niagara = NiagaraInspector.Inspect(packages, pkg, exports);
            return new AssetInspectorPayload(
                Path: file.Path,
                PrimaryClass: primaryClass,
                PreviewKind: niagara != null ? "niagara" : "json",
                Exports: exportSummaries,
                JsonText: jsonText,
                TotalJsonChars: totalChars,
                Truncated: truncated,
                Niagara: niagara);
        }

        return new AssetInspectorPayload(
            Path: file.Path,
            PrimaryClass: primaryClass,
            PreviewKind: "json",
            Exports: exportSummaries,
            JsonText: jsonText,
            TotalJsonChars: totalChars,
            Truncated: truncated);
    }

    private AssetInspectorPayload InspectWorld(
        GameFile file,
        UObject[] exports,
        AssetExportSummary[] exportSummaries,
        int maxChars)
    {
        var histogram = exports
            .GroupBy(e => string.IsNullOrEmpty(e.ExportType) ? "(unknown)" : e.ExportType, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Take(25)
            .Select(g => new AssetWorldClassCount(g.Key, g.Count()))
            .ToArray();

        var actors = exports
            .Select((e, i) => (e, i))
            .Where(x => !x.e.ExportType.EndsWith("Component", StringComparison.OrdinalIgnoreCase)
                && x.e.ExportType is not ("BodySetup" or "Model" or "NavCollision" or "MaterialInstanceDynamic"))
            .Take(MaxWorldActors)
            .Select(x => new AssetExportSummary(x.i, x.e.Name, x.e.ExportType))
            .ToArray();

        var sublevels = new List<string>();
        foreach (var e in exports)
        {
            if (e.ExportType is "World" or "LevelStreamingDynamic" or "LevelStreamingAlwaysLoaded" or "LevelStreaming")
            {
                var obj = TryToJObject(e);
                foreach (var tok in obj?.SelectTokens("$..WorldAsset.AssetPathName") ?? [])
                {
                    var s = tok.ToString();
                    if (!string.IsNullOrWhiteSpace(s) && !sublevels.Contains(s, StringComparer.OrdinalIgnoreCase))
                        sublevels.Add(s);
                }
                foreach (var tok in obj?.SelectTokens("$..StreamingLevels[*].ObjectPath") ?? [])
                {
                    var s = tok.ToString();
                    if (!string.IsNullOrWhiteSpace(s) && !sublevels.Contains(s, StringComparer.OrdinalIgnoreCase))
                        sublevels.Add(s);
                }
            }
        }

        var worldExports = exports
            .Where(e => e.ExportType is "World" or "Level" || e.ExportType.StartsWith("LevelStreaming", StringComparison.OrdinalIgnoreCase))
            .Take(12)
            .ToArray();
        var (jsonText, totalChars, truncated) = SerializeBoundedExports(worldExports.Length > 0 ? worldExports : exports.Take(5).ToArray(), maxChars);

        return new AssetInspectorPayload(
            Path: file.Path,
            PrimaryClass: "World",
            PreviewKind: "world",
            Exports: exportSummaries,
            World: new AssetWorldInfo(exports.Length, histogram, actors, sublevels),
            JsonText: jsonText,
            TotalJsonChars: totalChars,
            Truncated: truncated);
    }

    private static UObject? PickPrimaryExport(GameFile file, UObject[] exports)
    {
        if (exports.Length == 0) return null;
        foreach (var prio in PrimaryClassPriority)
        {
            var hit = exports.FirstOrDefault(e => e.ExportType.Equals(prio, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
        }
        var stem = Path.GetFileNameWithoutExtension(file.Name);
        var byName = exports.FirstOrDefault(e => e.Name.Equals(stem, StringComparison.OrdinalIgnoreCase))
            ?? exports.FirstOrDefault(e => e.Name.Equals($"Default__{stem}_C", StringComparison.OrdinalIgnoreCase));
        return byName ?? exports[^1];
    }

    private static string ResolvePrimaryClass(GameFile file, UObject[] exports, UObject? primary)
    {
        if (file.Extension.Equals("umap", StringComparison.OrdinalIgnoreCase))
            return "World";
        if (primary == null)
            return "(empty)";
        foreach (var prio in PrimaryClassPriority)
        {
            if (exports.Any(e => e.ExportType.Equals(prio, StringComparison.OrdinalIgnoreCase)))
                return prio;
        }
        var clsName = primary.Class?.Name.Text;
        if (clsName is "WidgetBlueprintGeneratedClass" or "AnimBlueprintGeneratedClass" or "BlueprintGeneratedClass")
            return clsName;
        if (primary.ExportType.EndsWith("_C", StringComparison.Ordinal) && !string.IsNullOrEmpty(clsName))
            return clsName;
        return string.IsNullOrEmpty(primary.ExportType) ? "(unknown)" : primary.ExportType;
    }

    private static bool CanDecodeTexturePreview(UObject? export)
    {
        if (export is not UTexture tex) return false;
        if (export is UTexture2D or UTextureCube) return true;
        try
        {
            _ = TextureConverter.ToPng(tex, 64);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    internal static List<CurveChannelData> ExtractCurveChannels(JObject props, string primaryClass)
    {
        var channels = new List<CurveChannelData>();
        if (props["FloatCurve"] is JObject single)
        {
            var keys = ParseRichCurveKeys(single);
            if (keys.Count > 0) channels.Add(new CurveChannelData("Value", "#38bdf8", keys));
            return channels;
        }

        if (props["FloatCurves"] is JArray arr)
        {
            string[] names = primaryClass == "CurveLinearColor" ? ["R", "G", "B", "A"] : ["X", "Y", "Z", "W"];
            string[] colors = ["#f87171", "#4ade80", "#60a5fa", "#c084fc"];
            for (var i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JObject obj) continue;
                var keys = ParseRichCurveKeys(obj);
                if (keys.Count > 0)
                    channels.Add(new CurveChannelData(i < names.Length ? names[i] : $"C{i}", i < colors.Length ? colors[i] : "#e5e5e5", keys));
            }
            return channels;
        }

        // CUE4Parse serializes UE static FFloatCurve FloatCurves[N] as "FloatCurves", "FloatCurves[1]", ...
        (string Key, string Name, string Color)[] indexedSlots = primaryClass == "CurveLinearColor"
            ? [("FloatCurves", "R", "#f87171"), ("FloatCurves[1]", "G", "#4ade80"), ("FloatCurves[2]", "B", "#60a5fa"), ("FloatCurves[3]", "A", "#c084fc")]
            : [("FloatCurves", "X", "#f87171"), ("FloatCurves[1]", "Y", "#4ade80"), ("FloatCurves[2]", "Z", "#60a5fa")];

        foreach (var slot in indexedSlots)
        {
            if (props[slot.Key] is not JObject curveObj) continue;
            var keys = ParseRichCurveKeys(curveObj);
            if (keys.Count > 0)
                channels.Add(new CurveChannelData(slot.Name, slot.Color, keys));
        }

        return channels;
    }

    private static List<CurveKeyPoint> ParseRichCurveKeys(JObject curveObj)
    {
        if (curveObj["Keys"] is not JArray arr || arr.Count == 0)
            return [];

        var all = new List<CurveKeyPoint>(arr.Count);
        foreach (var tok in arr)
        {
            if (tok is not JObject ko) continue;
            var time = ko["Time"]?.Value<double?>() ?? 0;
            var val = ko["Value"]?.Value<double?>() ?? 0;
            var mode = ko["InterpMode"]?.ToString() ?? "";
            if (double.IsFinite(time) && double.IsFinite(val))
                all.Add(new CurveKeyPoint(time, val, mode));
        }
        if (all.Count <= MaxCurveKeysPerChannel) return all;

        var step = (double)(all.Count - 1) / (MaxCurveKeysPerChannel - 1);
        var sampled = new List<CurveKeyPoint>(MaxCurveKeysPerChannel);
        for (var i = 0; i < MaxCurveKeysPerChannel; i++)
            sampled.Add(all[Math.Min(all.Count - 1, (int)Math.Round(i * step))]);
        return sampled;
    }

    private AssetMaterialInfo BuildMaterialInfo(UObject? primaryExport, JObject? props)
    {
        var parentObjPath = props?["Parent"]?["ObjectPath"]?.ToString();
        var parentFilePath = packages.FilePath(parentObjPath);

        if (primaryExport is UMaterialInterface mat)
        {
            try
            {
                var p = MaterialReader.Collect(mat);
                var textures = p.Textures
                    .DistinctBy(t => (t.Name, t.Path))
                    .Select(t =>
                    {
                        var fp = packages.FilePath(t.Path);
                        var canPreview = fp != null && IsPreviewableTextureFile(fp);
                        return new AssetMaterialTextureRef(t.Name, t.Path, fp, canPreview);
                    })
                    .ToArray();

                var scalars = p.Scalars
                    .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(kv => new AssetMaterialScalarRef(kv.Key, kv.Value))
                    .ToArray();

                var vectors = p.Vectors
                    .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(kv => new AssetMaterialVectorRef(kv.Key, kv.Value.R, kv.Value.G, kv.Value.B, kv.Value.A, ToSrgbHex(kv.Value.R, kv.Value.G, kv.Value.B)))
                    .ToArray();

                return new AssetMaterialInfo(
                    ParentObjectPath: parentObjPath,
                    ParentFilePath: parentFilePath,
                    BlendMode: p.Blend?.ToString() ?? props?["BlendMode"]?.ToString() ?? "BLEND_Opaque",
                    TwoSided: p.TwoSided ?? false,
                    OpacityMaskClipValue: p.Clip,
                    Scalars: scalars,
                    Vectors: vectors,
                    Textures: textures);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Fallback to direct JSON properties if a parent package lives in a locked container.
            }
        }

        var fallbackTextures = new List<AssetMaterialTextureRef>();
        if (props != null)
        {
            foreach (var texEntry in props.SelectTokens("$..TextureParameterValues[*]").OfType<JObject>())
            {
                var name = texEntry["ParameterInfo"]?["Name"]?.ToString() ?? "Texture";
                var objPath = texEntry["ParameterValue"]?["ObjectPath"]?.ToString();
                if (string.IsNullOrEmpty(objPath)) continue;
                var fp = packages.FilePath(objPath);
                fallbackTextures.Add(new AssetMaterialTextureRef(name, objPath, fp, fp != null && IsPreviewableTextureFile(fp)));
            }
        }

        return new AssetMaterialInfo(
            ParentObjectPath: parentObjPath,
            ParentFilePath: parentFilePath,
            BlendMode: props?["BlendMode"]?.ToString() ?? "BLEND_Opaque",
            TwoSided: props?["TwoSided"]?.Value<bool?>() ?? false,
            OpacityMaskClipValue: props?["OpacityMaskClipValue"]?.Value<float?>(),
            Scalars: [],
            Vectors: [],
            Textures: fallbackTextures);
    }

    private bool IsPreviewableTextureFile(string virtualPath) =>
        packages.Provider.Files.TryGetValue(virtualPath, out var gf) && packages.ClassNames(gf).Any(c => c is "Texture2D" or "TextureCube");

    internal static string ToSrgbHex(float r, float g, float b)
    {
        static byte ToByte(float linear)
        {
            var clamped = Math.Clamp(linear, 0f, 1f);
            var srgb = clamped <= 0.0031308f ? clamped * 12.92f : 1.055f * MathF.Pow(clamped, 1f / 2.4f) - 0.055f;
            return (byte)Math.Clamp((int)MathF.Round(srgb * 255f), 0, 255);
        }
        return $"#{ToByte(r):X2}{ToByte(g):X2}{ToByte(b):X2}";
    }

    private AssetAnimationLink? TryReadAnimMeta(string path)
    {
        try
        {
            var meta = readAnim(path);
            return new AssetAnimationLink(
                BlendXName: null, BlendXMin: null, BlendXMax: null,
                BlendYName: null, BlendYMin: null, BlendYMax: null,
                Duration: meta.Duration, Frames: meta.Frames, Fps: Math.Round(meta.Fps, 2),
                Additive: meta.Additive, BoneCount: meta.Bones.Count, CurveCount: meta.Curves.Count,
                Segments: []);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private AssetAnimationLink BuildAnimLinkInfo(JObject props, string primaryClass)
    {
        var segments = new List<AssetMontageSegment>();

        if (primaryClass == "AnimMontage")
        {
            if (props["SlotAnimTracks"] is JArray tracks)
            {
                foreach (var tr in tracks.OfType<JObject>())
                {
                    var slot = tr["SlotName"]?.ToString() ?? "DefaultSlot";
                    var animSegs = tr["AnimTrack"]?["AnimSegments"] as JArray;
                    if (animSegs == null) continue;
                    foreach (var seg in animSegs.OfType<JObject>())
                    {
                        var animObjPath = seg["AnimReference"]?["ObjectPath"]?.ToString();
                        segments.Add(new AssetMontageSegment(
                            SlotOrGroup: slot,
                            SectionName: null,
                            StartTime: seg["StartPos"]?.Value<double?>() ?? 0,
                            Length: (seg["AnimEndTime"]?.Value<double?>() ?? 0) - (seg["AnimStartTime"]?.Value<double?>() ?? 0),
                            PlayRate: seg["AnimPlayRate"]?.Value<double?>() ?? 1,
                            AnimObjectPath: animObjPath,
                            AnimFilePath: packages.FilePath(animObjPath)));
                    }
                }
            }
            if (segments.Count == 0 && props["CompositeSections"] is JArray sections)
            {
                foreach (var sec in sections.OfType<JObject>())
                {
                    var animObjPath = sec["LinkedSequence"]?["ObjectPath"]?.ToString();
                    segments.Add(new AssetMontageSegment(
                        SlotOrGroup: "Section",
                        SectionName: sec["SectionName"]?.ToString(),
                        StartTime: sec["SegmentBeginTime"]?.Value<double?>() ?? 0,
                        Length: sec["SegmentLength"]?.Value<double?>() ?? 0,
                        PlayRate: 1,
                        AnimObjectPath: animObjPath,
                        AnimFilePath: packages.FilePath(animObjPath)));
                }
            }
        }
        else if (props["SampleData"] is JArray samples)
        {
            foreach (var sm in samples.OfType<JObject>())
            {
                var animObjPath = sm["Animation"]?["ObjectPath"]?.ToString();
                var sv = sm["SampleValue"] as JObject;
                segments.Add(new AssetMontageSegment(
                    SlotOrGroup: "Sample",
                    SectionName: null,
                    StartTime: 0,
                    Length: props["AnimLength"]?.Value<double?>() ?? 0,
                    PlayRate: sm["RateScale"]?.Value<double?>() ?? 1,
                    AnimObjectPath: animObjPath,
                    AnimFilePath: packages.FilePath(animObjPath),
                    SampleX: sv?["X"]?.Value<double?>(),
                    SampleY: sv?["Y"]?.Value<double?>()));
            }
        }

        var bx = props["BlendParameters"] as JObject;
        var by = props["BlendParameters[1]"] as JObject;
        return new AssetAnimationLink(
            BlendXName: bx?["DisplayName"]?.ToString(),
            BlendXMin: bx?["Min"]?.Value<double?>(),
            BlendXMax: bx?["Max"]?.Value<double?>(),
            BlendYName: by?["DisplayName"]?.ToString(),
            BlendYMin: by?["Min"]?.Value<double?>(),
            BlendYMax: by?["Max"]?.Value<double?>(),
            Duration: props["SequenceLength"]?.Value<double?>() ?? props["AnimLength"]?.Value<double?>(),
            Frames: null,
            Fps: null,
            Additive: null,
            BoneCount: null,
            CurveCount: null,
            Segments: segments);
    }

    private static AssetPhysicsInfo BuildPhysicsInfo(UObject[] exports)
    {
        var bodies = 0;
        var constraints = 0;
        var spheres = 0;
        var boxes = 0;
        var capsules = 0;
        var convexes = 0;
        var bones = new List<string>();

        foreach (var e in exports)
        {
            if (e.ExportType == "SkeletalBodySetup")
            {
                bodies++;
                var jo = TryToJObject(e);
                var p = jo?["Properties"] as JObject;
                var bn = p?["BoneName"]?.ToString();
                if (!string.IsNullOrEmpty(bn) && !bones.Contains(bn, StringComparer.OrdinalIgnoreCase))
                    bones.Add(bn);
                var agg = p?["AggGeom"] as JObject;
                if (agg != null)
                {
                    spheres += (agg["SphereElems"] as JArray)?.Count ?? 0;
                    boxes += (agg["BoxElems"] as JArray)?.Count ?? 0;
                    capsules += (agg["SphylElems"] as JArray)?.Count ?? 0;
                    convexes += (agg["ConvexElems"] as JArray)?.Count ?? 0;
                }
            }
            else if (e.ExportType == "PhysicsConstraintTemplate")
            {
                constraints++;
            }
        }

        return new AssetPhysicsInfo(bodies, constraints, spheres, boxes, capsules, convexes, bones);
    }

    private static AssetSkeletonInfo? BuildSkeletonInfo(UObject? primaryExport, JObject? props)
    {
        var boneNames = new List<string>();
        var totalBones = 0;
        if (primaryExport is USkeleton skel && skel.ReferenceSkeleton?.FinalRefBoneInfo is { Length: > 0 } refBones)
        {
            totalBones = refBones.Length;
            foreach (var b in refBones.Take(500))
                boneNames.Add(b.Name.Text);
        }

        var socketNames = new List<string>();
        if (props?["Sockets"] is JArray socks)
        {
            foreach (var s in socks.OfType<JObject>())
            {
                var sn = s["SocketName"]?.ToString() ?? s["ObjectName"]?.ToString();
                if (!string.IsNullOrEmpty(sn)) socketNames.Add(sn);
            }
        }

        if (totalBones == 0 && socketNames.Count == 0) return null;
        return new AssetSkeletonInfo(totalBones, socketNames.Count, boneNames, socketNames);
    }

    private IReadOnlyList<AssetAudioMediaRef> ExtractAudioEventRefs(JObject? primaryObj)
    {
        if (primaryObj == null) return [];
        var refs = new List<AssetAudioMediaRef>();
        if (primaryObj.SelectToken("EventCookedData.EventLanguageMap") is JArray langMap)
        {
            foreach (var item in langMap.OfType<JObject>())
            {
                var lang = item["Key"]?["LanguageName"]?.ToString() ?? "SFX";
                var val = item["Value"] as JObject;
                if (val == null) continue;
                var bankRel = val.SelectToken("SoundBanks[0].PackagedFile.PathName")?.ToString();
                var bankVirtual = ResolveContentPath(bankRel);
                if (val["Media"] is JArray mediaArr)
                {
                    foreach (var m in mediaArr.OfType<JObject>())
                    {
                        var rel = m["PackagedFile"]?["PathName"]?.ToString() ?? "";
                        var id = m["MediaId"]?.Value<uint?>() ?? 0;
                        var virt = ResolveContentPath(rel);
                        refs.Add(new AssetAudioMediaRef(lang, id, rel, virt, virt != null && packages.Provider.Files.ContainsKey(virt), bankVirtual));
                    }
                }
            }
        }
        return refs;
    }

    private string? ResolveContentPath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        var clean = relativePath.Replace('\\', '/').TrimStart('/');
        foreach (var candidate in (string[])[$"SilverPalace/Content/{clean}", $"Engine/Content/{clean}", clean])
        {
            if (packages.Provider.Files.TryGetValue(candidate, out var gf))
                return gf.Path;
        }
        return $"SilverPalace/Content/{clean}";
    }

    private (string? FontResourcePath, string? SourceFilename) ResolveFontResource(string assetPath, string primaryClass, JObject? props)
    {
        string? sourceFilename = props?["SourceFilename"]?.ToString();

        if (primaryClass == "FontFace")
        {
            return (FindSiblingFontFile(assetPath), sourceFilename);
        }

        var faceObjPath = props?.SelectToken("CompositeFont.DefaultTypeface.Fonts[0].Font.LocalFontFaceAsset.ObjectPath")?.ToString();
        var faceAssetPath = packages.FilePath(faceObjPath);
        if (faceAssetPath != null)
        {
            try
            {
                var faceObj = TryToJObject(packages.Load(faceAssetPath).GetExports().FirstOrDefault());
                sourceFilename ??= faceObj?["Properties"]?["SourceFilename"]?.ToString();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            return (FindSiblingFontFile(faceAssetPath), sourceFilename);
        }
        return (FindSiblingFontFile(assetPath), sourceFilename);
    }

    private string? FindSiblingFontFile(string uassetPath)
    {
        foreach (var ext in (string[])[".ufont", ".ttf", ".otf"])
        {
            var candidate = Path.ChangeExtension(uassetPath, ext).Replace('\\', '/');
            if (packages.Provider.Files.TryGetValue(candidate, out var gf))
                return gf.Path;
        }
        return null;
    }

    private static JObject? TryToJObject(UObject? obj)
    {
        if (obj == null) return null;
        try { return JObject.FromObject(obj, SafeWriter); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static (string Text, int TotalChars, bool Truncated) SerializeBoundedExports(UObject[] exports, int maxChars)
    {
        var limit = Math.Clamp(maxChars, 1_000, 250_000);
        try
        {
            var full = JsonConvert.SerializeObject(exports, Formatting.Indented, SafeJsonSettings);
            if (full.Length <= limit)
                return (full, full.Length, false);
            return (full[..limit] + "\n... [truncated]", full.Length, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var msg = $"/* Serialization partial/failed: {ex.Message} */";
            return (msg, msg.Length, false);
        }
    }
}
