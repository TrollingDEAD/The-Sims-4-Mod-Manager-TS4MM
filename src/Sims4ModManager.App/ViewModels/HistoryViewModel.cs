using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sims4ModManager.App.Services;
using Sims4ModManager.Core.Backup;
using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.App.ViewModels;

/// <summary>The "History" tab: every recorded change set with undo, and "what changed since …" from snapshots.</summary>
public partial class HistoryViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly IDialogService _dialogs;
    private int _changesVersion;

    public HistoryViewModel(MainViewModel main, IDialogService dialogs)
    {
        _main = main;
        _dialogs = dialogs;
    }

    public ObservableCollection<ChangeSetViewModel> Entries { get; } = new();

    [ObservableProperty]
    private ChangeSetViewModel? selectedEntry;

    public string BackupFolder => _main.Journal.RootDirectory;

    [RelayCommand]
    public void Refresh() => Refresh(selectNewest: false);

    /// <summary>Reloads the journal; after a new action the newest entry is selected so "Undo" targets it.</summary>
    public void Refresh(bool selectNewest)
    {
        string? selectedId = SelectedEntry?.Model.Id;
        Entries.Clear();
        foreach (var set in _main.Journal.List())
            Entries.Add(new ChangeSetViewModel(set));
        SelectedEntry = selectNewest
            ? Entries.FirstOrDefault()
            : Entries.FirstOrDefault(e => e.Model.Id == selectedId) ?? Entries.FirstOrDefault();
    }

    [RelayCommand]
    private Task UndoSelectedAsync() => UndoAsync(SelectedEntry);

    /// <summary>Ctrl+Z: undo the most recent change that has not been undone yet.</summary>
    [RelayCommand]
    private Task UndoLatestAsync()
    {
        Refresh();
        return UndoAsync(Entries.FirstOrDefault(e => !e.Model.IsUndone));
    }

    private async Task UndoAsync(ChangeSetViewModel? entry)
    {
        if (entry is null)
        {
            _main.StatusMessage = L.T("There is nothing to undo.");
            return;
        }
        if (entry.Model.IsUndone)
        {
            await _dialogs.ShowAsync(L.T("Undo"), L.T("This entry has already been undone."));
            return;
        }

        if (!await _dialogs.ConfirmAsync(L.T("Undo"),
                L.F("Undo “{0}” from {1}?", entry.Description, entry.DateLabel) + Environment.NewLine + Environment.NewLine +
                L.F("{0} will be reset. Files that have been changed again since then are not overwritten.", entry.OperationsLabel),
                L.T("Undo")))
            return;

        var result = _main.Journal.Undo(entry.Model.Id);
        _main.RescanMods();
        Refresh(selectNewest: false);
        _main.StatusMessage = result.Success
            ? L.F("“{0}” undone ({1} file(s)).", entry.Description, result.Restored)
            : L.F("Partially undone ({0} file(s)); {1} problem(s): {2}", result.Restored, result.Errors.Count, string.Join("; ", result.Errors.Take(2)));
    }

    [RelayCommand]
    private void OpenFolder()
    {
        string folder = SelectedEntry is null ? BackupFolder : _main.Journal.GetDirectory(SelectedEntry.Model);
        if (Directory.Exists(folder))
            Process.Start("explorer.exe", $"\"{folder}\"");
    }

    // --- "What has changed?" ---------------------------------------------------------------------

    public ObservableCollection<SnapshotOptionViewModel> Snapshots { get; } = new();
    public ObservableCollection<SnapshotChangeViewModel> Changes { get; } = new();

    [ObservableProperty] private SnapshotOptionViewModel? selectedSnapshot;
    [ObservableProperty] private string changesSummary = L.T("No comparison state yet – one is recorded daily and before every game start.");
    [ObservableProperty] private bool isComparing;

    partial void OnSelectedSnapshotChanged(SnapshotOptionViewModel? value) => ShowChanges();

    /// <summary>Loads the snapshot list (in the background; they can be large).</summary>
    public async Task RefreshChangesAsync()
    {
        int version = ++_changesVersion;
        string? modsPath = _main.ModsPath;
        if (modsPath is null)
            return;
        IsComparing = true;
        try
        {
            var list = await Task.Run(() => _main.Snapshots.List(modsPath));
            if (version != _changesVersion)
                return;
            string? keep = SelectedSnapshot?.Model.Id;
            Snapshots.Clear();
            foreach (var snapshot in list)
                Snapshots.Add(new SnapshotOptionViewModel(snapshot));
            // Default: the last game start, else the oldest daily state (usually "yesterday").
            SelectedSnapshot = Snapshots.FirstOrDefault(s => s.Model.Id == keep)
                               ?? Snapshots.FirstOrDefault(s => s.Model.Reason == ModSnapshotStore.ReasonPlay)
                               ?? Snapshots.Skip(1).FirstOrDefault() ?? Snapshots.FirstOrDefault();
            if (SelectedSnapshot is null)
                ShowChanges();
        }
        finally
        {
            if (version == _changesVersion)
                IsComparing = false;
        }
    }

    private void ShowChanges()
    {
        Changes.Clear();
        if (SelectedSnapshot is null || _main.ModsPath is null)
        {
            ChangesSummary = L.T("No comparison state yet – one is recorded daily and before every game start.");
            return;
        }

        var now = ModSnapshot.Capture(_main.ModsPath, _main.CurrentMods, string.Empty);
        var diff = ModSnapshotStore.Compare(SelectedSnapshot.Model, now);
        void Add(string kind, string symbol, IEnumerable<string> paths)
        {
            foreach (string path in paths)
                Changes.Add(new SnapshotChangeViewModel(kind, symbol, path));
        }
        Add(L.T("New"), "Add24", diff.Added.Select(f => f.Path));
        Add(L.T("Removed"), "Delete24", diff.Removed.Select(f => f.Path));
        Add(L.T("Modified"), "Edit24", diff.Changed.Select(f => f.Path));
        Add(L.T("Enabled"), "CheckmarkCircle24", diff.Enabled.Select(f => f.Path));
        Add(L.T("Disabled"), "DismissCircle24", diff.Disabled.Select(f => f.Path));
        Add(L.T("Moved"), "ArrowMove24", diff.Moved.Select(m => $"{m.From} → {m.To}"));

        ChangesSummary = diff.Total == 0
            ? L.F("Nothing has changed since {0}.", SelectedSnapshot.ShortLabel)
            : L.F("Since {0}: {1} new, {2} removed, {3} modified, {4} enabled, {5} disabled, {6} moved.", SelectedSnapshot.ShortLabel,
                diff.Added.Count, diff.Removed.Count, diff.Changed.Count, diff.Enabled.Count, diff.Disabled.Count, diff.Moved.Count);
    }

    [RelayCommand]
    private Task RefreshChanges() => RefreshChangesAsync();
}

