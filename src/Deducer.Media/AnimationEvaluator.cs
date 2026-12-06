using System.Numerics;

namespace Deducer.Media;

public sealed record AnimationEvaluationReport(
    string AnimName,
    float DurationSeconds,
    float Fps,
    int FrameCount,
    string AdditiveMode,
    bool IsFinite,
    int TrackCount,
    int SkeletonBoneCount,
    int MatchedBoneCount,
    float MatchRatio,
    int MorphCurveCount,
    float MaxJointDisplacementMeters,
    float MeanJointDisplacementMeters,
    float[] SampleTimes,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Evaluates real extracted <see cref="AnimData"/> tracks against <see cref="MeshData"/> skeletons
/// (linear translation/scale interpolation, quaternion SLERP, rest-pose fallback, and additive deltas).
/// </summary>
public static class AnimationEvaluator
{
    public static MeshBone[] EvaluateLocalPose(IReadOnlyList<MeshBone> bones, AnimData anim, float timeSeconds)
    {
        var trackByName = anim.Bones
            .GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var maxTime = Math.Max(0f, anim.Duration);
        var clampedTime = maxTime > 0f ? Math.Clamp(timeSeconds, 0f, maxTime) : 0f;
        var frameF = anim.Frames > 1 && maxTime > 0f
            ? (clampedTime / maxTime) * (anim.Frames - 1)
            : 0f;
        var f0 = Math.Clamp((int)MathF.Floor(frameF), 0, Math.Max(0, anim.Frames - 1));
        var f1 = Math.Clamp(f0 + 1, 0, Math.Max(0, anim.Frames - 1));
        var alpha = frameF - f0;

        var isAdditive = !string.Equals(anim.Additive, "none", StringComparison.OrdinalIgnoreCase);
        var result = new MeshBone[bones.Count];

        for (var i = 0; i < bones.Count; i++)
        {
            var rest = bones[i];
            if (!trackByName.TryGetValue(rest.Name, out var tr))
            {
                result[i] = rest;
                continue;
            }

            var t = SampleVec3(tr.T, f0, f1, alpha, isAdditive ? [0f, 0f, 0f] : rest.T);
            var r = SampleQuat(tr.R, f0, f1, alpha, isAdditive ? [0f, 0f, 0f, 1f] : rest.R);
            var s = SampleVec3(tr.S, f0, f1, alpha, isAdditive ? [1f, 1f, 1f] : rest.S);

            if (isAdditive)
            {
                t = [rest.T[0] + t[0], rest.T[1] + t[1], rest.T[2] + t[2]];
                var qRest = new Quaternion(rest.R[0], rest.R[1], rest.R[2], rest.R[3]);
                var qAdd = new Quaternion(r[0], r[1], r[2], r[3]);
                var qOut = Quaternion.Normalize(Quaternion.Multiply(qRest, qAdd));
                r = [qOut.X, qOut.Y, qOut.Z, qOut.W];
                s = [rest.S[0] * s[0], rest.S[1] * s[1], rest.S[2] * s[2]];
            }

            result[i] = new MeshBone(rest.Name, rest.Parent, t, r, s);
        }

        return result;
    }

    public static Matrix4x4[] EvaluateWorldPose(IReadOnlyList<MeshBone> bones, AnimData anim, float timeSeconds) =>
        Skeleton.World(EvaluateLocalPose(bones, anim, timeSeconds));

    public static AnimationEvaluationReport Evaluate(MeshData mesh, AnimData anim, int sampleCount = 5)
    {
        var warnings = new List<string>();
        var bones = mesh.Bones;
        var trackNames = new HashSet<string>(anim.Bones.Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
        var matched = bones.Count(b => trackNames.Contains(b.Name));
        var matchRatio = bones.Count > 0 ? (float)matched / bones.Count : 0f;

        if (!anim.IsFinite())
            warnings.Add("Animation contains non-finite (NaN/Infinity) transform or curve values.");
        if (bones.Count > 0 && matched == 0)
            warnings.Add("Zero animation bone tracks matched the target skeleton.");

        sampleCount = Math.Clamp(sampleCount, 2, 16);
        var sampleTimes = Enumerable.Range(0, sampleCount)
            .Select(i => anim.Duration > 0f ? anim.Duration * i / (sampleCount - 1) : 0f)
            .ToArray();

        float maxDisp = 0f;
        double sumDisp = 0;
        var dispCount = 0;

        if (bones.Count > 0)
        {
            var restWorld = Skeleton.World(bones);
            foreach (var t in sampleTimes)
            {
                var poseWorld = EvaluateWorldPose(bones, anim, t);
                for (var b = 0; b < bones.Count; b++)
                {
                    var p0 = Vector3.Transform(Vector3.Zero, restWorld[b]);
                    var p1 = Vector3.Transform(Vector3.Zero, poseWorld[b]);
                    var d = Vector3.Distance(p0, p1);
                    if (float.IsFinite(d))
                    {
                        if (d > maxDisp) maxDisp = d;
                        sumDisp += d;
                        dispCount++;
                    }
                }
            }
        }

        var meanDisp = dispCount > 0 ? (float)(sumDisp / dispCount) : 0f;
        return new AnimationEvaluationReport(
            anim.Name,
            anim.Duration,
            anim.Fps,
            anim.Frames,
            anim.Additive,
            anim.IsFinite(),
            anim.Bones.Count,
            bones.Count,
            matched,
            MathF.Round(matchRatio, 4),
            anim.Curves.Count,
            MathF.Round(maxDisp, 4),
            MathF.Round(meanDisp, 4),
            sampleTimes,
            warnings);
    }

    private static float[] SampleVec3(float[]? keys, int f0, int f1, float alpha, float[] fallback)
    {
        if (keys == null || keys.Length < 3) return [fallback[0], fallback[1], fallback[2]];
        if (keys.Length == 3) return [keys[0], keys[1], keys[2]];
        var o0 = Math.Min(f0 * 3, keys.Length - 3);
        var o1 = Math.Min(f1 * 3, keys.Length - 3);
        return
        [
            keys[o0] + (keys[o1] - keys[o0]) * alpha,
            keys[o0 + 1] + (keys[o1 + 1] - keys[o0 + 1]) * alpha,
            keys[o0 + 2] + (keys[o1 + 2] - keys[o0 + 2]) * alpha,
        ];
    }

    private static float[] SampleQuat(float[]? keys, int f0, int f1, float alpha, float[] fallback)
    {
        if (keys == null || keys.Length < 4) return [fallback[0], fallback[1], fallback[2], fallback[3]];
        if (keys.Length == 4)
        {
            var qSingle = Quaternion.Normalize(new Quaternion(keys[0], keys[1], keys[2], keys[3]));
            return [qSingle.X, qSingle.Y, qSingle.Z, qSingle.W];
        }
        var o0 = Math.Min(f0 * 4, keys.Length - 4);
        var o1 = Math.Min(f1 * 4, keys.Length - 4);
        var q0 = new Quaternion(keys[o0], keys[o0 + 1], keys[o0 + 2], keys[o0 + 3]);
        var q1 = new Quaternion(keys[o1], keys[o1 + 1], keys[o1 + 2], keys[o1 + 3]);
        var q = Quaternion.Normalize(Quaternion.Slerp(q0, q1, alpha));
        return [q.X, q.Y, q.Z, q.W];
    }
}
