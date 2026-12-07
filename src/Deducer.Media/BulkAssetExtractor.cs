using System.Text;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Texture;
using Newtonsoft.Json;

namespace Deducer.Media;

internal sealed class BoundedByteArrayJsonConverter : JsonConverter<byte[]>
{
    private const int MaxInlineBytes = 4096;

    public override void WriteJson(JsonWriter writer, byte[]? value, JsonSerializer serializer)
    {
        if (value == null)
        {
            writer.WriteNull();
            return;
        }
        if (value.Length <= MaxInlineBytes)
        {
            writer.WriteValue(Convert.ToBase64String(value));
            return;
        }
        var previewLen = Math.Min(32, value.Length);
        writer.WriteStartObject();
        writer.WritePropertyName("$binaryLength");
        writer.WriteValue(value.Length);
        writer.WritePropertyName("$previewHex");
        writer.WriteValue(Convert.ToHexStringLower(value.AsSpan(0, previewLen)));
        writer.WriteEndObject();
    }

    public override byte[]? ReadJson(JsonReader reader, Type objectType, byte[]? existingValue, bool hasExistingValue, JsonSerializer serializer) =>
        throw new NotSupportedException();
}

/// <summary>
/// Structural bulk extractor for all Unreal <c>.uasset</c> classes and <c>.umap</c> world packages.
/// Separated from <see cref="MediaService"/> to keep bulk serialization isolated from interactive viewer caches.
/// </summary>
internal static class BulkAssetExtractor
{
    private const long MaxFullExportBytes = 128L * 1024 * 1024;

    private static readonly JsonSerializerSettings BulkSafeJsonSettings = new()
    {
        ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
        MaxDepth = 64,
        Error = (_, args) => { args.ErrorContext.Handled = true; },
        Converters = [new BoundedByteArrayJsonConverter()],
    };

    public static UassetConversionResult ConvertUasset(
        Packages packages,
        AnimSequenceConverter anims,
        Func<string, byte[]> texturePngUncached,
        Func<string, byte[]> glbUncached,
        Func<string, SequenceInfo> readSequenceLocal,
        string path,
        bool includeAnimations)
    {
        var file = packages.File(path);
        var classes = packages.ClassNames(file);
        var nonEmpty = classes.Where(c => !string.IsNullOrEmpty(c)).Distinct(StringComparer.Ordinal).ToArray();
        var primary = nonEmpty.FirstOrDefault(c => c is "Texture2D" or "TextureCube" or "Texture2DArray"
                or "StaticMesh" or "SkeletalMesh" or "DataTable" or "StringTable" or "CurveTable"
                or "LevelSequence" or "AnimSequence")
            ?? nonEmpty.LastOrDefault()
            ?? "(unknown)";

        if (classes.Contains("Texture2D") || classes.Contains("TextureCube"))
        {
            var png = texturePngUncached(file.Path);
            return new UassetConversionResult(true, "Textures", "png", ".png", png, primary);
        }

        if (classes.Contains("Texture2DArray"))
        {
            var arr = packages.First<UTexture2DArray>(file.Path);
            if (arr != null)
            {
                try
                {
                    var png = TextureArrayConverter.ToPng(arr, 0, 0);
                    if (png is { Length: > 8 })
                        return new UassetConversionResult(true, "Textures", "png", ".png", png, "Texture2DArray");
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
        }

        if (classes.Contains("StaticMesh") || classes.Contains("SkeletalMesh"))
        {
            var glb = glbUncached(file.Path);
            return new UassetConversionResult(true, "Models", "glb", ".glb", glb, primary);
        }

        if (classes.Contains("DataTable") || classes.Contains("StringTable") || classes.Contains("CurveTable"))
        {
            var pkg = packages.Load(file.Path);
            var exports = pkg.GetExports().Where(e => e.ExportType is "DataTable" or "StringTable" or "CurveTable").ToArray();
            if (exports.Length == 0)
                exports = pkg.GetExports().ToArray();
            var jsonText = JsonConvert.SerializeObject(exports, Formatting.None, BulkSafeJsonSettings);
            return new UassetConversionResult(true, "Tables", "json", ".json", Encoding.UTF8.GetBytes(jsonText), primary);
        }

        if (classes.Contains("LevelSequence"))
        {
            var seq = readSequenceLocal(file.Path);
            var jsonBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(seq, Container.Json);
            return new UassetConversionResult(true, "Cutscenes", "json", ".seq.json", jsonBytes, primary);
        }

        if (classes.Contains("AnimSequence"))
        {
            if (includeAnimations)
            {
                var data = anims.Convert(file.Path);
                var danm = data.IsFinite() ? data.ToDanm() : throw new AnimException("the clip holds values that are not numbers");
                return new UassetConversionResult(true, "Animations", "danm", ".danm", danm, primary);
            }
            return ConvertAnimSequenceSummary(packages, anims, file.Path);
        }

        var category = CategoryForUassetClass(primary, nonEmpty);
        if (file.Size > MaxFullExportBytes)
        {
            var largeSummary = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {
                sourcePath = file.Path,
                primaryClass = primary,
                classes = nonEmpty,
                sizeBytes = file.Size,
                note = "Oversized package header summary (exceeds 128 MB bulk export threshold).",
            }, Container.Json);
            return new UassetConversionResult(true, category, "json", ".json", largeSummary, primary);
        }

        var loaded = packages.Load(file.Path);
        var allExports = loaded.GetExports().ToArray();
        try
        {
            var json = JsonConvert.SerializeObject(allExports, Formatting.None, BulkSafeJsonSettings);
            return new UassetConversionResult(true, category, "json", ".json", Encoding.UTF8.GetBytes(json), primary);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var exportSummaries = allExports.Take(200)
                .Select((e, i) => new { index = i, name = e.Name, type = e.ExportType })
                .ToArray();
            var fallback = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {
                sourcePath = file.Path,
                primaryClass = primary,
                classes = nonEmpty,
                exports = exportSummaries,
                serializationWarning = ex.Message,
            }, Container.Json);
            return new UassetConversionResult(true, category, "json", ".json", fallback, primary);
        }
    }

