using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.App.ViewModels;

/// <summary>
/// First-start assistant: language, Mods folder (incl. OneDrive warning), the game's mod switches,
/// a first backup and an overview of the health check - each step reuses the regular tabs' logic.
/// </summary>
public partial class SetupViewModel : ObservableObject
{
    public SetupViewModel(MainViewModel main)
    {
        Main = main;
        isEnglish = !L.IsGerman;
    }

    public MainViewModel Main { get; }
    public HealthViewModel Health => Main.Health;
    public SavesViewModel Saves => Main.Saves;

    [ObservableProperty] private bool isEnglish;

    public bool LanguageChanged => IsEnglish == L.IsGerman;

    partial void OnIsEnglishChanged(bool value) => OnPropertyChanged(nameof(LanguageChanged));

    public string FolderHint => Main.ModsPath switch
    {
        null => L.T("No Mods folder found. Please start the game once or choose the folder manually."),
        { } path when path.Contains("OneDrive", StringComparison.OrdinalIgnoreCase) =>
            L.T("Warning: the folder is in OneDrive. Syncing can lock mods or keep them online only – best exclude “Documents” from the OneDrive backup."),
        _ => L.T("Folder found.")
    };

    public bool FolderOk => Main.ModsPath is not null && !Main.ModsPath.Contains("OneDrive", StringComparison.OrdinalIgnoreCase);

    /// <summary>Asks the window to close.</summary>
    public event Action? CloseRequested;

    public void RefreshFolder()
    {
        OnPropertyChanged(nameof(FolderHint));
        OnPropertyChanged(nameof(FolderOk));
    }

    [RelayCommand]
    private void DetectFolder()
    {
        Main.DetectModsFolderCommand.Execute(null);
        RefreshFolder();
    }

    [RelayCommand]
    private void ChooseFolder()
    {
        string? folder = Main.Dialogs.PickFolder(L.T("Select Mods folder"));
        if (folder is null)
            return;
        Main.SetModsPath(folder);
        RefreshFolder();
    }

    [RelayCommand]
    private void Finish()
    {
        Main.Settings.TryUpdate(s =>
        {
            s.SetupCompleted = true;
            s.Language = IsEnglish ? L.English : L.German;
        });
        CloseRequested?.Invoke();
        if (LanguageChanged)
        {
            if (Environment.ProcessPath is { } exe)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
            System.Windows.Application.Current.Shutdown();
        }
    }

    [RelayCommand]
    private void ShowOverview()
    {
        Main.SelectedTabIndex = MainViewModel.TabOverview;
        FinishCommand.Execute(null);
    }
}
