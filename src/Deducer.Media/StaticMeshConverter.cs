using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

public sealed class StaticMeshConverter(Packages packages, MaterialReader materials)
{
    private const uint OptionalPayload = 0x800, MemoryMapped = 0x1000;

    public MeshData Convert(string path)
    {
        var file = packages.File(path);
        var package = packages.Provider.LoadPackage(file);
        if (package is not IoPackage io) throw new StaticMeshFormatException("not an IoStore package");
        var bytes = file.Read();
        var payloads = new Dictionary<string, byte[]?>();

        byte[]? Bulk(int index)
        {
            if (index < 0 || index >= io.BulkDataMap.Length) return null;
            var entry = io.BulkDataMap[index];
            if (entry.SerialSize == 0) return [];
            var ext = (entry.Flags & OptionalPayload) != 0 ? ".uptnl" : (entry.Flags & MemoryMapped) != 0 ? ".m.ubulk" : ".ubulk";
            if (!payloads.TryGetValue(ext, out var data))
                payloads[ext] = data = packages.Provider.Files.TryGetValue(file.PathWithoutExtension + ext, out var f) ? f.Read() : null;
            if (data == null && ext == ".uptnl") return [];
            if (data == null || entry.SerialOffset + entry.SerialSize > (ulong)data.Length) return null;
            return data.AsSpan((int)entry.SerialOffset, (int)entry.SerialSize).ToArray();
        }

        var name = file.NameWithoutExtension;
        var header = io.Summary.TotalHeaderSize;
        var read = StaticMeshReader.Read(bytes, header, Bulk);
        var slots = StaticMeshReader.ReadMaterialSlots(bytes, read.End, io.ImportMapLength, io.NameMap.Length);
        var infos = slots.Select((s, i) => materials.Read(s == 0 ? null : new FPackageIndex(package, s), $"slot {i}")).ToList();
        var used = read.Lods.SelectMany(l => l.Sections).Max(s => s.Material);
        while (infos.Count <= used) infos.Add(MaterialReader.Default($"slot {infos.Count}"));
        var mesh = package.GetExports().FirstOrDefault(e => e.ExportType == "StaticMesh");
        return new MeshData { Name = name, Kind = "static", Materials = infos, Lods = read.Lods, ScreenSize = read.ScreenSize, MinLod = mesh == null ? 0 : StaticMeshReader.MinLod(mesh) };
    }
}
