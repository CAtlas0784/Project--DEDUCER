using System.Text;

namespace Deducer.Core.Patches;

/// <param name="Op"><c>" "</c> same, <c>"-"</c> removed, <c>"+"</c> added.</param>
public sealed record DiffLine(string Op, string Text);
public sealed record Hunk(int OldStart, int OldCount, int NewStart, int NewCount, IReadOnlyList<DiffLine> Lines);

public static class TextDiff
{
    private const int Context = 3;
    // Beyond this many edits the middle is reported as one replaced block instead of an exact diff.
    private const int MaxEdits = 2000;

    /// <summary>Text of a file, or null when it is binary.</summary>
    public static string? Decode(byte[] data)
    {
        try
        {
            string text;
            if (data is [0xFF, 0xFE, ..]) text = Encoding.Unicode.GetString(data, 2, data.Length - 2);
            else if (data is [0xFE, 0xFF, ..]) text = Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
            else text = new UTF8Encoding(false, true).GetString(data).TrimStart('﻿');
            return text.Contains('\0') ? null : text;
        }
        catch (DecoderFallbackException) { return null; }
    }

    public static IReadOnlyList<Hunk> Compare(string before, string after)
    {
        var (a, b) = (Lines(before), Lines(after));
        var head = 0;
        while (head < a.Length && head < b.Length && a[head] == b[head]) head++;
        var tail = 0;
        while (tail < a.Length - head && tail < b.Length - head && a[^(tail + 1)] == b[^(tail + 1)]) tail++;
        return Group([.. Same(a[..head]), .. Myers(a[head..^tail], b[head..^tail]), .. Same(a[^tail..])]);
    }

    private static IEnumerable<DiffLine> Same(string[] lines) => lines.Select(t => new DiffLine(" ", t));

    private static string[] Lines(string s)
    {
        var lines = s.ReplaceLineEndings("\n").Split('\n');
        return lines[^1] == "" ? lines[..^1] : lines;
    }

    private static List<DiffLine> Myers(string[] a, string[] b)
    {
        var max = Math.Min(a.Length + b.Length, MaxEdits);
        var v = new int[2 * max + 2];
        var trace = new List<int[]>();
        var found = -1;
        for (var d = 0; d <= max && found < 0; d++)
        {
            // Walking back only needs diagonals -d..d of the previous round.
            trace.Add(v[(max - d)..(max + d + 1)]);
            for (var k = -d; k <= d; k += 2)
            {
                var x = k == -d || k != d && v[max + k - 1] < v[max + k + 1] ? v[max + k + 1] : v[max + k - 1] + 1;
                var y = x - k;
                while (x < a.Length && y < b.Length && a[x] == b[y]) { x++; y++; }
                v[max + k] = x;
                if (x < a.Length || y < b.Length) continue;
                found = d;
                break;
            }
        }
        if (found < 0)
            return [.. a.Select(t => new DiffLine("-", t)), .. b.Select(t => new DiffLine("+", t))];

        var result = new List<DiffLine>();
        int px = a.Length, py = b.Length;
        for (var d = found; d > 0; d--)
        {
            var k = px - py;
            var down = k == -d || k != d && trace[d][k - 1 + d] < trace[d][k + 1 + d];
            var x = trace[d][(down ? k + 1 : k - 1) + d];
            for (var stop = down ? x : x + 1; px > stop; py--) result.Add(new DiffLine(" ", a[--px]));
            result.Add(down ? new DiffLine("+", b[--py]) : new DiffLine("-", a[--px]));
        }
        while (px > 0) result.Add(new DiffLine(" ", a[--px]));
        result.Reverse();
        return result;
    }

    private static List<Hunk> Group(DiffLine[] lines)
    {
        var hunks = new List<Hunk>();
        int oldLine = 1, newLine = 1, at = 0;
        while (at < lines.Length)
        {
            if (lines[at].Op == " ")
            {
                at++; oldLine++; newLine++;
                continue;
            }
            var start = Math.Max(0, at - Context);
            var lead = at - start;
            int end = at, quiet = 0;
            for (var i = at; i < lines.Length && quiet <= 2 * Context; i++)
            {
                quiet = lines[i].Op == " " ? quiet + 1 : 0;
                if (quiet == 0) end = i + 1;
            }
            var part = lines[start..Math.Min(lines.Length, end + Context)];
            var (o, n) = (part.Count(l => l.Op != "+"), part.Count(l => l.Op != "-"));
            hunks.Add(new Hunk(oldLine - lead, o, newLine - lead, n, part));
            oldLine += o - lead;
            newLine += n - lead;
            at = start + part.Length;
        }
        return hunks;
    }
}
