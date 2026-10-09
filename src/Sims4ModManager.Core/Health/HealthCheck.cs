using Sims4ModManager.Core.Game;
using Sims4ModManager.Core.Models;
using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.Core.Health;

public sealed class HealthReport
{
    public required IReadOnlyList<HealthIssue> Issues { get; init; }
    public required string? GameVersion { get; init; }
    public required PatchInfo? Patch { get; init; }
    public required IReadOnlyList<AtRiskFile> AtRiskAfterPatch { get; init; }
    public required GameOptions? Options { get; init; }
    public required CacheStatus? Cache { get; init; }
    public required bool GameRunning { get; init; }

    public int ErrorCount => Issues.Count(i => i.Severity == HealthSeverity.Error);
    public int WarningCount => Issues.Count(i => i.Severity == HealthSeverity.Warning);
    public int FixableCount => Issues.Count(i => i.CanFix);
}

/// <summary>
/// Runs every check (game settings, patch, cache, OneDrive, folder rules) and returns the findings
/// ordered by severity - the data behind the "Overview" page.
/// </summary>
public static class HealthCheck
{
    /// <summary>Key identifying a script file for the "trusted" list (name + size: a changed file loses the trust).</summary>
    public static string TrustKey(ModFileInfo file) =>
        $"{ModFileNaming.GetEffectiveFileName(Path.GetFileName(file.AbsolutePath))}|{file.SizeBytes}";

    public static HealthReport Run(string modsPath, IReadOnlyList<ModEntry> mods, string? lastSeenGameVersion,
        IReadOnlyCollection<string>? trustedScripts = null, Action<string>? trustScript = null,
        ScanSample? previousRun = null, IReadOnlyList<ScanSample>? scanHistory = null)
    {
        var issues = new List<HealthIssue>();
        string? dataFolder = ModsFolderLocator.TryGetGameDataFolder(modsPath)?.Path;
        bool running = GameInfo.IsGameRunning();

        GameOptions? options = null;
        PatchInfo? patch = null;
        IReadOnlyList<AtRiskFile> atRisk = Array.Empty<AtRiskFile>();
        CacheStatus? cache = null;

        if (running)
            issues.Add(new HealthIssue
            {
                Id = "game-running",
                Category = L.T("Game"),
                Severity = HealthSeverity.Warning,
                Title = L.T("The Sims 4 is running right now"),
                Description = L.T("Changes to mods only take effect after restarting the game and fail for files that are open. ") +
                              L.T("Best close the game first.")
            });

        if (dataFolder is not null)
        {
            options = GameOptions.TryLoad(dataFolder);
            if (options is not null)
                issues.AddRange(CheckOptions(dataFolder, options, mods));

            patch = PatchTracker.Check(dataFolder, lastSeenGameVersion);
            if (patch?.UpdatedUtc is { } updated)
            {
                atRisk = PatchTracker.FindAtRisk(mods, updated);
                if (atRisk.Count > 0 && patch.IsNewSinceLastCheck)
                    issues.Add(PatchIssue(patch, atRisk));
            }

            cache = CacheCleaner.GetStatus(dataFolder, mods);
            if (cache.IsStale && !running)
            {
                string folder = dataFolder;
                issues.Add(new HealthIssue
                {
                    Id = "cache-stale",
                    Category = L.T("Game"),
                    Severity = HealthSeverity.Info,
                    Title = L.T("Game cache outdated"),
                    Description = L.T("Mods have changed since the cache was last cleared. Old thumbnails or missing CC in the game ") +
                                  L.T("can be fixed by clearing it – the game rebuilds the cache at the next start."),
                    FixLabel = L.T("Clear cache"),
                    IsSafeToFixInBulk = true,
                    Fix = r => HealthFixResult.From(CacheCleaner.Clear(folder, r), new List<string>())
                });
            }

            issues.AddRange(OneDriveCheck.Inspect(dataFolder, modsPath));
        }

        issues.AddRange(ModFolderHealth.Inspect(modsPath));
        issues.AddRange(ModBudget.Inspect(ModBudget.Count(mods), previousRun, scanHistory));
        issues.AddRange(CheckDependencies(mods));
        issues.AddRange(CheckScripts(mods, trustedScripts ?? Array.Empty<string>(), trustScript));

        return new HealthReport
        {
            Issues = issues.OrderByDescending(i => i.Severity).ToList(),
            GameVersion = patch?.CurrentVersion,
            Patch = patch,
            AtRiskAfterPatch = atRisk,
            Options = options,
            Cache = cache,
            GameRunning = running
        };
    }