public sealed class SnapshotOptionViewModel
{
    public SnapshotOptionViewModel(ModSnapshot snapshot) => Model = snapshot;

    public ModSnapshot Model { get; }

    private string ReasonLabel => Model.Reason == ModSnapshotStore.ReasonPlay ? L.T("Game start") : L.T("Daily state");
    public string Label => $"{ReasonLabel} – {Model.CreatedUtc.ToLocalTime().ToString("g", L.Culture)} ({L.F("{0} files", Model.Files.Count)})";
    public string ShortLabel => L.F("{0} of {1}", ReasonLabel, Model.CreatedUtc.ToLocalTime().ToString("g", L.Culture));
}

public sealed record SnapshotChangeViewModel(string Kind, string Symbol, string Path);

public sealed class ChangeSetViewModel
{
    public ChangeSetViewModel(ChangeSet set)
    {
        Model = set;
        Operations = set.Operations.Select(op => new ChangeOperationViewModel(op)).ToList();
    }

    public ChangeSet Model { get; }
    public IReadOnlyList<ChangeOperationViewModel> Operations { get; }

    /// <summary>Descriptions are stored in the language used at the time; known German ones are translated.</summary>
    public string Description => L.T(Model.Description);
    public string DateLabel => Model.CreatedUtc.ToLocalTime().ToString("g", L.Culture);
    public bool IsUndone => Model.IsUndone;
    public bool IsIncomplete => !Model.IsUndone && !Model.Completed;
    public string StatusLabel => Model.IsUndone
        ? L.F("undone ({0})", Model.UndoneUtc!.Value.ToLocalTime().ToString("g", L.Culture))
        : Model.Completed ? string.Empty : L.T("incomplete (aborted)");

    public string OperationsLabel
    {
        get
        {
            var parts = Model.Operations.GroupBy(o => o.Kind).Select(g => g.Key switch
            {
                ChangeKind.Moved => L.F("{0} moved/renamed", g.Count()),
                ChangeKind.Modified => L.F("{0} modified", g.Count()),
                ChangeKind.Created => L.F("{0} new", g.Count()),
                ChangeKind.DirectoryCreated => L.F("{0} folders created", g.Count()),
                ChangeKind.DirectoryDeleted => L.F("{0} folders removed", g.Count()),
                _ => L.F("{0} removed", g.Count())
            });
            return L.F("{0} file(s): {1}", Model.Operations.Count, string.Join(", ", parts));
        }
    }
}

public sealed class ChangeOperationViewModel
{
    public ChangeOperationViewModel(ChangeOperation op)
    {
        bool disabledNow = op.Path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
        bool disabledBefore = op.OriginalPath?.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) == true;
        KindLabel = op.Kind switch
        {
            ChangeKind.Moved when disabledNow && !disabledBefore => L.T("Disabled"),
            ChangeKind.Moved when disabledBefore && !disabledNow => L.T("Enabled"),
            ChangeKind.Moved => L.T("Moved"),
            ChangeKind.Modified => L.T("Modified"),
            ChangeKind.Created => L.T("New"),
            ChangeKind.DirectoryCreated => L.T("Folder created"),
            ChangeKind.DirectoryDeleted => L.T("Folder removed"),
            _ => L.T("Removed")
        };
        FileName = Path.GetFileName(op.Path);
        Details = op.Kind == ChangeKind.Moved ? $"{op.OriginalPath} → {op.Path}" : op.Path;
    }

    public string KindLabel { get; }
    public string FileName { get; }
    public string Details { get; }
}
