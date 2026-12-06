using System.Diagnostics;
using System.Text.RegularExpressions;
using Deducer.Core.Config;
using Microsoft.Win32;

namespace Deducer.Core.Tooling;

public sealed record ToolFixInfo(
    string Kind, // winget | download | browse | guide | builtin
    string? Url = null,
    string? WingetId = null,
    string? HintTh = null,
    string? HintEn = null);

public sealed record EnvironmentToolItem(
    string Id,
    string Name,
    string Status, // found | missing | outdated | misconfigured
    bool Required,
    string? FoundPath,
    string? Source,
    string? Version,
    string? RecommendedVersion,
    string UnlocksTh,
    string UnlocksEn,
    string Detail,
    ToolFixInfo Fix);

public sealed record EnvironmentCheckReport(
    bool WingetAvailable,
    IReadOnlyList<EnvironmentToolItem> Items);

public sealed record ToolLocateResult(
    string? Path,
    string? Source,
    bool ConfiguredMissing = false);

public sealed record BlenderProbeResult(
    string Status, // found | missing | outdated | misconfigured
    string? Path,
    string? Source,
    string? Version,
    string Detail);

public interface IToolProbeEnv
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    IEnumerable<string> EnumerateDirectories(string path, string searchPattern);
    string? GetEnvironmentVariable(string name);
    string? GetFolderPath(System.Environment.SpecialFolder folder);
    string? ReadRegistryValue(bool localMachine, string subKey, string valueName);
    IEnumerable<string> EnumerateRegistrySubKeyNames(bool localMachine, string subKey);
    string? RunProcessStdout(string exePath, string arguments, int timeoutMs);
    bool IsWindows();
}

public sealed class WindowsToolProbeEnv : IToolProbeEnv
{
    public static readonly WindowsToolProbeEnv Instance = new();

    public bool FileExists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);
    public bool DirectoryExists(string path) => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    public IEnumerable<string> EnumerateDirectories(string path, string searchPattern)
    {
        try
        {
            return Directory.Exists(path) ? Directory.EnumerateDirectories(path, searchPattern) : [];
        }
        catch
        {
            return [];
        }
    }

    public string? GetEnvironmentVariable(string name) => System.Environment.GetEnvironmentVariable(name);

    public string? GetFolderPath(System.Environment.SpecialFolder folder)
    {
        try { return System.Environment.GetFolderPath(folder); }
        catch { return null; }
    }

    public string? ReadRegistryValue(bool localMachine, string subKey, string valueName)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKey);
            return key?.GetValue(valueName) as string;
        }
        catch
        {
            return null;
        }
    }

    public IEnumerable<string> EnumerateRegistrySubKeyNames(bool localMachine, string subKey)
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            using var root = localMachine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.OpenSubKey(subKey);
            return key?.GetSubKeyNames() ?? [];
        }
        catch
        {
            return [];
        }
    }

    public string? RunProcessStdout(string exePath, string arguments, int timeoutMs)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo(exePath, arguments)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                }
            };
            if (!proc.Start()) return null;
            var stdout = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            return proc.ExitCode == 0 ? stdout : null;
        }
        catch
        {
            return null;
        }
    }

    public bool IsWindows() => OperatingSystem.IsWindows();
}

/// <summary>
/// Discovers external optional tools (Blender, vgmstream, Unreal Engine 5.4, winget) and renderer scripts
/// using a clear priority order, without mutating user or game files.
/// </summary>
public static partial class ToolLocator
{
    public static readonly Version MinBlenderVersion = new(4, 2);
    public const string RecommendedBlenderVersion = "5.3";

    [GeneratedRegex(@"Blender\s+(\d+\.\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex BlenderVersionRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)+)")]
    private static partial Regex DirVersionRegex();

    public static Version? ParseBlenderVersion(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var m = BlenderVersionRegex().Match(output);
        if (!m.Success) return null;
        return Version.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }

    public static bool HasWinget(IToolProbeEnv? env = null)
    {
        env ??= WindowsToolProbeEnv.Instance;
        return FindInPath("winget.exe", env) != null;
    }

    public static ToolLocateResult FindBlender(string? configuredPath, IToolProbeEnv? env = null)
    {
        env ??= WindowsToolProbeEnv.Instance;
        var configuredMissing = false;

        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var trimmed = configuredPath.Trim().Trim('"');
            if (env.FileExists(trimmed))
                return new ToolLocateResult(trimmed, "Settings (blender_path)");
            configuredMissing = true;
        }

