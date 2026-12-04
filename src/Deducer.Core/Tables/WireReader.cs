using System.Buffers.Binary;

namespace Deducer.Core.Tables;

/// <summary>Protobuf wire format over a span.</summary>
internal ref struct WireReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _at;

    public readonly bool AtEnd => _at >= _data.Length;

    public ulong Varint()
    {
        ulong v = 0;
        for (var shift = 0; shift < 70; shift += 7)
        {
            var b = Take(1)[0];
            v |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80) return v;
        }
        throw new FormatException("varint is too long");
    }

    public (int Field, int Wire) Tag()
    {
        var tag = Varint();
        if (tag >> 3 is 0 or > 536870911) throw new FormatException("invalid field number");
        return ((int)(tag >> 3), (int)(tag & 7));
    }

    public ReadOnlySpan<byte> Take(int n)
    {
        if (n > _data.Length - _at) throw new FormatException("truncated value");
        var part = _data.Slice(_at, n);
        _at += n;
        return part;
    }

    public ReadOnlySpan<byte> Bytes() => Take((int)Math.Min(Varint(), int.MaxValue));
    public uint Fixed32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public ulong Fixed64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

    public ReadOnlySpan<byte> SkipRaw(int wire)
    {
        var start = _at;
        switch (wire)
        {
            case 0: Varint(); break;
            case 1: Take(8); break;
            case 2: Bytes(); break;
            case 5: Take(4); break;
            default: throw new FormatException($"unsupported wire type {wire}");
        }
        return _data[start.._at];
    }
}
