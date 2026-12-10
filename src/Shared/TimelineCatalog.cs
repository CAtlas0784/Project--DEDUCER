using Deducer.Core.Audio;
using Deducer.Media;

namespace Deducer;

/// <summary>What sound a scene has, counted from its cue sheet. <paramref name="Locked"/> counts cues in locked packs.</summary>
internal sealed record TimelineSound(int Voice, int Sound, int Music, int Locked);

/// <param name="Role"><c>scene</c>: the game plays it by id. <c>part</c>: a shot or layer inside a scene. <c>other</c>: neither; a working file.</param>
/// <param name="Scene">For a part, the scene it plays in.</param>
/// <param name="At">For a part, seconds on the scene's clock where it starts.</param>
/// <param name="Sound">For a scene once it is counted; null while counting or when it cannot be read.</param>
internal sealed record TimelineEntry(string Path, string Name, long Size, string Group, string Role, bool Hero, string? Scene, double? At,
    TimelineSound? Sound);

internal sealed record TimelineGroup(string Name, int Scenes, int All);

/// <param name="LockedScenes">Scenes the game plays whose files are in locked packs, so they are not listed.</param>
internal sealed record TimelinePage(bool Ready, int LockedScenes, int Total, IReadOnlyList<TimelineGroup> Groups, IReadOnlyList<TimelineEntry> Items);

/// <summary>
/// Sorts sequences into scenes the game plays, their parts, and other files, and counts each scene's sound. The scene
/// list comes from the game's sequence table; parts come from walking each scene's shots. The walk and the counts run
/// once in the background, and the list works without them meanwhile.
/// </summary>
internal sealed class TimelineCatalog(MediaService media, AudioService audio)
{
    private readonly object _gate = new();
    private Task? _work;
    private volatile SceneMap? _map;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TimelineSound?> _sound = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _ready;
    private volatile List<TimelineEntry>? _cachedEntries;
    private SceneMap? _cachedForMap;
    private bool _cachedForReady;

    /// <param name="role"><c>scene</c>, <c>part</c>, <c>other</c>, or empty for all.</param>
    /// <param name="sound"><c>voice</c>, <c>sound</c>, <c>music</c> or <c>none</c>: scenes with that kind (or with none).</param>
    public TimelinePage Page(string? q, string? group, string? role, string? sound, int offset, int limit)
    {
        Start();
        var (all, ready) = EntriesSnapshot();
        var groups = all.GroupBy(e => e.Group, StringComparer.OrdinalIgnoreCase)
            .Select(g => new TimelineGroup(g.Key, g.Count(e => e.Role == "scene"), g.Count())).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var items = all.Where(e => (string.IsNullOrEmpty(q) || e.Path.Contains(q, StringComparison.OrdinalIgnoreCase))
                                   && (string.IsNullOrEmpty(group) || e.Group.Equals(group, StringComparison.OrdinalIgnoreCase))
                                   && (string.IsNullOrEmpty(role) || e.Role == role)
                                   && HasSound(e, sound)).ToArray();
        var listed = new HashSet<string>(all.Select(e => e.Path), StringComparer.OrdinalIgnoreCase);
        return new TimelinePage(ready, audio.Scenes.Count(x => !listed.Contains(x)), items.Length, groups, items.Skip(offset).Take(limit).ToArray());
    }

    /// <summary>The scene and time where a clip plays, once the scenes have been walked.</summary>
    public SceneLink? ForAnim(string path)
    {
        Start();
        return _map?.Anims.GetValueOrDefault(path);
    }

    private static bool HasSound(TimelineEntry e, string? kind) => kind switch
    {
        null or "" => true,
        "voice" => e.Sound is { Voice: > 0 },
        "sound" => e.Sound is { Sound: > 0 },
        "music" => e.Sound is { Music: > 0 },
        "none" => e is { Role: "scene", Sound: { Voice: 0, Sound: 0, Music: 0 } },
        _ => true,
    };

