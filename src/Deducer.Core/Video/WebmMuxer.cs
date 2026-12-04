using System.Buffers.Binary;
using System.Text;

namespace Deducer.Core.Video;

/// <summary>Wraps VP9 packets in a seekable WebM file. Cues sit before the clusters, so a player can seek from the first bytes.</summary>
public static class WebmMuxer
{
    private const int MaxClusterMs = 30000; // block times are signed 16-bit milliseconds

    private sealed record Cluster(long Time, bool StartsWithKey, byte[] Bytes);

    public static byte[] Mux(IvfStream ivf)
    {
        if (ivf.Frames.Count == 0) throw new InvalidDataException("the video has no frames");
        if (!Vp9Parser.IsKeyFrame(ivf.Frames[0].Data.Span)) throw new InvalidDataException("the first frame is not a key frame");
        var clusters = BuildClusters(ivf);

        var info = Element(0x1549A966, [
            .. Number(0x2AD7B1, 1_000_000),
            .. Element(0x4489, Float64(ivf.Duration * 1000)),
            .. Text(0x4D80, "Deducer"), .. Text(0x5741, "Deducer")]);
        var tracks = Element(0x1654AE6B, Element(0xAE, [
            .. Number(0xD7, 1), .. Number(0x73C5, 1), .. Number(0x83, 1), .. Number(0x9C, 0),
            .. Text(0x86, "V_VP9"), .. Number(0x23E383, (ulong)Math.Round(1e9 / ivf.Fps)),
            .. Element(0xE0, [.. Number(0xB0, (ulong)ivf.Width), .. Number(0xBA, (ulong)ivf.Height)])]));

        // Positions are written with a fixed width, so the sizes below do not depend on their values.
        var seekSize = SeekHead(0, 0, 0).Length;
        var cuesSize = Cues(clusters, 0).Length;
        var infoAt = (long)seekSize;
        var tracksAt = infoAt + info.Length;
        var cuesAt = tracksAt + tracks.Length;
        var firstCluster = cuesAt + cuesSize;
        var segmentSize = firstCluster + clusters.Sum(c => (long)c.Bytes.Length);

        using var file = new MemoryStream();
        file.Write(Element(0x1A45DFA3, [
            .. Number(0x4286, 1), .. Number(0x42F7, 1), .. Number(0x42F2, 4), .. Number(0x42F3, 8),
            .. Text(0x4282, "webm"), .. Number(0x4287, 2), .. Number(0x4285, 2)]));
        file.Write(Id(0x18538067));
        file.Write(Size(segmentSize));
        file.Write(SeekHead(infoAt, tracksAt, cuesAt));
        file.Write(info);
        file.Write(tracks);
        file.Write(Cues(clusters, firstCluster));
        foreach (var c in clusters) file.Write(c.Bytes);
        return file.ToArray();
    }

    private static List<Cluster> BuildClusters(IvfStream ivf)
    {
        var clusters = new List<Cluster>();
        var body = new MemoryStream();
        long start = 0;
        var startsWithKey = false;
        foreach (var frame in ivf.Frames)
        {
            var ms = (long)Math.Round(ivf.Seconds(frame.Time) * 1000);
            var key = Vp9Parser.IsKeyFrame(frame.Data.Span);
            if (body.Length > 0 && (key || ms - start > MaxClusterMs)) Flush();
            if (body.Length == 0)
            {
                (start, startsWithKey) = (ms, key);
                body.Write(Number(0xE7, (ulong)ms));
            }
            var head = new byte[4];
            head[0] = 0x81; // track 1
            BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(1), (short)(ms - start));
            head[3] = (byte)(key ? 0x80 : 0);
            body.Write(Id(0xA3));
            body.Write(Size(4 + frame.Data.Length));
            body.Write(head);
            body.Write(frame.Data.Span);
        }
        Flush();
        return clusters;

        void Flush()
        {
            clusters.Add(new Cluster(start, startsWithKey, Element(0x1F43B675, body.ToArray())));
            body.SetLength(0);
        }
    }

    private static byte[] SeekHead(long info, long tracks, long cues) => Element(0x114D9B74, [
        .. Seek(0x1549A966, info), .. Seek(0x1654AE6B, tracks), .. Seek(0x1C53BB6B, cues)]);

    private static byte[] Seek(uint id, long at) => Element(0x4DBB, [.. Element(0x53AB, Id(id)), .. Element(0x53AC, Fixed64(at))]);

    private static byte[] Cues(List<Cluster> clusters, long first)
    {
        using var points = new MemoryStream();
        foreach (var c in clusters)
        {
            if (c.StartsWithKey)
                points.Write(Element(0xBB, [.. Number(0xB3, (ulong)c.Time),
                    .. Element(0xB7, [.. Number(0xF7, 1), .. Element(0xF1, Fixed64(first))])]));
            first += c.Bytes.Length;
        }
        return Element(0x1C53BB6B, points.ToArray());
    }

    private static byte[] Element(uint id, byte[] body)
    {
        var (i, s) = (Id(id), Size(body.Length));
        var all = new byte[i.Length + s.Length + body.Length];
        i.CopyTo(all, 0);
        s.CopyTo(all, i.Length);
        body.CopyTo(all, i.Length + s.Length);
        return all;
    }

    private static byte[] Number(uint id, ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        var skip = 0;
        while (skip < 7 && bytes[skip] == 0) skip++;
        return Element(id, bytes[skip..]);
    }

    private static byte[] Text(uint id, string value) => Element(id, Encoding.ASCII.GetBytes(value));

    private static byte[] Id(uint id)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, id);
        return bytes[(id > 0xFFFFFF ? 0 : id > 0xFFFF ? 1 : id > 0xFF ? 2 : 3)..];
    }

    private static byte[] Size(long value)
    {
        var bytes = Fixed64(value);
        bytes[0] = 0x01; // eight-byte length
        return bytes;
    }

    private static byte[] Fixed64(long value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Float64(double value) => Fixed64(BitConverter.DoubleToInt64Bits(value));
}
