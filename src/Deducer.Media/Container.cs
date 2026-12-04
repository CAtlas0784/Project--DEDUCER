using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Deducer.Media;

/// <summary>Where an array sits in the blob. Count is the number of scalars.</summary>
public sealed record ArrayRef(int Offset, int Count, string Type);

public sealed class BlobBuilder
{
    private readonly MemoryStream _stream = new();

    public ArrayRef Add(ReadOnlySpan<float> data) => Append(data, "f32");
    public ArrayRef Add(ReadOnlySpan<uint> data) => Append(data, "u32");
    public ArrayRef Add(ReadOnlySpan<ushort> data) => Append(data, "u16");
    public ArrayRef Add(ReadOnlySpan<byte> data) => Append(data, "u8");

    public int AddBytes(ReadOnlySpan<byte> data)
    {
        while (_stream.Length % 4 != 0) _stream.WriteByte(0);
        var offset = checked((int)_stream.Length);
        _stream.Write(data);
        return offset;
    }

    private ArrayRef Append<T>(ReadOnlySpan<T> data, string type) where T : struct =>
        new(AddBytes(MemoryMarshal.AsBytes(data)), data.Length, type);

    internal byte[] ToArray() => _stream.ToArray();
}

/// <summary><c>magic[4] | u32 version | u32 jsonLen | json padded to 4 | blob</c>, little endian.</summary>
public static class Container
{
    public const uint Version = 1;
    public const int HeaderBytes = 12;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static byte[] Pack(string magic, object header, BlobBuilder blob)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(header, Json);
        var padded = (json.Length + 3) / 4 * 4;
        var data = blob.ToArray();
        var result = new byte[HeaderBytes + padded + data.Length];
        Encoding.ASCII.GetBytes(magic, result);
        BitConverter.TryWriteBytes(result.AsSpan(4), Version);
        BitConverter.TryWriteBytes(result.AsSpan(8), (uint)padded);
        result.AsSpan(HeaderBytes, padded).Fill((byte)' ');
        json.CopyTo(result, HeaderBytes);
        data.CopyTo(result, HeaderBytes + padded);
        return result;
    }

    public static (JsonElement Json, ReadOnlyMemory<byte> Blob) Unpack(byte[] file, string magic)
    {
        if (file.Length < HeaderBytes || Encoding.ASCII.GetString(file, 0, 4) != magic || BitConverter.ToUInt32(file, 4) != Version)
            throw new InvalidDataException($"not a {magic} file");
        var length = checked((int)BitConverter.ToUInt32(file, 8));
        if (length > file.Length - HeaderBytes) throw new InvalidDataException($"{magic} file is cut short");
        using var doc = JsonDocument.Parse(file.AsMemory(HeaderBytes, length));
        return (doc.RootElement.Clone(), file.AsMemory(HeaderBytes + length));
    }

    public static T[] Read<T>(ReadOnlyMemory<byte> blob, JsonElement arrayRef) where T : struct =>
        MemoryMarshal.Cast<byte, T>(blob.Span.Slice(arrayRef.GetProperty("offset").GetInt32(),
            arrayRef.GetProperty("count").GetInt32() * Marshal.SizeOf<T>())).ToArray();
}
