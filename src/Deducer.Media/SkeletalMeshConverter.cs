using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Meshes;
using CUE4Parse_Conversion.Options;

namespace Deducer.Media;

public sealed class SkeletalMeshException(string message) : Exception(message);

/// <summary>Keeps the four strongest bone influences of a vertex and makes the weights add up to one.</summary>
public static class Skinning
{
    public static void Pack(IEnumerable<(ushort Bone, float Weight)> influences, Span<ushort> index, Span<float> weight)
    {
        index.Clear();
        weight.Clear();
        var top = influences.Where(i => i.Weight > 0).GroupBy(i => i.Bone).Select(g => (Bone: g.Key, Weight: g.Sum(i => i.Weight)))
            .OrderByDescending(i => i.Weight).Take(4).ToArray();
        var sum = top.Sum(i => i.Weight);
        if (sum <= 0)
        {
            weight[0] = 1;
            return;
        }
        for (var i = 0; i < top.Length; i++) (index[i], weight[i]) = (top[i].Bone, top[i].Weight / sum);
    }
}

public static class MorphRules
{
    private static readonly (string Group, string[] Words)[] Groups =
    [
        ("brow", ["brow"]),
        ("eye", ["eye", "lid", "blink", "pupil", "iris", "wink"]),
        ("mouth", ["mouth", "lip", "jaw", "tongue", "teeth", "tooth", "smil", "viseme"]),
    ];

    public static string Group(string name)
    {
        var lower = name.ToLowerInvariant();
        foreach (var (group, words) in Groups)
            if (words.Any(lower.Contains)) return group;
        return "other";
    }
}

public sealed class SkeletalMeshConverter(Packages packages, MaterialReader materials)
{
    public MeshData Convert(string path)
    {
        var mesh = packages.First<USkeletalMesh>(path) ?? throw new SkeletalMeshException("no skeletal mesh in the package");
#pragma warning disable CS0618 // The replacement constructor throws where this returns false.
        if (!MeshConverter.TryConvert(mesh, out SkeletalMeshDto? dto, EMeshQuality.All) || dto == null || dto.LODs.Count == 0)
            throw new SkeletalMeshException("the mesh has no readable LOD");
#pragma warning restore CS0618
        using (dto)
        {
            var bones = mesh.ReferenceSkeleton.FinalRefBoneInfo.Select((b, i) =>
            {
                var t = mesh.ReferenceSkeleton.FinalRefBonePose[i];
                return new MeshBone(b.Name.Text, b.ParentIndex, Coord.Position(t.Translation), Coord.Rotation(t.Rotation), Coord.Scale(t.Scale3D));
            }).ToArray();
            var lods = dto.LODs.Select(l => Lod(l, bones.Length)).ToArray();
            var infos = dto.Materials.Select((m, i) => materials.Read(m.Material, $"slot {i}")).ToList();
            var used = lods.SelectMany(l => l.Sections).Max(s => s.Material);
            while (infos.Count <= used) infos.Add(MaterialReader.Default($"slot {infos.Count}"));
            return new MeshData
            {
                Name = mesh.Name, Kind = "skeletal", Materials = infos, Lods = lods, Bones = bones,
                Morphs = Morphs(mesh, lods[0].VertexCount),
            };
        }
    }

    private static MeshLod Lod(MeshLodDto<SkinnedMeshVertex> lod, int bones)
    {
        var n = lod.Vertices.Length;
        float[] position = new float[n * 3], normal = new float[n * 3], tangent = new float[n * 4], weight = new float[n * 4];
        var joint = new ushort[n * 4];
        var uvs = Enumerable.Range(0, 1 + lod.ExtraUvs.Length).Select(_ => new float[n * 2]).ToArray();
        for (var i = 0; i < n; i++)
        {
            var v = lod.Vertices[i];
            Coord.Position(v.Position).CopyTo(position, i * 3);
            float nx = v.Normal.X, ny = v.Normal.Y, nz = v.Normal.Z, tx = v.Tangent.X, ty = v.Tangent.Y, tz = v.Tangent.Z;
            VectorMath.Normalize(ref nx, ref ny, ref nz, 2);
            VectorMath.Normalize(ref tx, ref ty, ref tz, 0);
            Coord.Direction(nx, ny, nz).CopyTo(normal, i * 3);
            Coord.Direction(tx, ty, tz).CopyTo(tangent, i * 4);
            tangent[i * 4 + 3] = Coord.TangentSign(v.Normal.W);
            (uvs[0][i * 2], uvs[0][i * 2 + 1]) = (v.Uv.U, v.Uv.V);
            for (var c = 1; c < uvs.Length; c++) (uvs[c][i * 2], uvs[c][i * 2 + 1]) = (lod.ExtraUvs[c - 1][i].U, lod.ExtraUvs[c - 1][i].V);
            var influences = (v.Influences ?? []).Select(x => (x.Bone, x.Weight)).ToArray();
            if (influences.Any(x => x.Bone >= bones && x.Weight > 0)) throw new SkeletalMeshException("a vertex uses a bone that does not exist");
            Skinning.Pack(influences, joint.AsSpan(i * 4, 4), weight.AsSpan(i * 4, 4));
        }
        if (lod.Indices.Any(i => i >= n)) throw new SkeletalMeshException("index out of range");
        foreach (var p in position)
            if (!float.IsFinite(p)) throw new SkeletalMeshException("position is not a number");
        return new MeshLod
        {
            Position = position, Normal = normal, Tangent = tangent, Uvs = uvs, SkinIndex = joint, SkinWeight = weight,
            Color = lod.VertexColors is { Length: > 0 } c0 && c0[0].Colors.Length == n ? c0[0].Colors.SelectMany(x => new[] { x.R, x.G, x.B, x.A }).ToArray() : null,
            Index = lod.Indices,
            Sections = lod.Sections.Where(s => !s.IsDisabled).Select(s => new MeshSection(s.MaterialIndex, s.FirstIndex, s.NumFaces * 3)).ToArray(),
        };
    }

    private static MeshMorph[] Morphs(USkeletalMesh mesh, int vertices)
    {
        var result = new List<MeshMorph>();
        foreach (var reference in mesh.MorphTargets)
        {
            if (!reference.TryLoad(out var loaded) || loaded is not UMorphTarget { MorphLODModels.Length: > 0 } target) continue;
            var deltas = target.MorphLODModels[0].Vertices.Where(d => d.SourceIdx < vertices).ToArray();
            result.Add(new MeshMorph(target.Name, MorphRules.Group(target.Name), deltas.Select(d => d.SourceIdx).ToArray(),
                deltas.SelectMany(d => Coord.Position(d.PositionDelta)).ToArray()));
        }
        return result.ToArray();
    }
}
