using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Deducer.Media;

/// <summary>Binary glTF 2.0. The data is already right-handed, Y up and in metres, so nothing is converted here.</summary>
public static class GltfExport
{
    private const int Float = 5126, UInt = 5125, UShort = 5123, UByte = 5121;

    /// <param name="png">Returns PNG bytes of a texture path, or null to leave the texture out.</param>
    public static byte[] ToGlb(MeshData mesh, Func<string, byte[]?>? png = null, AnimData? anim = null)
    {
        var w = new Writer();
        var lod = mesh.Lods[0];
        var root = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "DEDUCER" },
            ["scene"] = 0,
        };
        var textures = new Dictionary<string, int?>();
        var materials = new JsonArray();
        foreach (var m in mesh.Materials) materials.Add(Material(m, path => Texture(path)));

        int? Texture(string? path)
        {
            if (path == null || png == null) return null;
            if (textures.TryGetValue(path, out var known)) return known;
            return textures[path] = png(path) is { } bytes ? w.Image(bytes) : null;
        }

        var attributes = new JsonObject
        {
            ["POSITION"] = w.Accessor(lod.Position, 3, "VEC3", true),
            ["NORMAL"] = w.Accessor(lod.Normal, 3, "VEC3"),
        };
        for (var i = 0; i < lod.Uvs.Length && i < 4; i++) attributes[$"TEXCOORD_{i}"] = w.Accessor(lod.Uvs[i], 2, "VEC2");
        if (lod.Color != null) attributes["COLOR_0"] = w.Accessor(lod.Color, 4, "VEC4", UByte, true);
        var skinned = lod.SkinIndex != null && mesh.Bones.Count > 0;
        if (skinned)
        {
            attributes["JOINTS_0"] = w.Accessor(lod.SkinIndex!, 4, "VEC4", UShort, false);
            attributes["WEIGHTS_0"] = w.Accessor(lod.SkinWeight!, 4, "VEC4");
        }
        var targets = new JsonArray();
        foreach (var morph in mesh.Morphs)
        {
            var dense = new float[lod.Position.Length];
            for (var i = 0; i < morph.Index.Length; i++) System.Array.Copy(morph.Delta, i * 3, dense, (int)morph.Index[i] * 3, 3);
            targets.Add(new JsonObject { ["POSITION"] = w.Accessor(dense, 3, "VEC3", true) });
        }

        var primitives = new JsonArray();
        foreach (var section in lod.Sections.Where(s => s.Count > 0))
        {
            var p = new JsonObject
            {
                ["attributes"] = attributes.DeepClone(),
                ["indices"] = w.Accessor(lod.Index[section.First..(section.First + section.Count)], 1, "SCALAR", UInt, false, true),
                ["material"] = section.Material,
            };
            if (targets.Count > 0) p["targets"] = targets.DeepClone();
            primitives.Add(p);
        }
        var gltfMesh = new JsonObject { ["name"] = mesh.Name, ["primitives"] = primitives };
        if (mesh.Morphs.Count > 0)
            gltfMesh["extras"] = new JsonObject { ["targetNames"] = new JsonArray(mesh.Morphs.Select(m => (JsonNode)m.Name).ToArray()) };

        var nodes = new JsonArray();
        var sceneNodes = new JsonArray();
        for (var i = 0; i < mesh.Bones.Count; i++)
        {
            var b = mesh.Bones[i];
            var children = Enumerable.Range(0, mesh.Bones.Count).Where(c => mesh.Bones[c].Parent == i).ToArray();
            var node = new JsonObject { ["name"] = b.Name, ["translation"] = Array(b.T), ["rotation"] = Array(b.R), ["scale"] = Array(b.S) };
            if (children.Length > 0) node["children"] = new JsonArray(children.Select(c => (JsonNode)c).ToArray());
            nodes.Add(node);
            if (b.Parent < 0) sceneNodes.Add(i);
        }
        var meshNode = new JsonObject { ["name"] = mesh.Name, ["mesh"] = 0 };
        if (skinned)
        {
            var inverse = Skeleton.InverseBind(mesh.Bones).SelectMany(m => m).ToArray();
            meshNode["skin"] = 0;
            root["skins"] = new JsonArray(new JsonObject
            {
                ["inverseBindMatrices"] = w.Accessor(inverse, 16, "MAT4"),
                ["joints"] = new JsonArray(Enumerable.Range(0, mesh.Bones.Count).Select(i => (JsonNode)i).ToArray()),
            });
        }
        sceneNodes.Add(nodes.Count);
        nodes.Add(meshNode);
        root["scenes"] = new JsonArray(new JsonObject { ["nodes"] = sceneNodes });
        root["nodes"] = nodes;
        root["meshes"] = new JsonArray(gltfMesh);
        if (materials.Count > 0) root["materials"] = materials;
        if (anim is { Additive: "none" }) AddAnimation(root, w, mesh, anim, nodes.Count - 1);
        return w.Finish(root);
    }

    private static void AddAnimation(JsonObject root, Writer w, MeshData mesh, AnimData anim, int meshNode)
    {
        var samplers = new JsonArray();
        var channels = new JsonArray();
        var bones = mesh.Bones.Select((b, i) => (b.Name, i)).DistinctBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(b => b.Name, b => b.i, StringComparer.OrdinalIgnoreCase);
        var times = Enumerable.Range(0, anim.Frames).Select(f => f / anim.Fps).ToArray();
        int? all = null, single = null;

        void Add(int node, string path, float[] values, int size, string type)
        {
            var input = values.Length == size ? single ??= w.Accessor(new float[] { 0 }, 1, "SCALAR", true) : all ??= w.Accessor(times, 1, "SCALAR", true);
            channels.Add(new JsonObject { ["sampler"] = samplers.Count, ["target"] = new JsonObject { ["node"] = node, ["path"] = path } });
            samplers.Add(new JsonObject { ["input"] = input, ["output"] = w.Accessor(values, size, type) });
        }

        foreach (var b in anim.Bones)
        {
            if (!bones.TryGetValue(b.Name, out var node)) continue;
            if (b.T != null) Add(node, "translation", b.T, 3, "VEC3");
            if (b.R != null) Add(node, "rotation", b.R, 4, "VEC4");
            if (b.S != null) Add(node, "scale", b.S, 3, "VEC3");
        }
        var curves = anim.Curves.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        if (mesh.Morphs.Any(m => curves.ContainsKey(m.Name)))
        {
            var weights = times.SelectMany(t => mesh.Morphs.Select(m => curves.TryGetValue(m.Name, out var c) ? Sample(c, t) : 0)).ToArray();
            var input = all ??= w.Accessor(times, 1, "SCALAR", true);
            channels.Add(new JsonObject { ["sampler"] = samplers.Count, ["target"] = new JsonObject { ["node"] = meshNode, ["path"] = "weights" } });
            samplers.Add(new JsonObject { ["input"] = input, ["output"] = w.Accessor(weights, 1, "SCALAR") });
        }
        if (channels.Count > 0)
            root["animations"] = new JsonArray(new JsonObject { ["name"] = anim.Name, ["samplers"] = samplers, ["channels"] = channels });
    }

    private static float Sample(AnimCurve c, float time)
    {
        var i = System.Array.BinarySearch(c.Times, time);
        if (i >= 0) return c.Values[i];
        i = ~i;
        if (i == 0) return c.Values[0];
        if (i >= c.Times.Length) return c.Values[^1];
        var f = (time - c.Times[i - 1]) / (c.Times[i] - c.Times[i - 1]);
        return c.Values[i - 1] + (c.Values[i] - c.Values[i - 1]) * f;
    }

    /// <summary>The packed maps are not in glTF's channel order, so only colour, normal and emissive are linked.</summary>
    private static JsonObject Material(MaterialInfo m, Func<string?, int?> texture)
    {
        var pbr = new JsonObject
        {
            ["baseColorFactor"] = Array(m.Color.Select(c => Math.Clamp(c, 0, 1)).ToArray()),
            ["metallicFactor"] = m.Orm == null ? Math.Clamp(m.Metallic, 0, 1) : 0f,
            ["roughnessFactor"] = m.Orm == null ? Math.Clamp(m.Roughness, 0, 1) : 0.8f,
        };
        var result = new JsonObject { ["name"] = m.Name, ["pbrMetallicRoughness"] = pbr, ["doubleSided"] = m.DoubleSided };
        if (texture(m.BaseColor) is { } color) pbr["baseColorTexture"] = new JsonObject { ["index"] = color };
        if (texture(m.Normal) is { } normal) result["normalTexture"] = new JsonObject { ["index"] = normal };
        if (texture(m.Emissive) is { } emissive)
        {
            result["emissiveTexture"] = new JsonObject { ["index"] = emissive };
            result["emissiveFactor"] = new JsonArray(1, 1, 1);
        }
        if (m.Blend == "masked") (result["alphaMode"], result["alphaCutoff"]) = ("MASK", m.AlphaCutoff);
        else if (m.Blend != "opaque") result["alphaMode"] = "BLEND";
        return result;
    }

    private static JsonArray Array(float[] v) => new(v.Select(x => (JsonNode)x).ToArray());

    private sealed class Writer
    {
        private readonly BlobBuilder _blob = new();
        private readonly JsonArray _views = [], _accessors = [], _images = [], _textures = [];

        public int Accessor(float[] data, int size, string type, bool bounds = false)
        {
            var a = new JsonObject
            {
                ["bufferView"] = View(_blob.Add(data).Offset, data.Length * 4), ["componentType"] = Float, ["count"] = data.Length / size, ["type"] = type,
            };
            if (bounds && data.Length > 0)
            {
                float[] min = Enumerable.Repeat(float.MaxValue, size).ToArray(), max = Enumerable.Repeat(float.MinValue, size).ToArray();
                for (var i = 0; i < data.Length; i++)
                    (min[i % size], max[i % size]) = (Math.Min(min[i % size], data[i]), Math.Max(max[i % size], data[i]));
                (a["min"], a["max"]) = (Array(min), Array(max));
            }
            return Add(a);
        }

        public int Accessor<T>(T[] data, int size, string type, int component, bool normalized, bool index = false) where T : struct
        {
            var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes<T>(data);
            var a = new JsonObject
            {
                ["bufferView"] = View(_blob.AddBytes(bytes), bytes.Length, index), ["componentType"] = component, ["count"] = data.Length / size, ["type"] = type,
            };
            if (normalized) a["normalized"] = true;
            return Add(a);
        }

        public int Image(byte[] png)
        {
            _images.Add(new JsonObject { ["bufferView"] = View(_blob.AddBytes(png), png.Length), ["mimeType"] = "image/png" });
            _textures.Add(new JsonObject { ["source"] = _images.Count - 1 });
            return _textures.Count - 1;
        }

        private int Add(JsonObject accessor)
        {
            _accessors.Add(accessor);
            return _accessors.Count - 1;
        }

        private int View(int offset, int length, bool index = false)
        {
            var v = new JsonObject { ["buffer"] = 0, ["byteOffset"] = offset, ["byteLength"] = length };
            if (index) v["target"] = 34963;
            _views.Add(v);
            return _views.Count - 1;
        }

        public byte[] Finish(JsonObject root)
        {
            var data = _blob.ToArray();
            var padding = (4 - data.Length % 4) % 4;
            root["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = data.Length + padding });
            root["bufferViews"] = _views;
            root["accessors"] = _accessors;
            if (_images.Count > 0) (root["images"], root["textures"]) = (_images, _textures);
            var json = Encoding.UTF8.GetBytes(root.ToJsonString(new JsonSerializerOptions()));
            var jsonPadding = (4 - json.Length % 4) % 4;
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);
            w.Write(0x46546C67u);
            w.Write(2u);
            w.Write((uint)(12 + 8 + json.Length + jsonPadding + 8 + data.Length + padding));
            w.Write((uint)(json.Length + jsonPadding));
            w.Write(0x4E4F534Au);
            w.Write(json);
            for (var i = 0; i < jsonPadding; i++) w.Write((byte)' ');
            w.Write((uint)(data.Length + padding));
            w.Write(0x004E4942u);
            w.Write(data);
            for (var i = 0; i < padding; i++) w.Write((byte)0);
            return stream.ToArray();
        }
    }
}
