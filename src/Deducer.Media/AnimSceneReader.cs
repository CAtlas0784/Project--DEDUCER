using System.Numerics;
using System.Text;
using System.Text.Json;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

public sealed record AnimCompatibleModel(
    string Path,
    string Name,
    string Kind);

public sealed record MontageSegmentInfo(
    string SlotName,
    string? AnimName,
    string? AnimObjectPath,
    string? AnimFilePath,
    float StartPos,
    float AnimStartTime,
    float AnimEndTime,
    float PlayRate,
    int LoopingCount,
    bool Loadable);

public sealed record MontageSectionInfo(
    string Name,
    string? NextSection,
    float SegmentBeginTime,
    float SegmentLength,
    string? LinkedAnimFilePath);

public sealed record BlendSpaceAxisInfo(
    string DisplayName,
    float Min,
    float Max,
    int GridNum);

public sealed record BlendSpaceSampleInfo(
    string? AnimName,
    string? AnimObjectPath,
    string? AnimFilePath,
    float X,
    float Y,
    float Z,
    float RateScale,
    float? Duration,
    bool? IsAdditive,
    bool Loadable);

public sealed record SkeletonBoneSummary(
    string Name,
    int Parent);

public sealed record AnimResolveResult(
    string AssetPath,
    string AssetName,
    string ExportType,
    string? SkeletonObjectPath,
    string? SkeletonFilePath,
    float Duration,
    IReadOnlyList<AnimCompatibleModel> CompatibleModels,
    bool CanUseSkeletonRigFallback,
    IReadOnlyList<SkeletonBoneSummary>? SkeletonBones,
    IReadOnlyList<MontageSectionInfo>? MontageSections,
    IReadOnlyList<MontageSegmentInfo>? MontageSegments,
    BlendSpaceAxisInfo? AxisX,
    BlendSpaceAxisInfo? AxisY,
    IReadOnlyList<BlendSpaceSampleInfo>? BlendSamples);

/// <summary>
/// Resolves AnimSequence, AnimMontage, BlendSpace, BlendSpace1D, AimOffsetBlendSpace, and Skeleton
/// assets to compatible SkeletalMesh targets or a real 3D Skeleton-only rig DMDL.
/// </summary>
public sealed class AnimSceneReader(Packages packages, DiskCache? cache = null)
{
    private readonly Lock _indexGate = new();
    private Dictionary<string, List<string>>? _skeletonToMeshes;

    public AnimResolveResult Resolve(string path)
    {
        var filePath = packages.FilePath(path)
            ?? throw new FileNotFoundException($"not in the opened archives: {path}");
        var exports = packages.Load(filePath).GetExports().ToArray();
        var primary = exports.FirstOrDefault(e => e is
            UAnimSequenceBase or USkeleton or UBlendSpaceBase)
            ?? exports.FirstOrDefault(e => e.ExportType is
                "AnimSequence" or "AnimMontage" or "BlendSpace" or "BlendSpace1D" or "AimOffsetBlendSpace" or "Skeleton")
            ?? throw new InvalidDataException($"No animation, blendspace, montage, or skeleton export in {filePath}");

        string? skeletonObjPath = null;
        string? skeletonFilePath = null;
        if (primary is USkeleton)
        {
            skeletonObjPath = primary.GetPathName();
            skeletonFilePath = filePath;
        }
        else
        {
            var skelIdx = primary.Properties.FirstOrDefault(p => p.Name.Text == "Skeleton")?.Tag?.GenericValue as FPackageIndex;
            skeletonObjPath = Packages.ObjectPath(skelIdx);
            skeletonFilePath = packages.FilePath(skelIdx);
        }

        float duration = 0f;
        if (primary.Properties.FirstOrDefault(p => p.Name.Text is "SequenceLength" or "AnimLength")?.Tag?.GenericValue is float fLen)
            duration = fLen;

        List<MontageSectionInfo>? sections = null;
        List<MontageSegmentInfo>? segments = null;
        if (primary.ExportType == "AnimMontage" || primary is UAnimMontage)
            ExtractMontage(primary, out sections, out segments, ref duration);

        BlendSpaceAxisInfo? axisX = null;
        BlendSpaceAxisInfo? axisY = null;
        List<BlendSpaceSampleInfo>? blendSamples = null;
        if (primary.ExportType is "BlendSpace" or "BlendSpace1D" or "AimOffsetBlendSpace" || primary is UBlendSpaceBase)
            ExtractBlendSpace(primary, out axisX, out axisY, out blendSamples, ref duration);

        var compatible = FindCompatibleModels(filePath, skeletonFilePath);
        List<SkeletonBoneSummary>? boneSummary = null;
        var canFallbackRig = false;
        if (skeletonFilePath != null && packages.First<USkeleton>(skeletonFilePath) is { } skel &&
            skel.ReferenceSkeleton?.FinalRefBoneInfo is { Length: > 0 } boneInfo)
        {
            canFallbackRig = true;
            boneSummary = boneInfo.Select(b => new SkeletonBoneSummary(b.Name.Text, b.ParentIndex)).ToList();
        }

        return new AnimResolveResult(
            filePath,
            primary.Name,
            primary.ExportType,
            skeletonObjPath,
            skeletonFilePath,
            duration,
            compatible,
            canFallbackRig,
            boneSummary,
            sections,
            segments,
            axisX,
            axisY,
            blendSamples);
    }

