using Sims4ModManager.Core.Persistence;
using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.Core.Backup;

public enum ChangeKind
{
    /// <summary>File moved or renamed (also enable/disable): undo moves it back.</summary>
    Moved,
    /// <summary>File content replaced; the original is kept as a backup copy.</summary>
    Modified,
    /// <summary>New file; undo removes it (into the change set's folder, never a hard delete).</summary>
    Created,
    /// <summary>File removed; it lives on in the change set's folder until undone.</summary>
    Deleted,
    /// <summary>Empty folder removed; undo recreates it.</summary>
    DirectoryDeleted,
    /// <summary>Folder created (e.g. by sorting); undo removes it again if it is empty.</summary>
    DirectoryCreated
}

/// <summary>One recorded file operation. <see cref="BackupFile"/> is relative to the change set folder.</summary>
public sealed record ChangeOperation(ChangeKind Kind, string Path, string? OriginalPath = null, string? BackupFile = null);

public sealed class ChangeSet
{
    public required string Id { get; init; }
    public required string Description { get; init; }
    public required DateTime CreatedUtc { get; init; }
    public List<ChangeOperation> Operations { get; init; } = new();
    public bool Completed { get; set; }
    public DateTime? UndoneUtc { get; set; }

    public bool IsUndone => UndoneUtc is not null;
}

public sealed record UndoResult(int Restored, IReadOnlyList<string> Errors)
{
    public bool Success => Errors.Count == 0;
}

/// <summary>
/// Backup system for every action that changes files in the Mods or Tray folder. Each action is a
/// change set: a folder under the journal root holding a manifest of the file operations plus
/// copies of everything that was overwritten or removed. Any change set can be undone later.
/// The manifest is written while the action runs, so even an interrupted action can be undone.
/// </summary>
public sealed class ChangeJournal
{
    public const int DefaultMaxChangeSets = 100;
    private const string ManifestName = "manifest.json";

    public ChangeJournal(string? rootDirectory = null)
    {
        RootDirectory = rootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Sims4ModManager", "backups", "journal");
    }

    public string RootDirectory { get; }

