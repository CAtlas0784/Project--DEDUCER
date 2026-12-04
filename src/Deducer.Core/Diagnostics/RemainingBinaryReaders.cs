using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Deducer.Core.Diagnostics;

public sealed record IcuResourceInfo(
    bool ValidMagic,
    bool IsBigEndian,
    string DataFormat,
    string FormatVersion,
    string DataVersion,
    int HeaderSize,
    int PayloadBytes,
    string? CopyrightNotice,
    string? Warning = null);

public sealed record LocMetaInfo(
    bool ValidMagic,
    byte Version,
    string? NativeCulture,
    string? NativeLocRes,
    IReadOnlyList<string> CompiledCultures,
    string? Warning = null);

public sealed record BgidDataInfo(
    bool ValidMagic,
    uint Version,
    int UncompressedBytes,
    int CompressedBytes,
    IReadOnlyList<string> ExtractedStrings,
    string? Warning = null);

public static class IcuResourceReader
{
    public static IcuResourceInfo Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 24 || bytes[2] != 0xDA || bytes[3] != 0x27)
        {
            return new IcuResourceInfo(false, false, "", "", "", 0, bytes.Length, null,
                "Missing ICU mapped data magic (0xDA 0x27).");
        }

        // UDataInfo starts at offset 4: size(u16), reserved(u16), isBigEndian(u8), charsetFamily(u8), sizeofUChar(u8), reserved2(u8), dataFormat[4], formatVersion[4], dataVersion[4]
        var isBig = bytes[8] != 0;
        var headerSize = isBig
            ? BinaryPrimitives.ReadUInt16BigEndian(bytes[..2])
            : BinaryPrimitives.ReadUInt16LittleEndian(bytes[..2]);
        var format = Encoding.ASCII.GetString(bytes.Slice(12, 4)).TrimEnd('\0', ' ');
        var fmtVer = $"{bytes[16]}.{bytes[17]}.{bytes[18]}.{bytes[19]}";
        var dataVer = $"{bytes[20]}.{bytes[21]}.{bytes[22]}.{bytes[23]}";

        string? copyright = null;
        if (headerSize is >= 24 and <= 512 && headerSize < bytes.Length)
        {
            // Many ICU headers store an ASCII copyright string between offset 24 and headerSize
            var metaSlice = bytes.Slice(24, Math.Min(headerSize - 24, 256));
            var sb = new StringBuilder();
            foreach (var b in metaSlice)
                if (b is >= 32 and <= 126) sb.Append((char)b);
                else if (sb.Length > 8) break;
            if (sb.Length >= 8) copyright = sb.ToString().Trim();
        }

        return new IcuResourceInfo(
            ValidMagic: true,
            IsBigEndian: isBig,
            DataFormat: format,
            FormatVersion: fmtVer,
            DataVersion: dataVer,
            HeaderSize: headerSize,
            PayloadBytes: Math.Max(0, bytes.Length - headerSize),
            CopyrightNotice: copyright);
    }
}

public static class LocMetaReader
{
    private static readonly byte[] Magic =
    [
        0x4F, 0xEE, 0x4C, 0xA1, 0x68, 0x48, 0x55, 0x83,
        0x6C, 0x4C, 0x46, 0xBD, 0x70, 0xDA, 0x50, 0x7C,
    ];

    public static LocMetaInfo Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 17 || !bytes[..16].SequenceEqual(Magic))
            return new LocMetaInfo(false, 0, null, null, [], "Missing Unreal FLocMeta magic header.");

        var pos = 16;
        var version = bytes[pos++];
        var nativeCulture = ReadFString(bytes, ref pos);
        var nativeLocRes = ReadFString(bytes, ref pos);
        var cultures = new List<string>();
        if (pos + 4 <= bytes.Length)
        {
            var count = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(pos, 4));
            pos += 4;
            if (count is >= 0 and <= 512)
            {
                for (var i = 0; i < count && pos + 4 <= bytes.Length; i++)
                {
                    if (ReadFString(bytes, ref pos) is { } s)
                        cultures.Add(s);
                }
            }
        }

        return new LocMetaInfo(true, version, nativeCulture, nativeLocRes, cultures);
    }

    private static string? ReadFString(ReadOnlySpan<byte> data, ref int pos)
    {
        if (pos + 4 > data.Length) return null;
        var len = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(pos, 4));
        pos += 4;
        if (len == 0) return "";
        if (len > 0)
        {
            if (len > 4096 || pos + len > data.Length) { pos = data.Length; return null; }
            var s = Encoding.UTF8.GetString(data.Slice(pos, len)).TrimEnd('\0');
            pos += len;
            return s;
        }
        var u16Bytes = checked(-len * 2);
        if (u16Bytes > 8192 || pos + u16Bytes > data.Length) { pos = data.Length; return null; }
        var ws = Encoding.Unicode.GetString(data.Slice(pos, u16Bytes)).TrimEnd('\0');
        pos += u16Bytes;
        return ws;
    }
}

public static class BgidDataReader
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("BGIDSUB\0");
    private const int MaxInflatedBytes = 8 * 1024 * 1024;

    public static BgidDataInfo Parse(byte[] bytes)
    {
        if (bytes.Length < 16 || !bytes.AsSpan(0, 8).SequenceEqual(Magic))
            return new BgidDataInfo(false, 0, 0, bytes.Length, [], "Missing BGIDSUB header.");

        var version = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8, 4));
        var declaredUncomp = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12, 4));
        if (declaredUncomp <= 0 || declaredUncomp > MaxInflatedBytes)
            return new BgidDataInfo(true, version, declaredUncomp, bytes.Length - 16, [], "Uncompressed size outside safe limit.");

        try
        {
            using var ms = new MemoryStream(bytes, 16, bytes.Length - 16);
            using var zl = new ZLibStream(ms, CompressionMode.Decompress);
            using var outMs = new MemoryStream(Math.Min(declaredUncomp, MaxInflatedBytes));
            var buf = new byte[16_384];
            var total = 0;
            int n;
            while ((n = zl.Read(buf, 0, buf.Length)) > 0)
            {
                if (total + n > MaxInflatedBytes) break;
                outMs.Write(buf, 0, n);
                total += n;
            }
            var strings = ExtractPrintableStrings(outMs.ToArray(), maxStrings: 200);
            return new BgidDataInfo(true, version, total, bytes.Length - 16, strings);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return new BgidDataInfo(true, version, declaredUncomp, bytes.Length - 16, [], $"Zlib inflate failed: {ex.Message}");
        }
    }

    private static IReadOnlyList<string> ExtractPrintableStrings(byte[] data, int maxStrings)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (var b in data)
        {
            if (b is >= 32 and <= 126) sb.Append((char)b);
            else
            {
                if (sb.Length >= 3)
                {
                    var s = sb.ToString();
                    if (seen.Add(s))
                    {
                        results.Add(s);
                        if (results.Count >= maxStrings) return results;
                    }
                }
                sb.Clear();
            }
        }
        return results;
    }
}
