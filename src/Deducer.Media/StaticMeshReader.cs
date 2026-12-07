using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Deducer.Media;

public sealed class StaticMeshFormatException(string message) : Exception(message);

/// <param name="End">First byte after the LOD array.</param>
/// <param name="ScreenSize">RenderData.ScreenSize (8 values, one per LOD number), or null when not found.</param>
public sealed record StaticMeshLods(IReadOnlyList<MeshLod> Lods, int End, int Declared, float[]? ScreenSize = null);

/// <summary>
/// Reads this game's static mesh LODs from raw package bytes. The bytes before the LOD array vary in length,
/// so every offset is tried and a candidate counts only when all its LODs parse and agree with each other.
/// </summary>
public static class StaticMeshReader
{
    private const int MaxLods = 8, MaxSections = 2048, RtHeaderBytes = 24;

    /// <param name="bulk">Returns the bytes of a bulk data entry, empty when it is not shipped, or null when it does not exist or cannot be read.</param>
    /// <param name="materials">Number of material slots, used to reject false matches. 0 = unknown.</param>
    public static StaticMeshLods Read(ReadOnlySpan<byte> package, int start, Func<int, byte[]?> bulk, int materials = 0)
    {
        var why = "no LOD array found";
        for (var pos = start; pos + 24 < package.Length; pos++)
        {
            var count = BinaryPrimitives.ReadInt32LittleEndian(package[pos..]);
            if (count is < 1 or > MaxLods || !LooksLikeLod(package, pos + 4, materials)) continue;
            try
            {
                var reader = new Cursor(package, pos + 4);
                var lods = new List<MeshLod>();
                var headers = 0;
                for (var i = 0; i < count; i++)
                {
                    var lod = ReadLod(ref reader, bulk, materials, i);
                    headers++;
                    if (lod != null) lods.Add(lod);
                }
                if (lods.Count > 0) return new StaticMeshLods(lods, reader.Position, count, ReadScreenSizes(package, reader.Position, count));
                if (headers == count) why = "no LOD is shipped";
            }
            catch (StaticMeshFormatException e) { why = e.Message; }
        }
        throw new StaticMeshFormatException(why);
    }

    /// <summary>
    /// Import index of each material slot (negative, 0 = none). The slot array sits near the end of the render data:
    /// count, then material index, slot name (8), initialised, overridden, 4 UV densities. The last consistent match wins.
    /// </summary>
    public static int[] ReadMaterialSlots(ReadOnlySpan<byte> package, int start, int imports, int names)
    {
        const int size = 36;
        for (var pos = package.Length - 4 - size; pos >= start; pos--)
        {
            var count = BinaryPrimitives.ReadInt32LittleEndian(package[pos..]);
            if (count is < 1 or > MaxSections || pos + 4 + (long)count * size > package.Length) continue;
            var slots = new int[count];
            var ok = true;
            for (var i = 0; i < count && ok; i++)
            {
                var d = package.Slice(pos + 4 + i * size, size);
                int Int(ReadOnlySpan<byte> s, int at) => BinaryPrimitives.ReadInt32LittleEndian(s[at..]);
                slots[i] = Int(d, 0);
                ok = slots[i] >= -imports && slots[i] <= 0 && Int(d, 4) >= 0 && Int(d, 4) < names && Int(d, 8) is >= 0 and < 100_000
                     && Int(d, 12) is 0 or 1 && Int(d, 16) is 0 or 1;
                for (var f = 0; f < 4 && ok; f++)
                    ok = BinaryPrimitives.ReadSingleLittleEndian(d[(20 + f * 4)..]) is >= 0 and < 1e7f;
            }
            if (ok && slots.Any(s => s != 0)) return slots;
        }
        return [];
    }