    /// <summary>Starts recording a new change set. Dispose the recorder when the action is done.</summary>
    public ChangeRecorder Begin(string description)
    {
        string id = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}_{Guid.NewGuid().ToString("N")[..6]}";
        var set = new ChangeSet { Id = id, Description = description, CreatedUtc = DateTime.UtcNow };
        return new ChangeRecorder(this, set, Path.Combine(RootDirectory, id));
    }

    /// <summary>All change sets, newest first.</summary>
    public IReadOnlyList<ChangeSet> List()
    {
        if (!Directory.Exists(RootDirectory))
            return Array.Empty<ChangeSet>();

        return Directory.GetDirectories(RootDirectory)
            .Select(dir => JsonFile.TryRead<ChangeSet>(Path.Combine(dir, ManifestName)))
            .OfType<ChangeSet>()
            .OrderByDescending(s => s.CreatedUtc)
            .ToList();
    }

    public string GetDirectory(ChangeSet set) => Path.Combine(RootDirectory, set.Id);

    /// <summary>
    /// Reverts a change set, newest operation first. Operations whose target has changed in the
    /// meantime (e.g. the file was moved again) are skipped and reported instead of overwriting data.
    /// </summary>
    public UndoResult Undo(string id)
    {
        string dir = Path.Combine(RootDirectory, id);
        var set = JsonFile.TryRead<ChangeSet>(Path.Combine(dir, ManifestName))
                  ?? throw new InvalidOperationException(L.F("Backup point {0} not found.", id));
        if (set.IsUndone)
            return new UndoResult(0, new[] { L.T("This restore point has already been undone.") });

        var errors = new List<string>();
        int restored = 0;
        int n = 0;

        foreach (var op in Enumerable.Reverse(set.Operations))
        {
            n++;
            try
            {
                string? error = UndoOperation(op, dir, n);
                if (error is null)
                    restored++;
                else
                    errors.Add(error);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{System.IO.Path.GetFileName(op.Path)}: {ex.Message}");
            }
        }

        // Only a fully successful undo marks the set as undone; otherwise the rest can be retried.
        if (errors.Count == 0)
        {
            set.UndoneUtc = DateTime.UtcNow;
            JsonFile.WriteAtomic(Path.Combine(dir, ManifestName), set);
        }
        return new UndoResult(restored, errors);
    }

    private static string? UndoOperation(ChangeOperation op, string setDir, int n)
    {
        switch (op.Kind)
        {
            case ChangeKind.Moved:
                if (!File.Exists(op.Path))
                    return L.F("{0}: file no longer exists at {1}.", Path.GetFileName(op.Path), op.Path);
                if (File.Exists(op.OriginalPath))
                    return L.F("{0}: there is already a file at the original location.", Path.GetFileName(op.OriginalPath));
                Directory.CreateDirectory(Path.GetDirectoryName(op.OriginalPath!)!);
                File.Move(op.Path, op.OriginalPath!);
                return null;

            case ChangeKind.Modified:
            {
                string backup = Path.Combine(setDir, op.BackupFile!);
                if (!File.Exists(backup))
                    return L.F("{0}: backup copy missing.", Path.GetFileName(op.Path));
                if (File.Exists(op.Path))
                    File.Copy(op.Path, Path.Combine(setDir, $"undo-{n}_{Path.GetFileName(op.Path)}"), overwrite: true);
                Directory.CreateDirectory(Path.GetDirectoryName(op.Path)!);
                File.Copy(backup, op.Path, overwrite: true);
                return null;
            }

            case ChangeKind.Created:
                if (File.Exists(op.Path))
                    File.Move(op.Path, Path.Combine(setDir, $"undo-{n}_{Path.GetFileName(op.Path)}"), overwrite: true);
                return null;

            case ChangeKind.DirectoryDeleted:
                Directory.CreateDirectory(op.Path);
                return null;

            case ChangeKind.DirectoryCreated:
                if (Directory.Exists(op.Path) && !Directory.EnumerateFileSystemEntries(op.Path).Any())
                    Directory.Delete(op.Path);
                return null;

            case ChangeKind.Deleted:
            {
                string backup = Path.Combine(setDir, op.BackupFile!);
                if (!File.Exists(backup))
                    return L.F("{0}: backup copy missing.", Path.GetFileName(op.OriginalPath));
                if (File.Exists(op.OriginalPath))
                    return L.F("{0}: there is already a file at the original location.", Path.GetFileName(op.OriginalPath));
                Directory.CreateDirectory(Path.GetDirectoryName(op.OriginalPath!)!);
                File.Move(backup, op.OriginalPath!);
                return null;
            }

            default:
                return null;
        }
    }

    /// <summary>Deletes the oldest change sets beyond <paramref name="keep"/>.</summary>
    public int Prune(int keep = DefaultMaxChangeSets)
    {
        int removed = 0;
        foreach (var set in List().Skip(keep))
        {
            try
            {
                Directory.Delete(GetDirectory(set), recursive: true);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked backup file - try again next time.
            }
        }
        return removed;
    }

    internal static void Save(string dir, ChangeSet set)
    {
        Directory.CreateDirectory(dir);
        JsonFile.WriteAtomic(Path.Combine(dir, ManifestName), set);
    }
}

/// <summary>
/// Performs file operations and records them in a change set. Every mod-changing code path goes
/// through this class, so nothing is overwritten or removed without a way back.
/// </summary>
public sealed class ChangeRecorder : IDisposable
{
    // Moves are batched (bulk actions like disabling 2000 mods shouldn't flush the manifest per file), but small
    // enough that a crash loses at most a handful of moves; Delete/Replace/Copy/Create are saved immediately.
    private const int SaveEvery = 10;

    private readonly ChangeJournal _journal;
    private readonly ChangeSet _set;
    private readonly string _dir;
    private int _unsaved;
    private bool _disposed;

    internal ChangeRecorder(ChangeJournal journal, ChangeSet set, string dir)
    {
        _journal = journal;
        _set = set;
        _dir = dir;
    }

    public string Id => _set.Id;
    public string Directory => _dir;
    public int OperationCount => _set.Operations.Count;

