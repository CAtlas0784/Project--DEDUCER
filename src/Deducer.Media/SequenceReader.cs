using System.Numerics;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using static Deducer.Media.SequenceJson;

namespace Deducer.Media;

/// <summary>Turns a level sequence into plain tracks in three.js space.</summary>
public sealed class SequenceReader(ISequenceSource source)
{
    public static ISequenceExports WrapExports(JArray exports) => new JArrayExportList(exports);

    public SequenceInfo Read(string path) =>
        new Pass(source, path, source.OpenExports(path) ?? throw new FileNotFoundException($"cannot read the sequence: {path}")).Run(metadataOnly: false);

    /// <summary>Reads only shot, animation, and event tracks without resolving level bindings or baking transform/float curves.</summary>
    public SequenceInfo ReadMetadata(string path) =>
        new Pass(source, path, source.OpenExports(path) ?? throw new FileNotFoundException($"cannot read the sequence: {path}")).Run(metadataOnly: true);

    /// <summary>One export of one package.</summary>
    private readonly record struct Node(ISequenceExports Exports, int Index)
    {
        public JToken Value => Exports[Index] ?? new JObject();
        public JToken? this[string property] => Props(Value)[property];
    }

    private sealed class Pass(ISequenceSource source, string path, ISequenceExports exports)
    {
        private readonly List<SequenceMissing> _missing = [];
        private readonly Dictionary<string, ISequenceExports?> _packages = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The actor or component each binding stands for.</summary>
        private readonly Dictionary<string, Node> _targets = new();
        /// <summary>Level package and actor name of each possessable placed in a level, found or not.</summary>
        private readonly Dictionary<string, (string Level, string Actor)> _placedIn = new();
        private readonly Dictionary<string, double> _sensors = new();
        private SequenceCurves _curves = null!;
        private double _tick, _fps, _start, _end;

        private bool _metadataOnly;

        public SequenceInfo Run(bool metadataOnly = false)
        {
            _metadataOnly = metadataOnly;
            var seqIdx = exports.FindType("LevelSequence");
            if (seqIdx < 0) throw new InvalidDataException("no level sequence in the package");
            var sequence = exports[seqIdx]!;
            var scene = Follow(Props(sequence)["MovieScene"]) ?? throw new InvalidDataException("the level sequence has no movie scene");
            _tick = Rate(scene["TickResolution"], 60000);
            _fps = Rate(scene["DisplayRate"], 30);
            (_start, _end) = Range(scene["PlaybackRange"], _tick, 0, 0);
            _curves = new SequenceCurves(_tick, _fps, _start);

            if (metadataOnly)
            {
                var metaTracks = new List<SequenceTrack>();
                foreach (var t in Items(scene["Tracks"]))
                    if (Follow(t) is { } track && TrackType(Type(track.Value)) is "shot" or "event")
                        metaTracks.Add(Track(track, null));
                foreach (var b in Items(scene["ObjectBindings"]))
                    foreach (var t in Items(b["Tracks"]))
                        if (Follow(t) is { } track && TrackType(Type(track.Value)) is "animation" or "shot" or "event")
                            metaTracks.Add(Track(track, Text(b["ObjectGuid"])));
                return new SequenceInfo(path, System.IO.Path.GetFileNameWithoutExtension(path), _fps, _start, _end, [], metaTracks, []);
            }

            var (bindings, fromLevel) = Bindings(sequence, scene);
            var tracks = new List<SequenceTrack>();
            if (Follow(scene["CameraCutTrack"]) is { } cuts) tracks.Add(Track(cuts, null));
            foreach (var t in Items(scene["Tracks"]))
                if (Follow(t) is { } track) tracks.Add(Track(track, null));
            foreach (var b in Items(scene["ObjectBindings"]))
                foreach (var t in Items(b["Tracks"]))
                    if (Follow(t) is { } track) tracks.Add(Track(track, Text(b["ObjectGuid"])));

            // The level's own values count only where the sequence does not animate them.
            var animated = tracks.Where(t => t.Sections.Any(s => s.Channels is { Count: > 0 } || s.Binding != null)).Select(t => (t.Binding, t.Type)).ToHashSet();
            tracks.AddRange(fromLevel.Where(t => t.Name.StartsWith("Lens", StringComparison.Ordinal) || !animated.Contains((t.Binding, t.Type))));
            foreach (var track in tracks.Where(t => t is { Type: "transform", RawType: not "LevelTransform" }))
                FillTransform(track, fromLevel.FirstOrDefault(t => t.Type == "transform" && t.Binding == track.Binding));
            // A binding a camera cut points at is a camera, even when its actor's level was not found (Act017c Shot001a's
            // CineCameraActor0): it used to stay an "actor", so the cut had no camera and the view fell back to the free one.
            var cutTargets = tracks.Where(t => t.Type == "cameraCut").SelectMany(t => t.Sections).Select(x => x.Binding).OfType<string>().ToHashSet();
            for (var i = 0; i < bindings.Count; i++)
                if (cutTargets.Contains(bindings[i].Id) && bindings[i].Kind is "actor" or "spawnable") bindings[i] = bindings[i] with { Kind = "camera" };
            AddCameraAngles(tracks, bindings);
            EventCallsToStates(tracks, bindings);
            AddShotFxMap(bindings, tracks);
            return new SequenceInfo(path, System.IO.Path.GetFileNameWithoutExtension(path), _fps, _start, _end, bindings, tracks, _missing);
        }

        /// <summary>
        /// A shot's effects level (`ShotXXX/FX/&lt;shot&gt;_FXMap`) is streamed in with the shot, and the Niagara actors placed
        /// in it auto-activate there without any binding: Cut020's Shot028a shatters its glass this way. Each one becomes
        /// an effect of this shot sequence at its level placement, unless a sequence of the shot (its FXSEQ) binds it.
        /// </summary>
        private void AddShotFxMap(List<SequenceBinding> bindings, List<SequenceTrack> tracks)
        {
            const string suffix = "_SHOTSEQ";
            var name = System.IO.Path.GetFileNameWithoutExtension(path);
            var file = path.Replace('\\', '/');
            var at = file.IndexOf("/Content/", StringComparison.OrdinalIgnoreCase);
            var shotSeq = file.LastIndexOf('/');
            if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || at < 0 || shotSeq < 0) return;
            var shotDir = file[..shotSeq];
            shotDir = shotDir[..shotDir.LastIndexOf('/')];
            var fxName = name[..^suffix.Length] + "_FXMap";
            var level = $"/Game/{shotDir[(at + "/Content/".Length)..]}/FX/{fxName}";
            if (source.FilePath($"{level}.{fxName}") == null) return;
            var map = Load($"{level}.{fxName}");
            if (map == null) return;

            // Actors this shot's own sequences already bind (the FXSEQ is a sub-sequence of the SHOTSEQ).
            var bound = new HashSet<string>(_placedIn.Values.Where(p => p.Level.Equals(level, StringComparison.OrdinalIgnoreCase)).Select(p => p.Actor), StringComparer.OrdinalIgnoreCase);
            foreach (var section in tracks.Where(t => t.Type == "shot").SelectMany(t => t.Sections))
            {
                if (section.Sequence is not { } child || source.OpenExports(child) is not { } childExports) continue;
                var childSeq = childExports.FindType("LevelSequence");
                if (childSeq < 0) continue;
                foreach (var r in Items(Props(childExports[childSeq]!)["BindingReferences"]?["SortedReferences"]))
                    foreach (var f in Items(r["Locator"]?["Fragments"]))
                    {
                        var loc = f["FragmentStruct"]?["RuntimePath"] ?? f["FragmentStruct"]?["Path"];
                        if (Text(loc?["AssetPathName"]) is { } asset && asset.Contains(fxName, StringComparison.OrdinalIgnoreCase)
                            && Text(loc?["SubPathString"]) is { Length: > 0 } inside) bound.Add(inside.Split('.')[^1]);
                    }
            }

            for (var i = 0; i < map.Count; i++)
            {
                var actor = new Node(map, i);
                if (Type(actor.Value) != "NiagaraActor" || Reference(actor.Value["Outer"])?.Index is not { } outer || Type(map[outer] ?? new JObject()) != "Level") continue;
                var actorName = Text(actor.Value["Name"]) ?? $"NiagaraActor{i}";
                if (bound.Contains(actorName) || NiagaraOf(actor) is not { } ns) continue;
                if (Locate(actor["RootComponent"]) is { } root && (IsFalse(root["bAutoActivate"]) || IsFalse(root["bVisible"]))) continue;
                var nsFile = source.FilePath(ns.Path);
                if (nsFile == null) { Miss(ns.Path); continue; }
                var id = $"fxmap:{actorName}";
                bindings.Add(new SequenceBinding(id, System.IO.Path.GetFileNameWithoutExtension(nsFile), "vfx", null, nsFile, "level", null, true, level, actorName));
                tracks.AddRange(LevelTracks(id, null, actor, false));
            }
        }

