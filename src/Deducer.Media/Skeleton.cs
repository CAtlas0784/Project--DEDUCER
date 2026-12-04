using System.Numerics;

namespace Deducer.Media;

/// <summary>Bone matrices in three.js space.</summary>
public static class Skeleton
{
    public static Matrix4x4 Local(MeshBone b) =>
        Matrix4x4.CreateScale(b.S[0], b.S[1], b.S[2])
        * Matrix4x4.CreateFromQuaternion(new Quaternion(b.R[0], b.R[1], b.R[2], b.R[3]))
        * Matrix4x4.CreateTranslation(b.T[0], b.T[1], b.T[2]);

    public static Matrix4x4[] World(IReadOnlyList<MeshBone> bones)
    {
        var world = new Matrix4x4[bones.Count];
        for (var i = 0; i < bones.Count; i++)
            world[i] = bones[i].Parent < 0 ? Local(bones[i]) : Local(bones[i]) * world[bones[i].Parent];
        return world;
    }

    /// <summary>Column-major arrays, as glTF and three.js store them.</summary>
    public static float[][] InverseBind(IReadOnlyList<MeshBone> bones) => World(bones).Select(m =>
    {
        // System.Numerics is row-vector, so its row order equals the column order of a column-vector matrix.
        Matrix4x4.Invert(m, out var v);
        return new[] { v.M11, v.M12, v.M13, v.M14, v.M21, v.M22, v.M23, v.M24, v.M31, v.M32, v.M33, v.M34, v.M41, v.M42, v.M43, v.M44 };
    }).ToArray();
}