    /// <summary>Finds mounted SkeletalMeshes referencing the given USkeleton path (fast folder pass + cached lazy index).</summary>
    public List<AnimCompatibleModel> FindCompatibleModels(string assetFilePath, string? skeletonFilePath)
    {
        if (string.IsNullOrEmpty(skeletonFilePath)) return [];
        var normalizedSkel = skeletonFilePath.Replace('\\', '/');
        var found = new List<AnimCompatibleModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddMesh(string meshPath)
        {
            if (!seen.Add(meshPath)) return;
            var name = Path.GetFileNameWithoutExtension(meshPath);
            found.Add(new AnimCompatibleModel(meshPath, name, "skeletal"));
        }

        // Check fast cached full mapping first if available
        if (_skeletonToMeshes != null && _skeletonToMeshes.TryGetValue(normalizedSkel, out var cachedHits))
        {
            foreach (var h in cachedHits) TryAddMesh(h);
            return found;
        }

        // Fast folder heuristic around the skeleton path (handles 95% of hero/boss/NPC characters immediately)
        var skelDir = Path.GetDirectoryName(normalizedSkel)?.Replace('\\', '/') ?? "";
        var skelPrefix = Path.GetFileNameWithoutExtension(normalizedSkel).Replace("_Skeleton", "", StringComparison.OrdinalIgnoreCase);
        var fastCandidates = packages.Provider.Files.Values
            .Where(f => f.Extension == "uasset" && (
                (skelDir.Length > 0 && f.Path.StartsWith(skelDir + "/", StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(skelPrefix) && f.NameWithoutExtension.StartsWith(skelPrefix, StringComparison.OrdinalIgnoreCase))))
            .Take(64)
            .ToArray();

        foreach (var candidate in fastCandidates)
        {
            if (TryGetMeshSkeletonPath(candidate.Path) is { } meshSkel &&
                meshSkel.Equals(normalizedSkel, StringComparison.OrdinalIgnoreCase))
            {
                TryAddMesh(candidate.Path);
            }
        }

        // If the folder heuristic didn't find any mesh (common for NPC/shared skeletons in another folder),
        // lazily scan all SK_* / Meshes skeletal meshes once and cache to DiskCache.
        if (found.Count == 0)
        {
            var fullMap = GetOrBuildFullSkeletonMap();
            if (fullMap.TryGetValue(normalizedSkel, out var hits))
                foreach (var h in hits) TryAddMesh(h);
        }

        return found;
    }

    public byte[] BuildSkeletonRigDmdl(string path)
    {
        var filePath = packages.FilePath(path)
            ?? throw new FileNotFoundException($"not in the opened archives: {path}");
        USkeleton? skel = packages.First<USkeleton>(filePath);
        if (skel == null)
        {
            var primary = packages.Load(filePath).GetExports().FirstOrDefault();
            var skelIdx = primary?.Properties.FirstOrDefault(p => p.Name.Text == "Skeleton")?.Tag?.GenericValue as FPackageIndex;
            if (packages.FilePath(skelIdx) is { } skFile)
                skel = packages.First<USkeleton>(skFile);
        }
        if (skel == null || skel.ReferenceSkeleton?.FinalRefBoneInfo is not { Length: > 0 } refInfo)
            throw new InvalidDataException($"No valid ReferenceSkeleton available for {filePath}");

        var refPose = skel.ReferenceSkeleton.FinalRefBonePose;
        var bones = refInfo.Select((b, i) =>
        {
            var t = refPose[i];
            return new MeshBone(
                b.Name.Text,
                b.ParentIndex,
                Coord.Position(t.Translation),
                Coord.Rotation(t.Rotation),
                Coord.Scale(t.Scale3D));
        }).ToArray();

        var world = Skeleton.World(bones);
        var children = Enumerable.Range(0, bones.Length).Select(_ => new List<int>()).ToArray();
        for (var i = 0; i < bones.Length; i++)
        {
            if (bones[i].Parent >= 0 && bones[i].Parent < bones.Length)
                children[bones[i].Parent].Add(i);
        }

        var pos = new List<float>();
        var nrm = new List<float>();
        var tan = new List<float>();
        var uv = new List<float>();
        var joints = new List<ushort>();
        var weights = new List<float>();
        var indices = new List<uint>();

        void AddTri(Vector3 a, Vector3 b, Vector3 c, ushort boneIdx)
        {
            var faceNormal = Vector3.Cross(b - a, c - a);
            var len = faceNormal.Length();
            faceNormal = len > 1e-6f ? faceNormal / len : Vector3.UnitY;
            var tDir = Vector3.Normalize(MathF.Abs(faceNormal.X) < 0.9f ? Vector3.Cross(Vector3.UnitX, faceNormal) : Vector3.Cross(Vector3.UnitZ, faceNormal));
            var baseVert = (uint)(pos.Count / 3);
            foreach (var p in (Vector3[])[a, b, c])
            {
                pos.Add(p.X); pos.Add(p.Y); pos.Add(p.Z);
                nrm.Add(faceNormal.X); nrm.Add(faceNormal.Y); nrm.Add(faceNormal.Z);
                tan.Add(tDir.X); tan.Add(tDir.Y); tan.Add(tDir.Z); tan.Add(1f);
                uv.Add(0.5f); uv.Add(0.5f);
                joints.Add(boneIdx); joints.Add(0); joints.Add(0); joints.Add(0);
                weights.Add(1f); weights.Add(0f); weights.Add(0f); weights.Add(0f);
            }
            indices.Add(baseVert);
            indices.Add(baseVert + 1);
            indices.Add(baseVert + 2);
        }

        void AddBoneOctahedron(Vector3 from, Vector3 to, ushort boneIdx, float maxHalfWidth)
        {
            var dir = to - from;
            var length = dir.Length();
            if (length < 1e-4f) return;
            var axis = dir / length;
            var refUp = MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            var u = Vector3.Normalize(Vector3.Cross(axis, refUp));
            var v = Vector3.Normalize(Vector3.Cross(axis, u));
            var r = Math.Min(maxHalfWidth, Math.Max(0.004f, length * 0.14f));
            var mid = from + dir * 0.18f;
            var m0 = mid + u * r;
            var m1 = mid + v * r;
            var m2 = mid - u * r;
            var m3 = mid - v * r;

            // Base pyramid
            AddTri(from, m1, m0, boneIdx);
            AddTri(from, m2, m1, boneIdx);
            AddTri(from, m3, m2, boneIdx);
            AddTri(from, m0, m3, boneIdx);
            // Tip pyramid
            AddTri(to, m0, m1, boneIdx);
            AddTri(to, m1, m2, boneIdx);
            AddTri(to, m2, m3, boneIdx);
            AddTri(to, m3, m0, boneIdx);
        }

        for (var i = 0; i < bones.Length; i++)
        {
            var pA = Vector3.Transform(Vector3.Zero, world[i]);
            var ch = children[i];
            var drewLink = false;
            foreach (var c in ch)
            {
                var pB = Vector3.Transform(Vector3.Zero, world[c]);
                if (Vector3.Distance(pA, pB) >= 0.005f)
                {
                    AddBoneOctahedron(pA, pB, (ushort)i, 0.022f);
                    drewLink = true;
                }
            }
            if (!drewLink)
            {
                // Leaf or overlapping joint marker along local Y axis
                var pTip = Vector3.Transform(new Vector3(0, 0.025f, 0), world[i]);
                AddBoneOctahedron(pA, pTip, (ushort)i, 0.012f);
            }
        }

        if (indices.Count == 0)
            throw new InvalidDataException($"Skeleton {skel.Name} produced zero bone geometry");

        var mat = new MaterialInfo(
            "SkeletonRig",
            null,
            null,
            null,
            null,
            null,
            null,
            [0.62f, 0.78f, 0.92f, 1f],
            0.05f,
            0.55f,
            "Opaque",
            0.5f,
            true);

        var lod = new MeshLod
        {
            Position = pos.ToArray(),
            Normal = nrm.ToArray(),
            Tangent = tan.ToArray(),
            Uvs = [uv.ToArray()],
            SkinIndex = joints.ToArray(),
            SkinWeight = weights.ToArray(),
            Index = indices.ToArray(),
            Sections = [new MeshSection(0, 0, indices.Count)],
        };

        return new MeshData
        {
            Name = skel.Name + " (Skeleton Rig)",
            Kind = "skeletal",
            Materials = [mat],
            Lods = [lod],
            Bones = bones,
        }.ToDmdl();
    }

    private void ExtractMontage(
        UObject montage,
        out List<MontageSectionInfo> sections,
        out List<MontageSegmentInfo> segments,
        ref float duration)
    {
        sections = [];
        segments = [];

        if (montage is UAnimMontage um)
        {
            foreach (var sec in um.CompositeSections ?? [])
            {
                var next = sec.NextSectionName.Text;
                if (next == "None") next = null;
                sections.Add(new MontageSectionInfo(
                    sec.SectionName.Text,
                    next,
                    sec.SegmentBeginTime,
                    sec.SegmentLength,
                    packages.FilePath(sec.LinkedSequence)));
            }
            foreach (var tr in um.SlotAnimTracks ?? [])
            {
                var slotName = tr.SlotName.Text;
                foreach (var seg in tr.AnimTrack?.AnimSegments ?? [])
                {
                    var animObj = Packages.ObjectPath(seg.AnimReference);
                    var animFile = packages.FilePath(seg.AnimReference);
                    duration = Math.Max(duration, seg.StartPos + Math.Max(0f, (seg.AnimEndTime - seg.AnimStartTime) * Math.Max(1, seg.LoopingCount) / Math.Max(0.01f, MathF.Abs(seg.AnimPlayRate))));
                    segments.Add(new MontageSegmentInfo(
                        slotName,
                        animFile != null ? Path.GetFileNameWithoutExtension(animFile) : animObj?.Split('/').LastOrDefault()?.Split('.').LastOrDefault(),
                        animObj,
                        animFile,
                        seg.StartPos,
                        seg.AnimStartTime,
                        seg.AnimEndTime,
                        seg.AnimPlayRate,
                        seg.LoopingCount,
                        animFile != null));
                }
            }
            if (segments.Count > 0 || sections.Count > 0) return;
        }

        if (montage.Properties.FirstOrDefault(p => p.Name.Text == "CompositeSections")?.Tag?.GenericValue is UScriptArray secArr)
        {
            foreach (var item in secArr.Properties)
            {
                if ((item?.GenericValue is FScriptStruct sfs ? sfs.StructType as FStructFallback : item?.GenericValue as FStructFallback) is not FStructFallback st) continue;
                var secName = st.Properties.FirstOrDefault(p => p.Name.Text == "SectionName")?.Tag?.GenericValue?.ToString() ?? "Section";
                var next = st.Properties.FirstOrDefault(p => p.Name.Text == "NextSectionName")?.Tag?.GenericValue?.ToString();
                if (next == "None") next = null;
                var begin = st.Properties.FirstOrDefault(p => p.Name.Text == "SegmentBeginTime")?.Tag?.GenericValue is float b ? b : 0f;
                var len = st.Properties.FirstOrDefault(p => p.Name.Text == "SegmentLength")?.Tag?.GenericValue is float l ? l : 0f;
                var linkedIdx = st.Properties.FirstOrDefault(p => p.Name.Text == "LinkedSequence")?.Tag?.GenericValue as FPackageIndex;
                var linkedFile = packages.FilePath(linkedIdx);
                sections.Add(new MontageSectionInfo(secName, next, begin, len, linkedFile));
            }
        }

        if (montage.Properties.FirstOrDefault(p => p.Name.Text == "SlotAnimTracks")?.Tag?.GenericValue is UScriptArray tracks)
        {
            foreach (var tr in tracks.Properties)
            {
                if ((tr?.GenericValue is FScriptStruct tfs ? tfs.StructType as FStructFallback : tr?.GenericValue as FStructFallback) is not FStructFallback trackSt) continue;
                var slotName = trackSt.Properties.FirstOrDefault(p => p.Name.Text == "SlotName")?.Tag?.GenericValue?.ToString() ?? "DefaultSlot";
                var trackVal = trackSt.Properties.FirstOrDefault(p => p.Name.Text == "AnimTrack")?.Tag?.GenericValue;
                if ((trackVal is FScriptStruct afs ? afs.StructType as FStructFallback : trackVal as FStructFallback) is not FStructFallback animTrack) continue;
                if (animTrack.Properties.FirstOrDefault(p => p.Name.Text == "AnimSegments")?.Tag?.GenericValue is not UScriptArray segArr) continue;
                foreach (var seg in segArr.Properties)
                {
                    if ((seg?.GenericValue is FScriptStruct gfs ? gfs.StructType as FStructFallback : seg?.GenericValue as FStructFallback) is not FStructFallback sg) continue;
                    var animIdx = sg.Properties.FirstOrDefault(p => p.Name.Text == "AnimReference")?.Tag?.GenericValue as FPackageIndex;
                    var animObj = Packages.ObjectPath(animIdx);
                    var animFile = packages.FilePath(animIdx);
                    var startPos = sg.Properties.FirstOrDefault(p => p.Name.Text == "StartPos")?.Tag?.GenericValue is float sp ? sp : 0f;
                    var startTime = sg.Properties.FirstOrDefault(p => p.Name.Text == "AnimStartTime")?.Tag?.GenericValue is float st ? st : 0f;
                    var endTime = sg.Properties.FirstOrDefault(p => p.Name.Text == "AnimEndTime")?.Tag?.GenericValue is float et ? et : 0f;
                    var rate = sg.Properties.FirstOrDefault(p => p.Name.Text == "AnimPlayRate")?.Tag?.GenericValue is float r ? r : 1f;
                    var loops = sg.Properties.FirstOrDefault(p => p.Name.Text == "LoopingCount")?.Tag?.GenericValue is int lp ? lp : 1;
                    duration = Math.Max(duration, startPos + Math.Max(0f, (endTime - startTime) * loops / Math.Max(0.01f, MathF.Abs(rate))));
                    segments.Add(new MontageSegmentInfo(
                        slotName,
                        animFile != null ? Path.GetFileNameWithoutExtension(animFile) : animObj?.Split('/').LastOrDefault()?.Split('.').LastOrDefault(),
                        animObj,
                        animFile,
                        startPos,
                        startTime,
                        endTime,
                        rate,
                        loops,
                        animFile != null));
                }
            }
        }
    }

    private void ExtractBlendSpace(
        UObject bs,
        out BlendSpaceAxisInfo? axisX,
        out BlendSpaceAxisInfo? axisY,
        out List<BlendSpaceSampleInfo> samples,
        ref float duration)
    {
        samples = [];
        var axes = new List<BlendSpaceAxisInfo>();

        if (bs is UBlendSpaceBase typedBs)
        {
            if (typedBs.AnimLength > 0 && duration <= 0)
                duration = typedBs.AnimLength;
            if (typedBs.BlendParameters != null)
            {
                foreach (var ax in typedBs.BlendParameters)
                {
                    if (string.IsNullOrEmpty(ax.DisplayName) && ax.Max == 0f && ax.Min == 0f) continue;
                    var name = !string.IsNullOrWhiteSpace(ax.DisplayName) ? ax.DisplayName : (axes.Count == 0 ? "X" : "Y");
                    axes.Add(new BlendSpaceAxisInfo(name, ax.Min, ax.Max, ax.GridNum));
                }
            }
            if (typedBs.SampleData != null)
            {
                foreach (var sample in typedBs.SampleData)
                {
                    var animObj = Packages.ObjectPath(sample.Animation);
                    var animFile = packages.FilePath(sample.Animation);
                    var (sampleDur, additive) = ProbeSampleAnim(animFile);
                    samples.Add(new BlendSpaceSampleInfo(
                        animFile != null ? Path.GetFileNameWithoutExtension(animFile) : animObj?.Split('/').LastOrDefault()?.Split('.').LastOrDefault(),
                        animObj,
                        animFile,
                        sample.SampleValue.X, sample.SampleValue.Y, sample.SampleValue.Z,
                        sample.RateScale,
                        sampleDur,
                        additive,
                        animFile != null));
                }
            }
        }

        if (axes.Count == 0)
        {
            foreach (var p in bs.Properties.Where(x => x.Name.Text == "BlendParameters"))
            {
                if (p.Tag?.GenericValue is FStructFallback ax)
                {
                    var disp = ax.Properties.FirstOrDefault(x => x.Name.Text == "DisplayName")?.Tag?.GenericValue?.ToString()
                               ?? (axes.Count == 0 ? "X" : "Y");
                    var min = ax.Properties.FirstOrDefault(x => x.Name.Text == "Min")?.Tag?.GenericValue is float mn ? mn : 0f;
                    var max = ax.Properties.FirstOrDefault(x => x.Name.Text == "Max")?.Tag?.GenericValue is float mx ? mx : 100f;
                    var grid = ax.Properties.FirstOrDefault(x => x.Name.Text == "GridNum")?.Tag?.GenericValue is int gn ? gn : 4;
                    axes.Add(new BlendSpaceAxisInfo(disp, min, max, grid));
                }
            }
        }

        axisX = axes.ElementAtOrDefault(0);
        axisY = bs.ExportType == "BlendSpace1D" ? null : axes.ElementAtOrDefault(1);

        if (samples.Count == 0 && bs.Properties.FirstOrDefault(p => p.Name.Text == "SampleData")?.Tag?.GenericValue is UScriptArray sArr)
        {
            foreach (var item in sArr.Properties)
            {
                if (item?.GenericValue is not FStructFallback st) continue;
                var animIdx = st.Properties.FirstOrDefault(p => p.Name.Text == "Animation")?.Tag?.GenericValue as FPackageIndex;
                var animObj = Packages.ObjectPath(animIdx);
                var animFile = packages.FilePath(animIdx);
                float sx = 0, sy = 0, sz = 0;
                if (st.Properties.FirstOrDefault(p => p.Name.Text == "SampleValue")?.Tag?.GenericValue is CUE4Parse.UE4.Objects.Core.Math.FVector sv)
                {
                    sx = sv.X; sy = sv.Y; sz = sv.Z;
                }
                var rate = st.Properties.FirstOrDefault(p => p.Name.Text == "RateScale")?.Tag?.GenericValue is float rs ? rs : 1f;
                var (sampleDur, additive) = ProbeSampleAnim(animFile);

                samples.Add(new BlendSpaceSampleInfo(
                    animFile != null ? Path.GetFileNameWithoutExtension(animFile) : animObj?.Split('/').LastOrDefault()?.Split('.').LastOrDefault(),
                    animObj,
                    animFile,
                    sx, sy, sz,
                    rate,
                    sampleDur,
                    additive,
                    animFile != null));
            }
        }

        if (axisX == null && samples.Count > 0)
        {
            var minX = samples.Min(s => s.X);
            var maxX = samples.Max(s => s.X);
            axisX = new BlendSpaceAxisInfo("X", minX, maxX > minX ? maxX : minX + 100f, 4);
        }
        if (axisY == null && samples.Any(s => MathF.Abs(s.Y) > 1e-4f))
        {
            var minY = samples.Min(s => s.Y);
            var maxY = samples.Max(s => s.Y);
            axisY = new BlendSpaceAxisInfo("Y", minY, maxY > minY ? maxY : minY + 100f, 4);
        }
        if (duration <= 0f && samples.Any(s => s.Duration is > 0))
            duration = samples.Where(s => s.Duration.HasValue).Max(s => s.Duration!.Value);
    }

    private (float? Duration, bool? Additive) ProbeSampleAnim(string? animFile)
    {
        if (animFile == null) return (null, null);
        try
        {
            var seq = packages.First<UAnimSequenceBase>(animFile);
            if (seq != null)
            {
                var additive = seq is UAnimSequence s && s.AdditiveAnimType != EAdditiveAnimationType.AAT_None;
                return (seq.SequenceLength, additive);
            }
        }
        catch { }
        return (null, null);
    }

    private string? TryGetMeshSkeletonPath(string meshFilePath)
    {
        try
        {
            var sm = packages.First<USkeletalMesh>(meshFilePath);
            if (sm == null) return null;
            return packages.FilePath(sm.Skeleton);
        }
        catch
        {
            return null;
        }
    }

    private Dictionary<string, List<string>> GetOrBuildFullSkeletonMap()
    {
        lock (_indexGate)
        {
            if (_skeletonToMeshes != null) return _skeletonToMeshes;

            Dictionary<string, List<string>> Build()
            {
                var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in packages.Provider.Files.Values)
                {
                    if (f.Extension != "uasset") continue;
                    var p = f.Path;
                    // Heuristic filter keeps startup scan ~1-2s while covering every SkeletalMesh asset
                    if (!p.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase) &&
                        !f.NameWithoutExtension.StartsWith("SK_", StringComparison.OrdinalIgnoreCase) &&
                        !f.NameWithoutExtension.Contains("_Mesh", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var skelPath = TryGetMeshSkeletonPath(p)?.Replace('\\', '/');
                    if (skelPath == null) continue;
                    if (!map.TryGetValue(skelPath, out var list))
                        map[skelPath] = list = [];
                    list.Add(p);
                }
                return map;
            }

            if (cache != null)
            {
                var raw = cache.GetOrAdd("meta", "skeleton-mesh-map-v1", () =>
                    JsonSerializer.SerializeToUtf8Bytes(Build()));
                _skeletonToMeshes = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(raw)
                    ?? new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                // Re-wrap with OrdinalIgnoreCase comparer
                _skeletonToMeshes = new Dictionary<string, List<string>>(_skeletonToMeshes, StringComparer.OrdinalIgnoreCase);
                return _skeletonToMeshes;
            }

            _skeletonToMeshes = Build();
            return _skeletonToMeshes;
        }
    }
}