    private static IEnumerable<HealthIssue> CheckOptions(string dataFolder, GameOptions options, IReadOnlyList<ModEntry> mods)
    {
        if (options.ModsEnabled == false)
            yield return new HealthIssue
            {
                Id = "mods-disabled-in-game",
                Category = L.T("Game"),
                Severity = HealthSeverity.Error,
                Title = L.T("Mods are turned off in the game"),
                Description = L.T("“Enable Custom Content and Mods” is turned off in the game options – this often happens after updates. ") +
                              L.T("No mods and no CC are loaded."),
                FixLabel = L.T("Turn on in game"),
                IsSafeToFixInBulk = true,
                Fix = r => SetOption(dataFolder, GameOptions.ModsDisabledKey, false, r)
            };

        bool hasScripts = mods.Any(m => m.Files.Any(f => f.IsEnabled && f.Kind == ModFileKind.Script));
        if (options.ScriptModsEnabled == false && hasScripts)
            yield return new HealthIssue
            {
                Id = "script-mods-disabled-in-game",
                Category = L.T("Game"),
                Severity = HealthSeverity.Error,
                Title = L.T("Script mods are turned off in the game"),
                Description = L.T("“Script mods allowed” is off although script mods are installed – e.g. MC Command Center or WickedWhims don't work like this."),
                FixLabel = L.T("Allow script mods"),
                IsSafeToFixInBulk = true,
                Fix = r => SetOption(dataFolder, GameOptions.ScriptModsEnabledKey, true, r)
            };

        if (options.ShowModListAtStartup == true)
            yield return new HealthIssue
            {
                Id = "mod-list-at-startup",
                Category = L.T("Game"),
                Severity = HealthSeverity.Info,
                Title = L.T("CC list at game start"),
                Description = L.T("The game shows the list of all mods at start. With many mods this noticeably slows down the start."),
                FixLabel = L.T("Turn list off"),
                IsSafeToFixInBulk = true,
                Fix = r => SetOption(dataFolder, GameOptions.ShowModListKey, false, r)
            };
    }

    private static IEnumerable<HealthIssue> CheckDependencies(IReadOnlyList<ModEntry> mods)
    {
        foreach (var problem in Diagnostics.DependencyChecker.Check(mods))
        {
            string names = string.Join(", ", problem.DependentMods.Take(3).Select(m => m.DisplayName)) + (problem.DependentMods.Count > 3 ? " …" : "");
            bool missing = problem.State == Diagnostics.DependencyState.Missing;
            var library = problem.LibraryMod;
            yield return new HealthIssue
            {
                Id = "dependency-" + problem.Library.ModulePrefix,
                Category = L.T("Dependencies"),
                Severity = HealthSeverity.Error,
                Title = missing ? L.F("“{0}” missing", problem.Library.Name) : L.F("“{0}” is disabled", problem.Library.Name),
                Description = L.F("{0} mod(s) need {1} and don't work without it ({2}). ", problem.DependentMods.Count, problem.Library.Name, names) +
                              (missing ? L.F("Please download – {0}.", problem.Library.DownloadHint) : L.T("The library is installed but turned off.")),
                Paths = problem.Dependents.Select(f => f.AbsolutePath).ToList(),
                FixLabel = missing ? null : L.T("Enable library"),
                IsSafeToFixInBulk = !missing,
                Fix = missing || library is null ? null : r =>
                {
                    var result = ModToggleService.SetEnabled(library, true, r);
                    return HealthFixResult.From(result.Success ? 1 : 0, result.Failures.Select(f => f.Message).ToList());
                }
            };
        }
    }

