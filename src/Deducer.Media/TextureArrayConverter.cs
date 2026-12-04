using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;

namespace Deducer.Media;

public sealed record TextureArrayInfo(
    int Width,
    int Height,
    int SliceCount,
    string PixelFormat,
    int MipCount);

/// <summary>Decodes individual 2D slices of a Unreal UTexture2DArray to PNG bytes.</summary>
public static class TextureArrayConverter
{
    public static TextureArrayInfo? Inspect(UTexture2DArray array)
    {
        try
        {
            var slices = TextureDecoder.DecodeTextureArray(array, new ExportOptions());
            var mip = array.PlatformData?.Mips?.FirstOrDefault();
            var width = slices is { Length: > 0 } ? slices[0].Width : mip?.SizeX ?? 0;
            var height = slices is { Length: > 0 } ? slices[0].Height : mip?.SizeY ?? 0;
            var count = slices?.Length ?? mip?.SizeZ ?? 0;
            return new TextureArrayInfo(
                width,
                height,
                count,
                array.Format.ToString(),
                array.PlatformData?.Mips?.Length ?? 0);
        }
        catch
        {
            return null;
        }
    }

    public static byte[]? ToPng(UTexture2DArray array, int slice = 0, int maxSize = 0)
    {
        var decoded = TextureDecoder.DecodeTextureArray(array, new ExportOptions());
        if (decoded == null || decoded.Length == 0) return null;
        var idx = Math.Clamp(slice, 0, decoded.Length - 1);
        var tex = decoded[idx];
        if (tex == null) return null;

        using var img = tex.ToImage();
        if (maxSize > 0 && (tex.Width > maxSize || tex.Height > maxSize))
        {
            var scale = (double)maxSize / Math.Max(img.Width, img.Height);
            var w = Math.Max(1, (int)Math.Round(img.Width * scale));
            var h = Math.Max(1, (int)Math.Round(img.Height * scale));
            img.Mutate(ctx => ctx.Resize(w, h));
        }
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);
        return ms.ToArray();
    }
}
