using System.Text;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;

namespace Deducer.Tests;

public sealed class KeyAndContainerTests : IDisposable
{
    private const string Mount = "../../../SilverPalace/Content/";
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    [Fact]
    public void SecureKeyStore_protects_and_redacts_secrets()
    {
        var secretHex = new string('e', 64);
        var key = ArchiveKey.Parse(secretHex);
        var guid = "11223344-55667788-99AABBCC-DDEEFF00";

        IKeyProtector protector = OperatingSystem.IsWindows() ? new DpapiKeyProtector() : new PassThroughKeyProtector();
        var storePath = Path.Combine(_box.Root, "keystore.dpapi");
        var store = new SecureKeyStore(storePath, protector);
        store.AddOrUpdate(guid, key, "UnitTest");

        // Plaintext secret must never be written to the keystore file on disk when DPAPI is active.
        if (OperatingSystem.IsWindows())
            Assert.DoesNotContain(secretHex, File.ReadAllText(storePath), StringComparison.OrdinalIgnoreCase);

        var loaded = store.Load();
        var item = Assert.Single(loaded);
        Assert.Equal("112233445566778899AABBCCDDEEFF00", item.GuidHex);
        Assert.Equal("0x" + secretHex, item.Key.Reveal());
        Assert.DoesNotContain(secretHex, item.ToString(), StringComparison.OrdinalIgnoreCase);

        // Redactor hides both explicit keys and arbitrary 64-hex sequences.
        var redacted = SecretRedactor.Redact($"Failed with key 0x{secretHex} and {new string('f', 64)}", [key]);
        Assert.DoesNotContain(secretHex, redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(new string('f', 64), redacted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[REDACTED_KEY]", redacted);

        Assert.True(store.Remove(guid));
        Assert.Empty(store.Load());
    }

    [Fact]
    public void ContainerScanner_identifies_missing_key_invalid_key_and_missing_disk_files()
    {
        FakePak.Write(Path.Combine(_box.Paks, "open.pak"), Mount, ("Cfg/a.ini", Encoding.UTF8.GetBytes("ok=1")));
        var lockedPakPath = Path.Combine(_box.Game, "SilverPalace", "Saved", "PersistentDownloadDir", "Paks", "Extra-1.0.0-001", "locked_pack.pak");
        FakePak.WriteLocked(lockedPakPath);

        // TSV names both the locked container on disk and a missing container not on disk.
        var tsv = Path.Combine(_box.Root, "names.tsv");
        File.WriteAllText(tsv,
            "locked_pack\t/Game/ArtRes/CharRes/Boss/AshleyBoss/SK_Boss\r\n" +
            "missing_pack\t/Game/ArtRes/CharRes/Hero/Munin/SK_Munin\r\n");
        var (index, _) = KnownAssetImporter.ImportFile(tsv, "1.0.0", "1.0.0");

        // Case 1: No key provided for the locked container's GUID (070707... from FakePak.WriteLocked)
        var scanNoKey = ContainerScanner.Scan(_box.Game, [], [], index, "1.0.0");
        var openRec = scanNoKey.Containers.Single(c => c.ContainerName == "open");
        Assert.Equal(KeyStatus.NOT_REQUIRED, openRec.KeyStatus);
        Assert.Equal(ContainerIndexStatus.READABLE, openRec.IndexStatus);
        Assert.Equal(ContainerPayloadStatus.READABLE, openRec.PayloadStatus);

        var lockedRec = scanNoKey.Containers.Single(c => c.ContainerName == "locked_pack");
        Assert.True(lockedRec.IsEncrypted);
        Assert.Equal(KeyStatus.KEY_MISSING, lockedRec.KeyStatus);
        Assert.Equal(ContainerIndexStatus.LOCKED, lockedRec.IndexStatus);
        Assert.Equal(ContainerPayloadStatus.LOCKED, lockedRec.PayloadStatus);
        Assert.Null(lockedRec.PackageCount); // Never guessed for encrypted .pak
        Assert.Equal(1, lockedRec.KnownPathCount);

        var missingRec = scanNoKey.Containers.Single(c => c.ContainerName == "missing_pack");
        Assert.Equal(ContainerIndexStatus.FILE_MISSING, missingRec.IndexStatus);
        Assert.Equal(ContainerPayloadStatus.FILE_MISSING, missingRec.PayloadStatus);

        // Case 2: Candidate key for GUID 070707... fails validation -> KEY_INVALID, never crashes, never leaks secret
        var wrongHex = new string('a', 64);
        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks.dat"), new PassThroughKeyProtector());
        store.AddOrUpdate(new string('0', 0) + "07070707070707070707070707070707", ArchiveKey.Parse(wrongHex), "TestKey");
        var candidates = store.Load();

        var scanWrongKey = ContainerScanner.Scan(_box.Game, candidates, [], index, "1.0.0");
        var invalidRec = scanWrongKey.Containers.Single(c => c.ContainerName == "locked_pack");
        Assert.True(invalidRec.KeyStatus is KeyStatus.KEY_INVALID or KeyStatus.KEY_VALIDATION_UNKNOWN);
        Assert.Equal(ContainerPayloadStatus.LOCKED, invalidRec.PayloadStatus);
        Assert.Empty(scanWrongKey.ValidatedKeys);

        // Diagnostic report must never contain the secret key
        var (_, mdPath) = DiagnosticReportWriter.WriteRedacted(_box.Root, _box.Game, "1.0.0", scanWrongKey, index, [$"Used test key 0x{wrongHex}"]);
        var mdText = File.ReadAllText(mdPath);
        Assert.DoesNotContain(wrongHex, mdText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Valid_per_guid_key_validates_unlocks_and_mounts_encrypted_v7_pak()
    {
        var guid = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0x11223344u, 0x55667788u, 0x99AABBCu, 0xDDEEFF00u);
        var guidBytes = new byte[16];
        BitConverter.GetBytes(guid.A).CopyTo(guidBytes, 0);
        BitConverter.GetBytes(guid.B).CopyTo(guidBytes, 4);
        BitConverter.GetBytes(guid.C).CopyTo(guidBytes, 8);
        BitConverter.GetBytes(guid.D).CopyTo(guidBytes, 12);
        var keyHex = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
        var keyBytes = Convert.FromHexString(keyHex);

        var encPak = Path.Combine(_box.Paks, "custom_guid.pak");
        FakePak.WriteEncryptedV7(encPak, Mount, guidBytes, keyBytes, ("Cfg/secret.ini", Encoding.UTF8.GetBytes("unlocked=true")));

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_valid.dat"), new PassThroughKeyProtector());
        var importRes = KeyDiscoveryService.ImportToStore(store, KeyGuidHelper.FromFGuid(guid), keyHex, null);
        Assert.Equal(1, importRes.ImportedCount);

        var candidates = store.Load();
        var scan = ContainerScanner.Scan(_box.Game, candidates, [], null, "1.0.63.6");
        var rec = Assert.Single(scan.Containers);
        Assert.Equal(KeyStatus.KEY_VALIDATED, rec.KeyStatus);
        Assert.Equal(ContainerIndexStatus.READABLE, rec.IndexStatus);
        Assert.Equal(ContainerPayloadStatus.READABLE, rec.PayloadStatus);
        Assert.Single(scan.ValidatedKeys);

        using var lib = GameLibrary.Open(_box.Game, scan.ValidatedKeys);
        Assert.Equal("unlocked=true", Encoding.UTF8.GetString(lib.Read("SilverPalace/Content/Cfg/secret.ini")));
    }
}
