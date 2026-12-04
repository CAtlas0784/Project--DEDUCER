using System.Numerics;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.PhysicsEngine;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

public sealed record PhysicsShape3D(
    string Kind, // sphere | box | capsule | convex
    string? Name,
    float[] Center, // Three.js local bone space (meters)
    float[] Rotation, // Three.js quaternion [x,y,z,w]
    float[] Dimensions, // sphere: [radius], box: [x,y,z], capsule: [radius, length], convex: [sizeX,sizeY,sizeZ]
    string? CollisionEnabled);

public sealed record PhysicsBody3D(
    string BoneName,
    int BoneIndex,
    float[] BoneWorldPos,
    float[] BoneWorldQuat,
    string? PhysMaterial,
    string? CollisionTraceFlag,
    IReadOnlyList<PhysicsShape3D> Shapes);

public sealed record PhysicsConstraintSummary(
    string JointName,
    string Bone1,
    string Bone2);

public sealed record PhysicsPreviewData(
    string AssetPath,
    string AssetName,
    string? SkeletonFilePath,
    IReadOnlyList<AnimCompatibleModel> CompatibleModels,
    int TotalShapes,
    IReadOnlyList<PhysicsBody3D> Bodies,
    IReadOnlyList<PhysicsConstraintSummary> Constraints);

