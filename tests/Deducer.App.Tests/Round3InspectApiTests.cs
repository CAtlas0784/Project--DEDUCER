using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Deducer.App;

namespace Deducer.App.Tests;

public sealed class Round3InspectApiTests : IDisposable
{
    private const string Mount = "../../../SilverPalace/Content/";
    private readonly string _root = Directory.CreateTempSubdirectory("deducer-r3-api-").FullName;

    public Round3InspectApiTests()
    {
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

        // Build synthetic pak containing .bnk, valid .ufont, .luac raw binary, and malformed .json
        var wem = Encoding.ASCII.GetBytes("RIFF0000WAVE");
        var bnk = BuildSyntheticBank(12345u, 154u, 7u, 888u, wem);
        var sfnt = new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00 };
        var luac = new byte[] { 0x1B, (byte)'L', (byte)'u', (byte)'a', 0x53, 0x00, 0x19, 0x93 };
        var psoCache = new byte[] { 0x50, 0x53, 0x4F, 0x00, 0x01, 0x02, 0x03, 0x04 };
        var badJson = Encoding.UTF8.GetBytes("{\"id\": 1 \"missing_comma\": true");

        WriteUnencryptedPak(Path.Combine(paks, "pakchunk0-WindowsClient.pak"), Mount,
            ("Audio/TestBank.bnk", bnk),
            ("Fonts/TestFont.ufont", sfnt),
            ("Lua/sample.luac", luac),
            ("Shaders/cache.upipelinecache", psoCache),
            ("Scene/bad_Partition.json", badJson));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void Font_header_validator_and_hex_dump_behave_honestly()
    {
        Assert.Equal((true, "font/ttf"), AssetInspectService.ValidateFontHeader([0x00, 0x01, 0x00, 0x00, 0x00]));
        Assert.Equal((true, "font/otf"), AssetInspectService.ValidateFontHeader([(byte)'O', (byte)'T', (byte)'T', (byte)'O']));
        Assert.False(AssetInspectService.ValidateFontHeader([0x1B, (byte)'L', (byte)'u', (byte)'a']).Valid);

        var dump = AssetInspectService.FormatHexDump([0x1B, (byte)'L', (byte)'u', (byte)'a', 0x00], 16);
        Assert.Contains("00000000: 1B 4C 75 61 00", dump);
        Assert.Contains("|.Lua.|", dump);
    }

