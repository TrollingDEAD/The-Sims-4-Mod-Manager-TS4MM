using Sims4ModManager.Core.Conflicts;
using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.App.ViewModels;

/// <summary>A remembered conflict decision (dismissed group or already-applied proposal) that can be restored.</summary>
public sealed class DismissedConflictViewModel
{
    public DismissedConflictViewModel(ConflictDecisionKind kind, string key, string label)
    {
        Kind = kind;
        Key = key;
        Label = kind == ConflictDecisionKind.Applied ? L.F("Resolved: {0}", label) : label;
    }

    public ConflictDecisionKind Kind { get; }
    public string Key { get; }
    public string Label { get; }
}
