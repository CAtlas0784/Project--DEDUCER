using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using CUE4Parse.Utils;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.RenderCore;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Shaders;
using CUE4Parse.UE4.Versions;
using Deducer.Core.Archives;

namespace Deducer.Media;

public sealed record ShaderProbeTextureParam(string Name, string Path);

public sealed record ShaderBindingEvidence(
    string SlotType,
    string Register,
    string ResourceName,
    string CorrelatedParameter,
    string AssetOrValue,
    string Confidence); // Verified | Inferred | Unknown

public sealed record ExtractedShaderProbe(
    int ShaderIndex,
    string Frequency,
    string ShaderType,
    string VertexFactory,
    uint ShaderGroupIndex,
    uint UncompressedOffsetInGroup,
    uint GroupUncompressedSize,
    uint GroupCompressedSize,
    string BytecodeFormat,
    int ContainerSizeBytes,
    string? RawBytecodePath,
    string? DisassemblyPath,
    string? AnnotatedHlslPath,
    string? ShaderModel,
    int? DisassemblyLineCount,
    IReadOnlyList<ShaderBindingEvidence> Bindings,
    string Status,
    string? Note = null);

public sealed record MaterialParameterSummary(
    string AssetPath,
    string ClassName,
    string BlendMode,
    string ShadingModel,
    bool TwoSided,
    float OpacityMaskClipValue,
    string MaterialDomain,
    IReadOnlyList<string> ParentChain,
    IReadOnlyList<ShaderProbeTextureParam> Textures,
    IReadOnlyDictionary<string, float> Scalars,
    IReadOnlyDictionary<string, float[]> Vectors,
    IReadOnlyDictionary<string, bool> StaticSwitches);

public sealed record UniformExpressionSummary(
    int NumericParameterCount,
    IReadOnlyList<string> NumericParameters,
    int TextureParameterCount,
    IReadOnlyList<string> TextureParameters,
    int PreshaderCount,
    uint PreshaderBufferSize);

public sealed record ShaderMapProbeReport(
    string TargetAssetPath,
    string ShaderMapOwnerPath,
    MaterialParameterSummary Material,
    string? ShaderPlatform,
    string? ResourceHashHex,
    string? MatchedArchivePath,
    string? MatchedArchiveContainer,
    int TotalShadersInMap,
    UniformExpressionSummary? UniformExpressions,
    IReadOnlyList<ExtractedShaderProbe> ExtractedShaders,
    string Status,
    string? Error = null);

/// <summary>
/// Bounded single-ShaderMap probe: resolves Material -> FMaterialShaderMap -> FIoStoreShaderCodeArchive ->
/// DXBC/DXIL bytecode -> dxc.exe disassembly -> annotated HLSL with symbol correlation.
/// </summary>
public static partial class ShaderMapProbe
{
    private const uint DxbcFourCc = 0x43425844; // 'DXBC'

    private sealed class ParsedShaderMapData
    {
        public string ShaderPlatform { get; init; } = "";
        public FSHAHash? ResourceHash { get; init; }
        public FShader[] Shaders { get; init; } = [];
        public FMeshMaterialShaderMap[] OrderedMeshShaderMaps { get; init; } = [];
        public FMaterialNumericParameterInfo[] NumericParams { get; init; } = [];
        public FMaterialTextureParameterInfo[][] TextureParams { get; init; } = [];
        public int PreshaderCount { get; init; }
        public uint PreshaderBufferSize { get; init; }
    }

