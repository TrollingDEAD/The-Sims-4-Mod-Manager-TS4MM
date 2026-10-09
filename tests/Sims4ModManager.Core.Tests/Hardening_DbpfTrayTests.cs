using System.IO.Compression;
using Sims4ModManager.Core.Dbpf;
using Sims4ModManager.Core.Models;
using Sims4ModManager.Core.Tray;
using static Sims4ModManager.Core.Tests.TrayTestFiles;

namespace Sims4ModManager.Core.Tests;

public class Hardening_DbpfTrayTests : IDisposable
{
    private readonly string _root;
    private readonly string _tray;
    private readonly string _mods;

    public Hardening_DbpfTrayTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "S4MM_Hardening_" + Guid.NewGuid());
        _tray = Path.Combine(_root, "Tray");
        _mods = Path.Combine(_root, "Mods");
        Directory.CreateDirectory(_tray);
        Directory.CreateDirectory(_mods);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    // --- RefPack --------------------------------------------------------------------------------

    [Fact]
    public void RefPackDecompressesValidStream()
    {
        var result = RefPack.Decompress(new byte[] { 0x10, 0xFB, 0, 0, 3, 0xFF, 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, result);
    }

    [Fact]
    public void RefPackTruncatedLiteralsThrowInvalidData() =>
        Assert.Throws<InvalidDataException>(() => RefPack.Decompress(new byte[] { 0x10, 0xFB, 0, 0, 3, 0xFF, 1 }));

    [Fact]
    public void RefPackTruncatedOpcodeThrowsInvalidData() =>
        Assert.Throws<InvalidDataException>(() => RefPack.Decompress(new byte[] { 0x10, 0xFB, 0, 0, 3, 0x00 }));

    [Fact]
    public void RefPackTruncatedHeaderThrowsInvalidData() =>
        Assert.Throws<InvalidDataException>(() => RefPack.Decompress(new byte[] { 0x81, 0xFB, 0, 0, 0 }));

    [Fact]
    public void RefPackOversizeHeaderThrowsInvalidData() =>
        Assert.Throws<InvalidDataException>(() => RefPack.Decompress(new byte[] { 0x80, 0xFB, 0xFF, 0xFF, 0xFF, 0xFF, 0xFC }));

    [Fact]
    public void RefPackHonorsExplicitLimit() =>
        Assert.Throws<InvalidDataException>(() => RefPack.Decompress(new byte[] { 0x10, 0xFB, 0, 0, 3, 0xFF, 1, 2, 3 }, maxOutputSize: 2));

    [Fact]
    public void ReadResourceWithCorruptRefPackThrowsOnlyInvalidData()
    {
        byte[] stored = { 0x80, 0xFB, 0xFF, 0xFF, 0xFF, 0xFF, 0xFC };
        using var stream = new MemoryStream(stored);
        var resource = new PackageResource(new ResourceKey(1, 0, 1), 0, (uint)stored.Length, 3, RefPack.CompressionType);

        Assert.Throws<InvalidDataException>(() => DbpfReader.ReadResource(stream, resource));
    }

    [Fact]
    public void ReadResourceRejectsZlibBeyondDeclaredSize()
    {
        byte[] stored;
        using (var buffer = new MemoryStream())
        {
            using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
                zlib.Write(new byte[100_000]);
            stored = buffer.ToArray();
        }
        using var stream = new MemoryStream(stored);
        var resource = new PackageResource(new ResourceKey(1, 0, 1), 0, (uint)stored.Length, 100, DbpfReader.CompressionZlib);

        Assert.Throws<InvalidDataException>(() => DbpfReader.ReadResource(stream, resource));
    }

    // --- Archive extraction -------------------------------------------------------------------

    private string MakeZip(string name, Action<ZipArchive> fill)
    {
        string path = Path.Combine(_root, name);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            fill(zip);
        return path;
    }

    private static void AddEntry(ZipArchive zip, string name, byte[] content)
    {
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(content);
    }

    [Fact]
    public void ZipSlipEntriesStayBlocked()
    {
        string evilName = "evil-" + Guid.NewGuid().ToString("N") + ".package";
        string zip = MakeZip("slip.zip", z =>
        {
            AddEntry(z, "../" + evilName, new byte[] { 1 });
            AddEntry(z, "good.package", new byte[] { 2 });
        });

        using var plan = TrayInstaller.Analyze(new[] { zip }, _tray, _mods);

        var stagingRoot = Path.Combine(Path.GetTempPath(), "Sims4ModManager");
        Assert.False(Directory.Exists(stagingRoot) && Directory.EnumerateFiles(stagingRoot, evilName, SearchOption.AllDirectories).Any());
        Assert.False(File.Exists(Path.Combine(_root, evilName)));
        var entry = Assert.Single(plan.Entries);
        Assert.EndsWith("good.package", entry.TargetPath);
    }

    [Fact]
    public void ArchiveWithTooManyEntriesIsSkippedAndStagingRemoved()
    {
        string zip = MakeZip("many.zip", z =>
        {
            for (int i = 0; i <= 50_000; i++)
                z.CreateEntry($"f/{i}.txt");
        });

        using var plan = TrayInstaller.Analyze(new[] { zip }, _tray, _mods);

        Assert.Empty(plan.Entries);
        Assert.Contains(plan.Warnings, w => w.Contains("many.zip"));
    }

    // --- Library scanner ------------------------------------------------------------------------

    [Fact]
    public void TrayItemDoesNotClaimGroupThatIsAnItemItself()
    {
        const ulong householdId = 0x006f16ac32db0015;
        const ulong lotId = 0x004f15e4a7600045;

        // The household's metadata (wrongly) lists the lot's id as one of its sims.
        File.WriteAllBytes(Path.Combine(_tray, FileName(1, householdId, "trayitem")),
            TrayItem(householdId, 1, "Haushalt", sims: new[] { ("Hans", "Muster", lotId) }));
        File.WriteAllBytes(Path.Combine(_tray, FileName(0, householdId, "householdbinary")), DataReferencing());
        File.WriteAllBytes(Path.Combine(_tray, FileName(1, lotId, "trayitem")), TrayItem(lotId, 2, "Villa", lotSize: (30, 20)));
        File.WriteAllBytes(Path.Combine(_tray, FileName(0, lotId, "blueprint")), DataReferencing());

        var items = TrayLibraryScanner.Scan(_tray).Items;

        Assert.Equal(2, items.Count);
        var lot = Assert.Single(items, i => i.Type == TrayItemType.Lot);
        Assert.Equal(2, lot.Files.Count);
        var household = Assert.Single(items, i => i.Type == TrayItemType.Household);
        Assert.Equal(2, household.Files.Count);
    }
}
