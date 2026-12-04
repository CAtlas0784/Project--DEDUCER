using System.Text;
using Deducer.Core.Archives;

namespace Deducer.Tests;

public sealed class KnownAssetIndexTests : IDisposable
{
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    [Fact]
    public void Imports_tsv_with_bom_crlf_lf_duplicates_and_malformed_rows()
    {
        var tsv = Path.Combine(_box.Root, "test.tsv");
        var content = new StringBuilder()
            .Append("pakchunkA-WindowsClient\t/Game/ArtRes/CharRes/Hero/Hugin/SK_Hugin_Body\r\n")
            .Append("pakchunkA-WindowsClient\t/Game/ArtRes/CharRes/Hero/Hugin/SK_Hugin_Body\r\n") // exact duplicate
            .Append("pakchunkB-WindowsClient\t/Game/ArtRes/CharRes/Boss/AshleyBoss/SK_AshleyBoss\n") // LF line ending
            .Append("pakchunkC-WindowsClient\t/Game/ArtRes/SeqRes/Ch01/LS_Intro_MainSeq\r\n")
            .Append("malformed_single_col\r\n")
            .Append("\t/Game/EmptyContainer\r\n")
            .Append("pakchunkD-WindowsClient\t   \r\n")
            .Append("too\tmany\tcols\r\n");

        // Write with UTF-8 BOM
        File.WriteAllBytes(tsv, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(content.ToString())]);

        var (index, preview) = KnownAssetImporter.ImportFile(tsv, liveGameBuild: "1.0.63.6", explicitSourceBuild: "1.0.63.6");
        Assert.True(preview.CanImport);
        Assert.NotNull(index);
        Assert.Equal(3, preview.Metadata.ValidRows);
        Assert.Equal(3, preview.Metadata.UniqueContainers);
        Assert.Equal(3, preview.Metadata.UniquePackagePaths);
        Assert.Equal(1, preview.Metadata.DuplicateRows);
        Assert.Equal(4, preview.Metadata.InvalidRows);
        Assert.False(preview.Metadata.VersionMismatch);

        // Original case is preserved while search is case-insensitive
        var hit = index.Search(q: "ashleyboss").Items.Single();
        Assert.Equal("/Game/ArtRes/CharRes/Boss/AshleyBoss/SK_AshleyBoss", hit.PackagePath);
        Assert.Equal("SK_AshleyBoss", hit.AssetName);
        Assert.Equal("Character", hit.Category);
        Assert.True(hit.CategoryInferred);
        Assert.Equal(AssetAvailabilityStatus.KNOWN_PATH_ONLY, hit.Status);
        Assert.Equal(KnownAssetImporter.DefaultStatusReason, hit.StatusReason);

