using System.Buffers.Binary;

namespace Deducer.Core.Video;

/// <param name="Valid">Frame header and the chain of tile sizes are well formed.</param>
/// <param name="DeepChecks">Tiles after the first whose start lies past byte 0x40 of the packet.</param>
/// <param name="DeepPassed">How many of those start with the zero marker bit VP9 requires. A masked stream would pass about half.</param>
public readonly record struct Vp9Frame(bool Key, bool ShowExisting, bool Valid, int DeepChecks, int DeepPassed);

/// <summary>Reads VP9 packet structure without decoding pictures.</summary>
public sealed class Vp9Parser
{
    private readonly (int Width, int Height)[] _refs = new (int, int)[8];

    /// <summary>Byte ranges of the frames inside a packet, and whether it carries a superframe index that adds up.</summary>
    public static (List<(int Start, int Length)> Frames, bool HasIndex, bool IndexOk) SplitPacket(ReadOnlySpan<byte> packet)
    {
        var whole = new List<(int, int)> { (0, packet.Length) };
        if (packet.IsEmpty || (packet[^1] & 0xE0) != 0xC0) return (whole, false, true);
        int marker = packet[^1], count = (marker & 7) + 1, bytes = (marker >> 3 & 3) + 1, index = 2 + count * bytes;
        // The marker byte must appear at both ends; otherwise it is ordinary data.
        if (packet.Length < index || packet[^index] != marker) return (whole, true, false);
        var frames = new List<(int, int)>();
        var at = 0;
        for (var i = 0; i < count; i++)
        {
            long size = 0;
            for (var b = 0; b < bytes; b++) size |= (long)packet[packet.Length - index + 1 + i * bytes + b] << 8 * b;
            if (size == 0 || size > packet.Length - index - at) return (whole, true, false);
            frames.Add((at, (int)size));
            at += (int)size;
        }
        return (frames, true, at == packet.Length - index);
    }

    public static bool IsKeyFrame(ReadOnlySpan<byte> packet)
    {
        if (packet.IsEmpty || packet[0] >> 6 != 2) return false;
        // Bits: marker(2) profile(2) [reserved when profile is 3] show_existing_frame frame_type
        var shift = (packet[0] >> 4 & 3) == 3 ? 1 : 2;
        return (packet[0] >> shift & 3) == 0;
    }

