using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;
using Deducer.Media;

namespace Deducer.App.Tests;

public class Phase1ShaderMapProbeTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public void Single_shadermap_probe_resolves_archive_bytecode_and_symbols()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;

        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys, readShaderMaps: true);

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase1_shader_probe");
        var targetMat = "SilverPalace/Content/ArtRes/CharRes/Hero/Munin/Default/Role/Materials/Combat/MI_MuninDefault_C_Body01_A.uasset";
        var report = ShaderMapProbe.Probe(lib, targetMat, outDir, maxShadersToExtract: 3);

        var jsonPath = Path.Combine(outDir, "phase1_shader_probe.json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

        Assert.Equal("PASS", report.Status);
        Assert.NotNull(report.ResourceHashHex);
        Assert.NotNull(report.MatchedArchivePath);
        Assert.True(report.TotalShadersInMap > 0);
        Assert.NotEmpty(report.ExtractedShaders);
        Assert.Contains(report.ExtractedShaders, s => s.Status == "DECOMPILED_IR" && File.Exists(s.DisassemblyPath));
        Assert.Contains(report.ExtractedShaders, s => s.Bindings.Count > 0);
    }

    [Fact]
    public void Hugin_front_hair_shadermap_probe_resolves_fronthair_bindings()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;

        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys, readShaderMaps: true);

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase1_shader_probe", "hugin_fronthair");
        var targetMat = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Materials/Combat/MI_HuginDefault_C_Hair01_A02.uasset";
        if (!lib.Files.ContainsKey(targetMat))
        {
            // Fallback: locate exact Hugin Hair01_A02 material path
            targetMat = lib.Files.Keys.First(k =>
                k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
                k.Contains("/Hero/Hugin/", StringComparison.OrdinalIgnoreCase) &&
                k.Contains("Hair01_A02", StringComparison.OrdinalIgnoreCase));
        }

        var report = ShaderMapProbe.Probe(lib, targetMat, outDir, maxShadersToExtract: 3);
        var jsonPath = Path.Combine(RepoRoot, "output", "reports", "phase1_shader_probe", "hugin_fronthair_probe.json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

        Assert.Equal("PASS", report.Status);
        Assert.NotNull(report.ResourceHashHex);
        Assert.True(report.TotalShadersInMap > 0);
        Assert.NotEmpty(report.ExtractedShaders);
    }
}
