using System.Buffers.Binary;
using System.Text;

namespace Deducer.Core.Video;

/// <param name="Time">In IVF time units: seconds = Time * Scale / Rate.</param>
public readonly record struct VideoFrame(long Time, ReadOnlyMemory<byte> Data);

public sealed record IvfStream(int Width, int Height, uint Rate, uint Scale, IReadOnlyList<VideoFrame> Frames)
{
    public double Seconds(long time) => (double)time * Scale / Rate;
    public double Fps => (double)Rate / Scale;
    public double Duration => Frames.Count == 0 ? 0 : Seconds(Frames[^1].Time + 1);
}

public static class UsmDemuxer
{
    /// <summary>Stream payload of every video chunk, in file order.</summary>
    public static byte[] VideoPayload(ReadOnlySpan<byte> usm)
    {
        if (!usm.StartsWith("CRID"u8)) throw new InvalidDataException("not a USM file");
        using var video = new MemoryStream(usm.Length);
        while (usm.Length >= 8)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(usm[4..]);
            if (size < 8 || size > usm.Length - 8) throw new InvalidDataException("USM chunk is truncated");
            var body = usm.Slice(8, (int)size);
            // body: 0, payload offset, u16 padding, channel, 0, 0, type (0 = stream data)
            int from = body[1], to = body.Length - BinaryPrimitives.ReadUInt16BigEndian(body[2..]);
            if (usm.StartsWith("@SFV"u8) && (body[7] & 3) == 0 && body[4] == 0)
            {
                if (from > to) throw new InvalidDataException("USM chunk has a bad payload range");
                video.Write(body[from..to]);
            }
            usm = usm[(8 + (int)size)..];
        }
        if (!usm.IsEmpty) throw new InvalidDataException("USM chunk is truncated");
        return video.ToArray();
    }

    /// <summary>Splits an IVF stream into VP9 packets.</summary>
    public static IvfStream ParseIvf(byte[] data)
    {
        var s = data.AsSpan();
        if (s.Length < 32 || !s.StartsWith("DKIF"u8)) throw new InvalidDataException("the video stream is not IVF");
        if (!s[8..12].SequenceEqual("VP90"u8)) throw new InvalidDataException($"unsupported codec {Encoding.ASCII.GetString(s[8..12])}");
        int at = BinaryPrimitives.ReadUInt16LittleEndian(s[6..]);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(s[12..]), height = BinaryPrimitives.ReadUInt16LittleEndian(s[14..]);
        uint rate = BinaryPrimitives.ReadUInt32LittleEndian(s[16..]), scale = BinaryPrimitives.ReadUInt32LittleEndian(s[20..]);
        if (at < 32 || rate == 0 || scale == 0) throw new InvalidDataException("bad IVF header");
        var frames = new List<VideoFrame>();
        while (at < data.Length)
        {
            if (data.Length - at < 12) throw new InvalidDataException("IVF frame header is truncated");
            var size = BinaryPrimitives.ReadUInt32LittleEndian(s[at..]);
            var time = BinaryPrimitives.ReadInt64LittleEndian(s[(at + 4)..]);
            at += 12;
            if (size > data.Length - at) throw new InvalidDataException("IVF frame is truncated");
            if (time < 0 || frames.Count > 0 && time < frames[^1].Time) throw new InvalidDataException("IVF times go backwards");
            frames.Add(new VideoFrame(time, data.AsMemory(at, (int)size)));
            at += (int)size;
        }
        return new IvfStream(width, height, rate, scale, frames);
    }
}
