using System.Numerics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static Deducer.Media.SequenceJson;

namespace Deducer.Media;

public sealed record SequenceEnvironmentCandidate(
    string MapPath,
    string Name,
    string Kind,
    string Source,
    // Set for a level instance (LI_*) the game places near the stage: the map's content must be moved there. Its World is
    // the map it is placed in, drawn around it; its Cells hold the instance's own copies and are left out of that world.
    LevelPlacement? Placement = null);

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
    Func<string, SequenceInfo?>? readSequence = null,
    Func<string, Func<List<LevelPlacement>>, List<LevelPlacement>>? cachePlacements = null)
{
    /// <summary>
    /// The instance of a level the stage is in, or null: not embedded in any world, or the sequence is keyed in the level's
    /// own frame (the stage is then nearer the origin than any placed copy).
    /// </summary>
    private LevelPlacement? PlacementNear(string mapPath, double[] stage)
    {
        try
        {
            // Keys near the origin are in the level's own frame: nothing to move, and no need to read every cell.
            if (Math.Sqrt(stage[0] * stage[0] + stage[1] * stage[1] + stage[2] * stage[2]) < 200) return null;
            List<LevelPlacement> Scan() => SequenceLevelInstance.Find(packages, mapPath, allMapsProvider());
            // Placements cached before they named their world and cells (0.7.21) lack both: a new key reads the cells again.
            var all = cachePlacements != null ? cachePlacements($"{mapPath}|world-cells", Scan) : Scan();
            double Far(double[] a) => Math.Sqrt(Math.Pow(a[0] - stage[0], 2) + Math.Pow(a[1] - stage[1], 2) + Math.Pow(a[2] - stage[2], 2));
            var near = all.MinBy(p => Far(p.Position));
            return near != null && Far(near.Position) < Math.Min(near.Radius + 50, Far([0, 0, 0])) ? near : null;
        }
        catch { return null; }
    }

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

        // A centre at the origin says nothing (actors keyed in a frame nothing places): the map's own focus is used then.
        var stage = bounds is { } sb && Math.Abs(sb.Center[0]) + Math.Abs(sb.Center[1]) + Math.Abs(sb.Center[2]) > 1.0 ? bounds : null;
        double[]? cameraFocus = stage?.Center;
        if (stage != null) provenance.Add($"Stage at ({stage.Center[0]:0}, {stage.Center[1]:0}, {stage.Center[2]:0}) m from {stage.SampleCount} samples, radius {stage.Radius:0} m.");
        else if (bounds != null) provenance.Add("Stage position unknown: the sequence's actors are keyed at the origin of frames it does not place.");

        var selectedCells = new List<string>();
        if (stage != null)
        {
            for (var i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (!c.Name.StartsWith("LI_", StringComparison.OrdinalIgnoreCase) || PlacementNear(c.MapPath, stage.Center) is not { } at) continue;
                candidates[i] = c with { Placement = at };
                if (primary == c) primary = candidates[i];
                var world = at.World != null ? Path.GetFileNameWithoutExtension(at.World) : "an unknown world";
                provenance.Add($"{c.Name} is placed in {world} at ({at.Position[0]:0.0}, {at.Position[1]:0.0}, {at.Position[2]:0.0}) m, read from its actors in {at.Cells?.Length ?? 0} of the world's cells.");
            }
        }

        if (primary != null)
        {
            try
            {
                var overview = worldReader.ReadOverview(primary.MapPath);
                if (overview.Cells.Count > 0)
                {
                    var readableCells = overview.Cells.Where(c => !c.IsHlod && !string.IsNullOrEmpty(c.PackagePath));
                    IEnumerable<WorldStreamingCellInfo> ranked = readableCells;
                    if (stage != null)
                    {
                        var own = primary.Placement is { } placed ? SequenceLevelInstance.ToLocal(placed, stage.Center) : stage.Center;
                        var cx = own[0];
                        var cz = own[2];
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

    /// <summary>A sequence and the ones above it: an attach target is looked up here, then upwards (a shot's MoveActor attaches to the main sequence's anchor).</summary>
    private sealed class StageScope(SequenceInfo seq, StageScope? up)
    {
        public readonly SequenceInfo Seq = seq;
        public readonly StageScope? Up = up;
        public readonly Dictionary<string, SequenceBinding> Bindings = seq.Bindings.GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>Where an actor is in the world, in viewer space (metres, y up).</summary>
    private readonly record struct StagePose(Vector3 Position, Quaternion Rotation)
    {
        public static readonly StagePose Identity = new(Vector3.Zero, Quaternion.Identity);
        public StagePose Then(StagePose local) => new(Position + Vector3.Transform(local.Position, Rotation), Quaternion.Multiply(Rotation, local.Rotation));
    }

    /// <summary>The poses a binding's transform tracks key, relative to what it is attached to.</summary>
    private static IEnumerable<StagePose> LocalPoses(SequenceInfo seq, string id)
    {
        foreach (var track in seq.Tracks.Where(t => t.Type == "transform" && t.Binding == id))
            foreach (var sec in track.Sections)
            {
                if (sec.Channels == null) continue;
                var hasQuat = sec.Channels.ContainsKey("qw");
                var tx = sec.Channels.GetValueOrDefault("tx");
                var ty = sec.Channels.GetValueOrDefault("ty");
                var tz = sec.Channels.GetValueOrDefault("tz");
                if (tx == null && ty == null && tz == null) continue;
                static double Val(List<SequenceKey>? k, int i) => k is { Count: > 0 } ? k[Math.Min(i, k.Count - 1)].V : 0;
                var len = Math.Max(tx?.Count ?? 0, Math.Max(ty?.Count ?? 0, tz?.Count ?? 0));
                for (var i = 0; i < len; i++)
                {
                    var vx = Val(tx, i); var vy = Val(ty, i); var vz = Val(tz, i);
                    // Baked tracks are already metres in viewer space; raw ones are Unreal centimetres.
                    var p = hasQuat ? new Vector3((float)vx, (float)vy, (float)vz) : new Vector3((float)(vx / 100.0), (float)(vz / 100.0), (float)(vy / 100.0));
                    var q = hasQuat
                        ? new Quaternion((float)Val(sec.Channels.GetValueOrDefault("qx"), i), (float)Val(sec.Channels.GetValueOrDefault("qy"), i), (float)Val(sec.Channels.GetValueOrDefault("qz"), i), (float)Val(sec.Channels.GetValueOrDefault("qw"), i))
                        : Quaternion.Identity;
                    if (!float.IsFinite(p.X + p.Y + p.Z) || Math.Abs(p.X) > 100_000 || Math.Abs(p.Y) > 100_000 || Math.Abs(p.Z) > 100_000) continue;
                    var len2 = q.Length();
                    yield return new StagePose(p, len2 > 1e-6f && float.IsFinite(len2) ? Quaternion.Normalize(q) : Quaternion.Identity);
                }
            }
    }

    /// <summary>
    /// What a binding is attached to, as a pose: its attach track's target, else the actor owning the component. The target is
    /// taken at its first key. Looked up in the binding's own sequence and then the ones above it. Null when the target is not
    /// among the bindings (a revolver attached to a hand component): then the actor's place is unknown.
    /// </summary>
    private static StagePose? ParentPose(StageScope scope, string id, int depth = 0)
    {
        if (depth > 8) return null;
        var owner = scope;
        while (owner != null && !owner.Bindings.ContainsKey(id)) owner = owner.Up;
        if (owner == null) return null;
        var target = owner.Seq.Tracks.Where(t => t.Type == "attach" && t.Binding == id).SelectMany(t => t.Sections).Select(s => s.Binding).FirstOrDefault(b => !string.IsNullOrEmpty(b))
            ?? owner.Bindings[id].Parent;
        if (string.IsNullOrEmpty(target)) return StagePose.Identity;
        if (target == id) return null;
        var holder = owner;
        while (holder != null && !holder.Bindings.ContainsKey(target)) holder = holder.Up;
        if (holder == null || ParentPose(holder, target, depth + 1) is not { } above) return null;
        var local = LocalPoses(holder.Seq, target).Cast<StagePose?>().FirstOrDefault() ?? StagePose.Identity;
        return above.Then(local);
    }

    /// <summary>
    /// Where the cutscene is played, in the world's coordinates. A sequence's transforms are relative to what the actor
    /// is attached to: in the open-world cutscenes every shot's MoveActor attaches to a spawnable anchor actor of the main
    /// sequence that holds the stage's real world position, so raw keys (a few metres) say nothing about where the stage is.
    /// Every actor's keys are composed with its attach chain, then the centre is the median of the actors' positions with
    /// the far ones dropped (a map-local light or an effect left at the origin), not the middle of the box around every key.
    /// </summary>
    private static SequenceStageBounds? ComputeStageBounds(SequenceInfo? seq, Func<string, SequenceInfo?>? readSequence)
    {
        if (seq == null) return null;
        // Per actor: the median of its world positions (what it stands for) and all of them.
        var actors = new List<(Vector3 Rep, List<Vector3> Samples)>();
        // Actors of a sequence above that a shot attaches to: the stage anchors.
        var anchors = new Dictionary<(StageScope Holder, string Id), Vector3>();

        void Collect(StageScope scope)
        {
            foreach (var target in scope.Seq.Tracks.Where(t => t.Type == "attach").SelectMany(t => t.Sections).Select(s => s.Binding).Where(b => !string.IsNullOrEmpty(b)).Distinct())
            {
                var holder = scope.Up;
                while (holder != null && !holder.Bindings.ContainsKey(target!)) holder = holder.Up;
                if (holder == null || anchors.ContainsKey((holder, target!)) || ParentPose(holder, target!) is not { } above) continue;
                var local = LocalPoses(holder.Seq, target!).Cast<StagePose?>().FirstOrDefault() ?? StagePose.Identity;
                anchors[(holder, target!)] = above.Then(local).Position;
            }
            foreach (var b in scope.Seq.Bindings)
            {
                if (!string.IsNullOrEmpty(b.Parent)) continue;
                if (ParentPose(scope, b.Id) is not { } parent) continue;
                var world = LocalPoses(scope.Seq, b.Id).Select(l => parent.Then(l).Position).ToList();
                if (world.Count == 0) continue;
                actors.Add((new Vector3(Median(world.Select(w => w.X)), Median(world.Select(w => w.Y)), Median(world.Select(w => w.Z))), world));
            }
        }

        void Walk(StageScope scope, int depth)
        {
            Collect(scope);
            if (depth >= 2 || readSequence == null) return;
            var shotPaths = scope.Seq.Tracks
                .Where(t => t.Type == "shot")
                .SelectMany(t => t.Sections)
                .Select(s => s.Sequence)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            // Spread over the whole cutscene, not its first shots.
            if (shotPaths.Count > 8) shotPaths = Enumerable.Range(0, 8).Select(i => shotPaths[i * (shotPaths.Count - 1) / 7]).Distinct().ToList();
            foreach (var sp in shotPaths)
            {
                try
                {
                    if (readSequence(sp!) is { } child) Walk(new StageScope(child, scope), depth + 1);
                }
                catch { }
            }
        }

        Walk(new StageScope(seq, null), 0);
        if (actors.Count == 0 && anchors.Count == 0) return null;
        // An actor keyed at the origin of its frame with nothing to say where that frame is (a placeholder the level places)
        // is no evidence of the stage; the real stage is hardly the world origin when others stand elsewhere.
        var placed = actors.Where(a => a.Rep.Length() > 1f).ToList();
        if (placed.Count > 0) actors = placed;

        Vector3 center;
        float limit;
        List<(Vector3 Rep, List<Vector3> Samples)> kept;
        if (anchors.Count > 0)
        {
            // The shots' frames start at the anchor; what stands within a few dozen metres of it is the stage.
            var points = anchors.Values.ToList();
            center = new Vector3(Median(points.Select(a => a.X)), Median(points.Select(a => a.Y)), Median(points.Select(a => a.Z)));
            limit = 150f;
            kept = actors;
        }
        else
        {
            var mid = new Vector3(Median(actors.Select(a => a.Rep.X)), Median(actors.Select(a => a.Rep.Y)), Median(actors.Select(a => a.Rep.Z)));
            var spread = Median(actors.Select(a => Vector3.Distance(a.Rep, mid)));
            limit = Math.Max(4 * spread, 150f);
            kept = actors.Where(a => Vector3.Distance(a.Rep, mid) <= limit).ToList();
            center = new Vector3(Median(kept.Select(a => a.Rep.X)), Median(kept.Select(a => a.Rep.Y)), Median(kept.Select(a => a.Rep.Z)));
        }
        var samples = kept.SelectMany(a => a.Samples).Where(p => Vector3.Distance(p, center) <= limit).ToList();
        if (samples.Count == 0) samples = [center];
        var min = new Vector3(samples.Min(p => p.X), samples.Min(p => p.Y), samples.Min(p => p.Z));
        var max = new Vector3(samples.Max(p => p.X), samples.Max(p => p.Y), samples.Max(p => p.Z));
        return new SequenceStageBounds([min.X, min.Y, min.Z], [max.X, max.Y, max.Z], [center.X, center.Y, center.Z], Vector3.Distance(min, max) * 0.5, samples.Count);
    }

    private static float Median(IEnumerable<float> values)
    {
        var v = values.Order().ToArray();
        return v.Length == 0 ? 0 : v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) * 0.5f;
    }
}
