using System.Text;
using System.Text.Json;
using Deducer.App;

namespace Deducer.App.Tests;

public sealed class PipelineApiTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("deducer-app-api-").FullName;

    public PipelineApiTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        Directory.CreateDirectory(Path.Combine(_root, "Data"));
        File.WriteAllText(Path.Combine(_root, "config", "settings.json"), JsonSerializer.Serialize(new
        {
            game_dir = "",
            output_dir = "output",
            cache_dir = "cache",
            auto_process_on_launch = false,
        }));
        File.WriteAllText(Path.Combine(_root, "Data", "locked_known_names.tsv"),
            "pakchunk10-WindowsClient\t/Game/ArtRes/CharRes/Hero/Munin/SK_Munin\r\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public async Task Backend_handles_known_asset_import_search_and_pipeline_status_without_game_dir()
    {
        using var backend = new Backend(_root);

        var statusReply = await backend.Handle(new Request("GET", "api/pipeline/status", new Dictionary<string, string>(), [], null), "pipeline/status");
        Assert.Equal(200, statusReply.Status);

        var tsvPath = Path.Combine(_root, "Data", "locked_known_names.tsv");
        var importBody = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { path = tsvPath, sourceBuild = "1.0.63.6", confirmReplace = true }));
        var importReply = await backend.Handle(new Request("POST", "api/known-assets/import", new Dictionary<string, string>(), importBody, null), "known-assets/import");
        Assert.Equal(200, importReply.Status);

        var searchReply = await backend.Handle(new Request("GET", "api/known-assets", new Dictionary<string, string> { ["q"] = "Munin" }, [], null), "known-assets");
        Assert.Equal(200, searchReply.Status);
        var doc = JsonDocument.Parse(searchReply.Body);
        Assert.Equal(1, doc.RootElement.GetProperty("total").GetInt32());
        Assert.Equal("KNOWN_PATH_ONLY", doc.RootElement.GetProperty("items")[0].GetProperty("status").GetString());

        // Key preview & import never leak secret material
        var secret = new string('b', 64);
        var previewBody = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { guid = "00000000000000000000000000000000", key = secret }));
        var previewReply = await backend.Handle(new Request("POST", "api/keys/preview", new Dictionary<string, string>(), previewBody, null), "keys/preview");
        Assert.Equal(200, previewReply.Status);
        var previewText = Encoding.UTF8.GetString(previewReply.Body.Span);
        Assert.DoesNotContain(secret, previewText, StringComparison.OrdinalIgnoreCase);
        Assert.True(JsonDocument.Parse(previewReply.Body).RootElement.GetProperty("canImport").GetBoolean());

        var keyImportReply = await backend.Handle(new Request("POST", "api/keys/import", new Dictionary<string, string>(), previewBody, null), "keys/import");
        Assert.Equal(200, keyImportReply.Status);
        var keysReply = await backend.Handle(new Request("GET", "api/keys", new Dictionary<string, string>(), [], null), "keys");
        Assert.DoesNotContain(secret, Encoding.UTF8.GetString(keysReply.Body.Span), StringComparison.OrdinalIgnoreCase);
        var keysRoot = JsonDocument.Parse(keysReply.Body).RootElement;
        Assert.True(keysRoot.TryGetProperty("executableInspections", out _));
        Assert.True(keysRoot.TryGetProperty("missingGuids", out _));

        var provReply = await backend.Handle(new Request("GET", "api/asset/provenance", new Dictionary<string, string> { ["path"] = "/Game/ArtRes/CharRes/Hero/Munin/SK_Munin" }, [], null), "asset/provenance");
        Assert.Equal(200, provReply.Status);
        var provRoot = JsonDocument.Parse(provReply.Body).RootElement;
        Assert.Equal("/Game/ArtRes/CharRes/Hero/Munin/SK_Munin", provRoot.GetProperty("sourcePath").GetString());
        Assert.Equal("pakchunk10-WindowsClient", provRoot.GetProperty("containerName").GetString());
        Assert.Equal("KNOWN_PATH_ONLY", provRoot.GetProperty("knownIndexStatus").GetString());
        Assert.DoesNotContain(secret, Encoding.UTF8.GetString(provReply.Body.Span), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Backend_serves_library_unsupported_and_library_file_with_traversal_protection()
    {
        using var backend = new Backend(_root);

        var unsupReply = await backend.Handle(new Request("GET", "api/library/unsupported", new Dictionary<string, string>(), [], null), "library/unsupported");
        Assert.Equal(200, unsupReply.Status);
        using (var doc = JsonDocument.Parse(unsupReply.Body))
            Assert.Equal(0, doc.RootElement.GetProperty("total").GetInt32());

        var extReply = await backend.Handle(new Request("GET", "api/library/extracted", new Dictionary<string, string>(), [], null), "library/extracted");
        Assert.Equal(200, extReply.Status);
        using (var doc = JsonDocument.Parse(extReply.Body))
        {
            Assert.True(doc.RootElement.TryGetProperty("unsupportedCount", out _));
            Assert.True(doc.RootElement.TryGetProperty("categories", out _));
            Assert.True(doc.RootElement.TryGetProperty("formats", out _));
        }

        var extractedRoot = Deducer.Core.Pipeline.ExtractionService.ExtractedRoot(Path.Combine(_root, "output"), "", "");
        var svgFile = Path.Combine(extractedRoot, "UI", "sample.svg");
        Directory.CreateDirectory(Path.GetDirectoryName(svgFile)!);
        File.WriteAllText(svgFile, "<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>");

        var okFile = await backend.Handle(new Request("GET", "api/library/file", new Dictionary<string, string> { ["path"] = "UI/sample.svg" }, [], null), "library/file");
        Assert.Equal(200, okFile.Status);
        Assert.StartsWith("image/svg+xml", okFile.ContentType, StringComparison.OrdinalIgnoreCase);

        var traversal = await backend.Handle(new Request("GET", "api/library/file", new Dictionary<string, string> { ["path"] = "../escape.svg" }, [], null), "library/file");
        Assert.Equal(400, traversal.Status);

        var missing = await backend.Handle(new Request("GET", "api/library/file", new Dictionary<string, string> { ["path"] = "UI/missing.svg" }, [], null), "library/file");
        Assert.Equal(404, missing.Status);
    }

    [Fact]
    public async Task Backend_handles_first_run_setup_and_status_without_exposing_secrets()
    {
        var secret = new string('e', 64);
        var fakeGame = Path.Combine(_root, "MockGame");
        Directory.CreateDirectory(Path.Combine(fakeGame, "SilverPalace", "Content", "Paks"));

        using var backend = new Backend(_root);

        var statusReply = await backend.Handle(new Request("GET", "api/status", new Dictionary<string, string>(), [], null), "status");
        Assert.Equal(200, statusReply.Status);
        using (var stDoc = JsonDocument.Parse(statusReply.Body))
            Assert.False(stDoc.RootElement.GetProperty("ready").GetBoolean());

        var filesReply = await backend.Handle(new Request("GET", "api/files", new Dictionary<string, string>(), [], null), "files");
        Assert.Equal(503, filesReply.Status);

        var badFolderBody = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { gameDir = Path.Combine(_root, "Nowhere"), aesKey = secret }));
        var badFolderReply = await backend.Handle(new Request("POST", "api/setup", new Dictionary<string, string>(), badFolderBody, null), "setup");
        Assert.Equal(200, badFolderReply.Status);
        Assert.False(JsonDocument.Parse(badFolderReply.Body).RootElement.GetProperty("ready").GetBoolean());

        var okSetupBody = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { gameDir = fakeGame, aesKey = secret, keyFrom = "", audioDecoder = "" }));
        var okSetupReply = await backend.Handle(new Request("POST", "api/setup", new Dictionary<string, string>(), okSetupBody, null), "setup");
        Assert.Equal(200, okSetupReply.Status);
        Assert.True(JsonDocument.Parse(okSetupReply.Body).RootElement.GetProperty("ready").GetBoolean());

        var getSetupReply = await backend.Handle(new Request("GET", "api/setup", new Dictionary<string, string>(), [], null), "setup");
        Assert.Equal(200, getSetupReply.Status);
        var setupText = Encoding.UTF8.GetString(getSetupReply.Body.Span);
        Assert.DoesNotContain(secret, setupText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"aesKey\"", setupText, StringComparison.Ordinal);
        Assert.True(JsonDocument.Parse(getSetupReply.Body).RootElement.GetProperty("keySet").GetBoolean());
        Assert.True(JsonDocument.Parse(getSetupReply.Body).RootElement.GetProperty("gameFound").GetBoolean());
    }
}
