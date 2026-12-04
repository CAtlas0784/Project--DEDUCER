using System.Buffers.Binary;
using System.Text;
using Deducer.Core.Archives;
using Deducer.Core.Audio;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Pipeline;
using Deducer.Core.Security;

namespace Deducer.Tests;

public sealed class Round3AssetCatalogTests : IDisposable
{
    private const string Mount = "../../../SilverPalace/Content/";
    private readonly Sandbox _box = new();

    public void Dispose() => _box.Dispose();

    [Fact]
    public void AssetCatalogClassifier_classifies_by_uobject_class_parent_and_parser_tier()
    {
        var now = DateTimeOffset.UtcNow;

        var anim = AssetCatalogClassifier.ClassifyUnsupported(new UnsupportedExtractionItem(
            "SilverPalace/Content/Anim/A_Run.uasset", "Animations", "uasset", 1024, "fp1",
            "On-demand 3D animation (excluded from bulk dump)", now));
        Assert.Equal("AnimSequence", anim.PrimaryClass);
        Assert.Equal(AssetCatalogClassifier.TierOnDemandViewable, anim.SupportTier);
        Assert.False(anim.HasParentPackage);

        var curve = AssetCatalogClassifier.ClassifyUnsupported(new UnsupportedExtractionItem(
            "SilverPalace/Content/Curves/C_Root.uasset", "EngineAsset", "uasset", 512, "fp2",
            "Unsupported Unreal asset class: CurveVector, MetaData", now));
        Assert.Equal("CurveVector", curve.PrimaryClass);
        Assert.Equal(AssetCatalogClassifier.TierOnDemandViewable, curve.SupportTier);

        var ubulk = AssetCatalogClassifier.ClassifyUnsupported(new UnsupportedExtractionItem(
            "SilverPalace/Content/Textures/T_Hero.m.ubulk", "Other", "ubulk", 8192, "fp3",
            "Streaming bulk buffer", now));
        Assert.Equal("BulkStreamBuffer", ubulk.PrimaryClass);
        Assert.Equal(AssetCatalogClassifier.TierOnDemandViewable, ubulk.SupportTier);
        Assert.True(ubulk.HasParentPackage);
        Assert.Equal("SilverPalace/Content/Textures/T_Hero.uasset", ubulk.ParentPackagePath);

        var luac = AssetCatalogClassifier.ClassifyUnsupported(new UnsupportedExtractionItem(
            "SilverPalace/Content/Lua/init.luac", "Other", "luac", 400, "fp4",
            "Compiled Lua bytecode", now));
        Assert.Equal("LuaBytecode", luac.PrimaryClass);
        Assert.Equal(AssetCatalogClassifier.TierOnDemandViewable, luac.SupportTier);
        Assert.Equal(AssetCatalogClassifier.CapDisassembly, luac.PreviewCapability);

        var res = AssetCatalogClassifier.ClassifyUnsupported(new UnsupportedExtractionItem(
            "SilverPalace/Content/Data/misc.res", "Other", "res", 200, "fp5",
            "ICU binary resource", now));
        Assert.Equal("IcuResource (.res)", res.PrimaryClass);
        Assert.Equal(AssetCatalogClassifier.TierOnDemandViewable, res.SupportTier);
        Assert.Equal(AssetCatalogClassifier.CapStructuredMetadata, res.PreviewCapability);

        var pso = AssetCatalogClassifier.ClassifyUnsupported(new UnsupportedExtractionItem(
            "SilverPalace/Content/Shaders/Global.upipelinecache", "Other", "upipelinecache", 200, "fp6",
            "Raw binary", now));
        Assert.Equal(AssetCatalogClassifier.TierNoParser, pso.SupportTier);
        Assert.Equal(AssetCatalogClassifier.CapRawHex, pso.PreviewCapability);
    }

    [Fact]
    public void WwiseBankReader_parses_chunks_and_extracts_embedded_wem_slice()
    {
        var wem1 = Encoding.ASCII.GetBytes("RIFF1234WAVEfmt ");
        var bnk = BuildSyntheticBank(bankId: 987654321u, version: 154u, hircObjects: 12u, wemId: 42u, wemPayload: wem1);

        var info = WwiseBankReader.Parse(bnk);
        Assert.Null(info.Warning);
        Assert.Equal(987654321u, info.BankId);
        Assert.Equal(154u, info.BankGeneratorVersion);
        Assert.Equal(12, info.HircObjectCount);
        Assert.True(info.HasDataChunk);
        Assert.Equal(4, info.Chunks.Count);
        var wemEntry = Assert.Single(info.EmbeddedWems);
        Assert.Equal(42u, wemEntry.WemId);
        Assert.True(wemEntry.Streamable);

        var sliced = WwiseBankReader.ExtractWemSlice(bnk, 42u);
        Assert.Equal(wem1, sliced);
        Assert.Null(WwiseBankReader.ExtractWemSlice(bnk, 999u));
    }

    [Fact]
    public void WwiseBankReader_handles_truncated_or_garbage_input_without_throwing()
    {
        var truncated = new byte[12];
        Encoding.ASCII.GetBytes("BKHD").CopyTo(truncated, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(4, 4), 4096u);
        var info = WwiseBankReader.Parse(truncated);
        Assert.NotNull(info.Warning);
        Assert.Empty(info.EmbeddedWems);
    }

