using Deducer.Core.Engine;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Deducer.Media;

public sealed record SkeletonSkinValidation(
    int BoneCount,
    int RootBoneCount,
    int InvalidParentCount,
    bool HasParentCycle,
    int VertexCount,
    int SkinnedVertexCount,
    int InvalidBoneIndexCount,
    float MaxWeightSumDrift,
    bool Passed,
    IReadOnlyList<string> Issues);

public sealed record SceneBundleValidation(
    string SceneId,
    int NodeCount,
    int GeometryCount,
    int ValidGlbCount,
    int MissingOrInvalidGlbCount,
    int TextureCount,
    int ValidPngCount,
    int MissingOrInvalidPngCount,
    int MaterialCount,
    int UnresolvedMaterialCount,
    int InvalidSocketCount,
    bool Passed,
    IReadOnlyList<string> Issues);

public sealed record RenderOutputValidation(
    string PngPath,
    bool Exists,
    bool ValidPng,
    int Width,
    int Height,
    double MeanLuminance,
    double LumaStdDev,
    bool IsBlankOrSolid,
    bool Passed,
    IReadOnlyList<string> Issues);

/// <summary>
/// Renderer-independent validation service for skeletal skinning, scene bundles (glTF/PNG/attachments),
/// and actual rendered PNG pixel outputs.
/// </summary>
public static class SceneValidationService
{
    public static SkeletonSkinValidation ValidateSkeletonAndSkin(MeshData mesh)
    {
        var issues = new List<string>();
        var bones = mesh.Bones;
        var rootCount = 0;
        var invalidParent = 0;
        var hasCycle = false;

        for (var i = 0; i < bones.Count; i++)
        {
            var p = bones[i].Parent;
            if (p < 0) rootCount++;
            else if (p >= bones.Count) invalidParent++;
        }

        // Cycle detection via fast walk
        for (var i = 0; i < bones.Count && !hasCycle; i++)
        {
            var cur = bones[i].Parent;
            for (var step = 0; step <= bones.Count && cur >= 0 && cur < bones.Count; step++)
            {
                if (cur == i || step == bones.Count)
                {
                    hasCycle = true;
                    break;
                }
                cur = bones[cur].Parent;
            }
        }

        if (invalidParent > 0) issues.Add($"{invalidParent} bones have out-of-range Parent indices.");
        if (hasCycle) issues.Add("Skeleton hierarchy contains a parent cycle.");

        var lod0 = mesh.Lods.FirstOrDefault();
        var vertCount = lod0?.VertexCount ?? 0;
        var skinnedVerts = 0;
        var invalidBoneIdx = 0;
        var maxDrift = 0f;

        if (lod0?.SkinIndex != null && lod0.SkinWeight != null && bones.Count > 0)
        {
            for (var v = 0; v < vertCount; v++)
            {
                var o = v * 4;
                var sum = 0f;
                for (var k = 0; k < 4; k++)
                {
                    var w = lod0.SkinWeight[o + k];
                    var b = lod0.SkinIndex[o + k];
                    if (w > 0f && b >= bones.Count)
                        invalidBoneIdx++;
                    sum += w;
                }
                if (sum > 0f)
                {
                    skinnedVerts++;
                    var drift = MathF.Abs(sum - 1f);
                    if (drift > maxDrift) maxDrift = drift;
                }
            }
        }

        if (invalidBoneIdx > 0) issues.Add($"{invalidBoneIdx} skin influences reference invalid bone indices.");
        if (maxDrift > 0.02f) issues.Add($"Max vertex skin weight sum drift is {maxDrift:0.####} (> 0.02).");

        var passed = issues.Count == 0 && (bones.Count == 0 || rootCount >= 1);
        return new SkeletonSkinValidation(
            bones.Count,
            rootCount,
            invalidParent,
            hasCycle,
            vertCount,
            skinnedVerts,
            invalidBoneIdx,
            MathF.Round(maxDrift, 5),
            passed,
            issues);
    }

