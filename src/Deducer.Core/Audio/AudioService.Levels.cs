namespace Deducer.Core.Audio;

/// <param name="Path">Game file path of the sublevel (<c>….umap</c>).</param>
/// <param name="DefaultHidden">The dungeon starts with it unloaded (<c>bDefaultHide</c>).</param>
public sealed record StoryLevel(long Id, string Path, bool DefaultHidden);

/// <param name="How">Where the time came from, as for <see cref="AudioCue.How"/>.</param>
public sealed record LevelToggle(double Time, long Id, bool Shown, string How, long Node);

/// <param name="Graph">The story graph that plays over the sequence.</param>
/// <param name="Before">Earlier cuts of the same dungeon whose level changes give the state the sequence starts in.</param>
/// <param name="Start">Shown or hidden for every level of <paramref name="Levels"/> when the sequence starts.</param>
/// <param name="Toggles">The sequence's own changes, by time.</param>
/// <param name="Foreign">Sublevel files the table gives to another world: a persistent map may list other places'
/// levels (<c>Dun_Airship_P</c> lists the Cemetery's), which the game streams only there.</param>
public sealed record StoryLevels(string? Graph, long World, IReadOnlyList<StoryLevel> Levels, IReadOnlyList<string> Before,
    IReadOnlyDictionary<long, bool> Start, IReadOnlyList<LevelToggle> Toggles, int Unresolved, IReadOnlyList<string>? Foreign = null);

/// <summary>
/// Which sublevels of a dungeon are loaded during a sequence. Dungeon sublevels are <c>LevelStreamingDynamic</c>
/// with no cooked flags: <c>c_dungeonsublevelsdata</c> lists them with their starting state, and the story graphs
/// (<c>c_b_*_nodecontenttable</c>) load and unload them at nodes (<c>EnableLevelIDs</c>, <c>DisableLevelIDs</c>,
/// <c>ReleaseLevelIDs</c>). Cut020's graph, for example, unloads the banquet hall dressing (<c>Dun_Airship_Assets04</c>).
/// </summary>
public sealed partial class AudioService
{
    private Dictionary<long, (long World, StoryLevel Level)>? _sublevels;

