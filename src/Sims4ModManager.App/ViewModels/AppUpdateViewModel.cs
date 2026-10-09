using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sims4ModManager.Core.Localization;
using Velopack;
using Velopack.Sources;

namespace Sims4ModManager.App.ViewModels;

/// <summary>
/// Checks GitHub Releases for a newer app version and installs it in place (Velopack). Silently does
/// nothing outside an installed (Velopack) build, e.g. when running via "dotnet run" during development.
/// </summary>
public partial class AppUpdateViewModel : ObservableObject
{
    private const string RepoUrl = "https://github.com/TrollingDEAD/The-Sims-4-Mod-Manager-TS4MM";

    private readonly MainViewModel _main;
    private UpdateManager _manager;
    private UpdateInfo? _pending;

    public AppUpdateViewModel(MainViewModel main)
    {
        _main = main;
        includePrereleases = main.Settings.Load().IncludePrereleaseUpdates;
        _manager = new UpdateManager(new GithubSource(RepoUrl, null, prerelease: includePrereleases));
    }

    /// <summary>Include pre-release (beta) builds when checking for an app update; persisted, no restart needed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NextChannelLabel), nameof(ChannelToggleTooltip))]
    private bool includePrereleases;

    /// <summary>Label of the channel toggle button: the channel clicking it switches <em>to</em>.</summary>
    public string NextChannelLabel => IncludePrereleases ? L.T("Stable") : L.T("Beta");

    public string ChannelToggleTooltip => IncludePrereleases
        ? L.T("Beta updates (pre-releases) are on. Click to switch to stable updates.")
        : L.T("Stable updates are on. Click to also receive beta updates (pre-releases).");

    partial void OnIncludePrereleasesChanged(bool value)
    {
        _main.Settings.TryUpdate(s => s.IncludePrereleaseUpdates = value);
        _manager = new UpdateManager(new GithubSource(RepoUrl, null, prerelease: value));
        _pending = null;
        IsAvailable = false;
        IsReadyToInstall = false;
        LatestVersion = null;
        _ = CheckAsync();
    }

    /// <summary>The channel cannot change while an update downloads (the pending update belongs to the old channel).</summary>
    [RelayCommand(CanExecute = nameof(CanRunAction))]
    private void ToggleChannel()
    {
        if (!IsDownloading)
            IncludePrereleases = !IncludePrereleases;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionLabel))]
    private bool isAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionLabel))]
    [NotifyCanExecuteChangedFor(nameof(RunActionCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleChannelCommand))]
    private bool isDownloading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionLabel))]
    private bool isReadyToInstall;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionLabel))]
    private string? latestVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionLabel))]
    private int downloadProgress;

    /// <summary>Label of the title-bar update button; its meaning depends on the current step.</summary>
    public string ActionLabel =>
        IsReadyToInstall ? L.T("Restart & install")
        : IsDownloading ? L.F("Downloading … {0}%", DownloadProgress)
        : L.F("Update {0} available", LatestVersion);

    /// <summary>Checks for an update in the background; call once shortly after startup.</summary>
    public async Task CheckAsync()
    {
        var manager = _manager;
        if (!manager.IsInstalled)
            return;
        UpdateInfo? found;
        try
        {
            found = await manager.CheckForUpdatesAsync();
        }
        catch (Exception ex)
        {
            // Fire-and-forget caller: nothing may escape as an unobserved exception.
            App.Log(ex);
            return;
        }
        if (!ReferenceEquals(manager, _manager) || IsDownloading)
            return; // the channel changed meanwhile: this result belongs to the old channel
        _pending = found;
        if (_pending is null)
            return;
        LatestVersion = "v" + _pending.TargetFullRelease.Version;
        IsAvailable = true;
        _main.ShowToast(L.F("Update {0} available.", LatestVersion), ToastKind.Info);
    }

    /// <summary>Downloads the pending update, then (once clicked again) applies it and restarts.</summary>
    [RelayCommand(CanExecute = nameof(CanRunAction))]
    private async Task RunActionAsync()
    {
        if (_pending is null)
            return;
        if (IsReadyToInstall)
        {
            _manager.ApplyUpdatesAndRestart(_pending.TargetFullRelease);
            return;
        }

        IsDownloading = true;
        try
        {
            var manager = _manager;
            var pending = _pending;
            await manager.DownloadUpdatesAsync(pending, p => DownloadProgress = p);
            IsReadyToInstall = ReferenceEquals(manager, _manager) && ReferenceEquals(pending, _pending);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            _main.StatusMessage = L.T("The update could not be downloaded.");
        }
        finally
        {
            IsDownloading = false;
        }
    }

    private bool CanRunAction() => !IsDownloading;
}
