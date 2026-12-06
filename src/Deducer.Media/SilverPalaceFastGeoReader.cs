using System.Reflection;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.FastGeoStreaming;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;

namespace Deducer.Media;

public sealed record FastGeoMeshComponentItem(
    int ClusterIndex,
    string ClusterName,
    int ComponentIndex,
    string ComponentName,
    string ActorName,
    FTransform LocalTransform,
    FTransform WorldTransform,
    FVector WorldBoundsOrigin,
    FVector WorldBoundsExtent,
    bool Visible,
    FPackageIndex StaticMesh,
    FPackageIndex[] OverrideMaterials,
    IReadOnlyList<FTransform> InstanceTransforms,
    float[]? CustomPrimitiveData = null);

public sealed record FastGeoReadResult(
    IReadOnlyList<FastGeoMeshComponentItem> Components,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Reads Silver Palace 1.0.63.6 <c>USPFastGeoContainer</c> exports from cooked IoStore <c>.umap</c> packages.
/// Silver Palace shifts the <c>FFastGeoPrimitiveComponent</c> (+12B) and <c>FStaticMeshSceneProxyDesc</c> (+4B)
/// binary layouts relative to standard UE5.4/CBT CUE4Parse offsets, and omits <c>LastInstanceBodyIndex</c> on ISMs.
/// </summary>
public static class SilverPalaceFastGeoReader
{
    private const int PrimitiveDescSkipBytes = 0x116;
    private const int StaticMeshDescSkipBytes = 0x60;
    private const int IsmTailSkipBytes = 16;

    private static readonly VersionContainer SilverPalaceVersions = new(EGame.GAME_SilverPalace);
    private static readonly MethodInfo? DeserializePropsTaggedMethod = typeof(UObject).GetMethod(
        "DeserializePropertiesTagged",
        BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);

    public static FastGeoReadResult Read(IoPackage pkg, GameFile file, int exportIndex)
    {
        var warnings = new List<string>();
        var items = new List<FastGeoMeshComponentItem>();
        if (exportIndex < 0 || exportIndex >= pkg.ExportMap.Length || DeserializePropsTaggedMethod == null)
            return new FastGeoReadResult(items, warnings);

        var em = pkg.ExportMap[exportIndex];
        var expOff = (long)pkg.Summary.TotalHeaderSize + (long)em.CookedSerialOffset;
        var expEnd = expOff + (long)em.CookedSerialSize;
        var raw = file.Read();
        if (expOff < 0 || expEnd > raw.Length)
        {
            warnings.Add($"FastGeo export {exportIndex} range [{expOff}..{expEnd}] exceeds package length {raw.Length}.");
            return new FastGeoReadResult(items, warnings);
        }

        using var byteAr = new FByteArchive(file.Path, raw, SilverPalaceVersions);
        using var assetAr = new FAssetArchive(byteAr, pkg, 0, null);
        assetAr.Position = expOff;

        var uobj = new UObject();
        try
        {
            uobj.Deserialize(assetAr, expEnd);
        }
        catch (Exception ex)
        {
            warnings.Add($"FastGeo UObject header deserialize failed: {ex.Message}");
            return new FastGeoReadResult(items, warnings);
        }

        var assets = ExtractAssets(uobj);
        using var fgAr = new FFastGeoArchive(assetAr, assets);
        if (fgAr.Position + 4 > expEnd)
            return new FastGeoReadResult(items, warnings);

        var clusterCount = fgAr.Read<int>();
        if (clusterCount < 0 || clusterCount > 10_000)
        {
            warnings.Add($"Unexpected FastGeo cluster count {clusterCount}.");
            return new FastGeoReadResult(items, warnings);
        }

        for (var ci = 0; ci < clusterCount; ci++)
        {
            if (fgAr.Position + 12 > expEnd) break;
            try
            {
                var clusterName = fgAr.ReadFString();
                var clusterIndex = fgAr.Read<int>();
                var smCount = fgAr.Read<int>();
                if (smCount < 0 || smCount > 200_000)
                {
                    warnings.Add($"Cluster {clusterName} has invalid StaticMesh count {smCount}.");
                    break;
                }

                for (var si = 0; si < smCount; si++)
                {
                    if (fgAr.Position >= expEnd) break;
                    var comp = ReadStaticMeshBase(fgAr, expEnd, clusterIndex, clusterName, []);
                    items.Add(comp);
                }

                if (fgAr.Position + 4 > expEnd) break;
                var ismCount = fgAr.Read<int>();
                if (ismCount < 0 || ismCount > 200_000)
                {
                    warnings.Add($"Cluster {clusterName} has invalid ISM count {ismCount}.");
                    break;
                }

                for (var ii = 0; ii < ismCount; ii++)
                {
                    if (fgAr.Position >= expEnd) break;
                    var baseComp = ReadStaticMeshBase(fgAr, expEnd, clusterIndex, clusterName, []);
                    if (fgAr.Position + 8 > expEnd) break;
                    var elemSize = fgAr.Read<int>();
                    var instCount = fgAr.Read<int>();
                    if (elemSize <= 0 || elemSize > 4096 || instCount < 0 || fgAr.Position + (long)elemSize * instCount > expEnd)
                    {
                        warnings.Add($"ISM {baseComp.ComponentName} invalid bulk array (elemSize={elemSize}, count={instCount}).");
                        break;
                    }

                    var instances = new FTransform[instCount];
                    for (var k = 0; k < instCount; k++)
                    {
                        var start = fgAr.Position;
                        var inst = new FInstancedStaticMeshInstanceData(fgAr);
                        instances[k] = inst.TransformData;
                        fgAr.Position = start + elemSize;
                    }

                    // Silver Palace 1.0.63.6 ISM tail: RandomSeed (4B), PerInstanceSMCustomData bulk, AdditionalRandomSeeds array, 16B cull/LOD params.
                    if (fgAr.Position + 12 > expEnd) break;
                    _ = fgAr.Read<int>(); // InstancingRandomSeed
                    var custElem = fgAr.Read<int>();
                    var custCount = fgAr.Read<int>();
                    if (custElem < 0 || custCount < 0 || fgAr.Position + (long)custElem * custCount + 4 > expEnd)
                    {
                        warnings.Add($"ISM {baseComp.ComponentName} invalid custom data array.");
                        break;
                    }
                    float[]? instCustomData = null;
                    if (custElem == 4 && custCount > 0 && custCount <= 64)
                    {
                        var vals = new float[Math.Min(custCount, 16)];
                        var pos0 = fgAr.Position;
                        for (var ci2 = 0; ci2 < vals.Length; ci2++)
                            vals[ci2] = fgAr.Read<float>();
                        fgAr.Position = pos0;
                        instCustomData = vals;
                    }
                    fgAr.Position += (long)custElem * custCount;

                    var addSeedCount = fgAr.Read<int>();
                    if (addSeedCount < 0 || fgAr.Position + (long)addSeedCount * 8 + IsmTailSkipBytes > expEnd)
                    {
                        warnings.Add($"ISM {baseComp.ComponentName} invalid additional seeds ({addSeedCount}).");
                        break;
                    }
                    fgAr.Position += (long)addSeedCount * 8 + IsmTailSkipBytes;

                    items.Add(baseComp with
                    {
                        InstanceTransforms = instances,
                        CustomPrimitiveData = instCustomData ?? baseComp.CustomPrimitiveData,
                    });
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"FastGeo cluster {ci} parse stopped early: {ex.Message}");
                break;
            }
        }

        return new FastGeoReadResult(items, warnings);
    }

    private static FastGeoMeshComponentItem ReadStaticMeshBase(
        FFastGeoArchive fgAr,
        long expEnd,
        int clusterIndex,
        string clusterName,
        IReadOnlyList<FTransform> instances)
    {
        var compIdx = fgAr.Read<int>();
        var localT = new FTransform(fgAr);
        var worldT = new FTransform(fgAr);
        _ = new FBoxSphereBounds(fgAr); // LocalBounds
        var worldBounds = new FBoxSphereBounds(fgAr);
        var bVisible = fgAr.ReadBoolean();
        _ = fgAr.ReadBoolean(); // bStaticWhenNotMoveable

        var skipLen = fgAr.Read<int>();
        if (skipLen < 0 || fgAr.Position + (long)skipLen * 4 + 4 > expEnd)
            throw new InvalidDataException($"Invalid FastGeo skip array length {skipLen}");
        fgAr.Position += (long)skipLen * 4 + 4;

        var bodyProps = new List<FPropertyTag>();
        DeserializePropsTaggedMethod!.Invoke(null, [bodyProps, fgAr, false]);
        var bodyCpd = ExtractCustomPrimitiveData(bodyProps);

        if (fgAr.Position + PrimitiveDescSkipBytes > expEnd)
            throw new EndOfStreamException("FastGeo primitive descriptor truncated.");
        fgAr.Position += PrimitiveDescSkipBytes;

        _ = fgAr.ReadFName(); // CustomGameData tag
        var compName = fgAr.ReadFString();
        var actorName = fgAr.ReadFString();

        var omCount = fgAr.Read<int>();
        if (omCount < 0 || omCount > 256)
            throw new InvalidDataException($"Invalid OverrideMaterials count {omCount}");
        var overrides = new FPackageIndex[omCount];
        for (var i = 0; i < omCount; i++)
            overrides[i] = fgAr.ReadFPackageIndex();

        var staticMesh = fgAr.ReadFPackageIndex();
        if (fgAr.Position + StaticMeshDescSkipBytes + 1 > expEnd)
            throw new EndOfStreamException("FastGeo StaticMeshSceneProxyDesc truncated.");
        fgAr.Position += StaticMeshDescSkipBytes;
        _ = fgAr.ReadBoolean(); // bUseDefaultCollision

        return new FastGeoMeshComponentItem(
            clusterIndex,
            clusterName,
            compIdx,
            compName,
            actorName,
            localT,
            worldT,
            worldBounds.Origin,
            worldBounds.BoxExtent,
            bVisible,
            staticMesh,
            overrides,
            instances,
            bodyCpd);
    }

    private static float[]? ExtractCustomPrimitiveData(List<FPropertyTag> props)
    {
        try
        {
            var cpd = props.FirstOrDefault(p => p.Name.Text is "DefaultCustomPrimitiveData" or "CustomPrimitiveData");
            if (cpd?.Tag?.GenericValue is not FScriptStruct { StructType: FStructFallback fb }) return null;
            var arr = fb.Properties.FirstOrDefault(p => p.Name.Text == "Data")?.Tag?.GenericValue as UScriptArray;
            if (arr == null || arr.Properties.Count == 0) return null;
            var list = new List<float>(Math.Min(arr.Properties.Count, 16));
            foreach (var item in arr.Properties.Take(16))
            {
                if (item?.GenericValue is float f && float.IsFinite(f)) list.Add(f);
            }
            return list.Count > 0 ? list.ToArray() : null;
        }
        catch { return null; }
    }

    private static FPackageIndex[] ExtractAssets(UObject uobj)
    {
        var prop = uobj.Properties.FirstOrDefault(p => p.Name.Text == "Assets");
        if (prop?.Tag?.GenericValue is not UScriptArray arr) return [];
        var list = new List<FPackageIndex>(arr.Properties.Count);
        foreach (var item in arr.Properties)
        {
            if (item?.GenericValue is FPackageIndex idx)
                list.Add(idx);
        }
        return list.ToArray();
    }
}
