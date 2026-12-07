namespace Deducer.Media;

/// <summary>One decoded frame of a geometry cache, in Unreal's own space and units.</summary>
public sealed class GeometryFrame
{
    public required uint[] Indices { get; init; }
    /// <summary>x, y, z per vertex, centimetres.</summary>
    public required float[] Positions { get; init; }
    /// <summary>Unreal's packed TangentZ bytes (x, y, z, w) per vertex; null when the stream has none.</summary>
    public byte[]? Normals { get; init; }
    public float[]? Uvs { get; init; }
}

/// <summary>
/// Decoder for the frames of Unreal's <c>GeometryCacheCodecV1</c> (cooked Alembic animation), which CUE4Parse reads
/// but does not decode. Written from the format as UE 5.4 defines it: a header (magic 123–125, payload size, index
/// and vertex counts, batches, bounds, and from 124 on a table of chunk offsets), then a little-endian bit stream
/// holding attribute flags, one canonical Huffman table per attribute (codes of at most 11 bits), and per chunk the
/// streams as running sums of coded differences. Indices are kept per frame: the topology changes.
/// </summary>
public static class GeometryCacheDecoder
{
    private const int MaxCodeLength = 11;

    /// <summary>A Huffman table as a direct lookup on the next 11 bits.</summary>
    private sealed class Table
    {
        private readonly byte[] _symbol = new byte[1 << MaxCodeLength];
        private readonly byte[] _length = new byte[1 << MaxCodeLength];

        public Table(ref Bits bits)
        {
            var count = (int)bits.Read(9);
            if (count > 256) throw new InvalidDataException("geometry cache: Huffman table too large");
            var lengths = new int[count];
            for (var i = 0; i < count; i++) lengths[i] = (int)bits.Read(4);
            // Canonical codes: by length, then by symbol. They are stored bit-reversed, to be read low bit first.
            var code = 0;
            for (var length = 1; length <= MaxCodeLength; length++)
            {
                for (var symbol = 0; symbol < count; symbol++)
                {
                    if (lengths[symbol] != length) continue;
                    var reversed = 0;
                    for (var b = 0; b < length; b++) reversed |= ((code >> b) & 1) << (length - 1 - b);
                    for (var at = reversed; at < 1 << MaxCodeLength; at += 1 << length)
                    {
                        _symbol[at] = (byte)symbol;
                        _length[at] = (byte)length;
                    }
                    code++;
                }
                code <<= 1;
            }
        }

        public int Next(ref Bits bits)
        {
            var peek = bits.Peek(MaxCodeLength);
            var length = _length[peek];
            if (length == 0) throw new InvalidDataException("geometry cache: invalid Huffman code");
            bits.Skip(length);
            return _symbol[peek];
        }

        /// <summary>A signed value: -2…1 as symbols 0…3, else the symbol gives the sign and count of raw bits.</summary>
        public int Value(ref Bits bits)
        {
            var symbol = Next(ref bits);
            if (symbol < 4) return symbol - 2;
            var raw = (symbol - 2) >> 1;
            var high = unchecked((int)((uint)((symbol & 1) != 0 ? -2 : 1) << raw));
            return unchecked((int)bits.Read(raw) + high);
        }
    }

    private ref struct Bits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private long _at;

        public uint Peek(int count)
        {
            var first = (int)(_at >> 3);
            ulong window = 0;
            for (var i = 0; i < 8 && first + i < _data.Length; i++) window |= (ulong)_data[first + i] << (8 * i);
            return (uint)((window >> (int)(_at & 7)) & ((1UL << count) - 1));
        }

        public void Skip(int count) => _at += count;

        public uint Read(int count)
        {
            var value = Peek(count);
            _at += count;
            return value;
        }

