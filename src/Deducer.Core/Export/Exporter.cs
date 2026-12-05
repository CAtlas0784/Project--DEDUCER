using System.Text.Encodings.Web;
using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Protocol;
using Deducer.Core.Tables;
using Deducer.Core.Video;

namespace Deducer.Core.Export;

public sealed record ExportError(string Path, string Error);
public sealed record ExportResult(IReadOnlyList<string> Written, IReadOnlyList<ExportError> Errors);

/// <summary>Writes files under <c>output_dir</c> and nowhere else.</summary>
public sealed class Exporter(DeducerSettings settings, GameLibrary library, TableService tables, VideoService videos, ProtocolService protocol)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <param name="kind"><c>raw</c> as stored, <c>json</c> decoded table, <c>webm</c> playable video,
    /// <c>protocol</c> every .proto plus <c>cmd_id.json</c> (<paramref name="paths"/> is ignored).</param>
    public ExportResult Export(IEnumerable<string> paths, string kind)
    {
        var written = new List<string>();
        var errors = new List<ExportError>();
        IEnumerable<(string Path, string Target, Func<byte[]> Content)> jobs = kind switch
        {
            "raw" => paths.Select(p => (p, "raw/" + p, Make(() => library.Read(p)))),
            "json" => paths.Select(p => (p, "tables/" + p + ".json", Make(() => JsonSerializer.SerializeToUtf8Bytes(tables.Load(p), Json)))),
            "webm" => paths.Select(p => (p, "videos/" + p + ".webm", Make(() => videos.Webm(p)))),
            "protocol" => protocol.Files.Select(f => (f.Path, "protocol/" + f.Path, Make(() => library.Read(f.Path))))
                .Append(("cmd_id.json", "protocol/cmd_id.json", Make(() => JsonSerializer.SerializeToUtf8Bytes(protocol.AllCommands, Json)))),
            _ => throw new ArgumentException($"unknown export kind: {kind}"),
        };
        foreach (var (path, target, content) in jobs)
        {
            try { written.Add(Write(target, content())); }
            catch (Exception e) { errors.Add(new ExportError(path, e.Message)); }
        }
        return new ExportResult(written, errors);

        static Func<byte[]> Make(Func<byte[]> f) => f;
    }

    /// <summary>Saves bytes produced elsewhere (glTF, PNG) under <c>output_dir</c>; returns the full path.</summary>
    public string Write(string relative, byte[] content)
    {
        PathGuard.RequireOutside(settings.OutputDir, settings.GameDir, "output_dir");
        var file = PathGuard.Resolve(settings.OutputDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, content);
        return file;
    }

    /// <summary>Writes a large file in pieces: the first piece starts it again, the rest add to the end or at a byte offset.</summary>
    public string Append(string relative, byte[] content, bool first, long? offset = null)
    {
        PathGuard.RequireOutside(settings.OutputDir, settings.GameDir, "output_dir");
        var file = PathGuard.Resolve(settings.OutputDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var stream = new FileStream(file, first ? FileMode.Create : FileMode.OpenOrCreate, FileAccess.Write);
        if (offset.HasValue) stream.Seek(offset.Value, SeekOrigin.Begin);
        else if (!first) stream.Seek(0, SeekOrigin.End);
        stream.Write(content);
        return file;
    }
}
