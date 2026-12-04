using System.Text;
using Deducer.Core.Archives;
using Deducer.Core.Patches;
using Deducer.Core.Tables;

namespace Deducer.Tests;

public sealed class LibraryTests : IDisposable
{
    private const string Mount = "../../../SilverPalace/Content/";
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    private string Downloaded(string package, string pak) =>
        Path.Combine(_box.Game, "SilverPalace", "Saved", "PersistentDownloadDir", "Paks", package, pak);

    [Theory]
    [InlineData("main_P", 0)]
    [InlineData("main_0_P", 0)]
    [InlineData("main_12_P", 12)]
    [InlineData("part_3", 0)]
    public void Patch_number_comes_from_the_archive_name(string stem, int patch) => Assert.Equal(patch, CopyRules.PatchOf(stem));

    [Theory]
    [InlineData("Set-1.2.3-001", "1.2.3", "Set")]
    [InlineData("Set-1.2.3-Blue-001", "1.2.3", "Set Blue")]
    [InlineData("Plain", "", "Plain")]
    public void Package_names_are_split(string package, string version, string category)
    {
        Assert.Equal(version, CopyRules.VersionOf(package));
        Assert.Equal(category, CopyRules.CategoryOf(package));
    }

    [Fact]
    public void Mounts_paks_with_copies_duplicates_and_locked_packs()
    {
        byte[] T(string s) => Encoding.UTF8.GetBytes(s);
        FakePak.Write(Path.Combine(_box.Paks, "base.pak"), Mount, ("Cfg/a.ini", T("one\ntwo\n")), ("only.txt", T("x")));
        FakePak.Write(Downloaded("Set-9.0.1-001", "fix_1_P.pak"), Mount + "Cfg/", ("a.ini", T("one\n2\n")), ("new.bin", [0, 1]));
        FakePak.Write(Path.Combine(_box.Game, "SilverPalace", "Saved", "Paks", "Mirror", "fix_1_P.pak"), Mount + "Cfg/", ("a.ini", T("one\n2\n")), ("new.bin", [0, 1]));
        FakePak.WriteLocked(Downloaded("Extra-9.0.1-Blue-001", "secret.pak"));

        using var lib = GameLibrary.Open(_box.Load());
        Assert.Equal(new Counts(3, 0, 1, 0, 3), lib.Counts);
        Assert.Empty(lib.Failed);
        Assert.Equal("9.0.1", lib.Version);

        var entry = lib.Get("SilverPalace/Content/Cfg/a.ini");
        Assert.Equal([1, 0], entry.Copies.Select(c => c.Patch));
        Assert.Equal("Set-9.0.1-001", entry.Latest.Info.Package);
        Assert.Equal("one\n2\n", Encoding.UTF8.GetString(lib.Read("silverpalace/content/cfg/A.INI")));
        Assert.Equal("one\ntwo\n", Encoding.UTF8.GetString(lib.Read(entry.Path, 0)));
        Assert.Throws<FileNotFoundException>(() => lib.Read(entry.Path, 7));
        Assert.Throws<FileNotFoundException>(() => lib.Read("nope"));
        Assert.Equal(2, lib.Search(patch: 1).Total);
        Assert.Equal(1, lib.Search(q: "ONLY", ext: ".txt", dir: "SilverPalace/Content").Total);

        var locked = Assert.Single(lib.Locked);
        Assert.Equal(("secret", "Extra Blue"), (locked.Name, locked.Category));

        var service = new PatchService(lib);
        var patch = Assert.Single(service.List());
        Assert.Equal(["changed", "added"], patch.Files.OrderByDescending(f => f.Kind).Select(f => f.Kind));
        var diff = service.Diff(entry.Path, 1);
        Assert.Equal("text", diff.Kind);
        Assert.Equal(["-two", "+2"], diff.Hunks!.Single().Lines.Where(l => l.Op != " ").Select(l => l.Op + l.Text));
        Assert.Null(service.Diff("SilverPalace/Content/Cfg/new.bin", 1).From);
    }

    [Fact]
    public void Installed_base_has_its_own_version_and_0_P_overrides_it()
    {
        FakePak.Write(Path.Combine(_box.Paks, "main.pak"), Mount, ("a.txt", [1]));
        File.WriteAllText(Path.Combine(_box.Paks, "version.txt"), "version: 9.0.0.0");
        FakePak.Write(Downloaded("Set-9.0.0.1-001", "main_0_P.pak"), Mount, ("a.txt", [1, 2]));
        using var lib = GameLibrary.Open(_box.Load());
        Assert.Equal(["9.0.0.1", "9.0.0.0"], lib.Get("SilverPalace/Content/a.txt").Copies.Select(c => c.Info.Version));
    }

    [Fact]
    public void Language_tables_are_merged()
    {
        const string schema = "message M { optional uint32 Id = 1; optional bytes Str = 2; } message M_ARRAY { repeated M items = 1; }";
        byte[] Rows(string text) => Wire.Data(schema, new Wire().Int(1, 5).Text(2, text).Done);
        FakePak.Write(Path.Combine(_box.Paks, "base.pak"), Mount,
            ("t_en.data", Rows("hi")), ("t_th.data", Rows("สวัสดี")), ("t_ja.data", Rows("x")), ("more_th.data", Rows("เพิ่ม")), ("map_ps.data", Rows("no")));
        using var lib = GameLibrary.Open(_box.Load());
        var tables = new TableService(lib);
        Assert.Equal(["en", "ja", "th", "th"], tables.Languages.Select(l => l.Lang).Order());
        Assert.Equal(["more_th", "t_th"], tables.Text("th").Items.Select(r => r["table"]));
        Assert.Equal("สวัสดี", tables.Text("TH", "สวัส").Items.Single()["text"]);
        Assert.Throws<FileNotFoundException>(() => tables.Text("ps"));
        Assert.Equal(5, tables.List().Total);
    }

    [Fact]
    public void Known_names_report_is_optional()
    {
        Assert.Null(GameLibrary.KnownLockedNames(_box.Root));
        Directory.CreateDirectory(Path.Combine(_box.Root, "reports"));
        File.WriteAllText(Path.Combine(_box.Root, "reports", "locked_known_names.tsv"), "pack\tname\np1\tfoo\np2\tbar\n");
        Assert.Equal(2, GameLibrary.KnownLockedNames(_box.Root)!.Total);
        Assert.Equal("p2", GameLibrary.KnownLockedNames(_box.Root, "BAR")!.Items.Single().Pack);
    }
}