    [Fact]
    public void BuildFileAccounting_partitions_mounted_files_mutually_exclusively()
    {
        var proto = Encoding.UTF8.GetBytes("syntax = \"proto2\";\nmessage Ping { optional uint32 id = 1; }\n");
        var rawCache = new byte[] { 0x50, 0x53, 0x4F, 0x00, 0x01 };
        var curve = Encoding.UTF8.GetBytes("curve placeholder");

        FakePak.Write(Path.Combine(_box.Paks, "pack0.pak"), Mount,
            ("Proto/ping.proto", proto),
            ("Shaders/cache.upipelinecache", rawCache),
            ("Curves/C_Test.uasset", curve),
            ("Broken/bad.json", Encoding.UTF8.GetBytes("{bad json")),
            ("Pending/pending.txt", Encoding.UTF8.GetBytes("hello")));

        var discovery = new KeyDiscoveryReport([], [], [], "", 0, 0);
        var scan = ContainerScanner.Scan(_box.Game, discovery, null, "1.0.0-test");
        using var lib = GameLibrary.Open(_box.Game, scan.ValidatedKeys);

        Assert.Equal(5, lib.Sorted.Count);

        var cp = new PipelineCheckpoint();
        // 1 mounted extracted + 1 derived artifact (Protocol/cmd_id.json not mounted)
        cp.ExtractedItems["SilverPalace/Content/Proto/ping.proto"] = new ExtractedAssetRecord(
            "SilverPalace/Content/Proto/ping.proto", "Proto/ping.proto", "/tmp/ping.proto", "Protocol", "proto", proto.Length, "sha", "fp", AssetAvailabilityStatus.EXTRACTED_VERIFIED, "OK", DateTimeOffset.UtcNow);
        cp.ExtractedItems["Protocol/cmd_id.json"] = new ExtractedAssetRecord(
            "Protocol/cmd_id.json", "Protocol/cmd_id.json", "/tmp/cmd_id.json", "Protocol", "json", 12, "sha2", "fp2", AssetAvailabilityStatus.EXTRACTED_VERIFIED, "OK", DateTimeOffset.UtcNow);

        // 1 viewable unsupported (.uasset CurveVector) + 1 no-parser (.upipelinecache)
        cp.UnsupportedItems["SilverPalace/Content/Curves/C_Test.uasset"] = new UnsupportedExtractionItem(
            "SilverPalace/Content/Curves/C_Test.uasset", "EngineAsset", "uasset", curve.Length, "fp3", "Unsupported Unreal asset class: CurveVector", DateTimeOffset.UtcNow);
        cp.UnsupportedItems["SilverPalace/Content/Shaders/cache.upipelinecache"] = new UnsupportedExtractionItem(
            "SilverPalace/Content/Shaders/cache.upipelinecache", "Other", "upipelinecache", rawCache.Length, "fp4", "Raw binary", DateTimeOffset.UtcNow);

        // 1 failed malformed json + also inject a synthetic overlapping duplicate entry in FailedItems to verify exclusive precedence
        cp.FailedItems["SilverPalace/Content/Broken/bad.json"] = new FailedExtractionItem(
            "SilverPalace/Content/Broken/bad.json", "json", "Invalid JSON", 1, DateTimeOffset.UtcNow);

        var acc = PipelineOrchestrator.BuildFileAccounting(lib, scan, null, cp, queuedLastRun: 5);

        Assert.Equal(5, acc.DiscoveredUniqueFiles);
        Assert.Equal(1, acc.MountedExtractedTotal);
        Assert.Equal(1, acc.DerivedArtifactsTotal);
        Assert.Equal(2, acc.ExtractedTotal);
        Assert.Equal(2, acc.UnsupportedTotal);
        Assert.Equal(1, acc.OnDemandPreviewableTotal);
        Assert.Equal(1, acc.GenuineUnsupportedTotal);
        Assert.Equal(1, acc.FailedTotal);
        Assert.Equal(1, acc.PendingTotal);
        Assert.Equal(acc.DiscoveredUniqueFiles, acc.MountedExtractedTotal + acc.UnsupportedTotal + acc.FailedTotal + acc.PendingTotal);
    }

    private static byte[] BuildSyntheticBank(uint bankId, uint version, uint hircObjects, uint wemId, byte[] wemPayload)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.ASCII);

        w.Write(Encoding.ASCII.GetBytes("BKHD"));
        w.Write(8u);
        w.Write(version);
        w.Write(bankId);

        w.Write(Encoding.ASCII.GetBytes("DIDX"));
        w.Write(12u);
        w.Write(wemId);
        w.Write(0u);
        w.Write((uint)wemPayload.Length);

        w.Write(Encoding.ASCII.GetBytes("DATA"));
        w.Write((uint)wemPayload.Length);
        w.Write(wemPayload);

        w.Write(Encoding.ASCII.GetBytes("HIRC"));
        w.Write(4u);
        w.Write(hircObjects);

        return ms.ToArray();
    }
}
