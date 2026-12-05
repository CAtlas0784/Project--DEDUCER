using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;
using Deducer.Media;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Deducer.App.Tests;

public class SilverPalaceTimelineTests
{
    private sealed class TestSeqSource(Packages pkgs) : ISequenceSource
    {
        public JArray? Exports(string packagePath)
        {
            try { return JArray.Parse(JsonConvert.SerializeObject(pkgs.Load(packagePath).GetExports())); }
            catch { return null; }
        }
        public PackageState State(string objectPath) =>
            pkgs.FilePath(objectPath) != null ? PackageState.Readable : PackageState.NotFound;
        public string? FilePath(string objectPath) => pkgs.FilePath(objectPath);
        public string? ModelByName(string name) => null;
    }

    private static (GameLibrary Lib, Packages Pkgs, MaterialReader Mats, IReadOnlyList<string> AllMaps)? TryOpenLive()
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
        var maps = lib.Files.Keys.Where(k => k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)).ToArray();
        return (lib, pkgs, mats, maps);
    }

    [Fact]
    public void SequenceEnvironmentResolver_resolves_SP_OW_Main_and_shot_ANIMap()
    {
        var live = TryOpenLive();
        if (live == null) return;

        using var lib = live.Value.Lib;
        var pkgs = live.Value.Pkgs;
        var mats = live.Value.Mats;
        var maps = live.Value.AllMaps;
        var world = new WorldSceneReader(pkgs, mats);
        var seqReader = new SequenceReader(new TestSeqSource(pkgs));
        var resolver = new SequenceEnvironmentResolver(pkgs, world, () => maps);

        var mainSeq = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("Chapter800_Act032_Sec001_Cut006_MAINSEQ.uasset", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(mainSeq);
        var parsedMain = seqReader.Read(mainSeq!);
        var mainEnv = resolver.Resolve(mainSeq!, parsedMain);
        Assert.Equal("auto", mainEnv.ResolutionStatus);
        Assert.NotNull(mainEnv.PrimaryMapPath);
        Assert.Contains("SP_OW_Main", mainEnv.PrimaryMapPath!, StringComparison.OrdinalIgnoreCase);

        var aniShot = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("C001_A001_S001_C012_Shot001a_MAINSEQ.uasset", StringComparison.OrdinalIgnoreCase)
            || k.Contains("C001_A001_S001_C012_Shot001a", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase));
        if (aniShot != null)
        {
            var aniEnv = resolver.Resolve(aniShot);
            Assert.NotEqual("none", aniEnv.ResolutionStatus);
            Assert.NotNull(aniEnv.PrimaryMapPath);
        }
    }

    [Fact]
    public void SequenceReader_parses_MovieSceneNiagaraSystemTrack_on_FXSEQ()
    {
        var live = TryOpenLive();
        if (live == null) return;

        using var lib = live.Value.Lib;
        var pkgs = live.Value.Pkgs;
        var seqReader = new SequenceReader(new TestSeqSource(pkgs));

        var fxSeq = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("C001_A004_S001_C003_H_Shot021a_FXSEQ.uasset", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(fxSeq);

        var seq = seqReader.Read(fxSeq!);
        Assert.Contains(seq.Tracks, t => t.Type == "vfx");
        Assert.True(
            seq.Bindings.Any(b => b.Kind == "vfx" && !string.IsNullOrEmpty(b.Model)) ||
            seq.Tracks.Any(t => t.Type == "vfx" && t.Sections.Any(s => !string.IsNullOrEmpty(s.Vfx))),
            "Expected FXSEQ to expose a NiagaraSystem asset path on binding or vfx section.");
    }
}
