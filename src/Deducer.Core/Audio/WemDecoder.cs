using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Deducer.Core.Audio;

public sealed class AudioException(string message) : Exception(message);

/// <summary>
/// Turns Wwise <c>.wem</c> files into WAV with vgmstream-cli. Results are kept in <c>cache/audio</c>; the game folder
/// is never written to.
/// </summary>
public sealed class WemDecoder
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    // A timeline asks for every line at once; a few decoders at a time keep the machine responsive.
    private readonly SemaphoreSlim _slots = new(Math.Clamp(Environment.ProcessorCount, 3, 6));
    private volatile string? _exe;
    private readonly string _folder;

    public WemDecoder(string? exe, string cacheDir)
    {
        _exe = exe;
        _folder = Path.Combine(Path.GetFullPath(cacheDir), "audio");
    }

    public bool Available => _exe != null;

    /// <summary>Updates the decoder executable path at runtime after a settings change.</summary>
    public void SetExecutable(string? exe) => _exe = exe;

    /// <summary>Deletes the decoded files; returns the bytes freed.</summary>
    public long Clear()
    {
        long Size() => Directory.Exists(_folder) ? new DirectoryInfo(_folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
        var before = Size();
        try { Directory.Delete(_folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return before - Size();
    }

    /// <param name="key">Says which game file and copy the bytes are, so the cache can be reused.</param>
    public byte[] Wav(string key, Func<byte[]> wem)
    {
        if (_exe == null) throw new AudioException("no audio decoder: set audio_decoder in config/settings.json to vgmstream-cli.exe");
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())))[..32].ToLowerInvariant();
        var wav = Path.Combine(_folder, name[..2], name + ".wav");
        try { return File.ReadAllBytes(wav); }
        catch (IOException) { }

        return DecodeCore(wem, wav);
    }

    /// <summary>Decodes a .wem payload directly to .wav bytes without populating the UI media cache folder.</summary>
    public byte[] DecodeUncached(Func<byte[]> wem)
    {
        if (_exe == null) throw new AudioException("no audio decoder: set audio_decoder in config/settings.json to vgmstream-cli.exe");
        return DecodeCore(wem, cacheTargetPath: null);
    }

    private byte[] DecodeCore(Func<byte[]> wem, string? cacheTargetPath)
    {
        _slots.Wait();
        var workBase = cacheTargetPath != null ? Path.Combine(_folder, "work") : Path.GetTempPath();
        var work = Path.Combine(workBase, $"deducer-wem-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(work);
            var input = Path.Combine(work, "in.wem");
            var output = Path.Combine(work, "out.wav");
            File.WriteAllBytes(input, wem());
            Run(input, output);
            var data = File.ReadAllBytes(output);
            if (cacheTargetPath != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cacheTargetPath)!);
                File.Move(output, cacheTargetPath, true);
            }
            return data;
        }
        finally
        {
            _slots.Release();
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private void Run(string input, string output)
    {
        var start = new ProcessStartInfo(_exe!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(_exe!)!,
        };
        foreach (var a in new[] { "-o", output, input }) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new AudioException("the audio decoder did not start");
        var errors = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(Limit))
        {
            process.Kill(true);
            throw new AudioException("the audio decoder took too long");
        }
        if (process.ExitCode != 0 || !File.Exists(output))
            throw new AudioException($"the audio decoder failed: {errors.Result.Trim().Split('\n').LastOrDefault()}");
    }
}
