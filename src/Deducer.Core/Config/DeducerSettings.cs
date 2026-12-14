using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Deducer.Core.Archives;
using Microsoft.Win32;

namespace Deducer.Core.Config;

public sealed class ConfigException(string message) : Exception(message);

/// <summary>The archive key. It never appears in ToString, JSON or error messages.</summary>
public sealed class ArchiveKey
{
    private readonly string _hex;
    private ArchiveKey(string hex) => _hex = hex;

    public static ArchiveKey Parse(string text)
    {
        if (!TryParse(text, out var key) || key == null)
            throw new ConfigException("the AES key must be 64 hexadecimal digits");
        return key;
    }

    public static bool TryParse(string? text, out ArchiveKey? key)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var hex = text.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        if (hex.Length != 64 || !hex.All(char.IsAsciiHexDigit)) return false;
        key = new ArchiveKey(hex);
        return true;
    }

    internal string Reveal() => "0x" + _hex;
    public override string ToString() => "(hidden)";
}

public sealed record GameInstallCandidate(string Path, string Source, string? Version, bool Valid);

public sealed record SettingsView(
    string Language,
    string OutputDir,
    string CacheDir,
    long CacheBytes,
    string GameDir = "",
    bool AutoProcessOnLaunch = true,
    bool AutoExtractAllOnLaunch = false,
    int MaxConcurrency = 0,
    string AudioDecoder = "",
    string UnrealEnginePath = "",
    string UnrealProjectPath = "",
    string PreferredRenderer = "",
    int DefaultRenderWidth = 1280,
    int DefaultRenderHeight = 720,
    int DefaultRenderSamples = 24,
    int RenderTimeoutSeconds = 240,
    string BlenderPath = "");

