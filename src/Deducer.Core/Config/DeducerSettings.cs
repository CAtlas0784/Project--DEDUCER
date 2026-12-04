using System.Text.Json;
using System.Text.Json.Nodes;

namespace Deducer.Core.Config;

public sealed class ConfigException(string message) : Exception(message);

/// <summary>The archive key. It never appears in ToString, JSON or error messages.</summary>
public sealed class ArchiveKey
{
    private readonly string _hex;
    private ArchiveKey(string hex) => _hex = hex;

    public static ArchiveKey Parse(string text)
    {
        var hex = text.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        if (hex.Length != 64 || !hex.All(char.IsAsciiHexDigit))
            throw new ConfigException("the AES key must be 64 hexadecimal digits");
        return new ArchiveKey(hex);
    }

    internal string Reveal() => "0x" + _hex;
    public override string ToString() => "(hidden)";
}

public sealed record SettingsView(string Language, string OutputDir, string CacheDir, long CacheBytes);

public sealed record SettingsUpdate(string? Language = null, string? OutputDir = null, string? CacheDir = null);

/// <summary>What the first-run screen shows. The key itself is never sent back, only whether one is set.</summary>
public sealed record SetupView(string GameDir, bool GameFound, bool KeySet, string KeyFrom, string AudioDecoder, bool DecoderFound);

/// <param name="AesKey">Null or empty keeps the key already in the file.</param>
public sealed record SetupChange(string? GameDir = null, string? AesKey = null, string? KeyFrom = null, string? AudioDecoder = null);

public sealed class DeducerSettings
{
    private static readonly string[] DefaultGameDirs =
    [
        @"C:\Program Files\SilverPalaceLauncherGlobalXq\Silver Palace",
        @"C:\Program Files\SilverPalaceLauncherGlobal\Silver Palace",
    ];
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly string _root;
    private readonly string _file;

    public string GameDir { get; private set; } = "";
    public string OutputDir { get; private set; } = "";
    public string CacheDir { get; private set; } = "";
    public string Language { get; private set; } = "th";
    /// <summary>vgmstream-cli, for game audio. Null when none is set up; only sound stops working then.</summary>
    public string? AudioDecoder { get; private set; }
    internal ArchiveKey Key { get; private set; } = null!;

    private DeducerSettings(string root)
    {
        _root = Path.GetFullPath(root);
        _file = Path.Combine(_root, "config", "settings.json");
    }

    /// <param name="root">Project or app folder that holds <c>config/settings.json</c>.</param>
    public static DeducerSettings Load(string root, Func<string, string?>? env = null)
    {
        var s = new DeducerSettings(root);
        var json = s.ReadFile();
        s.GameDir = FindGame(Text(json, "game_dir"));
        s.Apply(Text(json, "output_dir"), Text(json, "cache_dir"), Text(json, "language"));
        var key = NonEmpty((env ?? Environment.GetEnvironmentVariable)("DEDUCER_AES_KEY"))
                  ?? Text(json, "aes_key")
                  ?? BorrowedKey(Text(json, "key_from"));
        if (key == null) throw new ConfigException("no AES key: set DEDUCER_AES_KEY, or aes_key / key_from in config/settings.json");
        s.Key = ArchiveKey.Parse(key);
        s.AudioDecoder = FindDecoder(Text(json, "audio_decoder"), Text(json, "key_from"));
        return s;
    }

    /// <summary>The values the first-run screen asks for, read from the file without opening the game.</summary>
    public static SetupView Setup(string root)
    {
        var json = new DeducerSettings(root).ReadFile();
        var game = Text(json, "game_dir");
        var found = TryFindGame(game);
        var decoder = Text(json, "audio_decoder") ?? "";
        return new SetupView(found ?? game ?? "", found != null, Text(json, "aes_key") != null || Text(json, "key_from") != null,
            Text(json, "key_from") ?? "", decoder, decoder != "" && File.Exists(decoder));
    }