    /// <summary>UStaticMesh.MinLOD (an FPerPlatformInt): the lowest LOD the game draws, 0 when not set.</summary>
    public static int MinLod(CUE4Parse.UE4.Assets.Exports.UObject mesh)
    {
        var value = mesh.Properties.FirstOrDefault(p => p.Name.Text == "MinLOD")?.Tag?.GenericValue;
        if (value == null) return 0;
        if (value is int i) return Math.Max(0, i);
        var t = value.GetType();
        var d = t.GetProperty("Default")?.GetValue(value) ?? t.GetField("Default")?.GetValue(value);
        if (d == null && value is CUE4Parse.UE4.Assets.Objects.FScriptStruct ss) d = ss.StructType?.GetType().GetProperty("Default")?.GetValue(ss.StructType) ?? ss.StructType?.GetType().GetField("Default")?.GetValue(ss.StructType);
        return d is int n ? Math.Max(0, n) : 0;
    }

    /// <summary>
    /// RenderData.ScreenSize: after the LODs, distance fields and bounds, the cooked render data holds 8
    /// FPerPlatformFloat (bCooked int32 = 1, float). The bytes in between vary, so the first run of 8 pairs whose
    /// first <paramref name="declared"/> values fall strictly in (0, 16] and whose rest are 0 is taken.
    /// </summary>
    public static float[]? ReadScreenSizes(ReadOnlySpan<byte> d, int start, int declared)
    {
        const int Max = 8, Pair = 8;
        if (declared is < 1 or > Max) return null;
        for (var pos = start; pos + Max * Pair <= d.Length; pos++)
        {
            var sizes = new float[Max];
            var ok = true;
            for (var i = 0; i < Max && ok; i++)
            {
                ok = BinaryPrimitives.ReadInt32LittleEndian(d[(pos + i * Pair)..]) == 1;
                sizes[i] = BinaryPrimitives.ReadSingleLittleEndian(d[(pos + i * Pair + 4)..]);
                ok = ok && (i < declared
                    ? sizes[i] is > 0 and <= 16 && (i == 0 || sizes[i] < sizes[i - 1])
                    : sizes[i] == 0);
            }
            if (ok) return sizes;
        }
        return null;
    }

    private static bool LooksLikeLod(ReadOnlySpan<byte> d, int pos, int materials)
    {
        if (pos + 46 > d.Length || d[pos] > 7 || d[pos + 1] > 15) return false;
        var sections = BinaryPrimitives.ReadInt32LittleEndian(d[(pos + 2)..]);
        if (sections is < 1 or > MaxSections) return false;
        var matLimit = materials > 0 ? materials : MaxSections;
        var material = BinaryPrimitives.ReadInt32LittleEndian(d[(pos + 6)..]);
        var first = BinaryPrimitives.ReadInt32LittleEndian(d[(pos + 10)..]);
        return material >= 0 && material < matLimit && first >= 0 && first < 1 << 28;
    }

    private readonly record struct Section(int Material, int First, int Triangles, int MinVertex, int MaxVertex);

    private static MeshLod? ReadLod(ref Cursor r, Func<int, byte[]?> bulk, int materials, int source)
    {
        var global = r.Byte();
        var cls = r.Byte();
        Check(global <= 7 && cls <= 15, "strip flags");
        var sections = new Section[r.Count(MaxSections, 40)];
        var matLimit = materials > 0 ? materials : MaxSections;
        for (var i = 0; i < sections.Length; i++)
        {
            sections[i] = new Section(r.Int(), r.Int(), r.Int(), r.Int(), r.Int());
            var s = sections[i];
            Check(s.Material >= 0 && s.Material < matLimit, "section material");
            Check(s.First >= 0 && s.Triangles >= 0 && s.MinVertex >= 0 && s.MaxVertex >= s.MinVertex, "section range");
            for (var b = 0; b < 5; b++) r.Bool();
        }
        Check(float.IsFinite(r.Float()), "max deviation");
        var cookedOut = r.Bool();
        var inlined = r.Bool();
        if ((global & 2) != 0 || cookedOut) return null;
        var rayTracing = r.Bool();
        Geometry geometry;
        if (inlined)
        {
            geometry = ReadGeometry(ref r);
            SkipTail(ref r, sections.Length, rayTracing);
        }
        else
        {
            var index = r.Int();
            r.Skip(8); // depth-only triangle count, packed flags
            int uvs = r.Int(), vertices = r.Int();
            r.Bool();
            r.Bool();
            Check(uvs is >= 0 and <= 8 && vertices > 0, "vertex metadata");
            Check(r.Int() == 12 && r.Int() == vertices, "position metadata");
            r.Skip(8 + 5 * 8 + RtHeaderBytes);
            var data = bulk(index) ?? throw new StaticMeshFormatException("bulk data is missing");
            if (data.Length == 0)
            {
                // The LOD is declared but its data is not shipped.
                r.Skip(12);
                return null;
            }
            var inner = new Cursor(data, 0);
            geometry = ReadGeometry(ref inner);
            Check(geometry.VertexCount == vertices && geometry.Uvs.Length == uvs, "header and bulk data disagree");
        }
        r.Skip(12);
        return Build(geometry, sections, source);
    }

