using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Deducer.Core.Pipeline;

namespace Deducer.App.Tests;

public sealed class Round4InspectApiTests : IDisposable
{
    private const string Mount = "../../../SilverPalace/Content/";
    private readonly string _root;

    public Round4InspectApiTests()
    {
        _root = Directory.CreateTempSubdirectory("deducer-r4-api-").FullName;
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        var paks = Path.Combine(_root, "game", "SilverPalace", "Content", "Paks");
        Directory.CreateDirectory(paks);

        File.WriteAllText(Path.Combine(_root, "config", "settings.json"), JsonSerializer.Serialize(new
        {
            game_dir = Path.Combine(_root, "game"),
            output_dir = Path.Combine(_root, "output"),
            cache_dir = Path.Combine(_root, "cache"),
            auto_process_on_launch = false,
            aes_key = "0x0000000000000000000000000000000000000000000000000000000000000000",
        }));

        // Build valid synthetic Lua 5.4 minimal bytecode
        var lua54 = BuildMinimalLua54();
        var icu = new byte[32];
        BinaryPrimitives.WriteUInt16LittleEndian(icu.AsSpan(0, 2), 24);
        icu[2] = 0xDA; icu[3] = 0x27;
        Encoding.ASCII.GetBytes("ResB").CopyTo(icu, 12);

        var bgRaw = Encoding.ASCII.GetBytes("bgid_entry_1\0");
        using var compMs = new MemoryStream();
        using (var zl = new ZLibStream(compMs, CompressionLevel.Fastest, leaveOpen: true))
            zl.Write(bgRaw, 0, bgRaw.Length);
        var comp = compMs.ToArray();
        var bgid = new byte[16 + comp.Length];
        Encoding.ASCII.GetBytes("BGIDSUB\0").CopyTo(bgid, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bgid.AsSpan(8, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bgid.AsSpan(12, 4), bgRaw.Length);
        comp.CopyTo(bgid, 16);

        WriteUnencryptedPak(Path.Combine(paks, "pakchunk0-WindowsClient.pak"), Mount,
            ("Lua/Main.luac", lua54),
            ("Icu/en.res", icu),
            ("Data/items.bgiddata", bgid),
            ("Shaders/pso.upipelinecache", [0xDE, 0xAD, 0xBE, 0xEF]));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static byte[] BuildMinimalLua54()
    {
        var b = new List<byte>();
        b.AddRange([0x1B, (byte)'L', (byte)'u', (byte)'a', 0x54, 0x00]);
        b.AddRange([0x19, 0x93, 0x0D, 0x0A, 0x1A, 0x0A]);
        b.AddRange([4, 8, 8]);
        var i8 = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(i8, 0x5678);
        b.AddRange(i8);
        var d8 = new byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(d8, 370.5);
        b.AddRange(d8);
        b.Add(0); // upvalues

        // Source string null (0 | 0x80 = 0x80), linedefined=1, lastline=1
        b.Add(0x80);
        b.Add(0x81);
        b.Add(0x81);
        b.AddRange([0, 0, 2]); // params, vararg, maxstack
        b.Add(0x81); // 1 instruction
        var op = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(op, 71u); // OP_RETURN0
        b.AddRange(op);
        b.AddRange([0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]); // k=0, u=0, p=0, lines=0, abs=0, loc=0, uvalnames=0
        return b.ToArray();
    }

    [Fact]
    public async Task AssetInspect_returns_lua54_disassembly_icu_bgid_and_capability_facets()
    {
        using var backend = new Backend(_root);

        var start = await backend.Handle(
            new Request("POST", "api/pipeline/start", new Dictionary<string, string>(),
                Encoding.UTF8.GetBytes("""{"scope":"Full"}"""), null),
            "pipeline/start");
        Assert.Equal(200, start.Status);

        for (var i = 0; i < 60; i++)
        {
            var st = await backend.Handle(new Request("GET", "api/pipeline/status", new Dictionary<string, string>(), [], null), "pipeline/status");
            using var doc = JsonDocument.Parse(st.Body);
            if (doc.RootElement.GetProperty("state").GetString() is "COMPLETED" or "PARTIAL_COMPLETED" or "FAILED")
                break;
            await Task.Delay(100);
        }

        // Valid Lua 5.4 disassembly
        var luaReply = await backend.Handle(new Request("GET", "api/asset/inspect",
            new Dictionary<string, string> { ["path"] = "SilverPalace/Content/Lua/Main.luac" }, [], null), "asset/inspect");
        Assert.Equal(200, luaReply.Status);
        using (var doc = JsonDocument.Parse(luaReply.Body))
        {
            Assert.Equal("luaDisassembly", doc.RootElement.GetProperty("previewKind").GetString());
            Assert.Equal("Disassembly", doc.RootElement.GetProperty("previewCapability").GetString());
            var luaObj = doc.RootElement.GetProperty("luaBytecode");
            Assert.True(luaObj.GetProperty("isSupportedLua54").GetBoolean());
            Assert.Equal("RETURN0", luaObj.GetProperty("prototypes")[0].GetProperty("instructions")[0].GetProperty("opName").GetString());
        }

        // ICU Resource
        var icuReply = await backend.Handle(new Request("GET", "api/asset/inspect",
            new Dictionary<string, string> { ["path"] = "SilverPalace/Content/Icu/en.res" }, [], null), "asset/inspect");
        Assert.Equal(200, icuReply.Status);
        using (var doc = JsonDocument.Parse(icuReply.Body))
        {
            Assert.Equal("icuResource", doc.RootElement.GetProperty("previewKind").GetString());
            Assert.Equal("ResB", doc.RootElement.GetProperty("icuInfo").GetProperty("dataFormat").GetString());
        }

        // BGID data
        var bgReply = await backend.Handle(new Request("GET", "api/asset/inspect",
            new Dictionary<string, string> { ["path"] = "SilverPalace/Content/Data/items.bgiddata" }, [], null), "asset/inspect");
        Assert.Equal(200, bgReply.Status);
        using (var doc = JsonDocument.Parse(bgReply.Body))
        {
            Assert.Equal("bgidData", doc.RootElement.GetProperty("previewKind").GetString());
            Assert.Equal("bgid_entry_1", doc.RootElement.GetProperty("bgidData").GetProperty("extractedStrings")[0].GetString());
        }

        // Missing paths return clean 404/error status rather than unhandled crash
        var missingMat = await backend.Handle(new Request("GET", "api/material/preview",
            new Dictionary<string, string> { ["path"] = "SilverPalace/Content/Missing.uasset" }, [], null), "material/preview");
        Assert.Equal(404, missingMat.Status);
    }

    private static void WriteUnencryptedPak(string file, string mount, params (string Name, byte[] Data)[] files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var s = new MemoryStream();
        using var w = new BinaryWriter(s);
        var offsets = new List<long>();
        foreach (var (_, data) in files)
        {
            offsets.Add(s.Position);
            PakEntry(w, 0, data);
            w.Write(data);
        }
        var index = s.Position;
        PakName(w, mount);
        w.Write(files.Length);
        for (var i = 0; i < files.Length; i++)
        {
            PakName(w, files[i].Name);
            PakEntry(w, offsets[i], files[i].Data);
        }
        var size = s.Position - index;
        w.Write(0x5A6F12E1u);
        w.Write(3);
        w.Write(index);
        w.Write(size);
        w.Write(new byte[20]);
        File.WriteAllBytes(file, s.ToArray());
    }

    private static void PakName(BinaryWriter w, string value)
    {
        var b = Encoding.ASCII.GetBytes(value);
        w.Write(b.Length + 1);
        w.Write(b);
        w.Write((byte)0);
    }

    private static void PakEntry(BinaryWriter w, long offset, byte[] data)
    {
        w.Write(offset);
        w.Write((long)data.Length);
        w.Write((long)data.Length);
        w.Write(0);
        w.Write(new byte[20]);
        w.Write((byte)0);
        w.Write(0);
    }
}
