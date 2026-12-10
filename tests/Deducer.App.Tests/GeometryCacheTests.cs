using CUE4Parse.UE4.Assets.Exports.GeometryCache;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;
using Deducer.Media;

namespace Deducer.App.Tests;

public class GeometryCacheTests
{
    private const string Blade = "SilverPalace/Content/ArtRes/SeqRes/Chapter000/Act001/Sec001/Cut020/Shot008a/FX/Meshs/Abc_0_1_1_20_shot08a_v2";

    /// <summary>Every decoded frame must span exactly the bounds Unreal stored in that frame's header.</summary>
    [Fact]
    public void Decoded_frames_match_the_bounds_in_their_headers()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        if (!File.Exists(Path.Combine(root, "config", "settings.json"))) return;
        var settings = DeducerSettings.Load(root);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;
        var scan = ContainerScanner.Scan(settings.GameDir, KeyDiscoveryService.DiscoverAll(root, settings, new SecureKeyStore()));
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var track = new Packages(lib.Provider).Load(Blade).GetExports().OfType<UGeometryCacheTrackStreamable>().First();

        Assert.NotEmpty(track.Chunks);
        foreach (var chunk in track.Chunks)
        {
            var data = chunk.BulkData.Data!;
            var frame = GeometryCacheDecoder.Decode(data);
            var vertices = frame.Positions.Length / 3;
            var bounds = 20 + BitConverter.ToInt32(data, 16) * 12; // header, batch count, batches
            for (var axis = 0; axis < 3; axis++)
            {
                var values = Enumerable.Range(0, vertices).Select(i => frame.Positions[i * 3 + axis]).ToArray();
                Assert.Equal(BitConverter.ToSingle(data, bounds + axis * 4), values.Min(), 0.05);
                Assert.Equal(BitConverter.ToSingle(data, bounds + 12 + axis * 4), values.Max(), 0.05);
            }
            Assert.All(frame.Indices, i => Assert.True(i < vertices));
        }
    }
}