    private sealed record Geometry(int VertexCount, float[] Position, byte[] Tangents, bool HighTangents, float[][] Uvs, byte[]? Color, uint[] Index);

    private static Geometry ReadGeometry(ref Cursor r)
    {
        r.Skip(2);
        int stride = r.Int(), vertices = r.Int();
        Check(stride == 12 && vertices > 0, "position buffer");
        var position = MemoryMarshal.Cast<byte, float>(r.BulkArray(12, vertices)).ToArray();

        r.Skip(2);
        int uvCount = r.Int(), vertices2 = r.Int();
        bool fullUv = r.Bool(), highTangents = r.Bool();
        Check(vertices2 == vertices && uvCount is >= 0 and <= 8, "vertex buffer");
        var tangents = r.BulkArray(highTangents ? 16 : 8, vertices).ToArray();
        var rawUv = r.BulkArray(fullUv ? 8 : 4, vertices * uvCount);
        var uvs = new float[uvCount][];
        for (var c = 0; c < uvCount; c++)
        {
            uvs[c] = new float[vertices * 2];
            for (var v = 0; v < vertices * 2; v++)
            {
                var slot = (v / 2 * uvCount + c) * 2 + v % 2;
                uvs[c][v] = fullUv
                    ? BinaryPrimitives.ReadSingleLittleEndian(rawUv[(slot * 4)..])
                    : (float)BinaryPrimitives.ReadHalfLittleEndian(rawUv[(slot * 2)..]);
            }
        }

        r.Skip(2);
        int colorStride = r.Int(), colors = r.Int();
        byte[]? color = null;
        if (colors > 0)
        {
            Check(colorStride == 4, "color buffer");
            var raw = r.BulkArray(4, colors);
            // A single colour may be shared by the whole mesh.
            if (colors == vertices)
            {
                color = raw.ToArray();
                for (var i = 0; i < color.Length; i += 4) (color[i], color[i + 2]) = (color[i + 2], color[i]);
            }
        }

        var is32 = r.Bool();
        var bytes = r.BulkArray(1, -1);
        r.Bool();
        uint[] index = is32
            ? MemoryMarshal.Cast<byte, uint>(bytes).ToArray()
            : Array.ConvertAll(MemoryMarshal.Cast<byte, ushort>(bytes).ToArray(), x => (uint)x);
        foreach (var i in index) Check(i < vertices, "index out of range");
        // Reversed, depth-only and reversed depth-only copies.
        for (var i = 0; i < 3; i++)
        {
            r.Bool();
            r.BulkArray(1, -1);
            r.Bool();
        }
        return new Geometry(vertices, position, tangents, highTangents, uvs, color, index);
    }

    private static void SkipTail(ref Cursor r, int sections, bool rayTracing)
    {
        if (rayTracing)
        {
            r.Skip(RtHeaderBytes);
            r.BulkArray(0, -1);
        }
        for (var i = 0; i <= sections; i++)
        {
            r.Skip(r.Count(1 << 24, 4) * 4);
            r.Skip(r.Count(1 << 24, 4) * 4);
            r.Skip(4);
        }
    }

