using System.IO.Compression;
using Sims4ModManager.Core.Backup;
using Sims4ModManager.Core.Saves;

namespace Sims4ModManager.Core.Tests;

public class VerifyAfterWriteTests : IDisposable
{
    private readonly string _root;

    public VerifyAfterWriteTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "S4MM_Verify_" + Guid.NewGuid());
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string P(string name) => Path.Combine(_root, name);

    private static byte[] GoodPackageBytes() => TestDbpfBuilder.Build(new (uint Type, uint Group, ulong Instance)[] { (1u, 0u, 1UL) });

    private string ValidPackage(string name)
    {
        string path = P(name);
        File.WriteAllBytes(path, GoodPackageBytes());
        return path;
    }

    // ---- FileOperationVerifier ----

    [Fact]
    public void CheckMoved_Succeeds_WhenTargetHasSizeAndSourceIsGone()
    {
        File.WriteAllBytes(P("b.bin"), new byte[10]);
        Assert.Null(FileOperationVerifier.CheckMoved(P("a.bin"), P("b.bin"), 10));
    }

    [Fact]
    public void CheckMoved_ReportsMissingTarget()
    {
        Assert.NotNull(FileOperationVerifier.CheckMoved(P("a.bin"), P("b.bin"), 10));
    }

    [Fact]
    public void CheckMoved_ReportsSizeMismatch()
    {
        File.WriteAllBytes(P("b.bin"), new byte[5]);
        Assert.Contains("5", FileOperationVerifier.CheckMoved(P("a.bin"), P("b.bin"), 10));
    }

    [Fact]
    public void CheckMoved_ReportsLeftoverSource()
    {
        File.WriteAllBytes(P("a.bin"), new byte[10]);
        File.WriteAllBytes(P("b.bin"), new byte[10]);
        Assert.NotNull(FileOperationVerifier.CheckMoved(P("a.bin"), P("b.bin"), 10));
    }

    [Fact]
    public void CheckWritten_AcceptsGoodPackage_RejectsTruncatedAndGarbage()
    {
        string good = ValidPackage("good.package");
        Assert.Null(FileOperationVerifier.CheckWritten(good, new FileInfo(good).Length, parsePackage: true));

        byte[] bytes = File.ReadAllBytes(good);
        File.WriteAllBytes(P("trunc.package"), bytes[..40]);
        Assert.NotNull(FileOperationVerifier.CheckWritten(P("trunc.package"), parsePackage: true));

        File.WriteAllBytes(P("junk.package"), new byte[500]);
        Assert.NotNull(FileOperationVerifier.CheckWritten(P("junk.package"), parsePackage: true));
        Assert.NotNull(FileOperationVerifier.CheckWritten(P("none.package")));
    }

    // ---- Wiring: ModToggleService / ChangeRecorder ----

    private (ChangeJournal Journal, ChangeRecorder Recorder) NewRecorder()
    {
        var journal = new ChangeJournal(P("journal"));
        return (journal, journal.Begin("test"));
    }

    private Core.Models.ModEntry ScanMod()
    {
        string mods = P("mods");
        Directory.CreateDirectory(mods);
        File.WriteAllBytes(Path.Combine(mods, "Mod.package"), GoodPackageBytes());
        return ModScanner.Scan(mods).Single();
    }

    [Fact]
    public void Toggle_HappyPath_StillWorksAndIsJournaled()
    {
        var entry = ScanMod();
        var (journal, recorder) = NewRecorder();
        using (recorder)
            Assert.True(ModToggleService.SetEnabled(entry, false, recorder).Success);
        Assert.True(File.Exists(entry.Files[0].AbsolutePath + ".disabled"));
        Assert.Single(journal.List().Single().Operations);
    }

    [Fact]
    public void Toggle_SilentlyFailingMove_IsReportedAndNotJournaled()
    {
        var entry = ScanMod();
        var (journal, recorder) = NewRecorder();
        // Simulates an antivirus quarantining the file right after the rename: the target vanishes.
        recorder.AfterFileOperation = (from, to) => File.Delete(to);
        ToggleResult result;
        using (recorder)
            result = ModToggleService.SetEnabled(entry, false, recorder);
        Assert.False(result.Success);
        Assert.Contains("Verification failed", result.Failures.Single().Message);
        Assert.Empty(journal.List()); // nothing was journaled
    }

    [Fact]
    public void Toggle_TruncatedTarget_IsMovedBackAndNotJournaled()
    {
        var entry = ScanMod();
        string path = entry.Files[0].AbsolutePath;
        var (journal, recorder) = NewRecorder();
        recorder.AfterFileOperation = (from, to) => File.WriteAllBytes(to, new byte[3]);
        ToggleResult result;
        using (recorder)
            result = ModToggleService.SetEnabled(entry, false, recorder);
        Assert.False(result.Success);
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".disabled"));
        Assert.Empty(journal.List());
    }

    [Fact]
    public void Replace_CorruptPackage_KeepsOriginalAndIsNotJournaled()
    {
        string path = ValidPackage("Mod.package");
        byte[] before = File.ReadAllBytes(path);
        var (journal, recorder) = NewRecorder();
        using (recorder)
            Assert.Throws<FileVerificationException>(() => recorder.Replace(path, temp => File.WriteAllBytes(temp, new byte[200])));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".s4mm-tmp"));
        Assert.Empty(journal.List());
    }

    [Fact]
    public void Create_GoodPackage_Works_BadPackage_Throws()
    {
        var (journal, recorder) = NewRecorder();
        byte[] good = GoodPackageBytes();
        using (recorder)
        {
            recorder.Create(P("new.package"), t => File.WriteAllBytes(t, good));
            Assert.Throws<FileVerificationException>(() => recorder.Create(P("bad.package"), t => File.WriteAllBytes(t, good[..50])));
        }
        Assert.True(File.Exists(P("new.package")));
        Assert.False(File.Exists(P("bad.package")));
        Assert.Single(journal.List().Single().Operations);
    }

    [Fact]
    public void CopyIn_TruncatedCopy_IsRejected()
    {
        File.WriteAllBytes(P("src.bin"), new byte[100]);
        var (journal, recorder) = NewRecorder();
        recorder.AfterFileOperation = (temp, target) => File.WriteAllBytes(temp, new byte[10]);
        using (recorder)
            Assert.Throws<FileVerificationException>(() => recorder.CopyIn(P("src.bin"), P("dst.bin")));
        Assert.False(File.Exists(P("dst.bin")));
        Assert.Empty(journal.List());
    }

    // ---- BackupVerifier ----

    private string MakeZip(string name, int entries = 3)
    {
        string path = P(name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var rnd = new Random(1);
        for (int i = 0; i < entries; i++)
        {
            using var s = zip.CreateEntry($"saves/f{i}.bin", CompressionLevel.Optimal).Open();
            var data = new byte[5000];
            rnd.NextBytes(data);
            s.Write(data);
        }
        return path;
    }

    [Fact]
    public void VerifyZip_GoodArchive_Passes()
    {
        var result = BackupVerifier.VerifyZip(MakeZip("ok.zip"));
        Assert.True(result.Ok);
        Assert.Equal(3, result.EntriesChecked);
    }

    [Fact]
    public void VerifyZip_TruncatedArchive_Fails()
    {
        string zip = MakeZip("t.zip");
        byte[] bytes = File.ReadAllBytes(zip);
        File.WriteAllBytes(zip, bytes[..(bytes.Length / 2)]);
        var result = BackupVerifier.VerifyZip(zip);
        Assert.False(result.Ok);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void VerifyZip_Garbage_AndMissing_Fail()
    {
        File.WriteAllBytes(P("junk.zip"), new byte[300]);
        Assert.False(BackupVerifier.VerifyZip(P("junk.zip")).Ok);
        Assert.False(BackupVerifier.VerifyZip(P("nope.zip")).Ok);
    }

    [Fact]
    public void VerifyFolder_AndVerifyLatest_WorkOnSaveBackups()
    {
        string src = P("saves");
        Directory.CreateDirectory(src);
        string savePath = Path.Combine(src, "Slot_00000001.save");
        File.WriteAllBytes(savePath, new byte[1000]);
        var backups = new SaveBackups(P("backups"));
        var info = new SaveGameInfo { Path = savePath, Slot = 1, Name = "x", SavedWithVersion = "1" };
        var made = backups.Create(info, automatic: true);

        Assert.True(BackupVerifier.VerifyFolder(made.Folder).Ok);
        Assert.True(BackupVerifier.VerifyLatest(backups).Ok);

        File.WriteAllBytes(Path.Combine(made.Folder, "Slot_00000001.save"), Array.Empty<byte>());
        Assert.False(BackupVerifier.VerifyLatest(backups).Ok);
        Assert.True(BackupVerifier.VerifyLatest(new SaveBackups(P("none"))).Ok); // no backup yet is not an error
    }

    [Fact]
    public void PeriodicCheck_IsDueAfterAWeek()
    {
        var now = DateTime.UtcNow;
        Assert.True(BackupVerifier.IsPeriodicCheckDue(null, now));
        Assert.False(BackupVerifier.IsPeriodicCheckDue(now.AddDays(-2), now));
        Assert.True(BackupVerifier.IsPeriodicCheckDue(now.AddDays(-8), now));
    }
}