    public StoryLevels SequenceLevels(string sequenceFile, IReadOnlyList<SequenceEvent> events, double start, double fps)
    {
        var (best, _) = PickGraph(sequenceFile, events);
        if (best is not { } graph) return new StoryLevels(null, 0, [], [], new Dictionary<long, bool>(), [], 0);
        var sublevels = Sublevels();
        var own = LevelNodes(graph).ToArray();
        var world = own.SelectMany(n => n.Changes).Where(c => sublevels.ContainsKey(c.Id)).GroupBy(c => sublevels[c.Id].World)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        var name = graph.Prefix + graph.Suffix;
        // A cut that loads and unloads nothing still plays in a dungeon with unloaded levels: its neighbours in the
        // same act and section say which. Without this every state of the set showed at once (fires, wreckage).
        if (world == 0 && CutOrder(graph) is { } here)
            world = StoryGraphs(graph.Suffix).Where(g => CutOrder(g) is { } o && o.Act == here.Act && o.Section == here.Section)
                .SelectMany(g => LevelNodes(g)).SelectMany(n => n.Changes).Where(c => sublevels.ContainsKey(c.Id))
                .GroupBy(c => sublevels[c.Id].World).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        if (world == 0) return new StoryLevels(name, 0, [], [], new Dictionary<long, bool>(), [], 0);

        var levels = sublevels.Where(l => l.Value.World == world).Select(l => l.Value.Level).OrderBy(l => l.Id).ToArray();
        var state = levels.ToDictionary(l => l.Id, l => !l.DefaultHidden);

        // Cuts are numbered in story order, so the dungeon is in the state the earlier ones left it in.
        var order = CutOrder(graph);
        var before = new List<string>();
        foreach (var earlier in StoryGraphs(graph.Suffix).Where(g => g.Prefix != graph.Prefix && CutOrder(g) is { } o && order is { } mine && o.CompareTo(mine) < 0)
                     .OrderBy(g => CutOrder(g)))
        {
            var changes = LevelNodes(earlier).OrderBy(n => n.Frame ?? 0).ThenBy(n => n.Node).SelectMany(n => n.Changes)
                .Where(c => state.ContainsKey(c.Id)).ToArray();
            if (changes.Length == 0) continue;
            before.Add(earlier.Prefix + earlier.Suffix);
            foreach (var (id, shown) in changes) state[id] = shown;
        }

        // Gameplay between cuts loads levels no sequence graph records. A level this cut or a later one of the same
        // act still unloads, without loading it first, is there now (the banquet tables Cut004 unloads show until
        // Cut020 takes them away). Levels the dungeon starts without are left alone.
        if (order is { } now)
        {
            var upcoming = StoryGraphs(graph.Suffix).Where(g => g.Prefix != graph.Prefix && CutOrder(g) is { } o && o.Act == now.Act && o.Section == now.Section && o.CompareTo(now) > 0)
                .OrderBy(g => CutOrder(g)).Prepend(graph)
                .SelectMany(g => LevelNodes(g).OrderBy(n => n.Frame ?? 0).ThenBy(n => n.Node)).SelectMany(n => n.Changes).ToArray();
            foreach (var level in levels.Where(l => !l.DefaultHidden && !state[l.Id]))
                if (upcoming.Where(c => c.Id == level.Id).Select(c => (bool?)c.Shown).FirstOrDefault() == false) state[level.Id] = true;
        }

        var nodes = Rows(graph, "nodetable").Where(n => Num(n, "ID") is not null).GroupBy(n => (long)Num(n, "ID")!).ToDictionary(x => x.Key, x => x.First());
        var timeOf = NodeClock(nodes, ById(Rows(graph, "nodecontenttable")), events, start, fps);
        var toggles = new List<LevelToggle>();
        var unresolved = 0;
        foreach (var n in own)
        {
            if (timeOf(n.Node) is not { } when) { unresolved++; continue; }
            toggles.AddRange(n.Changes.Where(c => state.ContainsKey(c.Id)).Select(c => new LevelToggle(when.Time, c.Id, c.Shown, when.How, n.Node)));
        }
        var mine = levels.Select(l => l.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var foreign = sublevels.Values.Where(l => l.World != world && !mine.Contains(l.Level.Path)).Select(l => l.Level.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new StoryLevels(name, world, levels, before, state, toggles.OrderBy(t => t.Time).ThenBy(t => t.Node).ToArray(), unresolved, foreign);
    }

    /// <summary>Nodes of a graph that load or unload levels; a node unloads after it loads, as listed.</summary>
    private IEnumerable<(long Node, double? Frame, (long Id, bool Shown)[] Changes)> LevelNodes((string Prefix, string Suffix) graph)
    {
        var content = ById(Rows(graph, "nodecontenttable"));
        foreach (var node in Rows(graph, "nodetable"))
        {
            if (Num(node, "ID") is not { } id || content.GetValueOrDefault((long)(Num(node, "NodeContent") ?? -1)) is not { } c) continue;
            var changes = Nums(c, "EnableLevelIDs").Select(l => ((long)l, true))
                .Concat(Nums(c, "DisableLevelIDs").Concat(Nums(c, "ReleaseLevelIDs")).Select(l => ((long)l, false))).ToArray();
            if (changes.Length > 0) yield return ((long)id, Num(node, "FrameNumber"), changes);
        }
    }

    private (long Act, long Section, long Cut)? CutOrder((string Prefix, string Suffix) graph) =>
        Rows(graph, "instanceconfig").FirstOrDefault() is { } row && Num(row, "Act") is { } act && Num(row, "Cut") is { } cut
            ? ((long)act, (long)(Num(row, "Section") ?? 0), (long)cut) : null;

    /// <summary>Every sequence graph (<c>c_b_*</c>), as the take with <paramref name="suffix"/> when there is one.</summary>
    private IEnumerable<(string Prefix, string Suffix)> StoryGraphs(string suffix)
    {
        const string marker = "_instanceconfig";
        return _dataTables.Value.Keys.Where(n => n.StartsWith("c_b_", StringComparison.OrdinalIgnoreCase) && n.Contains(marker, StringComparison.OrdinalIgnoreCase))
            .Select(n => (Prefix: n[..n.IndexOf(marker, StringComparison.OrdinalIgnoreCase)], Suffix: n[(n.IndexOf(marker, StringComparison.OrdinalIgnoreCase) + marker.Length)..]))
            .GroupBy(g => g.Prefix, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(x => x.Suffix.Equals(suffix, StringComparison.OrdinalIgnoreCase) ? 0 : x.Suffix == "" ? 1 : 2).First());
    }

    private Dictionary<long, (long World, StoryLevel Level)> Sublevels() => Once(ref _sublevels, () =>
    {
        var result = new Dictionary<long, (long, StoryLevel)>();
        if (_dataTables.Value.GetValueOrDefault("c_dungeonsublevelsdata") is not { } path) return result;
        foreach (var row in tables.Load(path).Rows)
        {
            if (Num(row, "ID") is not { } id || row.GetValueOrDefault("SubLevelPath") is not string { Length: > 0 } level) continue;
            var file = GamePath(level) is { } asset ? asset[..^".uasset".Length] + ".umap" : level;
            result[(long)id] = ((long)(Num(row, "MainWorldID") ?? 0), new StoryLevel((long)id, file, Num(row, "bDefaultHide") is > 0));
        }
        return result;
    });
}
