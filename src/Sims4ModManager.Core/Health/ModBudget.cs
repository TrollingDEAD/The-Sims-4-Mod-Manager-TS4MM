using Sims4ModManager.Core.Localization;
using Sims4ModManager.Core.Models;
using Sims4ModManager.Core.Persistence;

namespace Sims4ModManager.Core.Health;

/// <summary>File counts the game has to scan at launch (enabled files only; disabled ones are renamed and skipped).</summary>
public readonly record struct ModFileCounts(int Packages, int Scripts, int Other)
{
    public int Total => Packages + Scripts + Other;
}

/// <summary>One recorded startup scan of the app: when, how many files, how long the app's own scan took.</summary>
public sealed class ScanSample
{
    public DateTime Utc { get; set; }
    public int FileCount { get; set; }
    public long ScanMs { get; set; }
}

/// <summary>Result of <see cref="ModBudget.AnalyzeTrend"/>.</summary>
public sealed record ScanTrend(long LastMs, double? AverageMs, int RunsInAverage, bool IsSustainedIncrease);

/// <summary>
/// "File-count budget" and scan-time trend. Community experience (and the app's own scan) is that the
/// game's launch time scales mainly with the NUMBER of files in the Mods folder rather than their
/// total size, so the count is the actionable number. The calculations are pure and deterministic.
/// </summary>
public static class ModBudget
{
    /// <summary>
    /// Warn above this many enabled files. A rule of thumb, not a hard limit: around 2,000 files
    /// players commonly start to report noticeably longer game loading; merging (or removing unused CC) helps.
    /// </summary>
    public const int WarnFileCount = 2000;

    /// <summary>A rise counts as a "sudden jump" if it is at least this many files...</summary>
    public const int JumpMinFiles = 200;

    /// <summary>...and at least this fraction of the previous count (so 200 files on a 5,000-file folder is noise).</summary>
    public const double JumpMinRatio = 0.10;

    /// <summary>More active script mods than this lengthens startup (each is loaded into memory and run by the game's Python); heuristic.</summary>
    public const int ScriptHeadsUpCount = 30;

    /// <summary>Samples kept in the history file.</summary>
    public const int MaxHistory = 30;

    /// <summary>Earlier runs that form the "average" in the trend.</summary>
    public const int TrendWindow = 10;

    /// <summary>Sustained increase: both of the last two runs exceed the baseline by this factor...</summary>
    public const double TrendFactor = 1.5;

    /// <summary>...and by at least this many milliseconds (ignores 20 ms -> 40 ms noise).</summary>
    public const long TrendMinDeltaMs = 500;

    /// <summary>Minimum number of earlier runs needed before a sustained increase is reported.</summary>
    public const int TrendMinBaseline = 3;

    public static ModFileCounts Count(IEnumerable<ModEntry> mods)
    {
        int packages = 0, scripts = 0, other = 0;
        foreach (var file in mods.SelectMany(m => m.Files).Where(f => f.IsEnabled))
        {
            switch (file.Kind)
            {
                case ModFileKind.Package: packages++; break;
                case ModFileKind.Script: scripts++; break;
                default: other++; break;
            }
        }
        return new ModFileCounts(packages, scripts, other);
    }

    public static bool IsOverBudget(int totalFiles) => totalFiles > WarnFileCount;

    public static bool IsSuddenJump(int previousCount, int currentCount)
    {
        int delta = currentCount - previousCount;
        return delta >= JumpMinFiles && delta >= previousCount * JumpMinRatio;
    }

    /// <summary>Non-blocking pre-launch note, or null if there are no active scripts.</summary>
    public static string? ScriptHeadsUp(int activeScripts)
    {
        if (activeScripts <= 0)
            return null;
        string text = L.F("{0} script mod(s) active.", activeScripts);
        if (activeScripts > ScriptHeadsUpCount)
            text += " " + L.T("Many script mods lengthen the game's startup.");
        return text;
    }

