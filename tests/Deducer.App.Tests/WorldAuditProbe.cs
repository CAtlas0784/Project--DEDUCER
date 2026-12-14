using System.Text;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.UObject;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;
using Deducer.Core.Tables;
using Deducer.Media;

namespace Deducer.App.Tests;

/// <summary>
/// Audit of what WorldSceneReader leaves out, over every persistent map and its generated cells. Writes to the file
/// named by DEDUCER_AUDIT_OUT and does nothing when that is unset. DEDUCER_AUDIT_CELLS=0 leaves the cells out.
/// </summary>
public class WorldAuditProbe
{
    private const int InstanceCap = 20_000; // mirrors the private WorldSceneReader.MaxInstancesPerComponent

    /// <summary>
    /// Classes the scene reader leaves out on purpose because they draw nothing here or are drawn by another route: lights
    /// (MapLightReader), pure transforms, editor-only helpers, collision volumes and PCG generator logic. A class that is not
    /// in this set and is skipped is a gap in the TSV column <c>skipped_unclassified_top3</c>.
    /// </summary>
    private static bool IsAccountedFor(string type) =>
        type is "SceneComponent" or "PointLightComponent" or "SpotLightComponent" or "DirectionalLightComponent" or "RectLightComponent" or
            "ArrowComponent" or "BillboardComponent" or "BrushComponent" or "BoxComponent" or "SphereComponent" or "CapsuleComponent" or
            "SplineComponent" || type.StartsWith("PCG", StringComparison.Ordinal) && !type.Contains("Mesh", StringComparison.Ordinal)
            && !type.Contains("ISM", StringComparison.Ordinal) && !type.Contains("SM", StringComparison.Ordinal);

    private sealed class Skipped
    {
        public string Props = "";
        public int Count, AsStaticMeshComponent, WithStaticMesh, TakenAsActor, Maps;

        public void Add(Skipped o)
        {
            Count += o.Count; AsStaticMeshComponent += o.AsStaticMeshComponent;
            WithStaticMesh += o.WithStaticMesh; TakenAsActor += o.TakenAsActor;
        }

        public override string ToString() =>
            $"count={Count} isUStaticMeshComponent={AsStaticMeshComponent} hasStaticMesh={WithStaticMesh} takenAsActor={TakenAsActor}";
    }

    private sealed class MapStats
    {
        public readonly SortedDictionary<string, Skipped> Skipped = new(StringComparer.Ordinal);
        public readonly SortedDictionary<string, int> EmptyIsm = new(StringComparer.Ordinal);    // really no instances
        public readonly SortedDictionary<string, int> UnmappedIsm = new(StringComparer.Ordinal); // instances never read
        public readonly Dictionary<string, string> UnmappedIsmProperties = new(StringComparer.Ordinal);
        public readonly SortedDictionary<string, int> ParentInOtherPackage = new(StringComparer.Ordinal);
        public readonly SortedDictionary<string, int> ParentMissing = new(StringComparer.Ordinal);
        public readonly List<string> CapHits = [];
        public readonly List<string> Errors = [];
        public int Components;
    }