        public float Float() => BitConverter.UInt32BitsToSingle(Read(32));
    }

    private sealed record Tables(Table? Index, Table Position, Table? Imported, Table? Color, Table? TangentX, Table? TangentZ, Table? Uv, Table? Motion);

    public static GeometryFrame Decode(byte[] chunk)
    {
        using var reader = new BinaryReader(new MemoryStream(chunk, false));
        var magic = reader.ReadUInt32();
        if (magic is < 123 or > 125) throw new InvalidDataException($"geometry cache: unknown frame format {magic}");
        var payloadSize = reader.ReadInt32();
        var indexCount = reader.ReadInt32();
        var vertexCount = reader.ReadInt32();
        var batches = reader.ReadInt32();
        reader.BaseStream.Seek(batches * 12L + 25, SeekOrigin.Current); // batches, then the bounds (6 floats, 1 byte)
        var offsets = Array.Empty<int>();
        if (magic > 123)
        {
            offsets = new int[reader.ReadInt32()];
            for (var i = 0; i < offsets.Length; i++) offsets[i] = reader.ReadInt32();
        }
        var start = (int)reader.BaseStream.Position;
        if (indexCount is < 0 or > 12_000_000 || vertexCount is < 0 or > 4_000_000 || start + payloadSize > chunk.Length)
            throw new InvalidDataException("geometry cache: frame header does not fit its data");

        var payload = chunk.AsSpan(start, payloadSize);
        var bits = new Bits(payload);
        var tangentX = bits.Read(1) == 1;
        var tangentZ = bits.Read(1) == 1;
        var uv = bits.Read(1) == 1;
        var color = bits.Read(1) == 1;
        var motion = bits.Read(1) == 1;
        var imported = magic >= 125 && bits.Read(1) == 1;
        bits.Skip(2); // constant UVs, constant colours
        var constantIndices = bits.Read(1) == 1;
        if (constantIndices) throw new InvalidDataException("geometry cache: frames sharing one index buffer are not supported");

        var tables = new Tables(
            new Table(ref bits), new Table(ref bits), imported ? new Table(ref bits) : null, color ? new Table(ref bits) : null,
            tangentX ? new Table(ref bits) : null, tangentZ ? new Table(ref bits) : null, uv ? new Table(ref bits) : null,
            motion ? new Table(ref bits) : null);

        var frame = new GeometryFrame
        {
            Indices = new uint[indexCount],
            Positions = new float[vertexCount * 3],
            Normals = tangentZ ? new byte[vertexCount * 4] : null,
            Uvs = uv ? new float[vertexCount * 2] : null,
        };
        if (offsets.Length == 0)
        {
            Streams(ref bits, tables, frame, 0, indexCount, 0, vertexCount);
            return frame;
        }
        for (var c = 0; c < offsets.Length; c++)
        {
            var firstIndex = c * (indexCount / offsets.Length);
            var firstVertex = c * (vertexCount / offsets.Length);
            var last = c + 1 == offsets.Length;
            var part = new Bits(payload[offsets[c]..]);
            Streams(ref part, tables, frame, firstIndex, last ? indexCount - firstIndex : indexCount / offsets.Length,
                firstVertex, last ? vertexCount - firstVertex : vertexCount / offsets.Length);
        }
        return frame;
    }

    private static void Streams(ref Bits bits, Tables t, GeometryFrame frame, int firstIndex, int indices, int firstVertex, int vertices)
    {
        uint index = 0;
        for (var i = 0; i < indices; i++) frame.Indices[firstIndex + i] = index += unchecked((uint)t.Index!.Value(ref bits));
        if (vertices == 0) return;

        var precision = bits.Float();
        int tx = (int)bits.Read(32), ty = (int)bits.Read(32), tz = (int)bits.Read(32);
        int x = 0, y = 0, z = 0;
        for (var i = firstVertex; i < firstVertex + vertices; i++)
        {
            x += t.Position.Value(ref bits);
            y += t.Position.Value(ref bits);
            z += t.Position.Value(ref bits);
            frame.Positions[i * 3] = (x + tx) * precision;
            frame.Positions[i * 3 + 1] = (y + ty) * precision;
            frame.Positions[i * 3 + 2] = (z + tz) * precision;
        }
        if (t.Imported != null)
            for (var i = 0; i < vertices; i++) t.Imported.Value(ref bits);
        if (t.Color != null)
            for (var i = 0; i < vertices; i++)
                if (bits.Read(1) == 0)
                    for (var c = 0; c < 4; c++) t.Color.Value(ref bits);
        if (t.TangentX != null) Packed(ref bits, t.TangentX, null, firstVertex, vertices);
        if (t.TangentZ != null) Packed(ref bits, t.TangentZ, frame.Normals, firstVertex, vertices);
        if (t.Uv != null)
        {
            var quantizationBits = (int)bits.Read(32);
            var step = MathF.Max(bits.Float(), bits.Float()) / MathF.Pow(2f, quantizationBits);
            int u = 0, v = 0;
            for (var i = firstVertex; i < firstVertex + vertices; i++)
            {
                u += t.Uv.Value(ref bits);
                v += t.Uv.Value(ref bits);
                frame.Uvs![i * 2] = u * step;
                frame.Uvs[i * 2 + 1] = v * step;
            }
        }
        // Motion vectors follow; nothing here draws motion blur.
    }

    /// <summary>A packed tangent stream: four bytes per vertex, each a running (wrapping) sum from 128.</summary>
    private static void Packed(ref Bits bits, Table table, byte[]? into, int firstVertex, int vertices)
    {
        Span<byte> value = [128, 128, 128, 128];
        for (var i = firstVertex; i < firstVertex + vertices; i++)
            for (var c = 0; c < 4; c++)
            {
                value[c] += (byte)table.Next(ref bits);
                if (into != null) into[i * 4 + c] = value[c];
            }
    }
}