    /// <param name="offset">Position of the frame inside its packet.</param>
    public Vp9Frame Read(ReadOnlySpan<byte> frame, int offset)
    {
        try
        {
            return ReadFrame(frame, offset);
        }
        catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            return default;
        }
    }

    private Vp9Frame ReadFrame(ReadOnlySpan<byte> data, int offset)
    {
        var r = new BitReader(data);
        Require(r.Bits(2) == 2);
        var profile = r.Bits(1) | r.Bits(1) << 1;
        if (profile == 3) Require(r.Bits(1) == 0);
        if (r.Bits(1) == 1) return new Vp9Frame(false, true, true, 0, 0);
        var key = r.Bits(1) == 0;
        var show = r.Bits(1) == 1;
        var errorResilient = r.Bits(1) == 1;
        var refresh = 0xFF;
        (int Width, int Height) size;
        if (key)
        {
            Sync(ref r);
            ColorConfig(ref r, profile);
            size = FrameSize(ref r);
            RenderSize(ref r);
        }
        else
        {
            var intraOnly = !show && r.Bits(1) == 1;
            if (!errorResilient) r.Bits(2);
            if (intraOnly)
            {
                Sync(ref r);
                if (profile > 0) ColorConfig(ref r, profile);
                refresh = r.Bits(8);
                size = FrameSize(ref r);
                RenderSize(ref r);
            }
            else
            {
                refresh = r.Bits(8);
                Span<int> refs = stackalloc int[3];
                for (var i = 0; i < 3; i++)
                {
                    refs[i] = r.Bits(3);
                    r.Bits(1);
                }
                var found = -1;
                for (var i = 0; i < 3 && found < 0; i++)
                    if (r.Bits(1) == 1) found = refs[i];
                size = found >= 0 ? _refs[found] : FrameSize(ref r);
                RenderSize(ref r);
                r.Bits(1);
                if (r.Bits(1) == 0) r.Bits(2);
            }
        }
        Require(size is { Width: > 0, Height: > 0 });
        if (!errorResilient) r.Bits(2);
        r.Bits(2);
        LoopFilter(ref r);
        Quantizer(ref r);
        Segmentation(ref r);
        var (cols, rows) = TileCounts(ref r, size.Width);
        var headerSize = r.Bits(16);
        Require(headerSize > 0);
        for (var i = 0; i < 8; i++)
            if ((refresh >> i & 1) == 1) _refs[i] = size;

        var at = r.BytePosition + headerSize;
        Require(at <= data.Length && data[r.BytePosition] < 0x80);
        int deep = 0, passed = 0;
        for (var tile = 0; tile < cols * rows; tile++)
        {
            var length = data.Length - at;
            if (tile < cols * rows - 1)
            {
                var stored = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
                at += 4;
                Require(stored > 0 && stored < data.Length - at);
                length = (int)stored;
            }
            Require(length > 0);
            if (offset + at >= 0x40)
            {
                deep++;
                if (data[at] < 0x80) passed++;
            }
            at += length;
        }
        return new Vp9Frame(key, false, true, deep, passed);
    }

    private static void Sync(ref BitReader r) => Require(r.Bits(24) == 0x498342);

    private static void ColorConfig(ref BitReader r, int profile)
    {
        if (profile >= 2) r.Bits(1);
        var rgb = r.Bits(3) == 7;
        if (!rgb) r.Bits(1);
        if (profile is 1 or 3) r.Bits(rgb ? 1 : 3);
    }

    private static (int, int) FrameSize(ref BitReader r) => (r.Bits(16) + 1, r.Bits(16) + 1);

    private static void RenderSize(ref BitReader r)
    {
        if (r.Bits(1) == 1) r.Bits(32);
    }

    private static void LoopFilter(ref BitReader r)
    {
        r.Bits(9);
        if (r.Bits(1) == 0 || r.Bits(1) == 0) return;
        for (var i = 0; i < 6; i++)
            if (r.Bits(1) == 1) r.Bits(7);
    }

    private static void Quantizer(ref BitReader r)
    {
        r.Bits(8);
        for (var i = 0; i < 3; i++)
            if (r.Bits(1) == 1) r.Bits(5);
    }

    private static void Segmentation(ref BitReader r)
    {
        if (r.Bits(1) == 0) return;
        if (r.Bits(1) == 1)
        {
            for (var i = 0; i < 7; i++) Probability(ref r);
            if (r.Bits(1) == 1)
                for (var i = 0; i < 3; i++) Probability(ref r);
        }
        if (r.Bits(1) == 0) return;
        r.Bits(1);
        ReadOnlySpan<int> bits = [9, 7, 2, 0]; // value plus sign where the feature has one
        for (var i = 0; i < 8; i++)
            foreach (var n in bits)
                if (r.Bits(1) == 1) r.Bits(n);
    }

    private static void Probability(ref BitReader r)
    {
        if (r.Bits(1) == 1) r.Bits(8);
    }

    private static (int Cols, int Rows) TileCounts(ref BitReader r, int width)
    {
        var blocks = (width + 63) / 64;
        int min = 0, max = 1;
        while (64 << min < blocks) min++;
        while (blocks >> max >= 4) max++;
        max--;
        var cols = min;
        while (cols < max && r.Bits(1) == 1) cols++;
        var rows = r.Bits(1);
        if (rows == 1) rows += r.Bits(1);
        return (1 << cols, 1 << rows);
    }

    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException("not a valid VP9 frame");
    }

    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _bit;

        public readonly int BytePosition => (_bit + 7) / 8;

        public int Bits(int n)
        {
            var v = 0;
            for (; n > 0; n--, _bit++) v = v << 1 | _data[_bit >> 3] >> 7 - (_bit & 7) & 1;
            return v;
        }
    }
}