    public static ShaderMapProbeReport Probe(
        GameLibrary library,
        string targetMaterialPath,
        string outputDir,
        int maxShadersToExtract = 3)
    {
        Directory.CreateDirectory(outputDir);
        var pkgs = new Packages(library.Provider);

        var parentChain = new List<string>();
        var textures = new List<ShaderProbeTextureParam>();
        var seenTex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scalars = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var vectors = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
        var switches = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        UMaterialInterface? current = pkgs.First<UMaterialInterface>(targetMaterialPath);
        if (current == null)
        {
            return new ShaderMapProbeReport(
                targetMaterialPath, "", EmptyMaterial(targetMaterialPath),
                null, null, null, null, 0, null, [], "FAILED", $"Could not load UMaterialInterface from '{targetMaterialPath}'.");
        }

        string blendMode = "BLEND_Opaque", shadingModel = "MSM_DefaultLit", materialDomain = "MD_Surface";
        bool twoSided = false;
        float clipValue = 0.3333f;
        UMaterialInterface? shaderMapOwner = null;
        ParsedShaderMapData? parsedMap = null;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (current != null)
        {
            var curPath = current.GetPathName();
            if (!visited.Add(curPath)) break;
            parentChain.Add(curPath);

            if (parsedMap == null)
            {
                if (current.LoadedMaterialResources is { Count: > 0 } resList)
                {
                    var found = resList.FirstOrDefault(r => r.LoadedShaderMap?.ResourceHash != null)
                        ?? resList.FirstOrDefault(r => r.LoadedShaderMap != null);
                    if (found?.LoadedShaderMap != null)
                    {
                        parsedMap = FromCSharpShaderMap(found.LoadedShaderMap);
                        shaderMapOwner = current;
                    }
                }

                // Silver Palace UE5.4 fallback: CUE4Parse's FRHIUniformBufferLayoutInitializer throws Invalid bool (16)
                // inside FUniformExpressionSet, leaving LoadedMaterialResources empty. Read inline ShaderMap directly.
                if (parsedMap == null && (current is UMaterial || current is UMaterialInstance { bHasStaticPermutationResource: true }))
                {
                    var vfsPath = ToVfsPackagePath(curPath);
                    if (vfsPath != null && library.Files.TryGetValue(vfsPath, out var entry))
                    {
                        parsedMap = ReadSilverPalaceInlineShaderMap(library, entry);
                        if (parsedMap != null) shaderMapOwner = current;
                    }
                }
            }

            if (current is UMaterialInstance mi)
            {
                if (mi is UMaterialInstanceConstant mic)
                {
                    foreach (var tp in mic.TextureParameterValues ?? [])
                    {
                        var val = Packages.ObjectPath(tp.ParameterValue);
                        if (!string.IsNullOrEmpty(tp.Name) && !string.IsNullOrEmpty(val) && seenTex.Add(tp.Name))
                            textures.Add(new ShaderProbeTextureParam(tp.Name, val));
                    }
                    foreach (var sp in mic.ScalarParameterValues ?? [])
                    {
                        if (!string.IsNullOrEmpty(sp.Name)) scalars.TryAdd(sp.Name, sp.ParameterValue);
                    }
                    foreach (var vp in mic.VectorParameterValues ?? [])
                    {
                        if (!string.IsNullOrEmpty(vp.Name) && vp.ParameterValue is { } c)
                            vectors.TryAdd(vp.Name, [c.R, c.G, c.B, c.A]);
                    }
                }
                if (mi.StaticParameters != null)
                {
                    foreach (var sw in mi.StaticParameters.StaticSwitchParameters)
                    {
                        var name = sw.ParameterInfo?.Name.Text ?? "";
                        if (!string.IsNullOrEmpty(name)) switches.TryAdd(name, sw.Value);
                    }
                }
                if (mi.BasePropertyOverrides != null)
                {
                    if (mi.BasePropertyOverrides.bOverride_BlendMode) blendMode = mi.BasePropertyOverrides.BlendMode.ToString();
                    if (mi.BasePropertyOverrides.bOverride_TwoSided) twoSided = mi.BasePropertyOverrides.TwoSided;
                    if (mi.BasePropertyOverrides.bOverride_OpacityMaskClipValue) clipValue = mi.BasePropertyOverrides.OpacityMaskClipValue;
                }
                current = mi.Parent is { IsNull: false } pIdx && pIdx.TryLoad(out var loadedParent) && loadedParent is UMaterialInterface nextMat
                    ? nextMat
                    : null;
            }
            else if (current is UMaterial mat)
            {
                blendMode = mat.BlendMode.ToString();
                shadingModel = mat.ShadingModel.ToString();
                materialDomain = mat.MaterialDomain.ToString();
                twoSided = mat.TwoSided;
                clipValue = mat.OpacityMaskClipValue;
                for (var ti = 0; ti < mat.ReferencedTextures.Count; ti++)
                {
                    var tp = Packages.ObjectPath(mat.ReferencedTextures[ti]);
                    if (!string.IsNullOrEmpty(tp) && seenTex.Add($"BaseRefTexture_{ti}"))
                        textures.Add(new ShaderProbeTextureParam($"BaseRefTexture_{ti}", tp));
                }
                current = null;
            }
            else
            {
                current = null;
            }
        }

        var matSummary = new MaterialParameterSummary(
            targetMaterialPath,
            shaderMapOwner?.ExportType ?? "UMaterialInterface",
            blendMode,
            shadingModel,
            twoSided,
            clipValue,
            materialDomain,
            parentChain,
            textures,
            scalars,
            vectors,
            switches);

        if (parsedMap == null)
        {
            return new ShaderMapProbeReport(
                targetMaterialPath, shaderMapOwner?.GetPathName() ?? "", matSummary,
                null, null, null, null, 0, null, [], "NO_SHADERMAP",
                "No LoadedShaderMap found in Material or parent chain.");
        }

        var uesSummary = BuildUniformSummary(parsedMap);
        var resourceHash = parsedMap.ResourceHash;
        var resourceHashHex = resourceHash is { } rh ? Convert.ToHexString(rh.Hash[..]) : null;
        var platform = parsedMap.ShaderPlatform;

        if (resourceHash == null)
        {
            return new ShaderMapProbeReport(
                targetMaterialPath, shaderMapOwner?.GetPathName() ?? "", matSummary,
                platform, null, null, null, 0, uesSummary, [], "NO_RESOURCE_HASH",
                "FMaterialShaderMap.ResourceHash is null.");
        }

        var shaderFiles = library.Sorted
            .Where(f => f.Ext == "ushaderbytecode")
            .OrderByDescending(f => f.Path.Contains("SM6", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => f.Path.Contains("Chunk1", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        string? matchedArchivePath = null;
        string? matchedContainer = null;
        FIoStoreShaderCodeArchive? matchedIoArchive = null;
        int matchedMapIndex = -1;

        foreach (var sf in shaderFiles)
        {
            var bytes = sf.Latest.Read();
            using var reader = new FByteArchive(sf.Path, bytes, library.Provider.Versions);
            var archive = new FShaderCodeArchive(reader);
            if (archive.SerializedShaders is FIoStoreShaderCodeArchive io)
            {
                for (var i = 0; i < io.ShaderMapHashes.Length; i++)
                {
                    if (io.ShaderMapHashes[i].Equals(resourceHash.Value))
                    {
                        matchedIoArchive = io;
                        matchedMapIndex = i;
                        matchedArchivePath = sf.Path;
                        matchedContainer = $"{sf.Latest.Info.Package}/{sf.Latest.Info.Archive}";
                        break;
                    }
                }
            }
            if (matchedIoArchive != null) break;
        }

        if (matchedIoArchive == null || matchedMapIndex < 0)
        {
            return new ShaderMapProbeReport(
                targetMaterialPath, shaderMapOwner?.GetPathName() ?? "", matSummary,
                platform, resourceHashHex, null, null, 0, uesSummary, [], "HASH_NOT_IN_ARCHIVE",
                $"ResourceHash {resourceHashHex} not found in {shaderFiles.Length} mounted .ushaderbytecode archives.");
        }

        var mapEntry = matchedIoArchive.ShaderMapEntries[matchedMapIndex];
        var totalShaders = (int)mapEntry.NumShaders;

        var shaderMetaByResIndex = new Dictionary<int, (string Type, string VF)>();
        foreach (var sh in parsedMap.Shaders)
            shaderMetaByResIndex.TryAdd(sh.ResourceIndex, (sh.Type.ToString(), sh.VFType.ToString()));
        foreach (var msm in parsedMap.OrderedMeshShaderMaps)
        {
            var vfName = msm.VertexFactoryTypeName.ToString();
            foreach (var sh in msm.Shaders)
                shaderMetaByResIndex.TryAdd(sh.ResourceIndex, (sh.Type.ToString(), vfName));
        }

        var candidates = new List<(int LocalIdx, uint ShaderIdx, FIoStoreShaderCodeEntry Entry)>();
        for (var i = 0; i < mapEntry.NumShaders; i++)
        {
            var shaderIdx = matchedIoArchive.ShaderIndices[mapEntry.ShaderIndicesOffset + i];
            var entry = matchedIoArchive.ShaderEntries[shaderIdx];
            candidates.Add((i, shaderIdx, entry));
        }
        var selected = candidates
            .OrderByDescending(c => c.Entry.Frequency == EShaderFrequency.SF_Pixel)
            .ThenByDescending(c => c.Entry.Frequency == EShaderFrequency.SF_Vertex)
            .ThenBy(c => c.LocalIdx)
            .Take(Math.Max(1, maxShadersToExtract))
            .ToArray();

        var ioReaders = library.Provider.MountedVfs.OfType<IoStoreReader>().ToArray();
        var dxcPath = FindWindowsKitTool("dxc.exe");
        var fxcPath = FindWindowsKitTool("fxc.exe");
        var extracted = new List<ExtractedShaderProbe>();

        foreach (var cand in selected)
        {
            var entry = cand.Entry;
            var groupIdx = entry.ShaderGroupIndex;
            var groupEntry = matchedIoArchive.ShaderGroupEntries[groupIdx];
            var chunkId = matchedIoArchive.ShaderGroupIoHashes[groupIdx];

            var reader = ioReaders.FirstOrDefault(r => r.DoesChunkExist(chunkId));
            if (reader == null)
            {
                extracted.Add(new ExtractedShaderProbe(
                    (int)cand.ShaderIdx, entry.Frequency.ToString(), "Unknown", "Unknown",
                    groupIdx, entry.UncompressedOffsetInGroup, groupEntry.UncompressedSize, groupEntry.CompressedSize,
                    "Unknown", 0, null, null, null, null, null, [], "CHUNK_NOT_FOUND",
                    $"IoChunkId {chunkId} not found in mounted IoStoreReaders."));
                continue;
            }

            byte[] groupBytes = reader.Read(chunkId);
            if (groupBytes.Length < groupEntry.UncompressedSize)
            {
                try
                {
                    var decompressed = new byte[groupEntry.UncompressedSize];
                    CUE4Parse.Compression.Compression.Decompress(
                        groupBytes, 0, groupBytes.Length,
                        decompressed, 0, (int)groupEntry.UncompressedSize,
                        CUE4Parse.Compression.CompressionMethod.Oodle);
                    groupBytes = decompressed;
                }
                catch
                {
                }
            }

            var offset = (int)entry.UncompressedOffsetInGroup;
            if (offset < 0 || offset >= groupBytes.Length)
            {
                extracted.Add(new ExtractedShaderProbe(
                    (int)cand.ShaderIdx, entry.Frequency.ToString(), "Unknown", "Unknown",
                    groupIdx, entry.UncompressedOffsetInGroup, groupEntry.UncompressedSize, groupEntry.CompressedSize,
                    "Unknown", 0, null, null, null, null, null, [], "OFFSET_OUT_OF_RANGE",
                    $"Offset {offset} exceeds group payload length {groupBytes.Length}."));
                continue;
            }

            var dxbcStart = FindDxbcSignature(groupBytes, offset, groupBytes.Length - offset);
            if (dxbcStart < 0)
            {
                extracted.Add(new ExtractedShaderProbe(
                    (int)cand.ShaderIdx, entry.Frequency.ToString(), "Unknown", "Unknown",
                    groupIdx, entry.UncompressedOffsetInGroup, groupEntry.UncompressedSize, groupEntry.CompressedSize,
                    "Non-DXBC", 0, null, null, null, null, null, [], "NO_DXBC_SIGNATURE",
                    $"No DXBC container signature found near offset {offset}."));
                continue;
            }

            var containerSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(groupBytes.AsSpan(dxbcStart + 24, 4));
            if (containerSize <= 32 || dxbcStart + containerSize > groupBytes.Length)
            {
                extracted.Add(new ExtractedShaderProbe(
                    (int)cand.ShaderIdx, entry.Frequency.ToString(), "Unknown", "Unknown",
                    groupIdx, entry.UncompressedOffsetInGroup, groupEntry.UncompressedSize, groupEntry.CompressedSize,
                    "Invalid-DXBC", containerSize, null, null, null, null, null, [], "INVALID_CONTAINER_SIZE",
                    $"Declared DXBC size {containerSize} exceeds group bounds."));
                continue;
            }

            var containerBytes = groupBytes.AsSpan(dxbcStart, containerSize).ToArray();
            var format = DetectDxbcInnerFormat(containerBytes);
            var ext = format == "DXIL" ? "dxil" : "dxbc";
            var baseName = $"shader_{cand.ShaderIdx}_{entry.Frequency}";
            var rawPath = Path.Combine(outputDir, $"{baseName}.{ext}");
            File.WriteAllBytes(rawPath, containerBytes);

            string? disasmPath = null;
            string? disasmText = null;
            string? shaderModel = null;
            int? disasmLines = null;

            var tool = format == "DXIL" ? dxcPath : (fxcPath ?? dxcPath);
            if (tool != null)
            {
                var arg = format == "DXIL" ? $"-dumpbin \"{rawPath}\"" : $"/dumpbin \"{rawPath}\"";
                var (exitCode, stdout, stderr) = RunExternalTool(tool, arg, 15000);
                if (exitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
                {
                    disasmText = stdout;
                    disasmPath = Path.Combine(outputDir, $"{baseName}.ll");
                    File.WriteAllText(disasmPath, stdout);
                    disasmLines = stdout.Split('\n').Length;
                    shaderModel = ParseShaderModel(stdout);
                }
                else
                {
                    disasmText = $"Tool {Path.GetFileName(tool)} exited {exitCode}: {stderr}";
                }
            }

            var bindings = disasmText != null
                ? CorrelateBindings(disasmText, parsedMap, matSummary)
                : [];

            var hlslPath = Path.Combine(outputDir, $"{baseName}.annotated.hlsl");
            var hlslText = BuildAnnotatedHlsl(targetMaterialPath, baseName, entry.Frequency.ToString(), format, shaderModel, matSummary, uesSummary, bindings);
            File.WriteAllText(hlslPath, hlslText);

            var meta = shaderMetaByResIndex.TryGetValue(cand.LocalIdx, out var m) ? m : ("FMaterialShader", "FVertexFactory");
            extracted.Add(new ExtractedShaderProbe(
                (int)cand.ShaderIdx,
                entry.Frequency.ToString(),
                meta.Item1,
                meta.Item2,
                groupIdx,
                entry.UncompressedOffsetInGroup,
                groupEntry.UncompressedSize,
                groupEntry.CompressedSize,
                format,
                containerSize,
                rawPath,
                disasmPath,
                hlslPath,
                shaderModel,
                disasmLines,
                bindings,
                disasmPath != null ? "DECOMPILED_IR" : "EXTRACTED_RAW"));
        }

        var overallStatus = extracted.Any(e => e.Status == "DECOMPILED_IR") ? "PASS" : "PARTIAL";
        return new ShaderMapProbeReport(
            targetMaterialPath,
            shaderMapOwner?.GetPathName() ?? "",
            matSummary,
            platform,
            resourceHashHex,
            matchedArchivePath,
            matchedContainer,
            totalShaders,
            uesSummary,
            extracted,
            overallStatus);
    }

    private static string? ToVfsPackagePath(string objectPath)
    {
        var dot = objectPath.IndexOf('.');
        var pkgPath = dot >= 0 ? objectPath[..dot] : objectPath;
        if (pkgPath.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase))
            return "SilverPalace/Content/" + pkgPath[6..] + ".uasset";
        if (pkgPath.StartsWith("/Engine/", StringComparison.OrdinalIgnoreCase))
            return "Engine/Content/" + pkgPath[8..] + ".uasset";
        return null;
    }

    private static ParsedShaderMapData? FromCSharpShaderMap(FMaterialShaderMap sm)
    {
        var mc = sm.Content as FMaterialShaderMapContent;
        var ues = mc?.MaterialCompilationOutput?.UniformExpressionSet;
        return new ParsedShaderMapData
        {
            ShaderPlatform = sm.ShaderPlatform.ToString(),
            ResourceHash = sm.ResourceHash,
            Shaders = mc?.Shaders ?? [],
            OrderedMeshShaderMaps = mc?.OrderedMeshShaderMaps ?? [],
            NumericParams = ues?.UniformNumericParameters ?? [],
            TextureParams = ues?.UniformTextureParameters ?? [],
            PreshaderCount = ues?.UniformPreshaders.Length ?? 0,
            PreshaderBufferSize = ues?.UniformPreshaderBufferSize ?? 0
        };
    }

    private static ParsedShaderMapData? ReadSilverPalaceInlineShaderMap(GameLibrary library, GameFileEntry entry)
    {
        if (library.Provider.LoadPackage(entry.Path) is not IoPackage pkg || pkg.ExportMap.Length == 0)
            return null;

        var raw = entry.Latest.Read();
        var em = pkg.ExportMap[0];
        var expOff = (long)pkg.Summary.TotalHeaderSize + (long)em.CookedSerialOffset;
        var expEnd = expOff + (long)em.CookedSerialSize;
        if (expOff < 0 || expEnd > raw.Length) return null;

        using var byteAr = new FByteArchive(entry.Path, raw, library.Provider.Versions);
        using var assetAr = new FAssetArchive(byteAr, pkg, 0, null);
        assetAr.Position = expOff;

        var baseMat = new UMaterialInterface();
        baseMat.Deserialize(assetAr, expEnd);
        if (assetAr.Position + 4 > expEnd) return null;

        // If MaterialInstance, skip MaterialInstanceCachedData if present
        var objType = pkg.ResolveObjectIndex(em.ClassIndex)?.Name.Text ?? "";
        if (objType.Contains("MaterialInstance", StringComparison.OrdinalIgnoreCase))
        {
            var bSavedCachedData = FUE5MainStreamObjectVersion.Get(assetAr) >= FUE5MainStreamObjectVersion.Type.MaterialSavedCachedData && assetAr.ReadBoolean();
            if (bSavedCachedData)
                _ = new FStructFallback(assetAr, "MaterialInstanceCachedData");
        }

        if (assetAr.Position + 4 > expEnd) return null;
        var numResources = assetAr.Read<int>();
        if (numResources <= 0 || numResources > 16) return null;

        var proxyAr = new FMaterialResourceProxyReader(assetAr);
        ParsedShaderMapData? best = null;

        for (var i = 0; i < numResources; i++)
        {
            var bCooked = proxyAr.ReadBoolean();
            if (!bCooked) continue;
            var bValid = proxyAr.ReadBoolean();
            if (!bValid) continue;

            _ = new FMaterialShaderMapId(proxyAr);
            var ptrTable = new FShaderMapPointerTable();
            var frozen = new FMemoryImageResult();
            frozen.LoadFromArchive(proxyAr, ptrTable);

            var bShareCode = proxyAr.ReadBoolean();
            var platform = proxyAr.bUseNewFormat
                ? "SP_" + proxyAr.ReadFString()
                : proxyAr.Read<EShaderPlatform>().ToString();

            FSHAHash? resourceHash = null;
            if (bShareCode)
                resourceHash = new FSHAHash(proxyAr);
            else
                _ = new FShaderMapResourceCode(proxyAr);

            var parsed = ParseSilverPalaceFrozenContent(frozen, ptrTable, platform, resourceHash, library.Provider.Versions);
            if (best == null || platform.Contains("SM6", StringComparison.OrdinalIgnoreCase))
                best = parsed;
        }

        return best;
    }

    private static ParsedShaderMapData ParseSilverPalaceFrozenContent(
        FMemoryImageResult frozen,
        FShaderMapPointerTable ptrTable,
        string platform,
        FSHAHash? resourceHash,
        VersionContainer versions)
    {
        var content = new FShaderMapContent();
        var meshMaps = Array.Empty<FMeshMaterialShaderMap>();
        var numParams = Array.Empty<FMaterialNumericParameterInfo>();
        var texParams = Array.Empty<FMaterialTextureParameterInfo[]>();
        int preshaderCount = 0;
        uint preshaderBufSize = 0;

        try
        {
            var getNames = typeof(FMemoryImageResult).GetMethod("GetNames", BindingFlags.Instance | BindingFlags.NonPublic);
            var namesDict = getNames?.Invoke(frozen, null) as Dictionary<int, (FName, bool)> ?? new();
            using var memAr = new FMemoryImageArchive(new FByteArchive("FShaderMapContent", frozen.FrozenObject, versions))
            {
                Names = namesDict,
                PointerTable = ptrTable
            };
            content.Deserialize(memAr);
            meshMaps = memAr.ReadArrayOfPtrs(() =>
            {
                var msm = new FMeshMaterialShaderMap();
                msm.Deserialize(memAr);
                return msm;
            });

            // Read FMaterialCompilationOutput -> FUniformExpressionSet up to DefaultValues (before FRHIUniformBufferLayoutInitializer)
            var preshaders = memAr.ReadArray(memAr.ReadMaterialUniformPreshaderHeader);
            preshaderCount = preshaders.Length;
            _ = memAr.ReadArray<FMaterialUniformPreshaderField>();
            numParams = memAr.ReadArray(() => new FMaterialNumericParameterInfo(memAr));

            texParams = new FMaterialTextureParameterInfo[7][];
            memAr.ReadArray(texParams, () => memAr.ReadArray(() => new FMaterialTextureParameterInfo(memAr)));
            _ = memAr.ReadArray(() => new FMaterialExternalTextureParameterInfo(memAr));
            preshaderBufSize = memAr.Read<uint>();
            memAr.Position = memAr.Position.Align(8);
            _ = new FMaterialPreshaderData(memAr);
            var defaultValues = memAr.ReadArray<byte>();

            using var dv = new FByteArchive("DefaultValues", defaultValues, versions);
            foreach (var p in numParams)
            {
                if (p.DefaultValueOffset >= defaultValues.Length) continue;
                dv.Seek(p.DefaultValueOffset, SeekOrigin.Begin);
                p.Value = p.ParameterType switch
                {
                    EMaterialParameterType.Scalar => dv.Read<float>(),
                    EMaterialParameterType.Vector => dv.Read<FLinearColor>(),
                    EMaterialParameterType.DoubleVector => new FVector4(dv),
                    EMaterialParameterType.StaticSwitch => dv.ReadFlag(),
                    _ => null
                };
            }
        }
        catch
        {
            // Keep whatever was already parsed (Shaders, MeshMaps, Numeric/TextureParams, ResourceHash)
        }

        return new ParsedShaderMapData
        {
            ShaderPlatform = platform,
            ResourceHash = resourceHash,
            Shaders = content.Shaders,
            OrderedMeshShaderMaps = meshMaps,
            NumericParams = numParams,
            TextureParams = texParams,
            PreshaderCount = preshaderCount,
            PreshaderBufferSize = preshaderBufSize
        };
    }

    private static MaterialParameterSummary EmptyMaterial(string path) =>
        new(path, "", "", "", false, 0.3333f, "", [], [], new Dictionary<string, float>(), new Dictionary<string, float[]>(), new Dictionary<string, bool>());

    private static UniformExpressionSummary BuildUniformSummary(ParsedShaderMapData map)
    {
        var numList = new List<string>();
        foreach (var np in map.NumericParams)
            numList.Add($"{np.ParameterType}:{np.ParameterInfo?.Name.Text ?? "?"}={np.Value}");

        var texList = new List<string>();
        for (var typeIdx = 0; typeIdx < map.TextureParams.Length; typeIdx++)
        {
            var arr = map.TextureParams[typeIdx];
            if (arr == null) continue;
            foreach (var tp in arr)
                texList.Add($"[t{tp.TextureIndex}|type{typeIdx}] {tp.ParameterInfo?.Name.Text ?? "?"} ({tp.SamplerSource})");
        }

        return new UniformExpressionSummary(
            map.NumericParams.Length,
            numList,
            texList.Count,
            texList,
            map.PreshaderCount,
            map.PreshaderBufferSize);
    }

    private static int FindDxbcSignature(byte[] data, int start, int maxSearchLen)
    {
        var limit = Math.Min(data.Length - 32, start + Math.Min(maxSearchLen, 512));
        for (var i = Math.Max(0, start); i <= limit; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i, 4)) == DxbcFourCc)
                return i;
        }
        return -1;
    }

