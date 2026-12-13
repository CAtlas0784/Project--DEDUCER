using System.Text;
using System.Text.Json;
using CUE4Parse.UE4.Assets.Exports.Texture;

namespace Deducer.Media.Tests;

public class FormatTests
{
    internal static MeshData Mesh() => new()
    {
        Name = "m", Kind = "skeletal", Materials = [MaterialReader.Default("a")],
        Lods = [new MeshLod
        {
            Position = [0, 0, 0, 1, 0, 0, 0, 1, 0], Normal = [0, 0, 1, 0, 0, 1, 0, 0, 1], Tangent = [1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1],
            Uvs = [[0, 0, 1, 0, 0, 1]], SkinIndex = new ushort[12], SkinWeight = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0], Index = [0, 1, 2], Sections = [new(0, 0, 3)],
        }],
        Bones = [new("root", -1, [0, 1, 0], [0, 0, 0, 1], [1, 1, 1])],
        Morphs = [new("Lip_Open", "mouth", [2], [0, .5f, 0])],
    };

    [Fact] public void DmdlRoundTrip()
    {
        var file = Mesh().ToDmdl();
        var (json, blob) = Container.Unpack(file, "DMDL");
        Assert.Equal(0, BitConverter.ToInt32(file, 8) % 4);
        var lod = json.GetProperty("lods")[0];
        Assert.Equal(3, lod.GetProperty("vertexCount").GetInt32());
        Assert.Equal(Mesh().Lods[0].Position, Container.Read<float>(blob, lod.GetProperty("position")));
        Assert.Equal([0u, 1u, 2u], Container.Read<uint>(blob, lod.GetProperty("index")));
        Assert.Equal("f32", lod.GetProperty("skinWeight").GetProperty("type").GetString());
        Assert.Equal("mouth", json.GetProperty("morphs")[0].GetProperty("group").GetString());
        Assert.Equal([2u], Container.Read<uint>(blob, json.GetProperty("morphs")[0].GetProperty("index")));
        Assert.Equal([0, .5f, 0], Container.Read<float>(blob, json.GetProperty("morphs")[0].GetProperty("delta")));
        Assert.Equal(1, json.GetProperty("bounds").GetProperty("max")[0].GetSingle());
        Assert.Throws<InvalidDataException>(() => Container.Unpack(file, "DTEX"));
    }

    private static AnimData Clip() => new()
    {
        Name = "c", Duration = 1, Frames = 3, Additive = "none",
        Bones = [new("root", [0, 1, 0, 0, 2, 0, 0, 3, 0], [0, 0, 0, 1], null)], Curves = [new("Lip_Open", [0, 1], [0, 1])],
    };

    [Fact] public void DanmRoundTrip()
    {
        var (json, blob) = Container.Unpack(Clip().ToDanm(), "DANM");
        Assert.Equal(2, json.GetProperty("fps").GetSingle());
        var bone = json.GetProperty("bones")[0];
        Assert.Equal(9, Container.Read<float>(blob, bone.GetProperty("t")).Length);
        Assert.Equal(4, Container.Read<float>(blob, bone.GetProperty("r")).Length);
        Assert.Equal(JsonValueKind.Null, bone.GetProperty("s").ValueKind);
        Assert.Equal([0f, 1f], Container.Read<float>(blob, json.GetProperty("curves")[0].GetProperty("times")));
    }

    [Fact] public void GlbIsConsistent()
    {
        var glb = GltfExport.ToGlb(Mesh(), null, Clip());
        Assert.Equal("glTF", Encoding.ASCII.GetString(glb, 0, 4));
        Assert.Equal(glb.Length, BitConverter.ToInt32(glb, 8));
        var length = BitConverter.ToInt32(glb, 12);
        var json = JsonDocument.Parse(glb.AsMemory(20, length)).RootElement;
        var binary = BitConverter.ToInt32(glb, 20 + length);
        Assert.Equal(binary, json.GetProperty("buffers")[0].GetProperty("byteLength").GetInt32());
        foreach (var v in json.GetProperty("bufferViews").EnumerateArray())
            Assert.True(v.GetProperty("byteOffset").GetInt32() + v.GetProperty("byteLength").GetInt32() <= binary);
        Assert.Equal("Lip_Open", json.GetProperty("meshes")[0].GetProperty("extras").GetProperty("targetNames")[0].GetString());
        Assert.Equal(3, json.GetProperty("animations")[0].GetProperty("channels").GetArrayLength());
    }

    [Theory, InlineData(EPixelFormat.PF_DXT1, "bc1", 8, 8, 32), InlineData(EPixelFormat.PF_BC5, "bc5", 1, 1, 16), InlineData(EPixelFormat.PF_BC7, "bc7", 6, 4, 32),
     InlineData(EPixelFormat.PF_B8G8R8A8, "rgba8", 3, 2, 24)]
    public void MipSizes(EPixelFormat format, string name, int w, int h, int bytes)
    {
        var f = TextureConverter.Format(format)!.Value;
        Assert.Equal((name, bytes), (f.Name, TextureConverter.MipBytes(w, h, f.Bytes, f.Block)));
    }

    [Fact] public void CacheKeepsAndReplacesVersions()
    {
        var dir = Path.Combine(Path.GetTempPath(), "deducer-media-" + Guid.NewGuid().ToString("N"));
        try
        {
            var calls = 0;
            byte[] Make() { calls++; return [1, 2, 3]; }
            var cache = new DiskCache(dir, "one", @"C:\no-such-game");
            cache.GetOrAdd("model", "Path/A", Make);
            Assert.Equal([1, 2, 3], cache.GetOrAdd("model", "path/a", Make));
            Assert.Equal(1, calls);
            Assert.Equal(3, cache.Bytes());

            // Older converter version of the same stamp is cleaned up on open.
            var stale = Path.Combine(dir, "media", "one-v1");
            Directory.CreateDirectory(stale);
            File.WriteAllBytes(Path.Combine(stale, "old.bin"), [9, 9]);
            var reopenedOne = new DiskCache(dir, "one", @"C:\no-such-game");
            Assert.False(Directory.Exists(stale));
            Assert.Equal([1, 2, 3], reopenedOne.GetOrAdd("model", "Path/A", Make));
            Assert.Equal(1, calls);

            // Sibling game stamp coexists without wiping the first stamp's cache.
            var two = new DiskCache(dir, "two", @"C:\no-such-game");
            two.GetOrAdd("model", "Path/A", Make);
            Assert.Equal(2, calls);
            Assert.Equal(6, two.Bytes());
            Assert.Equal([1, 2, 3], new DiskCache(dir, "one", @"C:\no-such-game").GetOrAdd("model", "Path/A", Make));
            Assert.Equal(2, calls);

            Assert.Equal(6, two.Clear());
            Assert.Throws<ArgumentException>(() => new DiskCache(Path.Combine(dir, "x"), "one", dir));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
