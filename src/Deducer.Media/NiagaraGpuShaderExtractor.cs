using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using CUE4Parse.Compression;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Shaders;

namespace Deducer.Media;

/// <summary>
/// Locates cooked SM6 compute shaders for GPU Niagara emitters, disassembles them via <c>dxc.exe -dumpbin</c>,
/// and translates the DXIL into JavaScript modules cached in <see cref="DiskCache"/>.
/// </summary>
public sealed class NiagaraGpuShaderExtractor(Packages packages, DiskCache cache)
{
    private readonly Lazy<ShaderIndex> _index = new(() => BuildIndex(packages.Provider));
    private readonly Lazy<string?> _dxcPath = new(() => FindWindowsKitDxc());
    private readonly ConcurrentDictionary<string, byte> _failed = new(StringComparer.OrdinalIgnoreCase);

    private sealed record ShaderEntry(FIoStoreShaderCodeArchive Io, int MapIndex);

    private sealed class ShaderIndex(
        Dictionary<string, ShaderEntry> maps,
        HashSet<uint> prefixes,
        IoStoreReader[] readers)
    {
        public Dictionary<string, ShaderEntry> Maps { get; } = maps;
        public HashSet<uint> Prefixes { get; } = prefixes;
        public IoStoreReader[] Readers { get; } = readers;
    }

    private static ShaderIndex BuildIndex(DefaultFileProvider provider)
    {
        var maps = new Dictionary<string, ShaderEntry>(StringComparer.OrdinalIgnoreCase);
        var prefixes = new HashSet<uint>();
        foreach (var file in provider.Files.Values)
        {
            if (!file.Extension.Equals("ushaderbytecode", StringComparison.OrdinalIgnoreCase)) continue;
            if (!file.Path.Contains("SM6", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var reader = new FByteArchive(file.Path, file.Read(), provider.Versions);
                if (new FShaderCodeArchive(reader).SerializedShaders is not FIoStoreShaderCodeArchive io) continue;
                for (var i = 0; i < io.ShaderMapHashes.Length; i++)
                {
                    ReadOnlySpan<byte> h = io.ShaderMapHashes[i].Hash;
                    if (h.Length < 20) continue;
                    var hex = Convert.ToHexString(h[..20]);
                    if (maps.TryAdd(hex, new ShaderEntry(io, i)))
                        prefixes.Add(BitConverter.ToUInt32(h[..4]));
                }
            }
            catch { }
        }
        var readers = provider.MountedVfs.OfType<IoStoreReader>().ToArray();
        return new ShaderIndex(maps, prefixes, readers);
    }

    /// <summary>
    /// Scans the cooked serial bytes of <paramref name="gpuComputeScript"/> in <paramref name="packagePath"/>
    /// for a matching SM6 shader map hash.
    /// </summary>
    public string? FindShaderHash(string packagePath, UObject gpuComputeScript)
    {
        var idx = _index.Value;
        if (idx.Maps.Count == 0) return null;
        var pkg = packages.Load(packagePath);
        if (pkg is not IoPackage iop) return null;

        var targetPath = gpuComputeScript.GetPathName();
        var exports = pkg.GetExports().ToArray();
        var exportIdx = Array.FindIndex(exports, e => e == gpuComputeScript || e.GetPathName() == targetPath);
        if (exportIdx < 0 || exportIdx >= iop.ExportMap.Length) return null;

        var entry = iop.ExportMap[exportIdx];
        var start = iop.Summary.TotalHeaderSize + (long)entry.CookedSerialOffset;
        var len = (long)entry.CookedSerialSize;
        if (len < 20) return null;

        var raw = packages.File(packagePath).Read();
        if (start < 0 || start + len > raw.Length) return null;

        var span = raw.AsSpan((int)start, (int)len);
        for (var o = 0; o + 20 <= span.Length; o++)
        {
            var prefix = BitConverter.ToUInt32(span.Slice(o, 4));
            if (!idx.Prefixes.Contains(prefix)) continue;
            var hex = Convert.ToHexString(span.Slice(o, 20));
            if (idx.Maps.ContainsKey(hex)) return hex;
        }
        return null;
    }

    /// <summary>Returns the translated JS module bytes for an SM6 shader map hash, or <c>null</c> if unavailable.</summary>
    public byte[]? GetTranslatedJs(string hash)
    {
        if (hash.Length != 40 || !hash.All(Uri.IsHexDigit)) return null;
        if (_failed.ContainsKey(hash)) return null;
        var dxc = _dxcPath.Value;
        if (dxc == null) return null;
        if (!_index.Value.Maps.TryGetValue(hash, out var match)) return null;

        try
        {
            return cache.GetOrAdd("gpu-shader-js-v1", hash, () => Translate(match, dxc));
        }
        catch
        {
            _failed.TryAdd(hash, 0);
            return null;
        }
    }

    private byte[] Translate(ShaderEntry match, string dxc)
    {
        var mapEntry = match.Io.ShaderMapEntries[match.MapIndex];
        if (mapEntry.NumShaders == 0) throw new InvalidOperationException("Empty shader map.");

        var shader = match.Io.ShaderEntries[match.Io.ShaderIndices[mapEntry.ShaderIndicesOffset]];
        var group = match.Io.ShaderGroupEntries[shader.ShaderGroupIndex];
        var chunk = match.Io.ShaderGroupIoHashes[shader.ShaderGroupIndex];
        var reader = _index.Value.Readers.FirstOrDefault(r => r.DoesChunkExist(chunk))
            ?? throw new InvalidOperationException("Shader chunk not found.");

        var bytes = reader.Read(chunk);
        if (bytes.Length < group.UncompressedSize)
        {
            var full = new byte[group.UncompressedSize];
            Compression.Decompress(bytes, 0, bytes.Length, full, 0, full.Length, CompressionMethod.Oodle);
            bytes = full;
        }

        var dxbcOffset = bytes.AsSpan((int)shader.UncompressedOffsetInGroup).IndexOf("DXBC"u8);
        if (dxbcOffset < 0) throw new InvalidOperationException("DXBC header not found.");
        var at = (int)shader.UncompressedOffsetInGroup + dxbcOffset;
        var size = BitConverter.ToInt32(bytes, at + 24);
        var dxil = bytes.AsSpan(at, size).ToArray();

        var tmp = Path.Combine(Path.GetTempPath(), $"deducer_{Guid.NewGuid():N}.dxil");
        try
        {
            File.WriteAllBytes(tmp, dxil);
            var (exit, stdout, stderr) = RunDxc(dxc, $"-dumpbin \"{tmp}\"");
            if (exit != 0 || string.IsNullOrWhiteSpace(stdout))
                throw new InvalidOperationException($"dxc failed ({exit}): {stderr}");
            var js = DxilToJs.Translate(stdout);
            return Encoding.UTF8.GetBytes(js);
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    private static string? FindWindowsKitDxc()
    {
        var kitsRoot = @"C:\Program Files (x86)\Windows Kits\10\bin";
        if (!Directory.Exists(kitsRoot)) return null;
        return Directory.EnumerateFiles(kitsRoot, "dxc.exe", SearchOption.AllDirectories)
            .Where(p => p.Contains(@"\x64\", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static (int ExitCode, string Stdout, string Stderr) RunDxc(string exePath, string arguments)
    {
        using var proc = new Process();
        proc.StartInfo = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        proc.Start();
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(15000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return (-1, "", "Timeout");
        }
        return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }
}
