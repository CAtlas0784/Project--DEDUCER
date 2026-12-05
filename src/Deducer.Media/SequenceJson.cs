using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Deducer.Media;

/// <summary>Small readers for the JSON CUE4Parse writes.</summary>
internal static partial class SequenceJson
{
    [GeneratedRegex(@"^(?<package>.+)\.(?<index>\d+)$")] private static partial Regex ExportPath();

    /// <summary>Object references are written as <c>package.exportIndex</c>.</summary>
    public static (string Package, int Index)? Reference(JToken? reference) =>
        Text((reference as JObject)?["ObjectPath"]) is { } path && ExportPath().Match(path) is { Success: true } m
            ? (m.Groups["package"].Value, int.Parse(m.Groups["index"].Value))
            : null;

    public static double Number(JToken? t, double fallback) => t is { Type: JTokenType.Integer or JTokenType.Float } ? t.Value<double>() : fallback;
    public static string? Text(JToken? t) => t?.Type == JTokenType.String ? t.Value<string>() : null;
    public static string? Guid(JToken? t) => Text(t) is { } g && g.Any(c => c is not ('0' or '-')) ? g : null;
    public static string Type(JToken e) => Text(e["Type"]) ?? "";
    public static JToken Props(JToken e) => e["Properties"] ?? new JObject();
    public static IEnumerable<JToken> Items(JToken? t) => t as JArray ?? Enumerable.Empty<JToken>();
    public static double Rate(JToken? t, double fallback) => t is JObject ? Number(t["Numerator"], fallback) / Math.Max(1, Number(t["Denominator"], 1)) : fallback;

    /// <summary>Older engines store a number, newer ones a time-warp struct.</summary>
    public static double PlayRate(JToken? t) => t is JObject ? Number(t["PlayRate"], 1) : Number(t, 1);

    public static (double Start, double End) Range(JToken? range, double tick, double openStart, double openEnd)
    {
        double Bound(JToken? b, double open) => BoundIsOpen(b?["Type"]) ? open : Number(b?["Value"]?["Value"], 0) / tick;
        var value = (range as JObject)?["Value"];
        return value == null ? (openStart, openEnd) : (Bound(value["LowerBound"], openStart), Bound(value["UpperBound"], openEnd));
    }

    private static bool BoundIsOpen(JToken? t) => t?.Type == JTokenType.String ? t.Value<string>()!.EndsWith("Open") : Number(t, 2) == 2;

    public static float[] Location(JToken? t) => [(float)Number(t?["X"], 0) / 100, (float)Number(t?["Z"], 0) / 100, (float)Number(t?["Y"], 0) / 100];
    public static float[] Rotation(JToken? t) => Coord.Euler(Number(t?["Roll"], 0), Number(t?["Pitch"], 0), Number(t?["Yaw"], 0));
    public static float[] Scale(JToken? t) => [(float)Number(t?["X"], 1), (float)Number(t?["Z"], 1), (float)Number(t?["Y"], 1)];
}

/// <summary>
/// Keys of one sequence in seconds. Cubic pieces are baked to straight lines at the display rate and rotations become
/// quaternion channels, so a player only has to blend between neighbouring keys.
/// </summary>
internal sealed class SequenceCurves(double tick, double fps, double start)
{
    private const int MaxKeys = 200_000;

    public List<SequenceKey>? Keys(JToken? channel, double? fallback)
    {
        if (channel is not JObject) return null;
        var times = SequenceJson.Items(channel["Times"]).Select(t => SequenceJson.Number(t["Value"], 0)).ToArray();
        var values = SequenceJson.Items(channel["Values"]).ToArray();
        if (times.Length == 0)
        {
            var value = channel["bHasDefaultValue"]?.Value<bool>() == true ? SequenceJson.Number(channel["DefaultValue"], 0) : fallback;
            return value is { } v ? [new SequenceKey(start, v, "constant")] : null;
        }
        var keys = new List<SequenceKey>();
        for (var i = 0; i < times.Length && i < values.Length && keys.Count < MaxKeys; i++)
        {
            var value = SequenceJson.Number(values[i]["Value"], 0);
            var mode = Interp(values[i]["InterpMode"]);
            keys.Add(new SequenceKey(times[i] / tick, value, mode == 1 ? "constant" : "linear"));
            if (mode == 2 && i + 1 < times.Length && i + 1 < values.Length) Bake(keys, times[i], times[i + 1], value, values[i], values[i + 1]);
        }
        return keys;
    }

