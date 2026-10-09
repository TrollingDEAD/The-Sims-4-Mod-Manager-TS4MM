using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sims4ModManager.App.Services;
using Sims4ModManager.Core;
using Sims4ModManager.Core.Export;
using Sims4ModManager.Core.Game;
using Sims4ModManager.Core.Health;
using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.App.ViewModels;

/// <summary>
/// The "Overview" tab: game status (version, updates, in-game mod switches, cache) and every
/// finding of the health check with its fix. Checks run in the background after each rescan.
/// </summary>
public partial class HealthViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly IDialogService _dialogs;
    private readonly AppSettingsStore _settings = new();
    private HealthReport? _report;
    private string? _gameDataFolder;
    private int _version;
    private bool _loadingOptions;

    public HealthViewModel(MainViewModel main, IDialogService dialogs)
    {
        _main = main;
        _dialogs = dialogs;
    }

    public ObservableCollection<HealthIssueViewModel> Issues { get; } = new();

    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private string summary = L.T("Checking …");
    [ObservableProperty] private HealthSeverity? overallSeverity;
    [ObservableProperty] private int bulkFixCount;

    /// <summary>Errors + warnings (excludes purely informational findings); drives the tab's badge.</summary>
    [ObservableProperty] private int problemCount;

    // Game card
    [ObservableProperty] private string gameVersionLabel = "–";
    [ObservableProperty] private string patchLabel = string.Empty;
    [ObservableProperty] private bool isNewPatch;
    [ObservableProperty] private int atRiskCount;
    [ObservableProperty] private bool gameRunning;
    [ObservableProperty] private bool hasOptions;
    [ObservableProperty] private bool modsEnabledInGame;
    [ObservableProperty] private bool scriptModsEnabledInGame;
    [ObservableProperty] private bool showModListAtStartup;

    // Cache card
    [ObservableProperty] private string cacheLabel = "–";
    [ObservableProperty] private bool cacheIsStale;

    // Mods card
    [ObservableProperty] private string modsLabel = "–";
    [ObservableProperty] private string fileBudgetLabel = string.Empty;
    [ObservableProperty] private string scanTrendLabel = string.Empty;

    public async Task RefreshAsync()
    {
        int version = ++_version;
        string? modsPath = _main.ModsPath;
        if (modsPath is null || !Directory.Exists(modsPath))
        {
            IsBusy = false; // a superseded refresh no longer resets it
            Issues.Clear();
            Summary = L.T("No Mods folder selected.");
            OverallSeverity = HealthSeverity.Error;
            return;
        }

        var mods = _main.CurrentMods;
        var settings = _settings.Load();
        string? lastSeen = settings.LastSeenGameVersion;
        var trusted = settings.TrustedScripts.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var previousRun = _main.PreviousRunSample;
        var scanHistory = _main.ScanHistory;
        IsBusy = true;
        try
        {
            var report = await Task.Run(() => HealthCheck.Run(modsPath, mods, lastSeen, trusted,
                key => _settings.TryUpdate(s => { if (!s.TrustedScripts.Contains(key)) s.TrustedScripts.Add(key); }),
                previousRun, scanHistory));
            if (version != _version)
                return;

            _report = report;
            _gameDataFolder = ModsFolderLocator.TryGetGameDataFolder(modsPath)?.Path;

            // First run: remember the version without raising an "update" alarm.
            if (lastSeen is null && report.GameVersion is not null)
                _settings.TryUpdate(s => s.LastSeenGameVersion = report.GameVersion);

            Show(report, mods);
        }
        finally
        {
            if (version == _version)
                IsBusy = false;
        }
    }

    /// <summary>The checks' findings plus those of the game index (tab "Game"), most severe first.</summary>
    private void ShowIssues(HealthReport report)
    {
        var all = report.Issues.Concat(_main.Game.HealthIssues)
            .OrderByDescending(i => i.Severity)
            .ToList();
        Issues.Clear();
        foreach (var issue in all)
            Issues.Add(new HealthIssueViewModel(issue));

        BulkFixCount = all.Count(i => i.CanFix && i.IsSafeToFixInBulk);
        OverallSeverity = all.Count == 0 ? null : all.Max(i => i.Severity);
        int errors = all.Count(i => i.Severity == HealthSeverity.Error);
        int warnings = all.Count(i => i.Severity == HealthSeverity.Warning);
        int infos = all.Count(i => i.Severity == HealthSeverity.Info);
        int fixable = all.Count(i => i.CanFix);
        ProblemCount = errors + warnings;
        Summary = all.Count == 0
            ? L.T("All good – no problems found.")
            : L.F("{0} error(s), {1} warning(s), {2} note(s)", errors, warnings, infos) +
              (fixable > 0 ? L.F(" – {0} can be fixed automatically", fixable) : "");
    }

    /// <summary>Called when the game index analysis finished.</summary>
    public void ShowGameIssues()
    {
        if (_report is not null)
            ShowIssues(_report);
    }

    private void Show(HealthReport report, IReadOnlyList<Core.Models.ModEntry> mods)
    {
        ShowIssues(report);

        GameRunning = report.GameRunning;
        GameVersionLabel = report.GameVersion is null ? L.T("unknown (game never started?)") : report.GameVersion;
        IsNewPatch = report.Patch?.IsNewSinceLastCheck == true;
        AtRiskCount = report.AtRiskAfterPatch.Count;
        PatchLabel = report.Patch?.UpdatedUtc is { } updated
            ? L.F("Last update: {0:d}", updated.ToLocalTime()) +
              (report.AtRiskAfterPatch.Count > 0 ? L.F(" · {0} script/gameplay mod(s) older than the update", report.AtRiskAfterPatch.Count) : L.T(" · no mods at risk"))
            : string.Empty;

        _loadingOptions = true;
        HasOptions = report.Options is not null;
        ModsEnabledInGame = report.Options?.ModsEnabled ?? false;
        ScriptModsEnabledInGame = report.Options?.ScriptModsEnabled ?? false;
        ShowModListAtStartup = report.Options?.ShowModListAtStartup ?? false;
        _loadingOptions = false;

        CacheIsStale = report.Cache?.IsStale == true;
        CacheLabel = report.Cache is null
            ? "–"
            : report.Cache.FileCount == 0
                ? L.T("empty")
                : L.F("{0}, last {1:g}", TrayItemViewModel.FormatSize(report.Cache.SizeBytes), report.Cache.LastWriteUtc?.ToLocalTime()) +
                  (report.Cache.IsStale ? L.T(" – outdated") : "");

        int enabled = mods.Count(m => m.IsEnabled);
        int scripts = mods.Count(m => m.ContainsScript && (m.IsEnabled || m.IsPartiallyEnabled));
        ModsLabel = L.F("{0} mods ({1} enabled, {2} with scripts), {3}", mods.Count, enabled, scripts, TrayItemViewModel.FormatSize(mods.Sum(m => m.TotalSizeBytes)));

        var counts = Core.Health.ModBudget.Count(mods);
        FileBudgetLabel = L.F("{0} files for the game to scan ({1} packages, {2} scripts)", counts.Total, counts.Packages, counts.Scripts) +
                          (Core.Health.ModBudget.IsOverBudget(counts.Total) ? L.F(" – above {0}, loading may be slow", Core.Health.ModBudget.WarnFileCount) : "");
        ScanTrendLabel = Core.Health.ModBudget.AnalyzeTrend(_main.ScanHistory) is { } trend ? Core.Health.ModBudget.DescribeTrend(trend) : string.Empty;
    }

    // --- In-game switches (Options.ini) ----------------------------------------------------------

    partial void OnModsEnabledInGameChanged(bool value) => ChangeOption(GameOptions.ModsDisabledKey, !value, value ? L.T("Mods turned on in game") : L.T("Mods turned off in game"));
    partial void OnScriptModsEnabledInGameChanged(bool value) => ChangeOption(GameOptions.ScriptModsEnabledKey, value, value ? L.T("Script mods allowed") : L.T("Script mods not allowed"));
    partial void OnShowModListAtStartupChanged(bool value) => ChangeOption(GameOptions.ShowModListKey, value, value ? L.T("CC list at start turned on") : L.T("CC list at start turned off"));

    private void ChangeOption(string key, bool value, string description)
    {
        if (_loadingOptions || _gameDataFolder is null)
            return;

        if (GameInfo.IsGameRunning())
        {
            _main.StatusMessage = L.T("The Sims 4 is running – please change game settings while the game is closed (the game overwrites them when it exits).");
            _ = RefreshAsync(); // reset the switch
            return;
        }

        try
        {
            using (var recorder = _main.Journal.Begin(description))
                GameOptions.Update(_gameDataFolder, new Dictionary<string, bool> { [key] = value }, recorder);
            _main.StatusMessage = $"{description}. {MainViewModel.UndoHint}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _main.StatusMessage = L.F("Options.ini could not be changed: {0}", ex.Message);
        }
        _main.History.Refresh(selectNewest: true);
        _ = RefreshAsync();
    }

    // --- Fixes -----------------------------------------------------------------------------------

    [RelayCommand]
    private async Task FixIssueAsync(HealthIssueViewModel? vm)
    {
        if (vm?.Model.Fix is null || !await _main.EnsureGameClosedAsync())
            return;

        var issue = vm.Model;
        bool needsConfirmation = !issue.IsSafeToFixInBulk || issue.Paths.Count > 10;
        if (needsConfirmation && !await _dialogs.ConfirmAsync(issue.Title,
                $"{issue.Description}{Environment.NewLine}{Environment.NewLine}{MainViewModel.UndoHint}", issue.FixLabel ?? L.T("Fix")))
            return;

        HealthFixResult result;
        using (var recorder = _main.Journal.Begin($"{issue.FixLabel}: {issue.Title}"))
            result = await Task.Run(() => issue.Fix(recorder));

        _main.AfterChange();
        _main.StatusMessage = L.F("{0}: {1} done.", issue.Title, result.Fixed) +
                              (result.Errors.Count > 0 ? L.F(" {0} problem(s): {1}", result.Errors.Count, string.Join("; ", result.Errors.Take(2))) : "") +
                              $" {MainViewModel.UndoHint}";
    }

    /// <summary>Runs every fix that only tidies up (moves clutter, removes empty folders, enables in-game switches, clears cache).</summary>
    [RelayCommand]
    private async Task FixAllSafeAsync()
    {
        var safe = _report?.Issues.Where(i => i.CanFix && i.IsSafeToFixInBulk).ToList() ?? new List<HealthIssue>();
        if (safe.Count == 0 || !await _main.EnsureGameClosedAsync())
            return;

        string list = string.Join(Environment.NewLine, safe.Select(i => $"• {i.FixLabel}: {i.Title}"));
        if (!await _dialogs.ConfirmAsync(L.T("Fix automatically"),
                L.F("The following will be done:{0}{1}{2}{3}", Environment.NewLine, list, Environment.NewLine, Environment.NewLine) +
                L.T("Nothing is deleted: sorted-out files go to “Mods (aussortiert)” next to the Mods folder. ") +
                L.T("Everything can be undone in one step from the history."), L.T("Fix")))
            return;

        int done = 0;
        var errors = new List<string>();
        using (var recorder = _main.Journal.Begin(L.F("Overview: {0} problem(s) fixed", safe.Count)))
        {
            foreach (var issue in safe)
            {
                var result = await Task.Run(() => issue.Fix!(recorder));
                done += result.Fixed;
                errors.AddRange(result.Errors);
            }
        }

        _main.AfterChange();
        _main.StatusMessage = L.F("{0} problem(s) fixed ({1} changes).", safe.Count, done) +
                              (errors.Count > 0 ? L.F(" {0} error(s): {1}", errors.Count, string.Join("; ", errors.Take(2))) : "") +
                              $" {MainViewModel.UndoHint}";
    }

    [RelayCommand]
    private async Task ClearCacheAsync()
    {
        if (_gameDataFolder is null || !await _main.EnsureGameClosedAsync())
            return;

        int count;
        using (var recorder = _main.Journal.Begin(L.T("Game cache cleared")))
            count = CacheCleaner.Clear(_gameDataFolder, recorder);
        _main.AfterChange();
        _main.StatusMessage = count == 0 ? L.T("The cache was already empty.") : L.F("Cache cleared ({0} file(s)). The game rebuilds it at the next start.", count);
    }

    /// <summary>Hides the update notice until the next game update.</summary>
    [RelayCommand]
    private async Task AcknowledgePatchAsync()
    {
        if (_report?.GameVersion is { } version)
            _settings.TryUpdate(s => s.LastSeenGameVersion = version);
        await RefreshAsync();
    }

    [RelayCommand]
    private void OpenBrokenModsList()
    {
        if (_report?.GameVersion is { } version)
            Process.Start(new ProcessStartInfo(PatchTracker.BrokenModsListUrl(version)) { UseShellExecute = true });
    }

    [RelayCommand]
    private void ShowPaths(HealthIssueViewModel? vm)
    {
        string? path = vm?.Model.Paths.FirstOrDefault(p => File.Exists(p) || Directory.Exists(p));
        if (path is null)
            return;
        Process.Start("explorer.exe", File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"");
    }

    // --- Play ------------------------------------------------------------------------------------

    public static readonly string NoProfile = L.T("(current selection)");

    public IEnumerable<string> PlayProfiles => new[] { NoProfile }.Concat(_main.ProfileNames);

    public string PlayProfile
    {
        get => _settings.Load().PlayProfileName ?? NoProfile;
        set
        {
            _settings.TryUpdate(s => s.PlayProfileName = value == NoProfile ? null : value);
            OnPropertyChanged();
        }
    }

    public bool ClearCacheBeforePlay
    {
        get => _settings.Load().ClearCacheBeforePlay;
        set { _settings.TryUpdate(s => s.ClearCacheBeforePlay = value); OnPropertyChanged(); }
    }

    public bool BackupSavesBeforePlay
    {
        get => _settings.Load().BackupSavesBeforePlay;
        set { _settings.TryUpdate(s => s.BackupSavesBeforePlay = value); OnPropertyChanged(); }
    }

    public string InstallLabel => GameLauncher.FindInstallFolder() is { } dir ? L.F("Installation: {0}", dir) : L.T("Installation not found");

    [ObservableProperty] private bool isPlaying;

    /// <summary>
    /// "Play": optionally apply a profile, clear the cache and back up the saves, start the game,
    /// and after it closes check for new error logs.
    /// </summary>
    [RelayCommand]
    private async Task PlayAsync()
    {
        if (GameInfo.IsGameRunning())
        {
            _main.StatusMessage = L.T("The Sims 4 is already running.");
            return;
        }

        var steps = new List<string>();
        string profile = PlayProfile;
        if (profile != NoProfile)
        {
            if (await _main.TryApplyProfileByNameAsync(profile))
                steps.Add(L.F("Profile “{0}” applied", profile));
        }
        if (ClearCacheBeforePlay && _gameDataFolder is not null)
        {
            try
            {
                using (var recorder = _main.Journal.Begin(L.T("Cache cleared before game start")))
                    CacheCleaner.Clear(_gameDataFolder, recorder);
                steps.Add(L.T("cache cleared"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Log(ex);
                steps.Add(L.F("Error: {0}", ex.Message));
            }
        }
        if (BackupSavesBeforePlay || _settings.Load().BackupTrayBeforePlay)
        {
            try
            {
                steps.Add(await _main.Saves.RunAutomaticBackupAsync(_settings.Load().BackupTrayBeforePlay));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                steps.Add(L.F("Backup failed: {0}", ex.Message));
            }
        }

        // State of the Mods folder at game start, for "What changed since the last time I played?".
        if (_main.ModsPath is { } modsPath)
        {
            var mods = _main.CurrentMods;
            await Task.Run(() =>
            {
                try { _main.Snapshots.Save(Core.Backup.ModSnapshot.Capture(modsPath, mods, Core.Backup.ModSnapshotStore.ReasonPlay)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
            });
        }

        var logsBefore = _gameDataFolder is null ? new HashSet<string>() : Core.Diagnostics.ErrorLogAnalyzer.FindLogFiles(_gameDataFolder, _main.ModsPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? error = GameLauncher.Launch();
        if (error is not null)
        {
            await _dialogs.ShowAsync(L.T("Start game"), error);
            return;
        }

        _main.History.Refresh(selectNewest: true);
        _main.StatusMessage = L.T("Starting The Sims 4") + (steps.Count > 0 ? $" ({string.Join(", ", steps)})" : "") + L.T(". Have fun!") +
            (Core.Health.ModBudget.ScriptHeadsUp(Core.Health.ModBudget.Count(_main.CurrentMods).Scripts) is { } scriptNote ? " " + scriptNote : "");
        IsPlaying = true;
        try
        {
            await GameLauncher.WaitForGameSessionAsync(CancellationToken.None);
        }
        finally
        {
            IsPlaying = false;
        }

        // Back from the game: look for new error logs.
        _main.RescanMods();
        if (_gameDataFolder is not null)
        {
            var newLogs = Core.Diagnostics.ErrorLogAnalyzer.FindLogFiles(_gameDataFolder, _main.ModsPath).Where(f => !logsBefore.Contains(f)).ToList();
            _main.StatusMessage = newLogs.Count == 0
                ? L.T("Game closed – no new errors.")
                : L.F("Game closed – {0} new error log(s). Details in the “Diagnostics” tab.", newLogs.Count);
        }
    }

    // --- Export ----------------------------------------------------------------------------------

    [RelayCommand]
    private void ExportModList()
    {
        string? path = _dialogs.PickSaveFile(L.T("Export mod list"), L.T("Text file (Discord, forums)|*.txt|CSV table (Excel)|*.csv"),
            L.F("Sims4-modlist {0:yyyy-MM-dd}.txt", DateTime.Now));
        if (path is null)
            return;

        var format = path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? ModListFormat.Csv : ModListFormat.Text;
        try
        {
            ModListExporter.Write(_main.CurrentMods, path, format, _report?.GameVersion);
            _main.StatusMessage = L.F("Mod list exported: {0}", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _main.StatusMessage = L.F("Export failed: {0}", ex.Message);
        }
    }

    [RelayCommand]
    private void CopyModList()
    {
        string text = ModListExporter.Render(_main.CurrentMods, ModListFormat.Text, _report?.GameVersion);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                break;
            }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 4)
            {
                System.Threading.Thread.Sleep(50); // clipboard briefly locked by another app
            }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                _main.StatusMessage = L.F("Export failed: {0}", ex.Message);
                return;
            }
        }
        _main.StatusMessage = L.T("Mod list copied to the clipboard – e.g. to paste into Discord or a forum.");
    }

    /// <summary>
    /// Exports every mod's own notes, tags, "why installed" reason and group - not just the file
    /// list ExportModList gives - for people who maintain a curated pack across machines and want
    /// their own documentation of it to travel along.
    /// </summary>
    [RelayCommand]
    private void ExportNotesReport()
    {
        var annotated = _main.CurrentMods.Where(m => _main.Notes.Get(m.Id) is { IsEmpty: false }).ToList();
        if (annotated.Count == 0)
        {
            _main.StatusMessage = L.T("No mods with your own notes, tags, reasons or groups yet.");
            return;
        }

        string? path = _dialogs.PickSaveFile(L.T("Export notes"), L.T("Text file|*.txt|CSV table (Excel)|*.csv"),
            L.F("Sims4-notes {0:yyyy-MM-dd}.txt", DateTime.Now));
        if (path is null)
            return;

        var format = path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? ModListFormat.Csv : ModListFormat.Text;
        try
        {
            ModNotesReportExporter.Write(_main.CurrentMods, _main.Notes.AllNotes, path, format);
            _main.StatusMessage = L.F("Notes exported: {0}", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _main.StatusMessage = L.F("Export failed: {0}", ex.Message);
        }
    }
}

public sealed class HealthIssueViewModel
{
    public HealthIssueViewModel(HealthIssue issue) => Model = issue;

    public HealthIssue Model { get; }
    public string Title => Model.Title;
    public string Description => Model.Description;
    public string Category => Model.Category;
    public HealthSeverity Severity => Model.Severity;
    public string? FixLabel => Model.FixLabel;
    public bool CanFix => Model.CanFix;
    public bool HasPaths => Model.Paths.Count > 0;

    /// <summary>First affected paths for the expandable list (the full list can be huge).</summary>
    public IReadOnlyList<string> PathPreview => Model.Paths.Take(50).ToList();
    public string PathsHeader => Model.Paths.Count > 50 ? L.F("Affected: {0} (the first 50)", Model.Paths.Count) : L.F("Affected: {0}", Model.Paths.Count);
}
