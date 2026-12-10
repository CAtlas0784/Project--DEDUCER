using System.Text;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;
using Deducer.Media;

namespace Deducer.App.Tests;

public class NiagaraGpuShaderTests
{
    [Fact]
    public void DxilToJs_translates_minimal_compute_shader_with_atomics_and_texload()
    {
        const string sampleIr = """
            ; cbuffer
            ; Resource Bindings:
            ; Name                                 Type  Format         Dim      ID      HLSL Bind  Count
            ; ------------------------------ ---------- ------- ----------- ------- -------------- ------
            ;                                   cbuffer      NA          NA     CB0            cb0     1
            ;                                   texture     f32          2d      T3             t3     1
            ;                                       UAV     u32         buf      U2             u2     1
            %"hostlayout.$Globals" = type { <3 x i32>, i32, float }
            @"\01?GroupSharedIndex@@3PAIA" = external addrspace(3) global [64 x i32], align 4
            define void @SimulateMainComputeCS() {
              %1 = call %dx.types.Handle @dx.op.createHandleFromBinding(i32 217, %dx.types.ResBind { i32 2, i32 2, i32 0, i8 1 }, i32 2, i1 false)
              %2 = call %dx.types.Handle @dx.op.createHandleFromBinding(i32 217, %dx.types.ResBind { i32 3, i32 3, i32 0, i8 0 }, i32 3, i1 false)
              %3 = call %dx.types.Handle @dx.op.createHandleFromBinding(i32 217, %dx.types.ResBind { i32 0, i32 0, i32 0, i8 2 }, i32 0, i1 false)
              %4 = call i32 @dx.op.threadId.i32(i32 93, i32 0)
              %5 = call %dx.types.ResRet.i32 @dx.op.textureLoad.i32(i32 66, %dx.types.Handle %2, i32 %4, i32 0, i32 0, i32 undef, i32 undef, i32 undef, i32 undef)
              %6 = extractvalue %dx.types.ResRet.i32 %5, 0
              %7 = call i32 @dx.op.atomicBinOp.i32(i32 78, %dx.types.Handle %1, i32 7, i32 0, i32 undef, i32 undef, i32 %6)
              %8 = sitofp i32 %7 to float
              %9 = call i1 @dx.op.isSpecialFloat.f32(i32 8, float %8)
              %10 = call float @dx.op.dot2.f32(i32 54, float %8, float 1.0, float 2.0, float 3.0)
              br i1 %9, label %11, label %12
            ; <label>:11
              ret void
            ; <label>:12
              ret void
            }
            """;

        var js = DxilToJs.Translate(sampleIr);
        Assert.Contains("export default function run(rt)", js);
        Assert.Contains("rt.texLoad(3,", js);
        Assert.Contains("rt.atomic(2, 7,", js);
        Assert.Contains("Number.isNaN(", js);
    }

    private static (GameLibrary Lib, Packages Pkgs, MaterialReader Mats, NiagaraGpuShaderExtractor Extractor)? TryOpenLive()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        // CI has no game: the settings loader throws when it cannot find Silver Palace, which means "skip" here.
        DeducerSettings settings;
        try { settings = DeducerSettings.Load(root); }
        catch (Deducer.Core.Config.ConfigException) { return null; }
        if (string.IsNullOrWhiteSpace(settings.GameDir) || !Directory.Exists(settings.GameDir)) return null;
        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(root, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var mats = new MaterialReader(pkgs);
        var cacheDir = Path.Combine(Path.GetTempPath(), "deducer-gpu-test-cache");
        var cache = new DiskCache(cacheDir, pkgs.Stamp(), settings.GameDir);
        var extractor = new NiagaraGpuShaderExtractor(pkgs, cache);
        return (lib, pkgs, mats, extractor);
    }

    [Fact]
    public void ReadVmProgram_extracts_gpu_shader_metadata_and_translated_js()
    {
        var live = TryOpenLive();
        if (live == null) return;
        using var lib = live.Value.Lib;

        var reader = new NiagaraVfxReader(live.Value.Pkgs, live.Value.Mats, live.Value.Extractor);
        var dustPath = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("NS_OPW_AirborneDust_002.uasset", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(dustPath);

        var dust = reader.ReadVmProgram(dustPath!);
        Assert.NotNull(dust);
        var empty003 = dust!.Emitters.FirstOrDefault(e => e.Name == "Empty003");
        Assert.NotNull(empty003);
        Assert.Equal("GPUComputeSim", empty003!.SimTarget);
        Assert.NotNull(empty003.GpuShader);
        Assert.Equal(40, empty003.GpuShader!.Hash.Length);
        Assert.NotEmpty(empty003.GpuShader.Attributes);
        Assert.Contains(empty003.GpuShader.DataInterfaces, d => d.Kind == "curve");
        Assert.Contains(empty003.GpuShader.DataInterfaces, d => d.Kind == "vectorField" && !string.IsNullOrEmpty(d.FieldPath));

        var jsBytes = live.Value.Extractor.GetTranslatedJs(empty003.GpuShader.Hash);
        if (jsBytes != null)
        {
            var js = Encoding.UTF8.GetString(jsBytes);
            Assert.Contains("export default function run(rt)", js);
        }

        var glassPath = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("NS_C000_A001_S001_C020_Shot024_Glass_01.uasset", StringComparison.OrdinalIgnoreCase));
        if (glassPath != null)
        {
            var glass = reader.ReadVmProgram(glassPath);
            Assert.NotNull(glass);
            var gpuEmitter = glass!.Emitters.FirstOrDefault(e => e.SimTarget == "GPUComputeSim" && e.GpuShader != null);
            Assert.NotNull(gpuEmitter);
            Assert.Equal(40, gpuEmitter!.GpuShader!.Hash.Length);
        }
    }
}
