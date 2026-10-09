using Sims4ModManager.Core.Health;
using Sims4ModManager.Core.Models;

namespace Sims4ModManager.Core.Tests;

public class ModBudgetTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ts4mm-budget-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private static ModFileInfo F(ModFileKind kind, bool enabled = true) => new()
    {
        AbsolutePath = "x", RelativePathInMod = "x", Kind = kind, IsEnabled = enabled, SizeBytes = 1
    };

    private static ModEntry Mod(params ModFileInfo[] files) => new()
    {
        Id = "m", DisplayName = "m", AbsolutePath = "m", IsFolder = true, Files = files, LastModifiedUtc = DateTime.UtcNow
    };

    private static ScanSample S(long ms, int files = 100) => new() { Utc = DateTime.UtcNow, FileCount = files, ScanMs = ms };

    private static List<ScanSample> Runs(params long[] ms) => ms.Select(m => S(m)).ToList();

    [Fact]
    public void CountIgnoresDisabledFilesAndSplitsByKind()
    {
        var counts = ModBudget.Count(new[]
        {
            Mod(F(ModFileKind.Package), F(ModFileKind.Package), F(ModFileKind.Script), F(ModFileKind.Other)),
            Mod(F(ModFileKind.Package, enabled: false), F(ModFileKind.Script, enabled: false))
        });
        Assert.Equal(new ModFileCounts(2, 1, 1), counts);
        Assert.Equal(4, counts.Total);
    }

    [Fact]
    public void BudgetThresholdBoundaryIsExclusive()
    {
        Assert.False(ModBudget.IsOverBudget(ModBudget.WarnFileCount));
        Assert.True(ModBudget.IsOverBudget(ModBudget.WarnFileCount + 1));
    }

    [Theory]
    [InlineData(1000, 1199, false)] // below the absolute minimum
    [InlineData(1000, 1200, true)]  // 200 files and 20 %
    [InlineData(5000, 5200, false)] // 200 files but only 4 %
    [InlineData(5000, 5500, true)]  // exactly 10 %
    [InlineData(5000, 5499, false)]
    [InlineData(1000, 500, false)]  // decreases never count
    public void SuddenJumpBoundaries(int before, int now, bool expected) =>
        Assert.Equal(expected, ModBudget.IsSuddenJump(before, now));

    [Fact]
    public void InspectIsQuietWhenUnderBudgetWithoutJump()
    {
        Assert.Empty(ModBudget.Inspect(new ModFileCounts(500, 10, 0), S(100, 480)));
    }

    [Fact]
    public void InspectFlagsOverBudgetAndJump()
    {
        var over = Assert.Single(ModBudget.Inspect(new ModFileCounts(ModBudget.WarnFileCount + 1, 0, 0), null));
        Assert.Equal("file-budget", over.Id);
        Assert.Equal(HealthSeverity.Warning, over.Severity);

        var jump = Assert.Single(ModBudget.Inspect(new ModFileCounts(1500, 0, 0), S(100, 1000)));
        Assert.Equal("file-budget", jump.Id);
        Assert.Contains("500", jump.Description);
    }

    [Fact]
    public void ScriptHeadsUpOnlyAddsWarningAboveThreshold()
    {
        Assert.Null(ModBudget.ScriptHeadsUp(0));
        string few = ModBudget.ScriptHeadsUp(ModBudget.ScriptHeadsUpCount)!;
        string many = ModBudget.ScriptHeadsUp(ModBudget.ScriptHeadsUpCount + 1)!;
        Assert.Contains(ModBudget.ScriptHeadsUpCount.ToString(), few);
        Assert.True(many.Length > few.Length - 5 && many.Contains("startup"));
        Assert.DoesNotContain("startup", few);
    }

    [Fact]
    public void TrendAveragesUpToTenEarlierRuns()
    {
        var history = Runs(Enumerable.Repeat(9999L, 5).Concat(Enumerable.Repeat(1000L, 10)).Append(2000L).ToArray());
        var trend = ModBudget.AnalyzeTrend(history)!;
        Assert.Equal(2000, trend.LastMs);
        Assert.Equal(10, trend.RunsInAverage);
        Assert.Equal(1000.0, trend.AverageMs);
    }

    [Fact]
    public void TrendHandlesEmptyAndSingleRun()
    {
        Assert.Null(ModBudget.AnalyzeTrend(new List<ScanSample>()));
        var single = ModBudget.AnalyzeTrend(Runs(800))!;
        Assert.Null(single.AverageMs);
        Assert.False(single.IsSustainedIncrease);
    }

    [Fact]
    public void SustainedIncreaseNeedsTwoSlowRunsAndABaseline()
    {
        Assert.True(ModBudget.AnalyzeTrend(Runs(800, 800, 800, 2000, 2200))!.IsSustainedIncrease);
        Assert.False(ModBudget.AnalyzeTrend(Runs(800, 800, 800, 800, 2200))!.IsSustainedIncrease); // single spike
        Assert.False(ModBudget.AnalyzeTrend(Runs(800, 800, 2000, 2200))!.IsSustainedIncrease);     // baseline too short
    }

    [Fact]
    public void SmallAbsoluteIncreasesAreIgnored()
    {
        // 3x slower but only +40 ms: noise, not a finding.
        Assert.False(ModBudget.AnalyzeTrend(Runs(20, 20, 20, 60, 60))!.IsSustainedIncrease);
        Assert.Empty(ModBudget.Inspect(new ModFileCounts(10, 0, 0), null, Runs(20, 20, 20, 60, 60)));
    }

    [Fact]
    public void InspectRaisesTrendIssueForSustainedIncrease()
    {
        var issue = Assert.Single(ModBudget.Inspect(new ModFileCounts(10, 0, 0), null, Runs(800, 800, 800, 2000, 2200)));
        Assert.Equal("scan-time-trend", issue.Id);
    }

    [Fact]
    public void DescribeTrendMentionsLastAndAverage()
    {
        string text = ModBudget.DescribeTrend(ModBudget.AnalyzeTrend(Runs(1000, 1000, 1500))!);
        Assert.Matches("1[.,]5 s", text);
        Assert.Matches("1[.,]0 s", text);
        Assert.Contains("2", text);
    }

    [Fact]
    public void HistoryRoundTripsAndReturnsPreviousSample()
    {
        var store = new ScanHistoryStore(Path.Combine(_dir, "h.json"));
        Assert.Empty(store.Load());
        Assert.Null(store.Record(S(100, 10)));
        var previous = store.Record(S(200, 20));
        Assert.Equal(10, previous!.FileCount);
        var loaded = store.Load();
        Assert.Equal(new long[] { 100, 200 }, loaded.Select(s => s.ScanMs));
        Assert.Equal(20, loaded[1].FileCount);
    }

    [Fact]
    public void HistoryIsCapped()
    {
        var store = new ScanHistoryStore(Path.Combine(_dir, "h.json"));
        for (int i = 0; i < ModBudget.MaxHistory + 5; i++)
            store.Record(S(i));
        var loaded = store.Load();
        Assert.Equal(ModBudget.MaxHistory, loaded.Count);
        Assert.Equal(5, loaded[0].ScanMs);
        Assert.Equal(ModBudget.MaxHistory + 4, loaded[^1].ScanMs);
    }

    [Fact]
    public void CorruptHistoryReadsAsEmptyAndRecoversOnNextRecord()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "h.json");
        File.WriteAllText(path, "{ not json");
        var store = new ScanHistoryStore(path);
        Assert.Empty(store.Load());
        Assert.Null(store.Record(S(5)));
        Assert.Single(store.Load());
    }
}
