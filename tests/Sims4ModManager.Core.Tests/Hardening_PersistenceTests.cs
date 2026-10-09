using Sims4ModManager.Core.Backup;
using Sims4ModManager.Core.Catalog;
using Sims4ModManager.Core.Models;
using Sims4ModManager.Core.Persistence;

namespace Sims4ModManager.Core.Tests;

public class Hardening_PersistenceTests : IDisposable
{
    private readonly string _root;
    private readonly string _mods;

    public Hardening_PersistenceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "S4MM_Hardening_" + Guid.NewGuid());
        _mods = Path.Combine(_root, "Mods");
        Directory.CreateDirectory(_mods);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData(@"..\Escaped")]
    [InlineData(@"Sub\..\..\Escaped")]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData("bad:name")]
    public void MoveRejectsCollectionNamesThatLeaveTheModsFolder(string target)
    {
        File.WriteAllBytes(Path.Combine(_mods, "MyHair.package"), new byte[] { 0 });
        var mod = ModScanner.Scan(_mods).Single();
        var journal = new ChangeJournal(Path.Combine(_root, "journal"));

        using (var recorder = journal.Begin("move"))
        {
            var result = ModMover.Move(mod, _mods, target, recorder);
            Assert.False(result.Success);
            Assert.Equal(0, recorder.OperationCount);
        }

        Assert.True(File.Exists(Path.Combine(_mods, "MyHair.package")));
        Assert.False(Directory.Exists(Path.Combine(_root, "Escaped")));
    }

    [Fact]
    public void FailedFolderMoveRollsBackFilesAlreadyMoved()
    {
        string setDir = Path.Combine(_mods, "Set");
        Directory.CreateDirectory(setDir);
        File.WriteAllBytes(Path.Combine(setDir, "a.package"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(setDir, "b.package"), new byte[] { 2 });
        var mod = ModScanner.Scan(_mods).Single();
        string locked = mod.Files[^1].AbsolutePath;
        var journal = new ChangeJournal(Path.Combine(_root, "journal"));

        using (var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        using (var recorder = journal.Begin("move"))
        {
            var result = ModMover.Move(mod, _mods, "Target", recorder);
            Assert.False(result.Success);
        }

        Assert.True(File.Exists(Path.Combine(setDir, "a.package")));
        Assert.True(File.Exists(Path.Combine(setDir, "b.package")));
        Assert.False(File.Exists(Path.Combine(_mods, "Target", "Set", "a.package")));
    }

    [Fact]
    public void JournalManifestSurvivesAbortWithoutDispose()
    {
        var journal = new ChangeJournal(Path.Combine(_root, "journal"));
        string victim = Path.Combine(_mods, "victim.package");
        File.WriteAllBytes(victim, new byte[] { 1 });
        for (int i = 0; i < 25; i++)
            File.WriteAllBytes(Path.Combine(_mods, $"m{i}.package"), new byte[] { 1 });

        var recorder = journal.Begin("crash"); // never disposed: simulates a killed process
        recorder.Delete(victim);
        var afterDelete = Assert.Single(journal.List());
        Assert.Contains(afterDelete.Operations, o => o.Kind == ChangeKind.Deleted);

        for (int i = 0; i < 25; i++)
            recorder.Move(Path.Combine(_mods, $"m{i}.package"), Path.Combine(_mods, $"n{i}.package"));
        var persisted = Assert.Single(journal.List());
        Assert.True(persisted.Operations.Count >= 25 - 9, $"only {persisted.Operations.Count} ops persisted");

        // The interrupted set can still be undone.
        Assert.True(journal.Undo(persisted.Id).Success);
        Assert.True(File.Exists(victim));
    }

    [Fact]
    public void UndoWithErrorsDoesNotMarkTheSetAsUndone()
    {
        var journal = new ChangeJournal(Path.Combine(_root, "journal"));
        string file = Path.Combine(_mods, "a.package");
        File.WriteAllBytes(file, new byte[] { 1 });
        string id;
        using (var recorder = journal.Begin("move"))
        {
            id = recorder.Id;
            recorder.Move(file, Path.Combine(_mods, "b.package"));
        }
        File.WriteAllBytes(file, new byte[] { 2 }); // blocks the way back

        var first = journal.Undo(id);
        Assert.False(first.Success);
        Assert.False(journal.List().Single().IsUndone);

        File.Delete(file);
        Assert.True(journal.Undo(id).Success);
        Assert.True(journal.List().Single().IsUndone);
    }

    [Fact]
    public async Task ParallelTryUpdateLosesNothing()
    {
        var store = new AppSettingsStore(Path.Combine(_root, "settings.json"), autoDetect: () => null);
        const int count = 40;

        await Task.WhenAll(Enumerable.Range(0, count).Select(i =>
            Task.Run(() => Assert.True(store.TryUpdate(s => s.TrustedScripts.Add("script" + i))))));

        Assert.Equal(count, store.Load().TrustedScripts.Distinct().Count());
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void JsonFileWriteLeavesNoTempFiles()
    {
        string path = Path.Combine(_root, "x.json");
        JsonFile.WriteAtomic(path, new[] { 1, 2 });
        JsonFile.WriteAtomic(path, new[] { 3 });
        Assert.Equal(new[] { 3 }, JsonFile.TryRead<int[]>(path));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public void PortableBackupWithNullFieldsIsHandledAndNothingIsHalfApplied()
    {
        string file = Path.Combine(_root, "b.json");
        File.WriteAllText(file, "{ \"Settings\": null }");
        Assert.Null(PortableBackupService.TryLoadFromFile(file));

        File.WriteAllText(file, "{ \"FormatVersion\": 99 }");
        Assert.Null(PortableBackupService.TryLoadFromFile(file));

        File.WriteAllText(file, "{ \"Settings\": { \"TrustedScripts\": null, \"Theme\": \"Light\" }, \"Notes\": null, \"Profiles\": [ null ] }");
        var loaded = PortableBackupService.TryLoadFromFile(file);
        Assert.NotNull(loaded);
        Assert.Empty(loaded!.Settings.TrustedScripts);
        Assert.Empty(loaded.Notes);
        Assert.Empty(loaded.Profiles);

        var settings = new AppSettingsStore(Path.Combine(_root, "s.json"), autoDetect: () => null);
        settings.TryUpdate(s => s.Theme = "Dark");
        var invalid = new PortableBackup { Settings = null! };
        Assert.Throws<InvalidDataException>(() => PortableBackupService.Apply(invalid, settings,
            new ModNotesStore(Path.Combine(_root, "n.json")), new ProfileStore(Path.Combine(_root, "p"))));
        Assert.Equal("Dark", settings.Load().Theme);
    }

    [Fact]
    public void ScannerSkipsJunctionsInsideModFolders()
    {
        string real = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(real);
        File.WriteAllBytes(Path.Combine(real, "linked.package"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(_mods, "own.package"), new byte[] { 1 });
        string link = Path.Combine(_mods, "Link");
        try { Directory.CreateSymbolicLink(link, real); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // no privilege to create links

        var mods = ModScanner.Scan(_mods);
        Assert.Equal("own.package", Assert.Single(mods).Files[0].AbsolutePath.Split(Path.DirectorySeparatorChar)[^1]);
    }
}