    /// <summary>Health findings for the file budget; <paramref name="previousRun"/> is the last sample recorded by an earlier app run.</summary>
    public static IReadOnlyList<HealthIssue> Inspect(ModFileCounts counts, ScanSample? previousRun, IReadOnlyList<ScanSample>? history = null)
    {
        var issues = new List<HealthIssue>();
        int total = counts.Total;

        bool over = IsOverBudget(total);
        bool jump = previousRun is not null && IsSuddenJump(previousRun.FileCount, total);
        if (over || jump)
        {
            string title = over
                ? L.F("{0} files in the Mods folder", total)
                : L.F("{0} more files in the Mods folder", total - previousRun!.FileCount);
            string description = L.F("The game scans every file in the Mods folder at start ({0} packages, {1} scripts, {2} other), so the file count – not the data size – mostly decides how long loading takes. ",
                                     counts.Packages, counts.Scripts, counts.Other);
            if (over)
                description += L.F("Above about {0} files loading usually gets noticeably slower. ", WarnFileCount);
            if (jump)
                description += L.F("Since the last time the app ran, {0} files were added ({1} → {2}) – a likely cause if loading got slower recently. ",
                                   total - previousRun!.FileCount, previousRun.FileCount, total);
            description += L.T("Merging packages or removing unused CC reduces the count.");
            issues.Add(new HealthIssue
            {
                Id = "file-budget",
                Category = L.T("Performance"),
                Severity = HealthSeverity.Warning,
                Title = title,
                Description = description
            });
        }

        if (history is { Count: > 0 } && AnalyzeTrend(history) is { IsSustainedIncrease: true } trend)
            issues.Add(new HealthIssue
            {
                Id = "scan-time-trend",
                Category = L.T("Performance"),
                Severity = HealthSeverity.Info,
                Title = L.T("Mod scan is getting slower"),
                Description = DescribeTrend(trend) + " " +
                              L.T("The last runs were clearly slower than before; more files, a busy disk or antivirus scanning the Mods folder are the usual reasons.")
            });
        return issues;
    }

    /// <summary>Compares the newest sample with the average of up to <see cref="TrendWindow"/> earlier ones. Null for an empty history.</summary>
    public static ScanTrend? AnalyzeTrend(IReadOnlyList<ScanSample> history)
    {
        if (history.Count == 0)
            return null;
        var last = history[^1];
        var earlier = history.Take(history.Count - 1).TakeLast(TrendWindow).ToList();
        double? average = earlier.Count == 0 ? null : earlier.Average(s => (double)s.ScanMs);

        bool sustained = false;
        if (history.Count >= 2)
        {
            // Baseline excludes the newest two runs so a slowdown does not hide in its own average.
            var baseline = history.Take(history.Count - 2).TakeLast(TrendWindow).ToList();
            if (baseline.Count >= TrendMinBaseline)
            {
                double avg = baseline.Average(s => (double)s.ScanMs);
                bool Slow(ScanSample s) => s.ScanMs >= avg * TrendFactor && s.ScanMs - avg >= TrendMinDeltaMs;
                sustained = Slow(last) && Slow(history[^2]);
            }
        }
        return new ScanTrend(last.ScanMs, average, earlier.Count, sustained);
    }

    public static string DescribeTrend(ScanTrend trend)
    {
        string last = FormatSeconds(trend.LastMs);
        return trend.AverageMs is { } avg
            ? L.F("Last scan {0}, was {1} on average over the last {2} runs.", last, FormatSeconds(avg), trend.RunsInAverage)
            : L.F("Last scan {0}.", last);
    }

    private static string FormatSeconds(double ms) => (ms / 1000.0).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " s";
}

/// <summary>Capped scan history in %AppData%\Sims4ModManager\scan-history.json; a missing or corrupt file reads as empty.</summary>
public sealed class ScanHistoryStore
{
    private sealed class HistoryFile
    {
        public List<ScanSample> Samples { get; set; } = new();
    }

    private readonly string _path;

    public ScanHistoryStore(string? path = null)
    {
        _path = path ?? Path.Combine(AppPaths.Root, "scan-history.json");
    }

    public IReadOnlyList<ScanSample> Load() => JsonFile.TryRead<HistoryFile>(_path)?.Samples ?? new List<ScanSample>();

    /// <summary>Appends the sample (oldest dropped beyond <see cref="ModBudget.MaxHistory"/>) and returns the sample that was newest before it, or null.</summary>
    public ScanSample? Record(ScanSample sample)
    {
        var list = Load().ToList();
        var previous = list.Count > 0 ? list[^1] : null;
        list.Add(sample);
        if (list.Count > ModBudget.MaxHistory)
            list.RemoveRange(0, list.Count - ModBudget.MaxHistory);
        JsonFile.WriteAtomic(_path, new HistoryFile { Samples = list });
        return previous;
    }
}