    [Fact]
    public async Task Backend_filters_unsupported_by_tier_and_class_and_inspects_all_formats()
    {
        using var backend = new Backend(_root);

        // Start Full pipeline & poll pipeline/status until finished cleanly (tiny pak finishes in < 1s)
        var startReply = await backend.Handle(
            new Request("POST", "api/pipeline/start", new Dictionary<string, string>(),
                Encoding.UTF8.GetBytes("""{"scope":"Full"}"""), null),
            "pipeline/start");
        Assert.Equal(200, startReply.Status);

        for (var i = 0; i < 60; i++)
        {
            var stReply = await backend.Handle(new Request("GET", "api/pipeline/status", new Dictionary<string, string>(), [], null), "pipeline/status");
            using var stDoc = JsonDocument.Parse(stReply.Body);
            var state = stDoc.RootElement.GetProperty("state").GetString();
            if (state is "COMPLETED" or "PARTIAL_COMPLETED" or "FAILED")
            {
                var fa = stDoc.RootElement.GetProperty("fileAccounting");
                Assert.Equal(5, fa.GetProperty("discoveredUniqueFiles").GetInt32());
                Assert.Equal(2, fa.GetProperty("extractedTotal").GetInt32());
                Assert.Equal(2, fa.GetProperty("unsupportedTotal").GetInt32());
                Assert.Equal(1, fa.GetProperty("failedTotal").GetInt32());
                break;
            }
            await Task.Delay(100);
        }

        // Filter library/unsupported by supportTier=NO_PARSER -> cache.upipelinecache
        var noParserReply = await backend.Handle(new Request("GET", "api/library/unsupported",
            new Dictionary<string, string> { ["supportTier"] = "NO_PARSER" }, [], null), "library/unsupported");
        Assert.Equal(200, noParserReply.Status);
        using (var doc = JsonDocument.Parse(noParserReply.Body))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("total").GetInt32());
            var item = doc.RootElement.GetProperty("items")[0];
            Assert.Equal("NO_PARSER", item.GetProperty("supportTier").GetString());
            Assert.Equal("RawHex", item.GetProperty("previewCapability").GetString());
            Assert.True(doc.RootElement.GetProperty("byTier").GetArrayLength() >= 2);
            Assert.True(doc.RootElement.GetProperty("byClass").GetArrayLength() >= 2);
            Assert.True(doc.RootElement.GetProperty("byCapability").GetArrayLength() >= 2);
        }

        // Filter library/unsupported by capability=Disassembly -> sample.luac
        var luaFilterReply = await backend.Handle(new Request("GET", "api/library/unsupported",
            new Dictionary<string, string> { ["capability"] = "Disassembly" }, [], null), "library/unsupported");
        Assert.Equal(200, luaFilterReply.Status);
        using (var doc = JsonDocument.Parse(luaFilterReply.Body))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("total").GetInt32());
            Assert.Equal("LuaBytecode", doc.RootElement.GetProperty("items")[0].GetProperty("primaryClass").GetString());
        }

        // Filter library/failed with q=bad_Partition
        var failedReply = await backend.Handle(new Request("GET", "api/library/failed",
            new Dictionary<string, string> { ["q"] = "bad_Partition" }, [], null), "library/failed");
        Assert.Equal(200, failedReply.Status);
        Assert.Equal(1, JsonDocument.Parse(failedReply.Body).RootElement.GetProperty("total").GetInt32());

        // Inspect .bnk
        var bnkReply = await backend.Handle(new Request("GET", "api/asset/inspect",
            new Dictionary<string, string> { ["path"] = "SilverPalace/Content/Audio/TestBank.bnk" }, [], null), "asset/inspect");
        Assert.Equal(200, bnkReply.Status);
        using (var bnkDoc = JsonDocument.Parse(bnkReply.Body))
        {
            Assert.Equal("wwiseBank", bnkDoc.RootElement.GetProperty("previewKind").GetString());
            Assert.Equal(12345u, bnkDoc.RootElement.GetProperty("bankInfo").GetProperty("bankId").GetUInt32());
            Assert.Equal(1, bnkDoc.RootElement.GetProperty("bankInfo").GetProperty("embeddedWems").GetArrayLength());
        }

        // Inspect .ufont & fetch api/font
        var fontInspectReply = await backend.Handle(new Request("GET", "api/asset/inspect",
            new Dictionary<string, string> { ["path"] = "SilverPalace/Content/Fonts/TestFont.ufont" }, [], null), "asset/inspect");
        Assert.Equal(200, fontInspectReply.Status);
        Assert.Equal("font", JsonDocument.Parse(fontInspectReply.Body).RootElement.GetProperty("previewKind").GetString());

        var fontReply = await backend.Handle(new Request("GET", "api/font",
            new Dictionary<string, string> { ["path"] = "SilverPalace/Content/Fonts/TestFont.ufont" }, [], null), "font");
        Assert.Equal(200, fontReply.Status);
        Assert.Equal("font/ttf", fontReply.ContentType);

        // Non-font rejects cleanly at api/font with 422
        var badFontReply = await backend.Handle(new Request("GET", "api/font",
            new Dictionary<string, string> { ["path"] = "SilverPalace/Content/Lua/sample.luac" }, [], null), "font");
        Assert.Equal(422, badFontReply.Status);

        // Inspect .luac honestly returns hexBinary (never claims decoded source)
        var luacReply = await backend.Handle(new Request("GET", "api/asset/inspect",
            new Dictionary<string, string> { ["path"] = "SilverPalace/Content/Lua/sample.luac" }, [], null), "asset/inspect");
        Assert.Equal(200, luacReply.Status);
        using (var luacDoc = JsonDocument.Parse(luacReply.Body))
        {
            Assert.Equal("hexBinary", luacDoc.RootElement.GetProperty("previewKind").GetString());
            Assert.Equal("LuaBytecode", luacDoc.RootElement.GetProperty("primaryClass").GetString());
            Assert.Contains("1B 4C 75 61", luacDoc.RootElement.GetProperty("hexDump").GetString());
        }

        // Inspect malformed JSON captures syntaxError
        var jsonReply = await backend.Handle(new Request("GET", "api/asset/inspect",
            new Dictionary<string, string> { ["path"] = "SilverPalace/Content/Scene/bad_Partition.json" }, [], null), "asset/inspect");
        Assert.Equal(200, jsonReply.Status);
        using (var jDoc = JsonDocument.Parse(jsonReply.Body))
        {
            Assert.Equal("MalformedJson", jDoc.RootElement.GetProperty("primaryClass").GetString());
            Assert.False(string.IsNullOrEmpty(jDoc.RootElement.GetProperty("syntaxError").GetString()));
        }

        // Nonexistent path returns 404
        var missReply = await backend.Handle(new Request("GET", "api/asset/inspect",
            new Dictionary<string, string> { ["path"] = "SilverPalace/Content/nope.uasset" }, [], null), "asset/inspect");
        Assert.Equal(404, missReply.Status);
    }

    private static byte[] BuildSyntheticBank(uint bankId, uint version, uint hircObjects, uint wemId, byte[] wemPayload)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.ASCII);
        w.Write(Encoding.ASCII.GetBytes("BKHD")); w.Write(8u); w.Write(version); w.Write(bankId);
        w.Write(Encoding.ASCII.GetBytes("DIDX")); w.Write(12u); w.Write(wemId); w.Write(0u); w.Write((uint)wemPayload.Length);
        w.Write(Encoding.ASCII.GetBytes("DATA")); w.Write((uint)wemPayload.Length); w.Write(wemPayload);
        w.Write(Encoding.ASCII.GetBytes("HIRC")); w.Write(4u); w.Write(hircObjects);
        return ms.ToArray();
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
