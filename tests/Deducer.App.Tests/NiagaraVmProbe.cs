using System.Collections;
using System.Reflection;
using System.Text;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.UObject;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;
using Deducer.Media;

namespace Deducer.App.Tests;

/// <summary>Temporary probe: dumps every NiagaraScript's VM data in a package. Run with DEDUCER_VM_PROBE=path;out.</summary>
public class NiagaraVmProbe
{
    [Fact]
    public void Dump()
    {
        var specFile = Path.Combine(Path.GetTempPath(), "deducer-vm-probe.txt");
        var spec = File.Exists(specFile) ? File.ReadAllText(specFile).Trim() : null;
        if (string.IsNullOrEmpty(spec)) return;
        var (path, outFile) = (spec.Split(';')[0], spec.Split(';')[1]);
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var settings = DeducerSettings.Load(root);
        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(root, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir!, disc);
        using var lib = GameLibrary.Open(settings.GameDir!, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var sb = new StringBuilder();
        if (path == "census") { Census(pkgs, outFile); return; }
        if (path.StartsWith("lods:"))
        {
            var mp = path[5..];
            var pkg = pkgs.Load(mp);
            {
                var file = pkgs.File(mp + ".uasset");
                var raw = file.Read();
                var iop = (CUE4Parse.UE4.Assets.IoPackage)pkg;
                var rd = StaticMeshReader.Read(raw, iop.Summary.TotalHeaderSize, _ => [], 0);
                sb.AppendLine($"End={rd.End} declared={rd.Declared} len={raw.Length}");
                for (var o = rd.End; o + 64 < raw.Length; o++)
                {
                    var vals = new List<string>();
                    for (var k = 0; k < 8; k++) vals.Add($"{BitConverter.ToInt32(raw, o + k * 8)}:{BitConverter.ToSingle(raw, o + k * 8 + 4):G4}");
                    var c = BitConverter.ToInt32(raw, o) == 1;
                    var f0 = BitConverter.ToSingle(raw, o + 4);
                    var f1 = BitConverter.ToSingle(raw, o + 12);
                    if (c && BitConverter.ToInt32(raw, o + 8) == 1 && f0 > 0 && f0 <= 8 && f1 > 0 && f1 < f0)
                        sb.AppendLine($"cand +{o - rd.End}: {string.Join(" ", vals)}");
                }
            }
            foreach (var sm in pkg.GetExports().OfType<CUE4Parse.UE4.Assets.Exports.StaticMesh.UStaticMesh>())
            {
                sb.AppendLine($"{sm.Name} cue4parse LODs={sm.RenderData?.LODs?.Length} mats={sm.StaticMaterials?.Length}");
                foreach (var (l, i) in (sm.RenderData?.LODs ?? []).Select((l, i) => (l, i)))
                    sb.AppendLine($"  LOD{i} verts={l.VertexBuffer?.NumVertices} pos={l.PositionVertexBuffer?.NumVertices} sections={string.Join(",", (l.Sections ?? []).Select(s => $"m{s.MaterialIndex}:{s.NumTriangles}"))}");
            }
            var io = (CUE4Parse.UE4.Assets.IoPackage)pkg;
            for (var b = 0; b < io.BulkDataMap.Length; b++) sb.AppendLine($"bulkmap {b}: off={io.BulkDataMap[b].SerialOffset} size={io.BulkDataMap[b].SerialSize} flags=0x{io.BulkDataMap[b].Flags:x}");
            var conv = new StaticMeshConverter(pkgs, new MaterialReader(pkgs));
            try { var md0 = conv.Convert(mp + ".uasset");
                foreach (var (l, li) in md0.Lods.Select((l, li) => (l, li)))
                {
                    if (l.Color == null) { sb.AppendLine($"LOD{li} no colour"); continue; }
                    var hist = new SortedDictionary<string, int>();
                    for (var v = 0; v < l.Color.Length / 4; v++) { var k = $"{l.Color[v * 4]},{l.Color[v * 4 + 1]},{l.Color[v * 4 + 2]},{l.Color[v * 4 + 3]}"; hist[k] = hist.GetValueOrDefault(k) + 1; }
                    sb.AppendLine($"LOD{li} colours: " + string.Join(" ", hist.OrderByDescending(h => h.Value).Take(12).Select(h => $"[{h.Key}]x{h.Value}")));
                    sb.AppendLine($"LOD{li} uv sets={l.Uvs.Length}");
                }
                foreach (var m in md0.Materials) sb.AppendLine("MAT " + Newtonsoft.Json.JsonConvert.SerializeObject(m).Substring(0, Math.Min(1500, Newtonsoft.Json.JsonConvert.SerializeObject(m).Length)));
                var md = md0; sb.AppendLine("deducer: " + string.Join(" | ", md.Lods.Select(l => $"v={l.Position.Length / 3} " + string.Join(",", l.Sections.Select(s => $"m{s.Material}:{s.Count / 3}"))))); }
            catch (Exception ex) { sb.AppendLine("deducer error " + ex.Message); }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path == "layout") { Layout(pkgs, outFile); return; }
        if (path.StartsWith("anim:"))
        {
            // anim:<package>|<bone substring>: matching bone tracks (first and last keys) and every curve.
            var (clipPath, part) = (path[5..].Split('|')[0], path[5..].Split('|')[1]);
            var data = new AnimSequenceConverter(pkgs).Convert(clipPath);
            sb.AppendLine($"{data.Name} frames={data.Frames} bones={data.Bones.Count} curves={data.Curves.Count} additive={data.Additive}");
            string Ends(float[]? a, int n) => a == null ? "none" : $"[{string.Join(" ", a.Take(n).Select(v => v.ToString("0.###")))}]..[{string.Join(" ", a.TakeLast(n).Select(v => v.ToString("0.###")))}] ({a.Length / n} keys)";
            foreach (var b in data.Bones.Where(b => b.Name.Contains(part, StringComparison.OrdinalIgnoreCase))) sb.AppendLine($"bone {b.Name} T={Ends(b.T, 3)} R={Ends(b.R, 4)} S={Ends(b.S, 3)}");
            foreach (var c in data.Curves.Where(c => !c.Name.StartsWith("CTRL", StringComparison.OrdinalIgnoreCase))) sb.AppendLine($"curve {c.Name} {Ends(c.Values, 1)} min={c.Values.DefaultIfEmpty().Min()} max={c.Values.DefaultIfEmpty().Max()}");
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("bp:"))
        {
            // bp:<package>: the blueprint's functions with their bytecode, as JSON.
            lib.Provider.ReadScriptData = true;
            foreach (var e in lib.Provider.LoadPackage(path[3..]).GetExports().Where(x => x.ExportType == "Function"))
                sb.AppendLine(Newtonsoft.Json.JsonConvert.SerializeObject(e, Newtonsoft.Json.Formatting.Indented));
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("stats:"))
        {
            // stats:<folder>: every blueprint's StatSwitch as (state compared, names set), plus its state defaults.
            lib.Provider.ReadScriptData = true;
            foreach (var f in pkgs.Provider.Files.Keys.Where(k => k.EndsWith(".uasset") && k.Contains(path[6..], StringComparison.OrdinalIgnoreCase)))
                try
                {
                    var exports = lib.Provider.LoadPackage(f[..^7]).GetExports().ToArray();
                    var fn = exports.FirstOrDefault(x => x.ExportType == "Function" && x.Name == "StatSwitch");
                    if (fn == null) continue;
                    var json = Newtonsoft.Json.Linq.JObject.FromObject(fn)["ScriptBytecode"]!;
                    var parts = new List<string>();
                    foreach (var token in json.SelectTokens("$..[?(@.Token == 'EX_IntConst' || @.Token == 'EX_NameConst' || @.Token == 'EX_SetArray' || @.Token == 'EX_LocalVirtualFunction')]"))
                        parts.Add(token["Token"]!.ToString() == "EX_SetArray" ? "set" : token["Token"]!.ToString() == "EX_LocalVirtualFunction" ? "call:" + token["VirtualFunctionName"] : token["Value"]!.ToString());
                    var cdo = exports.FirstOrDefault(x => x.Name.StartsWith("Default__"));
                    var defaults = cdo == null ? "" : string.Join(",", cdo.Properties.Where(p => p.Tag?.GenericValue is int or byte).Select(p => $"{p.Name.Text}={p.Tag!.GenericValue}"));
                    sb.AppendLine($"{f.Split('/').Last()}: {string.Join(" ", parts)}  | {defaults}");
                }
                catch (Exception ex) { sb.AppendLine($"!! {f}: {ex.Message}"); }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("meshstates:"))
        {
            // meshstates:<blueprint>|<component>|<mesh>: what the viewer would hide per state.
            var parts = path[11..].Split('|');
            var type = typeof(Packages).Assembly.GetType("Deducer.Media.BlueprintStates")!;
            var reader = Activator.CreateInstance(type, pkgs)!;
            try { sb.AppendLine(Newtonsoft.Json.JsonConvert.SerializeObject(type.GetMethod("Of")!.Invoke(reader, [parts[0], parts[1], parts[2]]))); }
            catch (Exception ex) { sb.AppendLine(ex.ToString()); }
            var rules = type.GetMethod("Read", BindingFlags.NonPublic | BindingFlags.Instance)!;
            try { var r = rules.Invoke(reader, [parts[0], 0]); sb.AppendLine("rules " + Newtonsoft.Json.JsonConvert.SerializeObject(r)); }
            catch (Exception ex) { sb.AppendLine(ex.ToString()); }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("count:"))
        {
            // count:<substring>: how many exports of each type the matching packages hold, with one package per type.
            var counts = new Dictionary<string, (int N, string Where)>();
            foreach (var f in pkgs.Provider.Files.Keys.Where(k => (k.EndsWith(".uasset") || k.EndsWith(".umap")) && k.Contains(path[6..], StringComparison.OrdinalIgnoreCase)))
                try { foreach (var e in pkgs.Load(f).GetExports()) counts[e.ExportType] = (counts.GetValueOrDefault(e.ExportType).N + 1, f); }
                catch (Exception ex) { sb.AppendLine($"!! {f}: {ex.Message}"); }
            foreach (var (k, v) in counts.OrderBy(x => x.Key)) sb.AppendLine($"{v.N,5} {k}  e.g. {v.Where}");
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("exptypes:"))
        {
            foreach (var f in pkgs.Provider.Files.Keys.Where(k => k.EndsWith(".uasset") && k.Contains(path[9..], StringComparison.OrdinalIgnoreCase)).Take(400))
            {
                var types = pkgs.Load(f[..^7]).GetExports().GroupBy(e => e.ExportType).Where(g => g.Key.Contains("Level", StringComparison.OrdinalIgnoreCase) || g.Key.Contains("Visib", StringComparison.OrdinalIgnoreCase) || g.Key.Contains("Event", StringComparison.OrdinalIgnoreCase));
                foreach (var g in types) sb.AppendLine($"{f.Split('/').Last()} {g.Key} x{g.Count()}");
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("actors:"))
        {
            foreach (var e in pkgs.Load(path[7..]).GetExports().Where(x => x.Outer?.Name == "PersistentLevel"))
            {
                var mesh = e.GetExports_Components().Select(c => c.GetOrDefault<CUE4Parse.UE4.Objects.UObject.FPackageIndex>("StaticMesh")?.Name).FirstOrDefault(n => n != null);
                sb.AppendLine($"{e.ExportType} {e.Name} {mesh}");
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("visstats:"))
        {
            foreach (var f in pkgs.Provider.Files.Keys.Where(k => k.EndsWith("SEQ.uasset") && k.Contains(path[9..], StringComparison.OrdinalIgnoreCase)))
            {
                var pk = pkgs.Load(f[..^7]);
                // binding name per track: find the possessable/spawnable whose Tracks reference the visibility track
                foreach (var sec in pk.GetExports().Where(e => e.ExportType == "MovieSceneVisibilitySection"))
                {
                    var curve = Get(sec, "BoolCurve");
                    var def = Get(curve, "DefaultValue")?.ToString();
                    var vals = Get(curve, "Values") as UScriptArray;
                    var keys = vals == null ? "" : string.Join("", vals.Properties.Select(v => v.GenericValue?.ToString() == "True" ? "1" : "0"));
                    sb.AppendLine($"{f.Split('/').Last()} {sec.Outer?.Name} def={def} has={Get(curve, "bHasDefaultValue")} keys={keys} fields={(curve is FStructFallback fb ? string.Join(",", fb.Properties.Select(x => x.Name.Text)) : curve?.GetType().Name)}");
                }
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("allexp:"))
        {
            foreach (var e in pkgs.Load(path[7..]).GetExports()) sb.AppendLine($"{e.ExportType} {e.Name} outer={e.Outer?.Name}");
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("nameref:"))
        {
            var parts = path[8..].Split('|'); // needle|path-filter
            var hits = new System.Collections.Concurrent.ConcurrentBag<string>();
            Parallel.ForEach(pkgs.Provider.Files.Values.Where(f => (f.Extension is "uasset" or "umap") && f.Path.Contains(parts[1], StringComparison.OrdinalIgnoreCase)), new ParallelOptions { MaxDegreeOfParallelism = 8 }, f =>
            {
                try
                {
                    var pk = pkgs.Provider.LoadPackage(f);
                    var names = pk.NameMap.Select(n => n.Name ?? "").Where(n => n.Contains(parts[0], StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (names.Length > 0) hits.Add($"{f.Path} :: {string.Join(", ", names.Take(6))}");
                }
                catch { }
            });
            File.WriteAllLines(outFile, hits.OrderBy(x => x));
            return;
        }
        if (path.StartsWith("rawref:"))
        {
            var parts = path[7..].Split('|'); // needle|exclude-regex
            var needleA = System.Text.Encoding.ASCII.GetBytes(parts[0]);
            var needleW = System.Text.Encoding.Unicode.GetBytes(parts[0]);
            var exclude = new System.Text.RegularExpressions.Regex(parts[1], System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var hits = new System.Collections.Concurrent.ConcurrentBag<string>();
            var files = pkgs.Provider.Files.Values.Where(f => !exclude.IsMatch(f.Path) && f.Extension is not ("ubulk" or "uptnl" or "wem" or "bnk" or "uexp")).ToArray();
            int n = 0;
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 8 }, f =>
            {
                Interlocked.Increment(ref n);
                try
                {
                    byte[] data = f.Read();
                    if (f.Extension is "uasset" or "umap") { var exp = f.Path[..^f.Extension.Length] + "uexp"; if (pkgs.Provider.Files.TryGetValue(exp, out var ue)) data = data.Concat(ue.Read()).ToArray(); }
                    var sp = data.AsSpan();
                    if (sp.IndexOf(needleA) >= 0 || sp.IndexOf(needleW) >= 0) hits.Add(f.Path);
                }
                catch { }
            });
            File.WriteAllLines(outFile, new[] { $"scanned {n}" }.Concat(hits.OrderBy(x => x)));
            return;
        }
        if (path.StartsWith("dxiljs:"))
        {
            // dxiljs:<folder>: translate every disassembled shader (*.ll) in it to JavaScript.
            foreach (var ll in Directory.GetFiles(path[7..], "*.ll").OrderBy(x => x))
                try { File.WriteAllText(Path.ChangeExtension(ll, ".mjs"), DxilToJs.Translate(File.ReadAllText(ll))); sb.AppendLine($"ok   {Path.GetFileName(ll)}"); }
                catch (Exception x) { sb.AppendLine($"FAIL {Path.GetFileName(ll)}: {x.Message}"); }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("shaderhash:"))
        {
            // shaderhash:<package>: where the package's bytes hold a shader map hash of any shipped shader library.
            var maps = new Dictionary<string, (string Archive, CUE4Parse.UE4.Shaders.FIoStoreShaderCodeArchive Io, int Index)>();
            var archives = 0;
            foreach (var sf in lib.Sorted.Where(f => f.Ext == "ushaderbytecode"))
            {
                using var reader = new CUE4Parse.UE4.Readers.FByteArchive(sf.Path, sf.Latest.Read(), lib.Provider.Versions);
                if (new CUE4Parse.UE4.Shaders.FShaderCodeArchive(reader).SerializedShaders is not CUE4Parse.UE4.Shaders.FIoStoreShaderCodeArchive io) continue;
                archives++;
                for (var i = 0; i < io.ShaderMapHashes.Length; i++) maps.TryAdd(Convert.ToHexString(io.ShaderMapHashes[i].Hash), (sf.Path, io, i));
            }
            var raw = pkgs.File(path[11..]).Read();
            sb.AppendLine($"archives={archives} maps={maps.Count} bytes={raw.Length}");
            for (var o = 0; o + 20 <= raw.Length; o++)
                if (maps.TryGetValue(Convert.ToHexString(raw, o, 20), out var hit))
                {
                    var entry = hit.Io.ShaderMapEntries[hit.Index];
                    var kinds = Enumerable.Range(0, (int)entry.NumShaders).Select(k => hit.Io.ShaderEntries[hit.Io.ShaderIndices[entry.ShaderIndicesOffset + k]].Frequency.ToString());
                    sb.AppendLine($"@{o} {Convert.ToHexString(raw, o, 20)} {hit.Archive} shaders={entry.NumShaders} {string.Join(",", kinds)}");
                }
            // the export each hit sits in
            if (pkgs.Load(path[11..]) is CUE4Parse.UE4.Assets.IoPackage iop)
            {
                var all = pkgs.Load(path[11..]).GetExports().ToArray();
                for (var i = 0; i < iop.ExportMap.Length; i++)
                    sb.AppendLine($"export {i} {iop.Summary.TotalHeaderSize + (long)iop.ExportMap[i].CookedSerialOffset} {iop.ExportMap[i].CookedSerialSize} {all[i].GetPathName()}");
            }
            // also write every shader of the SM6 hits beside the report
            var readers = lib.Provider.MountedVfs.OfType<CUE4Parse.UE4.IO.IoStoreReader>().ToArray();
            var n = 0;
            for (var o = 0; o + 20 <= raw.Length; o++)
                if (maps.TryGetValue(Convert.ToHexString(raw, o, 20), out var hit) && hit.Archive.Contains("SM6"))
                {
                    var entry = hit.Io.ShaderMapEntries[hit.Index];
                    var shader = hit.Io.ShaderEntries[hit.Io.ShaderIndices[entry.ShaderIndicesOffset]];
                    var group = hit.Io.ShaderGroupEntries[shader.ShaderGroupIndex];
                    var chunk = hit.Io.ShaderGroupIoHashes[shader.ShaderGroupIndex];
                    var bytes = readers.First(r => r.DoesChunkExist(chunk)).Read(chunk);
                    if (bytes.Length < group.UncompressedSize)
                    {
                        var full = new byte[group.UncompressedSize];
                        CUE4Parse.Compression.Compression.Decompress(bytes, 0, bytes.Length, full, 0, full.Length, CUE4Parse.Compression.CompressionMethod.Oodle);
                        bytes = full;
                    }
                    var at = bytes.AsSpan((int)shader.UncompressedOffsetInGroup).IndexOf("DXBC"u8) + (int)shader.UncompressedOffsetInGroup;
                    File.WriteAllBytes($"{outFile}.{n++}.dxil", bytes.AsSpan(at, BitConverter.ToInt32(bytes, at + 24)).ToArray());
                }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("raw:"))
        {
            File.WriteAllBytes(outFile, pkgs.File(path[4..]).Read());
            var bulk = path[4..].Replace(".uasset", ".ubulk");
            try { File.WriteAllBytes(outFile + ".ubulk", pkgs.File(bulk).Read()); } catch { }
            return;
        }
        if (path.StartsWith("find:"))
        {
            File.WriteAllLines(outFile, pkgs.Provider.Files.Keys.Where(k => k.Contains(path[5..], StringComparison.OrdinalIgnoreCase)).Take(200));
            return;
        }
        if (path.StartsWith("seqenv:"))
        {
            var media = new MediaService(lib.Provider, outFile + ".cache", settings.GameDir!);
            var env = media.ResolveSequenceEnvironment(path[7..]);
            File.WriteAllText(outFile, System.Text.Json.JsonSerializer.Serialize(new { env.PrimaryMapName, env.CandidateMaps, env.CameraFocus, env.Provenance, env.SelectedCells }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return;
        }
        if (path.StartsWith("liplace:"))
        {
            var maps = pkgs.Provider.Files.Keys.Where(k => k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var p in SequenceLevelInstance.Find(pkgs, path[8..], maps))
                sb.AppendLine($"pos={string.Join(",", p.Position)} quat={string.Join(",", p.Quaternion)}");
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("grepraw:"))
        {
            // grepraw:<path substr>|<needle>: maps whose serialized bytes (name map included) contain the text.
            var args = path[8..].Split('|');
            var needle = System.Text.Encoding.ASCII.GetBytes(args[1]);
            var hits = new System.Collections.Concurrent.ConcurrentBag<string>();
            var files = pkgs.Provider.Files.Keys.Where(k => k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) && k.Contains(args[0], StringComparison.OrdinalIgnoreCase)).ToArray();
            Parallel.ForEach(files, k => { try { if (pkgs.File(k).Read().AsSpan().IndexOf(needle) >= 0) hits.Add(k); } catch { } });
            File.WriteAllLines(outFile, hits.Order().Prepend($"scanned={files.Length} hits={hits.Count}"));
            return;
        }
        if (path.StartsWith("findany:"))
        {
            var needles = path[8..].Split('|');
            foreach (var k in lib.Files.Keys.Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && needles.Any(n => Path.GetFileName(k).Contains(n, StringComparison.OrdinalIgnoreCase))).Order())
                sb.AppendLine(k);
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("names:"))
        {
            foreach (var m in path[6..].Split('|'))
            {
                sb.AppendLine($"##### {m}");
                foreach (var e in pkgs.Load(m).GetExports()) sb.AppendLine($"{e.ExportType}	{e.Name}");
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("dumpexp:"))
        {
            var parts = path[8..].Split('|');
            foreach (var e in pkgs.Load(parts[0]).GetExports().Where(x => x.ExportType == parts[1]))
            {
                sb.AppendLine($"=== {e.Name}");
                foreach (var prop in e.Properties) Write(sb, prop.Name.Text, prop.Tag?.GenericValue, 1, 0);
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("mesh:"))
        {
            var md = new StaticMeshConverter(pkgs, new MaterialReader(pkgs)).Convert(path[5..]);
            var lod = md.Lods[0];
            sb.AppendLine($"verts={lod.VertexCount} uvs={lod.Uvs.Length} color={(lod.Color != null)} sections={string.Join(",", lod.Sections.Select(x => $"{x.Material}:{x.Count}"))} mats={string.Join(",", md.Materials.Select(m => m.Name))}");
            for (var c = 0; c < lod.Uvs.Length; c++)
            {
                var u = lod.Uvs[c];
                var us = Enumerable.Range(0, u.Length / 2).Select(i => u[2 * i]).ToArray();
                var vs = Enumerable.Range(0, u.Length / 2).Select(i => u[2 * i + 1]).ToArray();
                sb.AppendLine($"  uv{c} u[{us.Min():0.###},{us.Max():0.###}] v[{vs.Min():0.###},{vs.Max():0.###}] distinct floor(u)={string.Join(",", us.Select(x => (int)Math.Floor(x)).Distinct().OrderBy(x => x).Take(30))} distinct u={us.Distinct().Count()} sample={string.Join(" ", us.Take(8).Select(x => x.ToString("0.###")))}");
            }
            if (lod.Color != null)
                for (var ch = 0; ch < 4; ch++)
                    sb.AppendLine($"  color[{ch}] distinct={string.Join(",", Enumerable.Range(0, lod.VertexCount).Select(i => lod.Color[4 * i + ch]).Distinct().OrderBy(x => x).Take(40))}");
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("lodcensus:"))
        {
            var conv = new StaticMeshConverter(pkgs, new MaterialReader(pkgs));
            int meshes = 0, failed = 0, withSizes = 0, stripped = 0, multi = 0;
            var minLods = new SortedDictionary<int, int>();
            var noSizes = new List<string>();
            foreach (var f in pkgs.Provider.Files.Keys.Where(k => k.EndsWith(".uasset") && k.Contains(path[10..], StringComparison.OrdinalIgnoreCase) && k.Split('/').Last().StartsWith("SM_")).Take(4000))
            {
                MeshData md;
                try { md = conv.Convert(f); } catch { failed++; continue; }
                meshes++;
                if (md.Lods.Count > 1) multi++;
                if (md.ScreenSize != null) withSizes++; else if (md.Lods.Count > 1 && noSizes.Count < 15) noSizes.Add(f.Split('/').Last());
                if (md.Lods[0].Source > 0) stripped++;
                minLods[md.MinLod] = minLods.GetValueOrDefault(md.MinLod) + 1;
                if (f.Contains("BanquetHall_B_Floor_Stone_01")) sb.AppendLine($"floor: minLod={md.MinLod} sources={string.Join(",", md.Lods.Select(l => l.Source))} sizes={string.Join(",", md.ScreenSize ?? [])}");
            }
            sb.Insert(0, $"meshes={meshes} failed={failed} multiLod={multi} screenSizeRead={withSizes} lod0Stripped={stripped} minLod={string.Join(" ", minLods.Select(m => $"{m.Key}:{m.Value}"))}\nmulti-LOD without sizes: {string.Join(", ", noSizes)}\n");
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("post:"))
        {
            // post:<substr,substr>: every camera, post-process volume, fog and property track in the matching packages.
            var wanted = path[5..].Split(',');
            var files = pkgs.Provider.Files.Keys.Where(k => (k.EndsWith(".umap") || k.EndsWith(".uasset")) && wanted.Any(w => k.Contains(w, StringComparison.OrdinalIgnoreCase))).ToArray();
            sb.AppendLine($"files={files.Length}");
            var failed = 0;
            foreach (var f in files)
            {
                try
                {
                    foreach (var e in pkgs.Load(f[..f.LastIndexOf('.')] + f[f.LastIndexOf('.')..]).GetExports())
                    {
                        var t = e.ExportType;
                        if (t is "PostProcessVolume" or "CineCameraComponent" or "CameraComponent" or "ExponentialHeightFogComponent" or "DirectionalLightComponent" or "PostProcessComponent")
                        {
                            sb.AppendLine($"=== {f} :: {t} {e.Name}");
                            foreach (var prop in e.Properties) Write(sb, prop.Name.Text, prop.Tag?.GenericValue, 1, 0);
                        }
                        else if (t is "MovieSceneFloatTrack" or "MovieSceneDoubleTrack" or "MovieSceneColorTrack")
                        {
                            var binding = e.Properties.FirstOrDefault(p => p.Name.Text == "PropertyBinding")?.Tag?.GenericValue;
                            var s = new StringBuilder(); Write(s, "b", binding, 0, 0);
                            sb.AppendLine($"track {f} :: {s.ToString().ReplaceLineEndings(" ")}");
                        }
                    }
                }
                catch (Exception ex) { failed++; sb.AppendLine($"!! {f}: {ex.Message}"); }
            }
            sb.AppendLine($"failed={failed}");
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("exportjson:"))
        {
            // exportjson:<package>|<export type>: the JSON CUE4Parse writes for those exports.
            var (pkgPath, type) = (path[11..].Split('|')[0], path[11..].Split('|')[1]);
            foreach (var e in pkgs.Load(pkgPath).GetExports().Where(x => x.ExportType == type).Take(type.StartsWith("Niagara") ? int.MaxValue : 8))
                sb.AppendLine(Newtonsoft.Json.JsonConvert.SerializeObject(e, Newtonsoft.Json.Formatting.Indented));
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("reflect:"))
        {
            // reflect:<BuiltData package>: its baked reflection captures.
            var reg = pkgs.Load(path[8..]).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.BuildData.UMapBuildDataRegistry>().FirstOrDefault();
            sb.AppendLine($"registry={reg != null} captures={reg?.ReflectionCaptureBuildData?.Count}");
            foreach (var (id, d) in reg?.ReflectionCaptureBuildData ?? [])
                sb.AppendLine($"{id} size={d.CubemapSize} avg={d.AverageBrightness} bright={d.Brightness} hdr={d.FullHDRCapturedData?.Length} encoded={d.EncodedCaptureData?.Name}");
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("cube:"))
        {
            // cube:<TextureCube package>: what the decoder returns for it.
            var cube = pkgs.Load(path[5..]).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.Texture.UTextureCube>().First();
            var mip = cube.PlatformData.Mips[0];
            AssetRipper.TextureDecoder.Bc.Bc6h.Decompress<AssetRipper.TextureDecoder.Rgb.Formats.ColorRGBA<Half>, Half>(mip.BulkData!.Data!, mip.SizeX, mip.SizeY * 6, false, out var half);
            sb.AppendLine($"{cube.Format} {mip.SizeX}x{mip.SizeY} in={mip.BulkData.Data!.Length} out={half.Length}");
            File.WriteAllText(outFile, sb.ToString());
            for (var face = 0; face < 6; face++)
            {
                double sum = 0, max = 0;
                var n = mip.SizeX * mip.SizeY;
                for (var i = 0; i < n; i++)
                    for (var c = 0; c < 3; c++)
                    {
                        var v = (double)BitConverter.ToHalf(half, (face * n + i) * 8 + c * 2);
                        sum += v; max = Math.Max(max, v);
                    }
                sb.AppendLine($"face {face} mean={sum / n / 3:0.###} max={max:0.##}");
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("whitescan:"))
        {
            // whitescan:<name prefix>: every material instance, reporting the ones that would draw white.
            var files = pkgs.Provider.Files.Values.Where(f => f.Extension == "uasset" && f.Name.StartsWith(path[10..], StringComparison.OrdinalIgnoreCase)).ToArray();
            var lines = new System.Collections.Concurrent.ConcurrentBag<string>();
            int read = 0, failed = 0;
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 6 }, f =>
            {
                try
                {
                    var mi = pkgs.Load(f.PathWithoutExtension).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface>().FirstOrDefault();
                    if (mi == null) return;
                    var m = new MaterialReader(pkgs).Read(mi);
                    Interlocked.Increment(ref read);
                    var named = new[] { "Burn", "Fire", "Flame", "Paraffin" }.Any(n => f.NameWithoutExtension.Contains(n, StringComparison.OrdinalIgnoreCase));
                    if (named && m.Blend is not ("additive" or "translucent")) lines.Add($"FIRENAME	{m.ShaderProfile}	{f.Path}");
                    if (m.BaseColor == null && m.Color.Take(3).All(c => c > 0.9f) && m.Blend is "opaque" or "masked") lines.Add($"NOBASE	{m.ShaderProfile}	{f.Path}	{m.ParentPath?.Split('.').Last()}");
                }
                catch { Interlocked.Increment(ref failed); }
            });
            File.WriteAllLines(outFile, new[] { $"files={files.Length} read={read} failed={failed}" }.Concat(lines.OrderBy(l => l)));
            return;
        }
        if (path.StartsWith("gc:"))
        {
            // gc:<GeometryCache package>: its tracks, samples and the first bytes of the coded data.
            var pkg = pkgs.Load(path[3..]);
            foreach (var e in pkg.GetExports())
            {
                sb.AppendLine($"{e.ExportType} {e.Name}");
                if (e.ExportType.Contains("Codec")) foreach (var prop in e.Properties) sb.AppendLine($"   {prop.Name.Text} = {prop.Tag?.GenericValue}");
                if (e is not CUE4Parse.UE4.Assets.Exports.GeometryCache.UGeometryCacheTrackStreamable t) continue;
                sb.AppendLine($"   materials={t.NumMaterials} samples={t.Samples?.Length} chunks={t.Chunks?.Length} matrices={t.MatrixSamples?.Length}");
                foreach (var m in (t.Samples ?? []).Take(4)) sb.AppendLine($"   sample t={m.SampleTime} v={m.NumVertices} i={m.NumIndices}");
                foreach (var c in (t.Chunks ?? []).Take(3))
                {
                    var data = c.BulkData?.Data;
                    sb.AppendLine($"   chunk {c.FirstFrame}-{c.LastFrame} size={c.DataSize} got={data?.Length} head={(data == null ? "" : Convert.ToHexString(data, 0, Math.Min(96, data.Length)))}");
                }
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("gcdec:"))
        {
            // gcdec:<GeometryCache package>: decode every frame and check it against the bounds in its header.
            var t = pkgs.Load(path[6..]).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.GeometryCache.UGeometryCacheTrackStreamable>().First();
            double worst = 0; int bad = 0, n = 0; var watch = System.Diagnostics.Stopwatch.StartNew();
            foreach (var c in t.Chunks)
            {
                var data = c.BulkData.Data!;
                var f = GeometryCacheDecoder.Decode(data);
                var batches = BitConverter.ToInt32(data, 16);
                var at = 20 + batches * 12;
                for (var axis = 0; axis < 3; axis++)
                {
                    var values = Enumerable.Range(0, f.Positions.Length / 3).Select(i => f.Positions[i * 3 + axis]).ToArray();
                    worst = Math.Max(worst, Math.Max(Math.Abs(values.Min() - BitConverter.ToSingle(data, at + axis * 4)), Math.Abs(values.Max() - BitConverter.ToSingle(data, at + 12 + axis * 4))));
                }
                if (f.Indices.Any(i => i >= f.Positions.Length / 3)) bad++;
                if (n++ == 0)
                {
                    sb.AppendLine($"verts={f.Positions.Length / 3} tris={f.Indices.Length / 3} normals={f.Normals != null} uvs={f.Uvs != null}");
                    // Which byte mapping of the packed normal agrees with the triangles' own normals.
                    double a = 0, b = 0;
                    for (var tri = 0; tri < f.Indices.Length; tri += 3)
                    {
                        System.Numerics.Vector3 P(uint i) => new(f.Positions[i * 3], f.Positions[i * 3 + 1], f.Positions[i * 3 + 2]);
                        var face = System.Numerics.Vector3.Cross(P(f.Indices[tri + 1]) - P(f.Indices[tri]), P(f.Indices[tri + 2]) - P(f.Indices[tri]));
                        if (face.LengthSquared() < 1e-12 || f.Normals == null) continue;
                        face = System.Numerics.Vector3.Normalize(face);
                        var i0 = f.Indices[tri] * 4;
                        var unsigned = new System.Numerics.Vector3(f.Normals[i0] / 127.5f - 1, f.Normals[i0 + 1] / 127.5f - 1, f.Normals[i0 + 2] / 127.5f - 1);
                        var signed = new System.Numerics.Vector3((sbyte)f.Normals[i0] / 127f, (sbyte)f.Normals[i0 + 1] / 127f, (sbyte)f.Normals[i0 + 2] / 127f);
                        a += System.Numerics.Vector3.Dot(face, unsigned); b += System.Numerics.Vector3.Dot(face, signed);
                    }
                    var count = f.Indices.Length / 3;
                    sb.AppendLine($"normal agreement unsigned={a / count:0.00} signed={b / count:0.00}");
                }
            }
            var m = t.MatrixSamples?.FirstOrDefault();
            sb.AppendLine($"frames={n} badIndexFrames={bad} worstBoundsError={worst:0.###}cm ms={watch.ElapsedMilliseconds} matrix={Newtonsoft.Json.JsonConvert.SerializeObject(t.MatrixSamples)}");
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("types:"))
        {
            // types:<name part>: CUE4Parse types whose name contains it, with their public members.
            foreach (var t in typeof(CUE4Parse.UE4.Assets.IoPackage).Assembly.GetTypes().Where(t => t.FullName!.Contains(path[6..], StringComparison.OrdinalIgnoreCase)))
            {
                sb.AppendLine(t.FullName + " : " + t.BaseType?.Name);
                foreach (var m in t.GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly).Take(40))
                    sb.AppendLine("   " + m.MemberType + " " + m);
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("levelactors:"))
        {
            // levelactors:<path part>: every .umap under it, with each PersistentLevel actor's class and asset refs.
            foreach (var f in pkgs.Provider.Files.Keys.Where(k => k.EndsWith(".umap") && k.Contains(path[12..], StringComparison.OrdinalIgnoreCase)).OrderBy(k => k))
            {
                sb.AppendLine("== " + f);
                try
                {
                    foreach (var e in pkgs.Load(f[..^5]).GetExports().Where(x => x.Outer?.Name == "PersistentLevel"))
                    {
                        var refs = e.GetExports_Components().SelectMany(c => c.Properties).Select(p => p.Tag?.GenericValue).OfType<FPackageIndex>().Where(i => !i.IsNull).Select(i => i.Name).Distinct().Take(4);
                        sb.AppendLine($"  {e.ExportType} {e.Name} {string.Join(",", refs)}");
                    }
                }
                catch (Exception ex) { sb.AppendLine("  error " + ex.Message); }
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("meshesin:"))
        {
            // meshesin:<map name part>|<mesh name part>: which levels place that mesh.
            var (mapPart, meshPart) = (path[9..].Split('|')[0], path[9..].Split('|')[1]);
            foreach (var f in pkgs.Provider.Files.Keys.Where(k => k.EndsWith(".umap") && k.Contains(mapPart, StringComparison.OrdinalIgnoreCase)))
            {
                var counts = new Dictionary<string, int>();
                try
                {
                    foreach (var e in pkgs.Load(f[..^5]).GetExports())
                    {
                        var m = e.GetOrDefault<FPackageIndex>("StaticMesh")?.Name;
                        if (m != null && m.Contains(meshPart, StringComparison.OrdinalIgnoreCase)) counts[m] = counts.GetValueOrDefault(m) + 1;
                    }
                }
                catch (Exception ex) { sb.AppendLine($"{f} error {ex.Message}"); continue; }
                foreach (var c in counts) sb.AppendLine($"{f.Split('/').Last()} {c.Key} x{c.Value}");
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("texarr:"))
        {
            // Per TexArray material section: the vertex-alpha bytes used vs the base array's slice count.
            var conv = new StaticMeshConverter(pkgs, new MaterialReader(pkgs));
            var slices = new Dictionary<string, int>();
            int Slices(string p) { if (!slices.TryGetValue(p, out var n)) { try { var a = pkgs.Load(p[..^7]).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.Texture.UTexture2DArray>().FirstOrDefault(); n = a == null ? -1 : TextureArrayConverter.Inspect(a)?.SliceCount ?? -1; } catch { n = -2; } slices[p] = n; } return n; }
            int zero = 0, atCount = 0, over = 0, sections = 0, meshes = 0;
            var hist = new SortedDictionary<int, int>();
            foreach (var f in pkgs.Provider.Files.Keys.Where(k => k.EndsWith(".uasset") && k.Contains(path[7..], StringComparison.OrdinalIgnoreCase) && k.Split('/').Last().StartsWith("SM_")).Take(3000))
            {
                MeshData md;
                try { md = conv.Convert(f); } catch { continue; }
                meshes++;
                var lod = md.Lods[0];
                if (lod.Color == null) continue;
                foreach (var sec in lod.Sections)
                {
                    var mat = md.Materials[sec.Material];
                    if (mat.BaseColor == null || !mat.BaseColor.Contains("TexArray")) continue;
                    var n = Slices(mat.BaseColor);
                    if (n <= 0) continue;
                    var used = new HashSet<int>();
                    for (var k = sec.First; k < sec.First + sec.Count; k++) used.Add(lod.Color[lod.Index[k] * 4 + 3]);
                    sections++;
                    foreach (var u in used) { hist[u - n] = hist.GetValueOrDefault(u - n) + 1; if (u == 0) zero++; if (u == n) atCount++; if (u > n) over++; }
                    if (used.Contains(0) || used.Any(u => u >= n)) sb.AppendLine($"{f.Split('/').Last()} {mat.Name} slices={n} alphas={string.Join(",", used.OrderBy(x => x))}");
                }
            }
            sb.Insert(0, $"meshes={meshes} sections={sections} alpha==0:{zero} alpha==slices:{atCount} alpha>slices:{over}\nalpha-minus-slices histogram: {string.Join(" ", hist.Select(h => $"{h.Key}:{h.Value}"))}\n");
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("arr:"))
        {
            var a = pkgs.Load(path[4..]).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.Texture.UTexture2DArray>().First();
            var info = TextureArrayConverter.Inspect(a);
            File.WriteAllText(outFile, System.Text.Json.JsonSerializer.Serialize(info));
            for (var i = 0; i < (info?.SliceCount ?? 0); i++) File.WriteAllBytes($"{outFile}.{i}.png", TextureArrayConverter.ToPng(a, i, 256)!);
            return;
        }
        if (path.StartsWith("tex:"))
        {
            var t = pkgs.Load(path[4..]).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.Texture.UTexture>().First();
            File.WriteAllText(outFile, $"{t.Name} format={t.Format} srgb={t.SRGB} compression={t.CompressionSettings}");
            File.WriteAllBytes(outFile + ".png", TextureConverter.ToPng(t));
            return;
        }
        if (path.StartsWith("mat:"))
        {
            foreach (var name in path[4..].Split(','))
            {
                var file = pkgs.Provider.Files.Values.FirstOrDefault(f => f.Extension == "uasset" && f.NameWithoutExtension.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (file == null) { sb.AppendLine($"=== {name}: not found"); continue; }
                var mi = pkgs.Load(file.PathWithoutExtension).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface>().First();
                var p = MaterialReader.Collect(mi);
                sb.AppendLine($"=== {file.Path} blend={p.Blend} twoSided={p.TwoSided} clip={p.Clip} shading={p.ShadingModel} parents={string.Join(" > ", p.ParentNames)}");
                for (var i = 0; i < p.Textures.Count; i++) sb.AppendLine($"  tex{(i < p.InstanceTextures ? "*" : " ")} {p.Textures[i].Name} = {p.Textures[i].Path}");
                foreach (var (k, v) in p.Scalars) sb.AppendLine($"  scalar {k} = {v}");
                foreach (var (k, v) in p.Vectors) sb.AppendLine($"  vector {k} = {v}");
                sb.AppendLine("  pbr " + System.Text.Json.JsonSerializer.Serialize(new MaterialReader(pkgs).Read(mi)));
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("seqrefs:"))
        {
            var pk = pkgs.Load(path[8..]);
            foreach (var e in pk.GetExports().Where(x => x.ExportType == "LevelSequence"))
                if (Get(e, "BindingReferences") is FStructFallback br && Get(br, "SortedReferences") is UScriptArray refs)
                    foreach (var r in refs.Properties.Select(x => Unwrap(x.GenericValue)))
                    {
                        var id = Get(r, "ID")?.ToString();
                        var frags = Get(Get(r, "Locator"), "Fragments") as UScriptArray;
                        foreach (var f in frags?.Properties ?? [])
                        {
                            var fs = Get(Unwrap(f.GenericValue), "FragmentStruct");
                            var loc = Get(fs, "Path") ?? Get(fs, "RuntimePath");
                            sb.AppendLine($"{id} {Get(loc, "AssetPathName")} : {Get(loc, "SubPathString")}");
                        }
                    }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        if (path.StartsWith("vmjson:"))
        {
            var reader = new NiagaraVfxReader(pkgs, new MaterialReader(pkgs));
            var prog = reader.ReadVmProgram(path[7..]);
            File.WriteAllText(outFile, System.Text.Json.JsonSerializer.Serialize(prog, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
            return;
        }
        if (path.StartsWith("disasm:"))
        {
            var pkg0 = pkgs.Load(path[7..]);
            foreach (var e in pkg0.GetExports().Where(x => x.ExportType == "NiagaraScript"))
            {
                var vm = VmOf(e);
                if (vm == null) continue;
                var list = new List<NiagaraVm.Instr>();
                string err = "ok";
                try { NiagaraVm.Decode(vm.Value.Code, vm.Value.Ext, list); } catch (Exception ex) { err = ex.Message; }
                sb.AppendLine($"=== {e.Name} ({e.Outer?.Name}) len={vm.Value.Code.Length} temps={vm.Value.Temps} ext=[{string.Join(",", vm.Value.Ext)}] -> {err}");
                foreach (var i in list) sb.AppendLine(NiagaraVm.Format(i) + "   | " + Convert.ToHexString(vm.Value.Code, i.At, Math.Min(12, vm.Value.Code.Length - i.At)));
            }
            File.WriteAllText(outFile, sb.ToString());
            return;
        }
        foreach (var p in path.Split(','))
        {
            var pkg = pkgs.Load(p);
            sb.AppendLine($"##### {p}");
            foreach (var e in pkg.GetExports())
            {
                if (e.ExportType != "NiagaraScript") continue;
                sb.AppendLine($"=== Script {e.Name} (outer {e.Outer?.Name})");
                foreach (var prop in e.Properties) Write(sb, prop.Name.Text, prop.Tag?.GenericValue, 1, 0);
            }
        }
        File.WriteAllText(outFile, sb.ToString());
    }

    internal static (byte[] Code, int Temps, int[] Ext)? VmOf(UObject script)
    {
        var vm = Get(script, "CachedScriptVM") as FStructFallback;
        if (vm == null || Get(Get(vm, "ByteCode"), "Data") is not UScriptArray data || data.Properties.Count == 0) return null;
        var code = data.Properties.Select(x => (byte)x.GenericValue!).ToArray();
        var temps = Get(vm, "NumTempRegisters") is int t ? t : 0;
        var ext = new List<int>();
        if (Get(vm, "CalledVMExternalFunctions") is UScriptArray fns)
            foreach (var f in fns.Properties)
            {
                var fs = Unwrap(f.GenericValue);
                var ins = Get(fs, "InputParamLocations") is UScriptArray a ? a.Properties.Count : 0;
                var outs = Get(fs, "NumOutputs") is int n ? n : 0;
                ext.Add(ins + outs);
            }
        return (code, temps, ext.ToArray());
    }

    private static FStructFallback? Unwrap(object? v) => v switch { FScriptStruct ss => ss.StructType as FStructFallback, FStructFallback f => f, _ => null };

    private static object? Get(object? o, string name)
    {
        var props = o switch { UObject u => u.Properties, FStructFallback f => f.Properties, FScriptStruct ss => (ss.StructType as FStructFallback)?.Properties, _ => null };
        var v = props?.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue;
        return v is FScriptStruct s2 ? s2.StructType : v;
    }

    private static IEnumerable<int> ConstOffsets(NiagaraVm.Instr i)
    {
        var info = NiagaraVm.Ops[i.Op];
        switch (info.Shape)
        {
            case NiagaraVm.Shape.Math:
                for (var k = 0; k < info.Inputs; k++) if ((i.Consts & (1 << k)) != 0) yield return i.Args[k];
                break;
            case NiagaraVm.Shape.Output: if ((i.Consts & 1) != 0) yield return i.Args[2]; break;
            case NiagaraVm.Shape.AcquireIndex: if ((i.Consts & 1) != 0) yield return i.Args[1]; break;
        }
    }

    private static void Layout(Packages pkgs, string outFile)
    {
        var files = pkgs.Provider.Files.Values.Where(f => f.Extension == "uasset" && f.Name.StartsWith("NS_", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        var hist = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var minHist = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        Parallel.ForEach(files, f =>
        {
            IPackage pkg;
            try { pkg = pkgs.Provider.LoadPackage(f); } catch { return; }
            foreach (var e in pkg.GetExports())
            {
                if (e.ExportType != "NiagaraScript") continue;
                try
                {
                    var vm = VmOf(e);
                    if (vm == null) continue;
                    var list = NiagaraVm.Decode(vm.Value.Code, vm.Value.Ext);
                    var offs = list.SelectMany(ConstOffsets).ToArray();
                    if (offs.Length == 0) continue;
                    var usage = Get(e, "Usage")?.ToString()?.Split("::").Last() ?? "?";
                    var store = Get(e, "ScriptExecutionParamStore");
                    var psize = Get(store, "ParameterSize") is int ps ? ps : -1;
                    var pdata = Get(store, "ParameterData") is UScriptArray pd ? pd.Properties.Count : 0;
                    var lit = Get(Get(e, "CachedScriptVM"), "ScriptLiterals") is UScriptArray la ? la.Properties.Count : 0;
                    var a = offs.Max() + 4 - pdata - lit;
                    hist.AddOrUpdate($"{usage} psize==pdata:{psize == pdata} A={a}", 1, (_, c) => c + 1);
                    minHist.AddOrUpdate($"{usage} minConst={offs.Min()}", 1, (_, c) => c + 1);
                }
                catch { }
            }
        });
        var sb = new StringBuilder();
        foreach (var (k, v) in hist.OrderBy(kv => kv.Key.Split(' ')[0]).ThenByDescending(kv => kv.Value).Take(80)) sb.AppendLine($"{v,7} {k}");
        sb.AppendLine("--- min const");
        foreach (var (k, v) in minHist.OrderBy(kv => kv.Key.Split(' ')[0]).ThenByDescending(kv => kv.Value).Take(40)) sb.AppendLine($"{v,7} {k}");
        File.WriteAllText(outFile, sb.ToString());
    }

    private static void Census(Packages pkgs, string outFile)
    {
        var files = pkgs.Provider.Files.Values.Where(f => f.Extension == "uasset" && f.Name.StartsWith("NS_", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        var hist = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var scriptsUsing = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var fails = new System.Collections.Concurrent.ConcurrentBag<string>();
        var extUse = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        int ok = 0, bad = 0, systems = 0, regBad = 0;
        Parallel.ForEach(files, f =>
        {
            IPackage pkg;
            try { pkg = pkgs.Provider.LoadPackage(f); } catch { return; }
            Interlocked.Increment(ref systems);
            foreach (var e in pkg.GetExports())
            {
                if (e.ExportType != "NiagaraScript") continue;
                (byte[] Code, int Temps, int[] Ext)? vm;
                try { vm = VmOf(e); } catch { continue; }
                if (vm == null) continue;
                try
                {
                    var list = NiagaraVm.Decode(vm.Value.Code, vm.Value.Ext);
                    Interlocked.Increment(ref ok);
                    foreach (var name in list.Select(i => i.Name).Distinct()) scriptsUsing.AddOrUpdate(name, 1, (_, c) => c + 1);
                    foreach (var i in list) hist.AddOrUpdate(i.Name, 1, (_, c) => c + 1);
                    if (list.Any(i => i.Name.StartsWith("inputdata") && i.Args[2] >= vm.Value.Temps)) Interlocked.Increment(ref regBad);
                    var vmS = Get(e, "CachedScriptVM");
                    var diType = new Dictionary<string, string>();
                    if (Get(vmS, "DataInterfaceInfo") is UScriptArray dis)
                        foreach (var d in dis.Properties)
                        {
                            var ds = Unwrap(d.GenericValue);
                            var cls = Get(Get(ds, "Type"), "ClassStructOrEnum")?.ToString() ?? "?";
                            diType[Get(ds, "Name")?.ToString() ?? ""] = cls.Split('.').Last().TrimEnd((char)39);
                        }
                    if (Get(vmS, "CalledVMExternalFunctions") is UScriptArray fns2)
                        foreach (var fn in fns2.Properties.Select(x => Unwrap(x.GenericValue)).Select(fs => $"{diType.GetValueOrDefault(Get(fs, "OwnerName")?.ToString() ?? "", "?")}::{Get(fs, "Name")}").Distinct())
                            extUse.AddOrUpdate(fn, 1, (_, c) => c + 1);
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref bad);
                    if (fails.Count < 40) fails.Add($"{f.Path} :: {e.Name} :: {ex.Message} :: ext=[{string.Join(",", vm.Value.Ext)}] len={vm.Value.Code.Length}");
                }
            }
        });
        var sb = new StringBuilder();
        sb.AppendLine($"systems={systems} scriptsOk={ok} scriptsBad={bad} inputRegOutOfRange={regBad}");
        foreach (var x in fails) sb.AppendLine("FAIL " + x);
        foreach (var (k, v) in extUse.OrderByDescending(kv => kv.Value)) sb.AppendLine($"EXT {v,6} {k}");
        foreach (var (k, v) in hist.OrderByDescending(kv => kv.Value)) sb.AppendLine($"{k,-22} ops={v,9} scripts={scriptsUsing.GetValueOrDefault(k)}");
        File.WriteAllText(outFile, sb.ToString());
    }

    private static void Write(StringBuilder sb, string name, object? v, int indent, int depth)
    {
        var pad = new string(' ', indent * 2);
        if (depth > 9) { sb.AppendLine($"{pad}{name}: …"); return; }
        switch (v)
        {
            case null: sb.AppendLine($"{pad}{name}: null"); return;
            case FScriptStruct ss: Write(sb, name, ss.StructType, indent, depth); return;
            case FStructFallback fb:
                sb.AppendLine($"{pad}{name}: struct");
                foreach (var p in fb.Properties) Write(sb, p.Name.Text, p.Tag?.GenericValue, indent + 1, depth + 1);
                return;
            case UScriptArray arr:
                if (arr.Properties.Count > 0 && arr.Properties[0].GenericValue is byte)
                {
                    sb.AppendLine($"{pad}{name}: bytes[{arr.Properties.Count}] = {string.Join(" ", arr.Properties.Select(x => ((byte)x.GenericValue!).ToString("x2")))}");
                    return;
                }
                sb.AppendLine($"{pad}{name}: array[{arr.Properties.Count}]");
                for (var i = 0; i < arr.Properties.Count; i++) Write(sb, $"[{i}]", arr.Properties[i].GenericValue, indent + 1, depth + 1);
                return;
            case string or FName or FPackageIndex or FSoftObjectPath or Enum or decimal:
            case ValueType when v.GetType().IsPrimitive || v.GetType().Namespace == "System":
                sb.AppendLine($"{pad}{name}: {v}");
                return;
        }
        var t = v.GetType();
        sb.AppendLine($"{pad}{name}: ({t.Name})");
        foreach (var m in t.GetFields(BindingFlags.Public | BindingFlags.Instance).Cast<MemberInfo>()
                     .Concat(t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(pp => pp.GetIndexParameters().Length == 0)))
        {
            object? mv;
            try { mv = m is FieldInfo f ? f.GetValue(v) : ((PropertyInfo)m).GetValue(v); } catch { continue; }
            if (mv is IEnumerable en && mv is not string)
            {
                var items = en.Cast<object?>().Take(64).ToList();
                if (items.Count > 0 && items[0] is byte) { sb.AppendLine($"{pad}  {m.Name}: bytes[{items.Count}] = {string.Join(" ", items.Select(x => ((byte)x!).ToString("x2")))}"); continue; }
                sb.AppendLine($"{pad}  {m.Name}: list[{items.Count}]");
                for (var i = 0; i < items.Count; i++) Write(sb, $"[{i}]", items[i], indent + 2, depth + 1);
            }
            else Write(sb, m.Name, mv, indent + 1, depth + 1);
        }
    }
}

static class ProbeExportExt
{
    public static IEnumerable<CUE4Parse.UE4.Assets.Exports.UObject> GetExports_Components(this CUE4Parse.UE4.Assets.Exports.UObject actor) =>
        actor.Owner!.GetExports().Where(x => x.Outer?.Name == actor.Name);
}