    /// <summary>Moves/renames a file (creating the target folder if needed).</summary>
    public void Move(string from, string to)
    {
        CreateDirectory(Path.GetDirectoryName(to)!);
        long length = new FileInfo(from).Length;
        File.Move(from, to);
        AfterFileOperation?.Invoke(from, to);
        // Verify-after-write: a move that did not really happen is never journaled (and a damaged target is moved back).
        string? error = FileOperationVerifier.CheckMoved(from, to, length);
        if (error is not null)
        {
            TryRestoreMove(to, from);
            throw new FileVerificationException(error);
        }
        Record(new ChangeOperation(ChangeKind.Moved, to, OriginalPath: from));
    }

    /// <summary>
    /// Test seam: runs right after a file operation touched the disk and before it is verified.
    /// Arguments are (source, target) for moves and (temp, target) for writes.
    /// </summary>
    internal Action<string, string>? AfterFileOperation { get; set; }

    /// <summary>
    /// Replaces a file's content: the original is backed up, then <paramref name="writeTo"/> writes the new content to a temp path that atomically replaces the file.
    /// The written content is verified (a .package is re-opened and its index re-read) before and after it replaces the original; on failure the original stays/is restored.
    /// </summary>
    public void Replace(string path, Action<string> writeTo) => ReplaceCore(path, writeTo, null);

