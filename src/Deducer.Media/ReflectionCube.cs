using AssetRipper.TextureDecoder.Bc;
using AssetRipper.TextureDecoder.Rgb.Formats;
using CUE4Parse.UE4.Assets.Exports.Texture;

namespace Deducer.Media;

/// <summary>
/// A reflection capture's <c>TextureCube</c> as an HDR equirectangular map in three.js axes. Sampled by direction,
/// so Unreal's z-up cube faces never have to be reordered or flipped.
/// </summary>
public static class ReflectionCube
{
    /// <summary>1024×512 gives three.js the same 256 px PMREM cube as its default environment (no recompile on swap).</summary>
    public const int Width = 1024, Height = 512;

    /// <param name="tint">Linear RGB the capture multiplies the cubemap by (tint × brightness).</param>
    /// <param name="angle">Unreal's <c>SourceCubemapAngle</c>, degrees around its up axis.</param>
    /// <param name="blackBelow">A sky light's <c>bLowerHemisphereIsBlack</c>.</param>
    /// <returns>RGBA half floats, row 0 looking straight down.</returns>
    public static byte[] Equirect(UTextureCube cube, float[] tint, float angle, bool blackBelow)
    {
        var mip = cube.PlatformData.Mips[0];
        var size = mip.SizeX;
        byte[] faces;
        // Authored HDRIs are BC6H; a sky light's processed cube is plain half floats.
        if (cube.Format == EPixelFormat.PF_BC6H) Bc6h.Decompress<ColorRGBA<Half>, Half>(mip.BulkData!.Data!, size, size * 6, false, out faces);
        else if (cube.Format == EPixelFormat.PF_FloatRGBA && mip.BulkData!.Data!.Length >= size * size * 6 * 8) faces = mip.BulkData.Data!;
        else throw new TextureException($"cubemap format {cube.Format} is not supported");
        var result = new byte[Width * Height * 8];
        var (sin, cos) = MathF.SinCos(angle * MathF.PI / 180f);
        var one = BitConverter.GetBytes((Half)1f);
        Parallel.For(0, Height, row =>
        {
            var (sinLat, cosLat) = MathF.SinCos(((row + 0.5f) / Height - 0.5f) * MathF.PI);
            for (var column = 0; column < Width; column++)
            {
                var at = (row * Width + column) * 8;
                one.CopyTo(result, at + 6);
                if (blackBelow && sinLat < 0) continue;
                var (sinLon, cosLon) = MathF.SinCos(((column + 0.5f) / Width - 0.5f) * 2f * MathF.PI);
                // three (x, y, z) is Unreal (x, z, y).
                float x = cosLat * cosLon, y = cosLat * sinLon, z = sinLat;
                (x, y) = (x * cos - y * sin, x * sin + y * cos);
                var (face, u, v) = Face(x, y, z);
                var px = Math.Clamp((int)((u + 1f) * 0.5f * size), 0, size - 1);
                var py = Math.Clamp((int)((v + 1f) * 0.5f * size), 0, size - 1);
                var from = ((face * size + py) * size + px) * 8;
                for (var c = 0; c < 3; c++)
                {
                    var value = (float)BitConverter.ToHalf(faces, from + c * 2) * tint[c];
                    BitConverter.TryWriteBytes(result.AsSpan(at + c * 2, 2), (Half)value);
                }
            }
        });
        return result;
    }

    /// <summary>D3D cube face (+X, -X, +Y, -Y, +Z, -Z) and its coordinates in [-1, 1] for a direction.</summary>
    private static (int Face, float U, float V) Face(float x, float y, float z)
    {
        float ax = MathF.Abs(x), ay = MathF.Abs(y), az = MathF.Abs(z);
        if (ax >= ay && ax >= az) return x > 0 ? (0, -z / ax, -y / ax) : (1, z / ax, -y / ax);
        if (ay >= az) return y > 0 ? (2, x / ay, z / ay) : (3, x / ay, -z / ay);
        return z > 0 ? (4, x / az, -y / az) : (5, -x / az, -y / az);
    }
}