public sealed record SettingsUpdate(
    string? Language = null,
    string? OutputDir = null,
    string? CacheDir = null,
    string? GameDir = null,
    bool? AutoProcessOnLaunch = null,
    bool? AutoExtractAllOnLaunch = null,
    int? MaxConcurrency = null,
    string? AudioDecoder = null,
    string? UnrealEnginePath = null,
    string? UnrealProjectPath = null,
    string? PreferredRenderer = null,
    int? DefaultRenderWidth = null,
    int? DefaultRenderHeight = null,
    int? DefaultRenderSamples = null,
    int? RenderTimeoutSeconds = null,
    string? BlenderPath = null);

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
        @"C:\Program Files (x86)\SilverPalaceLauncherGlobalXq\Silver Palace",
        @"C:\Program Files (x86)\SilverPalaceLauncherGlobal\Silver Palace",
        @"D:\Silver Palace",
        @"D:\Games\Silver Palace",
    ];
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly string _root;
    private readonly string _file;

    public string Root => _root;
    public string GameDir { get; private set; } = "";
    public string GameDirSource { get; private set; } = "";
    public string OutputDir { get; private set; } = "";
    public string CacheDir { get; private set; } = "";
    public string Language { get; private set; } = "th";
    public bool AutoProcessOnLaunch { get; private set; } = true;
    public bool AutoExtractAllOnLaunch { get; private set; }
    public int MaxConcurrency { get; private set; }
    /// <summary>vgmstream-cli, for game audio. Null when none is set up; only sound stops working then.</summary>
    public string? AudioDecoder { get; private set; }
    public string UnrealEnginePath { get; private set; } = "";
    public string UnrealProjectPath { get; private set; } = "";
    public string BlenderPath { get; private set; } = "";
    public string PreferredRenderer { get; private set; } = "";
    /// <summary>
    /// A web page that lists AES keys in FModel's format (<c>mainKey</c> and <c>dynamicKeys</c> of guid and key). Empty turns it
    /// off. A key from it is used only when it opens a container of the selected game, so keys of another build change nothing.
    /// </summary>
    public string KeyEndpoint { get; private set; } = DefaultKeyEndpoint;
    public const string DefaultKeyEndpoint = "https://formagGinoo.github.io/silverpalace-keys/keys.json";
    public int DefaultRenderWidth { get; private set; } = 1280;
    public int DefaultRenderHeight { get; private set; } = 720;
    public int DefaultRenderSamples { get; private set; } = 24;
    public int RenderTimeoutSeconds { get; private set; } = 240;
    public string? KeyFromPath { get; private set; }
    internal ArchiveKey? KeyOrNull { get; private set; }
    internal ArchiveKey Key => KeyOrNull!;
    public bool HasPrimaryKey => KeyOrNull != null;

    private DeducerSettings(string root)
    {
        _root = Path.GetFullPath(root);
        _file = Path.Combine(_root, "config", "settings.json");
    }

    /// <summary>Strict loader kept compatible with existing CLI/tests: requires valid game_dir and primary AES key.</summary>
    public static DeducerSettings Load(string root, Func<string, string?>? env = null)
    {
        var s = LoadOptional(root, env, strictKeyFromErrors: true);
        if (string.IsNullOrEmpty(s.GameDir))
            throw new ConfigException("Silver Palace was not found: set game_dir in config/settings.json");
        if (s.KeyOrNull == null)
            throw new ConfigException("no AES key: set DEDUCER_AES_KEY, or aes_key / key_from in config/settings.json");
        return s;
    }

    /// <summary>Non-blocking loader for beginner-friendly startup: returns valid settings even when game_dir or key is not set yet.</summary>
    public static DeducerSettings LoadOptional(string root, Func<string, string?>? env = null, bool strictKeyFromErrors = false)
    {
        var s = new DeducerSettings(root);
        var json = s.ReadFile();
        var (detectedDir, source) = ResolveGameDir(Text(json, "game_dir"));
        s.GameDir = detectedDir;
        s.GameDirSource = source;
        s.Apply(
            Text(json, "output_dir"),
            Text(json, "cache_dir"),
            Text(json, "language"),
            Bool(json, "auto_process_on_launch", true),
            Bool(json, "auto_extract_all_on_launch", false),
            Int(json, "max_concurrency", 0));

        var keyFrom = Text(json, "key_from");
        s.KeyFromPath = keyFrom;

        var keyText = NonEmpty((env ?? Environment.GetEnvironmentVariable)("DEDUCER_AES_KEY"))
                      ?? Text(json, "aes_key");
        if (keyText == null && keyFrom != null)
        {
            if (strictKeyFromErrors) keyText = BorrowedKey(keyFrom);
            else
            {
                try { keyText = BorrowedKey(keyFrom); }
                catch (ConfigException) { }
            }
        }
        if (keyText != null) s.KeyOrNull = ArchiveKey.Parse(keyText);
        s.AudioDecoder = FindDecoder(Text(json, "audio_decoder"), keyFrom, s._root);
        s.UnrealEnginePath = Text(json, "unreal_engine_path") ?? "";
        s.UnrealProjectPath = Text(json, "unreal_project_path") ?? "";
        s.BlenderPath = Text(json, "blender_path") ?? "";
        s.PreferredRenderer = Text(json, "preferred_renderer") ?? "";
        // Missing: the default page. Present and empty: the user turned it off. Test runs set DEDUCER_NO_DEFAULT_KEY_ENDPOINT
        // so that no test asks the network for keys (a page the user names in settings is still used).
        s.KeyEndpoint = json.ContainsKey("key_endpoint") ? Text(json, "key_endpoint") ?? ""
            : Environment.GetEnvironmentVariable("DEDUCER_NO_DEFAULT_KEY_ENDPOINT") == "1" ? "" : DefaultKeyEndpoint;
        s.DefaultRenderWidth = Math.Clamp(Int(json, "default_render_width", 1280), 320, 3840);
        s.DefaultRenderHeight = Math.Clamp(Int(json, "default_render_height", 720), 240, 2160);
        s.DefaultRenderSamples = Math.Clamp(Int(json, "default_render_samples", 24), 4, 256);
        s.RenderTimeoutSeconds = Math.Clamp(Int(json, "render_timeout_seconds", 240), 30, 1800);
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

    public SettingsView View() => new(
        Language, OutputDir, CacheDir, FolderSize(CacheDir), GameDir,
        AutoProcessOnLaunch, AutoExtractAllOnLaunch, MaxConcurrency, AudioDecoder ?? "",
        UnrealEnginePath, UnrealProjectPath, PreferredRenderer,
        DefaultRenderWidth, DefaultRenderHeight, DefaultRenderSamples, RenderTimeoutSeconds,
        BlenderPath);

    /// <summary>Changes the user-facing settings and keeps every other value in the file as it is.</summary>
    public SettingsView Update(SettingsUpdate change)
    {
        var json = ReadFile();
        var nextGameDir = GameDir;
        var nextSource = GameDirSource;
        if (change.GameDir != null)
        {
            if (string.IsNullOrWhiteSpace(change.GameDir))
            {
                nextGameDir = "";
                nextSource = "";
            }
            else
            {
                var normalized = NormalizeGameDir(change.GameDir)
                    ?? throw new ConfigException("Selected folder does not contain SilverPalace/Content/Paks");
                nextGameDir = normalized;
                nextSource = "UserSelected";
            }
        }

        Apply(
            change.OutputDir ?? OutputDir,
            change.CacheDir ?? CacheDir,
            change.Language ?? Language,
            change.AutoProcessOnLaunch ?? AutoProcessOnLaunch,
            change.AutoExtractAllOnLaunch ?? AutoExtractAllOnLaunch,
            change.MaxConcurrency ?? MaxConcurrency,
            nextGameDir);
        GameDir = nextGameDir;
        GameDirSource = nextSource;

        if (change.AudioDecoder != null)
        {
            var decoder = change.AudioDecoder.Trim().Trim('"');
            if (decoder != "" && !File.Exists(decoder))
                throw new ConfigException("vgmstream-cli.exe was not found at that path");
            AudioDecoder = FindDecoder(NonEmpty(decoder), Text(json, "key_from"), _root);
            json["audio_decoder"] = decoder;
        }

        if (change.BlenderPath != null)
        {
            var bp = change.BlenderPath.Trim().Trim('"');
            if (bp != "" && !File.Exists(bp))
                throw new ConfigException("blender.exe was not found at that path");
            BlenderPath = bp;
            json["blender_path"] = bp;
        }

        if (change.UnrealEnginePath != null) UnrealEnginePath = change.UnrealEnginePath.Trim().Trim('"');
        if (change.UnrealProjectPath != null) UnrealProjectPath = change.UnrealProjectPath.Trim().Trim('"');
        if (change.PreferredRenderer != null) PreferredRenderer = change.PreferredRenderer.Trim();
        if (change.DefaultRenderWidth.HasValue) DefaultRenderWidth = Math.Clamp(change.DefaultRenderWidth.Value, 320, 3840);
        if (change.DefaultRenderHeight.HasValue) DefaultRenderHeight = Math.Clamp(change.DefaultRenderHeight.Value, 240, 2160);
        if (change.DefaultRenderSamples.HasValue) DefaultRenderSamples = Math.Clamp(change.DefaultRenderSamples.Value, 4, 256);
        if (change.RenderTimeoutSeconds.HasValue) RenderTimeoutSeconds = Math.Clamp(change.RenderTimeoutSeconds.Value, 30, 1800);

        if (change.Language != null) json["language"] = Language;
        if (change.OutputDir != null) json["output_dir"] = change.OutputDir;
        if (change.CacheDir != null) json["cache_dir"] = change.CacheDir;
        if (change.GameDir != null) json["game_dir"] = GameDir;
        if (change.AutoProcessOnLaunch.HasValue) json["auto_process_on_launch"] = AutoProcessOnLaunch;
        if (change.AutoExtractAllOnLaunch.HasValue) json["auto_extract_all_on_launch"] = AutoExtractAllOnLaunch;
        if (change.MaxConcurrency.HasValue) json["max_concurrency"] = MaxConcurrency;
        if (change.UnrealEnginePath != null) json["unreal_engine_path"] = UnrealEnginePath;
        if (change.UnrealProjectPath != null) json["unreal_project_path"] = UnrealProjectPath;
        if (change.PreferredRenderer != null) json["preferred_renderer"] = PreferredRenderer;
        if (change.DefaultRenderWidth.HasValue) json["default_render_width"] = DefaultRenderWidth;
        if (change.DefaultRenderHeight.HasValue) json["default_render_height"] = DefaultRenderHeight;
        if (change.DefaultRenderSamples.HasValue) json["default_render_samples"] = DefaultRenderSamples;
        if (change.RenderTimeoutSeconds.HasValue) json["render_timeout_seconds"] = RenderTimeoutSeconds;

        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var tmp = $"{_file}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, _file, true);
        return View();
    }

    private void Apply(string? output, string? cache, string? language, bool autoProcess, bool autoExtractAll, int maxConcurrency, string? gameDirOverride = null)
    {
        var o = Path.GetFullPath(NonEmpty(output) ?? "output", _root);
        var c = Path.GetFullPath(NonEmpty(cache) ?? "cache", _root);
        var lang = NonEmpty(language) ?? "th";
        if (lang is not ("th" or "en")) throw new ConfigException("language must be th or en");
        var g = gameDirOverride ?? GameDir;
        if (!string.IsNullOrEmpty(g))
        {
            PathGuard.RequireOutside(o, g, "output_dir");
            PathGuard.RequireOutside(c, g, "cache_dir");
        }
        (OutputDir, CacheDir, Language, AutoProcessOnLaunch, AutoExtractAllOnLaunch, MaxConcurrency) =
            (o, c, lang, autoProcess, autoExtractAll, Math.Clamp(maxConcurrency, 0, 32));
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

    private static string? FindDecoder(string? configured, string? keyFrom, string? root = null)
    {
        if (configured != null) return File.Exists(configured) ? Path.GetFullPath(configured) : null;
        if (!string.IsNullOrEmpty(root))
        {
            var localExe = Path.Combine(root, "tools", "vgmstream", "vgmstream-cli.exe");
            if (File.Exists(localExe)) return localExe;
        }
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

    public static string? NormalizeGameDir(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            if (Directory.Exists(Path.Combine(full, "SilverPalace", "Content", "Paks")))
                return full;
            if (Path.GetFileName(full).Equals("SilverPalace", StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(Path.Combine(full, "Content", "Paks")))
                return Path.GetDirectoryName(full);
            if (Directory.Exists(Path.Combine(full, "Silver Palace", "SilverPalace", "Content", "Paks")))
                return Path.Combine(full, "Silver Palace");
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public static IReadOnlyList<GameInstallCandidate> DiscoverInstallations(string? configured)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<GameInstallCandidate>();

        void Probe(string? rawPath, string source)
        {
            var norm = NormalizeGameDir(rawPath);
            if (norm != null && seen.Add(norm))
                list.Add(new GameInstallCandidate(norm, source, ReadVersionFromGameDir(norm), true));
        }

        if (!string.IsNullOrWhiteSpace(configured))
            Probe(configured, "SavedSetting");

        if (OperatingSystem.IsWindows())
        {
            foreach (var (regPath, regSource) in ProbeWindowsUninstallRegistry())
            {
                Probe(regPath, regSource);
                Probe(Path.Combine(regPath, "Silver Palace"), regSource);
                if (Path.GetDirectoryName(regPath) is { } parent)
                    Probe(Path.Combine(parent, "Silver Palace"), regSource);
                foreach (var fromCfg in ProbeLauncherConfigs(regPath))
                    Probe(fromCfg, $"{regSource} (Launcher Config)");
            }
        }

        foreach (var dir in DefaultGameDirs)
            Probe(dir, "StandardDirectory");

        return list;
    }

    private static (string Dir, string Source) ResolveGameDir(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var norm = NormalizeGameDir(configured);
            return norm != null ? (norm, "SavedSetting") : ("", "");
        }
        var found = DiscoverInstallations(null).FirstOrDefault();
        return found != null ? (found.Path, found.Source) : ("", "");
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<(string Path, string Source)> ProbeWindowsUninstallRegistry()
    {
        var results = new List<(string, string)>();
        string[] roots =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        ];
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var sub in roots)
            {
                try
                {
                    using var key = hive.OpenSubKey(sub);
                    if (key == null) continue;
                    foreach (var name in key.GetSubKeyNames())
                    {
                        using var app = key.OpenSubKey(name);
                        var display = app?.GetValue("DisplayName") as string ?? "";
                        var install = app?.GetValue("InstallLocation") as string;
                        if (string.IsNullOrWhiteSpace(install)) continue;
                        if (display.Contains("Silver", StringComparison.OrdinalIgnoreCase) ||
                            install.Contains("SilverPalace", StringComparison.OrdinalIgnoreCase))
                            results.Add((install, $"WindowsRegistry ({display})"));
                    }
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        return results;
    }

    private static IEnumerable<string> ProbeLauncherConfigs(string launcherDir)
    {
        var results = new List<string>();
        if (!Directory.Exists(launcherDir)) return results;
        try
        {
            foreach (var file in Directory.EnumerateFiles(launcherDir, "*.json", SearchOption.TopDirectoryOnly).Take(10))
            {
                if (new FileInfo(file).Length > 256 * 1024) continue;
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(file), null, Lenient) is not JsonObject obj) continue;
                    foreach (var key in new[] { "game_dir", "gameDir", "gameInstallPath", "installPath", "gamePath", "GamePath" })
                        if (Text(obj, key) is { } p) results.Add(p);
                }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return results;
    }

    internal static string? ReadVersionFromGameDir(string gameDir)
    {
        try
        {
            static string? FirstVersion(string file) =>
                File.Exists(file) && Regex.Match(File.ReadAllText(file), @"\d+(?:\.\d+){2,}") is { Success: true } m ? m.Value : null;

            if (FirstVersion(Path.Combine(gameDir, "SilverPalace", "Saved", "Version", "Version.txt")) is { } savedVer)
                return savedVer;

            var persistentPaks = Path.Combine(gameDir, "SilverPalace", "Saved", "PersistentDownloadDir", "Paks");
            if (Directory.Exists(persistentPaks))
            {
                var best = Directory.EnumerateDirectories(persistentPaks)
                    .Select(d => CopyRules.VersionOf(Path.GetFileName(d)))
                    .Where(v => !string.IsNullOrEmpty(v))
                    .OrderByDescending(v => Version.TryParse(v, out var parsed) ? parsed : new Version(0, 0, 0, 0))
                    .ThenByDescending(v => v, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (!string.IsNullOrEmpty(best)) return best;
            }

            if (FirstVersion(Path.Combine(gameDir, "SilverPalace", "Content", "Paks", "version.txt")) is { } pakVer)
                return pakVer;

            if (FirstVersion(Path.Combine(gameDir, "SDKGamedata", "Version", "game.conf.dat")) is { } sdkVer)
                return sdkVer;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static string FindGame(string? configured) =>
        TryFindGame(configured) ?? throw new ConfigException("Silver Palace was not found: set game_dir in config/settings.json");

    /// <summary>The configured folder, or the launcher's usual folders when none is set; null when none holds the game.</summary>
    private static string? TryFindGame(string? configured)
    {
        foreach (var dir in configured != null ? [configured] : DefaultGameDirs)
            if (NormalizeGameDir(dir) is { } found) return found;
        return null;
    }

    private static string? Text(JsonObject? json, string name) =>
        json?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? NonEmpty(s) : null;

    private static bool Bool(JsonObject? json, string name, bool fallback) =>
        json?[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    private static int Int(JsonObject? json, string name, int fallback) =>
        json?[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : fallback;

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static long FolderSize(string dir) =>
        Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
}