    public static UassetConversionResult ConvertUmap(AssetInspector inspector, string canonicalPath)
    {
        var payload = inspector.InspectPackage(canonicalPath, maxChars: 32_000);
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            path = canonicalPath,
            primaryClass = payload.PrimaryClass,
            totalExports = payload.World?.TotalExports ?? payload.Exports.Count,
            classHistogram = payload.World?.ClassHistogram,
            sublevels = payload.World?.Sublevels,
            actors = payload.World?.Actors,
            note = payload.Note,
            jsonPreview = payload.JsonText,
        }, Container.Json);
        return new UassetConversionResult(true, "Worlds", "json", ".json", bytes, "World");
    }

    private static UassetConversionResult ConvertAnimSequenceSummary(Packages packages, AnimSequenceConverter anims, string filePath)
    {
        var pkg = packages.Load(filePath);
        var exports = pkg.GetExports().ToArray();
        var exportSummaries = exports.Take(200)
            .Select((e, i) => new { index = i, name = e.Name, type = e.ExportType })
            .ToArray();

        object? animSummary = null;
        try
        {
            var data = anims.Convert(filePath);
            animSummary = new
            {
                name = data.Name,
                duration = data.Duration,
                frames = data.Frames,
                fps = Math.Round(data.Fps, 2),
                additive = data.Additive,
                boneCount = data.Bones.Count,
                curveCount = data.Curves.Count,
                boneNames = data.Bones.Select(b => b.Name).Take(256).ToArray(),
                curveNames = data.Curves.Select(c => c.Name).Take(256).ToArray(),
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }

        var animExport = exports.FirstOrDefault(e => e.ExportType.Equals("AnimSequence", StringComparison.OrdinalIgnoreCase))
            ?? exports.FirstOrDefault();

        string propsJson = "null";
        if (animExport != null)
        {
            try
            {
                propsJson = JsonConvert.SerializeObject(animExport.Properties, Formatting.None, BulkSafeJsonSettings);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                propsJson = "null";
            }
        }

        var header = System.Text.Json.JsonSerializer.Serialize(new
        {
            sourcePath = filePath,
            primaryClass = "AnimSequence",
            animation = animSummary,
            exports = exportSummaries,
        }, Container.Json);

        // Splice properties JSON into the serialized header object without double-parsing
        var trimmed = header.TrimEnd();
        var combined = trimmed.EndsWith('}')
            ? $"{trimmed[..^1]},\"properties\":{propsJson}}}"
            : header;

        return new UassetConversionResult(true, "Animations", "json", ".anim.json", Encoding.UTF8.GetBytes(combined), "AnimSequence");
    }

    internal static string CategoryForUassetClass(string primary, IReadOnlyList<string> allClasses)
    {
        if (primary is "AnimSequence" or "AnimMontage" or "BlendSpace" or "BlendSpace1D"
            or "AimOffsetBlendSpace" or "Skeleton" or "AnimBlueprintGeneratedClass")
            return "Animations";

        if (primary is "CurveVector" or "CurveFloat" or "CurveLinearColor" or "CurveLinearColorAtlas")
            return "Curves";

        if (primary is "MaterialInstanceConstant" or "Material" or "MaterialFunction" or "MaterialParameterCollection")
            return "Materials";

        if (primary is "AkAudioEvent" or "AkAudioBank" or "AkAuxBus" or "AkInitBank" or "SoundWave" or "SoundCue")
            return "Audio";

        if (primary is "PhysicsAsset" or "PhysicalMaterial" or "SkeletalBodySetup")
            return "Physics";

        if (primary.StartsWith("Niagara", StringComparison.OrdinalIgnoreCase)
            || primary.StartsWith("ParticleSystem", StringComparison.OrdinalIgnoreCase)
            || allClasses.Any(c => c.StartsWith("Niagara", StringComparison.OrdinalIgnoreCase)))
            return "VFX";

        if (primary is "Texture2DArray" or "TextureRenderTarget2D")
            return "Textures";

        if (primary is "Font" or "FontFace")
            return "Fonts";

        if (primary is "BlueprintGeneratedClass" or "WidgetBlueprintGeneratedClass")
            return "Blueprints";

        return "EngineAsset";
    }
}