    private (List<TimelineEntry> Entries, bool Ready) EntriesSnapshot()
    {
        var ready = _ready;
        var map = _map;
        if (_cachedEntries is { } cached && ReferenceEquals(_cachedForMap, map) && _cachedForReady == ready)
            return (cached, ready);

        var scenes = new HashSet<string>(audio.Scenes, StringComparer.OrdinalIgnoreCase);
        var list = new List<TimelineEntry>();
        foreach (var s in media.Sequences(null, 0, int.MaxValue).Items)
        {
            var link = map?.Parts.GetValueOrDefault(s.Path);
            var role = scenes.Contains(s.Path) ? "scene" : link != null ? "part" : "other";
            // A part belongs with its scene, wherever its own file sits.
            var group = TimelineGroups.Of(link?.Scene ?? s.Path);
            list.Add(new TimelineEntry(s.Path, s.Name, s.Size, group, role, TimelineGroups.IsHero(s.Path), link?.Scene, link?.At,
                role == "scene" ? _sound.GetValueOrDefault(s.Path) : null));
        }
        // Scenes first, then parts next to each other, then the rest; each by path.
        var sorted = list.OrderBy(e => e.Role switch { "scene" => 0, "part" => 1, _ => 2 }).ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
        _cachedForMap = map;
        _cachedForReady = ready;
        _cachedEntries = sorted;
        return (sorted, ready);
    }

    private void Start()
    {
        lock (_gate) _work ??= Task.Run(Build);
    }

    private void Build()
    {
        var scenes = audio.Scenes.ToArray();
        try { _map = media.MapScenes(scenes); }
        catch (Exception e) when (e is not OutOfMemoryException) { _map = new SceneMap([], []); }
        // v2 could keep a run where no scene could be read (every entry null) forever; v3 never stores such a run.
        var key = "timeline-sound-v3:" + string.Join("|", scenes.Order(StringComparer.OrdinalIgnoreCase));
        Dictionary<string, TimelineSound?> sounds = [];
        try
        {
            sounds = media.CachedIndexJson(key, () =>
            {
                var computed = ComputeSounds(scenes);
                if (computed.Count > 0 && computed.Values.All(v => v == null)) throw new NoSoundRead(computed);
                return computed;
            });
        }
        catch (NoSoundRead e) { sounds = e.Sounds; }
        catch (Exception e) when (e is not OutOfMemoryException) { sounds = ComputeSounds(scenes); }
        foreach (var (scene, s) in sounds) _sound[scene] = s;
        media.ClearInMemoryCaches();
        _ready = true;
    }

    /// <summary>Carries a run where no scene could be read past the disk cache, so it is shown but not kept.</summary>
    private sealed class NoSoundRead(Dictionary<string, TimelineSound?> sounds) : Exception("no scene's sound could be read")
    {
        public Dictionary<string, TimelineSound?> Sounds { get; } = sounds;
    }

    private Dictionary<string, TimelineSound?> ComputeSounds(string[] scenes)
    {
        var readable = new HashSet<string>(media.Sequences(null, 0, int.MaxValue).Items.Select(s => s.Path), StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, TimelineSound?>(StringComparer.OrdinalIgnoreCase);
        foreach (var scene in scenes.Where(readable.Contains))
        {
            try
            {
                var (start, fps, events) = media.SequenceEvents(scene);
                var cues = audio.SequenceCues(scene, events.Select(e => new SequenceEvent(e.Time, e.Id)).ToArray(), start, fps, null, null, resolveTextAndDiagnostics: false).Cues;
                result[scene] = new TimelineSound(cues.Count(c => c.Kind == "voice"), cues.Count(c => c.Kind == "sound"), cues.Count(c => c.Kind == "music"),
                    cues.Count(c => !c.Readable));
            }
            catch (Exception e) when (e is not OutOfMemoryException) { result[scene] = null; }
        }
        return result;
    }
}