    [Fact]
    public void Audit()
    {
        var outFile = Environment.GetEnvironmentVariable("DEDUCER_AUDIT_OUT");
        if (string.IsNullOrWhiteSpace(outFile)) return;
        var withCells = Environment.GetEnvironmentVariable("DEDUCER_AUDIT_CELLS") != "0";

        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var settings = DeducerSettings.Load(root);
        var scan = ContainerScanner.Scan(settings.GameDir!, KeyDiscoveryService.DiscoverAll(root, settings, new SecureKeyStore()));
        using var lib = GameLibrary.Open(settings.GameDir!, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var reader = new WorldSceneReader(pkgs, new MaterialReader(pkgs));

        var catalog = reader.BuildMapCatalog();
        var persistent = catalog.Where(m => !m.IsGenerated).Select(m => m.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A generated map whose parent is not there is audited on its own, so nothing is left out.
        var groups = catalog
            .Where(m => withCells || !m.IsGenerated)
            .GroupBy(m => m.IsGenerated && m.ParentMapPath is { } p && persistent.Contains(p) ? p : m.Path, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        // DEDUCER_AUDIT_FILTER: a regex on the map path. DEDUCER_AUDIT_TSV is appended to as maps finish and a map already in it is
        // skipped, so a run that is stopped (a full run is hours) continues where it ended.
        if (Environment.GetEnvironmentVariable("DEDUCER_AUDIT_FILTER") is { Length: > 0 } filter)
            groups = groups.Where(g => System.Text.RegularExpressions.Regex.IsMatch(g.Key, filter)).ToArray();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const string header = "map\tcomponents\tskipped_total\tskipped_top3\tskipped_unclassified\tskipped_unclassified_top3\tunresolved_parents\tunmapped_ism\tsublevels_listed\tsublevels_readable\tcells\tcells_unreadable\tpackages\tnotes";
        var tsvFile = Environment.GetEnvironmentVariable("DEDUCER_AUDIT_TSV");
        if (!string.IsNullOrWhiteSpace(tsvFile) && File.Exists(tsvFile))
            foreach (var line in File.ReadLines(tsvFile).Skip(1)) done.Add(line.Split('\t')[0]);
        else if (!string.IsNullOrWhiteSpace(tsvFile)) File.WriteAllText(tsvFile, header + "\n");

        var totals = new SortedDictionary<string, Skipped>(StringComparer.Ordinal);
        var listedBy = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase); // sublevel file -> maps
        File.AppendAllText(outFile, $"World audit: {groups.Length} maps, cells {(withCells ? "included" : "left out")}\n");

        for (var g = 0; g < groups.Length; g++)
        {
            var map = groups[g].Key;
            if (done.Contains(map)) continue;
            var stats = new MapStats();
            var tplCache = new Dictionary<string, UObject?>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in groups[g])
            {
                try { Walk(pkgs, item.Path, tplCache, stats); }
                catch (Exception e) { stats.Errors.Add($"{item.Path}: {e.Message}"); }
            }

            var unreadable = new List<string>();
            var cellStates = "";
            int listed = 0, readable = 0, cellCount = 0, cellBad = 0;
            if (persistent.Contains(map))
            {
                try
                {
                    var overview = reader.ReadOverview(map);
                    listed = overview.StreamingLevels.Count; readable = overview.StreamingLevels.Count(x => x.State == "readable");
                    cellCount = overview.Cells.Count; cellBad = overview.Cells.Count(c => c.State != "readable");
                    foreach (var s in overview.StreamingLevels)
                    {
                        if (s.State != "readable") unreadable.Add($"{s.SourceKind} {s.Name}: {s.PackagePath} ({s.State})");
                        if (s.PackagePath is not { } path) continue;
                        var file = pkgs.FilePath(path) ?? path;
                        if (!listedBy.TryGetValue(file, out var maps)) listedBy[file] = maps = new(StringComparer.OrdinalIgnoreCase);
                        maps.Add(map);
                    }
                    var bad = overview.Cells.Where(c => c.State != "readable").ToArray();
                    if (bad.Length > 0)
                        cellStates = $"unreadable cells: {bad.Length} of {overview.Cells.Count} ({Counts(bad.GroupBy(c => c.State).ToDictionary(x => x.Key, x => x.Count()))}), " +
                                     $"first: {string.Join(", ", bad.Take(5).Select(c => $"{c.Name}={c.PackagePath}"))}";
                }
                catch (Exception e) { stats.Errors.Add($"overview: {e.Message}"); }
            }

            foreach (var (name, s) in stats.Skipped)
            {
                if (!totals.TryGetValue(name, out var t)) totals[name] = t = new Skipped();
                t.Add(s);
                t.Maps++;
            }

            var top3 = string.Join(" ", stats.Skipped.OrderByDescending(x => x.Value.Count).Take(3).Select(x => $"{x.Key}={x.Value.Count}"));
            var gaps = stats.Skipped.Where(x => !IsAccountedFor(x.Key)).OrderByDescending(x => x.Value.Count).ToArray();
            var gapTop3 = string.Join(" ", gaps.Take(3).Select(x => $"{x.Key}={x.Value.Count}"));
            var note = string.Join("; ", new[] { stats.Errors.Count > 0 ? $"{stats.Errors.Count} errors" : null, stats.CapHits.Count > 0 ? $"{stats.CapHits.Count} cap hits" : null,
                stats.EmptyIsm.Count > 0 ? $"empty ISM {Counts(stats.EmptyIsm)}" : null }.Where(x => x != null));
            var row = (string.Join('\t', map, stats.Components, stats.Skipped.Values.Sum(x => x.Count), top3, gaps.Sum(x => x.Value.Count), gapTop3, stats.ParentMissing.Values.Sum() + stats.ParentInOtherPackage.Values.Sum(),
                stats.UnmappedIsm.Values.Sum(), listed, readable, cellCount, cellBad, groups[g].Count(), note));
            if (!string.IsNullOrWhiteSpace(tsvFile)) File.AppendAllText(tsvFile, row + "\n");
            var sb = new StringBuilder($"\n=== [{g + 1}/{groups.Length}] {map} ({groups[g].Count()} packages)\n");
            foreach (var (name, s) in stats.Skipped) sb.AppendLine($"  skipped {name}: {s} first-properties=[{s.Props}]");
            if (stats.EmptyIsm.Count > 0) sb.AppendLine($"  ISM without instances: {Counts(stats.EmptyIsm)}");
            if (stats.UnmappedIsm.Count > 0) sb.AppendLine($"  ISM class whose instances are not read: {Counts(stats.UnmappedIsm)}");
            foreach (var (name, props) in stats.UnmappedIsmProperties) sb.AppendLine($"    {name} properties: {props}");
            if (stats.ParentMissing.Count > 0) sb.AppendLine($"  unresolved parent (missing): {Counts(stats.ParentMissing)}");
            if (stats.ParentInOtherPackage.Count > 0) sb.AppendLine($"  unresolved parent (other package): {Counts(stats.ParentInOtherPackage)}");
            sb.AppendLine($"  instance-cap hits: {stats.CapHits.Count}");
            foreach (var hit in stats.CapHits) sb.AppendLine($"    {hit}");
            foreach (var s in unreadable) sb.AppendLine($"  unreadable sublevel {s}");
            if (cellStates.Length > 0) sb.AppendLine($"  {cellStates}");
            foreach (var error in stats.Errors.Take(50)) sb.AppendLine($"  ERROR {error}");
            if (stats.Errors.Count > 50) sb.AppendLine($"  ERROR ... {stats.Errors.Count - 50} more");
            File.AppendAllText(outFile, sb.ToString());
        }

        var summary = new StringBuilder("\n=== Skipped component classes, all maps\n");
        foreach (var (name, s) in totals.OrderByDescending(x => x.Value.Count))
            summary.AppendLine($"  {name}: {s} maps={s.Maps}");
        File.AppendAllText(outFile, summary.ToString());

        try { File.AppendAllText(outFile, DungeonTable(lib, pkgs, listedBy)); }
        catch (Exception e) { File.AppendAllText(outFile, $"\nc_dungeonsublevelsdata ERROR {e.Message}\n"); }
    }

    /// <summary>Writes <see cref="WorldSceneReader.BuildLevelIndex"/> (every persistent map: streaming list, bounds, World Partition) to DEDUCER_LEVEL_INDEX_OUT.</summary>
    [Fact]
    public void LevelIndex()
    {
        var outFile = Environment.GetEnvironmentVariable("DEDUCER_LEVEL_INDEX_OUT");
        if (string.IsNullOrWhiteSpace(outFile)) return;
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var settings = DeducerSettings.Load(root);
        var scan = ContainerScanner.Scan(settings.GameDir!, KeyDiscoveryService.DiscoverAll(root, settings, new SecureKeyStore()));
        using var lib = GameLibrary.Open(settings.GameDir!, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var index = new WorldSceneReader(pkgs, new MaterialReader(pkgs)).BuildLevelIndex();
        File.WriteAllText(outFile, System.Text.Json.JsonSerializer.Serialize(index, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));
    }

    /// <summary>Follows the branch order of WorldSceneReader.BuildCachedScene.</summary>
    private static void Walk(Packages pkgs, string path, Dictionary<string, UObject?> tplCache, MapStats stats)
    {
        var gf = pkgs.File(path);
        if (gf.Size > WorldSceneReader.MaxPackageBytes) throw new InvalidDataException($"over the package size limit ({gf.Size:N0} B)");
        var pkg = pkgs.Load(path);
        var exports = pkg.GetExports().ToArray();
        var exportPaths = exports.Select(e => e.GetPathName()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < exports.Length; i++)
        {
            var exp = exports[i];
            var type = exp.ExportType;
            try
            {
                if (type is "World" or "Level" or "WorldSettings" or "Model" or "MetaData" or "BodySetup" or "NavigationSystemModuleConfig")
                    continue;

                if (type.Contains("FastGeo", StringComparison.OrdinalIgnoreCase))
                {
                    if (pkg is not IoPackage io) continue;
                    var fastGeo = SilverPalaceFastGeoReader.Read(io, gf, i);
                    stats.Errors.AddRange(fastGeo.Warnings.Select(w => $"{path} FastGeo: {w}"));
                    foreach (var c in fastGeo.Components)
                        if (c.Visible && c.InstanceTransforms.Count > InstanceCap)
                            stats.CapHits.Add($"{path} FastGeo {c.ComponentName}: {c.InstanceTransforms.Count}");
                    continue;
                }

                var landscape = type.Equals("LandscapeComponent", StringComparison.OrdinalIgnoreCase);
                var meshBranch = !landscape && (exp is UStaticMeshComponent || type is
                    "StaticMeshComponent" or "InstancedStaticMeshComponent" or "HierarchicalInstancedStaticMeshComponent" or
                    "FoliageInstancedStaticMeshComponent" or "PCGBuildingStaticMeshComponent" or "PCGManagedISMComponent"
                    // the reader's own rule for skeletal meshes and classes it does not name (water, road snapshots, interior proxies)
                    || WorldSceneReader.IsSkeletalMeshComponent(exp) || WorldSceneReader.IsOtherStaticMeshComponent(exp));

                var isComponent = meshBranch || landscape || type.EndsWith("Component", StringComparison.Ordinal) ||
                                  type.EndsWith("Component_C", StringComparison.Ordinal) ||
                                  exp.Properties.Any(p => p.Name.Text is "AttachParent" or "RelativeLocation");
                if (!isComponent) continue;
                stats.Components++;

                if (Index(exp, "AttachParent", tplCache) is { IsNull: false } parent)
                {
                    var parentPath = Packages.ObjectPath(parent);
                    if (parentPath == null || !exportPaths.Contains(parentPath))
                        Count(parent.IsImport && parentPath != null ? stats.ParentInOtherPackage : stats.ParentMissing, type);
                }

                if (meshBranch)
                {
                    if (exp is UInstancedStaticMeshComponent ism)
                    {
                        var instances = ism.PerInstanceSMData?.Length ?? 0;
                        if (instances == 0) Count(stats.EmptyIsm, type);
                        if (instances > InstanceCap) stats.CapHits.Add($"{path} {exp.Name}: {instances}");
                    }
                    else if (type.Contains("Instanced", StringComparison.OrdinalIgnoreCase) || type.Contains("ISM", StringComparison.Ordinal))
                    {
                        Count(stats.UnmappedIsm, type);
                        stats.UnmappedIsmProperties.TryAdd(type, string.Join(",", exp.Properties.Select(p => p.Name.Text)));
                    }
                    continue;
                }
                if (landscape) continue;

                // Everything left draws nothing in the world reader, including the lights and SceneComponents it lists.
                if (!stats.Skipped.TryGetValue(type, out var s)) stats.Skipped[type] = s = new Skipped();
                if (s.Count++ == 0) s.Props = string.Join(",", exp.Properties.Select(p => p.Name.Text).Take(24));
                if (exp is UStaticMeshComponent) s.AsStaticMeshComponent++;
                if (Index(exp, "StaticMesh", tplCache) is { IsNull: false }) s.WithStaticMesh++;
                var sceneListed = type is "SceneComponent" or "PointLightComponent" or "SpotLightComponent" or "DirectionalLightComponent" or "ProceduralMeshComponent";
                if (!sceneListed && (exp.Properties.Any(p => p.Name.Text == "RootComponent") ||
                                     type.EndsWith("Actor", StringComparison.Ordinal) || type.EndsWith("_C", StringComparison.Ordinal)))
                    s.TakenAsActor++;
            }
            catch (Exception e) { stats.Errors.Add($"{path} {type} {exp.Name}: {e.Message}"); }
        }
    }

    /// <summary>A property as WorldSceneReader.ReadTag sees it: own value first, then up the template chain.</summary>
    private static FPackageIndex? Index(UObject obj, string name, Dictionary<string, UObject?> tplCache)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        UObject? cur = obj;
        for (var depth = 0; depth < 4 && cur != null; depth++)
        {
            if (!visited.Add(cur.GetPathName())) break;
            if (cur.Properties.FirstOrDefault(p => p.Name.Text == name) is { } hit) return hit.Tag?.GenericValue as FPackageIndex;
            if (cur.Template == null) break;
            var tplPath = cur.Template.GetPathName();
            if (string.IsNullOrEmpty(tplPath)) break;
            if (!tplCache.TryGetValue(tplPath, out var next))
            {
                try { next = cur.Template.Load(); }
                catch { next = null; }
                tplCache[tplPath] = next;
            }
            cur = next;
        }
        return null;
    }

    /// <summary>The dungeon sublevel table against the files in the archives and the sublevels the maps list.</summary>
    private static string DungeonTable(GameLibrary lib, Packages pkgs, Dictionary<string, SortedSet<string>> listedBy)
    {
        var entry = lib.Sorted.FirstOrDefault(f => f.Ext == "data" && f.Name.Equals("c_dungeonsublevelsdata", StringComparison.OrdinalIgnoreCase));
        if (entry == null) return "\nc_dungeonsublevelsdata: table not found\n";
        var rows = new TableService(lib).Load(entry.Path).Rows;
        var sb = new StringBuilder($"\n=== c_dungeonsublevelsdata ({rows.Count} rows)\n");
        var parsed = rows.Select(r => (
                Id: r.GetValueOrDefault("ID")?.ToString(),
                World: r.GetValueOrDefault("MainWorldID")?.ToString() ?? "0",
                Level: r.GetValueOrDefault("SubLevelPath") as string))
            .Where(r => !string.IsNullOrEmpty(r.Level))
            .Select(r => (r.Id, r.World, r.Level, File: pkgs.FilePath(r.Level)));

        // A world's maps are the ones that list any of its sublevels: a row they all leave out is reported.
        foreach (var world in parsed.GroupBy(r => r.World).OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var maps = world.Where(r => r.File != null && listedBy.ContainsKey(r.File))
                .SelectMany(r => listedBy[r.File!]).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
            sb.AppendLine($"  world {world.Key}: {world.Count()} rows, listed in: {(maps.Length == 0 ? "no map" : string.Join(", ", maps))}");
            foreach (var r in world)
            {
                if (r.File == null) sb.AppendLine($"    row {r.Id} not readable ({pkgs.State(r.Level!)}): {r.Level}");
                else if (!listedBy.ContainsKey(r.File)) sb.AppendLine($"    row {r.Id} listed by no map: {r.Level}");
            }
        }
        return sb.ToString();
    }

    private static void Count(IDictionary<string, int> counts, string key)
    {
        counts.TryGetValue(key, out var n);
        counts[key] = n + 1;
    }

    private static string Counts(IDictionary<string, int> counts) => string.Join(", ", counts.Select(x => $"{x.Key}={x.Value}"));
}
