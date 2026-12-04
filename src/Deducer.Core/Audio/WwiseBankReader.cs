using System.Buffers.Binary;
using System.Text;

namespace Deducer.Core.Audio;

public sealed record WwiseBankChunk(string Tag, long Offset, uint Size);

public sealed record WwiseEmbeddedWem(uint WemId, uint OffsetInData, uint SizeBytes, bool Streamable);

public sealed record WwiseHircTypeCount(string TypeName, int Count);

public sealed record WwiseHircObjectRef(byte TypeId, string TypeName, uint ObjectId, uint SizeBytes);

public sealed record WwiseBankInfo(
    long TotalBytes,
    uint? BankId,
    uint? BankGeneratorVersion,
    int HircObjectCount,
    bool HasDataChunk,
    long DataOffset,
    long DataSize,
    IReadOnlyList<WwiseBankChunk> Chunks,
    IReadOnlyList<WwiseEmbeddedWem> EmbeddedWems,
    string? Warning = null,
    IReadOnlyList<WwiseHircTypeCount>? HircTypeCounts = null,
    IReadOnlyList<WwiseHircObjectRef>? HircObjects = null);

/// <summary>
/// Read-only parser for Wwise SoundBank (<c>.bnk</c>) RIFF-style chunks:
/// <c>BKHD</c> (bank version &amp; ID), <c>DIDX</c> (embedded <c>.wem</c> media directory),
/// <c>DATA</c> (embedded payload region), and <c>HIRC</c> (Wwise hierarchy object count).
/// </summary>
public static class WwiseBankReader
{
    private const int ChunkHeaderSize = 8;

    public static WwiseBankInfo Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < ChunkHeaderSize)
            return new WwiseBankInfo(bytes.Length, null, null, 0, false, 0, 0, [], [], "File smaller than 8-byte Wwise chunk header.");

        var chunks = new List<WwiseBankChunk>();
        var rawDidx = new List<(uint WemId, uint Offset, uint Size)>();
        uint? bankVersion = null;
        uint? bankId = null;
        var hircCount = 0;
        var hasData = false;
        long dataStart = 0;
        long dataSize = 0;
        string? warning = null;
        var hircTypeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var hircObjects = new List<WwiseHircObjectRef>();

        var pos = 0;
        while (pos + ChunkHeaderSize <= bytes.Length)
        {
            var tagSpan = bytes.Slice(pos, 4);
            if (!IsPrintableTag(tagSpan))
            {
                warning = $"Stopped parsing at offset {pos}: non-ASCII chunk tag.";
                break;
            }

            var tag = Encoding.ASCII.GetString(tagSpan);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(pos + 4, 4));
            var payloadStart = pos + ChunkHeaderSize;
            var available = bytes.Length - payloadStart;
            if (size > (uint)available)
            {
                chunks.Add(new WwiseBankChunk(tag, pos, size));
                warning = $"Chunk '{tag}' declares {size:N0} bytes but only {available:N0} bytes remain.";
                break;
            }

            chunks.Add(new WwiseBankChunk(tag, pos, size));
            var payload = bytes.Slice(payloadStart, (int)size);

            switch (tag)
            {
                case "BKHD" when payload.Length >= 8:
                    bankVersion = BinaryPrimitives.ReadUInt32LittleEndian(payload[..4]);
                    bankId = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
                    break;
                case "DIDX":
                    for (var i = 0; i + 12 <= payload.Length; i += 12)
                    {
                        var id = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(i, 4));
                        var off = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(i + 4, 4));
                        var sz = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(i + 8, 4));
                        rawDidx.Add((id, off, sz));
                    }
                    break;
                case "DATA":
                    hasData = true;
                    dataStart = payloadStart;
                    dataSize = size;
                    break;
                case "HIRC" when payload.Length >= 4:
                    hircCount = (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(payload[..4]));
                    ParseHircItems(payload[4..], hircCount, hircTypeCounts, hircObjects);
                    break;
            }

            pos = payloadStart + (int)size;
        }

        var totalLen = bytes.Length;
        var wems = rawDidx.Select(d =>
        {
            var streamable = hasData
                && (long)d.Offset + d.Size <= dataSize
                && dataStart + d.Offset + d.Size <= totalLen
                && d.Size > 0;
            return new WwiseEmbeddedWem(d.WemId, d.Offset, d.Size, streamable);
        }).ToArray();

        return new WwiseBankInfo(
            TotalBytes: bytes.Length,
            BankId: bankId,
            BankGeneratorVersion: bankVersion,
            HircObjectCount: hircCount,
            HasDataChunk: hasData,
            DataOffset: dataStart,
            DataSize: dataSize,
            Chunks: chunks,
            EmbeddedWems: wems,
            Warning: warning,
            HircTypeCounts: hircTypeCounts.OrderByDescending(kv => kv.Value).Select(kv => new WwiseHircTypeCount(kv.Key, kv.Value)).ToArray(),
            HircObjects: hircObjects);
    }

    public static byte[]? ExtractWemSlice(ReadOnlySpan<byte> bytes, uint wemId)
    {
        var info = Parse(bytes);
        if (!info.HasDataChunk) return null;
        var entry = info.EmbeddedWems.FirstOrDefault(w => w.WemId == wemId && w.Streamable);
        if (entry == null) return null;
        var absOffset = checked((int)(info.DataOffset + entry.OffsetInData));
        var len = checked((int)entry.SizeBytes);
        return bytes.Slice(absOffset, len).ToArray();
    }

    private static void ParseHircItems(
        ReadOnlySpan<byte> body,
        int expectedCount,
        Dictionary<string, int> typeCounts,
        List<WwiseHircObjectRef> sampleObjects)
    {
        var pos = 0;
        var parsed = 0;
        while (parsed < expectedCount && pos + 9 <= body.Length)
        {
            var typeId = body[pos];
            var itemSize = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(pos + 1, 4));
            if (itemSize < 4 || itemSize > (uint)(body.Length - pos - 5))
                break;
            var objectId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(pos + 5, 4));
            var typeName = HircTypeName(typeId);
            typeCounts[typeName] = typeCounts.GetValueOrDefault(typeName) + 1;
            if (sampleObjects.Count < 150)
                sampleObjects.Add(new WwiseHircObjectRef(typeId, typeName, objectId, itemSize));
            pos += 5 + (int)itemSize;
            parsed++;
        }
    }

    private static string HircTypeName(byte typeId) => typeId switch
    {
        0x01 => "Settings",
        0x02 => "Sound",
        0x03 => "EventAction",
        0x04 => "Event",
        0x05 => "RandomSequenceContainer",
        0x06 => "SwitchContainer",
        0x07 => "ActorMixer",
        0x08 => "AudioBus",
        0x09 => "BlendContainer",
        0x0A => "MusicSegment",
        0x0B => "MusicTrack",
        0x0C => "MusicSwitchContainer",
        0x0D => "MusicRandomSequenceContainer",
        0x0E => "Attenuation",
        0x0F => "DialogueEvent",
        0x10 => "FxShareSet",
        0x11 => "FxCustom",
        0x12 => "AuxiliaryBus",
        0x13 => "LFO",
        0x14 => "Envelope",
        0x15 => "AudioDevice",
        0x16 => "TimeMod",
        _ => $"HircType_0x{typeId:X2}",
    };

    private static bool IsPrintableTag(ReadOnlySpan<byte> tag) =>
        tag.Length == 4 && tag[0] is >= 32 and <= 126 && tag[1] is >= 32 and <= 126 && tag[2] is >= 32 and <= 126 && tag[3] is >= 32 and <= 126;
}