        /// <summary>A channel without keys keeps the level's value.</summary>
        private void FillTransform(SequenceTrack track, SequenceTrack? level)
        {
            foreach (var section in track.Sections.Where(s => s.Channels is { Count: > 0 }))
                foreach (var name in (string[])["tx", "ty", "tz", "qx", "qy", "qz", "qw", "sx", "sy", "sz"])
                    section.Channels!.TryAdd(name, level?.Sections[0].Channels?.GetValueOrDefault(name)
                        ?? [new SequenceKey(_start, name is "qw" or "sx" or "sy" or "sz" ? 1 : 0, "constant")]);
        }

        private (List<SequenceBinding>, List<SequenceTrack>) Bindings(JToken sequence, Node scene)
        {
            var locators = Items(Props(sequence)["BindingReferences"]?["SortedReferences"])
                .GroupBy(r => Text(r["ID"]) ?? "").ToDictionary(g => g.Key, g => Items(g.First()["Locator"]?["Fragments"]).Select(f => f["FragmentStruct"]).ToArray());
            var labels = Items(scene["ObjectBindings"]).Where(b => Text(b["BindingName"]) != null)
                .GroupBy(b => Text(b["ObjectGuid"]) ?? "").ToDictionary(g => g.Key, g => Text(g.First()["BindingName"])!);
            var spawnables = Items(scene["Spawnables"]).ToArray();
            var possessables = Items(scene["Possessables"]).ToArray();
            var lost = new Dictionary<string, string>();

            foreach (var s in spawnables)
                if (Locate(s["ObjectTemplate"]) is { } template) _targets[Text(s["Guid"]) ?? ""] = template;
            foreach (var p in possessables.Where(p => Guid(p["ParentGuid"]) == null))
                FindActor(Text(p["Guid"]) ?? "", locators, lost);
            foreach (var p in possessables.Where(p => Guid(p["ParentGuid"]) != null))
                FindComponent(Text(p["Guid"]) ?? "", Text(p["Name"]) ?? "", Guid(p["ParentGuid"])!, locators);

            var bindings = new List<SequenceBinding>();
            var fromLevel = new List<SequenceTrack>();
            foreach (var (item, spawnable) in spawnables.Select(s => (s, true)).Concat(possessables.Select(p => (p, false))))
            {
                var id = Text(item["Guid"]) ?? "";
                var parent = spawnable ? null : Guid(item["ParentGuid"]);
                var target = _targets.TryGetValue(id, out var node) ? node : (Node?)null;
                var (model, from) = target is { } t ? Model(t) : (null, null);
                var isVfxBinding = false;
                if (model == null && target is { } vt && NiagaraOf(vt) is { } vfxRef)
                {
                    (model, from) = vfxRef;
                    isVfxBinding = true;
                }
                // A prop rig in a cinematic map: an empty pivot the sequence moves, with the mesh actors attached to it.
                var rigged = model == null && target is { } pivot && _placedIn.TryGetValue(id, out var home) && home.Level.Contains("/SeqRes/", StringComparison.OrdinalIgnoreCase)
                    ? AttachedMeshes(pivot).ToArray() : [];
                foreach (var (part, partModel) in rigged)
                {
                    var partId = $"{id}/{Text(part.Value["Outer"]?["ObjectName"])?.Split(':')[^1].Split('.')[^1].TrimEnd('\'') ?? part.Index.ToString()}";
                    var partFile = source.FilePath(partModel);
                    if (partFile == null) Miss(partModel);
                    bindings.Add(new SequenceBinding(partId, Text(part.Value["Outer"]?["ObjectName"])?.Split('.')[^1] ?? partId, "actor", id, partFile,
                        partFile == null ? null : "level", partFile == null ? Packages.PackageName(partModel) : null, false));
                    var local = Placement(part, false);
                    if (Matrix4x4.Decompose(local, out var ps, out var pq, out var pt))
                        fromLevel.Add(Constant(partId, "transform", "LevelTransform", "Transform", new()
                        {
                            ["tx"] = pt.X, ["ty"] = pt.Y, ["tz"] = pt.Z, ["qx"] = pq.X, ["qy"] = pq.Y, ["qz"] = pq.Z, ["qw"] = pq.W, ["sx"] = ps.X, ["sy"] = ps.Y, ["sz"] = ps.Z,
                        }));
                }
                // A blueprint prop made of several static meshes (a lamp: body plus glass): Model() takes only a single
                // mesh, so each mesh component is drawn as a part of the actor, placed below its root component.
                var ownParts = model == null && rigged.Length == 0 && target is { } owner && !spawnable
                    && !possessables.Any(p => Guid(p["ParentGuid"]) == id)
                    ? Components(owner).Where(c => Type(c.Value).Contains("StaticMeshComponent") && MeshOf(c) != null).ToArray() : [];
                if (ownParts.Length > 1 && target is { } holder)
                {
                    var root = Locate(holder["RootComponent"]);
                    foreach (var part in ownParts)
                    {
                        var partModel = MeshOf(part)!.Value.Path;
                        var partId = $"{id}/{Text(part.Value["Name"]) ?? part.Index.ToString()}";
                        var partFile = source.FilePath(partModel);
                        if (partFile == null) Miss(partModel);
                        bindings.Add(new SequenceBinding(partId, Text(part.Value["Name"]) ?? partId, "actor", id, partFile,
                            partFile == null ? null : "level", partFile == null ? Packages.PackageName(partModel) : null, false, Materials: OverridesOf(part)));
                        if (Matrix4x4.Decompose(BelowRoot(part, root), out var ps, out var pq, out var pt))
                            fromLevel.Add(Constant(partId, "transform", "LevelTransform", "Transform", new()
                            {
                                ["tx"] = pt.X, ["ty"] = pt.Y, ["tz"] = pt.Z, ["qx"] = pq.X, ["qy"] = pq.Y, ["qz"] = pq.Z, ["qw"] = pq.W, ["sx"] = ps.X, ["sy"] = ps.Y, ["sz"] = ps.Z,
                            }));
                    }
                }
                if (model == null && rigged.Length == 0 && ownParts.Length <= 1 && source.ModelByName(Text(item["Name"]) ?? "") is { } guess) (model, from) = (guess, "name");
                // A geometry cache actor (animated Alembic mesh, the liquid silver). Its component may be bound too;
                // the actor draws it, and the component's playback track is applied to the actor by the viewer.
                var geometry = target is { } g && Type(MeshComponentOf(g).Value).Contains("GeometryCache");
                if (geometry && parent != null) model = null;
                var file = model == null ? null : source.FilePath(model);
                var missing = lost.GetValueOrDefault(id);
                if (model != null && file == null)
                {
                    Miss(model);
                    missing = Packages.PackageName(model);
                }
                var camera = target is { } c && Type(c.Value).Contains("CameraActor");
                var single = target is not { } actor || Components(actor).Count(x => MeshOf(x) != null) <= 1;
                var kind = camera ? "camera" : isVfxBinding ? "vfx" : geometry && file != null ? "geocache" : spawnable ? "spawnable" : "actor";
                var placedAt = _placedIn.TryGetValue(id, out var where) ? where : default;
                var states = file != null && target is { } holderOfStates ? StatesOf(holderOfStates, parent, file) : null;
                bindings.Add(new SequenceBinding(id, labels.GetValueOrDefault(id) ?? Text(item["Name"]) ?? id,
                    kind, parent, file, file == null ? null : from, missing, parent == null && single, placedAt.Level, placedAt.Actor,
                    file != null && kind is "actor" or "spawnable" or "geocache" && target is { } meshOwner ? OverridesOf(MeshComponentOf(meshOwner)) : null,
                    states?.Hidden, states?.State ?? 0));
                if (target is { } placed) fromLevel.AddRange(LevelTracks(id, parent, placed, camera));
            }
            return (bindings, fromLevel);
        }