    /// <summary>Checks and writes the first-run values; other values in the file stay as they are.</summary>
    public static void SaveSetup(string root, SetupChange change)
    {
        var settings = new DeducerSettings(root);
        var json = settings.ReadFile();
        if (NonEmpty(change.GameDir) is { } game)
            json["game_dir"] = TryFindGame(game.Trim().Trim('"')) ?? throw new ConfigException("that folder does not hold Silver Palace: pick the folder that has SilverPalace inside");
        if (NonEmpty(change.AesKey) is { } key)
        {
            ArchiveKey.Parse(key);
            json["aes_key"] = key.Trim();
        }
        if (change.KeyFrom != null) json["key_from"] = change.KeyFrom.Trim().Trim('"');
        if (change.AudioDecoder != null)
        {
            var decoder = change.AudioDecoder.Trim().Trim('"');
            if (decoder != "" && !File.Exists(decoder)) throw new ConfigException("vgmstream-cli.exe was not found at that path");
            json["audio_decoder"] = decoder;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(settings._file)!);
        File.WriteAllText(settings._file, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public SettingsView View() => new(Language, OutputDir, CacheDir, FolderSize(CacheDir));

    /// <summary>Changes the user-facing settings and keeps every other value in the file as it is.</summary>
    public SettingsView Update(SettingsUpdate change)
    {
        var json = ReadFile();
        Apply(change.OutputDir ?? OutputDir, change.CacheDir ?? CacheDir, change.Language ?? Language);
        if (change.Language != null) json["language"] = Language;
        if (change.OutputDir != null) json["output_dir"] = change.OutputDir;
        if (change.CacheDir != null) json["cache_dir"] = change.CacheDir;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return View();
    }

    private void Apply(string? output, string? cache, string? language)
    {
        var o = Path.GetFullPath(NonEmpty(output) ?? "output", _root);
        var c = Path.GetFullPath(NonEmpty(cache) ?? "cache", _root);
        var lang = NonEmpty(language) ?? "th";
        if (lang is not ("th" or "en")) throw new ConfigException("language must be th or en");
        PathGuard.RequireOutside(o, GameDir, "output_dir");
        PathGuard.RequireOutside(c, GameDir, "cache_dir");
        (OutputDir, CacheDir, Language) = (o, c, lang);
    }

    private JsonObject ReadFile()
    {
        if (!File.Exists(_file)) return new JsonObject();
        try { return JsonNode.Parse(File.ReadAllText(_file), null, Lenient) as JsonObject ?? new JsonObject(); }
        // JsonException messages can quote file contents, so it is not passed on.
        catch (JsonException) { throw new ConfigException("config/settings.json is not valid JSON"); }
    }

    private static string? BorrowedKey(string? source)
    {
        if (source == null) return null;
        try { return Text((JsonNode.Parse(File.ReadAllText(source), null, Lenient) as JsonObject)?["aes_keys"] as JsonObject, "SilverPalace"); }
        catch (JsonException) { throw new ConfigException("key_from is not valid JSON"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ConfigException("key_from cannot be read"); }
    }

    /// <summary>
    /// <c>audio_decoder</c>, or the decoder of the tool <c>key_from</c> belongs to. That tool keeps its path relative
    /// to its own folder, one level above its <c>config</c> folder.
    /// </summary>
    private static string? FindDecoder(string? configured, string? keyFrom)
    {
        if (configured != null) return File.Exists(configured) ? Path.GetFullPath(configured) : null;
        if (keyFrom == null) return null;
        try
        {
            var borrowed = Text(JsonNode.Parse(File.ReadAllText(keyFrom), null, Lenient) as JsonObject, "decoder_path");
            if (borrowed == null) return null;
            var toolRoot = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(keyFrom))) ?? "";
            var file = Path.GetFullPath(borrowed, toolRoot);
            return File.Exists(file) ? file : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    private static string FindGame(string? configured) =>
        TryFindGame(configured) ?? throw new ConfigException("Silver Palace was not found: set game_dir in config/settings.json");

    /// <summary>The configured folder, or the launcher's usual folders when none is set; null when none holds the game.</summary>
    private static string? TryFindGame(string? configured)
    {
        foreach (var dir in configured != null ? [configured] : DefaultGameDirs)
            if (Directory.Exists(Path.Combine(dir, "SilverPalace", "Content", "Paks"))) return Path.GetFullPath(dir);
        return null;
    }

    private static string? Text(JsonObject? json, string name) =>
        json?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? NonEmpty(s) : null;

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static long FolderSize(string dir) =>
        Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
}
