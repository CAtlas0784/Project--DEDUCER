using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using Deducer.Core.Archives;
using Deducer.Core.Tables;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Deducer.Core.Audio;

/// <param name="Name">The sound designer's file name when the game keeps it, otherwise the packed file's name.</param>
public sealed record AudioMedia(string Path, string Name, bool Readable, string? Status = null, string? Container = null, string? Reason = null);

/// <param name="Duration">Seconds as Wwise reports it; 0 when unknown.</param>
public sealed record AudioEventItem(string Path, string Name, string Group, double Duration, IReadOnlyList<AudioMedia> Media);

/// <param name="Files">Voice file per language, or null when it is in a locked pack.</param>
public sealed record VoiceLine(long PlotId, string Scenario, string Variant, IReadOnlyDictionary<string, string?> Files);

/// <param name="Kind"><c>voice</c>, <c>sound</c>, or <c>music</c> (a music state, whose files the game mixes at run time).</param>
/// <param name="How">Where the time came from: <c>event</c>, <c>trigger</c>, <c>frame</c>, <c>start</c> or <c>after</c>.</param>
/// <param name="Approximate">The game picks one of several files at run time; this is the first.</param>
/// <param name="Duration">Seconds; 0 when only the file knows.</param>
/// <param name="Loop">Repeats until the timeline ends.</param>
/// <param name="After">Path of the cue this one follows: a loop starts when its intro ends.</param>
public sealed record AudioCue(double Time, double Duration, string Kind, string Label, string? Text, string? Path, bool Readable, bool Approximate, string How,
    bool Loop = false, string? After = null, string? Status = null, string? Container = null, string? Reason = null);

/// <param name="Scenario">The dialogue graph that plays over the sequence or video; null when none is known.</param>
/// <param name="Timing">How many nodes got a time each way, plus <c>unresolved</c>.</param>
public sealed record CueSheet(string? Scenario, IReadOnlyList<string> Candidates, string Voice, IReadOnlyList<string> Voices,
    IReadOnlyDictionary<string, int> Timing, IReadOnlyList<AudioCue> Cues);

/// <summary>A key of the game's own event track: when it fires, the dialogue node with the same key runs.</summary>
public sealed record SequenceEvent(double Time, long Id);

/// <summary>
/// Game audio. Sequences hold no sound tracks; the sound comes from the dialogue graph (<c>c_b_*</c> tables for
/// sequences, <c>c_a_*</c> for videos) whose nodes are started by the sequence's event keys.
/// </summary>
public sealed partial class AudioService(GameLibrary library, TableService tables, WemDecoder decoder, Func<string, string?>? diagnoseMissing = null)
{
    private const string Content = "SilverPalace/Content/";
    private const string VoiceRoot = Content + "Audio/GeneratedExternalSources/";
    /// <summary>The order of <c>AudioTransTypes</c>, checked against the voice files' lengths.</summary>
    private static readonly string[] TransTypes = ["Chinese", "English", "Japanese", "Korean"];

