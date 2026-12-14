using System.Text.Json;
using Deducer.Core.Config;
using Deducer.Core.Export;
using Deducer.Core.Poses;

namespace Deducer.Tests;

public sealed class ConfigTests : IDisposable
{
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    [Fact]
    public void Key_sources_are_tried_in_order()
    {
        var other = Path.Combine(_box.Root, "other.json");
        File.WriteAllText(other, "{\"aes_keys\":{\"SilverPalace\":\"0x" + new string('c', 64) + "\"}}");
        _box.Configure(aesKey: new string('b', 64), keyFrom: other);
        Assert.Equal("0x" + new string('a', 64), _box.Load(new string('a', 64)).Key.Reveal());
        Assert.Equal("0x" + new string('b', 64), _box.Load(null).Key.Reveal());
        _box.Configure(keyFrom: other);
        Assert.Equal("0x" + new string('c', 64), _box.Load(null).Key.Reveal());
        _box.Configure();
        Assert.Throws<ConfigException>(() => _box.Load(null));
    }

    [Fact]
    public void The_audio_decoder_is_borrowed_relative_to_the_other_tool()
    {
        // The other tool keeps its decoder path relative to its own folder, which holds its config folder.
        var tool = Path.Combine(_box.Root, "tool");
        Directory.CreateDirectory(Path.Combine(tool, "config"));
        Directory.CreateDirectory(Path.Combine(tool, "bin"));
        File.WriteAllText(Path.Combine(tool, "bin", "decode.exe"), "");
        var other = Path.Combine(tool, "config", "settings.json");
        File.WriteAllText(other, "{\"decoder_path\":\"bin/decode.exe\",\"aes_keys\":{\"SilverPalace\":\"0x" + new string('c', 64) + "\"}}");
        _box.Configure(keyFrom: other);
        Assert.Equal(Path.Combine(tool, "bin", "decode.exe"), _box.Load(null).AudioDecoder);

        // A decoder that does not exist is no decoder: only sound stops working.
        File.Delete(Path.Combine(tool, "bin", "decode.exe"));
        Assert.Null(_box.Load(null).AudioDecoder);
    }

