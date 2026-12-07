using CUE4Parse.UE4.Assets.Exports.GeometryCache;

namespace Deducer.Media;

/// <summary>
/// A geometry cache decoded for the viewer: <c>"DGC1"</c>, the frame count, then per frame a header (time in
/// seconds, vertex and index counts) and its positions (three.js metres), packed normals (4 signed bytes) and
/// indices (16-bit when the frame has at most 65535 vertices, padded to 4 bytes). Only the first track is read:
/// every cache the game's cutscenes ship is flattened to one.
/// </summary>
public static class GeometryCacheReader
{
    public static byte[] Convert(Packages packages, string path)
    {
        var track = packages.Load(path).GetExports().OfType<UGeometryCacheTrackStreamable>().FirstOrDefault()
            ?? throw new InvalidDataException("not a geometry cache");
        var chunks = track.Chunks ?? [];
        var data = chunks.Select(c => c.BulkData.Data ?? throw new InvalidDataException("geometry cache frame has no data")).ToArray();
        var frames = new GeometryFrame[data.Length];
        Parallel.For(0, data.Length, i => frames[i] = GeometryCacheDecoder.Decode(data[i]));

        var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write("DGC1"u8);
        w.Write(frames.Length);
        for (var i = 0; i < frames.Length; i++)
        {
            var f = frames[i];
            var vertices = f.Positions.Length / 3;
            w.Write(track.Samples is { } samples && i < samples.Length ? samples[i].SampleTime : i / 30f);
            w.Write(vertices);
            w.Write(f.Indices.Length);
            // Unreal (x, y, z) in cm is three (x, z, y) in m. The swap mirrors, which turns Unreal's winding into three's.
            for (var v = 0; v < vertices; v++)
            {
                w.Write(f.Positions[v * 3] / 100f);
                w.Write(f.Positions[v * 3 + 2] / 100f);
                w.Write(f.Positions[v * 3 + 1] / 100f);
            }
            for (var v = 0; v < vertices; v++)
            {
                var n = f.Normals;
                w.Write(n == null ? (byte)0 : n[v * 4]);
                w.Write(n == null ? (byte)127 : n[v * 4 + 2]);
                w.Write(n == null ? (byte)0 : n[v * 4 + 1]);
                w.Write((byte)0);
            }
            if (vertices <= ushort.MaxValue)
            {
                foreach (var index in f.Indices) w.Write((ushort)index);
                if (f.Indices.Length % 2 != 0) w.Write((ushort)0);
            }
            else
                foreach (var index in f.Indices) w.Write(index);
        }
        w.Flush();
        return output.ToArray();
    }
}