    /// <summary>Tangents are per tick. Tangent weights are ignored: key values stay exact, the middle of a weighted piece is close.</summary>
    private void Bake(List<SequenceKey> keys, double from, double to, double value, JToken key, JToken nextKey)
    {
        double span = to - from, next = SequenceJson.Number(nextKey["Value"], 0);
        double leave = SequenceJson.Number(key["Tangent"]?["LeaveTangent"], 0) * span, arrive = SequenceJson.Number(nextKey["Tangent"]?["ArriveTangent"], 0) * span;
        if (value == next && leave == 0 && arrive == 0) return;
        var steps = Math.Max(1, (int)Math.Min(MaxKeys, Math.Ceiling(span / tick * fps)));
        for (var s = 1; s < steps && keys.Count < MaxKeys; s++)
        {
            double f = (double)s / steps, f2 = f * f, f3 = f2 * f;
            keys.Add(new SequenceKey((from + span * f) / tick,
                (2 * f3 - 3 * f2 + 1) * value + (f3 - 2 * f2 + f) * leave + (3 * f2 - 2 * f3) * next + (f3 - f2) * arrive, "linear"));
        }
    }

    private static int Interp(JToken? t) => t?.Type == JTokenType.String
        ? t.Value<string>() switch { "RCIM_Constant" => 1, "RCIM_Cubic" => 2, _ => 0 }
        : (int)SequenceJson.Number(t, 0);

    public List<SequenceKey> Bools(JToken? channel, bool fallback)
    {
        var times = SequenceJson.Items(channel?["Times"]).Select(t => SequenceJson.Number(t["Value"], 0)).ToArray();
        var values = SequenceJson.Items(channel?["Values"]).Select(v => v.Value<bool>()).ToArray();
        if (times.Length == 0 || values.Length == 0)
            return [new SequenceKey(start, (channel?["DefaultValue"]?.Value<bool>() ?? fallback) ? 1 : 0, "constant")];
        return times.Zip(values, (t, v) => new SequenceKey(t / tick, v ? 1 : 0, "constant")).ToList();
    }

    public Dictionary<string, List<SequenceKey>>? Transform(JToken p)
    {
        var channels = new Dictionary<string, List<SequenceKey>>();
        void Move(string to, string from, double scale)
        {
            if (Keys(p[from], null) is { Count: > 0 } keys) channels[to] = keys.Select(k => k with { V = k.V * scale }).ToList();
        }
        Move("tx", "Translation", 0.01);
        Move("ty", "Translation[2]", 0.01);
        Move("tz", "Translation[1]", 0.01);
        Move("sx", "Scale", 1);
        Move("sy", "Scale[2]", 1);
        Move("sz", "Scale[1]", 1);
        var rotation = new[] { "Rotation", "Rotation[1]", "Rotation[2]" }.Select(n => Keys(p[n], null)).ToArray();
        if (rotation.Any(r => r is { Count: > 0 })) AddRotation(channels, rotation);
        return channels.Count == 0 ? null : channels;
    }

    private void AddRotation(Dictionary<string, List<SequenceKey>> channels, List<SequenceKey>?[] angles)
    {
        string[] names = ["qx", "qy", "qz", "qw"];
        foreach (var name in names) channels[name] = [];
        var previous = new float[4];
        foreach (var time in RotationTimes(angles))
        {
            var q = Coord.Euler(Sample(angles[0], time), Sample(angles[1], time), Sample(angles[2], time));
            if (q[0] * previous[0] + q[1] * previous[1] + q[2] * previous[2] + q[3] * previous[3] < 0)
                for (var i = 0; i < 4; i++) q[i] = -q[i];
            previous = q;
            var held = angles.All(a => {
                if (a is not { Count: > 0 }) return true;
                var idx = UpperBound(a, time);
                return a[Math.Max(0, idx)].Interp == "constant";
            });
            for (var i = 0; i < 4; i++) channels[names[i]].Add(new SequenceKey(time, q[i], held ? "constant" : "linear"));
        }
    }

    /// <summary>All key times, plus display frames in between while an angle changes.</summary>
    private List<double> RotationTimes(List<SequenceKey>?[] channels)
    {
        var times = new SortedSet<double>(channels.OfType<List<SequenceKey>>().SelectMany(c => c.Select(k => k.T)));
        foreach (var c in channels.OfType<List<SequenceKey>>())
            for (var i = 0; i + 1 < c.Count; i++)
                if (c[i].Interp == "linear" && Math.Abs(c[i].V - c[i + 1].V) > 1e-6)
                    for (var t = c[i].T + 1 / fps; t < c[i + 1].T - 1e-6 && times.Count < MaxKeys; t += 1 / fps) times.Add(t);
        return times.ToList();
    }

    public static double Sample(List<SequenceKey>? keys, double time)
    {
        if (keys is not { Count: > 0 }) return 0;
        var i = UpperBound(keys, time);
        if (i < 0) return keys[0].V;
        if (i == keys.Count - 1 || keys[i].Interp == "constant") return keys[i].V;
        return keys[i].V + (keys[i + 1].V - keys[i].V) * (time - keys[i].T) / (keys[i + 1].T - keys[i].T);
    }

    private static int UpperBound(List<SequenceKey> keys, double time)
    {
        int lo = 0, hi = keys.Count - 1, ans = -1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (keys[mid].T <= time) { ans = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return ans;
    }
}
