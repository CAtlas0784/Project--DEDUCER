using System.Text;
using Deducer.Core.Archives;
using Deducer.Core.Diagnostics;
using Deducer.Core.Config;
using Deducer.Core.Security;
using Deducer.Media;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Deducer.App.Tests;

/// <summary>Temporary probe: prints how the environment resolver ranks candidates for every Cut MAINSEQ. Needs %TEMP%\deducer-resolver-probe.txt holding the output path.</summary>
public class ResolverProbe
{
    private sealed class Src(Packages pkgs) : ISequenceSource
    {
        public JArray? Exports(string p) { try { return JArray.Parse(JsonConvert.SerializeObject(pkgs.Load(p).GetExports())); } catch { return null; } }
        public PackageState State(string o) => pkgs.FilePath(o) != null ? PackageState.Readable : PackageState.NotFound;
        public string? FilePath(string o) => pkgs.FilePath(o);
        public string? ModelByName(string n) => null;
    }

    [Fact]
    public void Dump()
    {
        var specFile = Path.Combine(Path.GetTempPath(), "deducer-resolver-probe.txt");
        if (!File.Exists(specFile)) return;
        var outFile = File.ReadAllText(specFile).Trim();
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var settings = DeducerSettings.Load(root);
        var scan = ContainerScanner.Scan(settings.GameDir!, KeyDiscoveryService.DiscoverAll(root, settings, new SecureKeyStore()));
        using var lib = GameLibrary.Open(settings.GameDir!, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var maps = lib.Files.Keys.Where(k => k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)).ToArray();
        var reader = new SequenceReader(new Src(pkgs));
        var resolver = new SequenceEnvironmentResolver(pkgs, new WorldSceneReader(pkgs, new MaterialReader(pkgs)), () => maps, p => { try { return reader.Read(p); } catch { return null; } });
        var sb = new StringBuilder();
        foreach (var seq in lib.Files.Keys.Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && new[] { "Chapter800_Act032_Sec001_Cut002_H_MAINSEQ", "Chapter001_Act001_Sec001_Cut011_MAINSEQ", "Chapter000_Act001_Sec001_Cut020_H_MAINSEQ" }.Any(n => k.Contains(n, StringComparison.OrdinalIgnoreCase))).Order())
        {
            var t0 = Environment.TickCount64;
            try
            {
                var info = resolver.Resolve(seq, reader.Read(seq));
                sb.AppendLine($"{Path.GetFileNameWithoutExtension(seq)} | {info.ResolutionStatus} | {info.PrimaryMapName} via {info.Method} | {Environment.TickCount64 - t0}ms | stage {(info.StageBounds is { } stage ? string.Join(",", stage.Center.Select(v => Math.Round(v))) + " n=" + stage.SampleCount : "none")} | cands: {string.Join(", ", info.CandidateMaps.Select(c => c.Name + ":" + c.Source))}");
            }
            catch (Exception e) { sb.AppendLine($"{Path.GetFileNameWithoutExtension(seq)} | ERROR {e.Message}"); }
            File.WriteAllText(outFile, sb.ToString());
        }
        File.WriteAllText(outFile, sb.ToString());
    }
}
