using Sims4ModManager.Core.Models;
using Sims4ModManager.Core.Persistence;

namespace Sims4ModManager.Core.Conflicts;

public enum ConflictDecisionKind
{
    /// <summary>The user reviewed the conflict group and chose to live with it.</summary>
    Dismissed,
    /// <summary>A resolution proposal for a file pair was applied.</summary>
    Applied
}

/// <summary>One remembered conflict decision (app state only - never touches mod files).</summary>
public sealed class ConflictDecision
{
    public ConflictDecisionKind Kind { get; set; }

    /// <summary>Stable key: group signature (<see cref="ConflictDecisionKind.Dismissed"/>) or proposal key (<see cref="ConflictDecisionKind.Applied"/>).</summary>
    public string Key { get; set; } = "";

    /// <summary>Human-readable description, kept so the decision can be listed even when the group no longer exists.</summary>
    public string Label { get; set; } = "";

    public DateTime DecidedUtc { get; set; }
}

/// <summary>
/// Remembers which conflict groups the user dismissed and which resolution proposals were applied, in
/// %AppData%\Sims4ModManager\conflict-decisions.json. Groups are keyed by the sorted set of involved mod
/// IDs (not by file dates or resource counts), so a dismissal survives rescans but automatically stops
/// matching - and the conflict resurfaces - when a mod joins or leaves the overlap.
/// </summary>
public sealed class ConflictDecisionStore
{
    private sealed class DecisionsFile
    {
        public List<ConflictDecision> Decisions { get; set; } = new();
    }

    private readonly string _path;
    private List<ConflictDecision>? _decisions;

    public ConflictDecisionStore(string? path = null)
    {
        _path = path ?? Path.Combine(AppPaths.Root, "conflict-decisions.json");
    }

    private List<ConflictDecision> Decisions =>
        _decisions ??= (JsonFile.TryRead<DecisionsFile>(_path)?.Decisions ?? new())
            .Where(d => d is not null && !string.IsNullOrEmpty(d.Key)).ToList();

    /// <summary>Stable identity of a conflict group: its sorted, case-insensitive set of mod IDs.</summary>
    public static string SignatureOf(ConflictGroup group) =>
        "mods:" + string.Join("|", group.Mods.Select(m => m.Id.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal));

    /// <summary>Stable identity of a proposal: kind, action and the kept/changed file (by mod ID + path inside the mod).</summary>
    public static string KeyOf(ResolutionProposal p) =>
        $"{p.Kind}|{p.Action}|{FileId(p.Keep)}|{FileId(p.Change)}";

    private static string FileId(ConflictSource s) =>
        (s.Mod.Id + "/" + s.File.RelativePathInMod).ToLowerInvariant();

    public IReadOnlyList<ConflictDecision> Dismissed => Decisions.Where(d => d.Kind == ConflictDecisionKind.Dismissed).ToList();
    public IReadOnlyList<ConflictDecision> Applied => Decisions.Where(d => d.Kind == ConflictDecisionKind.Applied).ToList();

    public bool IsDismissed(ConflictGroup group) => Has(ConflictDecisionKind.Dismissed, SignatureOf(group));
    public bool IsApplied(ResolutionProposal proposal) => Has(ConflictDecisionKind.Applied, KeyOf(proposal));

    private bool Has(ConflictDecisionKind kind, string key) =>
        Decisions.Any(d => d.Kind == kind && string.Equals(d.Key, key, StringComparison.Ordinal));

    /// <summary>Dismisses the group. Throws on write errors.</summary>
    public void Dismiss(ConflictGroup group) =>
        Add(ConflictDecisionKind.Dismissed, SignatureOf(group), string.Join(" ↔ ", group.Mods.Select(m => m.DisplayName)));

    /// <summary>Records that the proposal was applied, so it is not proposed again. Throws on write errors.</summary>
    public void RecordApplied(ResolutionProposal proposal) =>
        Add(ConflictDecisionKind.Applied, KeyOf(proposal), proposal.Title);

    /// <summary>Forgets a decision (restore a dismissed group / allow a proposal again). Returns false if unknown.</summary>
    public bool Forget(ConflictDecisionKind kind, string key)
    {
        int removed = Decisions.RemoveAll(d => d.Kind == kind && string.Equals(d.Key, key, StringComparison.Ordinal));
        if (removed == 0)
            return false;
        Save();
        return true;
    }

    private void Add(ConflictDecisionKind kind, string key, string label)
    {
        if (Has(kind, key))
            return;
        Decisions.Add(new ConflictDecision { Kind = kind, Key = key, Label = label, DecidedUtc = DateTime.UtcNow });
        Save();
    }

    private void Save() => JsonFile.WriteAtomic(_path, new DecisionsFile { Decisions = Decisions });

    /// <summary>Splits a report into the groups still needing attention and the dismissed ones.</summary>
    public (ConflictReport Visible, IReadOnlyList<ConflictGroup> Dismissed) Filter(ConflictReport report)
    {
        var dismissedSet = Decisions.Where(d => d.Kind == ConflictDecisionKind.Dismissed)
            .Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        if (dismissedSet.Count == 0)
            return (report, Array.Empty<ConflictGroup>());

        var visible = new List<ConflictGroup>();
        var dismissed = new List<ConflictGroup>();
        foreach (var g in report.Groups)
            (dismissedSet.Contains(SignatureOf(g)) ? dismissed : visible).Add(g);

        return (new ConflictReport
        {
            Groups = visible,
            UnreadableFiles = report.UnreadableFiles,
            IgnoredIdenticalCount = report.IgnoredIdenticalCount
        }, dismissed);
    }

    /// <summary>Drops proposals that were already applied once.</summary>
    public IReadOnlyList<ResolutionProposal> Filter(IEnumerable<ResolutionProposal> proposals)
    {
        var applied = Decisions.Where(d => d.Kind == ConflictDecisionKind.Applied)
            .Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        return applied.Count == 0 ? proposals.ToList() : proposals.Where(p => !applied.Contains(KeyOf(p))).ToList();
    }
}
