using System.Text;
using System.Text.Json;
using Deducer.Core.Config;

namespace Deducer.Tests;

/// <summary>Protobuf writer for synthetic messages.</summary>
public sealed class Wire
{
    private readonly MemoryStream _out = new();

    public static byte[] Varint(ulong v)
    {
        var b = new List<byte>();
        for (; v >= 0x80; v >>= 7) b.Add((byte)(v | 0x80));
        b.Add((byte)v);
        return [.. b];
    }

    public Wire Raw(byte[] bytes) { _out.Write(bytes); return this; }
    public Wire Tag(int field, int wire) => Raw(Varint((ulong)(field << 3 | wire)));
    public Wire Int(int field, long v) => Tag(field, 0).Raw(Varint((ulong)v));
    public Wire Bytes(int field, byte[] v) => Tag(field, 2).Raw(Varint((ulong)v.Length)).Raw(v);
    public Wire Text(int field, string v) => Bytes(field, Encoding.UTF8.GetBytes(v));
    public byte[] Done => _out.ToArray();

    public static byte[] Data(string schema, params byte[][] rows) => Data(schema, [], rows);

    public static byte[] Data(string schema, string[] lists, params byte[][] rows)
    {
        var payload = new Wire();
        foreach (var r in rows) payload.Bytes(1, r);
        var all = new Wire().Text(1, schema).Bytes(2, payload.Done);
        foreach (var l in lists) all.Text(3, l);
        return all.Done;
    }
}

/// <summary>Temporary project folder plus an empty fake install.</summary>
public sealed class Sandbox : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("deducer-test-").FullName;
    public string Game => Path.Combine(Root, "game");
    public string Paks => Path.Combine(Game, "SilverPalace", "Content", "Paks");

    public Sandbox()
    {
        Directory.CreateDirectory(Paks);
        Directory.CreateDirectory(Path.Combine(Root, "config"));
        Configure();
    }

    public void Configure(string? output = null, string? aesKey = null, string? keyFrom = null, string? cache = null) =>
        File.WriteAllText(Path.Combine(Root, "config", "settings.json"), JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["game_dir"] = Game, ["output_dir"] = output, ["cache_dir"] = cache, ["aes_key"] = aesKey, ["key_from"] = keyFrom,
        }));

    public DeducerSettings Load(string? envKey = "0x0000000000000000000000000000000000000000000000000000000000000000") =>
        DeducerSettings.Load(Root, _ => envKey);

    public void Dispose() => Directory.Delete(Root, true);
}

public static class FakePak
{
    /// <summary>Unencrypted version 3 pak holding stored files.</summary>
    public static void Write(string file, string mount, params (string Name, byte[] Data)[] files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var s = new MemoryStream();
        using var w = new BinaryWriter(s);
        var offsets = new List<long>();
        foreach (var (_, data) in files)
        {
            offsets.Add(s.Position);
            Entry(w, 0, data);
            w.Write(data);
        }
        var index = s.Position;
        Name(w, mount);
        w.Write(files.Length);
        for (var i = 0; i < files.Length; i++)
        {
            Name(w, files[i].Name);
            Entry(w, offsets[i], files[i].Data);
        }
        var size = s.Position - index;
        w.Write(0x5A6F12E1u);
        w.Write(3);
        w.Write(index);
        w.Write(size);
        w.Write(new byte[20]);
        File.WriteAllBytes(file, s.ToArray());
    }

    /// <summary>Version 7 footer of a pak whose index needs a key of its own.</summary>
    public static void WriteLocked(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var s = new MemoryStream();
        using var w = new BinaryWriter(s);
        w.Write(new byte[64]);
        w.Write(Enumerable.Repeat((byte)7, 16).ToArray());
        w.Write((byte)1);
        w.Write(0x5A6F12E1u);
        w.Write(7);
        w.Write(0L);
        w.Write(64L);
        w.Write(new byte[20]);
        File.WriteAllBytes(file, s.ToArray());
    }

    /// <summary>Version 7 pak with AES-256-ECB encrypted index and payload (for testing per-GUID key validation & decryption).</summary>
    public static void WriteEncryptedV7(string file, string mount, byte[] guidBytes, byte[] aesKey32, params (string Name, byte[] Data)[] files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = aesKey32;
        aes.Mode = System.Security.Cryptography.CipherMode.ECB;
        aes.Padding = System.Security.Cryptography.PaddingMode.None;
        using var enc = aes.CreateEncryptor();

        byte[] EncryptAligned(byte[] plain)
        {
            var alignedLen = (plain.Length + 15) / 16 * 16;
            if (alignedLen == 0) alignedLen = 16;
            var padded = new byte[alignedLen];
            plain.CopyTo(padded, 0);
            var cipher = new byte[alignedLen];
            enc.TransformBlock(padded, 0, alignedLen, cipher, 0);
            return cipher;
        }

        using var s = new MemoryStream();
        using var w = new BinaryWriter(s);
        var offsets = new List<long>();
        foreach (var (_, data) in files)
        {
            offsets.Add(s.Position);
            Entry(w, 0, data, encrypted: true);
            w.Write(EncryptAligned(data));
        }

        byte[] plainIndex;
        using (var idxStream = new MemoryStream())
        using (var iw = new BinaryWriter(idxStream))
        {
            Name(iw, mount);
            iw.Write(files.Length);
            for (var i = 0; i < files.Length; i++)
            {
                Name(iw, files[i].Name);
                Entry(iw, offsets[i], files[i].Data, encrypted: true);
            }
            plainIndex = idxStream.ToArray();
        }

        var encryptedIndex = EncryptAligned(plainIndex);
        var indexOffset = s.Position;
        w.Write(encryptedIndex);
        var indexHash = System.Security.Cryptography.SHA1.HashData(plainIndex);
        w.Write(guidBytes);
        w.Write((byte)1);
        w.Write(0x5A6F12E1u);
        w.Write(7);
        w.Write(indexOffset);
        w.Write((long)encryptedIndex.Length);
        w.Write(indexHash);
        File.WriteAllBytes(file, s.ToArray());
    }

    private static void Entry(BinaryWriter w, long offset, byte[] data, bool encrypted = false)
    {
        w.Write(offset);
        w.Write((long)data.Length);
        w.Write((long)data.Length);
        w.Write(0);
        w.Write(System.Security.Cryptography.SHA1.HashData(data));
        w.Write((byte)(encrypted ? 1 : 0));
        w.Write(0);
    }

    private static void Name(BinaryWriter w, string text)
    {
        w.Write(text.Length + 1);
        w.Write(Encoding.ASCII.GetBytes(text));
        w.Write((byte)0);
    }
}
