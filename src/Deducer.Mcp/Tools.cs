using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Media;

namespace Deducer.Mcp;

using Row = IReadOnlyDictionary<string, object?>;

/// <summary>The eight tools. Each reply is short text.</summary>
internal sealed class Tools(Func<GameServices> open)
{
    public string Call(string name, JsonElement arguments)
    {
        var (a, s) = (new Args(arguments), open());
        return name switch
        {
            "status" => Status(s), "find" => Find(s, a), "table" => Table(s, a), "text" => Text(s, a),
            "patch" => Patch(s, a), "proto" => Proto(s, a), "info" => Info(s, a), "export" => Export(s, a),
            _ => throw new ArgumentException($"unknown tool: {name}"),
        };
    }

    private static string Status(GameServices s)
    {
        var c = s.Library.Counts;
        var extra = s.KnownIndex != null ? $"\nknown index: {s.KnownIndex.Records.Count} paths in {s.KnownIndex.ContainerCounts.Count} containers (build {s.KnownIndex.Metadata.SourceBuild})" : "";
        return $"version {s.Library.Version}\nreadable: {c.Files} files in {c.Paks} pak + {c.Utocs} utoc\n" +
               $"locked: {c.LockedPaks} pak + {c.LockedUtocs} utoc, {s.Library.Locked.Sum(l => l.Bytes) >> 20} MB\n" +
               $"text languages: {string.Join(' ', s.Tables.Languages.Select(l => l.Lang).Distinct().Order())}{extra}";
    }

    private static string Find(GameServices s, Args a)
    {
        var (q, offset, limit) = (a.Text("q"), a.Offset, a.Limit);
        switch (a.Text("kind") ?? "file")
        {
            case "file":
                var files = s.Library.Search(q, offset: offset, limit: limit);
                return a.Page("path\tsize", files.Items.Select(f => Format.Join(f.Path, f.Size)).ToArray(), files.Total);
            case "table":
                var tables = s.Tables.List(q, offset, limit);
                return a.Page("path", tables.Items.Select(t => t.Path).ToArray(), tables.Total);
            case "model":
                var models = s.Media.Models(q, null, offset, limit);
                return a.Page("path\tkind\tsize", models.Items.Select(m => Format.Join(m.Path, m.Kind, m.Size)).ToArray(), models.Total);
            case "anim":
                var anims = s.Media.Anims(null, q, offset, limit);
                return a.Page("path\tseconds\tadditive", anims.Items.Select(x => Format.Join(x.Path, x.Duration, x.Additive == "none" ? "" : x.Additive)).ToArray(), anims.Total);
            case "sequence":
                var sequences = s.Media.Sequences(q, offset, limit);
                return a.Page("path\tsize", sequences.Items.Select(x => Format.Join(x.Path, x.Size)).ToArray(), sequences.Total);
            case "video":
                return a.Page("path\tsize", s.Videos.List().Where(v => Matches(v.Path, q)).Select(v => Format.Join(v.Path, v.Size)).ToArray());
            case "locked":
                if (s.KnownIndex != null && !string.IsNullOrEmpty(q))
                {
                    var knownHits = s.KnownIndex.Search(q, offset: offset, limit: limit);
                    if (knownHits.Total > 0)
                        return a.Page("container\tpath\tcategory\tstatus", knownHits.Items.Select(k => Format.Join(k.ContainerName, k.PackagePath, k.Category, k.Status)).ToArray(), knownHits.Total);
                }
                if (s.Scan != null)
                {
                    var containers = s.Scan.Containers.Where(c => c.PayloadStatus != Core.Archives.ContainerPayloadStatus.READABLE &&
                        (Matches(c.ContainerName, q) || Matches(c.PackageFolder, q))).ToArray();
                    return a.Page("pack\ttype\tkeyStatus\tindexStatus\tknownPaths\tbytes",
                        containers.Select(c => Format.Join(c.ContainerName, c.FileType, c.KeyStatus, c.IndexStatus, c.KnownPathCount, c.FileSizeBytes)).ToArray());
                }
                return a.Page("pack\tcategory\tbytes\tpackages", s.Library.SearchLocked(q).Select(l => Format.Join(l.Name, l.Category, l.Bytes, l.Packages)).ToArray());
            case var other: throw new ArgumentException($"unknown kind: {other}");
        }
    }