/// <summary>Extracts 3D collision primitives (Sphere, Box, Capsule, Convex bounds) and constraints from UPhysicsAsset.</summary>
public sealed class PhysicsSceneReader(Packages packages, AnimSceneReader animReader)
{
    public PhysicsPreviewData Read(string path)
    {
        var filePath = packages.FilePath(path)
            ?? throw new FileNotFoundException($"not in the opened archives: {path}");
        var exports = packages.Load(filePath).GetExports().ToArray();
        var phys = exports.OfType<UPhysicsAsset>().FirstOrDefault()
            ?? throw new InvalidDataException($"No PhysicsAsset export found in {filePath}");

        string? skeletonPath = null;
        if (phys.Properties.FirstOrDefault(p => p.Name.Text is "PreviewSkeletalMesh" or "DefaultSkeletalMesh")?.Tag?.GenericValue is FPackageIndex meshIdx &&
            packages.FilePath(meshIdx) is { } meshFile)
        {
            skeletonPath = packages.FilePath(packages.First<USkeletalMesh>(meshFile)?.Skeleton);
        }

        // Heuristic fallback: matching skeleton sibling file (prefer exact baseName + "_Skeleton")
        if (skeletonPath == null)
        {
            var baseName = Path.GetFileNameWithoutExtension(filePath).Replace("_PhysicsAsset", "", StringComparison.OrdinalIgnoreCase);
            var dir = Path.GetDirectoryName(filePath)?.Replace('\\', '/') ?? "";
            var skelsInDir = packages.Provider.Files.Values
                .Where(f => f.Extension == "uasset" &&
                            f.Path.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase) &&
                            f.NameWithoutExtension.EndsWith("_Skeleton", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var skelCandidate = skelsInDir.FirstOrDefault(f => f.NameWithoutExtension.Equals(baseName + "_Skeleton", StringComparison.OrdinalIgnoreCase))
                ?? skelsInDir.FirstOrDefault();
            skeletonPath = skelCandidate?.Path;
        }

        var compatible = skeletonPath != null ? animReader.FindCompatibleModels(filePath, skeletonPath) : [];
        if (skeletonPath == null && compatible.Count > 0)
            skeletonPath = packages.FilePath(packages.First<USkeletalMesh>(compatible[0].Path)?.Skeleton);

        var boneLookup = new Dictionary<string, (int Index, Matrix4x4 World)>(StringComparer.OrdinalIgnoreCase);
        if (skeletonPath != null && packages.First<USkeleton>(skeletonPath) is { } skel &&
            skel.ReferenceSkeleton?.FinalRefBoneInfo is { Length: > 0 } refInfo)
        {
            var refPose = skel.ReferenceSkeleton.FinalRefBonePose;
            var bones = refInfo.Select((b, i) =>
            {
                var t = refPose[i];
                return new MeshBone(b.Name.Text, b.ParentIndex, Coord.Position(t.Translation), Coord.Rotation(t.Rotation), Coord.Scale(t.Scale3D));
            }).ToArray();
            var worlds = Skeleton.World(bones);
            for (var i = 0; i < bones.Length; i++)
                boneLookup[bones[i].Name] = (i, worlds[i]);
        }

        var bodies = new List<PhysicsBody3D>();
        var totalShapes = 0;

        foreach (var bs in exports.OfType<USkeletalBodySetup>())
        {
            var boneName = bs.Properties.FirstOrDefault(p => p.Name.Text == "BoneName")?.Tag?.GenericValue?.ToString() ?? bs.Name;
            var traceFlag = bs.Properties.FirstOrDefault(p => p.Name.Text == "CollisionTraceFlag")?.Tag?.GenericValue?.ToString();
            string? physMat = null;
            if (bs.Properties.FirstOrDefault(p => p.Name.Text == "DefaultInstance")?.Tag?.GenericValue is FStructFallback defInst &&
                defInst.Properties.FirstOrDefault(p => p.Name.Text == "PhysMaterialOverride")?.Tag?.GenericValue is FPackageIndex pmIdx)
                physMat = Packages.ObjectPath(pmIdx)?.Split('/').LastOrDefault();

            var boneIdx = -1;
            var bonePos = new float[] { 0f, 0f, 0f };
            var boneQuat = new float[] { 0f, 0f, 0f, 1f };
            if (boneLookup.TryGetValue(boneName, out var foundBone))
            {
                boneIdx = foundBone.Index;
                Matrix4x4.Decompose(foundBone.World, out _, out var bq, out var bp);
                bonePos = [bp.X, bp.Y, bp.Z];
                boneQuat = [bq.X, bq.Y, bq.Z, bq.W];
            }

            var shapes = new List<PhysicsShape3D>();
            if (bs.AggGeom != null)
            {
                ReadTypedAggGeom(bs.AggGeom, shapes);
            }
            if (shapes.Count == 0 && UnwrapStruct(bs.Properties.FirstOrDefault(p => p.Name.Text == "AggGeom")?.Tag?.GenericValue) is FStructFallback aggFallback)
            {
                ReadSpheres(aggFallback, shapes);
                ReadBoxes(aggFallback, shapes);
                ReadCapsules(aggFallback, shapes);
                ReadConvex(aggFallback, shapes);
            }
            totalShapes += shapes.Count;
            bodies.Add(new PhysicsBody3D(boneName, boneIdx, bonePos, boneQuat, physMat, traceFlag, shapes));
        }

        var constraints = new List<PhysicsConstraintSummary>();
        foreach (var ct in exports.OfType<UPhysicsConstraintTemplate>())
        {
            if (ct.DefaultInstance != null)
            {
                var j = ct.DefaultInstance.JointName.Text;
                var b1 = ct.DefaultInstance.ConstraintBone1.Text;
                var b2 = ct.DefaultInstance.ConstraintBone2.Text;
                constraints.Add(new PhysicsConstraintSummary(
                    string.IsNullOrEmpty(j) || j == "None" ? ct.Name : j, b1, b2));
                continue;
            }
            if (ct.Properties.FirstOrDefault(p => p.Name.Text == "DefaultInstance")?.Tag?.GenericValue is not FStructFallback inst) continue;
            var jName = inst.Properties.FirstOrDefault(p => p.Name.Text == "JointName")?.Tag?.GenericValue?.ToString() ?? ct.Name;
            var bone1 = inst.Properties.FirstOrDefault(p => p.Name.Text == "ConstraintBone1")?.Tag?.GenericValue?.ToString() ?? "";
            var bone2 = inst.Properties.FirstOrDefault(p => p.Name.Text == "ConstraintBone2")?.Tag?.GenericValue?.ToString() ?? "";
            constraints.Add(new PhysicsConstraintSummary(jName, bone1, bone2));
        }

        return new PhysicsPreviewData(
            filePath,
            phys.Name,
            skeletonPath,
            compatible,
            totalShapes,
            bodies,
            constraints);
    }

    private static FStructFallback? UnwrapStruct(object? gv) => gv switch
    {
        FStructFallback fb => fb,
        FScriptStruct ss => ss.StructType as FStructFallback,
        _ => null,
    };

    private static void ReadTypedAggGeom(FKAggregateGeom agg, List<PhysicsShape3D> outShapes)
    {
        foreach (var s in agg.SphereElems ?? [])
        {
            outShapes.Add(new PhysicsShape3D(
                "sphere",
                s.Name.Text,
                Coord.Position(s.Center),
                [0f, 0f, 0f, 1f],
                [Math.Max(0.002f, s.Radius * 0.01f)],
                s.CollisionEnabled.ToString()));
        }
        foreach (var b in agg.BoxElems ?? [])
        {
            outShapes.Add(new PhysicsShape3D(
                "box",
                b.Name.Text,
                Coord.Position(b.Center),
                Coord.Rotation(b.Rotation.Quaternion()),
                [Math.Max(0.002f, b.X * 0.01f), Math.Max(0.002f, b.Z * 0.01f), Math.Max(0.002f, b.Y * 0.01f)],
                b.CollisionEnabled.ToString()));
        }
        foreach (var c in agg.SphylElems ?? [])
        {
            outShapes.Add(new PhysicsShape3D(
                "capsule",
                c.Name.Text,
                Coord.Position(c.Center),
                Coord.Rotation(c.Rotation.Quaternion()),
                [Math.Max(0.002f, c.Radius * 0.01f), Math.Max(0.001f, c.Length * 0.01f)],
                c.CollisionEnabled.ToString()));
        }
        foreach (var cv in agg.ConvexElems ?? [])
        {
            var center = Coord.Position((cv.ElemBox.Min + cv.ElemBox.Max) * 0.5f);
            var ext = cv.ElemBox.Max - cv.ElemBox.Min;
            outShapes.Add(new PhysicsShape3D(
                "convex",
                cv.Name.Text,
                center,
                [0f, 0f, 0f, 1f],
                [Math.Max(0.005f, MathF.Abs(ext.X) * 0.01f), Math.Max(0.005f, MathF.Abs(ext.Z) * 0.01f), Math.Max(0.005f, MathF.Abs(ext.Y) * 0.01f)],
                cv.CollisionEnabled.ToString()));
        }
    }

    private static void ReadSpheres(FStructFallback agg, List<PhysicsShape3D> outShapes)
    {
        if (agg.Properties.FirstOrDefault(p => p.Name.Text == "SphereElems")?.Tag?.GenericValue is not UScriptArray arr) return;
        foreach (var item in arr.Properties)
        {
            if (UnwrapStruct(item?.GenericValue) is not FStructFallback s) continue;
            var c = s.Properties.FirstOrDefault(p => p.Name.Text == "Center")?.Tag?.GenericValue is FVector fv ? Coord.Position(fv) : [0f, 0f, 0f];
            var r = s.Properties.FirstOrDefault(p => p.Name.Text == "Radius")?.Tag?.GenericValue is float rad ? rad * 0.01f : 0.05f;
            var name = s.Properties.FirstOrDefault(p => p.Name.Text == "Name")?.Tag?.GenericValue?.ToString();
            var col = s.Properties.FirstOrDefault(p => p.Name.Text == "CollisionEnabled")?.Tag?.GenericValue?.ToString();
            outShapes.Add(new PhysicsShape3D("sphere", name, c, [0f, 0f, 0f, 1f], [Math.Max(0.002f, r)], col));
        }
    }

    private static void ReadBoxes(FStructFallback agg, List<PhysicsShape3D> outShapes)
    {
        if (agg.Properties.FirstOrDefault(p => p.Name.Text == "BoxElems")?.Tag?.GenericValue is not UScriptArray arr) return;
        foreach (var item in arr.Properties)
        {
            if (item?.GenericValue is not FStructFallback s) continue;
            var c = s.Properties.FirstOrDefault(p => p.Name.Text == "Center")?.Tag?.GenericValue is FVector fv ? Coord.Position(fv) : [0f, 0f, 0f];
            var q = ReadRotatorQuat(s.Properties.FirstOrDefault(p => p.Name.Text == "Rotation")?.Tag?.GenericValue);
            var bx = s.Properties.FirstOrDefault(p => p.Name.Text == "X")?.Tag?.GenericValue is float x ? x * 0.01f : 0.1f;
            var by = s.Properties.FirstOrDefault(p => p.Name.Text == "Y")?.Tag?.GenericValue is float y ? y * 0.01f : 0.1f;
            var bz = s.Properties.FirstOrDefault(p => p.Name.Text == "Z")?.Tag?.GenericValue is float z ? z * 0.01f : 0.1f;
            var name = s.Properties.FirstOrDefault(p => p.Name.Text == "Name")?.Tag?.GenericValue?.ToString();
            var col = s.Properties.FirstOrDefault(p => p.Name.Text == "CollisionEnabled")?.Tag?.GenericValue?.ToString();
            // UE (X, Y, Z) maps to Three.js (X, Z, Y)
            outShapes.Add(new PhysicsShape3D("box", name, c, q, [Math.Max(0.002f, bx), Math.Max(0.002f, bz), Math.Max(0.002f, by)], col));
        }
    }

    private static void ReadCapsules(FStructFallback agg, List<PhysicsShape3D> outShapes)
    {
        if (agg.Properties.FirstOrDefault(p => p.Name.Text == "SphylElems")?.Tag?.GenericValue is not UScriptArray arr) return;
        foreach (var item in arr.Properties)
        {
            if (item?.GenericValue is not FStructFallback s) continue;
            var c = s.Properties.FirstOrDefault(p => p.Name.Text == "Center")?.Tag?.GenericValue is FVector fv ? Coord.Position(fv) : [0f, 0f, 0f];
            var q = ReadRotatorQuat(s.Properties.FirstOrDefault(p => p.Name.Text == "Rotation")?.Tag?.GenericValue);
            var rad = s.Properties.FirstOrDefault(p => p.Name.Text == "Radius")?.Tag?.GenericValue is float r ? r * 0.01f : 0.05f;
            var len = s.Properties.FirstOrDefault(p => p.Name.Text == "Length")?.Tag?.GenericValue is float l ? l * 0.01f : 0.1f;
            var name = s.Properties.FirstOrDefault(p => p.Name.Text == "Name")?.Tag?.GenericValue?.ToString();
            var col = s.Properties.FirstOrDefault(p => p.Name.Text == "CollisionEnabled")?.Tag?.GenericValue?.ToString();
            outShapes.Add(new PhysicsShape3D("capsule", name, c, q, [Math.Max(0.002f, rad), Math.Max(0.001f, len)], col));
        }
    }

    private static void ReadConvex(FStructFallback agg, List<PhysicsShape3D> outShapes)
    {
        if (agg.Properties.FirstOrDefault(p => p.Name.Text == "ConvexElems")?.Tag?.GenericValue is not UScriptArray arr) return;
        foreach (var item in arr.Properties)
        {
            if (item?.GenericValue is not FStructFallback s) continue;
            var name = s.Properties.FirstOrDefault(p => p.Name.Text == "Name")?.Tag?.GenericValue?.ToString();
            var col = s.Properties.FirstOrDefault(p => p.Name.Text == "CollisionEnabled")?.Tag?.GenericValue?.ToString();
            if (s.Properties.FirstOrDefault(p => p.Name.Text == "ElemBox")?.Tag?.GenericValue is FBox box)
            {
                var center = Coord.Position((box.Min + box.Max) * 0.5f);
                var ext = box.Max - box.Min;
                outShapes.Add(new PhysicsShape3D("convex", name, center, [0f, 0f, 0f, 1f],
                    [Math.Max(0.005f, MathF.Abs(ext.X) * 0.01f), Math.Max(0.005f, MathF.Abs(ext.Z) * 0.01f), Math.Max(0.005f, MathF.Abs(ext.Y) * 0.01f)],
                    col));
            }
        }
    }

    private static float[] ReadRotatorQuat(object? rotObj)
    {
        if (rotObj is FRotator rot)
        {
            return Coord.Rotation(rot.Quaternion());
        }
        return [0f, 0f, 0f, 1f];
    }
}
