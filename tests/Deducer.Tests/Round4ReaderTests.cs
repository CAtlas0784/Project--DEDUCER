using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Deducer.Core.Audio;
using Deducer.Core.Diagnostics;
using Deducer.Core.Pipeline;
using Deducer.Core.Scripts;

namespace Deducer.Tests;

public class Round4ReaderTests
{
    private static void WriteVarInt(List<byte> buf, ulong val)
    {
        var stack = new List<byte>();
        do
        {
            stack.Add((byte)(val & 0x7F));
            val >>= 7;
        } while (val > 0);
        for (var i = stack.Count - 1; i >= 0; i--)
        {
            var b = stack[i];
            if (i == 0) b |= 0x80; // Lua 5.4 sets high bit on LAST byte
            buf.Add(b);
        }
    }

    private static void WriteLuaString(List<byte> buf, string? s)
    {
        if (s == null)
        {
            WriteVarInt(buf, 0);
            return;
        }
        var utf8 = Encoding.UTF8.GetBytes(s);
        WriteVarInt(buf, (ulong)(utf8.Length + 1));
        buf.AddRange(utf8);
    }

    private static byte[] BuildSyntheticLua54Chunk()
    {
        var b = new List<byte>();
        // Standard Lua 5.4 header
        b.AddRange([0x1B, (byte)'L', (byte)'u', (byte)'a', 0x54, 0x00]);
        b.AddRange([0x19, 0x93, 0x0D, 0x0A, 0x1A, 0x0A]);
        b.AddRange([4, 8, 8]); // instructionSize=4, intSize=8, numSize=8
        var iBuf = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(iBuf, 0x5678);
        b.AddRange(iBuf);
        var nBuf = new byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(nBuf, 370.5);
        b.AddRange(nBuf);
        b.Add(1); // top-level upvalues count

        void WriteProto(string? source, int lineStart, int lineEnd, uint[] words, bool withChild)
        {
            WriteLuaString(b, source);
            WriteVarInt(b, (ulong)lineStart);
            WriteVarInt(b, (ulong)lineEnd);
            b.Add(0); // numparams
            b.Add(1); // is_vararg
            b.Add(4); // maxstacksize

            WriteVarInt(b, (ulong)words.Length);
            foreach (var w in words)
            {
                var wb = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(wb, w);
                b.AddRange(wb);
            }

            // Constants: 1 string + 1 int
            WriteVarInt(b, 2);
            b.Add(0x04);
            WriteLuaString(b, "SilverPalace");
            b.Add(0x03);
            BinaryPrimitives.WriteInt64LittleEndian(iBuf, 42);
            b.AddRange(iBuf);

            // Upvalues (1)
            WriteVarInt(b, 1);
            b.AddRange([1, 0, 0]);

            // Child prototypes
            if (withChild)
            {
                WriteVarInt(b, 1);
                // Child returns constant 0 cleanly: LOADK(R0, K0), RETURN1(R0)
                uint loadk = (3u & 0x7Fu) | (0u << 7) | (0u << 16);
                uint ret1 = (72u & 0x7Fu) | (0u << 7);
                WriteProto(null, 10, 14, [loadk, ret1], false);
            }
            else
            {
                WriteVarInt(b, 0);
            }

            // LineInfo
            WriteVarInt(b, (ulong)words.Length);
            for (var i = 0; i < words.Length; i++) b.Add(1);
            WriteVarInt(b, 0); // abslineinfo

            // LocVars
            WriteVarInt(b, 1);
            WriteLuaString(b, "x");
            WriteVarInt(b, 0);
            WriteVarInt(b, (ulong)Math.Max(0, words.Length - 1));

            // Upvalue debug names
            WriteVarInt(b, 1);
            WriteLuaString(b, "_ENV");
        }

        // Main chunk: LOADK R0, K0 ; RETURN0
        uint opLoadK = 3u; // OP_LOADK A=0 Bx=0
        uint opRet0 = 71u; // OP_RETURN0
        WriteProto("@test.lua", 1, 20, [opLoadK, opRet0], withChild: true);
        return b.ToArray();
    }

