using System.Collections.Concurrent;
using System.Text.Json;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

public sealed record ModelItem(string Path, string Name, string Kind, long Size);
public sealed record AnimItem(string Path, string Name, float Duration, int Frames, string Additive, string? Skeleton, string? Error = null);
public sealed record SequenceItem(string Path, string Name, long Size);

/// <summary>Lists of models, sequences and animations. Built once per game version and kept in the cache.</summary>
public sealed class AssetIndex(Packages packages, DiskCache cache)
{
    private sealed record Classes(List<ModelItem> Models, List<SequenceItem> Sequences, List<string> Anims);

    // The provider can hand the same file over twice (an index cached that way too); one row per path.
    private readonly Lazy<Classes> _classes = new(() => OnePerPath(Load(cache, "classes", () => ScanClasses(packages))));

    private static Classes OnePerPath(Classes c) => new(c.Models.DistinctBy(m => m.Path, StringComparer.OrdinalIgnoreCase).ToList(),
        c.Sequences.DistinctBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList(), c.Anims.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    private readonly object _lock = new();
    private IReadOnlyList<AnimItem>? _anims;

    public IReadOnlyList<ModelItem> Models => _classes.Value.Models;
    public IReadOnlyList<SequenceItem> Sequences => _classes.Value.Sequences;

    public IReadOnlyList<AnimItem> Anims
    {
        get
        {
            lock (_lock) return _anims ??= Load(cache, "anims", () => ScanAnims(packages, _classes.Value.Anims));
        }
    }

    private static T Load<T>(DiskCache cache, string name, Func<T> make) =>
        JsonSerializer.Deserialize<T>(cache.GetOrAdd("index", name, () => JsonSerializer.SerializeToUtf8Bytes(make(), Container.Json)), Container.Json)!;

    private static Classes ScanClasses(Packages packages)
    {
        var models = new ConcurrentBag<ModelItem>();
        var sequences = new ConcurrentBag<SequenceItem>();
        var anims = new ConcurrentBag<string>();
        Parallel.ForEach(packages.Provider.Files.Values.Where(f => f.Extension == "uasset"), f =>
        {
            try
            {
                var names = packages.ClassNames(f);
                // An animation package can carry a small helper mesh; it is still an animation.
                if (names.Contains("AnimSequence")) anims.Add(f.Path);
                else if (names.Contains("SkeletalMesh")) models.Add(new ModelItem(f.Path, f.NameWithoutExtension, "skeletal", f.Size));
                else if (names.Contains("StaticMesh")) models.Add(new ModelItem(f.Path, f.NameWithoutExtension, "static", f.Size));
                if (names.Contains("LevelSequence")) sequences.Add(new SequenceItem(f.Path, f.NameWithoutExtension, f.Size));
            }
            // A damaged package must not hide the others.
            catch (Exception) { }
        });
        return new Classes(models.OrderBy(m => m.Path, StringComparer.OrdinalIgnoreCase).ToList(),
            sequences.OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList(), anims.Order(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static List<AnimItem> ScanAnims(Packages packages, IEnumerable<string> paths)
    {
        var items = new ConcurrentBag<AnimItem>();
        Parallel.ForEach(paths, path =>
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(path);
            try
            {
                var s = packages.First<UAnimSequence>(path);
                items.Add(s == null
                    ? new AnimItem(path, name, 0, 0, "none", null, "unreadable")
                    : new AnimItem(path, name, s.SequenceLength, s.NumFrames, AnimRules.Additive(s.AdditiveAnimType), Packages.ObjectPath(s.Skeleton)));
            }
            catch (Exception e) { items.Add(new AnimItem(path, name, 0, 0, "none", null, e.GetType().Name)); }
        });
        return items.OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The model's skeleton and the skeletons it declares as compatible.</summary>
    public IReadOnlySet<string> Skeletons(FPackageIndex? skeleton)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Packages.ObjectPath(skeleton) is not { } own) return result;
        result.Add(own);
        if (skeleton!.TryLoad(out var o) && o is USkeleton s)
            foreach (var other in s.GetOrDefault<FSoftObjectPath[]>("CompatibleSkeletons", []))
                if (!other.AssetPathName.IsNone) result.Add(other.AssetPathName.Text);
        return result;
    }
}
