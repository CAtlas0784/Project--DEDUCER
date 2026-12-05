using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;
using Deducer.Media;

namespace Deducer.App.Tests;

public class SilverPalaceCharacterTests
{
    private static (GameLibrary Lib, Packages Pkgs, MaterialReader Mats, IReadOnlyList<string> Skeletal, IReadOnlyList<string> Static)? TryOpenLive()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        if (!File.Exists(Path.Combine(root, "config", "settings.json")))
            return null;

        var settings = DeducerSettings.Load(root);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir))
            return null;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(root, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var mats = new MaterialReader(pkgs);
        var skel = lib.Files.Keys.Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
            (k.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase) || k.Contains("/Role/", StringComparison.OrdinalIgnoreCase)) &&
            Path.GetFileNameWithoutExtension(k).StartsWith("SK_", StringComparison.OrdinalIgnoreCase)).ToArray();
        var stat = Array.Empty<string>();
        return (lib, pkgs, mats, skel, stat);
    }

    [Fact]
    public void CharacterAssemblyResolver_discovers_all_hero_boss_and_modular_npc_components()
    {
        var live = TryOpenLive();
        if (live == null) return;

        using var lib = live.Value.Lib;
        var pkgs = live.Value.Pkgs;
        var mats = live.Value.Mats;
        var skel = live.Value.Skeletal;
        var stat = live.Value.Static;

        // 1. Hero: MuninDefault (Body01, Face01, Hair01, Hair02, Hat01, Blueprints, excludes Physics_Rendering)
        var munin = skel.FirstOrDefault(p => p.EndsWith("/SK_MuninDefault_C_Body01.uasset", StringComparison.OrdinalIgnoreCase));
        if (munin != null)
        {
            var rep = CharacterAssemblyResolver.Resolve(pkgs, mats, skel, stat, munin);
            Assert.True(rep.LoadedCount >= 4);
            Assert.Equal(0, rep.MissingCount);
            Assert.Contains(rep.Components, c => c.Name.Contains("Hair01", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(rep.Components, c => c.Name.Contains("Hair02", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(rep.Components, c => c.Name.Contains("Hat01", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(rep.Components, c => c.Name.Contains("Physics_Rendering", StringComparison.OrdinalIgnoreCase));
        }

        // 2. Modular NPC Class_C: YoungWoman (resolves Up, Down, Face, Hair across sibling Meshes/ subfolders)
        var npc = skel.FirstOrDefault(p => p.EndsWith("/SK_C_YoungWoman_Up200001_A1B1.uasset", StringComparison.OrdinalIgnoreCase));
        if (npc != null)
        {
            var rep = CharacterAssemblyResolver.Resolve(pkgs, mats, skel, stat, npc);
            Assert.True(rep.LoadedCount >= 4);
            Assert.Contains(rep.Components, c => c.Path.Contains("/Meshes/Down/", StringComparison.OrdinalIgnoreCase) && c.DefaultActive);
            Assert.Contains(rep.Components, c => c.Path.Contains("/Meshes/Face/", StringComparison.OrdinalIgnoreCase) && c.DefaultActive);
            Assert.Contains(rep.Components, c => c.Path.Contains("/Meshes/Hair/", StringComparison.OrdinalIgnoreCase) && c.DefaultActive);
        }

        // 3. Fire character: MrWatchBurn
        var watch = skel.FirstOrDefault(p => p.EndsWith("/SK_MrWatchBurn_Body01_A.uasset", StringComparison.OrdinalIgnoreCase));
        if (watch != null)
        {
            var rep = CharacterAssemblyResolver.Resolve(pkgs, mats, skel, stat, watch);
            Assert.True(rep.LoadedCount >= 1);
            Assert.Equal(0, rep.MissingCount);
        }
    }
}
