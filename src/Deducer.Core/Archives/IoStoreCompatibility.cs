using System.Reflection;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.Exceptions;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Readers;

namespace Deducer.Core.Archives;

/// <summary>
/// Compatibility helpers for Silver Palace IoStore container headers.
/// Some Silver Palace IoStore containers write the numeric pakchunk index in the trailing field
/// where standard CUE4Parse UE5.4 expects a 32-bit boolean (<c>bContainsSoftPackageReferences</c>),
/// followed by 8 zero bytes. When CUE4Parse rejects values &gt; 1 with <c>Invalid bool value</c>,
/// we clone the in-memory header chunk with the boolean zeroed (never touching game files) and verify clean parse.
/// </summary>
public static class IoStoreCompatibility
{
    private static readonly FieldInfo? ContainerHeaderField = typeof(IoStoreReader)
        .GetField("_containerHeader", BindingFlags.NonPublic | BindingFlags.Instance);

    public static int PatchSilverPalaceContainerHeaders(AbstractVfsFileProvider provider)
    {
        if (ContainerHeaderField == null) return 0;

        var patched = 0;
        foreach (var reader in provider.MountedVfs.OfType<IoStoreReader>())
        {
            if (TryPatchReader(reader))
                patched++;
        }
        return patched;
    }

    private static bool TryPatchReader(IoStoreReader reader)
    {
        if (ContainerHeaderField == null) return false;
        try
        {
            _ = reader.ContainerHeader;
            return false;
        }
        catch (ParserException ex) when (ex.Message.Contains("Invalid bool value", StringComparison.OrdinalIgnoreCase))
        {
            var chunkId = new FIoChunkId(reader.TocResource.Header.ContainerId.Id, 0, EIoChunkType5.ContainerHeader);
            if (!reader.DoesChunkExist(chunkId))
                return false;

            var raw = reader.Read(chunkId);
            if (raw.Length < 12)
                return false;

            // Verify trailing 8 bytes are empty (0 PackageIds + 0 PackageIndices) before normalizing the extra chunk id / bool slot.
            var chunkOrBool = BitConverter.ToInt32(raw, raw.Length - 12);
            var trailing = BitConverter.ToInt64(raw, raw.Length - 8);
            if (chunkOrBool <= 1 || trailing != 0)
                return false;

            var clone = (byte[])raw.Clone();
            clone[^12] = 0;
            clone[^11] = 0;
            clone[^10] = 0;
            clone[^9] = 0;

            using var archive = new FByteArchive("ContainerHeader", clone, reader.Versions);
            var parsed = new FIoContainerHeader(archive);
            ContainerHeaderField.SetValue(reader, new Lazy<FIoContainerHeader?>(() => parsed));
            return true;
        }
        catch
        {
            return false;
        }
    }
}
