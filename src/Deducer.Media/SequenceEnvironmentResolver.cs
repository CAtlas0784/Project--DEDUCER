using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static Deducer.Media.SequenceJson;

namespace Deducer.Media;

public sealed record SequenceEnvironmentCandidate(
    string MapPath,
    string Name,
    string Kind,
    string Source);

public sealed record SequenceStageBounds(
    double[] Min,
    double[] Max,
    double[] Center,
    double Radius,
    int SampleCount);

public sealed record SequenceEnvironmentInfo(
    string SequencePath,
    string ResolutionStatus,
    string? PrimaryMapPath,
    string? PrimaryMapName,
    string Method,
    string Confidence,
    IReadOnlyList<string> Provenance,
    IReadOnlyList<SequenceEnvironmentCandidate> CandidateMaps,
    SequenceStageBounds? StageBounds,
    IReadOnlyList<string> SelectedCells,
    double[]? CameraFocus);

/// <summary>
/// Resolves real Silver Palace World/Level environments and overlapping World Partition cells
/// for a LevelSequence using actual BindingReferences, AssetUserData, and sibling shot maps.
/// </summary>
public sealed class SequenceEnvironmentResolver(
    Packages packages,
    WorldSceneReader worldReader,
    Func<IReadOnlyList<string>> allMapsProvider,
    Func<string, SequenceInfo?>? readSequence = null)
{
    public SequenceEnvironmentInfo Resolve(string sequencePath, SequenceInfo? parsedSequence = null)
    {
        var provenance = new List<string>();
        var candidates = new List<SequenceEnvironmentCandidate>();
        var seenMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string? mapFilePath, string kind, string source, string note)
        {
            if (string.IsNullOrWhiteSpace(mapFilePath)) return;
            var resolved = mapFilePath.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)
                ? mapFilePath
                : packages.FilePath(mapFilePath);
            if (string.IsNullOrWhiteSpace(resolved) || !resolved.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
                return;
            if (seenMaps.Add(resolved))
            {
                candidates.Add(new SequenceEnvironmentCandidate(
                    resolved,
                    Path.GetFileNameWithoutExtension(resolved),
                    kind,
                    source));
                provenance.Add(note);
            }
        }

        // 1. Inspect the sequence's own exports for BindingReferences and AssetUserData
        InspectSequencePackage(sequencePath, "primary_sequence", AddCandidate, seenMaps);

        // 2. Check sibling/shot ANIMap or Env .umap in the same folder or naming stem
        var seqDir = Path.GetDirectoryName(sequencePath)?.Replace('\\', '/') ?? "";
        var seqStem = Path.GetFileNameWithoutExtension(sequencePath);
        var shotPrefix = seqStem.Replace("_MAINSEQ", "", StringComparison.OrdinalIgnoreCase)
                                .Replace("_FXSEQ", "", StringComparison.OrdinalIgnoreCase)
                                .Replace("_SEQ", "", StringComparison.OrdinalIgnoreCase);

        var allMaps = allMapsProvider();
        foreach (var map in allMaps)
        {
            if (!map.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)) continue;
            var mapDir = Path.GetDirectoryName(map)?.Replace('\\', '/') ?? "";
            var mapName = Path.GetFileNameWithoutExtension(map);
            if (!string.IsNullOrEmpty(seqDir) && mapDir.Equals(seqDir, StringComparison.OrdinalIgnoreCase) &&
                (mapName.Contains("ANIMap", StringComparison.OrdinalIgnoreCase) ||
                 mapName.Contains("Env", StringComparison.OrdinalIgnoreCase) ||
                 mapName.StartsWith(shotPrefix, StringComparison.OrdinalIgnoreCase)))
            {
                AddCandidate(map, "shot_env", "sibling_shot_map", $"Matched sibling shot environment map: {mapName}");
            }
        }

        // 3. Recurse up to depth 3 (MAINSEQ -> SHOTSEQ -> ANISEQ/LGTSEQ/FXSEQ) and inspect Missing map references
        if (parsedSequence != null)
        {
            var inspectedSeqs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sequencePath };
            void WalkSubSequences(SequenceInfo cur, string scopeName, int depth)
            {
                // Check Missing references like "Dun_Airship_AmbientLight02:PersistentLevel.SpotLight_0"
                if (cur.Missing != null)
                {
                    foreach (var m in cur.Missing)
                    {
                        var text = m.Path ?? "";
                        var colon = text.IndexOf(":PersistentLevel", StringComparison.OrdinalIgnoreCase);
                        if (colon <= 0) colon = text.IndexOf(".PersistentLevel", StringComparison.OrdinalIgnoreCase);
                        if (colon > 0)
                        {
                            var mapStem = text[..colon].Trim();
                            var dot = mapStem.LastIndexOf('.');
                            if (dot >= 0) mapStem = mapStem[(dot + 1)..];
                            var matchedMap = allMaps.FirstOrDefault(mp =>
                                Path.GetFileNameWithoutExtension(mp).Equals(mapStem, StringComparison.OrdinalIgnoreCase));
                            if (matchedMap != null)
                                AddCandidate(matchedMap, "persistent_ref", "missing_persistent_level", $"[{scopeName}] Missing PersistentLevel ref -> {mapStem}");
                        }
                    }
                }

                if (depth >= 3) return;
                var subSeqs = cur.Tracks
                    .Where(t => t.Type == "shot")
                    .SelectMany(t => t.Sections)
                    .Select(s => s.Sequence)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(depth == 0 ? 8 : 6);

                foreach (var sub in subSeqs)
                {
                    if (!inspectedSeqs.Add(sub!)) continue;
                    InspectSequencePackage(sub!, $"{scopeName}/sub", AddCandidate, seenMaps);
                    if (readSequence != null)
                    {
                        try
                        {
                            var child = readSequence(sub!);
                            if (child != null) WalkSubSequences(child, Path.GetFileNameWithoutExtension(sub!), depth + 1);
                        }
                        catch (Exception ex) { provenance.Add($"[{scopeName}] sub-sequence {Path.GetFileNameWithoutExtension(sub!)} could not be read: {ex.Message}"); }
                    }
                }
            }

            WalkSubSequences(parsedSequence, "primary", 0);
        }

        // 3b. Promote dungeon/environment sublevels (e.g. Dun_Airship_AmbientLight02, CharatorCreation_VFX) to parent/sibling geometry maps
        static bool IsAuxSublevel(string name) =>
            name.EndsWith("_VFX", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("_FX", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("_Light", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("_Audio", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("_Sound", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("_AmbientLight", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("_VFX_", StringComparison.OrdinalIgnoreCase);

        foreach (var cand in candidates.ToList())
        {
            var name = cand.Name;
            if (IsShotLocal(name)) continue;
            if (name.EndsWith("_P", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = name.Split('_', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                var parentPrefix = $"{parts[0]}_{parts[1]}";
                var parentMap = allMaps.FirstOrDefault(mp =>
                {
                    var fn = Path.GetFileNameWithoutExtension(mp);
                    return fn.Equals($"{parentPrefix}_P", StringComparison.OrdinalIgnoreCase) ||
                           fn.Equals($"{parentPrefix}01_P", StringComparison.OrdinalIgnoreCase);
                });
                if (parentMap != null)
                    AddCandidate(parentMap, "persistent_world", "persistent_world_parent", $"Resolved parent Persistent World for {name} -> {Path.GetFileNameWithoutExtension(parentMap)}");
            }
            if (parts.Length >= 1 && IsAuxSublevel(name))
            {
                var rootPrefix = parts[0];
                var candDir = Path.GetDirectoryName(cand.MapPath)?.Replace('\\', '/');
                var envMap = allMaps.FirstOrDefault(mp =>
                {
                    var fn = Path.GetFileNameWithoutExtension(mp);
                    if (IsAuxSublevel(fn)) return false;
                    return fn.Equals($"{rootPrefix}_P", StringComparison.OrdinalIgnoreCase) ||
                           fn.Equals($"{rootPrefix}_Main", StringComparison.OrdinalIgnoreCase) ||
                           fn.Equals(rootPrefix, StringComparison.OrdinalIgnoreCase) ||
                           fn.Equals($"{rootPrefix}_Art", StringComparison.OrdinalIgnoreCase) ||
                           fn.Equals($"{rootPrefix}_Assets", StringComparison.OrdinalIgnoreCase);
                });
                if (envMap != null)
                    AddCandidate(envMap, "persistent_world", "persistent_world_parent", $"Promoted aux sublevel {name} -> {Path.GetFileNameWithoutExtension(envMap)}");
                else if (candDir != null)
                {
                    // Only a neighbour in the same folder: a guess, reported as one.
                    var neighbour = allMaps.FirstOrDefault(mp =>
                        (Path.GetDirectoryName(mp)?.Replace('\\', '/').Equals(candDir, StringComparison.OrdinalIgnoreCase) ?? false) &&
                        !IsAuxSublevel(Path.GetFileNameWithoutExtension(mp)) && !IsShotLocal(Path.GetFileNameWithoutExtension(mp)));
                    if (neighbour != null)
                        AddCandidate(neighbour, "persistent_world", "directory_guess", $"Guess: {name} has no *_P parent by name; took the map beside it, {Path.GetFileNameWithoutExtension(neighbour)}");
                }
            }
        }

        // 4. Compute 3D stage bounds from sequence transform tracks (recursing into child shots if root has none)
        var bounds = ComputeStageBounds(parsedSequence, readSequence);

        // Pick primary map (prefer non-auxiliary geometry maps: parent Persistent World -> BindingReferences -> AssetUserData -> sibling)
        // A map made for one shot (ANIMap/LGTMap/FXMap) is where its actors sit, never the place the scene is in.
        static bool Real(SequenceEnvironmentCandidate c) => !IsAuxSublevel(c.Name) && !IsShotLocal(c.Name);
        // A persistent map the sequence itself binds (SP_OW_Main, Dun_Airship_P) is evidence; the name-derived parent is only
        // a guess at one. Plain sublevels (Dun_Airship_Assets04, LI_ instances) do not count: those are what the parent rule is for.
        var primary = candidates.Where(Real).FirstOrDefault(c => c.Source == "binding_references" &&
                          (c.Name.EndsWith("_P", StringComparison.OrdinalIgnoreCase) || c.Name.EndsWith("_Main", StringComparison.OrdinalIgnoreCase)))
                   ?? candidates.Where(Real).FirstOrDefault(c => c.Source == "persistent_world_parent")
                   ?? candidates.Where(Real).FirstOrDefault(c => c.Source == "binding_references")
                   ?? candidates.Where(Real).FirstOrDefault(c => c.Source == "asset_user_data")
                   ?? candidates.Where(Real).FirstOrDefault(c => c.Source == "directory_guess")
                   ?? candidates.FirstOrDefault(Real)
                   ?? candidates.FirstOrDefault(c => !IsAuxSublevel(c.Name))
                   ?? candidates.FirstOrDefault(c => c.Source == "persistent_world_parent")
                   ?? candidates.FirstOrDefault(c => c.Source == "binding_references")
                   ?? candidates.FirstOrDefault(c => c.Source == "asset_user_data")
                   ?? candidates.FirstOrDefault();

        var selectedCells = new List<string>();
        double[]? cameraFocus = bounds?.Center;

        if (primary != null)
        {
            try
            {
                var overview = worldReader.ReadOverview(primary.MapPath);
                if (overview.Cells.Count > 0)
                {
                    var readableCells = overview.Cells.Where(c => !c.IsHlod && !string.IsNullOrEmpty(c.PackagePath));
                    IEnumerable<WorldStreamingCellInfo> ranked = readableCells;
                    if (bounds != null)
                    {
                        var cx = bounds.Center[0];
                        var cz = bounds.Center[2];
                        ranked = readableCells.OrderBy(c =>
                        {
                            var dx = (c.Center.Length > 0 ? c.Center[0] : 0) - cx;
                            var dz = (c.Center.Length > 2 ? c.Center[2] : 0) - cz;
                            return dx * dx + dz * dz;
                        });
                    }
                    else
                    {
                        ranked = readableCells.OrderBy(c =>
                        {
                            var cx = c.Center.Length > 0 ? c.Center[0] : 0;
                            var cz = c.Center.Length > 2 ? c.Center[2] : 0;
                            return cx * cx + cz * cz;
                        });
                    }
                    selectedCells.AddRange(ranked.Take(16).Select(c => c.PackagePath!));
                    provenance.Add($"WorldPartition overview resolved {overview.Cells.Count} cells; selected {selectedCells.Count} nearest cells.");
                }
                else
                {
                    provenance.Add($"Direct/non-partitioned level: {overview.StreamingLevels.Count} streaming levels, {overview.PersistentActorCount} actors.");
                }
                if (cameraFocus == null && overview.BoundsMin.Length >= 3 && overview.BoundsMax.Length >= 3)
                {
                    cameraFocus =
                    [
                        (overview.BoundsMin[0] + overview.BoundsMax[0]) * 0.5,
                        (overview.BoundsMin[1] + overview.BoundsMax[1]) * 0.5,
                        (overview.BoundsMin[2] + overview.BoundsMax[2]) * 0.5,
                    ];
                }
            }
            catch (Exception ex)
            {
                provenance.Add($"World overview failed for {primary.Name}: {ex.Message}");
            }
        }

        // "auto" only when the primary map is backed by evidence; a guess or a shot-local map is "partial" and says why.
        var proven = primary != null && Real(primary) &&
                     primary.Source is "persistent_world_parent" or "binding_references" or "asset_user_data" or "sibling_shot_map" or "missing_persistent_level";
        var status = primary == null ? "none" : proven ? "auto" : "partial";
        if (primary != null && !proven)
            provenance.Add(IsShotLocal(primary.Name)
                ? $"Only a shot-local map ({primary.Name}) was found; the scene's own level is unknown."
                : $"The primary map {primary.Name} is a guess ({primary.Source}), not read from the sequence.");
        if (parsedSequence == null)
            provenance.Add("The sequence could not be read, so only its package was inspected; sub-sequences were not checked.");

        var method = primary?.Source ?? "none";
        var confidence = status == "auto" ? "high" : status == "partial" ? "medium" : "none";

        return new SequenceEnvironmentInfo(
            sequencePath,
            status,
            primary?.MapPath,
            primary?.Name,
            method,
            confidence,
            provenance,
            candidates,
            bounds,
            selectedCells,
            cameraFocus);
    }

    /// <summary>Maps built for a single shot: <c>..._Shot001a_ANIMap</c>, <c>_LGTMap</c>, <c>_FXMap</c>.</summary>
    internal static bool IsShotLocal(string name) =>
        name.EndsWith("_ANIMap", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("_LGTMap", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("_FXMap", StringComparison.OrdinalIgnoreCase) ||
        System.Text.RegularExpressions.Regex.IsMatch(name, @"_Shot\d+[a-z]?_", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private void InspectSequencePackage(
        string sequencePath,
        string scope,
        Action<string?, string, string, string> addCandidate,
        HashSet<string> seenMaps)
    {
        JArray? exports;
        try
        {
            var pkg = packages.Load(sequencePath);
            exports = JArray.Parse(JsonConvert.SerializeObject(pkg.GetExports()));
        }
        catch
        {
            return;
        }
        if (exports == null) return;

        for (var i = 0; i < exports.Count; i++)
        {
            var e = exports[i];
            var type = e?["Type"]?.Value<string>() ?? "";
            var props = e?["Properties"] as JObject;
            if (props == null) continue;

            if (type.Equals("LevelSequence", StringComparison.OrdinalIgnoreCase))
            {
                var sortedRefs = props["BindingReferences"]?["SortedReferences"] as JArray;
                if (sortedRefs != null)
                {
                    foreach (var r in sortedRefs)
                    {
                        var fragments = r["Locator"]?["Fragments"] as JArray;
                        if (fragments == null) continue;
                        foreach (var frag in fragments)
                        {
                            var fs = frag["FragmentStruct"];
                            var loc = fs?["RuntimePath"] ?? fs?["Path"];
                            var assetPath = loc?["AssetPathName"]?.Value<string>();
                            if (string.IsNullOrWhiteSpace(assetPath)) continue;
                            var pkg = Packages.PackageName(assetPath);
                            var resolved = packages.FilePath(pkg);
                            if (resolved != null && resolved.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) && !seenMaps.Contains(resolved))
                            {
                                addCandidate(resolved, "world_binding", "binding_references",
                                    $"[{scope}] BindingReferences locator points to {pkg}");
                            }
                        }
                    }
                }
            }

            if (type.Contains("UserData", StringComparison.OrdinalIgnoreCase) ||
                type.Contains("LITransition", StringComparison.OrdinalIgnoreCase))
            {
                ScanJsonForMaps(props, 0, scope, "asset_user_data", addCandidate);
            }
        }
    }

    private static void ScanJsonForMaps(JToken token, int depth, string scope, string source, Action<string?, string, string, string> addCandidate)
    {
        if (depth > 5) return;
        if (token is JObject obj)
        {
            foreach (var p in obj.Properties())
            {
                if (p.Value.Type == JTokenType.String)
                {
                    var s = p.Value.Value<string>();
                    if (!string.IsNullOrEmpty(s) && (s.Contains("/Maps/", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)))
                        addCandidate(s, "world_userdata", source, $"[{scope}] {p.Name} references {s}");
                }
                else
                {
                    ScanJsonForMaps(p.Value, depth + 1, scope, source, addCandidate);
                }
            }
        }
        else if (token is JArray arr)
        {
            foreach (var item in arr)
                ScanJsonForMaps(item, depth + 1, scope, source, addCandidate);
        }
    }

    private static SequenceStageBounds? ComputeStageBounds(SequenceInfo? seq, Func<string, SequenceInfo?>? readSequence)
    {
        if (seq == null) return null;
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        var count = 0;

        void CollectFrom(SequenceInfo s)
        {
            foreach (var track in s.Tracks.Where(t => t.Type == "transform"))
            {
                foreach (var sec in track.Sections)
                {
                    if (sec.Channels == null) continue;
                    var hasQuat = sec.Channels.ContainsKey("qw");
                    var tx = sec.Channels.GetValueOrDefault("tx");
                    var ty = sec.Channels.GetValueOrDefault("ty");
                    var tz = sec.Channels.GetValueOrDefault("tz");
                    if (tx == null && ty == null && tz == null) continue;

                    var len = Math.Max(tx?.Count ?? 0, Math.Max(ty?.Count ?? 0, tz?.Count ?? 0));
                    for (var i = 0; i < len; i++)
                    {
                        var vx = tx != null && tx.Count > 0 ? tx[Math.Min(i, tx.Count - 1)].V : 0;
                        var vy = ty != null && ty.Count > 0 ? ty[Math.Min(i, ty.Count - 1)].V : 0;
                        var vz = tz != null && tz.Count > 0 ? tz[Math.Min(i, tz.Count - 1)].V : 0;
                        var x = hasQuat ? vx : vx / 100.0;
                        var y = hasQuat ? vy : vz / 100.0;
                        var z = hasQuat ? vz : vy / 100.0;
                        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) continue;
                        if (Math.Abs(x) > 100_000 || Math.Abs(y) > 100_000 || Math.Abs(z) > 100_000) continue;
                        minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                        minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                        minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
                        count++;
                    }
                }
            }
        }

        void WalkBounds(SequenceInfo cur, int depth)
        {
            CollectFrom(cur);
            if (depth >= 2 || readSequence == null) return;
            var shotPaths = cur.Tracks
                .Where(t => t.Type == "shot")
                .SelectMany(t => t.Sections)
                .Select(s => s.Sequence)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(6);
            foreach (var sp in shotPaths)
            {
                try
                {
                    var child = readSequence(sp!);
                    if (child != null) WalkBounds(child, depth + 1);
                }
                catch { }
            }
        }

        WalkBounds(seq, 0);

        if (count == 0) return null;
        var cx = (minX + maxX) * 0.5;
        var cy = (minY + maxY) * 0.5;
        var cz = (minZ + maxZ) * 0.5;
        var dx = maxX - minX;
        var dy = maxY - minY;
        var dz = maxZ - minZ;
        var radius = Math.Sqrt(dx * dx + dy * dy + dz * dz) * 0.5;
        return new SequenceStageBounds([minX, minY, minZ], [maxX, maxY, maxZ], [cx, cy, cz], radius, count);
    }
}