    [Fact]
    public void LuaBytecodeReader_disassembles_valid_lua54_and_rejects_corrupt_or_other_versions()
    {
        var valid = BuildSyntheticLua54Chunk();
        var info = LuaBytecodeReader.Parse(valid);

        Assert.True(info.IsValidLuaBytecode);
        Assert.True(info.IsSupportedLua54);
        Assert.Null(info.Error);
        Assert.Equal(2, info.TotalPrototypes);
        Assert.Equal(4, info.TotalInstructions);
        Assert.Equal(4, info.TotalConstants);
        Assert.Equal("@test.lua", info.Prototypes[0].Source);
        Assert.Equal("LOADK", info.Prototypes[0].Instructions[0].OpName);
        Assert.Contains("SilverPalace", info.Prototypes[0].Instructions[0].Comment);
        Assert.Equal("_ENV", info.Prototypes[0].Upvalues[0].Name);
        Assert.Equal("x", info.Prototypes[0].Locals[0].Name);
        Assert.Single(info.Prototypes[0].ChildIds);

        // Lua 5.3 signature fails honestly as unsupported variant
        var lua53 = new byte[40];
        lua53[0] = 0x1B; lua53[1] = (byte)'L'; lua53[2] = (byte)'u'; lua53[3] = (byte)'a'; lua53[4] = 0x53;
        var res53 = LuaBytecodeReader.Parse(lua53);
        Assert.True(res53.IsValidLuaBytecode);
        Assert.False(res53.IsSupportedLua54);
        Assert.Contains("Lua 5.3", res53.VersionLabel);

        // Truncated Lua 5.4 stops safely without throwing
        var trunc = LuaBytecodeReader.Parse(valid.AsSpan(0, 42));
        Assert.True(trunc.IsValidLuaBytecode);
        Assert.NotNull(trunc.Error);
    }

    [Fact]
    public void RemainingBinaryReaders_parse_icu_locmeta_bgiddata_safely()
    {
        // Synthetic ICU header
        var icu = new byte[36];
        BinaryPrimitives.WriteUInt16LittleEndian(icu.AsSpan(0, 2), 24);
        icu[2] = 0xDA; icu[3] = 0x27;
        icu[8] = 0; // little-endian
        Encoding.ASCII.GetBytes("ResB").CopyTo(icu, 12);
        icu[16] = 2; icu[20] = 70;
        var icuInfo = IcuResourceReader.Parse(icu);
        Assert.True(icuInfo.ValidMagic);
        Assert.Equal("ResB", icuInfo.DataFormat);
        Assert.Equal(12, icuInfo.PayloadBytes);

        // Synthetic FLocMeta
        using var lmMs = new MemoryStream();
        using var lmBw = new BinaryWriter(lmMs, Encoding.UTF8, leaveOpen: true);
        lmBw.Write(new byte[] { 0x4F, 0xEE, 0x4C, 0xA1, 0x68, 0x48, 0x55, 0x83, 0x6C, 0x4C, 0x46, 0xBD, 0x70, 0xDA, 0x50, 0x7C });
        lmBw.Write((byte)1);
        void WriteFStr(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s + "\0");
            lmBw.Write(bytes.Length);
            lmBw.Write(bytes);
        }
        WriteFStr("en");
        WriteFStr("Game.locres");
        lmBw.Write(2);
        WriteFStr("en");
        WriteFStr("th");
        lmBw.Flush();
        var loc = LocMetaReader.Parse(lmMs.ToArray());
        Assert.True(loc.ValidMagic);
        Assert.Equal("en", loc.NativeCulture);
        Assert.Equal(2, loc.CompiledCultures.Count);
        Assert.Contains("th", loc.CompiledCultures);