        private void FindActor(string id, Dictionary<string, JToken?[]> locators, Dictionary<string, string> lost)
        {
            foreach (var fragment in locators.GetValueOrDefault(id) ?? [])
            {
                var location = fragment?["RuntimePath"] ?? fragment?["Path"];
                if (Text(location?["AssetPathName"]) is not { } asset || Text(location?["SubPathString"]) is not { Length: > 0 } inside) continue;
                var level = Load(asset);
                var name = inside.Split('.')[^1];
                _placedIn[id] = (Packages.PackageName(asset), name);
                var index = level == null ? -1 : level.FindActor(name);
                if (index >= 0) _targets[id] = new Node(level!, index);
                else lost[id] = level == null ? Packages.PackageName(asset) : $"{Packages.PackageName(asset)}:{inside}";
            }
        }

        private void FindComponent(string id, string name, string parent, Dictionary<string, JToken?[]> locators)
        {
            if (!_targets.TryGetValue(parent, out var actor)) return;
            var wanted = (locators.GetValueOrDefault(id) ?? []).Select(f => Text(f?["PathWithinContext"])).FirstOrDefault(p => p != null) ?? name;
            foreach (var component in Components(actor))
                if (Text(component.Value["Name"]) == wanted.Split('.')[^1]) _targets[id] = component;
        }

        /// <summary>Mesh components of other actors in the same level that hang on one of this actor's components.</summary>
        private IEnumerable<(Node Component, string Model)> AttachedMeshes(Node actor)
        {
            var own = Components(actor).Select(c => c.Index).ToHashSet();
            if (own.Count == 0) yield break;
            for (var i = 0; i < actor.Exports.Count; i++)
            {
                var c = new Node(actor.Exports, i);
                if (own.Contains(i) || Locate(c["AttachParent"]) is not { } above || !ReferenceEquals(above.Exports, actor.Exports) || !own.Contains(above.Index)) continue;
                if (MeshOf(c) is { } mesh) yield return (c, mesh.Path);
            }
        }

        /// <summary>Exports owned by an actor. An owner is always in the same package.</summary>
        private static IEnumerable<Node> Components(Node actor) =>
            actor.Exports.Children(actor.Index).Select(i => new Node(actor.Exports, i));

        private (string? Path, string? From) Model(Node target)
        {
            if (MeshOf(target) is { } own) return own;
            var meshes = Components(target).Select(MeshOf).OfType<(string Path, string From)>().DistinctBy(m => m.Path).ToArray();
            return meshes.Length == 1 ? meshes[0] : (null, null);
        }

        /// <summary>The blueprint's states of the mesh a binding draws, with the actor's current state.</summary>
        private (IReadOnlyDictionary<int, int[]> Hidden, int State)? StatesOf(Node target, string? parent, string mesh)
        {
            if ((parent == null ? target : Locate(target.Value["Outer"])) is not { } actor) return null;
            var component = parent == null ? MeshComponentOf(target) : target;
            if (Regex.Match(Text(actor.Value["Class"]) ?? "", @"BlueprintGeneratedClass'(/Game/[^.']+)\.") is not { Success: true } match) return null;
            if (source.States(match.Groups[1].Value, Text(component.Value["Name"]) ?? "", mesh) is not { } states) return null;
            return (states.Hidden, actor["Status"] is { } status ? (int)Number(status, states.Default) : states.Default);
        }

        private static bool IsFalse(JToken? value) => value?.Type == JTokenType.Boolean && !(bool)value;

        /// <summary>Mesh of a component, or of the blueprint template it was made from.</summary>
        private (string Path, string From)? MeshOf(Node component)
        {
            Node? current = component;
            // The game never draws a component kept out of the main pass or hidden in game: an LGTMap "Fake_Shadow"
            // plane (bRenderInMainPass and bRenderInDepthPass False) only casts a shadow.
            if (IsFalse(component["bRenderInMainPass"]) || IsFalse(component["bVisible"]) || component["bHiddenInGame"]?.Type == JTokenType.Boolean && (bool)component["bHiddenInGame"]!) return null;
            for (var depth = 0; current is { } c && depth < 8; depth++)
            {
                foreach (var name in (string[])["SkeletalMeshAsset", "SkeletalMesh", "SkinnedAsset", "StaticMesh", "GeometryCache"])
                    if (Reference(c[name]) is { } mesh) return (mesh.Package, depth == 0 ? "level" : "blueprint");
                current = Locate(c.Value["Template"]);
            }
            return null;
        }

        private (string Path, string From)? NiagaraOf(Node target)
        {
            static (string Path, string From)? Check(Node component, SequenceReader.Pass pass, int depth)
            {
                Node? current = component;
                for (var d = depth; current is { } c && d < 8; d++)
                {
                    var type = Type(c.Value);
                    if (type.Contains("Niagara", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var prop in (string[])["Asset", "NiagaraSystem", "System"])
                            if (Reference(c[prop]) is { } ns)
                                return (ns.Package, d == 0 ? "level" : "blueprint");
                    }
                    current = pass.Locate(c.Value["Template"]);
                }
                return null;
            }

            if (Check(target, this, 0) is { } own) return own;
            foreach (var child in Components(target))
                if (Check(child, this, 0) is { } c) return c;
            return null;
        }

        /// <summary>Placement, attachment and view angle an actor has in its level.</summary>
        private IEnumerable<SequenceTrack> LevelTracks(string id, string? parent, Node target, bool camera)
        {
            var root = Locate(target["RootComponent"]) ?? target;
            var m = Placement(root, parent == null);
            if (Matrix4x4.Decompose(m, out var s, out var q, out var t))
                yield return Constant(id, "transform", "LevelTransform", "Transform", new()
                {
                    ["tx"] = t.X, ["ty"] = t.Y, ["tz"] = t.Z, ["qx"] = q.X, ["qy"] = q.Y, ["qz"] = q.Z, ["qw"] = q.W, ["sx"] = s.X, ["sy"] = s.Y, ["sz"] = s.Z,
                });
            var above = parent ?? BoundParent(root);
            if (above != null && above != id)
                yield return new SequenceTrack($"level-attach-{id}", id, "attach", "LevelAttachment", "Attach",
                    [new SequenceSection { Start = _start, End = _end, Binding = above }]);
            if (!camera) yield break;
            foreach (var c in Components(target).Where(c => Type(c.Value).Contains("CameraComponent")))
            {
                if (c["FieldOfView"] is { } fov) yield return Constant(id, "float", "LevelCamera", "FieldOfView", new() { ["value"] = Number(fov, 90) });
                if (c["Filmback"] is JObject filmback) _sensors[id] = Number(filmback["SensorWidth"], 24.89);
                // Picture shape. A cine camera letterboxes to its sensor unless told not to (UCineCameraComponent sets
                // bConstrainAspectRatio); a cooked filmback without a height is taken as 16:9.
                var back = c["Filmback"] as JObject;
                var sensorAspect = back?["SensorHeight"] is { } sh && Number(sh, 0) > 0 ? Number(back["SensorWidth"], 24.89) / Number(sh, 1)
                    : Number(back?["SensorAspectRatio"] ?? c["AspectRatio"], 16.0 / 9);
                var constrain = c["bConstrainAspectRatio"] is { Type: JTokenType.Boolean } b ? (bool)b : Type(c.Value).Contains("CineCameraComponent");
                yield return Constant(id, "aspect", "LevelCamera", "SensorAspect", new() { ["value"] = sensorAspect });
                yield return Constant(id, "aspect", "LevelCamera", "bConstrainAspectRatio", new() { ["value"] = constrain ? 1 : 0 });
                if (!Type(c.Value).Contains("CineCameraComponent")) continue;
                // The lens, for depth of field; keyed values replace these in AddCameraAngles. Defaults are Unreal's.
                var focus = c["FocusSettings"] as JObject;
                var method = Text(focus?["FocusMethod"]) ?? "";
                if (method.EndsWith("Disable") || method.EndsWith("DoNotOverride")) continue;
                var lens = c["LensSettings"] as JObject;
                foreach (var (name, value) in new[]
                {
                    ("LensFocus", Number(focus?["ManualFocusDistance"], 100000)),
                    ("LensAperture", Number(c["CurrentAperture"], 2.8)),
                    ("LensFocal", Number(c["CurrentFocalLength"], 35)),
                    ("LensSensor", _sensors.GetValueOrDefault(id, 24.89)),
                    ("LensMaxForeground", Number(c["LensSettings"]?["MaxForegroundRadius"] ?? lens?["MaxForegroundRadius"], 0.025)),
                })
                    yield return new SequenceTrack($"level-{name}-{id}", id, "float", "LevelCamera", name, [new SequenceSection
                    {
                        Start = _start, End = _end, Channels = new() { ["value"] = [new SequenceKey(_start, value, "constant")] },
                    }]);
            }
        }

