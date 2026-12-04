using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Deducer.Core.Config;

namespace Deducer.Core.Poses;

public sealed record PoseInfo(string Model, string Name, DateTimeOffset Saved);

/// <summary>Saved poses under <c>output/poses</c>. File names are hashes, so any model path or pose name is safe.</summary>
public sealed class PoseStore(DeducerSettings settings)
{
    private sealed record Stored(string Model, string Name, DateTimeOffset Saved, JsonElement Pose);

    private string Folder
    {
        get
        {
            PathGuard.RequireOutside(settings.OutputDir, settings.GameDir, "output_dir");
            return Path.Combine(settings.OutputDir, "poses");
        }
    }

    public IReadOnlyList<PoseInfo> List(string? model = null) => !Directory.Exists(Folder) ? [] :
        Directory.EnumerateFiles(Folder, "*.json").Select(Read).OfType<Stored>()
            .Where(p => model == null || p.Model.Equals(model, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new PoseInfo(p.Model, p.Name, p.Saved)).ToArray();

    public JsonElement? Get(string model, string name) => Read(FileFor(model, name))?.Pose;

    public PoseInfo Put(string model, string name, JsonElement pose)
    {
        if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(name)) throw new ArgumentException("model and name are required");
        var stored = new Stored(model, name, DateTimeOffset.UtcNow, pose);
        Directory.CreateDirectory(Folder);
        var file = FileFor(model, name);
        // Written beside the target first, so a crash cannot leave half a pose.
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(stored));
        File.Move(file + ".tmp", file, true);
        return new PoseInfo(model, name, stored.Saved);
    }

    public bool Delete(string model, string name)
    {
        var file = FileFor(model, name);
        if (!File.Exists(file)) return false;
        File.Delete(file);
        return true;
    }

    private string FileFor(string model, string name)
    {
        var id = SHA256.HashData(Encoding.UTF8.GetBytes(model.ToLowerInvariant() + "\0" + name));
        return Path.Combine(Folder, Convert.ToHexStringLower(id)[..40] + ".json");
    }

    private static Stored? Read(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Stored>(File.ReadAllText(file)) : null; }
        catch (JsonException) { return null; }
    }
}
