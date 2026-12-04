using Newtonsoft.Json.Linq;

namespace Deducer.Media.Tests;

public sealed class Round3InspectorTests
{
    [Fact]
    public void StaticMeshReader_accepts_meshes_with_more_than_128_sections()
    {
        // Previously MaxSections = 128 rejected Alley01 (192), Alley02 (720), AlleyNew (688).
        const int sectionCount = 200;
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);

        // LOD count = 1, global flags = 0, class flags = 0
        w.Write(1);
        w.Write((byte)0);
        w.Write((byte)0);
        w.Write(sectionCount);
        for (var i = 0; i < sectionCount; i++)
        {
            w.Write(i);       // Material index (tests dynamic matLimit >= MaxSections when materials = 0)
            w.Write(0);       // First index
            w.Write(2);       // Num triangles
            w.Write(0);       // Min vertex
            w.Write(3);       // Max vertex
            for (var b = 0; b < 5; b++) w.Write(1);
        }

        // MaxDeviation, bCookedOut, bInlined = true, bHasRayTracing
        w.Write(0f);
        w.Write(0);
        w.Write(1);
        w.Write(0);

        // Minimal valid geometry (4 vertices, 2 triangles = 6 uint16 indices)
        float[][] pts = [[0, 0, 0], [100, 0, 0], [0, 200, 0], [100, 200, 0]];
        ushort[] idx = [0, 2, 1, 1, 2, 3];
        void Strip() { w.Write((byte)5); w.Write((byte)0); }
        Strip();
        w.Write(12); w.Write(4); w.Write(12); w.Write(4);
        foreach (var p in pts) foreach (var v in p) w.Write(v);
        Strip();
        w.Write(1); w.Write(4); w.Write(0); w.Write(0);
        w.Write(8); w.Write(4);
        for (var i = 0; i < 4; i++) { w.Write(new byte[] { 127, 0, 0, 127 }); w.Write(new byte[] { 0, 0, 127, 127 }); }
        w.Write(4); w.Write(4);
        for (var i = 0; i < 4; i++) { w.Write((Half)(i * 0.25f)); w.Write((Half)0.5f); }
        Strip();
        w.Write(0); w.Write(0);
        w.Write(0); w.Write(1); w.Write(idx.Length * 2);
        foreach (var v in idx) w.Write(v);
        w.Write(0);
        for (var b = 0; b < 3; b++) { w.Write(0); w.Write(1); w.Write(0); w.Write(0); }
        w.Write(new byte[(sectionCount + 1) * 16 + 32]);

        var read = StaticMeshReader.Read(ms.ToArray(), 0, _ => null, materials: 0);
        var lod = Assert.Single(read.Lods);
        Assert.Equal(sectionCount, lod.Sections.Length);
        Assert.Equal(199, lod.Sections[^1].Material);
    }

    [Fact]
    public void AssetInspector_extracts_curve_vector_indexed_channels_and_color_hex()
    {
        var vectorProps = JObject.Parse("""
        {
          "FloatCurves": {
            "Keys": [
              { "Time": 0.0, "Value": 1.0, "InterpMode": "RCIM_Linear" },
              { "Time": 1.0, "Value": 5.0, "InterpMode": "RCIM_Cubic" }
            ]
          },
          "FloatCurves[1]": {
            "Keys": [
              { "Time": 0.0, "Value": -2.5, "InterpMode": "RCIM_Linear" }
            ]
          },
          "FloatCurves[2]": {
            "Keys": [
              { "Time": 0.5, "Value": 10.0, "InterpMode": "RCIM_Constant" }
            ]
          }
        }
        """);

        var channels = AssetInspector.ExtractCurveChannels(vectorProps, "CurveVector");
        Assert.Equal(3, channels.Count);
        Assert.Equal("X", channels[0].Name);
        Assert.Equal(2, channels[0].Keys.Count);
        Assert.Equal("Y", channels[1].Name);
        Assert.Equal(-2.5, channels[1].Keys[0].Value);
        Assert.Equal("Z", channels[2].Name);
        Assert.Equal(10.0, channels[2].Keys[0].Value);

        Assert.Equal("#FFFFFF", AssetInspector.ToSrgbHex(1f, 1f, 1f));
        Assert.Equal("#000000", AssetInspector.ToSrgbHex(0f, 0f, 0f));
    }
}