    [Fact]
    public void Key_is_never_shown()
    {
        var secret = new string('d', 64);
        var s = _box.Load(secret);
        Assert.DoesNotContain(secret, s.Key.ToString());
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(s));
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(s.View()));
        var bad = Assert.Throws<ConfigException>(() => _box.Load(secret + "zz"));
        Assert.DoesNotContain(secret, bad.Message);
    }

    [Theory]
    [InlineData("game")]
    [InlineData("game/deep/er")]
    [InlineData("GAME/x")]
    [InlineData("x/../game/y")]
    public void Output_and_cache_inside_the_game_are_refused(string dir)
    {
        _box.Configure(output: dir);
        Assert.Throws<ConfigException>(() => _box.Load());
        _box.Configure(cache: dir);
        Assert.Throws<ConfigException>(() => _box.Load());
        _box.Configure();
        var s = _box.Load();
        var before = s.OutputDir;
        Assert.Throws<ConfigException>(() => s.Update(new SettingsUpdate(OutputDir: dir)));
        Assert.Equal(before, s.OutputDir);
    }

    [Fact]
    public void A_sibling_with_the_same_prefix_is_allowed()
    {
        _box.Configure(output: "game2");
        Assert.EndsWith("game2", _box.Load().OutputDir);
    }

    [Fact]
    public void Update_keeps_other_values()
    {
        _box.Configure(keyFrom: "elsewhere.json");
        _box.Load().Update(new SettingsUpdate(Language: "en"));
        var text = File.ReadAllText(Path.Combine(_box.Root, "config", "settings.json"));
        Assert.Contains("elsewhere.json", text);
        Assert.Equal("en", _box.Load().Language);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/../../x")]
    [InlineData("/x")]
    [InlineData("C:/x")]
    [InlineData("a/CON.txt")]
    [InlineData("a/b.")]
    [InlineData("a/b:stream")]
    [InlineData("")]
    public void Unsafe_export_paths_are_refused(string path)
    {
        var exporter = new Exporter(_box.Load(), null!, null!, null!, null!);
        Assert.Throws<ArgumentException>(() => exporter.Write(path, [1]));
    }

    [Fact]
    public void Export_writes_under_output()
    {
        var s = _box.Load();
        var file = new Exporter(s, null!, null!, null!, null!).Write("a/b.bin", [1, 2]);
        Assert.Equal([1, 2], File.ReadAllBytes(file));
        Assert.True(PathGuard.IsInside(file, s.OutputDir));
    }

    [Fact]
    public void Poses_round_trip()
    {
        var store = new PoseStore(_box.Load());
        Assert.Empty(store.List());
        var pose = JsonSerializer.SerializeToElement(new { bones = new { hand = new[] { 0.1, 0.2 } } });
        store.Put("dir/Model", "../ท่า: 1", pose);
        Assert.Equal(pose.GetRawText(), store.Get("DIR/model", "../ท่า: 1")!.Value.GetRawText());
        Assert.Single(store.List("dir/model"));
        Assert.Empty(store.List("other"));
        Assert.True(store.Delete("dir/Model", "../ท่า: 1"));
        Assert.False(store.Delete("dir/Model", "../ท่า: 1"));
        Assert.Null(store.Get("dir/Model", "../ท่า: 1"));
    }

    [Fact]
    public void Setup_never_shows_the_key()
    {
        _box.Configure(aesKey: "0x" + new string('a', 64));
        var view = DeducerSettings.Setup(_box.Root);
        Assert.True(view.KeySet);
        Assert.True(view.GameFound);
        Assert.DoesNotContain("aaaa", JsonSerializer.Serialize(view));
    }

    [Fact]
    public void SaveSetup_rejects_a_wrong_folder_and_a_bad_key()
    {
        Assert.Throws<ConfigException>(() => DeducerSettings.SaveSetup(_box.Root, new SetupChange(GameDir: _box.Root + "/nowhere")));
        Assert.Throws<ConfigException>(() => DeducerSettings.SaveSetup(_box.Root, new SetupChange(AesKey: "0x12")));
    }

    [Fact]
    public void SaveSetup_keeps_the_key_and_other_settings()
    {
        var output = Path.Combine(_box.Root, "out");
        _box.Configure(output: output, aesKey: "0x" + new string('b', 64));
        DeducerSettings.SaveSetup(_box.Root, new SetupChange(GameDir: "\"" + _box.Game + "\"", AesKey: ""));
        var json = File.ReadAllText(Path.Combine(_box.Root, "config", "settings.json"));
        Assert.Contains(new string('b', 64), json);
        Assert.Equal(output, _box.Load(null).OutputDir);
    }

    [Fact]
    public void Append_starts_over_then_adds()
    {
        var s = _box.Load();
        var exporter = new Exporter(s, null!, null!, null!, null!);
        exporter.Append("videos/a.mp4", [9, 9, 9], true);
        exporter.Append("videos/a.mp4", [1, 2], true);
        var file = exporter.Append("videos/a.mp4", [3], false);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(file));
        Assert.True(PathGuard.IsInside(file, s.OutputDir));
        Assert.ThrowsAny<Exception>(() => exporter.Append("../escape.mp4", [1], true));
    }

    [Fact]
    public void ReadVersionFromGameDir_supports_cbt_beta_and_prod_layouts()
    {
        var beta = Path.Combine(_box.Root, "beta");
        Directory.CreateDirectory(Path.Combine(beta, "SilverPalace", "Content", "Paks"));
        File.WriteAllText(Path.Combine(beta, "SilverPalace", "Content", "Paks", "version.txt"), "version: 1.0.67.0\n");
        Assert.Equal("1.0.67.0", DeducerSettings.ReadVersionFromGameDir(beta));

        Directory.CreateDirectory(Path.Combine(beta, "SilverPalace", "Saved", "PersistentDownloadDir", "Paks", "Normal-1.0.67.8-001"));
        Directory.CreateDirectory(Path.Combine(beta, "SilverPalace", "Saved", "PersistentDownloadDir", "Paks", "DLC-1.0.67.1-001"));
        Assert.Equal("1.0.67.8", DeducerSettings.ReadVersionFromGameDir(beta));

        var prod = Path.Combine(_box.Root, "prod");
        Directory.CreateDirectory(Path.Combine(prod, "SDKGamedata", "Version"));
        File.WriteAllText(Path.Combine(prod, "SDKGamedata", "Version", "game.conf.dat"), """{"gamePackageVersion":"1.0.0.17"}""");
        Assert.Equal("1.0.0.17", DeducerSettings.ReadVersionFromGameDir(prod));
    }
}
