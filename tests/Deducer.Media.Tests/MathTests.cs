using System.Numerics;
using CUE4Parse.UE4.Objects.Core.Math;

namespace Deducer.Media.Tests;

public class MathTests
{
    private static Vector3 Three(FVector v) => new(v.X / 100, v.Z / 100, v.Y / 100);
    private static FQuat Random(Random r)
    {
        var q = System.Numerics.Quaternion.Normalize(new(r.NextSingle() - .5f, r.NextSingle() - .5f, r.NextSingle() - .5f, r.NextSingle() - .5f));
        return new FQuat(q.X, q.Y, q.Z, q.W);
    }
    private static float[] Array(Vector3 v) => [v.X, v.Y, v.Z];

    private static void Near(Vector3 a, Vector3 b) => Assert.True((a - b).Length() < 1e-4f, $"{a} {b}");

    [Fact] public void RotatedPointsAgreeInBothSpaces()
    {
        var r = new Random(1);
        for (var i = 0; i < 50; i++)
        {
            var q = Random(r);
            var p = new FVector(r.Next(-300, 300), r.Next(-300, 300), r.Next(-300, 300));
            var c = Coord.Rotation(q);
            Near(Three(q.RotateVector(p)), Vector3.Transform(Three(p), new Quaternion(c[0], c[1], c[2], c[3])));
        }
    }

    [Fact] public void BoneChainAgreesInBothSpaces()
    {
        var r = new Random(2);
        var unreal = Enumerable.Range(0, 5).Select(_ => new FTransform(Random(r), new FVector(r.Next(-50, 50), r.Next(-50, 50), r.Next(-50, 50)), new FVector(1.5f, 1.5f, 1.5f))).ToArray();
        var bones = unreal.Select((t, i) => new MeshBone($"b{i}", i - 1, Coord.Position(t.Translation), Coord.Rotation(t.Rotation), Coord.Scale(t.Scale3D))).ToArray();
        var world = Skeleton.World(bones);
        var point = new FVector(10, -20, 30);
        var v = point;
        for (var i = 4; i >= 0; i--) v = unreal[i].TransformPosition(v);
        Near(Three(v), Vector3.Transform(Three(point), world[4]));
        // The rest pose must leave a skinned vertex where it is.
        var inverse = Skeleton.InverseBind(bones)[4];
        var m = new Matrix4x4(inverse[0], inverse[1], inverse[2], inverse[3], inverse[4], inverse[5], inverse[6], inverse[7],
            inverse[8], inverse[9], inverse[10], inverse[11], inverse[12], inverse[13], inverse[14], inverse[15]);
        Near(new Vector3(1, 2, 3), Vector3.Transform(Vector3.Transform(new Vector3(1, 2, 3), m), world[4]));
    }

    [Theory, InlineData(0, 0, 90), InlineData(0, 90, 0), InlineData(90, 0, 0), InlineData(10, 20, 30), InlineData(-170, 45, 721)]
    public void EulerAgreesWithTheEngineRotator(float roll, float pitch, float yaw)
    {
        var expected = Coord.Rotation(new FRotator(pitch, yaw, roll).Quaternion());
        var actual = Coord.Euler(roll, pitch, yaw);
        Assert.Equal(1, Math.Abs(expected.Zip(actual, (a, b) => a * b).Sum()), 4);
    }

    [Fact] public void ZeroQuaternionBecomesIdentity() => Assert.Equal([0f, 0f, 0f, 1f], Coord.Rotation(new FQuat(0, 0, 0, 0)));

    [Fact] public void SkinningKeepsFourStrongest()
    {
        var index = new ushort[4];
        var weight = new float[4];
        Skinning.Pack([(1, .1f), (2, .3f), (3, .2f), (4, .05f), (5, .25f), (2, .1f)], index, weight);
        Assert.Equal([2, 5, 3, 1], index);
        Assert.Equal(1, weight.Sum(), 5);
        Skinning.Pack([], index, weight);
        Assert.Equal([1f, 0f, 0f, 0f], weight);
    }

    [Fact] public void QuaternionsStayInOneHalfSpace()
    {
        float[] q = [0, 0, 0, 1, 0, 0, 0, -1, 0, 0, 0, 1];
        AnimRules.AlignQuaternions(q);
        Assert.Equal([0f, 0f, 0f, 1f], q[4..8].Select(v => v + 0f));
    }

    [Fact] public void EqualKeysCollapse()
    {
        Assert.Equal([1f, 2f], AnimRules.Collapse([1, 2, 1, 2], 2));
        Assert.Equal(4, AnimRules.Collapse([1, 2, 1, 3], 2).Length);
    }
}