        var envPath = env.GetEnvironmentVariable("DEDUCER_BLENDER_EXE")?.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(envPath) && env.FileExists(envPath))
            return new ToolLocateResult(envPath, "Env (DEDUCER_BLENDER_EXE)", configuredMissing);

        if (env.IsWindows())
        {
            foreach (var lm in new[] { true, false })
            {
                var installDir = env.ReadRegistryValue(lm, @"SOFTWARE\BlenderFoundation", "InstallPath")
                    ?? env.ReadRegistryValue(lm, @"SOFTWARE\BlenderFoundation", "CurrentVersionPath");
                if (!string.IsNullOrWhiteSpace(installDir))
                {
                    var exe = Path.Combine(installDir, "blender.exe");
                    if (env.FileExists(exe))
                        return new ToolLocateResult(exe, "Windows Registry (BlenderFoundation)", configuredMissing);
                }

                foreach (var uninstallRoot in new[]
                {
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                    @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                })
                {
                    foreach (var sub in env.EnumerateRegistrySubKeyNames(lm, uninstallRoot))
                    {
                        var keyPath = $@"{uninstallRoot}\{sub}";
                        var name = env.ReadRegistryValue(lm, keyPath, "DisplayName");
                        if (string.IsNullOrWhiteSpace(name) || !name.Contains("Blender", StringComparison.OrdinalIgnoreCase))
                            continue;
                        var loc = env.ReadRegistryValue(lm, keyPath, "InstallLocation");
                        if (!string.IsNullOrWhiteSpace(loc))
                        {
                            var exe = Path.Combine(loc.Trim().Trim('"'), "blender.exe");
                            if (env.FileExists(exe))
                                return new ToolLocateResult(exe, $"Windows Registry ({name})", configuredMissing);
                        }
                    }
                }
            }
        }

        // Scan Program Files\Blender Foundation\Blender * sorted by highest version first
        var pfCandidates = new List<(Version Ver, string Exe)>();
        foreach (var root in new[]
        {
            @"C:\Program Files\Blender Foundation",
            @"D:\Program Files\Blender Foundation",
        })
        {
            foreach (var dir in env.EnumerateDirectories(root, "Blender*"))
            {
                var exe = Path.Combine(dir, "blender.exe");
                if (!env.FileExists(exe)) continue;
                var dirName = Path.GetFileName(dir);
                var m = DirVersionRegex().Match(dirName);
                var ver = m.Success && Version.TryParse(m.Groups[1].Value, out var parsed)
                    ? parsed
                    : new Version(0, 0);
                pfCandidates.Add((ver, exe));
            }
        }
        var bestPf = pfCandidates.OrderByDescending(c => c.Ver).FirstOrDefault();
        if (!string.IsNullOrEmpty(bestPf.Exe))
            return new ToolLocateResult(bestPf.Exe, "Program Files (Blender Foundation)", configuredMissing);

        // Steam & per-user %LOCALAPPDATA%\Programs
        var localAppData = env.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        var extraCandidates = new List<(string Path, string Source)>
        {
            (@"C:\Program Files (x86)\Steam\steamapps\common\Blender\blender.exe", "Steam"),
            (@"D:\SteamLibrary\steamapps\common\Blender\blender.exe", "Steam"),
        };
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            foreach (var dir in env.EnumerateDirectories(Path.Combine(localAppData, "Programs", "Blender Foundation"), "Blender*"))
                extraCandidates.Add((Path.Combine(dir, "blender.exe"), "LocalAppData"));
            extraCandidates.Add((Path.Combine(localAppData, "Programs", "Blender", "blender.exe"), "LocalAppData"));
        }

        foreach (var (candidate, source) in extraCandidates)
        {
            if (env.FileExists(candidate))
                return new ToolLocateResult(candidate, source, configuredMissing);
        }

        var pathExe = FindInPath("blender.exe", env);
        if (pathExe != null)
            return new ToolLocateResult(pathExe, "PATH", configuredMissing);

        return new ToolLocateResult(null, null, configuredMissing);
    }

    public static BlenderProbeResult ProbeBlender(string? configuredPath, IToolProbeEnv? env = null)
    {
        env ??= WindowsToolProbeEnv.Instance;
        var loc = FindBlender(configuredPath, env);
        if (loc.Path == null)
        {
            if (loc.ConfiguredMissing)
                return new BlenderProbeResult("misconfigured", null, null, null,
                    $"Configured blender_path was not found: {configuredPath}");
            return new BlenderProbeResult("missing", null, null, null,
                "Blender 4.2+ (recommended 5.3) executable not found.");
        }

        var stdout = env.RunProcessStdout(loc.Path, "--version", 4000);
        var ver = ParseBlenderVersion(stdout);
        if (ver != null && ver < MinBlenderVersion)
        {
            return new BlenderProbeResult("outdated", loc.Path, loc.Source, ver.ToString(),
                $"Blender {ver} at {loc.Path} is older than required 4.2+ (recommended {RecommendedBlenderVersion}).");
        }

        var verStr = ver?.ToString();
        var detail = verStr != null
            ? $"Blender {verStr} ready ({loc.Path})."
            : $"Blender ready ({loc.Path}).";
        return new BlenderProbeResult("found", loc.Path, loc.Source, verStr, detail);
    }

    public static ToolLocateResult FindUnreal54(string? configuredPath, IToolProbeEnv? env = null)
    {
        env ??= WindowsToolProbeEnv.Instance;
        var configuredMissing = false;
        var candidates = new List<(string? Path, string Source, bool IsConfigured)>();

        if (!string.IsNullOrWhiteSpace(configuredPath))
            candidates.Add((configuredPath.Trim().Trim('"'), "Settings (unreal_engine_path)", true));

        var envDir = env.GetEnvironmentVariable("DEDUCER_UE54_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
            candidates.Add((envDir.Trim().Trim('"'), "Env (DEDUCER_UE54_DIR)", false));

        candidates.Add((@"C:\Program Files\Epic Games\UE_5.4", "Default (C:)", false));
        candidates.Add((@"D:\Epic Games\UE_5.4", "Default (D:)", false));

        if (env.IsWindows())
        {
            var regDir = env.ReadRegistryValue(true, @"SOFTWARE\EpicGames\Unreal Engine\5.4", "InstalledDirectory");
            if (!string.IsNullOrWhiteSpace(regDir))
                candidates.Add((regDir, "Windows Registry (EpicGames)", false));
        }

        foreach (var (path, source, isCfg) in candidates)
        {
            if (string.IsNullOrWhiteSpace(path) || !env.DirectoryExists(path))
            {
                if (isCfg) configuredMissing = true;
                continue;
            }
            var cmdExe = Path.Combine(path, "Engine", "Binaries", "Win64", "UnrealEditor-Cmd.exe");
            var edExe = Path.Combine(path, "Engine", "Binaries", "Win64", "UnrealEditor.exe");
            if (env.FileExists(cmdExe) || env.FileExists(edExe))
                return new ToolLocateResult(path, source, configuredMissing);
            if (isCfg) configuredMissing = true;
        }

        return new ToolLocateResult(null, null, configuredMissing);
    }

    public static ToolLocateResult FindVgmstream(string? configuredPath, string root, IToolProbeEnv? env = null)
    {
        env ??= WindowsToolProbeEnv.Instance;
        var configuredMissing = false;

        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var trimmed = configuredPath.Trim().Trim('"');
            if (env.FileExists(trimmed))
                return new ToolLocateResult(trimmed, "Settings (audio_decoder)");
            configuredMissing = true;
        }

        if (!string.IsNullOrWhiteSpace(root))
        {
            var localExe = Path.Combine(root, "tools", "vgmstream", "vgmstream-cli.exe");
            if (env.FileExists(localExe))
                return new ToolLocateResult(localExe, "Local (tools/vgmstream)", configuredMissing);
        }

        var pathExe = FindInPath("vgmstream-cli.exe", env);
        if (pathExe != null)
            return new ToolLocateResult(pathExe, "PATH", configuredMissing);

        return new ToolLocateResult(null, null, configuredMissing);
    }

    public static (bool Found, string? Path) CheckRenderScripts(string root, IToolProbeEnv? env = null)
    {
        env ??= WindowsToolProbeEnv.Instance;
        foreach (var baseDir in new[] { root, AppContext.BaseDirectory })
        {
            if (string.IsNullOrWhiteSpace(baseDir)) continue;
            var dir = Path.Combine(baseDir, "scripts");
            var mainScript = Path.Combine(dir, "blender_native_renderer.py");
            var profileScript = Path.Combine(dir, "silver_palace_blender_profile.py");
            if (env.FileExists(mainScript) && env.FileExists(profileScript))
                return (true, dir);
        }
        return (false, null);
    }

    public static EnvironmentCheckReport CheckAll(DeducerSettings settings, string root, IToolProbeEnv? env = null)
    {
        env ??= WindowsToolProbeEnv.Instance;
        var hasWinget = HasWinget(env);

        var blender = ProbeBlender(settings.BlenderPath, env);
        var vgm = FindVgmstream(settings.AudioDecoder, root, env);
        var ue = FindUnreal54(settings.UnrealEnginePath, env);
        var scripts = CheckRenderScripts(root, env);

        var items = new List<EnvironmentToolItem>
        {
            new(
                Id: "blender",
                Name: "Blender",
                Status: blender.Status,
                Required: false,
                FoundPath: blender.Path,
                Source: blender.Source,
                Version: blender.Version,
                RecommendedVersion: RecommendedBlenderVersion,
                UnlocksTh: "เรนเดอร์ภาพนิ่งคุณภาพสูง (toon shader, face SDF, ผมโปร่งแสง, แสง/เงา)",
                UnlocksEn: "High-quality offline rendering (toon shaders, face SDF, hair alpha, multi-light)",
                Detail: blender.Detail,
                Fix: new ToolFixInfo(
                    Kind: hasWinget ? "winget" : "download",
                    Url: "https://www.blender.org/download/",
                    WingetId: "BlenderFoundation.Blender",
                    HintTh: "แนะนำ Blender 5.3 (รองรับขั้นต่ำ 4.2)",
                    HintEn: "Recommended Blender 5.3 (minimum 4.2)")),
            new(
                Id: "vgmstream",
                Name: "vgmstream-cli",
                Status: vgm.Path != null ? "found" : (vgm.ConfiguredMissing ? "misconfigured" : "missing"),
                Required: false,
                FoundPath: vgm.Path,
                Source: vgm.Source,
                Version: null,
                RecommendedVersion: null,
                UnlocksTh: "เปิดฟังเสียงพูด เพลง และเสียงประกอบ (รวมถึงเสียงในคัตซีน/วิดีโอ)",
                UnlocksEn: "Audio playback for voice lines, music, SFX, cutscenes, and video voice tracks",
                Detail: vgm.Path != null
                    ? $"vgmstream-cli ready ({vgm.Path})."
                    : vgm.ConfiguredMissing
                        ? $"Configured audio_decoder not found: {settings.AudioDecoder}"
                        : "vgmstream-cli.exe not found (app works without audio).",
                Fix: new ToolFixInfo(
                    Kind: "download",
                    Url: "https://vgmstream.org/downloads/",
                    HintTh: "ดาวน์โหลดไฟล์ zip สำหรับ Windows แล้วกด \"นำเข้าจาก .zip\" หรือเลือกไฟล์ vgmstream-cli.exe",
                    HintEn: "Download the Windows zip release, then use \"Import .zip\" or browse for vgmstream-cli.exe")),
            new(
                Id: "unreal54",
                Name: "Unreal Engine 5.4",
                Status: ue.Path != null ? "found" : (ue.ConfiguredMissing ? "misconfigured" : "missing"),
                Required: false,
                FoundPath: ue.Path,
                Source: ue.Source,
                Version: ue.Path != null ? "5.4" : null,
                RecommendedVersion: "5.4",
                UnlocksTh: "สำหรับผู้ใช้ขั้นสูง: ส่งออกและเปิดฉากใน Unreal Editor 5.4 (ใช้พื้นที่ ~40–60 GB)",
                UnlocksEn: "Advanced users: live UE 5.4 viewport import & rendering (~40–60 GB disk space)",
                Detail: ue.Path != null
                    ? $"Unreal Engine 5.4 detected at {ue.Path}."
                    : ue.ConfiguredMissing
                        ? $"Configured unreal_engine_path not found: {settings.UnrealEnginePath}"
                        : "Unreal Engine 5.4 not installed (optional; Blender works for rendering).",
                Fix: new ToolFixInfo(
                    Kind: "guide",
                    Url: "https://www.unrealengine.com/en-US/download",
                    HintTh: "ติดตั้งผ่าน Epic Games Launcher → Unreal Engine 5.4 → เปิด plugin \"Python Editor Script Plugin\"",
                    HintEn: "Install via Epic Games Launcher → Unreal Engine 5.4 → enable \"Python Editor Script Plugin\"")),
            new(
                Id: "renderScripts",
                Name: "DEDUCER Render Scripts",
                Status: scripts.Found ? "found" : "missing",
                Required: false,
                FoundPath: scripts.Path,
                Source: scripts.Found ? "AppDirectory" : null,
                Version: null,
                RecommendedVersion: null,
                UnlocksTh: "สคริปต์ Python ที่ Blender ต้องใช้เวลาเรนเดอร์",
                UnlocksEn: "Python scripts required by Blender during rendering",
                Detail: scripts.Found
                    ? $"Renderer scripts found ({scripts.Path})."
                    : "scripts/blender_native_renderer.py not found beside the app.",
                Fix: new ToolFixInfo(
                    Kind: "builtin",
                    HintTh: "ควรติดมากับตัวติดตั้ง ถ้าหายให้คัดลอกโฟลเดอร์ scripts/ จาก repo มาไว้ข้าง Deducer.exe",
                    HintEn: "Bundled with releases; if missing, copy scripts/ next to Deducer.exe")),
        };

        return new EnvironmentCheckReport(hasWinget, items);
    }

    private static string? FindInPath(string fileName, IToolProbeEnv env)
    {
        var pathVar = env.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVar)) return null;
        foreach (var rawDir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = rawDir.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                var candidate = Path.Combine(dir, fileName);
                if (env.FileExists(candidate))
                    return candidate;
            }
            catch { }
        }
        return null;
    }
}
