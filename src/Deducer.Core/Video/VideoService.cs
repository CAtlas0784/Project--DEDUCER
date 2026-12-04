using Deducer.Core.Archives;

namespace Deducer.Core.Video;

/// <summary>What the packet structure says about masking past byte 0x40.</summary>
/// <param name="SuperframesOk">Packets whose trailing superframe index adds up, out of <paramref name="Superframes"/>.</param>
/// <param name="InvalidFrames">Frames whose header or tile size chain is broken.</param>
public sealed record MaskReport(int Packets, int Frames, int InvalidFrames, int Superframes, int SuperframesOk, int DeepChecks, int DeepPassed)
{
    /// <summary>
    /// <c>plain</c>: every structural check past byte 0x40 passed. <c>masked</c>: many failed. <c>unknown</c>: in between,
    /// or nothing to check. Pictures are not decoded here.
    /// </summary>
    public string Verdict =>
        InvalidFrames * 20 > Frames || (DeepChecks - DeepPassed) * 10 > DeepChecks ? "masked"
        : InvalidFrames == 0 && DeepChecks > 0 && DeepPassed == DeepChecks && SuperframesOk == Superframes ? "plain" : "unknown";

    public static MaskReport Analyze(IvfStream ivf)
    {
        var parser = new Vp9Parser();
        int frames = 0, invalid = 0, supers = 0, supersOk = 0, deep = 0, passed = 0;
        foreach (var packet in ivf.Frames)
        {
            var data = packet.Data.Span;
            var (parts, hasIndex, indexOk) = Vp9Parser.SplitPacket(data);
            if (hasIndex) supers++;
            if (hasIndex && indexOk) supersOk++;
            foreach (var (start, length) in parts)
            {
                var f = parser.Read(data.Slice(start, length), start);
                frames++;
                if (!f.Valid) invalid++;
                deep += f.DeepChecks;
                passed += f.DeepPassed;
            }
        }
        return new MaskReport(ivf.Frames.Count, frames, invalid, supers, supersOk, deep, passed);
    }
}

public sealed record VideoItem(string Path, string Name, long Size);
public sealed record VideoInfo(string Path, int Width, int Height, double Fps, int Frames, double Duration, MaskReport Mask);

/// <summary>Maps to the 422 answer of the contract.</summary>
public sealed class VideoEncryptedException(string path) : Exception($"the video frames look encrypted: {path}");

public sealed class VideoService(GameLibrary library)
{
    private const int Cached = 2;
    private readonly LinkedList<(FileCopy Copy, VideoInfo Info, byte[]? Webm)> _recent = new();

    public IReadOnlyList<VideoItem> List() => library.Sorted.Where(f => f.Ext == "usm")
        .Select(f => new VideoItem(f.Path, f.Name, f.Latest.Info.Size)).ToArray();

    public VideoInfo Info(string path) => Open(path).Info;

    /// <summary>The whole WebM file; serve byte ranges from it.</summary>
    /// <exception cref="VideoEncryptedException">The packet structure says the frames are masked.</exception>
    public byte[] Webm(string path) => Open(path).Webm ?? throw new VideoEncryptedException(path);

    private (VideoInfo Info, byte[]? Webm) Open(string path)
    {
        var entry = library.Get(path);
        if (entry.Ext != "usm") throw new ArgumentException($"not a video: {path}");
        lock (_recent)
        {
            foreach (var r in _recent)
                if (r.Copy == entry.Latest) return (r.Info, r.Webm);
            var ivf = UsmDemuxer.ParseIvf(UsmDemuxer.VideoPayload(entry.Latest.Read()));
            var mask = MaskReport.Analyze(ivf);
            var info = new VideoInfo(entry.Path, ivf.Width, ivf.Height, ivf.Fps, ivf.Frames.Count, ivf.Duration, mask);
            var webm = mask.Verdict == "masked" ? null : WebmMuxer.Mux(ivf);
            _recent.AddFirst((entry.Latest, info, webm));
            if (_recent.Count > Cached) _recent.RemoveLast();
            return (info, webm);
        }
    }
}
