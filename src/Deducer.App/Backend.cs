using System.Text;
using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Audio;
using Deducer.Core.Config;
using Deducer.Core.Tables;
using Deducer.Core.Video;
using Deducer.Media;

namespace Deducer.App;

/// <summary>Answers every <c>api/</c> route. The game is opened once, in the background.</summary>
internal sealed class Backend : IDisposable
{
    private sealed record ExportRequest(string[]? Paths, string Kind, string? Anim = null);
    private sealed record LanguageChange(string? Language);
    private sealed record RevealRequest(string? Path);

    private readonly string _root;
    private volatile Task<GameServices> _services;

    public Backend(string root)
    {
        _root = root;
        _services = Open();
    }

    private Task<GameServices> Open()
    {
        var services = Task.Run(() => GameServices.Open(_root));
        // The first scan of a game version takes a while, so it starts before anyone opens the page.
        services.ContinueWith(t => { t.Result.Media.Models(limit: 1); t.Result.Media.Anims(limit: 1); t.Result.Audio.Warm(); },
            TaskContinuationOptions.OnlyOnRanToCompletion);
        return services;
    }

    public async Task<Reply> Handle(Request request, string route)
    {
        if (route == "setup") return await Setup(request);
        GameServices services;
        try { services = await _services; }
        catch (Exception e)
        {
            return route == "status"
                // A missing or wrong setting is not a fault: the page shows the first-run screen for it.
                ? Reply.Json(new { ready = false, gameDir = "", version = "", counts = new Counts(0, 0, 0, 0, 0), error = e.Message, setup = e is ConfigException })
                : Reply.Error(503, e.Message);
        }
        try { return Run(services, request, route); }
        catch (VideoEncryptedException e) { return Reply.Json(new { error = e.Message, encrypted = true }, 422); }
        catch (FileNotFoundException e) { return Reply.Error(404, e.Message); }
        catch (AudioException e) { return Reply.Error(422, e.Message); }
        catch (Exception e) when (e is ArgumentException or ConfigException or JsonException) { return Reply.Error(400, e.Message); }
        catch (Exception e) when (e is TextureException or StaticMeshFormatException or SkeletalMeshException or AnimException or InvalidDataException)
        {
            return Reply.Error(422, e.Message);
        }
        catch (Exception e) { return Reply.Error(500, $"{e.GetType().Name}: {e.Message}"); }
    }

    /// <summary>
    /// <c>GET setup</c> reads the first-run values; <c>POST setup</c> saves them and opens the game again. Both work
    /// before the game is open, which is when they are needed.
    /// </summary>
    private async Task<Reply> Setup(Request request)
    {
        if (request.Method != "POST") return Reply.Json(DeducerSettings.Setup(_root));
        try
        {
            DeducerSettings.SaveSetup(_root, JsonSerializer.Deserialize<SetupChange>(request.Body, Reply.JsonOptions) ?? new SetupChange());
            await (_services = Open());
            return Reply.Json(new { ready = true });
        }
        catch (Exception e) when (e is ConfigException or JsonException) { return Reply.Json(new { ready = false, error = e.Message }); }
        catch (Exception e) { return Reply.Json(new { ready = false, error = $"{e.GetType().Name}: {e.Message}" }); }
    }

