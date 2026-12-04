using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine.Curves;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Animations;
using CUE4Parse_Conversion.Writers.ActorX.Structs.Animations;

namespace Deducer.Media;

public sealed class AnimException(string message) : Exception(message);

public sealed record AnimBone(string Name, float[]? T, float[]? R, float[]? S);
public sealed record AnimCurve(string Name, float[] Times, float[] Values);

public sealed class AnimData
{
    public required string Name { get; init; }
    public required float Duration { get; init; }
    public required int Frames { get; init; }
    public required string Additive { get; init; }
    public required IReadOnlyList<AnimBone> Bones { get; init; }
    public required IReadOnlyList<AnimCurve> Curves { get; init; }
    public float Fps => Duration > 0 && Frames > 1 ? (Frames - 1) / Duration : 30;

    public byte[] ToDanm()
    {
        var blob = new BlobBuilder();
        return Container.Pack("DANM", new
        {
            Name, Duration, Fps, Frames, Additive,
            Bones = Bones.Select(b => new
            {
                b.Name, T = b.T == null ? null : blob.Add(b.T), R = b.R == null ? null : blob.Add(b.R), S = b.S == null ? null : blob.Add(b.S),
            }).ToArray(),
            Curves = Curves.Select(c => new { c.Name, Times = blob.Add(c.Times), Values = blob.Add(c.Values) }).ToArray(),
        }, blob);
    }

    public bool IsFinite() => Bones.All(b => Finite(b.T) && Finite(b.R) && Finite(b.S)) && Curves.All(c => Finite(c.Times) && Finite(c.Values));
    private static bool Finite(float[]? a) => a == null || a.All(float.IsFinite);
}

public static class AnimRules
{
    public static string Additive(EAdditiveAnimationType type) => type switch
    {
        EAdditiveAnimationType.AAT_LocalSpaceBase => "local",
        EAdditiveAnimationType.AAT_RotationOffsetMeshSpace => "mesh",
        _ => "none",
    };

    /// <summary>One key when every key is the same.</summary>
    public static float[] Collapse(float[] keys, int size)
    {
        for (var i = size; i < keys.Length; i++)
            if (MathF.Abs(keys[i] - keys[i % size]) > 1e-6f) return keys;
        return keys.Length > size ? keys[..size] : keys;
    }

    /// <summary>Neighbouring quaternions stay in one half-space, so a plain blend takes the short way.</summary>
    public static void AlignQuaternions(float[] q)
    {
        for (var i = 4; i < q.Length; i += 4)
        {
            var dot = q[i] * q[i - 4] + q[i + 1] * q[i - 3] + q[i + 2] * q[i - 2] + q[i + 3] * q[i - 1];
            if (dot >= 0) continue;
            for (var k = 0; k < 4; k++) q[i + k] = -q[i + k];
        }
    }
}

public sealed class AnimSequenceConverter(Packages packages)
{
    public AnimData Convert(string path)
    {
        var sequence = packages.First<UAnimSequence>(path) ?? throw new AnimException("no animation sequence in the package");
        if (sequence.Skeleton is null or { IsNull: true } || !sequence.Skeleton.TryLoad(out var loaded) || loaded is not USkeleton skeleton)
            throw new AnimException("the skeleton is locked or missing");
        return Convert(sequence, skeleton);
    }

