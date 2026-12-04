using System.Numerics;
using Deducer.Media;

namespace Deducer.Media.Tests;

public class Round4MediaTests
{
    [Fact]
    public void Skeleton_World_chains_bone_transforms_in_threejs_space()
    {
        var bones = new[]
        {
            new MeshBone("root", -1, [1f, 2f, 3f], [0f, 0f, 0f, 1f], [1f, 1f, 1f]),
            new MeshBone("child", 0, [0f, 0.5f, 0f], [0f, 0f, 0f, 1f], [1f, 1f, 1f]),
        };
        var world = Skeleton.World(bones);
        var childPos = Vector3.Transform(Vector3.Zero, world[1]);
        Assert.InRange(childPos.X, 0.999f, 1.001f);
        Assert.InRange(childPos.Y, 2.499f, 2.501f);
        Assert.InRange(childPos.Z, 2.999f, 3.001f);
    }

    [Fact]
    public void MeshData_ToDmdl_serializes_skeletal_rig_payload_cleanly()
    {
        var bones = new[]
        {
            new MeshBone("root", -1, [0f, 0f, 0f], [0f, 0f, 0f, 1f], [1f, 1f, 1f]),
        };
        var lod = new MeshLod
        {
            Position = [0f, 0f, 0f, 0.1f, 0f, 0f, 0f, 0.1f, 0f],
            Normal = [0f, 0f, 1f, 0f, 0f, 1f, 0f, 0f, 1f],
            Tangent = [1f, 0f, 0f, 1f, 1f, 0f, 0f, 1f, 1f, 0f, 0f, 1f],
            Uvs = [[0f, 0f, 1f, 0f, 0f, 1f]],
            SkinIndex = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
            SkinWeight = [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f],
            Index = [0u, 1u, 2u],
            Sections = [new MeshSection(0, 0, 3)],
        };
        var bytes = new MeshData
        {
            Name = "RigTest",
            Kind = "skeletal",
            Materials = [MaterialReader.Default("SkeletonRig")],
            Lods = [lod],
            Bones = bones,
        }.ToDmdl();

        Assert.True(bytes.Length > 16);
        Assert.Equal((byte)'D', bytes[0]);
        Assert.Equal((byte)'M', bytes[1]);
        Assert.Equal((byte)'D', bytes[2]);
        Assert.Equal((byte)'L', bytes[3]);
    }
}
