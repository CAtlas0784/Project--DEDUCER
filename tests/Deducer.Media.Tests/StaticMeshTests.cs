namespace Deducer.Media.Tests;

public class StaticMeshTests
{
    // Two triangles facing Unreal +Z. Unreal's front faces are clockwise in its left-handed space.
    private static readonly float[][] Points = [[0, 0, 0], [100, 0, 0], [0, 200, 0], [100, 200, 0]];
    private static readonly ushort[] Index = [0, 2, 1, 1, 2, 3];

    private static byte[] Geometry(Action<BinaryWriter>? tail = null, ushort badIndex = 0, bool wide = false)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        void Strip() { w.Write((byte)5); w.Write((byte)0); }
        Strip();
        w.Write(12); w.Write(4); w.Write(12); w.Write(4);
        foreach (var p in Points) foreach (var v in p) w.Write(v);
        Strip();
        w.Write(1); w.Write(4); w.Write(0); w.Write(0);
        w.Write(8); w.Write(4);
        for (var i = 0; i < 4; i++) { w.Write(new byte[] { 127, 0, 0, 127 }); w.Write(new byte[] { 0, 0, 127, 127 }); }
        w.Write(4); w.Write(4);
        for (var i = 0; i < 4; i++) { w.Write((Half)(i * 0.25f)); w.Write((Half)0.5f); }
        Strip();
        w.Write(0); w.Write(0);
        var index = Index.ToArray();
        if (badIndex > 0) index[0] = badIndex;
        w.Write(wide ? 1 : 0); w.Write(1); w.Write(index.Length * (wide ? 4 : 2));
        foreach (var i in index) if (wide) w.Write((uint)i); else w.Write(i);
        w.Write(0);
        for (var b = 0; b < 3; b++) { w.Write(0); w.Write(1); w.Write(0); w.Write(0); }
        tail?.Invoke(w);
        return ms.ToArray();
    }

    private static byte[] Package(byte[] geometry, bool inlined, int vertices = 4, int junk = 37)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        for (var i = 0; i < junk; i++) w.Write((byte)(i * 7 % 251));
        w.Write(1);
        w.Write((byte)5); w.Write((byte)0);
        w.Write(1);
        foreach (var v in new[] { 0, 0, 2, 0, 3 }) w.Write(v);
        for (var i = 0; i < 5; i++) w.Write(1);
        w.Write(0f); w.Write(0); w.Write(inlined ? 1 : 0); w.Write(0);
        if (inlined) w.Write(geometry);
        else
        {
            w.Write(0); w.Write(2); w.Write(0);
            w.Write(1); w.Write(vertices); w.Write(0); w.Write(0);
            w.Write(12); w.Write(vertices); w.Write(0); w.Write(0);
            w.Write(new byte[40 + 24]);
        }
        w.Write(new byte[12]);
        w.Write(new byte[16]);
        // Two material slots.
        w.Write(2);
        foreach (var slot in new[] { -3, -1 })
        {
            w.Write(slot); w.Write(5); w.Write(0); w.Write(1); w.Write(0);
            for (var f = 0; f < 4; f++) w.Write(f * 10f);
        }
        return ms.ToArray();
    }

    private static void Samplers(BinaryWriter w) { for (var i = 0; i < 2; i++) { w.Write(0); w.Write(0); w.Write(0f); } }

    private static void AssertMesh(StaticMeshLods read)
    {
        var lod = Assert.Single(read.Lods);
        Assert.Equal(4, lod.VertexCount);
        Assert.Equal([1f, 0f, 2f], lod.Position[9..12]);
        Assert.Equal([0f, 1f, 0f], lod.Normal[..3]);
        Assert.Equal(0.25f, lod.Uvs[0][2]);
        Assert.Equal(1, Winding.OutwardShare(lod));
        Assert.Equal(new MeshSection(0, 0, 6), Assert.Single(lod.Sections));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void ReadsStreamedLod(bool wide)
    {
        var geometry = Geometry(wide: wide);
        AssertMesh(StaticMeshReader.Read(Package(geometry, false), 0, i => i == 0 ? geometry : null));
    }

    [Fact]
    public void ReadsInlinedLodAndMaterialSlots()
    {
        var package = Package(Geometry(Samplers), true);
        var read = StaticMeshReader.Read(package, 0, _ => null);
        AssertMesh(read);
        Assert.Equal([-3, -1], StaticMeshReader.ReadMaterialSlots(package, read.End, 4, 10));
        Assert.Empty(StaticMeshReader.ReadMaterialSlots(package, read.End, 1, 10));
    }

    [Fact] public void RejectsIndexOutsideTheVertices()
    {
        var geometry = Geometry(badIndex: 9);
        Assert.Throws<StaticMeshFormatException>(() => StaticMeshReader.Read(Package(geometry, false), 0, _ => geometry));
    }

    [Fact] public void RejectsHeaderThatDisagreesWithBulk()
    {
        var geometry = Geometry();
        Assert.Throws<StaticMeshFormatException>(() => StaticMeshReader.Read(Package(geometry, false, vertices: 5), 0, _ => geometry));
    }

    [Fact] public void MissingBulkIsReported() =>
        Assert.Contains("missing", Assert.Throws<StaticMeshFormatException>(() => StaticMeshReader.Read(Package(Geometry(), false), 0, _ => null)).Message);

    [Fact] public void LodsThatAreNotShippedAreReported() =>
        Assert.Contains("shipped", Assert.Throws<StaticMeshFormatException>(() => StaticMeshReader.Read(Package(Geometry(), false), 0, _ => [])).Message);

    [Fact] public void RandomBytesNeverParse()
    {
        var noise = new byte[4096];
        new Random(5).NextBytes(noise);
        Assert.Throws<StaticMeshFormatException>(() => StaticMeshReader.Read(noise, 0, _ => null));
    }
}