    private static AnimData Convert(UAnimSequence sequence, USkeleton skeleton)
    {
        var type = sequence.AdditiveAnimType;
        var additive = AnimRules.Additive(type);
        CAnimSequence? clip = null;
        if (sequence.CompressedDataStructure != null || sequence.RawAnimationData is { Length: > 0 })
        {
            var (source, pose) = (sequence.RetargetSource, sequence.RetargetSourceAssetReferencePose);
            try
            {
                if (additive != "none")
                {
                    // CUE4Parse would add the base pose; the viewer needs the plain deltas. Tracks that are not stored are identity.
                    sequence.AdditiveAnimType = EAdditiveAnimationType.AAT_None;
                    sequence.RetargetSource = new FName("None");
                    sequence.RetargetSourceAssetReferencePose = Enumerable.Repeat(FTransform.Identity, skeleton.BoneCount).ToArray();
                }
                clip = AnimConverter.ConvertAnims(skeleton, sequence).Sequences[0];
            }
            finally { (sequence.AdditiveAnimType, sequence.RetargetSource, sequence.RetargetSourceAssetReferencePose) = (type, source, pose); }
        }
        var curves = Curves(sequence).ToArray();
        if (clip == null && curves.Length == 0) throw new AnimException("no bone or curve data");

        var frames = Math.Max(1, clip?.NumFrames ?? sequence.NumFrames);
        var bones = new List<AnimBone>();
        for (var i = 0; clip != null && i < clip.Tracks.Count; i++)
        {
            var track = clip.Tracks[i];
            if (!track.HasKeys() || i >= skeleton.ReferenceSkeleton.FinalRefBoneInfo.Length) continue;
            bones.Add(Bone(track, frames, skeleton.ReferenceSkeleton.FinalRefBoneInfo[i].Name.Text,
                i < skeleton.BoneTree.Length ? skeleton.BoneTree[i] : EBoneTranslationRetargetingMode.Animation, additive != "none"));
        }
        return new AnimData { Name = sequence.Name, Duration = sequence.SequenceLength, Frames = frames, Additive = additive, Bones = bones, Curves = curves };
    }

    private static AnimBone Bone(CAnimTrack track, int frames, string name, EBoneTranslationRetargetingMode mode, bool additive)
    {
        float[] t = new float[frames * 3], r = new float[frames * 4], s = new float[frames * 3];
        for (var f = 0; f < frames; f++)
        {
            FQuat q = FQuat.Identity;
            FVector p = FVector.ZeroVector, scale = FVector.OneVector;
            track.GetBoneTransform(f, frames, ref q, ref p, ref scale);
            Coord.Position(p).CopyTo(t, f * 3);
            Coord.Rotation(q).CopyTo(r, f * 4);
            Coord.Scale(scale).CopyTo(s, f * 3);
        }
        // Additive scale is stored as (scale - 1). A constant 1 is the decoder's default for a track without scale.
        if (additive && track.KeyScale is { Length: > 0 } && s.Any(v => v != 1))
            for (var i = 0; i < s.Length; i++) s[i] += 1;
        var hasScale = track.KeyScale is { Length: > 0 } && s.Any(v => MathF.Abs(v - 1) > 1e-4f);
        AnimRules.AlignQuaternions(r);
        // In "Skeleton" mode the engine ignores the clip's translation and uses the mesh's own bone length.
        var hasT = track.KeyPos is { Length: > 0 } && (additive || mode != EBoneTranslationRetargetingMode.Skeleton);
        return new AnimBone(name, hasT ? AnimRules.Collapse(t, 3) : null, track.KeyQuat is { Length: > 0 } ? AnimRules.Collapse(r, 4) : null,
            hasScale ? AnimRules.Collapse(s, 3) : null);
    }

    private static IEnumerable<AnimCurve> Curves(UAnimSequence sequence)
    {
        var curves = sequence.CompressedCurveData?.FloatCurves ?? [];
        for (var i = 0; i < curves.Length; i++)
        {
            var keys = curves[i].FloatCurve.Keys ?? [];
            if (keys.Length == 0) continue;
            var name = curves[i].CurveName.IsNone && i < sequence.CompressedCurveNames?.Length
                ? sequence.CompressedCurveNames[i].DisplayName.Text : curves[i].CurveName.Text;
            var linear = keys.All(k => k.InterpMode is ERichCurveInterpMode.RCIM_Linear or ERichCurveInterpMode.RCIM_None);
            var times = linear ? keys.Select(k => k.Time).ToArray() : Bake(keys[0].Time, keys[^1].Time);
            var curve = curves[i].FloatCurve;
            yield return new AnimCurve(name, times, linear ? keys.Select(k => k.Value).ToArray() : times.Select(t => curve.Eval(t, 0)).ToArray());
        }
    }

    private static float[] Bake(float from, float to)
    {
        var steps = Math.Clamp((int)MathF.Ceiling((to - from) * 60), 1, 100_000);
        return Enumerable.Range(0, steps + 1).Select(i => from + (to - from) * i / steps).ToArray();
    }
}