    private static string DetectDxbcInnerFormat(byte[] container)
    {
        if (container.Length < 32) return "Unknown";
        var chunkCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(container.AsSpan(28, 4));
        if (chunkCount <= 0 || chunkCount > 64 || 32 + chunkCount * 4 > container.Length) return "DXBC";
        for (var i = 0; i < chunkCount; i++)
        {
            var chunkOff = (int)BinaryPrimitives.ReadUInt32LittleEndian(container.AsSpan(32 + i * 4, 4));
            if (chunkOff >= 0 && chunkOff + 4 <= container.Length)
            {
                var fourCc = Encoding.ASCII.GetString(container, chunkOff, 4);
                if (fourCc == "DXIL") return "DXIL";
                if (fourCc is "SHDR" or "SHEX") return "DXBC-SM5";
            }
        }
        return "DXBC";
    }

    private static string? FindWindowsKitTool(string exeName)
    {
        var kitsRoot = @"C:\Program Files (x86)\Windows Kits\10\bin";
        if (!Directory.Exists(kitsRoot)) return null;
        return Directory.EnumerateFiles(kitsRoot, exeName, SearchOption.AllDirectories)
            .Where(p => p.Contains(@"\x64\", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static (int ExitCode, string Stdout, string Stderr) RunExternalTool(string exePath, string arguments, int timeoutMs)
    {
        using var proc = new Process();
        proc.StartInfo = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        proc.Start();
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return (-1, "", "Timeout");
        }
        return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    private static string? ParseShaderModel(string disasm)
    {
        var m = DxShaderModelRegex().Match(disasm);
        if (m.Success) return $"{m.Groups[1].Value}_{m.Groups[2].Value}_{m.Groups[3].Value}";
        var m2 = ShaderModelRegex().Match(disasm);
        if (m2.Success) return m2.Value;
        if (disasm.Contains("; Pixel Shader", StringComparison.OrdinalIgnoreCase)) return "ps_6_x";
        if (disasm.Contains("; Vertex Shader", StringComparison.OrdinalIgnoreCase)) return "vs_6_x";
        return null;
    }

    private static List<ShaderBindingEvidence> CorrelateBindings(string disasm, ParsedShaderMapData map, MaterialParameterSummary mat)
    {
        var list = new List<ShaderBindingEvidence>();

        var texLookup = new Dictionary<int, string>();
        var orderedTexParams = new List<(int TexIdx, string ParamName)>();
        foreach (var arr in map.TextureParams)
        {
            if (arr == null) continue;
            foreach (var tp in arr)
            {
                var pName = tp.ParameterInfo?.Name.Text;
                if (!string.IsNullOrEmpty(pName) && !pName.Equals("None", StringComparison.OrdinalIgnoreCase))
                {
                    texLookup.TryAdd(tp.TextureIndex, pName);
                    orderedTexParams.Add((tp.TextureIndex, pName));
                }
            }
        }

        // Also detect named LLVM IR struct types (%Material, %hostlayout.View, %MaterialCollection0, etc.)
        var irTypes = new List<string>();
        foreach (Match tm in IrStructTypeRegex().Matches(disasm))
            irTypes.Add(tm.Groups[1].Value);

        int texSlotOrdinal = 0;
        int cbSlotOrdinal = 0;
        foreach (Match m in ResourceCommentRegex().Matches(disasm))
        {
            var rawName = m.Groups[1].Value.Trim();
            var kind = m.Groups[2].Value.Trim();
            var id = m.Groups[3].Value.Trim();
            var reg = m.Groups[4].Value.Trim();
            var resName = string.IsNullOrEmpty(rawName) ? id : rawName;

            var corrParam = "(engine/pass binding)";
            var assetVal = "";
            var confidence = "Inferred";

            if (kind.Equals("texture", StringComparison.OrdinalIgnoreCase))
            {
                if (texSlotOrdinal < orderedTexParams.Count)
                {
                    var (_, pName) = orderedTexParams[texSlotOrdinal];
                    corrParam = $"{pName} (UniformTex[{orderedTexParams[texSlotOrdinal].TexIdx}])";
                    var hit = mat.Textures.FirstOrDefault(t => t.Name.Equals(pName, StringComparison.OrdinalIgnoreCase));
                    assetVal = hit?.Path ?? "(default in base material)";
                    confidence = hit != null ? "Verified" : "Inferred";
                }
                else
                {
                    corrParam = $"Texture slot {reg}";
                    confidence = "Unknown";
                }
                texSlotOrdinal++;
            }
            else if (kind.Equals("cbuffer", StringComparison.OrdinalIgnoreCase))
            {
                var matchedType = cbSlotOrdinal < irTypes.Count ? irTypes[cbSlotOrdinal] : null;
                if (matchedType != null && matchedType.Contains("Material", StringComparison.OrdinalIgnoreCase) && !matchedType.Contains("Collection", StringComparison.OrdinalIgnoreCase))
                {
                    resName = $"%{matchedType}";
                    corrParam = $"MaterialUniformBuffer (Numeric={map.NumericParams.Length}, Preshaders={map.PreshaderCount})";
                    assetVal = $"{mat.Scalars.Count} scalars, {mat.Vectors.Count} vectors";
                    confidence = "Verified";
                }
                else if (matchedType != null)
                {
                    resName = $"%{matchedType}";
                    corrParam = $"UE5.4 Engine UniformBuffer ({matchedType})";
                    confidence = "Verified";
                }
                cbSlotOrdinal++;
            }
            else if (kind.Equals("sampler", StringComparison.OrdinalIgnoreCase))
            {
                corrParam = "UE5.4 Material/Shared SamplerState";
                confidence = "Verified";
            }

            list.Add(new ShaderBindingEvidence(kind, reg, resName, corrParam, assetVal, confidence));
        }

        return list;
    }

    private static string BuildAnnotatedHlsl(
        string targetMaterial,
        string baseName,
        string frequency,
        string format,
        string? shaderModel,
        MaterialParameterSummary mat,
        UniformExpressionSummary? ues,
        IReadOnlyList<ShaderBindingEvidence> bindings)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// =============================================================================");
        sb.AppendLine("// DEDUCER Phase 1 Annotated Shader Semantic Reconstruction");
        sb.AppendLine($"// Target Material : {targetMaterial}");
        sb.AppendLine($"// Shader Entry    : {baseName} ({frequency}, {format}, {shaderModel ?? "unknown"})");
        sb.AppendLine($"// Blend/Shading   : {mat.BlendMode} / {mat.ShadingModel} / TwoSided={mat.TwoSided}");
        sb.AppendLine($"// Parent Chain    : {string.Join(" -> ", mat.ParentChain)}");
        sb.AppendLine("// =============================================================================");
        sb.AppendLine();
        sb.AppendLine("// --- Correlated DXIL Resource Bindings ---");
        foreach (var b in bindings)
        {
            sb.AppendLine($"// [{b.Confidence}] {b.SlotType,-10} {b.Register,-12} {b.ResourceName,-32} => {b.CorrelatedParameter} {b.AssetOrValue}");
        }
        sb.AppendLine();
        if (ues != null)
        {
            sb.AppendLine($"// --- UniformExpressionSet (Numeric={ues.NumericParameterCount}, Textures={ues.TextureParameterCount}, Preshaders={ues.PreshaderCount}) ---");
            foreach (var np in ues.NumericParameters.Take(40))
                sb.AppendLine($"//   {np}");
            foreach (var tp in ues.TextureParameters.Take(40))
                sb.AppendLine($"//   {tp}");
        }
        sb.AppendLine();
        sb.AppendLine("// --- Material Instance Overrides ---");
        foreach (var t in mat.Textures)
            sb.AppendLine($"//   Texture2D {t.Name} = \"{t.Path}\";");
        foreach (var (k, v) in mat.Scalars)
            sb.AppendLine($"//   float     {k} = {v:0.####};");
        foreach (var (k, v) in mat.Vectors)
            sb.AppendLine($"//   float4    {k} = float4({v[0]:0.####}, {v[1]:0.####}, {v[2]:0.####}, {v[3]:0.####});");
        return sb.ToString();
    }

    [GeneratedRegex(@"!dx\.shaderModel\s*=\s*!\{!""(\w+)"",\s*i32\s+(\d+),\s*i32\s+(\d+)\}", RegexOptions.IgnoreCase)]
    private static partial Regex DxShaderModelRegex();

    [GeneratedRegex(@"(?:ps|vs|cs|gs|hs|ds)_\d+_\d+", RegexOptions.IgnoreCase)]
    private static partial Regex ShaderModelRegex();

    [GeneratedRegex(@"^;\s*(.*?)\s+(cbuffer|texture|sampler|UAV)\s+\S+\s+\S+\s+(\S+)\s+(\S+)\s+\d+", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex ResourceCommentRegex();

    [GeneratedRegex(@"^%([a-zA-Z0-9_.]+)\s*=\s*type\s*\{", RegexOptions.Multiline)]
    private static partial Regex IrStructTypeRegex();
}
