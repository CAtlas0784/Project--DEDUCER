using Deducer.Core.Tooling;

namespace Deducer.Tests;

public sealed class ToolLocatorTests
{
    private sealed class FakeEnv : IToolProbeEnv
    {
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Dirs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> DirChildren { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> EnvVars { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<(bool Lm, string Key, string Value), string> RegValues { get; } = new();
        public Dictionary<(bool Lm, string Key), List<string>> RegSubKeys { get; } = new();
        public Dictionary<string, string> ProcessStdout { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? LocalAppData { get; set; }
        public bool Windows { get; set; } = true;

        public bool FileExists(string path) => Files.Contains(path);
        public bool DirectoryExists(string path) => Dirs.Contains(path);
        public IEnumerable<string> EnumerateDirectories(string path, string searchPattern) =>
            DirChildren.TryGetValue(path, out var list) ? list : [];
        public string? GetEnvironmentVariable(string name) => EnvVars.TryGetValue(name, out var v) ? v : null;
        public string? GetFolderPath(Environment.SpecialFolder folder) =>
            folder == Environment.SpecialFolder.LocalApplicationData ? LocalAppData : null;
        public string? ReadRegistryValue(bool localMachine, string subKey, string valueName) =>
            RegValues.TryGetValue((localMachine, subKey, valueName), out var v) ? v : null;
        public IEnumerable<string> EnumerateRegistrySubKeyNames(bool localMachine, string subKey) =>
            RegSubKeys.TryGetValue((localMachine, subKey), out var list) ? list : [];
        public string? RunProcessStdout(string exePath, string arguments, int timeoutMs) =>
            ProcessStdout.TryGetValue(exePath, out var v) ? v : null;
        public bool IsWindows() => Windows;
    }

    [Fact]
    public void FindBlender_respects_priority_order_and_scans_highest_version()
    {
        var env = new FakeEnv();
        var cfg = @"D:\Custom\blender.exe";
        var envExe = @"D:\Env\blender.exe";
        var pf42 = @"C:\Program Files\Blender Foundation\Blender 4.2\blender.exe";
        var pf53 = @"C:\Program Files\Blender Foundation\Blender 5.3\blender.exe";
        var steam = @"C:\Program Files (x86)\Steam\steamapps\common\Blender\blender.exe";

        env.Files.Add(steam);
        Assert.Equal("Steam", ToolLocator.FindBlender(null, env).Source);

        env.DirChildren[@"C:\Program Files\Blender Foundation"] =
        [
            @"C:\Program Files\Blender Foundation\Blender 4.2",
            @"C:\Program Files\Blender Foundation\Blender 5.3",
        ];
        env.Files.Add(pf42);
        env.Files.Add(pf53);
        var pfRes = ToolLocator.FindBlender(null, env);
        Assert.Equal(pf53, pfRes.Path);

        env.EnvVars["DEDUCER_BLENDER_EXE"] = envExe;
        env.Files.Add(envExe);
        Assert.Equal(envExe, ToolLocator.FindBlender(null, env).Path);

        env.Files.Add(cfg);
        var cfgRes = ToolLocator.FindBlender(cfg, env);
        Assert.Equal(cfg, cfgRes.Path);
        Assert.Equal("Settings (blender_path)", cfgRes.Source);
    }

    [Fact]
    public void ProbeBlender_validates_version_and_misconfigured_paths()
    {
        var env = new FakeEnv();
        var oldExe = @"C:\Blender\3.6\blender.exe";
        env.Files.Add(oldExe);
        env.ProcessStdout[oldExe] = "Blender 3.6.5\n\tbuild commit date: 2023-10-16";

        var oldProbe = ToolLocator.ProbeBlender(oldExe, env);
        Assert.Equal("outdated", oldProbe.Status);
        Assert.Equal("3.6.5", oldProbe.Version);

        var okExe = @"C:\Blender\5.3\blender.exe";
        env.Files.Add(okExe);
        env.ProcessStdout[okExe] = "Blender 5.3.0\n";
        var okProbe = ToolLocator.ProbeBlender(okExe, env);
        Assert.Equal("found", okProbe.Status);
        Assert.Equal("5.3.0", okProbe.Version);

        var badProbe = ToolLocator.ProbeBlender(@"Z:\Missing\blender.exe", env);
        Assert.Equal("misconfigured", badProbe.Status);
    }

    [Fact]
    public void FindUnreal54_and_FindVgmstream_and_RenderScripts_work()
    {
        var env = new FakeEnv();
        var ueReg = @"E:\Epic\UE_5.4";
        env.RegValues[(true, @"SOFTWARE\EpicGames\Unreal Engine\5.4", "InstalledDirectory")] = ueReg;
        env.Dirs.Add(ueReg);
        env.Files.Add(Path.Combine(ueReg, "Engine", "Binaries", "Win64", "UnrealEditor-Cmd.exe"));
        Assert.Equal(ueReg, ToolLocator.FindUnreal54(null, env).Path);

        var root = @"C:\App";
        var localVgm = Path.Combine(root, "tools", "vgmstream", "vgmstream-cli.exe");
        env.Files.Add(localVgm);
        Assert.Equal(localVgm, ToolLocator.FindVgmstream(null, root, env).Path);

        Assert.False(ToolLocator.CheckRenderScripts(root, env).Found);
        env.Files.Add(Path.Combine(root, "scripts", "blender_native_renderer.py"));
        env.Files.Add(Path.Combine(root, "scripts", "silver_palace_blender_profile.py"));
        Assert.True(ToolLocator.CheckRenderScripts(root, env).Found);
    }
}
