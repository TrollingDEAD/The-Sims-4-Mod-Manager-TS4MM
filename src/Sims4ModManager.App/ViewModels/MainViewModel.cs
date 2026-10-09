using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sims4ModManager.App.Services;
using Sims4ModManager.Core;
using Sims4ModManager.Core.Backup;
using Sims4ModManager.Core.Catalog;
using Sims4ModManager.Core.Conflicts;
using Sims4ModManager.Core.Export;
using Sims4ModManager.Core.LoadOrder;
using Sims4ModManager.Core.Localization;
using Sims4ModManager.Core.Models;
using Sims4ModManager.Core.Updates;

namespace Sims4ModManager.App.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly AppSettingsStore _settingsStore = new();
    private readonly ProfileStore _profileStore = new();
    private readonly ModNotesStore _notes = new();
    private readonly ConflictDecisionStore _conflictDecisions = new();
    private readonly ModSnapshotStore _snapshots = new();

    /// <summary>Per-mod notes/tags/reason/group store, for the "why is this here" export.</summary>
    public ModNotesStore Notes => _notes;

    private IReadOnlyList<ModEntry> _currentMods = Array.Empty<ModEntry>();

    /// <summary>Effective file load order (absolute path -> 0-based rank), enabled .package/.ts4script files only.</summary>
    private IReadOnlyDictionary<string, int> _loadOrderRanks = new Dictionary<string, int>();

    public ObservableCollection<ModEntryViewModel> Mods { get; } = new();
    public ObservableCollection<ConflictGroupViewModel> ConflictGroups { get; } = new();
    public ObservableCollection<string> ScanWarnings { get; } = new();
    public ObservableCollection<string> ProfileNames { get; } = new();

    /// <summary>Recently used and auto-detected Mods folders offered in the folder drop-down.</summary>
    public ObservableCollection<string> KnownModsPaths { get; } = new();

    private bool _suppressSelectionHandlers;

    [ObservableProperty]
    private string? modsPath;

    /// <summary>Drop-down selection; picking an entry switches to that folder.</summary>
    [ObservableProperty]
    private string? selectedKnownModsPath;

    [ObservableProperty]
    private string statusMessage = string.Empty;

    [ObservableProperty]
    private string? selectedProfileName;

    [ObservableProperty]
    private string newProfileName = string.Empty;

    [ObservableProperty]
    private string conflictSummary = L.F("Conflicts: {0}", 0);

    [ObservableProperty]
    private ConflictGroupViewModel? selectedConflictGroup;

    [ObservableProperty]
    private bool hasConflicts;

    // --- Navigation ------------------------------------------------------------------------------

    public const int TabOverview = 0, TabMods = 1, TabCatalog = 2, TabLibrary = 3, TabDiagnose = 4, TabSaves = 5, TabStorage = 6, TabHistory = 7, TabGame = 8, TabUpdates = 9;

    [ObservableProperty]
    private int selectedTabIndex;

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (value == TabHistory)
            _ = History.RefreshChangesAsync();
    }

    /// <summary>Selects a mod in the "Mods" tab (from the catalog, the storage view or the search).</summary>
    public void ShowMod(ModEntry mod)
    {
        var vm = Mods.FirstOrDefault(m => m.Model == mod) ?? Mods.FirstOrDefault(m => m.Id == mod.Id);
        if (vm is null)
            return;
        if (!ModsView.Cast<ModEntryViewModel>().Contains(vm))
        {
            ModSearchText = string.Empty;
            ModFilter = FilterAll;
        }
        SelectedTabIndex = TabMods;
        SelectedMod = vm;
        ModScrollRequested?.Invoke(vm);
    }

    /// <summary>Asks the view to scroll the mod list to an entry.</summary>
    public event Action<ModEntryViewModel>? ModScrollRequested;

    /// <summary>
    /// Asks the view to commit any in-progress DataGrid cell edit right away. Raised before a mod
    /// toggle touches the Mods collection: the checkbox click that triggered the toggle leaves the
    /// grid's underlying CollectionView with an open edit transaction, and rebuilding/refreshing
    /// that collection while the transaction is still open throws ("'Refresh' is not allowed during an
    /// AddNew or EditItem transaction") - reliably reproducible by toggling a
    /// second mod before the first one's rescan has applied.
    /// </summary>
    public event Action? ModEditCommitNeeded;

    // --- Mod list filtering -------------------------------------------------------------------

    public static readonly string FilterAll = L.T("All");
    public static readonly string FilterEnabled = L.T("Active");
    public static readonly string FilterDisabled = L.T("Disabled");
    public static readonly string FilterPartial = L.T("Partially enabled");
    public static readonly string FilterConflicts = L.T("With conflicts");
    public static readonly string FilterUsedInLibrary = L.T("Used in library");
    public static readonly string FilterWithNotes = L.T("With notes");
    public static readonly string FilterReplacesGame = L.T("Replaces game content");
    public static readonly string FilterFavorites = L.T("Favorites");

    public IReadOnlyList<string> ModFilters { get; } = new[]
    {
        FilterAll, FilterEnabled, FilterDisabled, FilterPartial, FilterConflicts, FilterUsedInLibrary, FilterWithNotes, FilterReplacesGame, FilterFavorites
    };

    /// <summary>Filtered view of <see cref="Mods"/> shown in the grid.</summary>
    public ICollectionView ModsView { get; }

    [ObservableProperty]
    private string modSearchText = string.Empty;

    [ObservableProperty]
    private string modFilter = FilterAll;

    /// <summary>"123 of 2266 mods" - shown next to the filter.</summary>
    [ObservableProperty]
    private string modCountLabel = string.Empty;

    partial void OnModSearchTextChanged(string value) => RefreshModsView();
    partial void OnModFilterChanged(string value) => RefreshModsView();

    private void RefreshModsView()
    {
        ModsView.Refresh();
        int visible = ModsView.Cast<object>().Count();
        ModCountLabel = visible == Mods.Count ? L.F("{0} mods", Mods.Count) : L.F("{0} of {1} mods", visible, Mods.Count);
    }

    private bool MatchesModFilter(ModEntryViewModel mod)
    {
        bool statusOk = true;
        if (ModFilter == FilterEnabled) statusOk = mod.Model.IsEnabled;
        else if (ModFilter == FilterDisabled) statusOk = !mod.Model.IsEnabled && !mod.IsPartiallyEnabled;
        else if (ModFilter == FilterPartial) statusOk = mod.IsPartiallyEnabled;
        else if (ModFilter == FilterConflicts) statusOk = mod.HasConflict;
        else if (ModFilter == FilterUsedInLibrary) statusOk = mod.TrayUsage > 0;
        else if (ModFilter == FilterWithNotes) statusOk = mod.HasNote;
        else if (ModFilter == FilterReplacesGame) statusOk = mod.ReplacesGame;
        else if (ModFilter == FilterFavorites) statusOk = mod.IsFavorite;
        if (!statusOk)
            return false;

        string search = ModSearchText.Trim();
        return search.Length == 0
               || mod.DisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase)
               || mod.CreatorLabel.Contains(search, StringComparison.CurrentCultureIgnoreCase)
               || mod.CategoryLabel.Contains(search, StringComparison.CurrentCultureIgnoreCase)
               || mod.Tags.Any(t => t.Contains(search, StringComparison.CurrentCultureIgnoreCase))
               || (mod.NoteTooltip?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false);
    }

    [RelayCommand]
    private void ToggleFavorite(ModEntryViewModel? mod)
    {
        if (mod is null)
            return;
        mod.IsFavorite = _notes.ToggleFavorite(mod.Id);
        if (ModFilter == FilterFavorites)
            RefreshModsView();
    }

    // --- Bulk tagging: apply/remove a tag across the grid's current multi-selection, instead of -----
    // opening each mod's details panel one at a time. Fed from the DataGrid's SelectionChanged event ---
    // in the code-behind (WPF's DataGrid has no two-way SelectedItems binding). --------------------------

    public ObservableCollection<ModEntryViewModel> SelectedMods { get; } = new();

    /// <summary>Shows the bulk-tag bar once more than one row is selected.</summary>
    public bool HasMultiSelection => SelectedMods.Count > 1;

    public string BulkSelectionLabel => L.F("{0} mods selected:", SelectedMods.Count);

    [ObservableProperty]
    private string bulkTagText = string.Empty;

    /// <summary>Called by the view whenever the mod grid's selection changes.</summary>
    public void SetSelectedMods(IEnumerable<ModEntryViewModel> mods)
    {
        SelectedMods.Clear();
        foreach (var mod in mods)
            SelectedMods.Add(mod);
        OnPropertyChanged(nameof(HasMultiSelection));
        OnPropertyChanged(nameof(BulkSelectionLabel));
    }

    [RelayCommand]
    private void ApplyBulkTag()
    {
        string tag = BulkTagText.Trim();
        if (tag.Length == 0 || SelectedMods.Count == 0)
            return;

        foreach (var mod in SelectedMods.ToList())
        {
            var note = _notes.Get(mod.Id) ?? new ModNote();
            if (!note.Tags.Any(t => string.Equals(t, tag, StringComparison.CurrentCultureIgnoreCase)))
                note.Tags.Add(tag);
            _notes.Set(mod.Id, note);
            mod.SetNote(note);
        }
        RefreshSelectedModDetails();
        StatusMessage = L.F("Tag “{0}” added to {1} mod(s).", tag, SelectedMods.Count);
        if (ModFilter == FilterWithNotes)
            RefreshModsView();
    }

    [RelayCommand]
    private void RemoveBulkTag()
    {
        string tag = BulkTagText.Trim();
        if (tag.Length == 0 || SelectedMods.Count == 0)
            return;

        int removed = 0;
        foreach (var mod in SelectedMods.ToList())
        {
            var note = _notes.Get(mod.Id);
            if (note is null || note.Tags.RemoveAll(t => string.Equals(t, tag, StringComparison.CurrentCultureIgnoreCase)) == 0)
                continue;
            _notes.Set(mod.Id, note);
            mod.SetNote(note);
            removed++;
        }
        RefreshSelectedModDetails();
        StatusMessage = removed > 0
            ? L.F("Tag “{0}” removed from {1} mod(s).", tag, removed)
            : L.F("No selected mod had the tag “{0}”.", tag);
        if (ModFilter == FilterWithNotes)
            RefreshModsView();
    }

    [ObservableProperty]
    private string bulkGroupText = string.Empty;

    /// <summary>Puts every selected mod into the same "always enable together" group, replacing any group they had.</summary>
    [RelayCommand]
    private void SetBulkGroup()
    {
        string group = BulkGroupText.Trim();
        if (group.Length == 0 || SelectedMods.Count == 0)
            return;

        foreach (var mod in SelectedMods.ToList())
        {
            var note = _notes.Get(mod.Id) ?? new ModNote();
            note.Group = group;
            _notes.Set(mod.Id, note);
            mod.SetNote(note);
        }
        RefreshSelectedModDetails();
        StatusMessage = L.F("{0} mod(s) added to group “{1}”.", SelectedMods.Count, group);
    }

    /// <summary>Takes every selected mod out of its "always enable together" group, if any.</summary>
    [RelayCommand]
    private void ClearBulkGroup()
    {
        if (SelectedMods.Count == 0)
            return;

        int cleared = 0;
        foreach (var mod in SelectedMods.ToList())
        {
            var note = _notes.Get(mod.Id);
            if (note?.Group is null)
                continue;
            note.Group = null;
            _notes.Set(mod.Id, note);
            mod.SetNote(note);
            cleared++;
        }
        RefreshSelectedModDetails();
        StatusMessage = cleared > 0
            ? L.F("{0} mod(s) removed from their group.", cleared)
            : L.T("No selected mod was part of a group.");
    }

    /// <summary>Re-reads the open details panel's note fields after a bulk edit, in case it's part of the selection.</summary>
    private void RefreshSelectedModDetails()
    {
        if (SelectedMod is { } mod && SelectedMods.Contains(mod))
        {
            if (ModDetails?.IsDirty == true)
                ModDetails.SaveNotesCommand.Execute(null); // don't drop typed-but-unsaved notes
            ModDetails = new ModDetailsViewModel(this, _notes, mod);
        }
    }

    // --- Selected mod (details panel) ---------------------------------------------------------------

    [ObservableProperty]
    private ModEntryViewModel? selectedMod;

    [ObservableProperty]
    private ModDetailsViewModel? modDetails;

    /// <summary>0 = "Details", 1 = "Conflicts" on the right of the mod list.</summary>
    [ObservableProperty]
    private int modSideTabIndex;

    partial void OnSelectedModChanged(ModEntryViewModel? value)
    {
        if (ModDetails?.IsDirty == true)
            ModDetails.SaveNotesCommand.Execute(null); // never lose typed notes by clicking elsewhere
        ModDetails = value is null ? null : new ModDetailsViewModel(this, _notes, value);
    }

    // --- Theme & language --------------------------------------------------------------------------

    /// <summary>Dark (default) or light theme; persisted in the settings.</summary>
    [ObservableProperty]
    private bool isDarkTheme = true;

    private bool _loadingTheme;

    partial void OnIsDarkThemeChanged(bool value)
    {
        ThemeService.Apply(value, AccentColor);
        if (!_loadingTheme)
            _settingsStore.TryUpdate(s => s.Theme = value ? "Dark" : "Light");
    }

    [RelayCommand]
    private void ToggleTheme() => IsDarkTheme = !IsDarkTheme;

    /// <summary>Accent color override, "#RRGGBB"; null means "follow the Windows accent color" (the default).</summary>
    [ObservableProperty]
    private string? accentColor;

    [ObservableProperty]
    private bool isAccentMenuOpen;

    [RelayCommand]
    private void ToggleAccentMenu() => IsAccentMenuOpen = !IsAccentMenuOpen;

    public IReadOnlyList<string> AccentPresets => ThemeService.AccentPresets;

    partial void OnAccentColorChanged(string? value)
    {
        ThemeService.Apply(IsDarkTheme, value);
        if (!_loadingTheme)
            _settingsStore.TryUpdate(s => s.AccentColor = value);
    }

    [RelayCommand]
    private void SetAccentColor(string? hex)
    {
        AccentColor = string.IsNullOrEmpty(hex) ? null : hex;
        IsAccentMenuOpen = false;
    }

    // --- Toast notifications: brief, dismissible pop-ups for background events (a silent update check --------
    // finding something, a scheduled backup running) that would otherwise only show up as status bar text
    // easily overwritten by the next status update before anyone reads it. -------------------------------------

    public ObservableCollection<ToastViewModel> Toasts { get; } = new();

    /// <summary>Last <see cref="ToastHistoryLimit"/> toasts, newest first, kept after they auto-dismiss.</summary>
    public ObservableCollection<ToastViewModel> ToastHistory { get; } = new();

    private const int ToastHistoryLimit = 30;

    [ObservableProperty]
    private bool isToastHistoryOpen;

    /// <summary>True once a toast has arrived that the history popup hasn't been opened to see yet.</summary>
    [ObservableProperty]
    private bool hasUnseenToasts;

    [RelayCommand]
    private void ToggleToastHistory()
    {
        IsToastHistoryOpen = !IsToastHistoryOpen;
        if (IsToastHistoryOpen)
            HasUnseenToasts = false;
    }

    public void ShowToast(string message, ToastKind kind = ToastKind.Info)
    {
        var toast = new ToastViewModel(message, kind);
        Toasts.Add(toast);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Toasts.Remove(toast);
        };
        timer.Start();

        ToastHistory.Insert(0, toast);
        while (ToastHistory.Count > ToastHistoryLimit)
            ToastHistory.RemoveAt(ToastHistory.Count - 1);
        if (!IsToastHistoryOpen)
            HasUnseenToasts = true;
    }

    [RelayCommand]
    private void DismissToast(ToastViewModel? toast)
    {
        if (toast is not null)
            Toasts.Remove(toast);
    }

    [RelayCommand]
    private Task ShowShortcutsAsync() => _dialogs.ShowAsync(L.T("Keyboard shortcuts"), L.T(
        "F5 – Rescan mods\n" +
        "Ctrl+Z – Undo the last action\n" +
        "Ctrl+F – Search mods (Mods tab)\n" +
        "Ctrl+K – Search everywhere (mods, library, saves)\n" +
        "Esc – clear the active search box\n" +
        "Enter – open the top result of the everywhere search"));

    // --- Portable settings backup (export/import for moving to a new PC) ---------------------------

    [ObservableProperty]
    private bool isBackupMenuOpen;

    [RelayCommand]
    private void ToggleBackupMenu() => IsBackupMenuOpen = !IsBackupMenuOpen;

    private const string BackupFileFilter = "Sims4ModManager backup (*.s4mmbackup.json)|*.s4mmbackup.json|All files (*.*)|*.*";

    [RelayCommand]
    private void ExportBackup()
    {
        IsBackupMenuOpen = false;
        string? path = _dialogs.PickSaveFile(L.T("Export backup"), L.T(BackupFileFilter),
            $"Sims4ModManager-Backup-{DateTime.Now:yyyy-MM-dd}.s4mmbackup.json");
        if (path is null)
            return;
        try
        {
            var backup = PortableBackupService.Capture(_settingsStore, _notes, _profileStore);
            PortableBackupService.SaveToFile(backup, path);
            StatusMessage = L.F("Backup saved: {0}", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = L.F("Backup could not be saved: {0}", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ImportBackupAsync()
    {
        IsBackupMenuOpen = false;
        string? path = _dialogs.PickFiles(L.T("Import backup"), L.T(BackupFileFilter)).FirstOrDefault();
        if (path is null)
            return;

        var backup = PortableBackupService.TryLoadFromFile(path);
        if (backup is null)
        {
            StatusMessage = L.T("This file isn't a valid Sims4ModManager backup.");
            return;
        }

        bool confirmed = await _dialogs.ConfirmAsync(
            L.T("Import backup"),
            L.F("Settings, {0} note(s)/favorite(s) and {1} profile(s) will be applied (existing profiles with the same name are replaced). The app will then restart.", backup.Notes.Count, backup.Profiles.Count),
            L.T("Import & restart"), L.T("Cancel"));
        if (!confirmed)
            return;

        try
        {
            PortableBackupService.Apply(backup, _settingsStore, _notes, _profileStore);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = L.F("Backup could not be saved: {0}", ex.Message);
            return;
        }

        try
        {
            if (Environment.ProcessPath is { } exe)
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            App.Log(ex);
            return; // restart failed: stay open instead of quitting the app
        }
        System.Windows.Application.Current.Shutdown();
    }

    /// <summary>Label of the language button: the language it switches to.</summary>
    public string OtherLanguageLabel => L.IsGerman ? "EN" : "DE";

    /// <summary>App version shown in the title bar (from the assembly version, e.g. "v1.0.1").</summary>
    public string AppVersion { get; } =
        "v" + (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0");

    [RelayCommand]
    private async Task ToggleLanguageAsync()
    {
        string target = L.IsGerman ? L.English : L.German;
        bool restart = await _dialogs.ConfirmAsync(
            L.IsGerman ? "Switch to English" : "Auf Deutsch umstellen",
            L.IsGerman
                ? "The app restarts in English. Your mods, profiles and settings stay as they are.\n\n(Die App startet auf Englisch neu.)"
                : "Die App startet auf Deutsch neu. Mods, Profile und Einstellungen bleiben unverändert.\n\n(The app restarts in German.)",
            L.IsGerman ? "Restart now" : "Jetzt neu starten",
            L.IsGerman ? "Cancel" : "Abbrechen");
        if (!restart)
            return;
        _settingsStore.TryUpdate(s => s.Language = target);
        if (Environment.ProcessPath is { } exe)
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        System.Windows.Application.Current.Shutdown();
    }

    private readonly IDialogService _dialogs;
    public IDialogService Dialogs => _dialogs;

    /// <summary>Backup journal: every action that changes files is recorded here and can be undone.</summary>
    public ChangeJournal Journal { get; } = new();

    public ModSnapshotStore Snapshots => _snapshots;
    public AppSettingsStore Settings => _settingsStore;

    /// <summary>The "History" tab.</summary>
    public HistoryViewModel History { get; }

    /// <summary>The "Overview" tab (health check).</summary>
    public HealthViewModel Health { get; }

    /// <summary>The "Diagnostics" tab (error logs, 50/50 test).</summary>
    public DiagnoseViewModel Diagnose { get; }

    /// <summary>The "Saves" tab.</summary>
    public SavesViewModel Saves { get; }

    /// <summary>The "Catalog" tab; also provides categories and creators to the other tabs.</summary>
    public CatalogViewModel Catalog { get; }

    /// <summary>The "Storage" tab.</summary>
    public StorageViewModel Storage { get; }

    /// <summary>Search box in the title bar.</summary>
    public SearchViewModel Search { get; }

    /// <summary>Tab "Game": game index, default replacements, recolors without mesh.</summary>
    public GameViewModel Game { get; }

    /// <summary>Tab "CurseForge" › "Updates": checks installed CurseForge mods for newer releases.</summary>
    public UpdatesViewModel Updates { get; }

    /// <summary>Tab "CurseForge" › "Browse": search/install from the Sims 4 catalog.</summary>
    public BrowseViewModel Browse { get; }

    /// <summary>App self-update (title bar): checks GitHub Releases, separate from the CurseForge mod updates above.</summary>
    public AppUpdateViewModel AppUpdate { get; }

    // --- Conflict resolution ----------------------------------------------------------------------

    private IReadOnlyList<ResolutionProposal> _allProposals = Array.Empty<ResolutionProposal>();

    /// <summary>Proposals for the selected conflict group.</summary>
    public ObservableCollection<ResolutionProposalViewModel> GroupProposals { get; } = new();

    [ObservableProperty]
    private int safeProposalCount;

    partial void OnSelectedConflictGroupChanged(ConflictGroupViewModel? value)
    {
        GroupProposals.Clear();
        if (value is null)
            return;
        foreach (var proposal in ConflictResolver.ForGroup(_allProposals, value.Model)
                     .OrderByDescending(p => p.IsRecommended))
            GroupProposals.Add(new ResolutionProposalViewModel(proposal, _loadOrderRanks));
    }

    [RelayCommand]
    private async Task ApplyProposalAsync(ResolutionProposalViewModel? vm)
    {
        if (vm is null)
            return;
        var proposal = vm.Model;

        string question = proposal.Action == ResolutionAction.DisableFile
            ? $"{vm.Explanation}{Environment.NewLine}{Environment.NewLine}" +
              L.F("“{0}” will be disabled (renamed, not deleted).", ConflictResolver.Label(proposal.Change))
            : $"{vm.Explanation}{Environment.NewLine}{Environment.NewLine}" +
              L.T("The package is rewritten for this. The original file is backed up first.");
        if (!await EnsureGameClosedAsync() || !await _dialogs.ConfirmAsync(vm.Title, question + Environment.NewLine + UndoHint, L.T("Apply")))
            return;

        ResolutionResult result;
        using (var recorder = Journal.Begin(L.F("Conflict solved: {0}", vm.ActionLabel)))
            result = ConflictResolver.Apply(proposal, recorder);
        if (result.Success)
            RecordApplied(proposal);

        AfterChange();
        StatusMessage = result.Success ? $"{L.T(result.Message)} {UndoHint}" : L.F("Error: {0}", L.T(result.Message));
    }

    /// <summary>Applies every safe proposal (disable duplicates, older versions, NonHQ variants, merged-set leftovers) in one undoable step.</summary>
    [RelayCommand]
    private async Task ApplySafeProposalsAsync()
    {
        var safe = _conflictDecisions.Filter(ConflictResolver.SafeProposals(_lastReport));
        if (safe.Count == 0)
        {
            await _dialogs.ShowAsync(L.T("Safe solutions"), L.T("There are no conflicts that can be solved automatically without risk."));
            return;
        }

        var byKind = safe.GroupBy(p => p.Kind).Select(g => $"• {ResolutionProposalViewModel.FormatKind(g.Key)}: {g.Count()}");
        string message = L.F("{0} file(s) will be disabled (renamed, not deleted) – each only if its content exists elsewhere completely or in a better version:", safe.Count) +
                         Environment.NewLine + string.Join(Environment.NewLine, byKind) + Environment.NewLine + Environment.NewLine +
                         L.T("Overrides between different mods are not touched – please check those one by one.") +
                         Environment.NewLine + L.T("Everything can be undone in one step from the history.");
        if (!await EnsureGameClosedAsync() || !await _dialogs.ConfirmAsync(L.T("Apply safe solutions"), message, L.T("Apply")))
            return;

        int ok = 0;
        var errors = new List<string>();
        using (var recorder = Journal.Begin(L.F("{0} conflicts solved automatically", safe.Count)))
        {
            foreach (var proposal in safe)
            {
                var result = ConflictResolver.Apply(proposal, recorder);
                if (result.Success) { ok++; RecordApplied(proposal); }
                else errors.Add(L.T(result.Message));
            }
        }

        AfterChange();
        StatusMessage = L.F("{0} file(s) disabled.", ok) +
                        (errors.Count > 0 ? " " + L.F("{0} error(s): {1}", errors.Count, string.Join("; ", errors.Take(2))) : "") + $" {UndoHint}";
    }

    /// <summary>Exports every conflict group, its affected resources and the resolver's recommended fix as a shareable document.</summary>
    [RelayCommand]
    private void ExportConflictReport()
    {
        if (_lastReport.Groups.Count == 0)
        {
            StatusMessage = L.T("No conflicts between enabled mods.");
            return;
        }

        string? path = _dialogs.PickSaveFile(L.T("Export conflict report"), L.T("Text file|*.txt|CSV table (Excel)|*.csv"),
            L.F("Sims4-conflict-report {0:yyyy-MM-dd}.txt", DateTime.Now));
        if (path is null)
            return;

        var format = path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? ModListFormat.Csv : ModListFormat.Text;
        try
        {
            ConflictReportExporter.Write(_lastReport, _allProposals, path, format);
            StatusMessage = L.F("Conflict report exported: {0}", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = L.F("Export failed: {0}", ex.Message);
        }
    }

    private ConflictReport _lastReport = ConflictReport.Empty;

    /// <summary>The "Library" tab; refreshed after every mod rescan.</summary>
    public TrayViewModel Tray { get; }

    /// <summary>Mods from the last scan (enabled and disabled), shared with the library tab.</summary>
    public IReadOnlyList<ModEntry> CurrentMods => _currentMods;

    public MainViewModel() : this(new WpfDialogService())
    {
    }

    public MainViewModel(IDialogService dialogs)
    {
        _dialogs = dialogs;
        History = new HistoryViewModel(this, dialogs);
        Health = new HealthViewModel(this, dialogs);
        Diagnose = new DiagnoseViewModel(this, dialogs);
        Saves = new SavesViewModel(this, dialogs);
        Catalog = new CatalogViewModel(this);
        Catalog.Updated += OnCatalogUpdated;
        Storage = new StorageViewModel(this);
        Search = new SearchViewModel(this);
        Game = new GameViewModel(this, dialogs);
        Updates = new UpdatesViewModel(this, dialogs);
        Browse = new BrowseViewModel(this, dialogs);
        AppUpdate = new AppUpdateViewModel(this);
        StartDownloadWatcher();
        Tray = new TrayViewModel(this, dialogs);
        Game.IndexReady += () => _ = Tray.ApplyGameChecksAsync();
        History.Refresh();
        ModsView = CollectionViewSource.GetDefaultView(Mods);
        ModsView.Filter = o => o is ModEntryViewModel mod && MatchesModFilter(mod);

        var resolution = _settingsStore.ResolveModsPath();
        var settings = _settingsStore.Load();

        _loadingTheme = true;
        AccentColor = settings.AccentColor;
        IsDarkTheme = !string.Equals(settings.Theme, "Light", StringComparison.OrdinalIgnoreCase);
        _loadingTheme = false;

        RefreshProfiles();
        _suppressSelectionHandlers = true;
        if (settings.LastProfileName is not null && ProfileNames.Contains(settings.LastProfileName, StringComparer.OrdinalIgnoreCase))
            SelectedProfileName = ProfileNames.First(n => string.Equals(n, settings.LastProfileName, StringComparison.OrdinalIgnoreCase));
        _suppressSelectionHandlers = false;

        ShowModsPath(resolution.Path);
        if (resolution.Path is not null)
        {
            var startupScan = RescanModsForStartupAsync(resolution.Notice is null ? null : L.T(resolution.Notice));
            _ = RunUpdateCheckAfterAsync(startupScan);
        }
        else if (resolution.Notice is not null)
        {
            StatusMessage = L.T(resolution.Notice);
        }

        _ = Game.RefreshAsync(); // loads (or builds) the game index in the background
        _ = AppUpdate.CheckAsync();
        _ = ShowWhatsNewIfNeededAsync(settings);
    }

    /// <summary>
    /// Waits for the startup mod scan before running the background CurseForge update check - starting
    /// it any earlier would see an empty mod list and burn its rate-limited check window for nothing.
    /// </summary>
    private async Task RunUpdateCheckAfterAsync(Task scanTask)
    {
        await scanTask;
        await Updates.CheckIfDueAsync();
    }

    /// <summary>
    /// Shows the current version's changelog section once, the first time it runs after an update.
    /// Silent on the very first install (nothing to compare against) and when the version has no
    /// changelog section (e.g. a locally built dev version).
    /// </summary>
    private async Task ShowWhatsNewIfNeededAsync(AppSettings settings)
    {
        // Runs from the constructor before MainWindow.Show() - yield first so the dialog gets a
        // proper owner and doesn't appear ahead of (and block) the main window becoming visible.
        await Task.Yield();

        string current = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        if (string.Equals(settings.LastSeenAppVersion, current, StringComparison.OrdinalIgnoreCase))
            return;

        _settingsStore.TryUpdate(s => s.LastSeenAppVersion = current);
        if (settings.LastSeenAppVersion is null)
            return; // first install: the setup assistant covers this instead

        string? section = ChangelogReader.SectionFor(current);
        if (section is null)
            return;
        await _dialogs.ShowAsync(L.F("New in version {0}", current), ChangelogReader.ToPlainText(section));
    }

    /// <summary>Marks the mods that replace game content (icon + filter in the mod list).</summary>
    public void ApplyGameReplacements(IReadOnlyList<Core.Game.GameReplacement> replacements)
    {
        var byMod = replacements.GroupBy(r => r.Mod).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var mod in Mods)
        {
            mod.GameReplacementTooltip = byMod.TryGetValue(mod.Model, out var list)
                ? L.T("Replaces game content: ") + string.Join("; ", list.Select(r => r.Summary).Distinct().Take(3))
                : null;
        }
        if (ModFilter == FilterReplacesGame)
            RefreshModsView();
    }

    /// <summary>First start: the window shows the setup assistant once it is loaded.</summary>
    public bool ShouldShowSetup => !_settingsStore.Load().SetupCompleted;

    private void OnCatalogUpdated()
    {
        foreach (var mod in Mods)
        {
            mod.CategoryLabel = Catalog.CategoryLabelOf(mod.Model);
            mod.CreatorLabel = Catalog.CreatorOf(mod.Model) ?? string.Empty;
        }
        if (SelectedMod is not null && ModDetails is not null && !ModDetails.IsDirty)
            ModDetails = new ModDetailsViewModel(this, _notes, SelectedMod);
        if (ModSearchText.Length > 0)
            RefreshModsView();
        _ = Storage.RefreshAsync();
        _ = Game.AnalyzeModsAsync(); // recolor check needs the catalog's mesh references
    }

    /// <summary>Sets the active folder and refreshes the drop-down (recent + detected folders) without triggering a switch.</summary>
    private void ShowModsPath(string? path)
    {
        ModsPath = path;

        var settings = _settingsStore.Load();
        var detected = ModsFolderLocator.FindGameDataFolders()
            .Where(f => f.ModsFolderExists)
            .Select(f => f.ModsPath);
        var known = (path is null ? Enumerable.Empty<string>() : new[] { path })
            .Concat(settings.RecentModsPaths)
            .Concat(detected)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _suppressSelectionHandlers = true;
        KnownModsPaths.Clear();
        foreach (var p in known)
            KnownModsPaths.Add(p);
        SelectedKnownModsPath = path;
        _suppressSelectionHandlers = false;
    }

    partial void OnSelectedKnownModsPathChanged(string? value)
    {
        if (_suppressSelectionHandlers || value is null
            || string.Equals(value, ModsPath, StringComparison.OrdinalIgnoreCase))
            return;

        SetModsPath(value);
    }

    partial void OnSelectedProfileNameChanged(string? value)
    {
        if (!_suppressSelectionHandlers)
            _settingsStore.TryUpdate(s => s.LastProfileName = value);
    }

    [RelayCommand]
    private void DetectModsFolder()
    {
        var folders = ModsFolderLocator.FindGameDataFolders();
        var best = folders.FirstOrDefault(f => f.ModsFolderExists);
        if (best is null)
        {
            var withoutMods = folders.FirstOrDefault();
            StatusMessage = withoutMods is null
                ? L.T("No Sims 4 data folder found. Please select the Mods folder manually.")
                : L.F("Sims 4 data folder found ({0}), but without a Mods folder yet. Start the game once or create the folder “Mods” there.", withoutMods.Path);
            return;
        }

        SetModsPath(best.ModsPath);
        int others = folders.Count(f => f.ModsFolderExists) - 1;
        StatusMessage = L.F("Mods folder detected: {0}", best.ModsPath) +
                        (others > 0 ? " " + L.F("({0} more installation(s) in the list)", others) : "") +
                        $" – {StatusMessage}";
    }

    public WindowPlacement? LoadWindowPlacement() => _settingsStore.Load().Window;

    public void SaveWindowPlacement(WindowPlacement placement) =>
        _settingsStore.TryUpdate(s => s.Window = placement);

    /// <summary>Shows in the mod list how many library items use each mod (from the library tab's CC analysis).</summary>
    public void ApplyTrayUsage(IReadOnlyDictionary<ModEntry, int> usage)
    {
        foreach (var mod in Mods)
            mod.TrayUsage = usage.GetValueOrDefault(mod.Model);
        if (ModFilter == FilterUsedInLibrary)
            RefreshModsView();
    }

    [RelayCommand]
    private void Rescan() => RescanMods();

    /// <summary>Rescans the Mods folder, then re-analyzes the library in the background (CC state may have changed).</summary>
    public void RescanMods()
    {
        RescanCore();
        _ = Catalog.RefreshAsync();
        _ = Tray.RefreshAsync();
        _ = Health.RefreshAsync();
        _ = Diagnose.RefreshAsync();
        _ = Saves.RefreshAsync();
        TakeDailySnapshot();
    }

    /// <summary>Once a day the state of the Mods folder is recorded for "What has changed?".</summary>
    private void TakeDailySnapshot()
    {
        string? path = ModsPath;
        var mods = _currentMods;
        if (path is null || mods.Count == 0)
            return;
        _ = Task.Run(() =>
        {
            try { _snapshots.EnsureDaily(path, mods); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
        });
    }

    /// <summary>Bumped by every scan; an async scan result is dropped if a newer scan started meanwhile.</summary>
    private int _scanVersion;

    private readonly Core.Health.ScanHistoryStore _scanHistoryStore = new();

    /// <summary>Scan samples of the earlier app runs plus this run's startup scan (once recorded); feeds the Overview's file budget and trend.</summary>
    public IReadOnlyList<Core.Health.ScanSample> ScanHistory { get; private set; } = Array.Empty<Core.Health.ScanSample>();

    /// <summary>The sample recorded by the previous app run, for "files added since last time".</summary>
    public Core.Health.ScanSample? PreviousRunSample { get; private set; }

    private void RecordStartupScan(IReadOnlyList<ModEntry> scanned, long scanMs)
    {
        try
        {
            PreviousRunSample = _scanHistoryStore.Record(new Core.Health.ScanSample
            {
                Utc = DateTime.UtcNow,
                FileCount = Core.Health.ModBudget.Count(scanned).Total,
                ScanMs = scanMs
            });
            ScanHistory = _scanHistoryStore.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex); // the history is a nicety - never let it break the scan
        }
    }

    private void RescanCore()
    {
        _scanVersion++;
        string? selectedId = SelectedMod?.Id;
        if (ModsPath is null || !Directory.Exists(ModsPath))
        {
            StatusMessage = L.T("Mods folder does not exist.");
            _currentMods = Array.Empty<ModEntry>();
            _loadOrderRanks = new Dictionary<string, int>();
            Mods.Clear();
            ShowConflicts(ConflictReport.Empty);
            return;
        }

        var scanned = ModScanner.Scan(ModsPath);
        var report = ConflictDetector.FindConflicts(scanned);
        _loadOrderRanks = ComputeLoadOrderRanks(ModsPath, scanned);
        ApplyScanResult(scanned, report, selectedId);
    }

    /// <summary>Ranks every enabled .package/.ts4script file in true scan order - see <see cref="LoadOrderCalculator"/>.</summary>
    private static IReadOnlyDictionary<string, int> ComputeLoadOrderRanks(string modsPath, IReadOnlyList<ModEntry> mods)
    {
        var tracked = mods.SelectMany(m => m.Files)
            .Where(f => f.IsEnabled && f.Kind is ModFileKind.Package or ModFileKind.Script)
            .Select(f => f.AbsolutePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return LoadOrderCalculator.Rank(modsPath, tracked.Contains);
    }

    /// <summary>
    /// Scans the Mods folder and detects conflicts on a background thread, then applies the result on
    /// the UI thread - used only for the very first scan at startup, so the splash screen's spinner
    /// keeps animating instead of freezing for the scan's duration (WPF stops compositing new frames
    /// for a window whose UI thread has stopped pumping messages; see SplashWindow.xaml). Every other
    /// caller uses the synchronous RescanMods()/RescanCore(), where blocking briefly during an explicit
    /// user action (clicking "Rescan", undoing a change, ...) is an acceptable, well-understood tradeoff
    /// that isn't worth the added complexity of threading through every call site.
    /// </summary>
    private async Task RescanModsForStartupAsync(string? notice)
    {
        string? path = ModsPath;
        if (path is null || !Directory.Exists(path))
        {
            RescanCore(); // trivial/instant in this branch - no need for the background-thread path
        }
        else
        {
            int version = ++_scanVersion;
            var stopwatch = Stopwatch.StartNew();
            var (scanned, report, ranks) = await Task.Run(() =>
            {
                var mods = ModScanner.Scan(path);
                return (mods, ConflictDetector.FindConflicts(mods), ComputeLoadOrderRanks(path, mods));
            });
            stopwatch.Stop();
            if (version != _scanVersion)
                return; // a newer scan has already been applied (or is running) - don't overwrite it
            _loadOrderRanks = ranks;
            RecordStartupScan(scanned, stopwatch.ElapsedMilliseconds);
            ApplyScanResult(scanned, report, selectedId: null);
        }

        if (notice is not null)
            StatusMessage = $"{notice} – {StatusMessage}";

        // Same follow-up as RescanMods(): re-analyze the library etc., since CC state may have changed.
        // Note: Game.RefreshAsync() (started independently, right after this call) may finish first and
        // fire IndexReady before this scan completes, running Tray's game-content check against a still-
        // empty mod list; it self-corrects here once RefreshAsync() below re-runs it.
        _ = Catalog.RefreshAsync();
        _ = Tray.RefreshAsync();
        _ = Health.RefreshAsync();
        _ = Diagnose.RefreshAsync();
        _ = Saves.RefreshAsync();
        TakeDailySnapshot();
    }

    /// <summary>
    /// Async counterpart to RescanMods() (keeps the current selection, unlike the startup variant):
    /// scans and detects conflicts on a background thread before rebuilding the Mods collection.
    /// Used by <see cref="OnModToggleRequested"/> so a single checkbox click doesn't run the full,
    /// synchronous scan+conflict-detection while the DataGridCheckBoxColumn that raised the click is
    /// still mid-toggle: rebuilding (Mods.Clear()/Add) the bound collection from inside that same
    /// input dispatch corrupted the grid's edit state, which is what made re-enabling a mod right
    /// after disabling it appear to silently do nothing, on top of the scan blocking the UI thread
    /// for large mod lists.
    /// </summary>
    private async Task RescanModsAsync()
    {
        string? selectedId = SelectedMod?.Id;
        string? path = ModsPath;
        if (path is null || !Directory.Exists(path))
        {
            RescanCore();
        }
        else
        {
            int version = ++_scanVersion;
            var (scanned, report, ranks) = await Task.Run(() =>
            {
                var mods = ModScanner.Scan(path);
                return (mods, ConflictDetector.FindConflicts(mods), ComputeLoadOrderRanks(path, mods));
            });
            if (version != _scanVersion)
                return; // a newer scan has already been applied (or is running) - don't overwrite it
            _loadOrderRanks = ranks;
            ApplyScanResult(scanned, report, selectedId);
        }

        _ = Catalog.RefreshAsync();
        _ = Tray.RefreshAsync();
        _ = Health.RefreshAsync();
        _ = Diagnose.RefreshAsync();
        _ = Saves.RefreshAsync();
        TakeDailySnapshot();
    }

    private void ApplyScanResult(IReadOnlyList<ModEntry> scanned, ConflictReport report, string? selectedId)
    {
        _currentMods = scanned;

        // Updates rows in place (matched by Id) instead of Mods.Clear() + re-adding everything: a
        // Clear() is a collection Reset, which makes the DataGrid throw away and regenerate every row
        // container - including the checkbox column's per-cell "current cell" state. Since a rescan
        // runs after every single toggle, that reset every row's interaction state on every click,
        // and the checkbox column then needed a spare "warm-up" click before the next one actually
        // registered - see ModEntryViewModel.UpdateModel. Only mods that were actually added, removed
        // or reordered touch the collection itself; everything else is just a property refresh.
        var existingById = Mods.ToDictionary(m => m.Id);
        var scannedIds = scanned.Select(m => m.Id).ToHashSet();
        for (int i = Mods.Count - 1; i >= 0; i--)
        {
            if (!scannedIds.Contains(Mods[i].Id))
                Mods.RemoveAt(i);
        }

        for (int i = 0; i < scanned.Count; i++)
        {
            var mod = scanned[i];
            ModEntryViewModel vm;
            if (existingById.TryGetValue(mod.Id, out var existing))
            {
                vm = existing;
                vm.UpdateModel(mod);
                int currentIndex = Mods.IndexOf(vm);
                if (currentIndex != i)
                    Mods.Move(currentIndex, i);
            }
            else
            {
                vm = new ModEntryViewModel(mod, OnModToggleRequested);
                Mods.Insert(i, vm);
            }

            vm.SetNote(_notes.Get(mod.Id));
            vm.IsBroken = mod.Files.Any(f => f.IsUnreadable);
            vm.HasUpdateAvailable = Updates.ModIdsWithUpdates.Contains(mod.Id);
            var tracked = mod.Files.Where(f => f.IsEnabled && _loadOrderRanks.ContainsKey(f.AbsolutePath)).Select(f => _loadOrderRanks[f.AbsolutePath]).ToList();
            vm.LoadOrderRank = tracked.Count > 0 ? tracked.Min() : null;
            if (Catalog.HasData)
            {
                vm.CategoryLabel = Catalog.CategoryLabelOf(mod);
                vm.CreatorLabel = Catalog.CreatorOf(mod) ?? string.Empty;
            }
        }

        ShowConflicts(report);
        RefreshModsView(); // after ShowConflicts: the "With conflicts" filter needs the conflict flags
        SelectedMod = selectedId is null ? null : Mods.FirstOrDefault(m => m.Id == selectedId);

        // Mod files placed next to the Mods folder instead of inside it are silently ignored by the game.
        var misplaced = ModsPath is null ? Array.Empty<string>()
            : ModsFolderLocator.TryGetGameDataFolder(ModsPath)?.MisplacedModFiles ?? Array.Empty<string>();
        foreach (var file in misplaced)
            ScanWarnings.Add(L.F("{0} is outside the Mods folder ({1}) and is not loaded by the game.", Path.GetFileName(file), Path.GetDirectoryName(file)));

        int enabledCount = _currentMods.Count(m => m.IsEnabled);
        StatusMessage = L.F("{0} mods found, {1} enabled, {2} conflict group(s) with {3} conflict(s).",
                            _currentMods.Count, enabledCount, _lastReport.Groups.Count, _lastReport.TotalItemCount) +
                        (report.UnreadableFiles.Count > 0 ? " " + L.F("{0} file(s) not readable.", report.UnreadableFiles.Count) : "") +
                        (misplaced.Count > 0 ? " " + L.F("{0} mod file(s) outside the Mods folder.", misplaced.Count) : "");
    }

    private ConflictReport _fullReport = ConflictReport.Empty;
    private IReadOnlyList<ConflictGroup> _dismissedGroups = Array.Empty<ConflictGroup>();

    /// <summary>Dismissed conflict groups and already-applied resolutions that are currently hidden; each can be restored.</summary>
    public ObservableCollection<DismissedConflictViewModel> DismissedConflicts { get; } = new();

    /// <summary>Shows the report minus dismissed groups (they are listed under "Dismissed" instead).</summary>
    private void ShowConflicts(ConflictReport fullReport)
    {
        _fullReport = fullReport;
        var (visible, dismissed) = _conflictDecisions.Filter(fullReport);
        _dismissedGroups = dismissed;
        ShowVisibleConflicts(visible);
    }

    private void RefreshDecidedList(IEnumerable<ResolutionProposal> rawProposals)
    {
        DismissedConflicts.Clear();
        foreach (var group in _dismissedGroups)
            DismissedConflicts.Add(new DismissedConflictViewModel(ConflictDecisionKind.Dismissed,
                ConflictDecisionStore.SignatureOf(group), string.Join(" ↔ ", group.Mods.Select(m => m.DisplayName))));
        foreach (var proposal in rawProposals.Where(_conflictDecisions.IsApplied)
                     .DistinctBy(ConflictDecisionStore.KeyOf))
            DismissedConflicts.Add(new DismissedConflictViewModel(ConflictDecisionKind.Applied,
                ConflictDecisionStore.KeyOf(proposal), proposal.Title));
    }

    /// <summary>Hides the selected group from the list and counts without touching any mod file; survives restarts.</summary>
    [RelayCommand]
    private void DismissConflict()
    {
        if (SelectedConflictGroup is not { } vm)
            return;
        try
        {
            _conflictDecisions.Dismiss(vm.Model);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = L.F("Error: {0}", ex.Message);
            return;
        }
        ShowConflicts(_fullReport);
        StatusMessage = L.T("Conflict dismissed. It stays hidden until another mod joins the overlap; restore it under “Dismissed”.");
    }

    [RelayCommand]
    private void RestoreConflict(DismissedConflictViewModel? item)
    {
        if (item is null)
            return;
        try
        {
            _conflictDecisions.Forget(item.Kind, item.Key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = L.F("Error: {0}", ex.Message);
            return;
        }
        ShowConflicts(_fullReport);
    }

    private void RecordApplied(ResolutionProposal proposal)
    {
        try
        {
            _conflictDecisions.RecordApplied(proposal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Non-essential history; the resolution itself already succeeded.
        }
    }

    private void ShowVisibleConflicts(ConflictReport report)
    {
        // Proposals first: selecting a group below shows its proposals.
        _lastReport = report;
        var rawProposals = ConflictResolver.ProposeAll(report);
        _allProposals = _conflictDecisions.Filter(rawProposals);
        SafeProposalCount = _conflictDecisions.Filter(ConflictResolver.SafeProposals(report)).Count;
        RefreshDecidedList(rawProposals);

        ConflictGroups.Clear();
        foreach (var group in report.Groups)
            ConflictGroups.Add(new ConflictGroupViewModel(group));
        SelectedConflictGroup = ConflictGroups.FirstOrDefault();
        HasConflicts = report.Groups.Count > 0;

        // Mark conflicting mods in the list (warning icon + "With conflicts" filter).
        var conflictsByMod = report.Groups
            .SelectMany(g => g.Mods.Select(m => (Mod: m, Group: g)))
            .GroupBy(x => x.Mod)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Group).ToList());
        foreach (var mod in Mods)
        {
            mod.ConflictTooltip = conflictsByMod.TryGetValue(mod.Model, out var groups)
                ? L.F("Conflicts with: {0} ({1} resources) – details on the right under “Conflicts”.",
                    string.Join(", ", groups.SelectMany(g => g.Mods).Where(m => m != mod.Model).Select(m => m.DisplayName).Distinct().Take(5)),
                    groups.Sum(g => g.Items.Count))
                : null;
        }

        int highCount = report.Groups.Count(g => g.Severity == ConflictSeverity.High);
        ConflictSummary = L.F("Conflicts: {0} group(s), {1} of them severe", report.Groups.Count, highCount);
        if (report.IgnoredIdenticalCount > 0)
            ConflictSummary += " " + L.F("({0} identical duplicates ignored)", report.IgnoredIdenticalCount);

        ScanWarnings.Clear();
        foreach (var unreadable in report.UnreadableFiles)
        {
            string what = unreadable.File.Kind == ModFileKind.Script ? L.T("Script archive") : L.T("Package");
            ScanWarnings.Add(L.F("{0}: {1} – {2} not readable, not checked for conflicts (damaged or locked?)",
                unreadable.Mod.DisplayName, unreadable.File.RelativePathInMod, what));
        }
    }

    /// <summary>Switches to <paramref name="path"/> (e.g. from the folder dialog), remembers it and rescans.</summary>
    public void SetModsPath(string path)
    {
        string normalized = ModsFolderLocator.NormalizeSelectedFolder(path);
        bool corrected = !string.Equals(normalized, ModsFolderLocator.NormalizePath(path), StringComparison.OrdinalIgnoreCase);

        bool saved = _settingsStore.TryRememberModsPath(normalized);
        ShowModsPath(normalized);
        RescanMods();

        if (corrected)
            StatusMessage = L.T("Sims 4 data folder chosen – using the Mods folder inside it.") + " " + StatusMessage;
        if (!saved)
            StatusMessage += " " + L.T("Warning: settings could not be saved.");
    }

    [RelayCommand]
    private Task EnableAllAsync() => ToggleAllAsync(enable: true);

    [RelayCommand]
    private Task DisableAllAsync() => ToggleAllAsync(enable: false);

    private async Task ToggleAllAsync(bool enable)
    {
        if (!await EnsureGameClosedAsync())
            return;

        var failures = new List<ToggleFailure>();
        string description = enable ? L.T("All mods enabled") : L.T("All mods disabled");
        using (var recorder = Journal.Begin(description))
        {
            foreach (var mod in _currentMods)
            {
                if (mod.IsEnabled == enable)
                    continue;

                var result = ModToggleService.SetEnabled(mod, enable, recorder);
                if (!result.Success)
                    failures.AddRange(result.Failures);
            }
        }

        AfterChange();
        StatusMessage = failures.Count > 0
            ? L.F("{0} file(s) could not be switched (game open?).", failures.Count)
            : $"{description}. {UndoHint}";
    }

    private readonly SemaphoreSlim _toggleGate = new(1, 1);

    private async void OnModToggleRequested(ModEntryViewModel vm, bool enable)
    {
        ModEditCommitNeeded?.Invoke();

        // Serialize overlapping toggles (second click while the first is still asking/rescanning).
        await _toggleGate.WaitAsync();
        try
        {
            await ToggleModCoreAsync(vm, enable);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            StatusMessage = L.F("Error: {0}", ex.Message);
        }
        finally
        {
            _toggleGate.Release();
        }
    }

    private async Task ToggleModCoreAsync(ModEntryViewModel vm, bool enable)
    {
        // "Always enable together" group: other mods sharing vm's group name that aren't already in
        // the target state toggle along with it, as one journaled action.
        string? group = _notes.Get(vm.Id)?.Group;
        var mates = group is null
            ? Array.Empty<ModEntry>()
            : _currentMods.Where(m => !string.Equals(m.Id, vm.Id, StringComparison.OrdinalIgnoreCase)
                                       && string.Equals(_notes.Get(m.Id)?.Group, group, StringComparison.CurrentCultureIgnoreCase)
                                       && (m.IsEnabled != enable || m.IsPartiallyEnabled))
                .ToArray();

        // Disabling CC that a save uses makes Sims lose hair/clothes/furniture there - ask first,
        // for vm and every grouped mate that would be disabled along with it.
        var affected = mates.Length == 0 ? new[] { vm.Model } : new[] { vm.Model }.Concat(mates).ToArray();
        var savesUsing = enable ? new List<string>() : affected.SelectMany(Saves.SavesUsing).Distinct().ToList();
        if (savesUsing.Count > 0 && !await _dialogs.ConfirmAsync(L.T("Used in saves"),
                L.F("“{0}” is used in {1}. Without this CC, clothes, hair or objects will be missing there (on saving they are replaced with default content).",
                    vm.DisplayName, string.Join(", ", savesUsing)) + "\n\n" + L.T("Disable anyway?"),
                L.T("Disable"), destructive: true))
        {
            RescanMods(); // puts the checkbox back
            return;
        }

        string description = mates.Length == 0
            ? (enable ? L.F("“{0}” enabled", vm.DisplayName) : L.F("“{0}” disabled", vm.DisplayName))
            : (enable ? L.F("“{0}” and {1} grouped mod(s) enabled", vm.DisplayName, mates.Length)
                      : L.F("“{0}” and {1} grouped mod(s) disabled", vm.DisplayName, mates.Length));

        var failures = new List<ToggleFailure>();
        using (var recorder = Journal.Begin(description))
        {
            var result = ModToggleService.SetEnabled(vm.Model, enable, recorder);
            if (!result.Success)
                failures.AddRange(result.Failures);
            foreach (var mate in mates)
            {
                var mateResult = ModToggleService.SetEnabled(mate, enable, recorder);
                if (!mateResult.Success)
                    failures.AddRange(mateResult.Failures);
            }
        }

        await RescanModsAsync();
        History.Refresh(selectNewest: true);
        if (failures.Count > 0)
            StatusMessage = L.F("Error: {0}", string.Join("; ", failures.Select(f => $"{Path.GetFileName(f.FilePath)}: {f.Message}")));
        else if (mates.Length > 0)
            StatusMessage = description;
    }

    /// <summary>
    /// Asks before changing files while Sims 4 runs: renames fail on files the game has open, and
    /// changes only take effect after a restart anyway. Returns true to continue.
    /// </summary>
    public async Task<bool> EnsureGameClosedAsync()
    {
        if (!Core.Game.GameInfo.IsGameRunning())
            return true;
        return await _dialogs.ConfirmAsync(L.T("The Sims 4 is running"),
            L.T("The Sims 4 is currently open. Files the game uses cannot be changed, and all changes only take effect after restarting the game.") +
            Environment.NewLine + Environment.NewLine + L.T("Best close the game first. Continue anyway?"), L.T("Continue anyway"));
    }

    // --- Sorting (collections) -----------------------------------------------------------------------

    [RelayCommand]
    private void OpenSort()
    {
        if (ModsPath is null)
            return;
        if (!Catalog.HasData)
        {
            StatusMessage = L.T("The catalog is still being built – please try again in a moment.");
            return;
        }
        var window = new SortWindow(new SortViewModel(this)) { Owner = System.Windows.Application.Current.MainWindow };
        window.ShowDialog();
    }

    /// <summary>Turns a folder mod into a collection: each file/subfolder inside becomes its own mod.</summary>
    public async Task MakeCollectionAsync(ModEntry mod)
    {
        if (!mod.IsFolder || mod.ContainsScript)
            return;
        if (!await _dialogs.ConfirmAsync(L.T("Treat as collection folder"),
                L.F("“{0}” becomes a collection folder: every file and subfolder in it then appears as a mod of its own and can be toggled separately. No files are moved – only a marker file is created.", mod.DisplayName),
                L.T("Convert")))
            return;

        string marker = Path.Combine(mod.AbsolutePath, ModScanner.CollectionMarker);
        string source = Path.Combine(Path.GetTempPath(), "s4mm-collection.txt");
        try
        {
            File.WriteAllText(source, L.T("Collection folder of the Sims 4 Mod Manager: every file and subfolder here is a mod of its own."));
            using (var recorder = Journal.Begin(L.F("“{0}” marked as collection folder", mod.DisplayName)))
                recorder.CopyIn(source, marker);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = L.F("Error: {0}", ex.Message);
            return;
        }
        finally
        {
            try { File.Delete(source); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
        }
        AfterChange();
        StatusMessage = L.F("“{0}” is now a collection folder.", mod.DisplayName) + " " + UndoHint;
    }

    /// <summary>
    /// Re-applies the "update available" row icon from the Updates tab's last check without a full
    /// rescan - called right after that check finishes, since it doesn't itself touch any mod files.
    /// </summary>
    public void RefreshModUpdateFlags()
    {
        foreach (var mod in Mods)
            mod.HasUpdateAvailable = Updates.ModIdsWithUpdates.Contains(mod.Id);
    }

    /// <summary>Every collection folder currently in use, for the "move to collection" picker.</summary>
    public IReadOnlyList<string> KnownCollections => _currentMods
        .Select(m => m.Collection).Where(c => c.Length > 0)
        .Distinct(StringComparer.CurrentCultureIgnoreCase)
        .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>
    /// Moves a mod into a different collection folder (or, with an empty target, directly into the
    /// Mods folder) instead of dragging it in Explorer. The mod's ID is just its file/folder name -
    /// see <see cref="Sims4ModManager.Core.ModScanner"/> - so notes, tags and profile membership
    /// keep pointing at it afterward without anything to update.
    /// </summary>
    public async Task MoveModToCollectionAsync(ModEntry mod, string targetCollection)
    {
        if (ModsPath is null || !await EnsureGameClosedAsync())
            return;

        string target = targetCollection.Trim().Trim('\\', '/');
        string targetLabel = target.Length == 0 ? L.T("the Mods folder") : L.F("the collection folder “{0}”", target);

        ModMoveResult result;
        using (var recorder = Journal.Begin(L.F("“{0}” moved into {1}", mod.DisplayName, targetLabel)))
            result = ModMover.Move(mod, ModsPath, target, recorder);

        if (!result.Success)
        {
            StatusMessage = result.Reason ?? L.T("Can't move it.");
            return;
        }

        AfterChange();
        StatusMessage = L.F("“{0}” moved into {1}.", mod.DisplayName, targetLabel) + " " + UndoHint;
    }

    /// <summary>
    /// Drags <paramref name="dragged"/> to <paramref name="target"/>'s position among their shared
    /// siblings (same collection folder), renaming with the community's numeric load-order prefix
    /// convention (000_, 010_, ...) - see <see cref="LoadOrderReorderPlanner"/>. Only touches files
    /// that already share a folder: dragging between different collections is refused in favor of the
    /// existing "Move …" action, since changing both a mod's folder and its load-order position
    /// in one step is a bigger, less predictable change than either alone.
    /// </summary>
    public async Task ReorderModAsync(ModEntryViewModel dragged, ModEntryViewModel target)
    {
        if (ModsPath is null || dragged.Id == target.Id)
            return;
        if (!string.Equals(dragged.Model.Collection, target.Model.Collection, StringComparison.OrdinalIgnoreCase))
        {
            StatusMessage = L.T("Dragging only works within the same folder – to move between collection folders, please use “Move …”.");
            return;
        }

        var siblings = _currentMods
            .Where(m => string.Equals(m.Collection, target.Model.Collection, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => Path.GetFileName(m.AbsolutePath), StringComparer.OrdinalIgnoreCase)
            .ToList();
        int fromIndex = siblings.FindIndex(m => m.Id == dragged.Id);
        int toIndex = siblings.FindIndex(m => m.Id == target.Id);
        if (fromIndex < 0 || toIndex < 0)
            return;

        var byPath = siblings.ToDictionary(m => m.AbsolutePath, StringComparer.OrdinalIgnoreCase);
        var items = siblings.Select(m =>
        {
            string name = Path.GetFileName(m.AbsolutePath);
            return new ReorderItem(m.AbsolutePath, name, LoadOrderNaming.TryParsePrefix(name)?.Number);
        }).ToList();

        var renames = LoadOrderReorderPlanner.Plan(items, fromIndex, toIndex);
        if (renames.Count == 0)
        {
            StatusMessage = L.T("This does not change the load order.");
            return;
        }

        if (!await EnsureGameClosedAsync() || !await _dialogs.ConfirmAsync(L.T("Change load order"),
                L.F("{0} file(s)/folder(s) will be renamed to move “{1}” to the new position. ", renames.Count, dragged.DisplayName) +
                L.T("Your own notes, tags and favorites move along automatically; saved profiles that reference the old name do not, and would need to be saved again.") +
                Environment.NewLine + Environment.NewLine + UndoHint, L.T("Rename")))
            return;

        var errors = new List<string>();
        using (var recorder = Journal.Begin(L.F("Load order changed: {0}", dragged.DisplayName)))
        {
            foreach (var rename in renames)
            {
                var mod = byPath[rename.OldPath];
                try
                {
                    if (mod.IsFolder)
                    {
                        foreach (var file in mod.Files)
                            recorder.Move(file.AbsolutePath, Path.Combine(rename.NewPath, file.RelativePathInMod));
                    }
                    else
                    {
                        recorder.Move(mod.Files[0].AbsolutePath, rename.NewPath);
                    }
                    _notes.Rekey(Path.GetFileName(rename.OldPath).ToLowerInvariant(), Path.GetFileName(rename.NewPath).ToLowerInvariant());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"{Path.GetFileName(rename.OldPath)}: {ex.Message}");
                }
            }
        }

        AfterChange();
        StatusMessage = L.F("{0} file(s)/folder(s) renamed.", renames.Count - errors.Count) +
                        (errors.Count > 0 ? " " + L.F("{0} error(s): {1}", errors.Count, string.Join("; ", errors.Take(2))) : "") +
                        " " + UndoHint;
    }

    // --- Download watcher --------------------------------------------------------------------------

    private DownloadWatcher? _downloadWatcher;

    /// <summary>A finished Sims 4 download waiting for "Install" (shown as a banner).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PendingDownloadName), nameof(HasPendingDownload))]
    private string? pendingDownload;

    public string PendingDownloadName => PendingDownload is null ? string.Empty : Path.GetFileName(PendingDownload);
    public bool HasPendingDownload => PendingDownload is not null;

    private void StartDownloadWatcher()
    {
        _downloadWatcher = new DownloadWatcher();
        _downloadWatcher.DownloadDetected += path =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => PendingDownload = path);
        _downloadWatcher.Enabled = _settingsStore.Load().WatchDownloads;
    }

    public bool WatchDownloads
    {
        get => _downloadWatcher?.Enabled ?? false;
        set
        {
            if (_downloadWatcher is not null)
                _downloadWatcher.Enabled = value;
            _settingsStore.TryUpdate(s => s.WatchDownloads = value);
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Opt-in: skip the "Sims 4 is running" confirmation for installing downloads specifically, since
    /// that operation only ever adds brand-new files and never touches one the game may have loaded.
    /// </summary>
    public bool AllowInstallWhileGameRunning
    {
        get => _settingsStore.Load().AllowInstallWhileGameRunning;
        set { _settingsStore.TryUpdate(s => s.AllowInstallWhileGameRunning = value); OnPropertyChanged(); }
    }

    [RelayCommand]
    private async Task InstallPendingDownloadAsync()
    {
        string? path = PendingDownload;
        PendingDownload = null;
        if (path is not null && File.Exists(path))
            await Tray.InstallAsync(new[] { path });
    }

    [RelayCommand]
    private void DismissPendingDownload() => PendingDownload = null;

    /// <summary>Appended to status messages after changes: every change can be undone.</summary>
    public static string UndoHint => L.T("Undo: “History” tab or Ctrl+Z.");

    /// <summary>Rescans the mods and refreshes the history after an action changed files.</summary>
    public void AfterChange()
    {
        RescanMods();
        History.Refresh(selectNewest: true);
    }

    /// <summary>Reloads the profile list, keeping the current selection (clearing the list would otherwise reset it).</summary>
    private void RefreshProfiles(string? select = null)
    {
        string? keep = select ?? SelectedProfileName;

        bool wasSuppressed = _suppressSelectionHandlers;
        _suppressSelectionHandlers = true;
        ProfileNames.Clear();
        foreach (var name in _profileStore.ListProfileNames())
            ProfileNames.Add(name);
        SelectedProfileName = ProfileNames.FirstOrDefault(n => string.Equals(n, keep, StringComparison.OrdinalIgnoreCase));
        _suppressSelectionHandlers = wasSuppressed;
    }

    [RelayCommand]
    private void SaveProfile()
    {
        string name = NewProfileName.Trim();
        if (string.IsNullOrEmpty(name))
        {
            StatusMessage = L.T("Please enter a profile name.");
            return;
        }

        bool overwriting = ProfileNames.Contains(name, StringComparer.OrdinalIgnoreCase);
        var profile = ProfileStore.CaptureCurrent(name, _currentMods, ModsPath);
        try
        {
            _profileStore.Save(profile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = L.F("Profile “{0}” could not be saved: {1}", name, ex.Message);
            return;
        }

        RefreshProfiles(select: name);
        _settingsStore.TryUpdate(s => s.LastProfileName = name);
        NewProfileName = string.Empty;
        StatusMessage = overwriting
            ? L.F("Profile “{0}” updated ({1} enabled mods).", name, profile.EnabledModIds.Count)
            : L.F("Profile “{0}” saved ({1} enabled mods).", name, profile.EnabledModIds.Count);
    }

    [RelayCommand]
    /// <summary>Applies a profile by name (used by "Play").</summary>
    public Task ApplyProfileByNameAsync(string name)
    {
        SelectedProfileName = ProfileNames.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        return ApplySelectedProfileAsync();
    }

    /// <summary>Like <see cref="ApplyProfileByNameAsync"/>, but reports whether the profile was applied without errors.</summary>
    public Task<bool> TryApplyProfileByNameAsync(string name)
    {
        SelectedProfileName = ProfileNames.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        return ApplySelectedProfileCoreAsync();
    }

    [RelayCommand]
    private async Task ApplySelectedProfileAsync() => await ApplySelectedProfileCoreAsync();

    private async Task<bool> ApplySelectedProfileCoreAsync()
    {
        if (SelectedProfileName is null)
        {
            StatusMessage = L.T("No profile selected.");
            return false;
        }

        var profile = _profileStore.Load(SelectedProfileName);
        if (profile is null)
        {
            StatusMessage = L.T("Profile could not be loaded.");
            return false;
        }

        if (!await EnsureGameClosedAsync())
            return false;

        ProfileApplyResult result;
        using (var recorder = Journal.Begin(L.F("Profile “{0}” applied", profile.Name)))
            result = ProfileStore.Apply(profile, _currentMods, recorder);
        AfterChange();

        var notes = new List<string>();
        if (result.Failures.Count > 0)
            notes.Add(L.F("{0} file(s) could not be switched (game open?)", result.Failures.Count));
        if (result.MissingModIds.Count > 0)
            notes.Add(L.F("{0} mod(s) from the profile no longer exist ({1})", result.MissingModIds.Count,
                string.Join(", ", result.MissingModIds.Take(3)) + (result.MissingModIds.Count > 3 ? ", …" : "")));
        if (profile.ModsPath is not null && ModsPath is not null
            && !string.Equals(ModsFolderLocator.NormalizePath(profile.ModsPath), ModsFolderLocator.NormalizePath(ModsPath), StringComparison.OrdinalIgnoreCase))
            notes.Add(L.F("profile was created for another Mods folder ({0})", profile.ModsPath));

        StatusMessage = notes.Count == 0
            ? L.F("Profile “{0}” applied.", profile.Name) + " " + UndoHint
            : L.F("Profile “{0}” applied.", profile.Name) + " " + L.F("Note: {0}.", string.Join("; ", notes));
        return result.Failures.Count == 0;
    }

    [RelayCommand]
    private void DeleteSelectedProfile()
    {
        if (SelectedProfileName is null)
            return;

        string name = SelectedProfileName;
        try
        {
            _profileStore.Delete(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = L.F("Profile “{0}” could not be deleted: {1}", name, ex.Message);
            return;
        }

        SelectedProfileName = null; // also clears the remembered last profile
        RefreshProfiles();
        StatusMessage = L.F("Profile “{0}” deleted.", name);
    }
}