        private SequenceTrack Constant(string id, string type, string raw, string name, Dictionary<string, double> values) =>
            new($"level-{type}-{id}", id, type, raw, name, [new SequenceSection
            {
                Start = _start, End = _end, Channels = values.ToDictionary(v => v.Key, v => new List<SequenceKey> { new(_start, v.Value, "constant") }),
            }]);

        /// <summary>The binding whose actor owns the component this one hangs on.</summary>
        private string? BoundParent(Node component) =>
            Locate(component["AttachParent"]) is { } above && Locate(above.Value["Outer"]) is { } owner
                ? _targets.FirstOrDefault(t => t.Value == owner).Key
                : null;

        private Matrix4x4 Placement(Node component, bool throughActors)
        {
            var m = Matrix4x4.Identity;
            Node? current = component;
            for (var depth = 0; current is { } c && depth < 16; depth++)
            {
                m *= Skeleton.Local(new MeshBone("", -1, Location(c["RelativeLocation"]), Rotation(c["RelativeRotation"]), Scale(c["RelativeScale3D"])));
                current = throughActors && BoundParent(c) == null ? Locate(c["AttachParent"]) : null;
            }
            return m;
        }

        /// <summary>The component that holds an actor's mesh: the actor itself, or its only mesh component.</summary>
        private Node MeshComponentOf(Node actor)
        {
            if (MeshOf(actor) != null) return actor;
            var withMesh = Components(actor).Where(c => MeshOf(c) != null).ToArray();
            return withMesh.Length == 1 ? withMesh[0] : actor;
        }

        /// <summary>
        /// A mesh component's OverrideMaterials as file paths per slot, null when it sets none. A light card is a
        /// basic Plane whose material is set here (MI_SFC_N_SmoothRadi, MI_Fake_Cloud_Static…); without it the plane
        /// draws as an opaque default-material wall.
        /// </summary>
        private IReadOnlyList<string?>? OverridesOf(Node component)
        {
            // Static meshes and geometry caches only: character parts keep their own materials (built per part).
            if (!Type(component.Value).Contains("StaticMesh") && !Type(component.Value).Contains("GeometryCache")) return null;
            var list = Items(Inherited(component, "OverrideMaterials")).Select(m => Reference(m) is { } r ? source.FilePath(r.Package) : null).ToArray();
            return list.Any(m => m != null) ? list : null;
        }

        /// <summary>A component's property, or its blueprint template's when the instance does not override it.</summary>
        private JToken? Inherited(Node component, string name)
        {
            Node? current = component;
            for (var depth = 0; current is { } c && depth < 8; depth++)
            {
                if (c[name] is { } value) return value;
                current = Locate(c.Value["Template"]);
            }
            return null;
        }

        /// <summary>Placement of a component relative to its actor's root component (the root itself left out).</summary>
        private Matrix4x4 BelowRoot(Node component, Node? root)
        {
            var m = Matrix4x4.Identity;
            Node? current = component;
            for (var depth = 0; current is { } c && depth < 16; depth++)
            {
                if (root is { } r && ReferenceEquals(c.Exports, r.Exports) && c.Index == r.Index) break;
                var parent = Locate(Inherited(c, "AttachParent"));
                if (parent == null && depth > 0) break; // the template's own root
                m *= Skeleton.Local(new MeshBone("", -1, Location(Inherited(c, "RelativeLocation")), Rotation(Inherited(c, "RelativeRotation")), Scale(Inherited(c, "RelativeScale3D"))));
                current = parent;
            }
            return m;
        }

        /// <summary>A focal length belongs to the camera component. The view angle is added to the camera itself.</summary>
        private void AddCameraAngles(List<SequenceTrack> tracks, List<SequenceBinding> bindings)
        {
            foreach (var b in bindings.Where(b => b.Parent != null && bindings.Any(p => p.Id == b.Parent && p.Kind == "camera")))
            {
                // Keyed lens values of the component replace the camera's level values.
                SequenceTrack? Keyed(string suffix) => tracks.FirstOrDefault(t => t.Binding == b.Id && t.Type == "float"
                    && t.Name.EndsWith(suffix, StringComparison.Ordinal) && t.Sections.Any(s => s.Channels is { Count: > 0 }));
                foreach (var (suffix, name) in new[] { ("ManualFocusDistance", "LensFocus"), ("CurrentAperture", "LensAperture"),
                    ("CurrentFocalLength", "LensFocal"), ("SensorWidth", "LensSensor"), ("MaxForegroundRadius", "LensMaxForeground") })
                {
                    if (Keyed(suffix) is not { } keyed || tracks.All(t => !(t.Binding == b.Parent && t.Name == name))) continue;
                    tracks.RemoveAll(t => t.Binding == b.Parent && t.Name == name);
                    tracks.Add(new SequenceTrack($"lens-{keyed.Id}", b.Parent!, "float", keyed.RawType, name, keyed.Sections));
                }
                var angles = tracks.Where(t => t.Binding == b.Id && t.Type == "float" && t.Name is "CurrentFocalLength" or "FieldOfView"
                                               && t.Sections.Any(s => s.Channels != null)).ToArray();
                // The engine derives the angle from the focal length, so that one wins.
                if (angles.OrderBy(t => t.Name).FirstOrDefault() is not { } track) continue;
                var sensor = Keyed("SensorWidth")?.Sections.SelectMany(s => s.Channels?.Values.SelectMany(k => k) ?? []).Select(k => (double?)k.V).FirstOrDefault()
                    ?? _sensors.GetValueOrDefault(b.Parent!, 24.89);
                double Angle(double v) => track.Name == "FieldOfView" ? v : v > 0 ? 360 / Math.PI * Math.Atan(sensor / (2 * v)) : 0;
                tracks.RemoveAll(t => t.Binding == b.Parent && t.RawType == "LevelCamera" && t.Name == "FieldOfView");
                tracks.Add(new SequenceTrack($"fov-{track.Id}", b.Parent, "float", track.RawType, "FieldOfView", track.Sections.Select(s => new SequenceSection
                {
                    Start = s.Start, End = s.End,
                    Channels = s.Channels?.ToDictionary(c => c.Key, c => c.Value.Select(k => k with { V = Angle(k.V) }).ToList()),
                }).ToList()));
            }
        }