    private void ReplaceCore(string path, Action<string> writeTo, long? expectedLength)
    {
        string backupName = BackupCopy(path);
        string temp = path + ".s4mm-tmp";
        bool parse = expectedLength is null && FileOperationVerifier.IsPackage(path);
        try
        {
            writeTo(temp);
            AfterFileOperation?.Invoke(temp, path);
            FileOperationVerifier.ThrowIfFailed(FileOperationVerifier.CheckWritten(temp, expectedLength, parse, Path.GetFileName(path)));
            long length = new FileInfo(temp).Length;
            File.Move(temp, path, overwrite: true);
            string? error = FileOperationVerifier.CheckWritten(path, length);
            if (error is not null)
            {
                try { File.Copy(Path.Combine(_dir, backupName), path, overwrite: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the backup copy stays in the change set */ }
                throw new FileVerificationException(error);
            }
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
        Record(new ChangeOperation(ChangeKind.Modified, path, BackupFile: backupName), immediate: true);
    }

    /// <summary>Copies <paramref name="source"/> to <paramref name="target"/>; an existing target is backed up first.</summary>
    public void CopyIn(string source, string target)
    {
        CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target))
        {
            ReplaceCore(target, temp => File.Copy(source, temp, overwrite: true), new FileInfo(source).Length);
            return;
        }

        string temp = target + ".s4mm-tmp";
        try
        {
            File.Copy(source, temp, overwrite: true);
            long length = new FileInfo(source).Length;
            AfterFileOperation?.Invoke(temp, target);
            FileOperationVerifier.ThrowIfFailed(FileOperationVerifier.CheckWritten(temp, length, false, Path.GetFileName(target)));
            File.Move(temp, target);
            VerifyOrRemove(FileOperationVerifier.CheckWritten(target, length), target);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
        Record(new ChangeOperation(ChangeKind.Created, target), immediate: true);
    }

    /// <summary>Creates a new file: <paramref name="writeTo"/> writes it to a temp path that is then moved into place. Undo removes it.</summary>
    public void Create(string target, Action<string> writeTo)
    {
        if (File.Exists(target))
            throw new IOException(L.F("{0} already exists.", Path.GetFileName(target)));
        CreateDirectory(Path.GetDirectoryName(target)!);
        string temp = target + ".s4mm-tmp";
        try
        {
            writeTo(temp);
            AfterFileOperation?.Invoke(temp, target);
            FileOperationVerifier.ThrowIfFailed(FileOperationVerifier.CheckWritten(temp, null, FileOperationVerifier.IsPackage(target), Path.GetFileName(target)));
            long length = new FileInfo(temp).Length;
            File.Move(temp, target);
            VerifyOrRemove(FileOperationVerifier.CheckWritten(target, length), target);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
        Record(new ChangeOperation(ChangeKind.Created, target), immediate: true);
    }

    /// <summary>Creates a folder (and missing parents), recording each new one so undo can remove them again.</summary>
    public void CreateDirectory(string path)
    {
        var missing = new Stack<string>();
        for (string? dir = Path.GetFullPath(path); dir is not null && !System.IO.Directory.Exists(dir); dir = Path.GetDirectoryName(dir))
            missing.Push(dir);
        foreach (string dir in missing)
        {
            System.IO.Directory.CreateDirectory(dir);
            Record(new ChangeOperation(ChangeKind.DirectoryCreated, dir));
        }
    }

    /// <summary>Removes an empty folder (does nothing if it is not empty anymore).</summary>
    public void DeleteEmptyDirectory(string path)
    {
        if (!System.IO.Directory.Exists(path) || System.IO.Directory.EnumerateFileSystemEntries(path).Any())
            return;
        System.IO.Directory.Delete(path);
        Record(new ChangeOperation(ChangeKind.DirectoryDeleted, path));
    }

    /// <summary>Removes a file by moving it into the change set folder.</summary>
    public void Delete(string path)
    {
        string name = NextBackupName(path);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, name))!);
        string backup = Path.Combine(_dir, name);
        long length = new FileInfo(path).Length;
        File.Move(path, backup);
        AfterFileOperation?.Invoke(path, backup);
        string? error = FileOperationVerifier.CheckRemoved(path) ?? FileOperationVerifier.CheckWritten(backup, length);
        if (error is not null)
        {
            TryRestoreMove(backup, path);
            throw new FileVerificationException(error);
        }
        Record(new ChangeOperation(ChangeKind.Deleted, path, OriginalPath: path, BackupFile: name), immediate: true);
    }

    /// <summary>
    /// Reverts the file moves recorded after the first <paramref name="operationCount"/> operations
    /// (best effort, newest first) and drops them from the change set. Used when a multi-file move
    /// fails half way, so a mod is never left split across two folders. Folders created meanwhile stay recorded.
    /// </summary>
    public void RollbackMoves(int operationCount)
    {
        bool changed = false;
        for (int i = _set.Operations.Count - 1; i >= operationCount && i >= 0; i--)
        {
            var op = _set.Operations[i];
            if (op.Kind != ChangeKind.Moved || op.OriginalPath is null)
                continue;
            try
            {
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(op.OriginalPath)!);
                File.Move(op.Path, op.OriginalPath);
                _set.Operations.RemoveAt(i);
                changed = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Stays recorded, so undo can still move it back later.
            }
        }
        if (changed)
        {
            ChangeJournal.Save(_dir, _set);
            _unsaved = 0;
        }
    }

    /// <summary>Best effort: moves a file that a failed verification left at <paramref name="current"/> back to <paramref name="original"/>.</summary>
    private static void TryRestoreMove(string current, string original)
    {
        try
        {
            if (File.Exists(current) && !File.Exists(original))
                File.Move(current, original);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing more we can do; the file stays where it is and the error is reported.
        }
    }

    /// <summary>A newly created file that fails verification is removed again (and never journaled).</summary>
    private static void VerifyOrRemove(string? error, string target)
    {
        if (error is null)
            return;
        try { if (File.Exists(target)) File.Delete(target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* reported below */ }
        throw new FileVerificationException(error);
    }

    private string BackupCopy(string path)
    {
        string name = NextBackupName(path);
        string backup = Path.Combine(_dir, name);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.Copy(path, backup);
        FileOperationVerifier.ThrowIfFailed(FileOperationVerifier.CheckWritten(backup, new FileInfo(path).Length));
        return name;
    }

    private string NextBackupName(string path) =>
        Path.Combine("files", $"{_set.Operations.Count + 1:D5}", Path.GetFileName(path)); // original name kept: a backup folder can be re-installed like a download

    private void Record(ChangeOperation op, bool immediate = false)
    {
        _set.Operations.Add(op);
        if (immediate || _set.Operations.Count == 1 || ++_unsaved >= SaveEvery)
        {
            ChangeJournal.Save(_dir, _set);
            _unsaved = 0;
        }
    }

    /// <summary>Finalizes the change set. A set without operations leaves no trace.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_set.Operations.Count == 0)
        {
            if (System.IO.Directory.Exists(_dir))
                System.IO.Directory.Delete(_dir, recursive: true);
            return;
        }

        _set.Completed = true;
        ChangeJournal.Save(_dir, _set);
        _journal.Prune();
    }
}
