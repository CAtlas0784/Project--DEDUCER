using System.Text.Json;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class CharacterValidationSetTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public void Audit_hugin_and_all_hero_characters_for_missing_front_bangs()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;

        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var mats = new MaterialReader(pkgs);

        var allSkel = lib.Provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
                        k.StartsWith("SilverPalace/Content/ArtRes/CharRes/Hero/", StringComparison.OrdinalIgnoreCase) &&
                        k.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase) &&
                        Path.GetFileNameWithoutExtension(k).StartsWith("SK_", StringComparison.OrdinalIgnoreCase))
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // Find primary combat body per Hero
        var heroBodies = allSkel
            .Where(k => CharacterRules.Role(k) == "body" && !CharacterAssemblyResolver.IsHelperMesh(k))
            .GroupBy(k =>
            {
                var parts = k.Split('/');
                return parts.Length > 5 ? parts[5] : k;
            }, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var heroReports = new List<object>();
        foreach (var heroGroup in heroBodies)
        {
            var heroName = heroGroup.Key;
            var rootBody = heroGroup
                .OrderByDescending(p => p.Contains("/Combat/", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(p => p.Contains("_C_Body01", StringComparison.OrdinalIgnoreCase))
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                .First();

            var rawPartsInHeroFolder = allSkel
                .Where(k => k.StartsWith($"SilverPalace/Content/ArtRes/CharRes/Hero/{heroName}/", StringComparison.OrdinalIgnoreCase) &&
                            !CharacterAssemblyResolver.IsHelperMesh(k))
                .ToArray();

            var rulesParts = CharacterRules.Assemble(rootBody, allSkel);
            var diag = CharacterAssemblyResolver.Resolve(pkgs, mats, allSkel, [], rootBody);

            var hairComps = diag.Components.Where(c => c.Role == "hair" || c.Name.Contains("Hair", StringComparison.OrdinalIgnoreCase)).ToArray();
            var inactiveHairs = hairComps.Where(c => !c.DefaultActive).Select(c => c.Path).ToArray();
            var activeHairs = hairComps.Where(c => c.DefaultActive).Select(c => c.Path).ToArray();

            heroReports.Add(new
            {
                heroName,
                rootBody,
                rawHeroMeshes = rawPartsInHeroFolder.Select(Path.GetFileNameWithoutExtension).ToArray(),
                rulesParts = rulesParts.Select(p => new { p.Role, name = Path.GetFileNameWithoutExtension(p.Path) }).ToArray(),
                blueprintsInspected = diag.BlueprintsInspected,
                activeHairCount = activeHairs.Length,
                inactiveHairCount = inactiveHairs.Length,
                components = diag.Components.Select(c => new
                {
                    c.Name,
                    c.Role,
                    c.Source,
                    c.DefaultActive,
                    c.State,
                    c.AttachSocket,
                    c.BoneCount,
                    c.MatchedBoneCount,
                    c.Warnings,
                    slots = c.MaterialSlots.Select(s => new
                    {
                        s.SlotIndex,
                        s.SlotName,
                        material = Path.GetFileNameWithoutExtension(s.MaterialPath ?? ""),
                        parent = Path.GetFileNameWithoutExtension(s.ParentMaterial ?? ""),
                        s.BlendMode,
                        s.ShaderProfile,
                        hasAlphaTex = !string.IsNullOrEmpty(s.AlphaTexture),
                        missingTexCount = s.MissingTextures.Count,
                    }).ToArray(),
                }).ToArray(),
                diag.Warnings,
            });
        }

        var outDir = Path.Combine(RepoRoot, "output", "reports", "character_validation");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "character_audit.json"),
            JsonSerializer.Serialize(new { heroCount = heroReports.Count, heroes = heroReports },
                new JsonSerializerOptions { WriteIndented = true }));

        Assert.Contains(heroBodies, g => g.Key.Contains("Hugin", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Diagnose_hugin_hair_meshes_textures_and_render_before()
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

        var outDir = Path.Combine(RepoRoot, "output", "reports", "character_validation", "hugin_diag");
        var bundleDir = Path.Combine(outDir, "bundle");
        Directory.CreateDirectory(bundleDir);

        var hairPaths = new[]
        {
            "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Hair01.uasset",
            "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Hair02.uasset",
        };

        var hairMeshDetails = new List<object>();
        foreach (var hp in hairPaths)
        {
            var sk = pkgs.First<USkeletalMesh>(hp);
            var lod0 = sk?.LODModels?.FirstOrDefault();
            var sections = lod0?.Sections?.Select((sec, idx) => new
            {
                sectionIndex = idx,
                materialIndex = sec.MaterialIndex,
                numTriangles = sec.NumTriangles,
                numVertices = sec.NumVertices,
                slotName = sk?.Materials != null && sec.MaterialIndex < sk.Materials.Length ? sk.Materials[sec.MaterialIndex]?.Name : null,
            }).ToArray();
            hairMeshDetails.Add(new
            {
                path = hp,
                materials = sk?.Materials?.Select(m => m?.Name).ToArray(),
                sections,
                boundsOrigin = sk?.ImportedBounds.Origin.ToString(),
                boundsBoxExtent = sk?.ImportedBounds.BoxExtent.ToString(),
            });
        }

        var matPaths = new[]
        {
            "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Materials/Combat/MI_HuginDefault_C_Hair01_A01.uasset",
            "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Materials/Combat/MI_HuginDefault_C_Hair01_A02.uasset",
        };
        var matDetails = new List<object>();
        foreach (var mp in matPaths)
        {
            var mi = pkgs.First<UMaterialInterface>(mp);
            if (mi == null) continue;
            var col = MaterialReader.Collect(mi);
            matDetails.Add(new
            {
                path = mp,
                col.Name,
                col.ParentPath,
                col.ParentNames,
                blend = col.Blend?.ToString(),
                col.TwoSided,
                col.Clip,
                col.ShadingModel,
                textures = col.Textures.Select(t => new { t.Name, t.Path }).ToArray(),
                scalars = col.Scalars,
                vectors = col.Vectors.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.R, kv.Value.G, kv.Value.B, kv.Value.A }),
            });
        }

        var huginRoot = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Body01.uasset";
        var scene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(huginRoot, "character", BundleExportDir: bundleDir));

        File.WriteAllText(Path.Combine(outDir, "hugin_hair_diagnostic.json"),
            JsonSerializer.Serialize(new
            {
                hairMeshDetails,
                matDetails,
                sceneNodes = scene.Nodes.Select(n => new { n.Name, n.Layer, n.MeshId }).ToArray(),
                sceneMaterials = scene.Materials.Where(m => m.Name.Contains("Hair", StringComparison.OrdinalIgnoreCase)).ToArray(),
            }, new JsonSerializerOptions { WriteIndented = true }));

        var beforeFrontPng = Path.Combine(outDir, "00_hugin_before_front.png");
        var beforeHairPng = Path.Combine(outDir, "00_hugin_before_hair_closeup.png");
        var render = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "hugin_before_diag", scene, bundleDir, beforeFrontPng, 960, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace",
                ["shots"] = new object[]
                {
                    new { preset = "front", outputPath = beforeFrontPng, fovDeg = 38.0 },
                    new { preset = "face_closeup", outputPath = beforeHairPng, fovDeg = 36.0 },
                }
            }));
        Assert.True(render.Success, render.Error);
    }

    [Fact]
    public async Task Hugin_and_character_validation_set_render_cleanly_with_front_bangs()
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

        var outDir = Path.Combine(RepoRoot, "output", "reports", "character_validation");
        var huginDir = Path.Combine(outDir, "hugin_after");
        var huginBundle = Path.Combine(huginDir, "bundle");
        Directory.CreateDirectory(huginBundle);

        var huginRoot = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Body01.uasset";
        var huginScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(huginRoot, "character", BundleExportDir: huginBundle));

        // 1. Verify Hugin component assembly (single body, single face, single hat, Hair01 only, Reactor01)
        Assert.Single(huginScene.Nodes, n => n.Name.Contains("Body", StringComparison.OrdinalIgnoreCase));
        Assert.Single(huginScene.Nodes, n => n.Name.Contains("Face", StringComparison.OrdinalIgnoreCase));
        Assert.Single(huginScene.Nodes, n => n.Name.Contains("Hat", StringComparison.OrdinalIgnoreCase));
        Assert.Single(huginScene.Nodes, n => n.Name.Contains("Hair", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(huginScene.Nodes, n => n.Name.Contains("Hair01", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(huginScene.Nodes, n => n.Name.Contains("Hair02", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(huginScene.Nodes, n => n.Name.Contains("Reactor01", StringComparison.OrdinalIgnoreCase));

        // 2. Verify Hugin frontHair, hair, skin, face, eye materials
        var frontHairMat = huginScene.Materials.FirstOrDefault(m => m.SemanticClass == "frontHair");
        var mainHairMat = huginScene.Materials.FirstOrDefault(m => m.SemanticClass == "hair");
        Assert.NotNull(frontHairMat);
        Assert.NotNull(mainHairMat);
        Assert.True(frontHairMat!.DoubleSided);
        Assert.True(mainHairMat!.DoubleSided);
        Assert.NotNull(frontHairMat.BaseColorTexture);
        Assert.Contains(huginScene.Materials, m => m.SemanticClass == "characterSkin");

        var hShots = new[]
        {
            new { preset = "front", outputPath = Path.Combine(huginDir, "01_hugin_front.png"), fovDeg = 38.0 },
            new { preset = "3quarter", outputPath = Path.Combine(huginDir, "02_hugin_3quarter.png"), fovDeg = 38.0 },
            new { preset = "side", outputPath = Path.Combine(huginDir, "03_hugin_side.png"), fovDeg = 38.0 },
            new { preset = "back", outputPath = Path.Combine(huginDir, "04_hugin_back.png"), fovDeg = 38.0 },
            new { preset = "face_closeup", outputPath = Path.Combine(huginDir, "05_hugin_face_closeup.png"), fovDeg = 35.0 },
            new { preset = "hair_closeup", outputPath = Path.Combine(huginDir, "06_hugin_hair_closeup.png"), fovDeg = 36.0 },
        };
        var hRender = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "hugin_validation_6views", huginScene, huginBundle, hShots[0].outputPath, 960, 720, 24, "eevee",
            EngineOptions: new Dictionary<string, object?> { ["gameProfile"] = "silver-palace", ["shots"] = hShots }));
        Assert.True(hRender.Success, hRender.Error);
        foreach (var s in hShots) Assert.True(File.Exists(s.outputPath));

        // 3. Validate additional affected characters (Grimm, Lorin, Tinsley)
        var extraChars = new[]
        {
            ("grimm", "SilverPalace/Content/ArtRes/CharRes/Hero/Grimm/Default/Role/Meshes/Combat/SK_GrimmDefault_C_Body01.uasset"),
            ("lorin", "SilverPalace/Content/ArtRes/CharRes/Hero/Lorin/Default/Role/Meshes/Combat/SK_LorinDefault_C_Body01.uasset"),
            ("tinsley", "SilverPalace/Content/ArtRes/CharRes/Hero/Tinsley/Default/Role/Meshes/Combat/SK_TinsleyDefault_C_Body01.uasset"),
        };

        foreach (var (cid, rootPath) in extraChars)
        {
            var cDir = Path.Combine(outDir, cid);
            var cBundle = Path.Combine(cDir, "bundle");
            Directory.CreateDirectory(cBundle);
            var cScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(rootPath, "character", BundleExportDir: cBundle));
            Assert.Single(cScene.Nodes, n => n.Name.Contains("Body", StringComparison.OrdinalIgnoreCase));
            Assert.Single(cScene.Nodes, n => n.Name.Contains("Face", StringComparison.OrdinalIgnoreCase));
            Assert.True(cScene.Nodes.Count(n => n.Name.Contains("Hair", StringComparison.OrdinalIgnoreCase)) <= 1);
            if (cid == "lorin")
                Assert.DoesNotContain(cScene.Nodes, n => n.Name.Contains("Florina", StringComparison.OrdinalIgnoreCase));

            var cShots = new[]
            {
                new { preset = "front", outputPath = Path.Combine(cDir, $"01_{cid}_front.png"), fovDeg = 38.0 },
                new { preset = "hair_closeup", outputPath = Path.Combine(cDir, $"02_{cid}_hair_closeup.png"), fovDeg = 36.0 },
            };
            var cRender = await blenderBackend.RenderSceneAsync(new RenderRequest(
                $"char_val_{cid}", cScene, cBundle, cShots[0].outputPath, 960, 720, 20, "eevee",
                EngineOptions: new Dictionary<string, object?> { ["gameProfile"] = "silver-palace", ["shots"] = cShots }));
            Assert.True(cRender.Success, cRender.Error);
        }
    }
}
