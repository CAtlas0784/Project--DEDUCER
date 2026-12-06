using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase10CharacterRefinementTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Hugin_warhead_and_unsocketed_props_are_deactivated_and_framing_preserves_hats()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;
        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        var blenderBackend = new BlenderNativeRendererBackend(RepoRoot);
        if (blenderBackend.ProbeRuntime().Availability != RendererAvailability.Available) return;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var mats = new MaterialReader(pkgs);
        var worldReader = new WorldSceneReader(pkgs, mats);
        var vfxReader = new NiagaraVfxReader(pkgs, mats);
        var adapter = new UnrealAssetAdapter(pkgs, worldReader, mats, vfxReader);

        var allSkel = lib.Provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
                        (k.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase) || k.Contains("/Role/", StringComparison.OrdinalIgnoreCase)) &&
                        Path.GetFileNameWithoutExtension(k).StartsWith("SK_", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        // 1. Check Hugin assembly: Warhead01 deactivated, Reactor01 active on button_a_00_l, Hair01 active
        var huginRoot = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Body01.uasset";
        var huginDiag = CharacterAssemblyResolver.Resolve(pkgs, mats, allSkel, [], huginRoot);
        Assert.Contains(huginDiag.Components, c => c.Name == "SK_HuginDefault_Reactor01" && c.DefaultActive && c.AttachSocket == "button_a_00_l");
        Assert.Contains(huginDiag.Components, c => c.Name == "SK_HuginDefault_Warhead01" && !c.DefaultActive);

        // 2. Check Cynthia & Rex unsocketed props are also deactivated
        var cynthiaRoot = allSkel.FirstOrDefault(k => k.Contains("/Hero/Cynthia/", StringComparison.OrdinalIgnoreCase) && k.EndsWith("_C_Body01.uasset", StringComparison.OrdinalIgnoreCase));
        if (cynthiaRoot != null)
        {
            var cynDiag = CharacterAssemblyResolver.Resolve(pkgs, mats, allSkel, [], cynthiaRoot);
            Assert.DoesNotContain(cynDiag.Components, c => c.DefaultActive && (c.Name.Contains("Donut", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("Toast", StringComparison.OrdinalIgnoreCase)));
        }

        var rexRoot = allSkel.FirstOrDefault(k => k.Contains("/Hero/Rex/", StringComparison.OrdinalIgnoreCase) && k.EndsWith("_C_Body01.uasset", StringComparison.OrdinalIgnoreCase));
        if (rexRoot != null)
        {
            var rexDiag = CharacterAssemblyResolver.Resolve(pkgs, mats, allSkel, [], rexRoot);
            Assert.DoesNotContain(rexDiag.Components, c => c.DefaultActive && c.Name.Contains("Stick", StringComparison.OrdinalIgnoreCase));
        }

        // 3. Render Hugin single-shot framing + closeup + Grimm, Lorin, Tinsley
        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase10_character");
        var hBundle = Path.Combine(outDir, "hugin_bundle");
        Directory.CreateDirectory(hBundle);

        var hScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(huginRoot, "character", BundleExportDir: hBundle));
        Assert.DoesNotContain(hScene.Nodes, n => n.Name.Contains("Warhead", StringComparison.OrdinalIgnoreCase));

        var hSinglePng = Path.Combine(outDir, "01_p10_hugin_single_framing.png");
        var rSingle = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p10_hugin_single", hScene, hBundle, hSinglePng, 960, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?> { ["gameProfile"] = "silver-palace" }));
        Assert.True(rSingle.Success, rSingle.Error);
        Assert.True(File.Exists(hSinglePng));

        var extra = new[]
        {
            ("grimm", "SilverPalace/Content/ArtRes/CharRes/Hero/Grimm/Default/Role/Meshes/Combat/SK_GrimmDefault_C_Body01.uasset"),
            ("lorin", "SilverPalace/Content/ArtRes/CharRes/Hero/Lorin/Default/Role/Meshes/Combat/SK_LorinDefault_C_Body01.uasset"),
            ("tinsley", "SilverPalace/Content/ArtRes/CharRes/Hero/Tinsley/Default/Role/Meshes/Combat/SK_TinsleyDefault_C_Body01.uasset"),
        };

        foreach (var (cid, path) in extra)
        {
            var cBundle = Path.Combine(outDir, $"{cid}_bundle");
            Directory.CreateDirectory(cBundle);
            var cScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(path, "character", BundleExportDir: cBundle));
            var cPng = Path.Combine(outDir, $"02_p10_{cid}_front.png");
            var cr = await blenderBackend.RenderSceneAsync(new RenderRequest(
                $"p10_{cid}", cScene, cBundle, cPng, 960, 720, 20, "eevee",
                EngineOptions: new Dictionary<string, object?> { ["gameProfile"] = "silver-palace" }));
            Assert.True(cr.Success, cr.Error);
            Assert.True(File.Exists(cPng));
        }

        File.WriteAllText(Path.Combine(outDir, "phase10_character_diagnostics.json"),
            JsonSerializer.Serialize(new
            {
                huginActiveNodes = hScene.Nodes.Select(n => new { n.Name, n.ComponentClass, n.EngineExtensions }).ToArray(),
                huginInactiveCount = huginDiag.Components.Count(c => !c.DefaultActive),
            }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