    public static SceneBundleValidation ValidateSceneBundle(NormalizedSceneGraph scene, string? bundleDir)
    {
        var issues = new List<string>();
        int validGlb = 0, badGlb = 0;
        foreach (var g in scene.Geometries)
        {
            if (g.VertexCount <= 0 || g.TriangleCount <= 0)
            {
                badGlb++;
                issues.Add($"Geometry '{g.Name}' has empty mesh ({g.VertexCount} verts, {g.TriangleCount} tris).");
                continue;
            }
            if (!string.IsNullOrWhiteSpace(bundleDir) && !string.IsNullOrWhiteSpace(g.GlbAssetPath))
            {
                var full = Path.Combine(bundleDir, g.GlbAssetPath);
                if (!IsValidGlb(full))
                {
                    badGlb++;
                    issues.Add($"Missing or invalid GLB file: {g.GlbAssetPath}");
                    continue;
                }
            }
            validGlb++;
        }

        int validPng = 0, badPng = 0;
        foreach (var t in scene.Textures)
        {
            if (string.IsNullOrWhiteSpace(bundleDir) || string.IsNullOrWhiteSpace(t.ExportedPngPath))
                continue;
            var full = Path.Combine(bundleDir, t.ExportedPngPath);
            if (!IsValidPngHeader(full))
            {
                badPng++;
                issues.Add($"Missing or invalid PNG texture: {t.ExportedPngPath}");
            }
            else
            {
                validPng++;
            }
        }

        var unresolvedMats = scene.Materials.Count(m =>
            m.BaseColorTexture == null && m.NormalTexture == null && m.EmissiveTexture == null &&
            m.ShaderProfile is not ("eyeCornea" or "characterReactor" or "unlit"));
        var invalidSockets = scene.Nodes.Count(n =>
            n.EngineExtensions != null &&
            n.EngineExtensions.TryGetValue("attachSocketValid", out var v) &&
            v is false);
        if (invalidSockets > 0)
            issues.Add($"{invalidSockets} scene node(s) have invalid attachSocket references.");

        var passed = badGlb == 0 && badPng == 0 && invalidSockets == 0 && (scene.Geometries.Count > 0 || scene.VfxSystems.Count > 0);
        return new SceneBundleValidation(
            scene.SceneId,
            scene.Nodes.Count,
            scene.Geometries.Count,
            validGlb,
            badGlb,
            scene.Textures.Count,
            validPng,
            badPng,
            scene.Materials.Count,
            unresolvedMats,
            invalidSockets,
            passed,
            issues);
    }

    public static RenderOutputValidation ValidateRenderOutput(string pngPath, int expectedWidth = 0, int expectedHeight = 0)
    {
        var issues = new List<string>();
        if (!File.Exists(pngPath))
        {
            issues.Add($"Rendered PNG does not exist: {pngPath}");
            return new RenderOutputValidation(pngPath, false, false, 0, 0, 0, 0, true, false, issues);
        }
        if (!IsValidPngHeader(pngPath))
        {
            issues.Add($"File is not a valid PNG: {pngPath}");
            return new RenderOutputValidation(pngPath, true, false, 0, 0, 0, 0, true, false, issues);
        }

        try
        {
            using var img = Image.Load<Rgba32>(pngPath);
            if (expectedWidth > 0 && img.Width != expectedWidth)
                issues.Add($"Width mismatch: expected {expectedWidth}, got {img.Width}.");
            if (expectedHeight > 0 && img.Height != expectedHeight)
                issues.Add($"Height mismatch: expected {expectedHeight}, got {img.Height}.");

            var stepX = Math.Max(1, img.Width / 128);
            var stepY = Math.Max(1, img.Height / 128);
            double sum = 0, sumSq = 0;
            long count = 0;
            for (var y = 0; y < img.Height; y += stepY)
            {
                for (var x = 0; x < img.Width; x += stepX)
                {
                    var px = img[x, y];
                    var luma = 0.2126 * px.R + 0.7152 * px.G + 0.0722 * px.B;
                    sum += luma;
                    sumSq += luma * luma;
                    count++;
                }
            }

            var mean = count > 0 ? sum / count : 0.0;
            var variance = count > 0 ? Math.Max(0.0, (sumSq / count) - (mean * mean)) : 0.0;
            var stdDev = Math.Sqrt(variance);
            var isBlank = stdDev < 1.5;
            if (isBlank)
                issues.Add($"Rendered image appears blank or solid-colored (lumaStdDev={stdDev:F2}).");

            return new RenderOutputValidation(
                pngPath, true, true, img.Width, img.Height,
                Math.Round(mean, 2), Math.Round(stdDev, 2), isBlank,
                issues.Count == 0, issues);
        }
        catch (Exception ex)
        {
            issues.Add($"PNG decode failed: {ex.Message}");
            return new RenderOutputValidation(pngPath, true, false, 0, 0, 0, 0, true, false, issues);
        }
    }

    private static bool IsValidGlb(string path)
    {
        if (!File.Exists(path)) return false;
        var fi = new FileInfo(path);
        if (fi.Length < 20) return false;
        Span<byte> hdr = stackalloc byte[4];
        using var fs = File.OpenRead(path);
        return fs.Read(hdr) == 4 && hdr[0] == 'g' && hdr[1] == 'l' && hdr[2] == 'T' && hdr[3] == 'F';
    }

    private static bool IsValidPngHeader(string path)
    {
        if (!File.Exists(path)) return false;
        var fi = new FileInfo(path);
        if (fi.Length < 24) return false;
        Span<byte> hdr = stackalloc byte[8];
        using var fs = File.OpenRead(path);
        return fs.Read(hdr) == 8 && hdr[0] == 0x89 && hdr[1] == 0x50 && hdr[2] == 0x4E && hdr[3] == 0x47;
    }
}