        /// <summary>
        /// Event keys that switch a blueprint's state (<c>StatSwitch(n)</c>, spelled <c>StatSwich</c> in some blueprints)
        /// become state keys on the bound actor, which the player already applies. An event track plays only when every
        /// call is understood; otherwise it stays grey ("other") with its calls in its name.
        /// </summary>
        private static void EventCallsToStates(List<SequenceTrack> tracks, List<SequenceBinding> bindings)
        {
            for (var i = 0; i < tracks.Count; i++)
            {
                var track = tracks[i];
                if (track.Type != "call") continue;
                var calls = track.Sections.SelectMany(s => (s.Calls ?? []).Select(c => (s, c))).ToList();
                var understood = true;
                foreach (var group in calls.GroupBy(x => x.c.Bound ?? ""))
                {
                    var binding = bindings.FirstOrDefault(b => b.Name.Equals(group.Key, StringComparison.OrdinalIgnoreCase))?.Id ?? track.Binding;
                    var keys = new List<SequenceKey>();
                    var slots = new Dictionary<string, List<SequenceKey>>();
                    foreach (var (_, c) in group)
                    {
                        if (c.Function is "StatSwitch" or "StatSwich" && c.Args.Count == 1 && int.TryParse(c.Args[0], out var n) && binding != null)
                            keys.Add(new SequenceKey(c.T, n, "constant"));
                        // USkinnedMeshComponent::ShowMaterialSection(MaterialID, SectionIndex, bShow, LODIndex): one material slot on or off.
                        else if (c.Function == "ShowMaterialSection" && c.Args.Count >= 3 && int.TryParse(c.Args[0], out var slot) && c.Args[2] is "true" or "false" && binding != null)
                            (slots.TryGetValue($"slot{slot}", out var list) ? list : slots[$"slot{slot}"] = []).Add(new SequenceKey(c.T, c.Args[2] == "true" ? 1 : 0, "constant"));
                        else understood = false;
                    }
                    if (slots.Count > 0)
                        tracks.Add(new SequenceTrack($"{track.Id}-slots-{binding}", binding, "slots", track.RawType, "ShowMaterialSection",
                            [new SequenceSection { Start = slots.Values.SelectMany(k => k).Min(k => k.T), End = group.Max(x => x.s.End),
                                Channels = slots.ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(k => k.T).ToList()) }]));
                    if (keys.Count == 0) continue;
                    var end = group.Max(x => x.s.End);
                    tracks.Add(new SequenceTrack($"{track.Id}-state-{binding}", binding, "state", track.RawType, "Status",
                        [new SequenceSection { Start = keys.Min(k => k.T), End = end, Channels = new() { ["value"] = keys.OrderBy(k => k.T).ToList() } }]));
                }
                var label = string.Join(", ", calls.Select(x => $"{x.c.Function}({string.Join(",", x.c.Args)})").Distinct().Take(6));
                tracks[i] = track with { Type = understood && calls.Count > 0 ? "call" : "other", Name = calls.Count > 0 ? label : track.Name };
            }
        }

        private static string TrackType(string raw) => raw switch
        {
            "MovieScene3DTransformTrack" => "transform",
            "MovieSceneSkeletalAnimationTrack" => "animation",
            "MovieSceneCameraCutTrack" => "cameraCut",
            "MovieSceneCinematicShotTrack" or "MovieSceneSubTrack" => "shot",
            "MovieSceneVisibilityTrack" or "MovieSceneSpawnTrack" => "visibility",
            "MovieScene3DAttachTrack" => "attach",
            "MovieSceneFloatTrack" or "MovieSceneDoubleTrack" => "float",
            "MovieSceneNiagaraSystemTrack" => "vfx",
            // A user parameter of a Niagara component driven over time (named by its Parameter, e.g. "Width").
            "MovieSceneNiagaraFloatParameterTrack" or "MovieSceneNiagaraVectorParameterTrack"
                or "MovieSceneNiagaraBoolParameterTrack" or "MovieSceneNiagaraColorParameterTrack" => "niagara",
            // Scales playback speed over time (FloatCurve, default 1.0).
            "MovieSceneSlomoTrack" => "slomo",
            "MovieSceneGeometryCacheTrack" => "geocache",
            "MovieSceneColorTrack" => "color",
            // The game's own track: numbered keys that start dialogue nodes, which hold the voices.
            "SPSequenceEventTrack" => "event",
            // Shows or hides whole sublevels while a section runs (59 of 70 audited cuts).
            "MovieSceneLevelVisibilityTrack" => "levelVisibility",
            // A full-screen fade to FadeColor by a 0-1 curve.
            "MovieSceneFadeTrack" => "fade",
            // Calls functions of the Director blueprint on a bound actor at its keys (see DirectorCalls).
            "MovieSceneEventTrack" => "call",
            // The game's own track: which shot maps (LGT/FX/ANIMap) are loaded over which time range.
            "SPLevelPrestreamingTrack" => "prestream",
            // Parameter curves on the material in one slot of a mesh component (scalar, vector, colour by parameter name).
            "MovieSceneComponentMaterialTrack" => "materialParam",
            // A material set on a slot at a time (OverrideMaterials[n]).
            "MovieScenePrimitiveMaterialTrack" => "materialSwap",
            // An object property keyed over time; played only where it is a mesh (see Track). Others stay grey.
            "MovieSceneObjectPropertyTrack" => "objectSwap",
            // Moves the bound actor along another actor's spline by a 0-1 timing curve (see PathChannels).
            "MovieScene3DPathTrack" => "path",
            // Custom primitive data of a mesh component by index (UMovieSceneCustomPrimitiveDataSection, a parameter section
            // whose parameter names are the first index). Read; no viewer material reads primitive data, so it stays grey.
            "MovieSceneCustomPrimitiveDataTrack" => "customData",
            _ => "other",
        };

        private SequenceTrack Track(Node track, string? binding)
        {
            var raw = Type(track.Value);
            var type = TrackType(raw);
            var property = track["PropertyBinding"];
            var name = Text(property?["PropertyPath"]) ?? Text(property?["PropertyName"]) ?? Regex.Replace(raw, "^MovieScene|Track$", "");
            // A character blueprint's state, which hides or shows parts of its meshes.
            if (name == "Status" && raw is "MovieSceneIntegerTrack" or "MovieSceneByteTrack") type = "state";
            // The camera's picture shape: letterbox on/off and which field of view is kept (see the camera constants below).
            if (raw == "MovieSceneBoolTrack" && name is "bConstrainAspectRatio" or "bOverrideAspectRatioAxisConstraint"
                || raw == "MovieSceneByteTrack" && name == "AspectRatioAxisConstraint") type = "aspect";
            // Shadow casting and light temperature bools that toggle the viewer's lights/meshes.
            if (raw == "MovieSceneBoolTrack" && name is "CastShadow" or "CastShadows") type = "shadow";
            if (raw == "MovieSceneBoolTrack" && name is "bUseTemperature" or "OverrideMainLightParam.bUseTemperature") type = "lightBool";
            // Post-process colour saturation/contrast vector tracks played by FilmPass.
            if (raw is "MovieSceneDoubleVectorTrack" or "MovieSceneFloatVectorTrack"
                && name is "Settings.ColorSaturation" or "Settings.ColorContrast") type = "gradeVector";
            if (type == "niagara" && Text(track["Parameter"]?["Name"]) is { Length: > 0 } parameterName) name = parameterName;
            var sections = new[] { "Sections", "AnimationSections", "ConstraintSections" }.SelectMany(list => Items(track[list])).Select(Follow).OfType<Node>()
                .Where(s => s["bIsActive"]?.Value<bool>() != false)
                .SelectMany(s => type == "prestream" ? Prestream(s) : [Section(s, type, raw)]).OrderBy(s => s.Start).ToList();
            if (type is "materialParam" or "materialSwap" or "objectSwap") type = MaterialTrack(track, type, name, sections);
            // A path whose spline could not be found or read plays nothing: grey, so the audit still counts it.
            if (type == "path" && !sections.Any(s => s.Channels is { Count: > 0 })) type = "other";
            if (type == "customData")
            {
                var indices = sections.SelectMany(s => s.Channels?.Keys ?? Enumerable.Empty<string>()).Select(k => int.Parse(k[3..])).Distinct().Order().ToArray();
                name = indices.Length == 0 ? "CustomPrimitiveData (no keys read)"
                    : $"CustomPrimitiveData[{string.Join(",", indices)}] (read; no visible effect: the viewer's materials do not use primitive data indices)";
            }
            return new SequenceTrack(Text(track.Value["Name"]) ?? raw, binding, type, raw, name, sections);
        }

        /// <summary>
        /// Material and mesh tracks play only when the section keys were read and, for materials, the slot is known;
        /// otherwise the track stays grey ("other") so the audit still counts it. Property names are those of UE 5.4's
        /// UMovieSceneComponentMaterialTrack / UMovieScenePrimitiveMaterialTrack (FComponentMaterialInfo) and have not
        /// been checked against this game's cooked JSON.
        /// </summary>
        private static string MaterialTrack(Node track, string type, string name, List<SequenceSection> sections)
        {
            var info = track["MaterialInfo"] as JObject;
            if (Text(info?["MaterialType"])?.Contains("Overlay", StringComparison.OrdinalIgnoreCase) == true) return "other";
            int? slot = null;
            if (type != "objectSwap")
            {
                var index = info?["MaterialSlotIndex"] ?? track["MaterialIndex"] ?? track["MaterialSlotIndex"];
                if (index is { Type: JTokenType.Integer or JTokenType.Float } && Number(index, -1) >= 0) slot = (int)Number(index, -1);
                else if (Regex.Match(name, @"\[(\d+)\]") is { Success: true } m) slot = int.Parse(m.Groups[1].Value);
                // An indexed slot 0 is not stored (the default value), only its name is.
                else if (Text(info?["MaterialType"])?.Contains("Indexed", StringComparison.OrdinalIgnoreCase) == true) slot = 0;
                if (slot == null) return "other";
            }
            else if (!Regex.IsMatch(name, "^(SkeletalMesh|SkeletalMeshAsset|SkinnedAsset|StaticMesh)$", RegexOptions.IgnoreCase)) return "other";
            foreach (var s in sections) s.Slot = slot;
            return sections.Any(s => s.Channels is { Count: > 0 }) ? type : "other";
        }

        /// <summary>One section per <c>LevelKeyframes</c> entry: the levels it names, loaded (Shown) or released.</summary>
        private IEnumerable<SequenceSection> Prestream(Node section) =>
            Items(section["LevelKeyframes"]).Select(k => new SequenceSection
            {
                Start = Number(k["StartFrameNumber"]?["Value"], 0) / _tick,
                End = Number(k["EndFrameNumber"]?["Value"], 0) / _tick,
                Shown = k["bIsRelease"]?.Type != JTokenType.Boolean || !(bool)k["bIsRelease"]!,
                Levels = Items(k["Entries"]).Select(e => Text(e["LevelName"])).OfType<string>().Where(n => n.Length > 0 && n != "None").ToArray(),
            });

        private SequenceSection Section(Node section, string type, string raw)
        {
            var (start, end) = Range(section["SectionRange"], _tick, _start, _end);
            var result = new SequenceSection { Start = start, End = end };
            switch (type)
            {
                case "transform":
                    result.Channels = _curves.Transform(Props(section.Value));
                    break;
                case "animation":
                    var clip = section["Params"];
                    result.Anim = Asset(clip?["Animation"]);
                    result.StartOffset = (Number(clip?["FirstLoopStartFrameOffset"]?["Value"], 0) + Number(clip?["StartFrameOffset"]?["Value"], 0)) / _tick;
                    result.PlayRate = PlayRate(clip?["PlayRate"]);
                    if (_curves.Keys(clip?["Weight"], 1) is { Count: > 1 } weight) result.Channels = new() { ["weight"] = weight };
                    break;
                case "cameraCut":
                    result.Binding = Guid(section["CameraBindingID"]?["Guid"]);
                    break;
                case "shot":
                    result.Sequence = Asset(section["SubSequence"]);
                    result.PlayRate = PlayRate(section["Parameters"]?["TimeScale"]);
                    var offset = Number(section["Parameters"]?["StartFrameOffset"]?["Value"], 0);
                    result.StartOffset = offset == 0 ? 0 : offset / InnerTick(result.Sequence);
                    break;
                case "visibility":
                    // Both curves store "shown" (UE applies SetActorHiddenInGame(!value) for visibility). Their class
                    // default is true, so a cooked section only carries DefaultValue when an artist set it to False,
                    // which hides the actor for the section: Cut022 hides the hall doors while the ANIMap's prop door opens.
                    result.Channels = new() { ["visible"] = _curves.Bools(section["BoolCurve"], true) };
                    break;
                case "attach":
                    result.Binding = Guid(section["ConstraintBindingID"]?["Guid"]);
                    result.Socket = Text(section["AttachSocketName"]) is { } socket && socket != "None" ? socket : null;
                    break;
                case "event":
                    var times = Items(section["EventChannel"]?["KeyTimes"]).Select(k => Number(k["Value"], 0) / _tick);
                    var ids = Items(section["EventChannel"]?["KeyValues"]).Select(k => Number(k["EventID"], -1));
                    result.Channels = new() { ["event"] = times.Zip(ids, (t, id) => new SequenceKey(t, id, "constant")).Where(k => k.V >= 0).ToList() };
                    break;
                case "aspect" when section["BoolCurve"] is { } boolCurve:
                    result.Channels = new() { ["value"] = _curves.Bools(boolCurve, false) };
                    break;
                case "state":
                case "aspect":
                    var channel = section["IntegerCurve"] ?? section["ByteCurve"];
                    var at = Items(channel?["Times"]).Select(k => Number(k["Value"], 0) / _tick).ToArray();
                    var values = Items(channel?["Values"]).Select(v => Number(v, 0)).ToArray();
                    var keys_ = at.Zip(values, (t, v) => new SequenceKey(t, v, "constant")).ToList();
                    if (keys_.Count == 0 && channel?["DefaultValue"] is { } fixedValue) keys_.Add(new SequenceKey(start, Number(fixedValue, 0), "constant"));
                    if (keys_.Count > 0) result.Channels = new() { ["value"] = keys_ };
                    break;
                case "color":
                    // Linear RGB, as the sequencer keys colours.
                    var rgb = new (string Name, JToken? Curve)[] { ("r", section["RedCurve"]), ("g", section["GreenCurve"]), ("b", section["BlueCurve"]) };
                    var colour = rgb.Select(c => (c.Name, Keys: _curves.Keys(c.Curve, null))).Where(c => c.Keys is { Count: > 0 }).ToDictionary(c => c.Name, c => c.Keys!);
                    if (colour.Count == 3) result.Channels = colour;
                    break;
                case "float":
                case "slomo":
                    if (_curves.Keys(section["FloatCurve"] ?? section["DoubleCurve"], null) is { Count: > 0 } keys) result.Channels = new() { ["value"] = keys };
                    break;
                case "shadow":
                case "lightBool":
                    result.Channels = new() { ["value"] = _curves.Bools(section["BoolCurve"], false) };
                    break;
                case "gradeVector":
                    var vec = VectorChannels(section, ["r", "g", "b", "a"], 4);
                    if (vec.Count > 0) result.Channels = vec;
                    break;
                case "niagara":
                    if (raw == "MovieSceneNiagaraVectorParameterTrack")
                    {
                        var count = Math.Clamp((int)Number(section["ChannelsUsed"], 4), 1, 4);
                        var nvec = VectorChannels(section, ["x", "y", "z", "w"], count);
                        if (nvec.Count > 0) result.Channels = nvec;
                    }
                    else if (raw == "MovieSceneNiagaraBoolParameterTrack")
                    {
                        result.Channels = new() { ["bool"] = _curves.Bools(section["BoolCurve"], false) };
                    }
                    else if (raw == "MovieSceneNiagaraColorParameterTrack")
                    {
                        var rgba = new (string Name, JToken? Curve)[] { ("r", section["RedCurve"]), ("g", section["GreenCurve"]), ("b", section["BlueCurve"]), ("a", section["AlphaCurve"]) };
                        var ncol = rgba.Select(c => (c.Name, Keys: _curves.Keys(c.Curve, null))).Where(c => c.Keys is { Count: > 0 }).ToDictionary(c => c.Name, c => c.Keys!);
                        if (ncol.Count > 0) result.Channels = ncol;
                    }
                    else if (_curves.Keys(section["FloatCurve"] ?? section["DoubleCurve"], null) is { Count: > 0 } nkeys)
                    {
                        result.Channels = new() { ["value"] = nkeys };
                    }
                    break;
                case "geocache":
                    var playback = section["Params"];
                    result.StartOffset = Number(playback?["StartFrameOffset"]?["Value"], 0) / _tick;
                    result.PlayRate = PlayRate(playback?["PlayRate"]);
                    break;
                case "fade":
                    if (_curves.Keys(section["FloatCurve"], null) is { Count: > 0 } fade)
                    {
                        var tint = section["FadeColor"];
                        result.Channels = new() { ["value"] = fade };
                        foreach (var (c, name) in new[] { ("r", "R"), ("g", "G"), ("b", "B") })
                            result.Channels[c] = [new SequenceKey(start, Number(tint?[name], 0), "constant")];
                    }
                    break;
                case "call":
                    var callTimes = Items(section["EventChannel"]?["KeyTimes"]).Select(k => Number(k["Value"] ?? k, 0) / _tick).ToArray();
                    var callValues = Items(section["EventChannel"]?["KeyValues"]).ToArray();
                    result.Calls = [];
                    for (var i = 0; i < Math.Min(callTimes.Length, callValues.Length); i++)
                    {
                        var ptrs = callValues[i]["Ptrs"];
                        // A pointer, its function or its property may be a bare value (a null or a name) instead of an object: reading a child of it threw.
                        var bound = Text(ptrs?["BoundObjectProperty"]) ?? Text((ptrs?["BoundObjectProperty"] as JObject)?["Path"]?.FirstOrDefault());
                        var name = Text((ptrs?["Function"] as JObject)?["ObjectName"]);
                        var entry = name?.Split(':').LastOrDefault()?.TrimEnd((char)39);
                        var package = Reference(ptrs?["Function"]) is { } fn ? source.FilePath(fn.Package) : null;
                        var calls = package != null && entry != null ? source.DirectorCalls(package, entry) : null;
                        if (calls is not { Count: > 0 }) result.Calls.Add(new SequenceEventCall(callTimes[i], bound, entry ?? "?", []));
                        else foreach (var c in calls) result.Calls.Add(new SequenceEventCall(callTimes[i], bound, c.Function, c.Args));
                    }
                    break;
                case "levelVisibility":
                    // UMovieSceneLevelVisibilitySection: Visibility (ELevelVisibility, Visible when unset) and LevelNames.
                    result.Shown = Text(section["Visibility"])?.EndsWith("Hidden", StringComparison.Ordinal) != true;
                    result.Levels = Items(section["LevelNames"]).Select(n => Text(n)).OfType<string>().Where(n => n.Length > 0 && n != "None").ToArray();
                    break;
                case "materialParam":
                    {
                        var parameters = MaterialParameters(section);
                        if (parameters.Count > 0) result.Channels = parameters;
                    }
                    break;
                case "materialSwap":
                    ObjectChannel(result, section["MaterialChannel"] ?? section["ObjectChannel"], start);
                    break;
                case "objectSwap":
                    ObjectChannel(result, section["ObjectChannel"] ?? section["MaterialChannel"], start);
                    break;
                case "vfx":
                    result.Vfx = Asset(section["System"] ?? section["NiagaraSystem"] ?? section["Asset"]);
                    result.StartOffset = Number(section["StartFrameOffset"]?["Value"], 0) / _tick;
                    break;
                case "path":
                    result.Binding = Guid(section["ConstraintBindingID"]?["Guid"]);
                    if (PathChannels(section, result.Binding, start, end) is { Count: > 0 } baked) result.Channels = baked;
                    break;
                case "customData":
                    {
                        var data = CustomPrimitiveData(section);
                        if (data.Count > 0) result.Channels = data;
                    }
                    break;
            }
            return result;
        }

        /// <summary>
        /// Custom primitive data curves as channels <c>cpdN</c>, N the data index. The section is a parameter section whose
        /// parameter name is the first index (read from Cut020 Shot017a's LGTSEQ: <c>ColorParameterNamesAndCurves</c>, name "0"):
        /// a colour fills four indices (R, G, B, A), a vector three, a 2D vector two, a scalar one.
        /// </summary>
        private Dictionary<string, List<SequenceKey>> CustomPrimitiveData(Node section)
        {
            var channels = new Dictionary<string, List<SequenceKey>>();
            void Read(string list, string[] fields)
            {
                foreach (var item in Items(section[list]).Concat(Items(section[list.Replace("Names", "Infos")])))
                {
                    var raw = item["ParameterName"] ?? item["ParameterInfo"]?["Name"];
                    var first = Text(raw) is { } text && int.TryParse(text, out var parsed) ? parsed : (int)Number(raw, -1);
                    if (first < 0) continue;
                    for (var i = 0; i < fields.Length; i++)
                        if (_curves.Keys(item[fields[i]], null) is { Count: > 0 } keys) channels[$"cpd{first + i}"] = keys;
                }
            }
            Read("ScalarParameterNamesAndCurves", ["ParameterCurve"]);
            Read("Vector2DParameterNamesAndCurves", ["XCurve", "YCurve"]);
            Read("VectorParameterNamesAndCurves", ["XCurve", "YCurve", "ZCurve"]);
            Read("ColorParameterNamesAndCurves", ["RedCurve", "GreenCurve", "BlueCurve", "AlphaCurve"]);
            return channels;
        }

        /// <summary>
        /// A 3D path section baked to viewer-space position keys (<c>tx ty tz</c>, metres) at the display rate. As UE's path
        /// system does: the timing curve (0-1, reversed when <c>bReverse</c>) times the spline's length is a distance along the
        /// spline; the spline's <c>ReparamTable</c> turns it into an input key, and the <c>Position</c> curve (Hermite with its
        /// stored tangents) gives the point, placed by the path actor's level transform. Property names read from Cut020_H
        /// Shot009a's FXSEQ and its FXMap's SplineComponent. Rotation along the path (<c>bFollow</c>) is not applied.
        /// </summary>
        private Dictionary<string, List<SequenceKey>>? PathChannels(Node section, string? pathBinding, double start, double end)
        {
            if (pathBinding == null || !_targets.TryGetValue(pathBinding, out var target)) return null;
            var spline = Type(target.Value).Contains("SplineComponent") ? target
                : Components(target).FirstOrDefault(c => Type(c.Value).Contains("SplineComponent"));
            if (spline.Exports == null || Inherited(spline, "SplineCurves") is not JObject curves) return null;
            var points = Items(curves["Position"]?["Points"]).ToArray();
            if (points.Length == 0) return null;
            var looped = curves["Position"]?["bIsLooped"]?.Type == JTokenType.Boolean && (bool)curves["Position"]!["bIsLooped"]!;
            var loopOffset = Number(curves["Position"]?["LoopKeyOffset"], 1);

            Vector3 V(JToken? t) => new((float)Number(t?["X"], 0), (float)Number(t?["Y"], 0), (float)Number(t?["Z"], 0));
            Vector3 PointAt(double key)
            {
                if (points.Length == 1 || key <= Number(points[0]["InVal"], 0)) return V(points[0]["OutVal"]);
                var last = points.Length - 1;
                int i;
                JToken a, b;
                double origin, span;
                if (key >= Number(points[last]["InVal"], 0))
                {
                    if (!looped || loopOffset <= 0) return V(points[last]["OutVal"]);
                    (a, b, origin, span) = (points[last], points[0], Number(points[last]["InVal"], 0), loopOffset);
                }
                else
                {
                    for (i = 0; i < last && Number(points[i + 1]["InVal"], 0) <= key; i++) { }
                    (a, b, origin) = (points[i], points[i + 1], Number(points[i]["InVal"], 0));
                    span = Number(b["InVal"], 0) - origin;
                }
                if (span <= 0) return V(a["OutVal"]);
                var f = (float)((key - origin) / span);
                var mode = Text(a["InterpMode"]) ?? "";
                if (mode.Contains("Constant", StringComparison.Ordinal)) return V(a["OutVal"]);
                if (mode.Contains("Linear", StringComparison.Ordinal)) return Vector3.Lerp(V(a["OutVal"]), V(b["OutVal"]), f);
                // FMath::CubicInterp(P0, T0 * span, P1, T1 * span, f) with the leave tangent of a and the arrive tangent of b.
                float f2 = f * f, f3 = f2 * f;
                return (2 * f3 - 3 * f2 + 1) * V(a["OutVal"]) + (f3 - 2 * f2 + f) * (float)span * V(a["LeaveTangent"])
                       + (f3 - f2) * (float)span * V(b["ArriveTangent"]) + (3 * f2 - 2 * f3) * V(b["OutVal"]);
            }

            // Distance along the spline to input key: the cooked table, or one measured here (10 steps a segment, like UE).
            var table = Items(curves["ReparamTable"]?["Points"]).Select(p => (Distance: Number(p["InVal"], 0), Key: Number(p["OutVal"], 0))).ToList();
            if (table.Count < 2)
            {
                table = [(0, Number(points[0]["InVal"], 0))];
                var lastKey = Number(points[^1]["InVal"], 0) + (looped ? loopOffset : 0);
                var firstKey = Number(points[0]["InVal"], 0);
                var steps = Math.Max(1, (int)Math.Ceiling((lastKey - firstKey) * 10));
                var previous = PointAt(firstKey);
                var distance = 0.0;
                for (var s = 1; s <= steps; s++)
                {
                    var key = firstKey + (lastKey - firstKey) * s / steps;
                    var p = PointAt(key);
                    distance += Vector3.Distance(previous, p);
                    previous = p;
                    table.Add((distance, key));
                }
            }
            var length = table[^1].Distance;
            if (length <= 0) return null;
            double KeyAt(double distance)
            {
                if (distance <= table[0].Distance) return table[0].Key;
                for (var i = 1; i < table.Count; i++)
                    if (distance <= table[i].Distance)
                    {
                        var (d0, k0) = table[i - 1];
                        var (d1, k1) = table[i];
                        return d1 > d0 ? k0 + (k1 - k0) * (distance - d0) / (d1 - d0) : k1;
                    }
                return table[^1].Key;
            }

            var timing = _curves.Keys(section["TimingCurve"], null);
            if (timing is not { Count: > 0 }) return null;
            var reverse = section["bReverse"]?.Type == JTokenType.Boolean && (bool)section["bReverse"]!;
            var root = Locate(target["RootComponent"]) ?? target;
            // The spline below its actor's root, then the actor in its level (the spline itself hangs on a bound actor, so
            // Placement alone would stop at it).
            var world = (ReferenceEquals(spline.Exports, target.Exports) && spline.Index == target.Index ? Matrix4x4.Identity : BelowRoot(spline, root))
                        * Placement(root, true);

            var times = new SortedSet<double>(timing.Select(k => k.T).Where(t => t >= start && t <= end)) { start, end };
            for (var t = start; t < end && times.Count < 20_000; t += 1 / _fps) times.Add(t);
            var channels = new Dictionary<string, List<SequenceKey>> { ["tx"] = [], ["ty"] = [], ["tz"] = [] };
            foreach (var t in times)
            {
                var amount = Math.Clamp(SequenceCurves.Sample(timing, t), 0, 1);
                if (reverse) amount = 1 - amount;
                var local = PointAt(KeyAt(amount * length));
                var p = Vector3.Transform(new Vector3(local.X / 100, local.Z / 100, local.Y / 100), world);
                channels["tx"].Add(new SequenceKey(t, p.X, "linear"));
                channels["ty"].Add(new SequenceKey(t, p.Y, "linear"));
                channels["tz"].Add(new SequenceKey(t, p.Z, "linear"));
            }
            return channels;
        }

        /// <summary>
        /// Parameter curves of a UMovieSceneParameterSection by name: channel <c>s:Name</c> for a scalar, <c>v:Name:r|g|b|a</c> for a
        /// vector (x, y, z read as r, g, b) or colour. Bool parameters are static switches in a material and are not read.
        /// </summary>
        private Dictionary<string, List<SequenceKey>> MaterialParameters(Node section)
        {
            var channels = new Dictionary<string, List<SequenceKey>>();
            string? NameOf(JToken item) => Text(item["ParameterName"]) ?? Text(item["ParameterInfo"]?["Name"]);
            // UE 5.4 keys them by ParameterInfo (…InfosAndCurves); older assets by name (…NamesAndCurves).
            foreach (var item in Items(section["ScalarParameterInfosAndCurves"]).Concat(Items(section["ScalarParameterNamesAndCurves"])))
                if (NameOf(item) is { Length: > 0 } scalar && _curves.Keys(item["ParameterCurve"], null) is { Count: > 0 } keys) channels[$"s:{scalar}"] = keys;
            void Vector(string list, string[] fields, string[] components)
            {
                foreach (var item in Items(section[list]).Concat(Items(section[list.Replace("Names", "Infos")])))
                    if (NameOf(item) is { Length: > 0 } vector)
                        for (var i = 0; i < fields.Length; i++)
                            if (_curves.Keys(item[fields[i]], null) is { Count: > 0 } keys) channels[$"v:{vector}:{components[i]}"] = keys;
            }
            Vector("VectorParameterNamesAndCurves", ["XCurve", "YCurve", "ZCurve"], ["r", "g", "b"]);
            Vector("ColorParameterNamesAndCurves", ["RedCurve", "GreenCurve", "BlueCurve", "AlphaCurve"], ["r", "g", "b", "a"]);
            return channels;
        }

        /// <summary>
        /// An object channel (FMovieSceneObjectPathChannel: <c>Times</c> and <c>KeyValues</c>, with a <c>DefaultValue</c>) whose objects are
        /// assets: <c>index</c> channel into <c>Paths</c>, -1 where a key holds no asset or one that cannot be found.
        /// </summary>
        private void ObjectChannel(SequenceSection result, JToken? channel, double start)
        {
            if (channel is not JObject) return;
            var paths = new List<string>();
            int IndexOf(JToken? value)
            {
                var file = ObjectFile(value);
                if (file == null) return -1;
                var at = paths.FindIndex(p => p.Equals(file, StringComparison.OrdinalIgnoreCase));
                if (at < 0) { paths.Add(file); at = paths.Count - 1; }
                return at;
            }
            var keys = new List<SequenceKey>();
            var times = Items(channel["Times"]).Select(t => (t is JObject ? Number(t["Value"], 0) : Number(t, 0)) / _tick).ToArray();
            var values = Items(channel["KeyValues"] ?? channel["Values"]).ToArray();
            if (times.Length == 0)
            {
                if (channel["DefaultValue"] is { } fallback && IndexOf(fallback) is var only && only >= 0) keys.Add(new SequenceKey(start, only, "constant"));
            }
            else
                for (var i = 0; i < times.Length && i < values.Length; i++) keys.Add(new SequenceKey(times[i], IndexOf(values[i]), "constant"));
            if (keys.Count == 0 || paths.Count == 0) return;
            result.Paths = paths.ToArray();
            result.Channels = new() { ["index"] = keys };
        }

        /// <summary>File of the asset an object key points at: a hard reference (<c>ObjectPath</c>) or a soft path (<c>AssetPathName</c>).</summary>
        private string? ObjectFile(JToken? value)
        {
            if (value is not JObject) return null;
            // A primitive-material key holds { SoftPtr, HardPtr }: the soft path names the asset, the hard one may be null.
            if (value["SoftPtr"] is { } soft && soft.Type != JTokenType.Null) return ObjectFile(soft is JObject ? soft : new JObject { ["AssetPathName"] = Text(soft) }) ?? ObjectFile(value["HardPtr"] as JObject);
            var package = Reference(value)?.Package ?? Reference(value["Value"])?.Package
                ?? new[] { value["AssetPathName"], (value["Value"] as JObject)?["AssetPathName"], (value["Path"] as JObject)?["AssetPathName"], (value["Object"] as JObject)?["AssetPathName"] }
                    .Select(Text).FirstOrDefault(t => t is { Length: > 0 } && t != "None");
            if (package == null) return null;
            if (source.FilePath(package) is { } file) return file;
            Miss(package);
            return null;
        }

        private Dictionary<string, List<SequenceKey>> VectorChannels(Node section, string[] names, int count)
        {
            var channels = new Dictionary<string, List<SequenceKey>>();
            for (var i = 0; i < count && i < names.Length; i++)
            {
                var field = i == 0 ? "Curves" : $"Curves[{i}]";
                if (_curves.Keys(section[field], null) is { Count: > 0 } keys) channels[names[i]] = keys;
            }
            return channels;
        }

        private double InnerTick(string? sequence)
        {
            if (sequence == null || Load(sequence) is not { } pkg) return _tick;
            var idx = pkg.FindType("MovieScene");
            return idx >= 0 && pkg[idx] is { } scene ? Rate(Props(scene)["TickResolution"], 60000) : _tick;
        }

        private string? Asset(JToken? reference)
        {
            if (Reference(reference) is not { } asset) return null;
            if (source.FilePath(asset.Package) is { } file) return file;
            Miss(asset.Package);
            return asset.Package;
        }

        private void Miss(string objectPath)
        {
            if (_metadataOnly) return;
            var package = Packages.PackageName(objectPath);
            if (_missing.Any(m => m.Path == package)) return;
            var diag = source.Diagnose(package);
            if (diag != null)
            {
                _missing.Add(new SequenceMissing(package, diag.Reason, diag.Status, diag.Container, diag.Detail));
                return;
            }
            _missing.Add(new SequenceMissing(package, source.State(package) == PackageState.Locked ? "locked" : "notFound"));
        }

        private ISequenceExports? Load(string objectPath)
        {
            var file = source.FilePath(objectPath);
            if (file != null && file.Equals(source.FilePath(path), StringComparison.OrdinalIgnoreCase)) return exports;
            var key = file ?? Packages.PackageName(objectPath);
            if (_packages.TryGetValue(key, out var known)) return known;
            var result = file == null ? null : source.OpenExports(file);
            if (result == null) Miss(objectPath);
            return _packages[key] = result;
        }

        private Node? Locate(JToken? reference) => Reference(reference) is { } r && Load(r.Package) is { } package && r.Index < package.Count
            ? new Node(package, r.Index) : null;

        private Node? Follow(JToken? reference) => Locate(reference);
    }

    private sealed class JArrayExportList : ISequenceExports
    {
        private readonly JArray _exports;
        private readonly Dictionary<string, int> _actors = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _types = new(StringComparer.Ordinal);
        private readonly Dictionary<int, List<int>> _children = new();

        public JArrayExportList(JArray exports)
        {
            _exports = exports;
            for (var i = 0; i < exports.Count; i++)
            {
                var e = exports[i];
                var type = Type(e);
                if (type.Length > 0) _types.TryAdd(type, i);
                if (Text(e["Name"]) is { } name && type is not ("Level" or "World"))
                    _actors.TryAdd(name, i);
                if (Reference(e["Outer"])?.Index is { } outer && outer != i)
                {
                    if (!_children.TryGetValue(outer, out var list))
                        _children[outer] = list = [];
                    list.Add(i);
                }
            }
        }

        public int Count => _exports.Count;
        public JToken? this[int index] => index >= 0 && index < _exports.Count ? _exports[index] : null;
        public int FindActor(string name) => _actors.GetValueOrDefault(name, -1);
        public int FindType(string type) => _types.GetValueOrDefault(type, -1);
        public IReadOnlyList<int> Children(int outerIndex) => _children.TryGetValue(outerIndex, out var list) ? list : Array.Empty<int>();
    }
}
