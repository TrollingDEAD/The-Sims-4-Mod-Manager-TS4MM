using Sims4ModManager.Core.Conflicts;
using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.App.ViewModels;

/// <summary>A conflict solution as shown in the conflict panel.</summary>
public sealed class ResolutionProposalViewModel
{
    public ResolutionProposalViewModel(ResolutionProposal proposal, IReadOnlyDictionary<string, int>? loadOrderRanks = null)
    {
        Model = proposal;

        // Override/script conflicts are exactly the two kinds ConflictResolver.IsSafe excludes from
        // auto-apply - the two where "which file actually wins" is a real judgment call, and where the
        // game's own "first loaded wins" rule can disagree with this proposal's file-date heuristic.
        if (loadOrderRanks is not null && proposal.Kind is ResolutionKind.Override or ResolutionKind.ScriptOverlap
            && loadOrderRanks.TryGetValue(proposal.Keep.File.AbsolutePath, out int keepRank)
            && loadOrderRanks.TryGetValue(proposal.Change.File.AbsolutePath, out int changeRank)
            && changeRank < keepRank)
        {
            LoadOrderNote = L.F("By the actual load order, {0} currently wins, not {1}.",
                ConflictResolver.Label(proposal.Change), ConflictResolver.Label(proposal.Keep));
        }
    }

    public ResolutionProposal Model { get; }

    /// <summary>Set when the game's real load order picks a different winner than this proposal's "Keep" file.</summary>
    public string? LoadOrderNote { get; }
    public bool HasLoadOrderNote => LoadOrderNote is not null;

    public string Title => Model.Title;
    public string Explanation => Model.Explanation;
    public string ActionLabel => Model.ActionLabel;
    public string KindLabel => FormatKind(Model.Kind);
    public bool IsRecommended => Model.IsRecommended;
    public bool IsSafe => Model.IsSafe;

    /// <summary>Rewrites a package (as opposed to only renaming a file).</summary>
    public bool EditsPackage => Model.Action == ResolutionAction.RemoveResources;

    public string BadgeLabel => IsSafe ? L.T("safe") : IsRecommended ? L.T("recommended") : L.T("Alternative");

    public string ActionTooltip => EditsPackage
        ? L.T("Rewrites the package without the contested resources. The original file is backed up first (history).")
        : L.T("Renames the file to .disabled – it is kept and can be enabled again at any time.");

    internal static string FormatKind(ResolutionKind kind) => kind switch
    {
        ResolutionKind.DuplicateFile => L.T("Files installed twice"),
        ResolutionKind.OlderVersion => L.T("Older versions"),
        ResolutionKind.QualityVariant => L.T("Non-HQ variants next to HQ"),
        ResolutionKind.ContainedInOtherFile => L.T("Already contained in MERGED sets"),
        ResolutionKind.ScriptOverlap => L.T("Script overlaps"),
        _ => L.T("Overrides")
    };
}