    private readonly Lazy<Dictionary<string, string>> _dataTables = new(() => library.Sorted.Where(f => f.Ext == "data")
        .GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Path, StringComparer.OrdinalIgnoreCase));
    private readonly Lazy<IReadOnlyList<string>> _voices = new(() => library.Sorted.Where(f => f.Path.StartsWith(VoiceRoot, StringComparison.OrdinalIgnoreCase))
        .Select(f => f.Path[VoiceRoot.Length..].Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray());
    private Dictionary<string, AudioEventItem>? _events;
    private Dictionary<string, AudioMedia>? _music;
    private Dictionary<long, string>? _audioData;
    private Dictionary<string, List<long>>? _sequenceConfigs;
    private Dictionary<(long Plot, string Variant, string Lang), string>? _plotMedia;
    private Dictionary<(long Plot, string Lang), string>? _heroVariants;
    private Dictionary<long, List<(string Prefix, string Suffix)>>? _bySequence;
    private Dictionary<string, List<(string Prefix, string Suffix)>>? _byVideo;
    private readonly ConcurrentDictionary<string, Dictionary<long, string>> _texts = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public void SetDecoder(string? exe) => decoder.SetExecutable(exe);

    public void ClearInMemoryCaches() => _texts.Clear();

    public bool CanDecode => decoder.Available;
    public long ClearCache() => decoder.Clear();

    /// <summary>Builds the lookups ahead of the first timeline.</summary>
    public void Warm()
    {
        IndexGraphs();
        SequenceConfigs();
        AudioData();
        PlotMedia();
        EventIndex();
    }
    public IReadOnlyList<string> Voices => _voices.Value;

    /// <summary>WAV of a <c>.wem</c> file in the readable archives.</summary>
    public byte[] Wav(string path)
    {
        if (!path.EndsWith(".wem", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("only .wem files are audio");
        var copy = library.GetCopy(path);
        return decoder.Wav($"{copy.File.Path}|{copy.Patch}|{copy.Info.Size}", copy.Read);
    }

    /// <summary>Decodes one embedded <c>.wem</c> entry out of a mounted <c>.bnk</c> SoundBank.</summary>
    public byte[] BankWemWav(string bankPath, uint wemId)
    {
        if (!bankPath.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("only .bnk files are soundbanks");
        var copy = library.GetCopy(bankPath);
        return decoder.Wav($"{copy.File.Path}|{copy.Patch}|{copy.Info.Size}|wem:{wemId}", () =>
            WwiseBankReader.ExtractWemSlice(copy.Read(), wemId)
            ?? throw new ArgumentException($"embedded WEM {wemId} is not present or has no DATA payload in {bankPath}"));
    }

    public Page<AudioEventItem> Events(string? q, int offset, int limit) => Page<AudioEventItem>.Of(
        EventIndex().Values.Where(e => Matches(e.Path, q)).OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToArray(), offset, limit);

    public Page<VoiceLine> VoiceLines(string? q, int offset, int limit)
    {
        var media = PlotMedia();
        var lines = media.Keys.Select(k => (k.Plot, k.Variant)).Distinct().Select(k =>
        {
            var files = Voices.ToDictionary(lang => lang, lang => VoiceFile(k.Plot, k.Variant, lang), StringComparer.OrdinalIgnoreCase);
            var any = media.FirstOrDefault(m => m.Key.Plot == k.Plot && m.Key.Variant == k.Variant).Value ?? "";
            var scenario = any.Split('/').FirstOrDefault(p => p.StartsWith("AudioPlotLanguage_", StringComparison.Ordinal))?["AudioPlotLanguage_".Length..] ?? "";
            return new VoiceLine(k.Plot, scenario, k.Variant, files);
        }).Where(l => string.IsNullOrEmpty(q) || l.Scenario.Contains(q, StringComparison.OrdinalIgnoreCase) || l.PlotId.ToString(CultureInfo.InvariantCulture).Contains(q))
            .OrderBy(l => l.Scenario, StringComparer.Ordinal).ThenBy(l => l.PlotId).ThenBy(l => l.Variant, StringComparer.Ordinal).ToArray();
        return Page<VoiceLine>.Of(lines, offset, limit);
    }

    /// <summary>Sound of a sequence, from the dialogue graph whose event keys fit the sequence's events best.</summary>
    /// <summary>Sequences the game plays by id (<c>DT_SPSequenceConfig</c>), as game file paths.</summary>
    public IReadOnlyCollection<string> Scenes => SequenceConfigs().Keys;

    public CueSheet SequenceCues(string sequenceFile, IReadOnlyList<SequenceEvent> events, double start, double fps, string? voice, string? textLang, bool resolveTextAndDiagnostics = true)
    {
        var (best, candidates) = PickGraph(sequenceFile, events);
        return Build(best, candidates, events, start, fps, voice, textLang, resolveTextAndDiagnostics);
    }

    /// <summary>Several graphs can name one sequence; the one whose keys the sequence fires is the one that plays.</summary>
    private ((string Prefix, string Suffix)? Best, List<(string Prefix, string Suffix)> Candidates) PickGraph(string sequenceFile, IReadOnlyList<SequenceEvent> events)
    {
        var ids = SequenceConfigs().GetValueOrDefault(sequenceFile) ?? [];
        var candidates = ids.SelectMany(id => BySequence().GetValueOrDefault(id) ?? []).Distinct().ToList();
        var known = events.Select(e => e.Id).ToHashSet();
        var best = candidates.OrderByDescending(c => Rows(c, "nodetable").Count(n => Key(n) is { } k && known.Contains(k)))
            .ThenByDescending(c => Rows(c, "audio").Count).Select(c => ((string, string)?)c).FirstOrDefault();
        return (best, candidates);
    }

    /// <summary>Voices of a cutscene video, which itself has none.</summary>
    public CueSheet VideoCues(string videoName, string? voice, string? textLang)
    {
        var candidates = ByVideo().GetValueOrDefault(videoName) ?? [];
        return Build(candidates.Select(c => ((string, string)?)c).FirstOrDefault(), candidates, [], 0, 30, voice, textLang);
    }

    private CueSheet Build((string Prefix, string Suffix)? graph, List<(string Prefix, string Suffix)> candidates, IReadOnlyList<SequenceEvent> events,
        double start, double fps, string? voice, string? textLang, bool resolveTextAndDiagnostics = true)
    {
        var lang = Voices.FirstOrDefault(v => v.Equals(voice, StringComparison.OrdinalIgnoreCase)) ?? Voices.FirstOrDefault(v => v == "English") ?? Voices.FirstOrDefault() ?? "";
        var names = candidates.Select(c => c.Prefix + c.Suffix).ToArray();
        var timing = new Dictionary<string, int>();
        if (graph is not { } g) return new CueSheet(null, names, lang, Voices, timing, []);

        var nodes = Rows(g, "nodetable").Where(n => Num(n, "ID") is not null).GroupBy(n => (long)Num(n, "ID")!).ToDictionary(x => x.Key, x => x.First());
        var content = ById(Rows(g, "nodecontenttable"));
        var audio = ById(Rows(g, "audio"));
        var texts = ById(Rows(g, "texttable"));
        var timeOf = NodeClock(nodes, content, events, start, fps);

        var cues = new List<AudioCue>();
        var typeIndex = Array.IndexOf(TransTypes, lang) + 1;
        foreach (var (id, node) in nodes.OrderBy(n => n.Key))
        {
            var row = (long)(Num(node, "NodeContent") ?? -1);
            var a = audio.GetValueOrDefault(row);
            var c = content.GetValueOrDefault(row);
            var plot = Num(a, "AudioPlotID") ?? Num(c, "AudioPlotID");
            var sfx = Nums(a, "AudioAt2DIDs").Concat(Nums(c, "AudioAt2DIDs")).Concat(Num(c, "AudioAt2DID") is { } one ? [one] : []).Distinct().ToArray();
            if (plot is null or 0 && sfx.Length == 0) continue;
            var when = timeOf(id);
            var how = when?.How ?? "unresolved";
            timing[how] = timing.GetValueOrDefault(how) + 1;
            if (when is not { } w) continue;

            if (plot is { } p and not 0)
            {
                var types = Nums(a, "AudioTransTypes");
                var lengths = Nums(a, "AudioTransTimes");
                var at = Array.IndexOf(types, (double)typeIndex);
                var duration = at >= 0 && at < lengths.Length ? lengths[at] : Num(c, "ContentTime") ?? 0;
                // The `_h` tables are the other lead's take; their files sit in a per-hero folder.
                var file = VoiceFile((long)p, g.Suffix != "" ? HeroVariant((long)p, lang) : "", lang);
                var text = resolveTextAndDiagnostics && textLang != null && Num(texts.GetValueOrDefault((long)(Num(c, "TextID") ?? -1)), "Text") is { } textId
                    ? TextOf((long)textId, textLang) : null;
                // A line with no words is stored as the literal "None": no subtitle then.
                if (text == "None" || string.IsNullOrWhiteSpace(text)) text = null;
                var voicePath = file ?? ExpectedVoice((long)p, lang);
                var voiceReason = resolveTextAndDiagnostics && file == null && voicePath != null ? diagnoseMissing?.Invoke(voicePath) : null;
                cues.Add(new AudioCue(w.Time, duration, "voice", $"{(long)p}", text, voicePath, file != null, false, w.How,
                    Status: file != null ? "PAYLOAD_READABLE" : (voiceReason != null ? "KNOWN_OR_LOCKED" : "KEY_MISSING"), Container: null, Reason: voiceReason));
            }
            var delays = Nums(a, "AudioAt2DDelayTimes").Length > 0 ? Nums(a, "AudioAt2DDelayTimes") : Nums(c, "AudioAt2DDelayTimes");
            for (var i = 0; i < sfx.Length; i++)
            {
                if (AudioData().GetValueOrDefault((long)sfx[i]) is not { } eventFile || EventIndex().GetValueOrDefault(eventFile) is not { } ev) continue;
                var at = w.Time + (i < delays.Length ? delays[i] : 0);
                if (ev.Media.Count > 0)
                {
                    // A state event's own file is the scene's sound bed; the music comes from the state below.
                    var media = ev.Media.FirstOrDefault(m => m.Readable) ?? ev.Media[0];
                    var own = ev.Name.Contains("_Mus_", StringComparison.OrdinalIgnoreCase) ? "music" : "sound";
                    cues.Add(new AudioCue(at, ev.Duration, own, ev.Name, null, media.Path, media.Readable, ev.Media.Count > 1, w.How,
                        Status: media.Status, Container: media.Container, Reason: media.Reason));
                }
                cues.AddRange(MusicFor(ev.Name, at, w.How));
            }
        }
        return new CueSheet(g.Prefix + g.Suffix, names, lang, Voices, timing, cues.OrderBy(c => c.Time).ToArray());
    }

    /// <summary>
    /// Music of a state event: <c>…_Set_State_X_Y</c> makes the game's music player play <c>Mus_X_Y</c>, or its
    /// <c>_Intro</c> followed by its <c>_LP</c> loop. The player is one event holding every piece of music.
    /// </summary>
    private IEnumerable<AudioCue> MusicFor(string eventName, double at, string how)
    {
        var state = System.Text.RegularExpressions.Regex.Match(eventName, "_Set_State_(.+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!state.Success) yield break;
        var name = "Mus_" + state.Groups[1].Value;
        var music = Music();
        if (music.GetValueOrDefault(name) is { } whole)
        {
            yield return new AudioCue(at, 0, "music", name, null, whole.Path, whole.Readable, false, how,
                Status: whole.Status, Container: whole.Container, Reason: whole.Reason);
            yield break;
        }
        var intro = music.GetValueOrDefault(name + "_Intro");
        var loop = music.GetValueOrDefault(name + "_LP");
        if (intro != null) yield return new AudioCue(at, 0, "music", name + "_Intro", null, intro.Path, intro.Readable, false, how,
            Status: intro.Status, Container: intro.Container, Reason: intro.Reason);
        if (loop != null) yield return new AudioCue(at, 0, "music", name + "_LP", null, loop.Path, loop.Readable, false, how,
            Loop: true, After: intro?.Path, Status: loop.Status, Container: loop.Container, Reason: loop.Reason);
    }

    private Dictionary<string, AudioMedia> Music() => Once(ref _music, () =>
        EventIndex().Values.Where(e => e.Name.Contains("_Play_Mus_", StringComparison.OrdinalIgnoreCase)).SelectMany(e => e.Media)
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.FirstOrDefault(m => m.Readable) ?? g.First(), StringComparer.OrdinalIgnoreCase));

    private string? VoiceFile(long plot, string variant, string lang)
    {
        var media = PlotMedia();
        var name = (variant != "" ? media.GetValueOrDefault((plot, variant, lang)) : null) ?? media.GetValueOrDefault((plot, "", ""));
        var path = name == null ? null : VoiceRoot + lang + "/" + name;
        return path != null && library.Files.ContainsKey(path) ? library.Get(path).Path : null;
    }

    private string HeroVariant(long plot, string lang)
    {
        PlotMedia();
        return _heroVariants!.GetValueOrDefault((plot, lang.ToLowerInvariant()), "");
    }

    private string? ExpectedVoice(long plot, string lang) => PlotMedia().GetValueOrDefault((plot, "", "")) is { } name ? VoiceRoot + lang + "/" + name : null;

    private string? TextOf(long id, string? lang)
    {
        var code = tables.Languages.Select(l => l.Lang).FirstOrDefault(l => l.Equals(lang, StringComparison.OrdinalIgnoreCase))
                   ?? tables.Languages.Select(l => l.Lang).FirstOrDefault(l => l.Equals("en", StringComparison.OrdinalIgnoreCase));
        if (code == null) return null;
        var all = _texts.GetOrAdd(code, c => tables.Text(c, null, 0, int.MaxValue).Items
            .Where(r => Num(r, "id") != null && r.GetValueOrDefault("text") is string)
            .GroupBy(r => (long)Num(r, "id")!).ToDictionary(x => x.Key, x => (string)x.First()["text"]!));
        return all.GetValueOrDefault(id);
    }

    // ---- indexes, built on first use -------------------------------------------------------------------------------

    private IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows((string Prefix, string Suffix) graph, string part) =>
        (_dataTables.Value.GetValueOrDefault($"{graph.Prefix}_{part}{graph.Suffix}") ?? _dataTables.Value.GetValueOrDefault($"{graph.Prefix}_{part}")) is { } path
            ? tables.Load(path).Rows : [];

    private static Dictionary<long, IReadOnlyDictionary<string, object?>> ById(IEnumerable<IReadOnlyDictionary<string, object?>> rows) =>
        rows.Where(r => Num(r, "ID") is not null).GroupBy(r => (long)Num(r, "ID")!).ToDictionary(g => g.Key, g => g.First());

    /// <summary>Configs <c>c_b_*</c> by the sequence row they play, and <c>c_a_*</c> by video name.</summary>
    private void IndexGraphs()
    {
        lock (_gate)
        {
            if (_bySequence != null) return;
            var bySequence = new Dictionary<long, List<(string, string)>>();
            var byVideo = new Dictionary<string, List<(string, string)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, path) in _dataTables.Value)
            {
                var at = name.IndexOf("_instanceconfig", StringComparison.OrdinalIgnoreCase);
                if (at < 0 || !(name.StartsWith("c_b_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("c_a_", StringComparison.OrdinalIgnoreCase))) continue;
                var graph = (name[..at], name[(at + "_instanceconfig".Length)..]);
                IReadOnlyList<IReadOnlyDictionary<string, object?>> rows;
                try { rows = tables.Load(path).Rows; }
                catch (Exception e) when (e is InvalidDataException or ArgumentException) { continue; }
                foreach (var row in rows)
                {
                    if (Num(row, "BSequenceId") is { } id and > 0) Add(bySequence, (long)id, graph);
                    if (row.GetValueOrDefault("VideoName") is string { Length: > 0 } video) Add(byVideo, video, graph);
                }
            }
            (_bySequence, _byVideo) = (bySequence, byVideo);
        }
    }

    private Dictionary<long, List<(string, string)>> BySequence() { IndexGraphs(); return _bySequence!; }
    private Dictionary<string, List<(string, string)>> ByVideo() { IndexGraphs(); return _byVideo!; }

    private Dictionary<string, List<long>> SequenceConfigs() => Once(ref _sequenceConfigs, () =>
    {
        var result = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, row) in DataTableRows("DT_SPSequenceConfig"))
            if (GamePath(row["MainSequenceSoftPath"]?["AssetPathName"]?.ToString()) is { } file && long.TryParse(id, out var n)) Add(result, file, n);
        return result;
    });

    private Dictionary<long, string> AudioData() => Once(ref _audioData, () =>
    {
        var result = new Dictionary<long, string>();
        foreach (var (_, row) in DataTableRows("DT_AudioData"))
            if (row["AudioID"]?.Value<long>() is { } id && GamePath(row["AudioEvent"]?["AssetPathName"]?.ToString()) is { } file) result.TryAdd(id, file);
        return result;
    });

    /// <summary>Voice file names by line. Tables in <c>…/&lt;Variant&gt;/&lt;Language&gt;/</c> override the shared ones for one hero and language.</summary>
    private Dictionary<(long Plot, string Variant, string Lang), string> PlotMedia() => Once(ref _plotMedia, () =>
    {
        var result = new Dictionary<(long Plot, string Variant, string Lang), string>();
        var variants = new Dictionary<(long Plot, string Lang), string>();
        foreach (var file in library.Sorted.Where(f => f.Ext == "uasset" && f.Path.Contains("/AudioPlotLanguage/", StringComparison.OrdinalIgnoreCase)))
        {
            var folders = file.Path.Split('/')[..^1];
            var (variant, lang) = folders.Length >= 2 && Voices.Contains(folders[^1], StringComparer.OrdinalIgnoreCase) ? (folders[^2], folders[^1]) : ("", "");
            foreach (var (_, row) in Rows(file.Path))
                if (row["PlotID"]?.Value<long>() is { } plot && row["MediaName"]?.ToString() is { Length: > 0 } media)
                {
                    result[(plot, variant, lang)] = media;
                    if (variant != "") variants.TryAdd((plot, lang.ToLowerInvariant()), variant);
                }
        }
        _heroVariants = variants;
        return result;
    });

    private Dictionary<string, AudioEventItem> EventIndex() => Once(ref _events, () =>
    {
        var files = library.Sorted.Where(f => f.Ext == "uasset" && f.Path.Contains("/WwiseAudio/Events/", StringComparison.OrdinalIgnoreCase)).ToArray();
        var result = new ConcurrentDictionary<string, AudioEventItem>(StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(files, file =>
        {
            try
            {
                if (Export(file.Path) is not { } e) return;
                var media = e.SelectTokens("$..Media[*]")
                    .Select(m => (RawPath: m["PackagedFile"]?["PathName"]?.ToString(), Debug: m["DebugName"]?.ToString()))
                    .Where(m => !string.IsNullOrEmpty(m.RawPath))
                    .Select(m => (Path: Content + m.RawPath, m.Debug))
                    .DistinctBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(m =>
                    {
                        var ok = library.Files.ContainsKey(m.Path);
                        var resolved = ok ? library.Get(m.Path).Path : m.Path;
                        var name = m.Debug is { Length: > 0 } d && d != "None"
                            ? System.IO.Path.GetFileNameWithoutExtension(d.Replace((char)92, '/'))
                            : System.IO.Path.GetFileName(m.Path);
                        var reason = ok ? null : diagnoseMissing?.Invoke(resolved);
                        return new AudioMedia(resolved, name, ok, ok ? "PAYLOAD_READABLE" : "LOCKED_OR_MISSING", null, reason);
                    }).ToArray();
                var group = string.Join('/', file.Path.Split('/').SkipWhile(s => s != "Events").Skip(1).SkipLast(1));
                result[file.Path] = new AudioEventItem(file.Path, file.Name, group, e["MaximumDuration"]?.Value<double>() ?? 0, media);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        });
        return new Dictionary<string, AudioEventItem>(result, StringComparer.OrdinalIgnoreCase);
    });

    private IEnumerable<(string Id, JToken Row)> DataTableRows(string name) =>
        library.Sorted.FirstOrDefault(f => f.Ext == "uasset" && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } file ? Rows(file.Path) : [];

    private IEnumerable<(string Id, JToken Row)> Rows(string path) =>
        (Export(path)?["Rows"] as JObject)?.Properties().Select(p => (p.Name, p.Value)) ?? [];

    private static readonly JsonSerializer Writer = JsonSerializer.Create(new JsonSerializerSettings { ReferenceLoopHandling = ReferenceLoopHandling.Ignore });

    private JObject? Export(string path)
    {
        var first = library.Provider.LoadPackage(library.Get(path).Latest.File).GetExports().FirstOrDefault();
        return first == null ? null : JObject.FromObject(first, Writer);
    }

    /// <summary><c>/Game/A/B.B</c> as the file path the rest of the API uses.</summary>
    private string? GamePath(string? objectPath)
    {
        if (objectPath is not { Length: > 0 } || !objectPath.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase)) return null;
        var file = Content + objectPath["/Game/".Length..].Split('.')[0] + ".uasset";
        return library.Files.TryGetValue(file, out var entry) ? entry.Path : file;
    }

    private T Once<T>(ref T? field, Func<T> make) where T : class
    {
        if (field != null) return field;
        lock (_gate) return field ??= make();
    }

    private static void Add<TKey, TValue>(Dictionary<TKey, List<TValue>> map, TKey key, TValue value) where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        if (!list.Contains(value)) list.Add(value);
    }

    /// <summary>When each node of a graph runs: at its event key, trigger time or frame, else when its parent's content ends.</summary>
    private static Func<long, (double Time, string How)?> NodeClock(Dictionary<long, IReadOnlyDictionary<string, object?>> nodes,
        Dictionary<long, IReadOnlyDictionary<string, object?>> content, IReadOnlyList<SequenceEvent> events, double start, double fps)
    {
        var fired = new Dictionary<long, double>();
        foreach (var e in events) fired.TryAdd(e.Id, e.Time);
        var parents = nodes.Values.SelectMany(n => Nums(n, "NextNodes").Select(next => ((long)next, n))).GroupBy(p => p.Item1)
            .ToDictionary(p => p.Key, p => p.First().n);
        var times = new Dictionary<long, (double Time, string How)?>();
        (double Time, string How)? TimeOf(long id, int depth)
        {
            if (times.TryGetValue(id, out var known)) return known;
            if (depth > 64 || !nodes.TryGetValue(id, out var n)) return null;
            times[id] = null;
            (double, string)? result =
                Key(n) is { } key && fired.TryGetValue(key, out var at) ? (at, "event")
                : Num(n, "TriggerTime") is { } trigger ? (start + trigger, "trigger")
                : Num(n, "FrameNumber") is { } frame && fps > 0 ? (frame / fps, "frame")
                : Num(n, "NodeDriveType") == 1 ? (start, "start")
                : parents.TryGetValue(id, out var p) && TimeOf((long)Num(p, "ID")!, depth + 1) is { } before
                    ? (before.Time + (Num(content.GetValueOrDefault((long)(Num(p, "NodeContent") ?? -1)), "ContentTime") ?? 0), "after")
                    : null;
            return times[id] = result;
        }
        return id => TimeOf(id, 0);
    }

    private static long? Key(IReadOnlyDictionary<string, object?> node) =>
        node.GetValueOrDefault("NodeDriveEventKey") is string s && long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var k) ? k : null;

    private static double? Num(IReadOnlyDictionary<string, object?>? row, string name) => row?.GetValueOrDefault(name) switch
    {
        null or string or IEnumerable => null,
        bool => null,
        var v => Convert.ToDouble(v, CultureInfo.InvariantCulture),
    };

    private static double[] Nums(IReadOnlyDictionary<string, object?>? row, string name) => row?.GetValueOrDefault(name) switch
    {
        IEnumerable list and not string => list.Cast<object?>().Where(v => v is not null and not string and not bool)
            .Select(v => Convert.ToDouble(v, CultureInfo.InvariantCulture)).ToArray(),
        null or string or bool => [],
        var v => [Convert.ToDouble(v, CultureInfo.InvariantCulture)],
    };

    private static bool Matches(string path, string? q) => string.IsNullOrEmpty(q) || path.Contains(q, StringComparison.OrdinalIgnoreCase);
}