    private static string Table(GameServices s, Args a)
    {
        var t = s.Tables.Load(Path(s, a.Need("path"), "data"), a.Int("patch"));
        var names = t.Columns.Select(c => c.Name).ToArray();
        if (!a.Any("fields", "filter", "groupBy", "offset", "limit"))
            return Format.Page($"{t.Name}: {t.Rows.Count} rows\ncolumn\ttype\tcomment",
                t.Columns.Select(c => Format.Join(c.Name, t.ListColumns.Contains(c.Name) ? $"list {c.Type}" : c.Repeated ? $"repeated {c.Type}" : c.Type, c.Comment)).ToArray(),
                0, t.Columns.Count, a.MaxChars);
        string Column(string name) => names.FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"no column: {name}");
        var rows = t.Rows.Where(Format.Filter(a.Text("filter"), names)).ToArray();
        if (a.Text("groupBy") is { } group)
        {
            var column = Column(group);
            return a.Page($"{column}\tcount", rows.GroupBy(r => Format.Cell(r.GetValueOrDefault(column))).OrderByDescending(g => g.Count())
                .Select(g => $"{g.Key}\t{g.Count()}").ToArray());
        }
        var (head, lines) = Format.Table(rows.Skip(a.Offset).Take(a.Limit).ToArray(), a.List("fields") is { Count: > 0 } f ? f.Select(Column).ToArray() : names);
        return a.Page(head, lines, rows.Length);
    }

    private static string Text(GameServices s, Args a)
    {
        var lang = a.Text("lang") ?? s.Settings.Language;
        var ids = a.List("ids").ToHashSet();
        if (ids.Count > 0)
            return a.Page("id\ttext", s.Tables.Text(lang, null, 0, int.MaxValue).Items.Where(r => ids.Contains(Format.Cell(r["id"]))).Select(Line).ToArray());
        var page = s.Tables.Text(lang, a.Text("q"), a.Offset, a.Limit);
        return a.Page("id\ttext", page.Items.Select(Line).ToArray(), page.Total);

        static string Line(Row r) => Format.Join(r["id"], r["text"]);
    }

    private static string Patch(GameServices s, Args a)
    {
        var q = a.Text("q");
        if (a.Text("path") is not { } path)
            return a.Page("patch\tversion\tkind\tpath", s.Patches.List().Where(p => a.Int("patch") is not { } n || p.Patch == n)
                .SelectMany(p => p.Files.Where(f => Matches(f.Path, q)).Select(f => Format.Join(p.Patch, p.Version, f.Kind, f.Path))).ToArray());
        path = Path(s, path);
        var d = s.Patches.Diff(path, a.Int("patch") ?? s.Library.Get(path).Copies.Max(c => c.Patch));
        var lines = new List<string>();
        foreach (var r in d.Changed ?? []) lines.AddRange(r.Fields.Select(f => $"~ {Format.Cell(r.Key)} {f.Name}: {Format.Cell(f.Before)} -> {Format.Cell(f.After)}"));
        lines.AddRange((d.Added ?? []).Select(r => "+ " + Show(r)));
        lines.AddRange((d.Removed ?? []).Select(r => "- " + Show(r)));
        foreach (var h in d.Hunks ?? [])
        {
            lines.Add($"@@ -{h.OldStart},{h.OldCount} +{h.NewStart},{h.NewCount} @@");
            lines.AddRange(h.Lines.Select(l => l.Op + l.Text));
        }
        var from = d.From == null ? "new" : d.From.Patch == 0 ? "base" : d.From.Version;
        return a.Page($"{from} -> {d.To.Version}, {d.FromSize} -> {d.ToSize} bytes{(d.Identical ? ", identical" : "")}" +
            (d.Kind == "table" ? $", key {d.Key}, rows changed {d.Changed?.Count} added {d.Added?.Count} removed {d.Removed?.Count}" : ""),
            lines.Where(l => Matches(l, q)).ToArray());

        static string Show(Row r) => string.Join(' ', r.Select(c => (c.Key, Value: Format.Cell(c.Value)))
            .Where(c => c.Value is not ("" or "[]" or "{}")).Select(c => $"{c.Key}={c.Value}"));
    }

    private static string Proto(GameServices s, Args a)
    {
        if (a.Text("message") is not { } message)
            return a.Page("id\tname\tmessage\tcomment", s.Protocol.Commands(a.Text("q")).Select(c => Format.Join(c.Id, c.Name, c.Message, c.Comment)).ToArray());
        var found = s.Protocol.Files.Where(f => f.Messages.Contains(message, StringComparer.OrdinalIgnoreCase))
            .Select(f => Format.Message(s.Protocol.Text(f.Path), message) is { } text ? $"// {f.Name}.proto\n{text}" : null).OfType<string>().ToArray();
        return found.Length > 0 ? Format.Cut(string.Join('\n', found), a.MaxChars - 1) : throw new FileNotFoundException($"no message: {message}");
    }

    private static string Info(GameServices s, Args a)
    {
        var requested = a.Need("path");
        string path;
        try { path = Path(s, requested); }
        catch (FileNotFoundException) when (s.KnownIndex?.FindByPath(requested) is { } known)
        {
            return $"known locked path\tcontainer={known.ContainerName}\tstatus={known.Status}\tcategory={known.Category}\tbuild={known.SourceBuild}\treason={known.StatusReason}";
        }
        if (path.EndsWith(".usm", StringComparison.OrdinalIgnoreCase))
        {
            var v = s.Videos.Info(path);
            return $"video {v.Width}x{v.Height}, {v.Fps:0.##} fps, {v.Duration:0.##} s, {v.Frames} frames, encryption check: {v.Mask.Verdict}";
        }
        if (s.Media.Models(path, null, 0, 1).Items.FirstOrDefault() is { } model)
        {
            var m = s.Media.ReadModel(path);
            var (min, max) = m.Bounds();
            return $"{model.Kind} model, vertices per LOD {string.Join('/', m.Lods.Select(l => l.VertexCount))}, size {string.Join(" x ", min.Zip(max, (x, y) => $"{y - x:0.##}"))} m, " +
                   $"{m.Bones?.Count ?? 0} bones, {m.Morphs.Count} morphs\nmaterials {string.Join(' ', m.Materials.Select(x => x.Name).Distinct())}" +
                   (model.Kind == "skeletal" ? $"\n{s.Media.Anims(path, null, 0, 1).Total} anims, parts {string.Join(' ', s.Media.Character(path).Parts.Select(p => p.Path[(p.Path.LastIndexOf('/') + 1)..]))}" : "");
        }
        if (s.Media.Anims(null, path, 0, 1).Items.FirstOrDefault() is { } anim)
        {
            var d = s.Media.ReadAnim(path);
            return $"anim {anim.Duration:0.###} s, {anim.Frames} frames, additive {anim.Additive}, {d.Bones.Count} bones, {d.Curves.Count} curves, skeleton {anim.Skeleton}";
        }
        if (s.Media.Sequences(path, 0, 1).Items.Count > 0)
        {
            var q = s.Media.ReadSequence(path);
            return $"sequence {q.Start:0.##}-{q.End:0.##} s at {q.Fps:0.##} fps, {q.Bindings.Count} bindings, tracks {string.Join(' ', q.Tracks.GroupBy(t => t.Type).Select(g => $"{g.Key}:{g.Count()}"))}" +
                   $"\nmissing {q.Missing.Count}" + string.Concat(q.Missing.Take(20).Select(m => $"\n{m.Reason} {m.Path}"));
        }
        var j = Container.Unpack(s.Media.Texture(path), "DTEX").Json;
        return $"texture {j.GetProperty("width")}x{j.GetProperty("height")} {j.GetProperty("format").GetString()}, {j.GetProperty("mips").GetArrayLength()} mips{(j.GetProperty("srgb").GetBoolean() ? ", sRGB" : "")}";
    }

    private static string Export(GameServices s, Args a)
    {
        var kind = a.Need("kind");
        var r = s.Export(a.List("paths").Select(p => Path(s, p)).ToArray(), kind, a.Text("anim"));
        return string.Join('\n', r.Written.Take(20).Select(w => $"{w}\t{new FileInfo(w).Length} bytes")
            .Concat(r.Errors.Take(20).Select(e => $"error {e.Path}: {e.Error}")).Append($"{r.Written.Count} written, {r.Errors.Count} failed"));
    }

    private static bool Matches(string text, string? q) => q == null || text.Contains(q, StringComparison.OrdinalIgnoreCase);

    /// <summary>A full path, or a file name when only one file has it.</summary>
    private static string Path(GameServices s, string path, string? ext = null)
    {
        if (s.Library.Files.ContainsKey(path)) return path;
        var hits = s.Library.Sorted.Where(f => (ext == null ? f.Ext is not ("ubulk" or "uptnl" or "uexp") : f.Ext == ext) &&
            (f.Path.EndsWith("/" + path, StringComparison.OrdinalIgnoreCase) || f.Name.Equals(path, StringComparison.OrdinalIgnoreCase))).Take(6).ToArray();
        return hits.Length switch
        {
            1 => hits[0].Path,
            0 => throw new FileNotFoundException($"not found: {path}"),
            _ => throw new ArgumentException($"several files fit:\n{string.Join('\n', hits.Select(h => h.Path))}"),
        };
    }

    private sealed class Args(JsonElement e)
    {
        public bool Any(params string[] names) => names.Any(n => Get(n) != null);
        private JsonElement? Get(string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

        public string? Text(string name) => Get(name) is not { } v ? null : v.ValueKind == JsonValueKind.String
            ? v.GetString() is { Length: > 0 } s ? s : null : throw new ArgumentException($"{name} must be text");
        public string Need(string name) => Text(name) ?? throw new ArgumentException($"missing: {name}");
        public int? Int(string name) => Get(name) is not { } v ? null
            : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= 0 ? n : throw new ArgumentException($"{name} must be a whole number, 0 or more");
        public IReadOnlyList<string> List(string name) => Get(name) is not { } v ? [] : v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : x.GetRawText()).ToArray() : throw new ArgumentException($"{name} must be a list");

        public int Offset => Int("offset") ?? 0;
        public int Limit => Math.Clamp(Int("limit") ?? 20, 1, 200);
        public int MaxChars => Math.Clamp(Int("maxChars") ?? 4000, 200, 20000);
        public string Page(string head, IReadOnlyList<string> rows, int total) => Format.Page(head, rows, Offset, total, MaxChars);
        public string Page(string head, IReadOnlyList<string> all) => Page(head, all.Skip(Offset).Take(Limit).ToArray(), all.Count);
    }
}