        // Synthetic BGIDSUB
        var payload = Encoding.ASCII.GetBytes("alpha_key\0beta_value\0");
        using var compMs = new MemoryStream();
        using (var zl = new ZLibStream(compMs, CompressionLevel.Optimal, leaveOpen: true))
            zl.Write(payload, 0, payload.Length);
        var comp = compMs.ToArray();
        var bg = new byte[16 + comp.Length];
        Encoding.ASCII.GetBytes("BGIDSUB\0").CopyTo(bg, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bg.AsSpan(8, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bg.AsSpan(12, 4), payload.Length);
        comp.CopyTo(bg, 16);
        var bgInfo = BgidDataReader.Parse(bg);
        Assert.True(bgInfo.ValidMagic);
        Assert.Contains("alpha_key", bgInfo.ExtractedStrings);
        Assert.Contains("beta_value", bgInfo.ExtractedStrings);
    }

    [Fact]
    public void WwiseBankReader_populates_hirc_type_counts_and_objects()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        // BKHD
        bw.Write(Encoding.ASCII.GetBytes("BKHD"));
        bw.Write(8);
        bw.Write(154u);
        bw.Write(777u);

        // HIRC with 2 items: 1 Event (type 4) + 1 Sound (type 2)
        using var hircMs = new MemoryStream();
        using var hbw = new BinaryWriter(hircMs);
        hbw.Write(2u); // count
        hbw.Write((byte)0x04); hbw.Write(4u); hbw.Write(1001u); // Event size=4, id=1001
        hbw.Write((byte)0x02); hbw.Write(8u); hbw.Write(2002u); hbw.Write(0u); // Sound size=8, id=2002
        hbw.Flush();
        var hircBytes = hircMs.ToArray();
        bw.Write(Encoding.ASCII.GetBytes("HIRC"));
        bw.Write(hircBytes.Length);
        bw.Write(hircBytes);
        bw.Flush();