    private static IEnumerable<HealthIssue> CheckScripts(IReadOnlyList<ModEntry> mods, IReadOnlyCollection<string> trusted, Action<string>? trustScript)
    {
        foreach (var result in Diagnostics.ScriptSafetyScanner.Scan(mods))
        {
            string key = TrustKey(result.File);
            if (trusted.Contains(key))
                continue;

            bool dangerous = result.HighestRisk == Diagnostics.ScriptRisk.Dangerous;
            var file = result.File;
            yield return new HealthIssue
            {
                Id = "script-safety-" + key,
                Category = L.T("Security"),
                Severity = dangerous ? HealthSeverity.Error : HealthSeverity.Info,
                Title = dangerous
                    ? L.F("Possible malicious code in “{0}”", Path.GetFileName(file.AbsolutePath))
                    : L.F("Script mod with system access: “{0}”", Path.GetFileName(file.AbsolutePath)),
                Description = L.F("The script mod {0}. ", string.Join(", ", result.Findings.Select(f => f.Description))) +
                              (dangerous
                                  ? L.T("This is unusual for Sims mods. Only keep it if it definitely comes from an official page of the creator.")
                                  : L.T("Well-known mods by big creators sometimes do this (e.g. for update checks). If the mod comes from a trustworthy source, it can be marked as trusted.")),
                Paths = new[] { file.AbsolutePath },
                FixLabel = dangerous ? L.T("Disable") : (trustScript is null ? null : L.T("Trust")),
                Fix = dangerous
                    ? r =>
                    {
                        var toggle = ModToggleService.SetFileEnabled(file, false, r);
                        return HealthFixResult.From(toggle.Success ? 1 : 0, toggle.Failures.Select(f => f.Message).ToList());
                    }
                    : trustScript is null ? null : _ =>
                    {
                        trustScript(key);
                        return HealthFixResult.From(1, new List<string>());
                    }
            };
        }
    }

    private static HealthFixResult SetOption(string dataFolder, string key, bool value, Backup.ChangeRecorder recorder)
    {
        if (GameInfo.IsGameRunning())
            return HealthFixResult.From(0, new List<string> { L.T("The Sims 4 is running – please close the game first, otherwise it overwrites the setting.") });

        // modsdisabled is inverted; the other keys are stored as-is.
        GameOptions.Update(dataFolder, new Dictionary<string, bool> { [key] = value }, recorder);
        return HealthFixResult.From(1, new List<string>());
    }

    private static HealthIssue PatchIssue(PatchInfo patch, IReadOnlyList<AtRiskFile> atRisk) => new()
    {
        Id = "patch-at-risk",
        Category = L.T("Update"),
        Severity = HealthSeverity.Warning,
        Title = L.F("Game update to {0} – {1} mod file(s) at risk", GameInfo.ShortVersion(patch.CurrentVersion), atRisk.Count),
        Description = L.F("The game was updated{0}. ", (patch.PreviousVersion is null ? "" : L.F(" by {0}", GameInfo.ShortVersion(patch.PreviousVersion)))) +
                      L.T("Script mods and mods that change game logic are often broken after updates until their creators update them. ") +
                      L.T("“Safe mode” disables them until updates are available; regular CC stays enabled."),
        Paths = atRisk.Select(a => a.File.AbsolutePath).ToList(),
        FixLabel = L.T("Safe mode"),
        Fix = r =>
        {
            int count = 0;
            var errors = new List<string>();
            foreach (var file in atRisk.Select(a => a.File))
            {
                var result = ModToggleService.SetFileEnabled(file, false, r);
                if (result.Success) count++;
                else errors.AddRange(result.Failures.Select(f => f.Message));
            }
            return HealthFixResult.From(count, errors);
        }
    };
}
