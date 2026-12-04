using System.Buffers.Binary;
using Deducer.Core.Video;

namespace Deducer.Tests;

public class VideoTests
{
    private static byte[] Chunk(string id, byte type, byte[] payload, int padding = 0, byte channel = 0)
    {
        var b = new byte[8 + 24 + payload.Length + padding];
        System.Text.Encoding.ASCII.GetBytes(id).CopyTo(b, 0);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4), (uint)(b.Length - 8));
        b[9] = 24;
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(10), (ushort)padding);
        b[12] = channel;
        b[15] = type;
        payload.CopyTo(b, 32);
        return b;
    }

    private static byte[] Ivf(params (long Time, byte[] Data)[] frames)
    {
        var s = new MemoryStream();
        var w = new BinaryWriter(s);
        w.Write("DKIF"u8); w.Write((ushort)0); w.Write((ushort)32); w.Write("VP90"u8);
        w.Write((ushort)640); w.Write((ushort)360); w.Write(30u); w.Write(1u); w.Write(frames.Length); w.Write(0);
        foreach (var (time, data) in frames) { w.Write(data.Length); w.Write(time); w.Write(data); }
        return s.ToArray();
    }

    private sealed class Bits
    {
        private readonly List<bool> _bits = [];
        public Bits Put(int value, int n)
        {
            for (var i = n - 1; i >= 0; i--) _bits.Add((value >> i & 1) == 1);
            return this;
        }
        public byte[] Done => _bits.Chunk(8).Select(c => (byte)c.Select((b, i) => b ? 0x80 >> i : 0).Sum()).ToArray();
    }

    /// <summary>1280 wide key frame with four tile columns; the tiles after the first start past byte 0x40.</summary>
    private static byte[] KeyFrame(byte tileStart = 0x10)
    {
        var header = new Bits().Put(2, 2).Put(0, 2).Put(0, 1).Put(0, 1).Put(1, 1).Put(0, 1)
            .Put(0x498342, 24).Put(1, 3).Put(0, 1).Put(1279, 16).Put(719, 16).Put(0, 1) // sync, colour, size
            .Put(0, 2).Put(0, 2)      // refresh/parallel, context
            .Put(0, 9).Put(0, 1)      // loop filter
            .Put(60, 8).Put(0, 3)     // quantizer
            .Put(0, 1)                // segmentation
            .Put(1, 1).Put(1, 1)      // tile columns 1 -> 2 -> 4
            .Put(0, 1).Put(5, 16).Done;
        var body = new List<byte>([.. header, 1, 2, 3, 4, 5]);
        for (var i = 0; i < 4; i++)
        {
            var tile = Enumerable.Repeat((byte)0xEE, 100).ToArray();
            tile[0] = i == 0 ? (byte)0x10 : tileStart;
            if (i < 3) body.AddRange([0, 0, 0, 100]);
            body.AddRange(tile);
        }
        return [.. body];
    }

    private static readonly byte[] Inter = [0x86, 1, 2, 3]; // marker, profile 0, frame_type 1

    [Fact]
    public void Usm_payload_drops_padding_headers_and_other_channels()
    {
        byte[] usm = [.. Chunk("CRID", 1, [9]), .. Chunk("@SFV", 1, [8]), .. Chunk("@SFV", 0, [1, 2], 5), .. Chunk("@SFA", 0, [7]),
            .. Chunk("@SFV", 0, [6], channel: 1), .. Chunk("@SFV", 0, [3]), .. Chunk("@SFV", 2, [5])];
        Assert.Equal([1, 2, 3], UsmDemuxer.VideoPayload(usm));
        Assert.Throws<InvalidDataException>(() => UsmDemuxer.VideoPayload(usm.AsSpan(0, usm.Length - 3)));
        Assert.Throws<InvalidDataException>(() => UsmDemuxer.VideoPayload("nope"u8));
    }

    [Fact]
    public void Ivf_is_split()
    {
        var ivf = UsmDemuxer.ParseIvf(Ivf((0, [1]), (1, [2, 3])));
        Assert.Equal((640, 360, 30.0, 2), (ivf.Width, ivf.Height, ivf.Fps, ivf.Frames.Count));
        Assert.Equal([2, 3], ivf.Frames[1].Data.ToArray());
        Assert.Equal(2 / 30.0, ivf.Duration, 9);
        Assert.Throws<InvalidDataException>(() => UsmDemuxer.ParseIvf(Ivf((2, [1]), (1, [1]))));
        Assert.Throws<InvalidDataException>(() => UsmDemuxer.ParseIvf(Ivf((0, [1, 2]))[..^1]));
    }

    [Fact]
    public void Superframe_index_is_checked()
    {
        byte[] good = [0x82, 1, 0x86, 2, 3, 0xC1, 2, 3, 0xC1];
        var (frames, has, ok) = Vp9Parser.SplitPacket(good);
        Assert.Equal((true, true), (has, ok));
        Assert.Equal([(0, 2), (2, 3)], frames);
        good[6] = 9;
        Assert.False(Vp9Parser.SplitPacket(good).IndexOk);
    }

    [Fact]
    public void Key_frames_are_recognised()
    {
        Assert.True(Vp9Parser.IsKeyFrame(KeyFrame()));
        Assert.False(Vp9Parser.IsKeyFrame(Inter));
        Assert.False(Vp9Parser.IsKeyFrame([]));
    }

    [Fact]
    public void Plain_and_masked_streams_get_different_verdicts()
    {
        MaskReport Report(byte[] f) => MaskReport.Analyze(UsmDemuxer.ParseIvf(Ivf((0, f), (1, f))));
        var plain = Report(KeyFrame());
        Assert.Equal((0, 6, 6, "plain"), (plain.InvalidFrames, plain.DeepChecks, plain.DeepPassed, plain.Verdict));
        Assert.Equal("masked", Report(KeyFrame(0x90)).Verdict);

        var masked = KeyFrame();
        var rnd = new Random(3);
        for (var i = 0x40; i < masked.Length; i++) masked[i] ^= (byte)rnd.Next(256);
        Assert.Equal("masked", Report(masked).Verdict);
    }

    private static List<(uint Id, int At, int Start, int Length)> Elements(byte[] d, int from, int to)
    {
        var list = new List<(uint, int, int, int)>();
        for (var i = from; i < to;)
        {
            var at = i;
            var n = System.Numerics.BitOperations.LeadingZeroCount((uint)d[i]) - 23;
            uint id = 0;
            for (var k = 0; k < n; k++) id = id << 8 | d[i++];
            Assert.Equal(1, d[i]);
            var size = (int)(BinaryPrimitives.ReadInt64BigEndian(d.AsSpan(i)) & 0xFFFFFFFFFFFFFF);
            i += 8;
            list.Add((id, at, i, size));
            i += size;
            Assert.True(i <= to);
        }
        return list;
    }

    private static long UInt(byte[] d, (uint Id, int At, int Start, int Length) e)
    {
        long v = 0;
        foreach (var b in d.AsSpan(e.Start, e.Length)) v = v << 8 | b;
        return v;
    }

    [Fact]
    public void Webm_is_well_formed_and_cues_point_at_key_clusters()
    {
        var key = KeyFrame();
        var frames = Enumerable.Range(0, 100).Select(i => ((long)i, i % 60 == 0 ? key : Inter)).ToArray();
        var d = WebmMuxer.Mux(UsmDemuxer.ParseIvf(Ivf(frames)));
        var top = Elements(d, 0, d.Length);
        Assert.Equal([0x1A45DFA3u, 0x18538067u], top.Select(e => e.Id));
        var seg = top[1];
        var parts = Elements(d, seg.Start, seg.Start + seg.Length);
        Assert.Equal([0x114D9B74u, 0x1549A966u, 0x1654AE6Bu, 0x1C53BB6Bu, 0x1F43B675u, 0x1F43B675u], parts.Select(e => e.Id));

        foreach (var seek in Elements(d, parts[0].Start, parts[0].Start + parts[0].Length))
        {
            var e = Elements(d, seek.Start, seek.Start + seek.Length);
            Assert.Contains(parts, p => p.Id == (uint)UInt(d, e[0]) && p.At - seg.Start == UInt(d, e[1]));
        }
        var cues = Elements(d, parts[3].Start, parts[3].Start + parts[3].Length).Select(point =>
        {
            var e = Elements(d, point.Start, point.Start + point.Length);
            var position = Elements(d, e[1].Start, e[1].Start + e[1].Length);
            return (Time: UInt(d, e[0]), At: UInt(d, position[1]));
        }).ToArray();
        Assert.Equal([0L, 2000L], cues.Select(c => c.Time));
        Assert.Equal(parts.Skip(4).Select(p => (long)p.At - seg.Start), cues.Select(c => c.At));

        var times = new List<long>();
        var data = new List<byte[]>();
        foreach (var cluster in parts.Skip(4))
        {
            var blocks = Elements(d, cluster.Start, cluster.Start + cluster.Length);
            var start = UInt(d, blocks[0]);
            foreach (var b in blocks.Skip(1))
            {
                times.Add(start + BinaryPrimitives.ReadInt16BigEndian(d.AsSpan(b.Start + 1)));
                data.Add(d[(b.Start + 4)..(b.Start + b.Length)]);
            }
        }
        Assert.Equal(frames.Select(f => (long)Math.Round(f.Item1 * 1000 / 30.0)), times);
        Assert.Equal(frames.Select(f => f.Item2), data);
    }

    [Fact]
    public void Webm_needs_a_key_frame_first() =>
        Assert.Throws<InvalidDataException>(() => WebmMuxer.Mux(UsmDemuxer.ParseIvf(Ivf((0, Inter)))));
}
