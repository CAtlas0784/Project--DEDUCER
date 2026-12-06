using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Deducer.App.Tests;

public sealed class EnvironmentRoutesTests : IDisposable
{
    private readonly string _root;

    public EnvironmentRoutesTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "deducer_env_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        File.WriteAllText(Path.Combine(_root, "config", "settings.json"), "{}");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public async Task Environment_check_and_download_allowlist_and_vgmstream_zip_work_safely()
    {
        using var backend = new Backend(_root);

        // 1. GET environment/check
        var checkReply = await backend.Handle(new Request("GET", "environment/check", new Dictionary<string, string>(), [], null), "environment/check");
        Assert.Equal(200, checkReply.Status);
        using var checkDoc = JsonDocument.Parse(checkReply.Body);
        var items = checkDoc.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(items, i => i.GetProperty("id").GetString() == "blender");
        Assert.Contains(items, i => i.GetProperty("id").GetString() == "vgmstream");
        Assert.Contains(items, i => i.GetProperty("id").GetString() == "unreal54");
        Assert.Contains(items, i => i.GetProperty("id").GetString() == "renderScripts");

        // 2. POST environment/open-download rejects non-allowlisted IDs
        var badDl = await backend.Handle(new Request("POST", "environment/open-download", new Dictionary<string, string>(),
            Encoding.UTF8.GetBytes("{\"id\":\"evil\"}"), null), "environment/open-download");
        Assert.Equal(400, badDl.Status);

        // 3. POST environment/import-vgmstream-zip extracts valid zip & rejects zip-slip
        var goodZip = Path.Combine(_root, "vgm_good.zip");
        using (var za = ZipFile.Open(goodZip, ZipArchiveMode.Create))
        {
            var e = za.CreateEntry("vgmstream-cli.exe");
            using var s = e.Open();
            s.Write("MZ"u8);
        }
        var okZipReply = await backend.Handle(new Request("POST", "environment/import-vgmstream-zip", new Dictionary<string, string>(),
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { zipPath = goodZip })), null), "environment/import-vgmstream-zip");
        Assert.Equal(200, okZipReply.Status);
        Assert.True(File.Exists(Path.Combine(_root, "tools", "vgmstream", "vgmstream-cli.exe")));

        var badZip = Path.Combine(_root, "vgm_slip.zip");
        using (var za = ZipFile.Open(badZip, ZipArchiveMode.Create))
        {
            var e = za.CreateEntry("../../evil.txt");
            using var s = e.Open();
            s.Write("x"u8);
        }
        var slipReply = await backend.Handle(new Request("POST", "environment/import-vgmstream-zip", new Dictionary<string, string>(),
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { zipPath = badZip })), null), "environment/import-vgmstream-zip");
        Assert.Equal(400, slipReply.Status);
    }
}
