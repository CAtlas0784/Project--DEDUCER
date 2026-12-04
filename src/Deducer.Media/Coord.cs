using CUE4Parse.UE4.Objects.Core.Math;

namespace Deducer.Media;

/// <summary>Unreal (left-handed, Z up, cm) to three.js (right-handed, Y up, m). Swapping Y and Z mirrors space.</summary>
public static class Coord
{
    public static float[] Position(FVector v) => [v.X / 100f, v.Z / 100f, v.Y / 100f];
    public static float[] Direction(float x, float y, float z) => [x, z, y];
    public static float[] Scale(FVector v) => [v.X, v.Z, v.Y];

    public static float[] Rotation(FQuat q)
    {
        var length = MathF.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
        if (!(length > 1e-8f)) return [0, 0, 0, 1];
        return [-q.X / length, -q.Z / length, -q.Y / length, q.W / length];
    }

    /// <summary>The mirror also flips handedness, so the bitangent sign is negated.</summary>
    public static float TangentSign(float unrealSign) => unrealSign < 0 ? 1f : -1f;

    /// <summary>Unreal FRotator (degrees) as a three.js quaternion.</summary>
    public static float[] Euler(double roll, double pitch, double yaw)
    {
        const double half = Math.PI / 360;
        var (sr, cr) = Math.SinCos(roll % 360 * half);
        var (sp, cp) = Math.SinCos(pitch % 360 * half);
        var (sy, cy) = Math.SinCos(yaw % 360 * half);
        return Rotation(new FQuat((float)(cr * sp * sy - sr * cp * cy), (float)(-cr * sp * cy - sr * cp * sy),
            (float)(cr * cp * sy - sr * sp * cy), (float)(cr * cp * cy + sr * sp * sy)));
    }
}