    private static Reply Run(GameServices s, Request request, string route)
    {
        string? Text(string name) => request.Query.GetValueOrDefault(name) is { Length: > 0 } v ? v : null;
        string Need(string name) => Text(name) ?? throw new ArgumentException($"missing parameter: {name}");
        int? Number(string name) => Text(name) is not { } v ? null : int.TryParse(v, out var n) && n >= 0 ? n : throw new ArgumentException($"not a number: {name}");
        T Body<T>() => JsonSerializer.Deserialize<T>(request.Body, Reply.JsonOptions) ?? throw new ArgumentException("missing body");
        var (q, offset, limit) = (Text("q"), Number("offset") ?? 0, Math.Min(Number("limit") ?? 200, 5000));

        switch (request.Method, route)
        {
            case ("GET", "status"):
                return Reply.Json(new { ready = true, gameDir = s.Library.GameDir, version = s.Library.Version, counts = s.Library.Counts });
            case ("GET", "files"): return Reply.Json(s.Library.Search(q, Text("ext"), Text("dir"), Number("patch"), offset, limit));
            case ("GET", "locked"):
                return Reply.Json(new { packs = s.Library.SearchLocked(q), knownNames = GameLibrary.KnownLockedNames(s.Settings.OutputDir, q, 0, 5000) });
            case ("GET", "raw"): return Reply.Bytes(s.Library.Read(Need("path"), Number("patch")));
            case ("POST", "export"):
                var export = Body<ExportRequest>();
                return Reply.Json(s.Export(export.Paths ?? [], export.Kind, export.Anim));

            case ("GET", "tables"): return Reply.Json(s.Tables.List(q, offset, limit));
            case ("GET", "table"): return Reply.Json(s.Tables.Page(Need("path"), Number("patch"), offset, limit, q));
            case ("GET", "text"): return Reply.Json(TextPage(s.Tables, Text("lang") ?? "th", q, offset, limit));
            case ("GET", "text/languages"): return Reply.Json(s.Tables.Languages.DistinctBy(l => l.Lang).OrderBy(l => l.Lang, StringComparer.Ordinal));
            case ("GET", "patches"): return Reply.Json(s.Patches.List());
            case ("GET", "patchdiff"): return Reply.Json(s.Patches.Diff(Need("path"), Number("patch") ?? throw new ArgumentException("missing parameter: patch")));
            case ("GET", "protocol/commands"): return Reply.Json(s.Protocol.Commands(q));
            case ("GET", "protocol/files"): return Reply.Json(s.Protocol.Files);
            case ("GET", "protocol/file"): return Reply.Bytes(Encoding.UTF8.GetBytes(s.Protocol.Text(Need("path"))), "text/plain; charset=utf-8");

            case ("GET", "models"): return Reply.Json(s.Media.Models(q, Text("kind"), offset, limit));
            case ("GET", "model"): return Reply.Bytes(s.Media.Model(Need("path")));
            case ("GET", "model/character"): return Reply.Json(s.Media.Character(Need("path")));
            case ("GET", "texture"): return Reply.Bytes(s.Media.Texture(Need("path"), Number("maxSize") ?? 0));
            case ("GET", "texture.png"): return Reply.Bytes(s.Media.TexturePng(Need("path"), Number("maxSize") ?? 0), "image/png");
            case ("GET", "anims"):
                var anims = s.Media.Anims(Text("model"), q, offset, limit);
                return Reply.Json(new { anims.Total, Items = anims.Items.Select(a => new { a.Path, a.Name, a.Duration, a.Frames, a.Additive, a.Skeleton, a.Error, Timeline = s.Timelines.ForAnim(a.Path) }) });
            case ("GET", "anim"): return Reply.Bytes(s.Media.Anim(Need("path")));
            case ("GET", "sequences"): return Reply.Json(s.Media.Sequences(q, offset, limit));
            case ("GET", "timelines"): return Reply.Json(s.Timelines.Page(q, Text("group"), Text("role"), Text("sound"), offset, limit));
            case ("GET", "sequence"): return Reply.Bytes(s.Media.Sequence(Need("path")), "application/json; charset=utf-8");
            case ("GET", "videos"): return Reply.Json(s.Videos.List());
            case ("GET", "video"): return Reply.Ranged(s.Videos.Webm(Need("path")), "video/webm", request.Range);

            case ("GET", "audio/status"): return Reply.Json(new { decoder = s.Audio.CanDecode, voices = s.Audio.Voices });
            case ("GET", "audio/events"): return Reply.Json(s.Audio.Events(q, offset, limit));
            case ("GET", "audio/voices"): return Reply.Json(s.Audio.VoiceLines(q, offset, limit));
            case ("GET", "audio/wav"): return Reply.Bytes(s.Audio.Wav(Need("path")), "audio/wav");
            case ("GET", "audio/cues") when Text("video") is { } video:
                return Reply.Json(s.Audio.VideoCues(video, Text("voice"), Text("text") ?? s.Settings.Language));
            case ("GET", "audio/cues"):
                var sequence = s.Library.Get(Need("path")).Path;
                var (start, fps, events) = s.Media.SequenceEvents(sequence);
                return Reply.Json(s.Audio.SequenceCues(sequence, events.Select(e => new SequenceEvent(e.Time, e.Id)).ToArray(), start, fps,
                    Text("voice"), Text("text") ?? s.Settings.Language));

            // A recorded timeline, sent in pieces because it can be hundreds of megabytes.
            case ("POST", "video"):
                return Reply.Json(new { path = s.Exporter.Append($"videos/{Need("name")}.mp4", request.Body, (Number("part") ?? 0) == 0) });
            case ("POST", "reveal"): Reveal(s.Settings.OutputDir, Body<RevealRequest>().Path); return Reply.Json(new { shown = true });

            case ("GET", "settings"): return Reply.Json(s.Settings.View());
            case ("PUT", "settings"): return Reply.Json(s.Settings.Update(new SettingsUpdate(Body<LanguageChange>().Language)));
            case ("POST", "cache/clear"): return Reply.Json(new { freedBytes = s.Media.ClearCache() + s.Audio.ClearCache() });

            case ("GET", "poses") when Text("name") is { } name:
                return s.Poses.Get(Need("model"), name) is { } pose ? Reply.Json(pose) : Reply.Error(404, "no such pose");
            case ("GET", "poses"): return Reply.Json(s.Poses.List(Text("model")));
            case ("PUT", "poses"): return Reply.Json(s.Poses.Put(Need("model"), Need("name"), Body<JsonElement>()));
            case ("DELETE", "poses"):
                return s.Poses.Delete(Need("model"), Need("name")) ? Reply.Json(new { deleted = true }) : Reply.Error(404, "no such pose");
        }
        return Reply.Error(404, $"no such route: {request.Method} {route}");
    }

    /// <summary>
    /// Opens Explorer at an exported file, or at the export folder. Only places inside that folder can be shown, so a
    /// page cannot make Explorer open anything else.
    /// </summary>
    private static void Reveal(string outputDir, string? path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDir));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(string.IsNullOrEmpty(path) ? root : path));
        if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("only files in the export folder can be shown");
        if (full == root) Directory.CreateDirectory(root);
        else if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException("the exported file is no longer there");
        // A Windows path cannot hold a quote, so quoting it is safe.
        var arguments = File.Exists(full) ? $"/select,\"{full}\"" : $"\"{full}\"";
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = false })?.Dispose();
    }

    private static object TextPage(TableService tables, string lang, string? q, int offset, int limit)
    {
        var page = tables.Text(lang, q, offset, limit);
        TableColumn Column(string name, string type) => new(name, type, false, "");
        return new { name = lang, schema = "", columns = new[] { Column("table", "string"), Column("id", "uint64"), Column("text", "string") }, total = page.Total, rows = page.Items };
    }

    public void Dispose()
    {
        if (_services.IsCompletedSuccessfully) _services.Result.Library.Dispose();
    }
}
