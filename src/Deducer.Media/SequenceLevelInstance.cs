using System.Numerics;
using System.Text.RegularExpressions;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.Core.Math;

namespace Deducer.Media;

/// <summary>Where a level instance stands in its world, in viewer space (metres, y up): world = position + quaternion * local.
/// Radius is how far the level's actors reach from its origin. World is the map whose cells hold the instance's actor copies
/// (the world it is placed in) and Cells those cells: drawing the world around the instance leaves them out, or the
/// instance's actors would be drawn twice. Both are null in placements cached before they were recorded.</summary>
public sealed record LevelPlacement(double[] Position, double[] Quaternion, double Radius, string? World = null, string[]? Cells = null);

/// <summary>
/// Cooked World Partition keeps no LevelInstance actor: the instance's actors are copied into the world's cells, in world
/// coordinates, renamed "&lt;actor&gt;_&lt;16 hex instance id&gt;". The placement is read back from such copies and their originals.
/// </summary>
public static class SequenceLevelInstance
{
    private static readonly Regex Copy = new("^(.+)_([0-9a-f]{16})$", RegexOptions.Compiled);

    private readonly record struct Root(Vector3 Position, Quaternion Rotation, Vector3 Scale);

    /// <summary>Every place the level is embedded. Reads every cell of every world once (about two minutes): cache it.</summary>
    public static List<LevelPlacement> Find(Packages packages, string mapPath, IEnumerable<string> allMaps)
    {
        var originals = new Dictionary<string, Root>(StringComparer.Ordinal);
        foreach (var actor in packages.Load(mapPath).GetExports())
            if (actor.Name.Contains("_UAID_", StringComparison.Ordinal) && RootOf(actor) is { } root) originals[actor.Name] = root;
        if (originals.Count == 0) return [];

        // A cell names its actors, not the level they came from. The UAID's machine part sorts out most cells quickly.
        var names = originals.Keys.Select(System.Text.Encoding.ASCII.GetBytes).ToArray();
        var machines = originals.Keys.Select(n => n.Substring(n.IndexOf("_UAID_", StringComparison.Ordinal), Math.Min(24, n.Length - n.IndexOf("_UAID_", StringComparison.Ordinal))))
            .Distinct().Select(System.Text.Encoding.ASCII.GetBytes).ToArray();
        var mapList = allMaps.ToArray();
        var cells = mapList.Where(m => m.Contains("/_Generated_/", StringComparison.OrdinalIgnoreCase)).ToArray();
        var pairs = new System.Collections.Concurrent.ConcurrentBag<(string Instance, Vector3 T, Quaternion Q)>();
        // Every cell holding a copy of the instance, whether or not that copy's transform could be read.
        var holders = new System.Collections.Concurrent.ConcurrentBag<(string Instance, string Cell)>();
        Parallel.ForEach(cells, cell =>
        {
            try
            {
                var bytes = packages.File(cell).Read();
                if (!machines.Any(n => bytes.AsSpan().IndexOf(n) >= 0) || !names.Any(n => bytes.AsSpan().IndexOf(n) >= 0)) return;
                foreach (var actor in packages.Load(cell).GetExports())
                {
                    var m = Copy.Match(actor.Name);
                    if (!m.Success || !originals.TryGetValue(m.Groups[1].Value, out var local)) continue;
                    holders.Add((m.Groups[2].Value, cell));
                    if (RootOf(actor) is not { } world) continue;
                    // An instance that scales its level is not expressed by this record.
                    if (Vector3.Distance(local.Scale, world.Scale) > 0.01f) continue;
                    var q = System.Numerics.Quaternion.Normalize(world.Rotation * System.Numerics.Quaternion.Conjugate(local.Rotation));
                    pairs.Add((m.Groups[2].Value, world.Position - Vector3.Transform(local.Position, q), q));
                }
            }
            catch { }
        });

        var cellsOf = holders.GroupBy(h => h.Instance).ToDictionary(g => g.Key, g => g.Select(h => h.Cell).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray());
        var result = new List<LevelPlacement>();
        var radius = originals.Values.Max(o => o.Position.Length()) / 100.0;
        foreach (var instance in pairs.GroupBy(p => p.Instance))
        {
            // Two actors must agree (5 cm, 0.5 degrees): one alone could have been moved in the instance.
            var all = instance.ToList();
            var best = all.Select(a => all.Where(b => Vector3.Distance(a.T, b.T) < 5f && MathF.Abs(System.Numerics.Quaternion.Dot(a.Q, b.Q)) > 0.99999f).ToList())
                .MaxBy(g => g.Count)!;
            if (best.Count < 2) continue;
            var (_, t, r) = best[0];
            var held = cellsOf.GetValueOrDefault(instance.Key) ?? [];
            // The world the cells belong to (every cell of one instance is in one world).
            var world = held.Select(c => WorldOfCell(c, mapList)).Where(w => w != null).GroupBy(w => w!, StringComparer.OrdinalIgnoreCase)
                .MaxBy(g => g.Count())?.Key;
            // Unreal centimetres, z up -> metres, y up (y and z swapped, which mirrors the rotation).
            result.Add(new LevelPlacement([t.X / 100.0, t.Z / 100.0, t.Y / 100.0], [-r.X, -r.Z, -r.Y, r.W], radius, world, held));
        }
        return result;
    }

    /// <summary>
    /// The world map a cell is generated from: cooked World Partition writes a world's cells to
    /// <c>&lt;folder&gt;/&lt;World&gt;/_Generated_/</c>, beside <c>&lt;folder&gt;/&lt;World&gt;.umap</c>
    /// (<c>Maps/WP/SP_OW_Main/SP_OW_Main/_Generated_/…</c> and <c>Maps/WP/SP_OW_Main/SP_OW_Main.umap</c>). Null when no such map exists.
    /// </summary>
    internal static string? WorldOfCell(string cell, IReadOnlyCollection<string> allMaps)
    {
        var at = cell.IndexOf("/_Generated_/", StringComparison.OrdinalIgnoreCase);
        if (at <= 0) return null;
        var world = cell[..at] + ".umap";
        return allMaps.FirstOrDefault(m => m.Equals(world, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A point of the world in the level's own frame.</summary>
    public static double[] ToLocal(LevelPlacement p, double[] world)
    {
        var q = new Quaternion((float)p.Quaternion[0], (float)p.Quaternion[1], (float)p.Quaternion[2], (float)p.Quaternion[3]);
        var v = Vector3.Transform(new Vector3((float)(world[0] - p.Position[0]), (float)(world[1] - p.Position[1]), (float)(world[2] - p.Position[2])),
            System.Numerics.Quaternion.Conjugate(q));
        return [v.X, v.Y, v.Z];
    }

    /// <summary>An actor's own root transform; null for anything else, and for a root attached to another component.</summary>
    private static Root? RootOf(UObject actor)
    {
        if (!actor.TryGetValue(out UObject root, "RootComponent") || root == null) return null;
        if (root.TryGetValue(out UObject parent, "AttachParent") && parent != null) return null;
        if (!root.TryGetValue(out FVector at, "RelativeLocation")) return null;
        var turn = root.GetOrDefault("RelativeRotation", new FRotator(0, 0, 0)).Quaternion();
        var scale = root.GetOrDefault("RelativeScale3D", new FVector(1, 1, 1));
        return new Root(new Vector3((float)at.X, (float)at.Y, (float)at.Z),
            new Quaternion((float)turn.X, (float)turn.Y, (float)turn.Z, (float)turn.W),
            new Vector3((float)scale.X, (float)scale.Y, (float)scale.Z));
    }
}
