using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Deducer.App;

internal sealed record Request(string Method, string Path, IReadOnlyDictionary<string, string> Query, byte[] Body, string? Range);

internal sealed record Reply(int Status, string ContentType, ReadOnlyMemory<byte> Body, string ExtraHeaders = "")
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new LongConverter(), new ULongConverter() },
    };

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".js"] = "text/javascript", [".css"] = "text/css", [".svg"] = "image/svg+xml",
        [".png"] = "image/png", [".json"] = "application/json", [".woff2"] = "font/woff2", [".wasm"] = "application/wasm",
    };

    public string Reason => Status switch { 200 => "OK", 206 => "Partial Content", 404 => "Not Found", 416 => "Range Not Satisfiable", _ => "Error" };

    public static Reply Json(object? value, int status = 200) =>
        new(status, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions));

    public static Reply Error(int status, string message) => Json(new { error = message }, status);

    public static Reply Bytes(byte[] data, string type = "application/octet-stream") => new(200, type, data);

    /// <summary>Answers a single <c>bytes=a-b</c> range; anything else gets the whole file.</summary>
    public static Reply Ranged(byte[] data, string type, string? range)
    {
        const string accept = "Accept-Ranges: bytes";
        if (range == null || !range.StartsWith("bytes=") || range.Contains(',')) return new(200, type, data, accept);
        var parts = range[6..].Split('-');
        if (parts.Length != 2) return new(200, type, data, accept);
        var hasStart = long.TryParse(parts[0], out var start);
        var hasEnd = long.TryParse(parts[1], out var end);
        if (!hasStart && !hasEnd) return new(200, type, data, accept);
        if (!hasStart) (start, end) = (Math.Max(0, data.Length - end), data.Length - 1);
        else if (!hasEnd || end >= data.Length) end = data.Length - 1;
        if (start >= data.Length || start > end) return new(416, type, default, $"{accept}\r\nContent-Range: bytes */{data.Length}");
        return new(206, type, data.AsMemory((int)start, (int)(end - start + 1)), $"{accept}\r\nContent-Range: bytes {start}-{end}/{data.Length}");
    }

    /// <summary>A file of the built UI. <paramref name="path"/> is the URL path without its leading slash, already decoded.</summary>
    public static Reply StaticFile(string folder, string path)
    {
        if (path == "") path = "index.html";
        string file;
        try { file = Core.Config.PathGuard.Resolve(folder, path); }
        catch (ArgumentException) { return Error(404, "not found"); }
        return File.Exists(file)
            ? Bytes(File.ReadAllBytes(file), Types.GetValueOrDefault(Path.GetExtension(file), "application/octet-stream"))
            : Error(404, "not found");
    }

    /// <summary>JavaScript numbers are exact only up to 2^53, so larger ids travel as text.</summary>
    private const long Exact = 1L << 53;

    private sealed class LongConverter : JsonConverter<long>
    {
        public override long Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetInt64();
        public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
        {
            if (value is <= Exact and >= -Exact) writer.WriteNumberValue(value);
            else writer.WriteStringValue(value.ToString());
        }
    }

    private sealed class ULongConverter : JsonConverter<ulong>
    {
        public override ulong Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetUInt64();
        public override void Write(Utf8JsonWriter writer, ulong value, JsonSerializerOptions options)
        {
            if (value <= Exact) writer.WriteNumberValue(value);
            else writer.WriteStringValue(value.ToString());
        }
    }
}