    private static MeshLod Build(Geometry g, Section[] sections, int source)
    {
        var n = g.VertexCount;
        float[] position = new float[n * 3], normal = new float[n * 3], tangent = new float[n * 4];
        for (var i = 0; i < n; i++)
        {
            for (var k = 0; k < 3; k++) Check(float.IsFinite(g.Position[i * 3 + k]), "position is not a number");
            position[i * 3] = g.Position[i * 3] / 100f;
            position[i * 3 + 1] = g.Position[i * 3 + 2] / 100f;
            position[i * 3 + 2] = g.Position[i * 3 + 1] / 100f;
            Packed(g, i, 0, out var tx, out var ty, out var tz, out _);
            Packed(g, i, 1, out var nx, out var ny, out var nz, out var sign);
            VectorMath.Normalize(ref nx, ref ny, ref nz, 2);
            VectorMath.Normalize(ref tx, ref ty, ref tz, 0);
            (normal[i * 3], normal[i * 3 + 1], normal[i * 3 + 2]) = (nx, nz, ny);
            (tangent[i * 4], tangent[i * 4 + 1], tangent[i * 4 + 2], tangent[i * 4 + 3]) = (tx, tz, ty, Coord.TangentSign(sign));
        }
        var parts = new MeshSection[sections.Length];
        for (var i = 0; i < sections.Length; i++)
        {
            Check(sections[i].First + (long)sections[i].Triangles * 3 <= g.Index.Length, "section is outside the index buffer");
            parts[i] = new MeshSection(sections[i].Material, sections[i].First, sections[i].Triangles * 3);
        }
        return new MeshLod { Position = position, Normal = normal, Tangent = tangent, Uvs = g.Uvs, Color = g.Color, Index = g.Index, Sections = parts, Source = source };
    }

    private static void Packed(Geometry g, int vertex, int which, out float x, out float y, out float z, out float w)
    {
        if (g.HighTangents)
        {
            var d = MemoryMarshal.Cast<byte, short>(g.Tangents.AsSpan(vertex * 16 + which * 8, 8));
            (x, y, z, w) = (d[0] / 32767f, d[1] / 32767f, d[2] / 32767f, d[3] / 32767f);
        }
        else
        {
            var d = MemoryMarshal.Cast<byte, sbyte>(g.Tangents.AsSpan(vertex * 8 + which * 4, 4));
            (x, y, z, w) = (d[0] / 127f, d[1] / 127f, d[2] / 127f, d[3] / 127f);
        }
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new StaticMeshFormatException("bad " + what);
    }

    private ref struct Cursor(ReadOnlySpan<byte> data, int position)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position = position;
        public readonly int Position => _position;

        private ReadOnlySpan<byte> Take(long bytes)
        {
            if (bytes < 0 || _position + bytes > _data.Length) throw new StaticMeshFormatException("bad length");
            var slice = _data.Slice(_position, (int)bytes);
            _position += (int)bytes;
            return slice;
        }

        public void Skip(int bytes) => Take(bytes);
        public byte Byte() => Take(1)[0];
        public int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public float Float() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));

        public bool Bool()
        {
            var v = Int();
            if (v is not (0 or 1)) throw new StaticMeshFormatException("bad boolean");
            return v == 1;
        }

        public int Count(int max, int size)
        {
            var n = Int();
            if (n < 0 || n > max || (long)n * size > _data.Length - _position) throw new StaticMeshFormatException("bad count");
            return n;
        }

        /// <summary>Element size and count, then the data. Pass 0 / -1 to accept any size / count.</summary>
        public ReadOnlySpan<byte> BulkArray(int size, int count)
        {
            int s = Int(), n = Int();
            if (n < 0 || s < 0 || (size > 0 && s != size) || (count >= 0 && n != count)) throw new StaticMeshFormatException("bad array header");
            return Take((long)s * n);
        }
    }
}

internal static class VectorMath
{
    /// <summary>Makes the vector unit length; a zero vector becomes the given axis.</summary>
    public static void Normalize(ref float x, ref float y, ref float z, int axis)
    {
        var length = MathF.Sqrt(x * x + y * y + z * z);
        if (length > 1e-6f) (x, y, z) = (x / length, y / length, z / length);
        else (x, y, z) = (axis == 0 ? 1 : 0, 0, axis == 2 ? 1 : 0);
    }
}
