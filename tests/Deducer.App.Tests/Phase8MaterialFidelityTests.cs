using System.Text.Json;
using CUE4Parse.UE4.Assets.Exports.Texture;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase8MaterialFidelityTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Texture2DArray_slices_and_colorcard_world_materials_export_and_render()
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

        // 1. Inspect real UTexture2DArray from Silver Palace
        var texArrayPath = lib.Provider.Files.Keys.FirstOrDefault(k =>
            k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
            k.Contains("T_PD_PCGBLDN_CommBusiness02_TexArray_D", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(texArrayPath);

        var arr = pkgs.First<UTexture2DArray>(texArrayPath!);
        Assert.NotNull(arr);
        var arrInfo = TextureArrayConverter.Inspect(arr!);
        Assert.NotNull(arrInfo);
        Assert.True(arrInfo!.SliceCount >= 2, $"Expected >=2 slices in Texture2DArray, got {arrInfo.SliceCount}");

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase8_material_fidelity");
        var bundleDir = Path.Combine(outDir, "bundle");
        Directory.CreateDirectory(bundleDir);

        var slicePaths = new List<string>();
        for (var s = 0; s < Math.Min(arrInfo.SliceCount, 4); s++)
        {
            var png = TextureArrayConverter.ToPng(arr!, s, 512);
            Assert.NotNull(png);
            Assert.True(png!.Length > 500);
            var p = Path.Combine(outDir, $"texarray_slice_{s}.png");
            File.WriteAllBytes(p, png);
            slicePaths.Add(p);
        }

        // 2. Build 5-cell world region and verify TexArray + ColorCard metadata
        var owMap = "SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main.umap";
        var worldRes = WorldRegionBuilder.Build(worldReader, adapter, bundleDir, new WorldRegionRequest(
            owMap, HalfExtentMeters: 64f, MaxCells: 5, MaxNodes: 650, IncludePersistent: true));

        var texArrayMats = worldRes.Scene.Materials
            .Where(m => m.EngineExtensions?.ContainsKey("textureArrays") == true ||
                        (m.ExtraTextures?.Keys.Any(k => k.Contains("Slice", StringComparison.OrdinalIgnoreCase)) ?? false))
            .ToArray();
        Assert.NotEmpty(texArrayMats);

        var detailPng = Path.Combine(outDir, "01_world_colorcard_detail.png");
        var isoPng = Path.Combine(outDir, "02_world_colorcard_iso.png");
        var render = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "phase8_fidelity", worldRes.Scene, bundleDir, detailPng, 1280, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace-world",
                ["skyMode"] = "daytime",
                ["shots"] = new[]
                {
                    new { preset = "world_detail", outputPath = detailPng, fovDeg = 42.0 },
                    new { preset = "world_isometric", outputPath = isoPng, fovDeg = 46.0 },
                }
            }));
        Assert.True(render.Success, render.Error);

        File.WriteAllText(Path.Combine(outDir, "phase8_fidelity_audit.json"), JsonSerializer.Serialize(new
        {
            texArrayPath,
            texArrayInfo = arrInfo,
            exportedSliceFiles = slicePaths,
            texArrayMaterialsCount = texArrayMats.Length,
            sampleTexArrayMaterials = texArrayMats.Take(5).Select(m => new
            {
                m.Name,
                m.ParentPath,
                m.ExtraTextures,
                m.ScalarParams,
                m.VectorParams,
                m.EvidenceTags,
            }).ToArray(),
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