        var info = WwiseBankReader.Parse(ms.ToArray());
        Assert.Equal(2, info.HircObjectCount);
        Assert.NotNull(info.HircTypeCounts);
        Assert.NotNull(info.HircObjects);
        Assert.Equal(2, info.HircTypeCounts.Count);
        Assert.Equal(2, info.HircObjects.Count);
        Assert.Contains(info.HircTypeCounts, t => t.TypeName == "Event" && t.Count == 1);
        Assert.Contains(info.HircTypeCounts, t => t.TypeName == "Sound" && t.Count == 1);
    }

    [Fact]
    public void AssetCatalogClassifier_reports_honest_preview_capabilities()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(AssetCatalogClassifier.CapVisual3D,
            AssetCatalogClassifier.Classify("A.uasset", "EngineAsset", "uasset", "Unsupported Unreal asset class: PhysicsAsset").PreviewCapability);
        Assert.Equal(AssetCatalogClassifier.CapVisual3D,
            AssetCatalogClassifier.Classify("M.uasset", "EngineAsset", "uasset", "Unsupported Unreal asset class: BlendSpace1D").PreviewCapability);
        Assert.Equal(AssetCatalogClassifier.CapVisualImage,
            AssetCatalogClassifier.Classify("T.uasset", "EngineAsset", "uasset", "Unsupported Unreal asset class: Texture2DArray").PreviewCapability);
        Assert.Equal(AssetCatalogClassifier.CapStructuredMetadata,
            AssetCatalogClassifier.Classify("N.uasset", "EngineAsset", "uasset", "Unsupported Unreal asset class: NiagaraSystem").PreviewCapability);
        Assert.Equal(AssetCatalogClassifier.CapDisassembly,
            AssetCatalogClassifier.Classify("L.luac", "Other", "luac", "").PreviewCapability);
        Assert.Equal(AssetCatalogClassifier.CapRawHex,
            AssetCatalogClassifier.Classify("P.upipelinecache", "Other", "upipelinecache", "").PreviewCapability);
    }

    [Fact]
    public void Ue_binary_readers_and_font_validator_parse_valid_and_reject_invalid()
    {
        // FontHeaderValidator
        Assert.Equal((true, "ttf", "font/ttf"), FontHeaderValidator.Validate([0x00, 0x01, 0x00, 0x00, 0x00]));
        Assert.Equal((true, "otf", "font/otf"), FontHeaderValidator.Validate([(byte)'O', (byte)'T', (byte)'T', (byte)'O']));
        Assert.False(FontHeaderValidator.Validate([0xDE, 0xAD, 0xBE, 0xEF]).Valid);

        // UeVoxelVisibilityReader
        var rawVox = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(rawVox.AsSpan(0, 4), 1u);
        BinaryPrimitives.WriteInt32LittleEndian(rawVox.AsSpan(4, 4), 16);
        BinaryPrimitives.WriteInt32LittleEndian(rawVox.AsSpan(8, 4), 16);
        BinaryPrimitives.WriteInt32LittleEndian(rawVox.AsSpan(12, 4), 8);
        BinaryPrimitives.WriteSingleLittleEndian(rawVox.AsSpan(16, 4), 100f);
        using var voxCompMs = new MemoryStream();
        using (var zl = new ZLibStream(voxCompMs, CompressionLevel.Fastest, leaveOpen: true))
            zl.Write(rawVox, 0, rawVox.Length);
        var voxComp = voxCompMs.ToArray();
        var voxFile = new byte[49 + voxComp.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(voxFile.AsSpan(0, 4), 0x9E2A83C1u);
        BinaryPrimitives.WriteUInt32LittleEndian(voxFile.AsSpan(4, 4), 0x22222222u);
        BinaryPrimitives.WriteInt64LittleEndian(voxFile.AsSpan(8, 8), 131072);
        voxFile[16] = 3;
        BinaryPrimitives.WriteInt64LittleEndian(voxFile.AsSpan(17, 8), voxComp.Length);
        BinaryPrimitives.WriteInt64LittleEndian(voxFile.AsSpan(25, 8), rawVox.Length);
        BinaryPrimitives.WriteInt64LittleEndian(voxFile.AsSpan(33, 8), voxComp.Length);
        BinaryPrimitives.WriteInt64LittleEndian(voxFile.AsSpan(41, 8), rawVox.Length);
        voxComp.CopyTo(voxFile, 49);
        var voxInfo = UeVoxelVisibilityReader.Parse(voxFile);
        Assert.True(voxInfo.ValidMagic);
        Assert.Equal(20, voxInfo.DecompressedBytes);
        Assert.Equal(16, voxInfo.DimX);
        Assert.Equal(100f, voxInfo.VoxelSize);

        // UePipelineCacheReader strict HCACEPIP vs fake PSO\0
        var validPso = new byte[32];
        Encoding.ASCII.GetBytes("HCACEPIP").CopyTo(validPso, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(validPso.AsSpan(8, 4), 29u);
        Assert.True(UePipelineCacheReader.Parse(validPso).ValidMagic);
        Assert.Equal(29u, UePipelineCacheReader.Parse(validPso).Version);
        Assert.False(UePipelineCacheReader.Parse([0x50, 0x53, 0x4F, 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11, 0x12, 0x13, 0x14]).ValidMagic);

        // UeShaderArchiveReader
        var sa = new byte[28];
        BinaryPrimitives.WriteUInt32LittleEndian(sa.AsSpan(0, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(sa.AsSpan(4, 4), 1u);
        var saInfo = UeShaderArchiveReader.ParseShaderArchive(sa);
        Assert.True(saInfo.ValidMagic);
        Assert.Single(saInfo.SampleHashes);

        // UePackageHeaderReader
        var tmpPkg = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(tmpPkg.AsSpan(0, 4), 0x9E2A83C1u);
        BinaryPrimitives.WriteInt32LittleEndian(tmpPkg.AsSpan(4, 4), -8);
        Encoding.ASCII.GetBytes("/Game/Test/Asset").CopyTo(tmpPkg, 8);
        var pkgInfo = UePackageHeaderReader.Parse(tmpPkg);
        Assert.True(pkgInfo.ValidMagic);
        Assert.Equal(-8, pkgInfo.LegacyFileVersion);
        Assert.Contains("/Game/Test/Asset", pkgInfo.ExtractedStrings);
    }
}
