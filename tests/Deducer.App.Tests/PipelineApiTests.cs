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

        // Key import/listing never leaks secret material
        var secret = new string('b', 64);
        var keyBody = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { guid = "00000000000000000000000000000000", key = secret }));
        var keyImportReply = await backend.Handle(new Request("POST", "api/keys/import", new Dictionary<string, string>(), keyBody, null), "keys/import");
        Assert.Equal(200, keyImportReply.Status);
        var keysReply = await backend.Handle(new Request("GET", "api/keys", new Dictionary<string, string>(), [], null), "keys");
        Assert.DoesNotContain(secret, Encoding.UTF8.GetString(keysReply.Body.Span), StringComparison.OrdinalIgnoreCase);
    }
}
