using System.Text;
using System.Text.RegularExpressions;

namespace Deducer.Core.Engine;

public sealed record UnityInstallProbeResult(
    bool Found,
    string? GameDir,
    string? GameVersion,
    string? UnityEngineVersion,
    string RenderPipelineGuess,
    int AssetBundleCount,
    string Detail);

/// <summary>
/// Read-only probe for local Unity game installations (e.g. Genshin Impact) that inspects
/// globalgamemanagers, config.ini, and StreamingAssets without modifying any game files.
/// </summary>
public static partial class UnityInstallationProbe
{
    private static readonly string[] DefaultGenshinDirs =
    [
        @"D:\HoYoPlay\games\Genshin Impact game",
        @"C:\Program Files\Genshin Impact\Genshin Impact game",
        @"D:\Games\Genshin Impact\Genshin Impact game",
    ];

    [GeneratedRegex(@"20\d{2}\.\d+\.\d+[a-z]\d+|6000\.\d+\.\d+[a-z]\d+", RegexOptions.IgnoreCase)]
    private static partial Regex UnityVersionRegex();

    public static UnityInstallProbeResult ProbeGenshin(string? overrideDir = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(overrideDir)) candidates.Add(overrideDir);
        candidates.AddRange(DefaultGenshinDirs);

        foreach (var dir in candidates)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            var dataDir = Path.Combine(dir, "GenshinImpact_Data");
            if (!Directory.Exists(dataDir)) continue;

            string? gameVersion = null;
            var iniPath = Path.Combine(dir, "config.ini");
            if (File.Exists(iniPath))
            {
                foreach (var line in File.ReadLines(iniPath))
                {
                    if (line.StartsWith("game_version=", StringComparison.OrdinalIgnoreCase))
                    {
                        gameVersion = line["game_version=".Length..].Trim();
                        break;
                    }
                }
            }

            string? unityVer = null;
            var ggmPath = Path.Combine(dataDir, "globalgamemanagers");
            if (File.Exists(ggmPath))
            {
                try
                {
                    using var fs = File.OpenRead(ggmPath);
                    var buf = new byte[Math.Min(4096, fs.Length)];
                    var read = fs.Read(buf, 0, buf.Length);
                    var ascii = Encoding.ASCII.GetString(buf, 0, read);
                    var m = UnityVersionRegex().Match(ascii);
                    if (m.Success) unityVer = m.Value;
                }
                catch { }
            }

            var bundlesDir = Path.Combine(dataDir, "StreamingAssets", "AssetBundles");
            var bundleCount = 0;
            if (Directory.Exists(bundlesDir))
            {
                try { bundleCount = Directory.EnumerateFiles(bundlesDir, "*", SearchOption.AllDirectories).Take(5000).Count(); }
                catch { }
            }

            return new UnityInstallProbeResult(
                Found: true,
                GameDir: dir,
                GameVersion: gameVersion ?? "unknown",
                UnityEngineVersion: unityVer ?? "Unity (custom)",
                RenderPipelineGuess: "Built-in / Custom NPR (miHoYo modified Unity 2017.4)",
                AssetBundleCount: bundleCount,
                Detail: $"Detected read-only Genshin Impact ({gameVersion ?? "?"}) on Unity {unityVer ?? "?"} with {bundleCount:N0}+ StreamingAssets files.");
        }

        return new UnityInstallProbeResult(
            Found: false,
            GameDir: null,
            GameVersion: null,
            UnityEngineVersion: null,
            RenderPipelineGuess: "Unknown",
            AssetBundleCount: 0,
            Detail: "No local Genshin Impact Unity installation found.");
    }
}