        Assert.Single(index.Search(q: "hugin").Items);
        Assert.Single(index.Search(q: "SeqRes").Items);
        Assert.Single(index.Search(q: "/Game/ArtRes/SeqRes/Ch01/LS_Intro_MainSeq").Items);
        Assert.Single(index.Search(container: "pakchunkB-WindowsClient").Items);
        Assert.Single(index.Search(category: "Sequence").Items);
    }

    [Fact]
    public void Synthetic_57568_row_tsv_imports_and_searches_accurately()
    {
        var tsv = Path.Combine(_box.Root, "locked_known_names.tsv");
        using (var w = new StreamWriter(tsv, false, new UTF8Encoding(false)))
        {
            for (var i = 0; i < 57568; i++)
            {
                var c = $"pakchunk{i % 100:D3}-WindowsClient";
                var p = i switch
                {
                    0 => "/Game/ArtRes/CharRes/Boss/AshleyBoss/SK_AshleyBoss_Body",
                    1 => "/Game/ArtRes/CharRes/Hero/Hugin/SK_Hugin_Body",
                    2 => "/Game/ArtRes/CharRes/Hero/Munin/SK_Munin_Body",
                    3 => "/Game/ArtRes/SeqRes/Chapter001/LS_001_MainSeq",
                    _ => $"/Game/ArtRes/AnimRes/Batch{i % 10}/AN_Clip_{i}",
                };
                w.Write($"{c}\t{p}\r\n");
            }
        }

        var (index, preview) = KnownAssetImporter.ImportFile(tsv, liveGameBuild: "1.0.63.6", explicitSourceBuild: "1.0.63.6");
        Assert.True(preview.CanImport);
        Assert.NotNull(index);
        Assert.Equal(57568, preview.Metadata.ValidRows);
        Assert.Equal(100, preview.Metadata.UniqueContainers);
        Assert.Equal(57568, preview.Metadata.UniquePackagePaths);
        Assert.Equal(0, preview.Metadata.DuplicateRows);
        Assert.Equal(0, preview.Metadata.InvalidRows);

        Assert.NotEmpty(index.Search(q: "AshleyBoss").Items);
        Assert.NotEmpty(index.Search(q: "Hugin").Items);
        Assert.NotEmpty(index.Search(q: "Munin").Items);
        Assert.NotEmpty(index.Search(q: "SeqRes").Items);
        Assert.Equal(AssetAvailabilityStatus.KNOWN_PATH_ONLY, index.Search(q: "Munin").Items[0].Status);
    }

    [Fact]
    public void Atomic_import_preserves_existing_index_on_failure_and_detects_version_mismatch()
    {
        var goodTsv = Path.Combine(_box.Root, "good.tsv");
        File.WriteAllText(goodTsv, "pakchunk1\t/Game/ArtRes/CharRes/Hero/Munin/SK_Munin\r\n");
        File.WriteAllText(Path.Combine(_box.Root, "LOCKED_DATA_REPORT.md"), "# Report\nตรวจจากเกม 1.0.63.6 เมื่อ 2026-12-03\n");

        var (goodIdx, goodPreview) = KnownAssetImporter.ImportFile(goodTsv, liveGameBuild: "1.0.63.6");
        Assert.True(goodPreview.CanImport);
        KnownAssetIndexStore.SaveAtomic(_box.Root, _box.Game, goodIdx!);

        // Corrupt / malformed file should fail import and leave saved index intact
        var badTsv = Path.Combine(_box.Root, "bad.tsv");
        File.WriteAllText(badTsv, "not_a_tsv_row\nbad2\nbad3\n");
        var (badIdx, badPreview) = KnownAssetImporter.ImportFile(badTsv, liveGameBuild: "1.0.63.6", existing: goodIdx);
        Assert.False(badPreview.CanImport);
        Assert.Null(badIdx);

        // Saved index for 1.0.63.6 loaded under live game build 1.0.64.0 triggers VersionMismatch warning without silent merge
        var reloaded = KnownAssetIndexStore.TryLoad(_box.Root, _box.Game, "1.0.64.0", liveGameBuild: "1.0.64.0");
        Assert.NotNull(reloaded);
        Assert.Equal("1.0.63.6", reloaded.Metadata.SourceBuild);
        Assert.Equal(goodIdx!.Metadata.FileSha256, reloaded.Metadata.FileSha256);
        Assert.Equal(1, reloaded.Metadata.SchemaVersion);
        Assert.True(reloaded.Metadata.VersionMismatch);
        Assert.Contains("1.0.63.6", reloaded.Metadata.MismatchWarning);
        Assert.Contains("1.0.64.0", reloaded.Metadata.MismatchWarning);
    }

    [Fact]
    public void Real_workspace_tsv_matches_expected_reference_counts_when_present()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? repoTsv = null;
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "output", "reports", "locked_known_names.tsv");
            if (File.Exists(candidate)) { repoTsv = candidate; break; }
            dir = dir.Parent;
        }
        if (repoTsv == null) return; // Skip cleanly in clean CI environments without workspace output/

        var (index, preview) = KnownAssetImporter.ImportFile(repoTsv, liveGameBuild: "1.0.63.6");
        Assert.True(preview.CanImport);
        Assert.NotNull(index);
        Assert.Equal("1.0.63.6", preview.Metadata.SourceBuild);
        Assert.Equal("2026-12-03", preview.Metadata.ReportDate);
        Assert.Equal(57568, preview.Metadata.ValidRows);
        Assert.Equal(100, preview.Metadata.UniqueContainers);
        Assert.Equal(57568, preview.Metadata.UniquePackagePaths);
        Assert.Equal(0, preview.Metadata.DuplicateRows);
        Assert.Equal(0, preview.Metadata.InvalidRows);
        Assert.NotEmpty(index.Search(q: "AshleyBoss").Items);
        Assert.NotEmpty(index.Search(q: "Hugin").Items);
        Assert.NotEmpty(index.Search(q: "Munin").Items);
        Assert.NotEmpty(index.Search(q: "SeqRes").Items);
    }
}
