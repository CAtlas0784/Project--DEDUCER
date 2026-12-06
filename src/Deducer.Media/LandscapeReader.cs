using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

/// <summary>
/// Reconstructs Unreal Engine 5.4 <c>ULandscapeComponent</c> heightmap meshes from cooked
/// <c>.umap</c> and World Partition <c>_Generated_</c> packages into DMDL meshes.
/// </summary>
public static class LandscapeReader
{
    public static byte[]? ReadComponentDmdl(Packages packages, MaterialReader materials, string umapPath, int exportIndex) =>
        ReadComponentMesh(packages, materials, umapPath, exportIndex)?.ToDmdl();

    public static MeshData? ReadComponentMesh(Packages packages, MaterialReader materials, string umapPath, int exportIndex)
    {
        var filePath = packages.FilePath(umapPath);
        if (filePath == null) return null;
        var pkg = packages.Load(filePath);
        var exports = pkg.GetExports().ToArray();
        if (exportIndex < 0 || exportIndex >= exports.Length) return null;

        var comp = exports[exportIndex];
        if (!comp.ExportType.Equals("LandscapeComponent", StringComparison.OrdinalIgnoreCase))
            return null;

        var quads = comp.GetOrDefault("ComponentSizeQuads", 63);
        if (quads <= 0 || quads > 511) quads = 63;

        var bias = ReadVector4(comp, "HeightmapScaleBias") ?? new FVector4(1f, 1f, 0f, 0f);
        var hmIdx = comp.Properties.FirstOrDefault(p => p.Name.Text == "HeightmapTexture")?.Tag?.GenericValue as FPackageIndex;
        if (hmIdx == null || hmIdx.IsNull || !hmIdx.TryLoad(out var hmObj) || hmObj is not UTexture2D hmTex)
            return null;

        var mip0 = hmTex.PlatformData?.Mips?.FirstOrDefault(m => m.BulkData?.Data is { Length: > 0 });
        if (mip0?.BulkData?.Data is not { Length: > 0 } rawBytes)
            return null;

        var texW = mip0.SizeX;
        var texH = mip0.SizeY;
        if (texW <= 0 || texH <= 0 || rawBytes.Length < texW * texH * 4)
            return null;

        // Downsample very dense 127/255-quad tiles by 2x for responsive World streaming while preserving silhouette.
        var step = quads >= 127 ? 2 : 1;
        var gridN = (quads / step) + 1;
        var vertCount = gridN * gridN;

        var pos = new float[vertCount * 3];
        var norm = new float[vertCount * 3];
        var uv = new float[vertCount * 2];

        // HeightmapScaleBias: (X=scaleU, Y=scaleV, Z=offsetU, W=offsetV)
        var su = bias.X > 0 ? bias.X : 1f;
        var sv = bias.Y > 0 ? bias.Y : 1f;
        var ou = bias.Z;
        var ov = bias.W;

        float SampleHeightCm(int qx, int qy)
        {
            var u = ou + ((float)qx / quads) * su;
            var v = ov + ((float)qy / quads) * sv;
            var px = Math.Clamp((int)MathF.Round(u * (texW - 1)), 0, texW - 1);
            var py = Math.Clamp((int)MathF.Round(v * (texH - 1)), 0, texH - 1);
            var idx = (py * texW + px) * 4;
            // UE5 heightmap BGRA8: R = byte[2], G = byte[1] -> 16-bit height
            int h16;
            if (hmTex.Format == EPixelFormat.PF_B8G8R8A8)
                h16 = (rawBytes[idx + 2] << 8) | rawBytes[idx + 1];
            else
                h16 = (rawBytes[idx] << 8) | rawBytes[idx + 1];
            return (h16 - 32768f) / 128f;
        }

        // Local UE coordinates are in cm relative to component origin; component's RelativeScale3D (usually 100,100,100)
        // scales 1 quad unit to 100 cm (1 m), so local quad coords are stored in cm (1 unit = 1 cm before node scale).
        for (var gy = 0; gy < gridN; gy++)
        {
            var qy = Math.Min(quads, gy * step);
            for (var gx = 0; gx < gridN; gx++)
            {
                var qx = Math.Min(quads, gx * step);
                var vi = gy * gridN + gx;
                var hz = SampleHeightCm(qx, qy);

                // Unreal (x=qx, y=qy, z=hz) in cm -> Three.js (x, z, y) / 100
                pos[vi * 3] = qx / 100f;
                pos[vi * 3 + 1] = hz / 100f;
                pos[vi * 3 + 2] = qy / 100f;

                uv[vi * 2] = (float)qx / quads;
                uv[vi * 2 + 1] = (float)qy / quads;
            }
        }

        var quadCells = (gridN - 1) * (gridN - 1);
        var indices = new uint[quadCells * 6];
        var ii = 0;
        for (var gy = 0; gy < gridN - 1; gy++)
        {
            for (var gx = 0; gx < gridN - 1; gx++)
            {
                var i00 = (uint)(gy * gridN + gx);
                var i10 = i00 + 1;
                var i01 = i00 + (uint)gridN;
                var i11 = i01 + 1;

                // Winding matches mirrored Y/Z Three.js space (+Y up)
                indices[ii++] = i00;
                indices[ii++] = i10;
                indices[ii++] = i11;
                indices[ii++] = i00;
                indices[ii++] = i11;
                indices[ii++] = i01;
            }
        }

        // Compute smooth vertex normals
        for (var t = 0; t < indices.Length; t += 3)
        {
            var a = (int)indices[t] * 3;
            var b = (int)indices[t + 1] * 3;
            var c = (int)indices[t + 2] * 3;
            float ax = pos[b] - pos[a], ay = pos[b + 1] - pos[a + 1], az = pos[b + 2] - pos[a + 2];
            float bx = pos[c] - pos[a], by = pos[c + 1] - pos[a + 1], bz = pos[c + 2] - pos[a + 2];
            float nx = ay * bz - az * by;
            float ny = az * bx - ax * bz;
            float nz = ax * by - ay * bx;
            norm[a] += nx; norm[a + 1] += ny; norm[a + 2] += nz;
            norm[b] += nx; norm[b + 1] += ny; norm[b + 2] += nz;
            norm[c] += nx; norm[c + 1] += ny; norm[c + 2] += nz;
        }
        for (var i = 0; i < vertCount; i++)
        {
            var o = i * 3;
            var len = MathF.Sqrt(norm[o] * norm[o] + norm[o + 1] * norm[o + 1] + norm[o + 2] * norm[o + 2]);
            if (len > 1e-6f)
            {
                norm[o] /= len; norm[o + 1] /= len; norm[o + 2] /= len;
            }
            else
            {
                norm[o] = 0; norm[o + 1] = 1; norm[o + 2] = 0;
            }
        }

        MaterialInfo matInfo;
        var matIdx = comp.Properties.FirstOrDefault(p => p.Name.Text is "OverrideMaterial" or "LandscapeMaterial")?.Tag?.GenericValue as FPackageIndex;
        if (matIdx != null && !matIdx.IsNull)
        {
            matInfo = materials.Read(matIdx, "LandscapeTerrain");
            if (matInfo.BaseColor == null)
                matInfo = matInfo with { Color = [0.28f, 0.34f, 0.25f, 1f], Roughness = 0.92f, Metallic = 0f };
        }
        else
        {
            matInfo = new MaterialInfo("LandscapeTerrain", null, null, null, null, null, null,
                [0.28f, 0.34f, 0.25f, 1f], 0f, 0.92f, "opaque", 0.3333f, false);
        }

        var lod = new MeshLod
        {
            Position = pos,
            Normal = norm,
            Tangent = new float[vertCount * 4],
            Uvs = [uv],
            Index = indices,
            Sections = [new MeshSection(0, 0, indices.Length)],
        };

        return new MeshData
        {
            Name = comp.Name,
            Kind = "static",
            Materials = [matInfo],
            Lods = [lod],
        };
    }

    private static FVector4? ReadVector4(UObject obj, string propName)
    {
        var gv = obj.Properties.FirstOrDefault(p => p.Name.Text == propName)?.Tag?.GenericValue;
        return gv switch
        {
            FVector4 v => v,
            FScriptStruct { StructType: FVector4 sv } => sv,
            FScriptStruct { StructType: FStructFallback fb } => new FVector4(
                fb.GetOrDefault("X", 1f),
                fb.GetOrDefault("Y", 1f),
                fb.GetOrDefault("Z", 0f),
                fb.GetOrDefault("W", 0f)),
            _ => null,
        };
    }
}
