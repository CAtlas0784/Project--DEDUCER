using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;

namespace Deducer.Media;

public sealed class TextureException(string message) : Exception(message);

public static class TextureConverter
{
    /// <summary>Formats the GPU reads directly, and bytes per 4x4 block (or per pixel for rgba8).</summary>
    public static (string Name, int Bytes, bool Block)? Format(EPixelFormat f) => f switch
    {
        EPixelFormat.PF_DXT1 => ("bc1", 8, true),
        EPixelFormat.PF_DXT5 => ("bc3", 16, true),
        EPixelFormat.PF_BC4 => ("bc4", 8, true),
        EPixelFormat.PF_BC5 => ("bc5", 16, true),
        EPixelFormat.PF_BC6H => ("bc6h", 16, true),
        EPixelFormat.PF_BC7 => ("bc7", 16, true),
        EPixelFormat.PF_B8G8R8A8 or EPixelFormat.PF_R8G8B8A8 or EPixelFormat.PF_G8 => ("rgba8", 4, false),
        _ => null,
    };

    public static int MipBytes(int width, int height, int bytes, bool block) =>
        block ? Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * bytes : width * height * bytes;

    public sealed record Mip(int Offset, int Length, int Width, int Height);

    public static byte[] ToDtex(UTexture texture, int maxSize = 0)
    {
        if (texture.PlatformData?.VTData != null) throw new TextureException("virtual texture");
        var format = Format(texture.Format) ?? throw new TextureException($"format {texture.Format} is not supported directly");
        var blob = new BlobBuilder();
        var mips = new List<Mip>();
        // A Texture2DArray stores every slice of a mip back to back; all of them are sent, and the viewer picks one per vertex.
        var layers = texture is UTexture2DArray ? Math.Max(1, texture.PlatformData!.Mips.FirstOrDefault()?.SizeZ ?? 1) : 1;
        foreach (var mip in texture.PlatformData!.Mips)
        {
            if (maxSize > 0 && Math.Max(mip.SizeX, mip.SizeY) > maxSize && mip != texture.PlatformData.Mips[^1]) continue;
            if (mip.BulkData?.Data is not { Length: > 0 } data) continue;
            var length = MipBytes(mip.SizeX, mip.SizeY, format.Bytes, format.Block);
            var pixels = Pixels(texture.Format, data, mip.SizeX * mip.SizeY * layers);
            if (layers > 1 && pixels.Length < length * layers)
            {
                if (mips.Count > 0) throw new TextureException($"array mip {mip.SizeX}x{mip.SizeY} has {pixels.Length} bytes, expected {length * layers}");
                layers = 1;
            }
            if (pixels.Length < length) throw new TextureException($"mip {mip.SizeX}x{mip.SizeY} has {pixels.Length} bytes, expected {length}");
            // Cubes and volumes also hold several slices; for those the first one is shown.
            mips.Add(new Mip(blob.AddBytes(pixels.AsSpan(0, length * layers)), length * layers, mip.SizeX, mip.SizeY));
        }
        if (mips.Count == 0) throw new TextureException("no mip data");
        return Container.Pack("DTEX", new
        {
            Format = format.Name,
            Srgb = texture.SRGB,
            Normal = texture.IsNormalMap,
            mips[0].Width,
            mips[0].Height,
            Layers = layers,
            Mips = mips,
        }, blob);
    }

    /// <summary>
    /// A stored full-size DTEX cut to the mips no larger than <paramref name="maxSize"/> (the smallest is always kept). One
    /// conversion and one cache entry per texture serve every size the viewer asks for.
    /// </summary>
    public static byte[] Smaller(byte[] dtex, int maxSize)
    {
        if (maxSize <= 0) return dtex;
        var (json, blob) = Container.Unpack(dtex, "DTEX");
        var mips = json.GetProperty("mips").EnumerateArray()
            .Select(m => new Mip(m.GetProperty("offset").GetInt32(), m.GetProperty("length").GetInt32(), m.GetProperty("width").GetInt32(), m.GetProperty("height").GetInt32()))
            .ToList();
        var keep = mips.Where((m, i) => Math.Max(m.Width, m.Height) <= maxSize || i == mips.Count - 1).ToList();
        if (keep.Count == mips.Count) return dtex;
        var builder = new BlobBuilder();
        var placed = keep.Select(m => new Mip(builder.AddBytes(blob.Span.Slice(m.Offset, m.Length)), m.Length, m.Width, m.Height)).ToList();
        return Container.Pack("DTEX", new
        {
            Format = json.GetProperty("format").GetString(),
            Srgb = json.GetProperty("srgb").GetBoolean(),
            Normal = json.GetProperty("normal").GetBoolean(),
            placed[0].Width,
            placed[0].Height,
            // The viewer needs the full size to decide how far to raise a small texture.
            FullWidth = json.TryGetProperty("fullWidth", out var fw) ? fw.GetInt32() : json.GetProperty("width").GetInt32(),
            FullHeight = json.TryGetProperty("fullHeight", out var fh) ? fh.GetInt32() : json.GetProperty("height").GetInt32(),
            Layers = json.GetProperty("layers").GetInt32(),
            Mips = placed,
        }, builder);
    }

    private static byte[] Pixels(EPixelFormat format, byte[] data, int count)
    {
        if (format is not (EPixelFormat.PF_B8G8R8A8 or EPixelFormat.PF_G8)) return data;
        var result = new byte[count * 4];
        for (var i = 0; i < count && i < data.Length; i++)
        {
            if (format == EPixelFormat.PF_G8)
            {
                result[i * 4] = result[i * 4 + 1] = result[i * 4 + 2] = data[i];
                result[i * 4 + 3] = 255;
            }
            else if (i * 4 + 3 < data.Length)
                (result[i * 4], result[i * 4 + 1], result[i * 4 + 2], result[i * 4 + 3]) = (data[i * 4 + 2], data[i * 4 + 1], data[i * 4], data[i * 4 + 3]);
        }
        return result;
    }

    /// <summary>Decoded PNG at a size up to <paramref name="maxSize"/> (0 = full).</summary>
    public static byte[] ToPng(UTexture texture, int maxSize = 0)
    {
        var options = new ExportOptions(textureFormat: ETextureFormat.Png, exportHdrTexturesAsHdr: false);
        var decoded = (maxSize > 0 ? TextureDecoder.Decode(texture, maxSize, options, default) : TextureDecoder.Decode(texture, options, default))
                      ?? throw new TextureException($"format {texture.Format} cannot be decoded");
        return TextureEncoder.Encode(decoded, options, out _, default) ?? throw new TextureException("PNG encoding failed");
    }
}
