using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sims4ModManager.App.Services;
using Sims4ModManager.Core;
using Sims4ModManager.Core.Diagnostics;
using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.App.ViewModels;

/// <summary>The "Diagnostics" tab: game error logs with the suspected mods, and the 50/50 assistant.</summary>
public partial class DiagnoseViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly IDialogService _dialogs;
    private readonly BisectSession _bisect = new();
    private int _version;

    public DiagnoseViewModel(MainViewModel main, IDialogService dialogs)
    {
        _main = main;
        _dialogs = dialogs;
        LoadBisect();
    }

    // --- Error logs ------------------------------------------------------------------------------

    public ObservableCollection<ErrorGroupViewModel> Groups { get; } = new();

    [ObservableProperty] private ErrorGroupViewModel? selectedGroup;
    [ObservableProperty] private string logSummary = L.T("Reading error logs …");
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private int newErrorCount;

    private string? GameDataFolder => _main.ModsPath is { } mods ? ModsFolderLocator.TryGetGameDataFolder(mods)?.Path : null;

    public async Task RefreshAsync()
    {
        int version = ++_version;
        string? data = GameDataFolder;
        if (data is null)
        {
            Groups.Clear();
            LogSummary = L.T("No Sims 4 folder found.");
            return;
        }

        var mods = _main.CurrentMods;
        string? modsPath = _main.ModsPath;
        IsBusy = true;
        try
        {
            var entries = await Task.Run(() => ErrorLogAnalyzer.Analyze(data, modsPath, mods));
            if (version != _version)
                return;

            var groups = ErrorLogAnalyzer.Group(entries);
            string? selected = SelectedGroup?.Category;
            Groups.Clear();
            foreach (var group in groups)
                Groups.Add(new ErrorGroupViewModel(group));
            SelectedGroup = Groups.FirstOrDefault(g => g.Category == selected) ?? Groups.FirstOrDefault();

            int current = groups.Count(g => !g.Latest.IsFromOlderGameVersion);
            NewErrorCount = current;
            LogSummary = groups.Count == 0
                ? L.T("No error logs – the game has not reported any errors.")
                : L.F("{0} error(s) in {1} group(s)", entries.Count, groups.Count) +
                  (current == 0 ? L.T(" – all from older game versions (probably resolved).") : L.F(" – {0} from the current game version.", current));
        }
        finally
        {
            if (version == _version)
                IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DisableSuspectAsync(ErrorSuspect? suspect)
    {
        if (suspect is null || !await _main.EnsureGameClosedAsync())
            return;
        if (!await _dialogs.ConfirmAsync(L.T("Disable suspected mod"),
                L.F("Disable “{0}”?{1}{2}{3}{4}", suspect.Mod.DisplayName, Environment.NewLine, suspect.Reason, Environment.NewLine, Environment.NewLine) +
                L.T("Then test the game. If the error no longer occurs, that was the culprit – look for an update from the creator."),
                L.T("Disable")))
            return;

        using (var recorder = _main.Journal.Begin(L.F("Suspected mod disabled: “{0}”", suspect.Mod.DisplayName)))
            ModToggleService.SetEnabled(suspect.Mod, false, recorder);
        _main.AfterChange();
        _main.StatusMessage = L.F("“{0}” disabled. {1}", suspect.Mod.DisplayName, MainViewModel.UndoHint);
    }

    /// <summary>Moves logs written by older game versions into the backup (they only clutter the list).</summary>
    [RelayCommand]
    private async Task CleanupOldLogsAsync()
    {
        var old = Groups.SelectMany(g => g.Model.Entries).Where(e => e.IsFromOlderGameVersion)
            .Select(e => e.FilePath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(f => Groups.SelectMany(g => g.Model.Entries).Where(e => e.FilePath == f).All(e => e.IsFromOlderGameVersion))
            .ToList();
        if (old.Count == 0)
        {
            _main.StatusMessage = L.T("No old error logs present.");
            return;
        }
        if (!await _dialogs.ConfirmAsync(L.T("Clean up old logs"),
                L.F("{0} log file(s) are from older game versions. They are moved to the backup (not deleted).", old.Count), L.T("Clean up")))
            return;

        using (var recorder = _main.Journal.Begin(L.F("{0} old error logs cleaned up", old.Count)))
            foreach (string file in old.Where(File.Exists))
                recorder.Delete(file);
        _main.History.Refresh(selectNewest: true);
        await RefreshAsync();
        _main.StatusMessage = L.F("{0} old logs cleaned up. {1}", old.Count, MainViewModel.UndoHint);
    }

    [RelayCommand]
    private void OpenLog()
    {
        string? file = SelectedGroup?.Model.Latest.FilePath;
        if (file is not null && File.Exists(file))
            Process.Start("explorer.exe", $"/select,\"{file}\"");
    }

    // --- 50/50 assistant -------------------------------------------------------------------------

    [ObservableProperty] private BisectState? bisect;
    [ObservableProperty] private string bisectProblem = string.Empty;

    public bool IsBisectIdle => Bisect is null;
    public bool IsBisectRunning => Bisect is { IsFinished: false };
    public bool IsBisectFinished => Bisect is { IsFinished: true };
    public string BisectProgress => Bisect is null ? string.Empty
        : Bisect.IsFinished
            ? L.F("Finished after {0} round(s).", Bisect.Round)
            : L.F("Round {0} · {1} suspects · about {2} round(s) to go", Bisect.Round, Bisect.Candidates.Count, Bisect.RemainingRounds);
    public string BisectInstruction => Bisect is null ? string.Empty
        : L.F("Half of the suspects ({0} test units) are now disabled. ", Bisect.DisabledForTest.Count) +
          L.F("Start the game, try to trigger the problem “{0}” and close the game again. Then answer here.", Bisect.Description);
    public IReadOnlyList<string> BisectResult => Bisect is { IsFinished: true } ? BisectSession.SuspectFiles(Bisect) : Array.Empty<string>();
    public IReadOnlyList<string> BisectLog => Bisect?.Log.AsEnumerable().Reverse().ToList() ?? new List<string>();

    partial void OnBisectChanged(BisectState? value)
    {
        OnPropertyChanged(nameof(IsBisectIdle));
        OnPropertyChanged(nameof(IsBisectRunning));
        OnPropertyChanged(nameof(IsBisectFinished));
        OnPropertyChanged(nameof(BisectProgress));
        OnPropertyChanged(nameof(BisectInstruction));
        OnPropertyChanged(nameof(BisectResult));
        OnPropertyChanged(nameof(BisectLog));
    }

    private void LoadBisect() => Bisect = _bisect.Load();

    [RelayCommand]
    private async Task StartBisectAsync()
    {
        if (_main.ModsPath is null || !await _main.EnsureGameClosedAsync())
            return;
        string problem = BisectProblem.Trim().Length > 0 ? BisectProblem.Trim() : L.T("the problem");
        int enabled = _main.CurrentMods.Sum(m => m.Files.Count(f => f.IsEnabled));
        if (!await _dialogs.ConfirmAsync(L.T("Start 50/50 test"),
                L.F("The test narrows down the cause of “{0}” among {1} enabled files.{2}{3}", problem, enabled, Environment.NewLine, Environment.NewLine) +
                L.T("In each round the tool disables half of the suspects. You start the game, check whether the problem still occurs and answer here. ") +
                L.T("After about ") + Math.Max(1, (int)Math.Ceiling(Math.Log2(Math.Max(2, enabled)))) + L.T(" rounds, the culprit is found. ") +
                L.T("At the end everything is enabled again. Progress is kept even after a restart."), L.T("Start")))
            return;

        using (var recorder = _main.Journal.Begin(L.F("50/50 test started: {0}", problem)))
            Bisect = _bisect.Start(_main.ModsPath, _main.CurrentMods, problem, recorder);
        _main.AfterChange();
        _main.StatusMessage = L.T("50/50 test running – now start the game and test.");
    }

    [RelayCommand]
    private Task AnswerStillThereAsync() => AnswerAsync(true);

    [RelayCommand]
    private Task AnswerGoneAsync() => AnswerAsync(false);

    private async Task AnswerAsync(bool stillThere)
    {
        if (Bisect is null || !await _main.EnsureGameClosedAsync())
            return;
        using (var recorder = _main.Journal.Begin(L.F("50/50 test round {0}: problem {1}", Bisect.Round, (stillThere ? L.T("still there") : L.T("gone")))))
            Bisect = _bisect.Answer(Bisect, stillThere, recorder);
        OnBisectChanged(Bisect);
        _main.AfterChange();
        _main.StatusMessage = Bisect.IsFinished
            ? L.T("50/50 test finished – see the result in the “Diagnostics” tab. All mods are enabled again.")
            : L.T("Next round prepared – test the game again.");
    }

    [RelayCommand]
    private async Task StopBisectAsync()
    {
        if (Bisect is null)
            return;
        if (Bisect.IsFinished)
        {
            _bisect.Discard();
            Bisect = null;
            return;
        }
        if (!await _dialogs.ConfirmAsync(L.T("Cancel 50/50 test"), L.T("Cancel the test and enable all mods the test disabled again?"), L.T("Cancel"), L.T("Keep testing")))
            return;
        using (var recorder = _main.Journal.Begin(L.T("50/50 test cancelled")))
            _bisect.Stop(Bisect, recorder);
        Bisect = null;
        _main.AfterChange();
    }

    /// <summary>Disables the file(s) the test identified and ends the test.</summary>
    [RelayCommand]
    private async Task DisableCulpritAsync()
    {
        if (Bisect is not { IsFinished: true } state || _main.ModsPath is null)
            return;
        var files = BisectSession.SuspectFiles(state);
        try
        {
            using (var recorder = _main.Journal.Begin(L.T("Culprit from 50/50 test disabled")))
            {
                foreach (string relative in files)
                {
                    string path = Path.Combine(_main.ModsPath, relative);
                    if (File.Exists(path))
                        recorder.Move(path, path + ModFileNaming.DisabledSuffix);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _main.StatusMessage = L.F("Error: {0}", ex.Message);
            _main.AfterChange();
            return;
        }
        _bisect.Discard();
        Bisect = null;
        _main.AfterChange();
        _main.StatusMessage = L.F("Culprit disabled ({0} file(s)). {1}", files.Count, MainViewModel.UndoHint);
    }
}

public sealed class ErrorGroupViewModel
{
    public ErrorGroupViewModel(ErrorLogGroup group) => Model = group;

    public ErrorLogGroup Model { get; }
    public string Category => Model.Category;
    public int Count => Model.Count;
    public bool IsOld => Model.Latest.IsFromOlderGameVersion;
    public string Headline => Model.Latest.Headline;
    // For crashes the headline already is the explanation; the protocol box shows only the raw report.
    public string Details => Model.Kind == ErrorLogKind.Crash && Model.Latest.Details.IndexOf(ErrorLogAnalyzer.CrashSeparator, StringComparison.Ordinal) is var i and >= 0
        ? Model.Latest.Details[(i + ErrorLogAnalyzer.CrashSeparator.Length)..]
        : Model.Latest.Details;
    public IReadOnlyList<ErrorSuspect> Suspects => Model.Latest.Suspects;
    public bool HasSuspects => Suspects.Count > 0;

    public string KindLabel => Model.Kind switch
    {
        ErrorLogKind.ScriptException => L.T("Script error"),
        ErrorLogKind.UiException => L.T("UI error"),
        ErrorLogKind.Crash => L.T("Crash"),
        _ => L.T("Mod report")
    };

    public string MetaLabel =>
        L.F("{0}× · last {1} · game version {2}", Count, Model.Latest.CreatedLocal?.ToString("g") ?? "?", Model.Latest.GameVersion ?? "?") +
        (IsOld ? L.T(" (older than installed)") : "");

    /// <summary>What the player can do, depending on what the analysis found.</summary>
    public string Advice
    {
        get
        {
            var latest = Model.Latest;
            if (latest.Suspects.Count > 0)
                return L.T("The error can be traced to an installed mod (below). Disable it and test, then check the creator for an update.");
            if (latest.MissingScripts.Count > 0)
                return L.F("The error comes from “{0}” – this mod is no longer installed. The error is probably resolved.", string.Join("“, „", latest.MissingScripts));
            if (IsOld)
                return L.T("The error comes from an older game version. If it no longer occurs, the log can be cleaned up.");
            return Model.Kind switch
            {
                ErrorLogKind.Crash => L.T("Crashes cannot be traced to a mod directly. The 50/50 test narrows down the culprit."),
                ErrorLogKind.UiException => L.T("UI errors are often caused by UI mods or CC with faulty catalog data. If it keeps happening, the 50/50 test helps."),
                _ => L.T("No mod is named in the error – it happens in the game code, possibly triggered by tuning or CC mods. The 50/50 test narrows it down.")
            };
        }
    }
}
