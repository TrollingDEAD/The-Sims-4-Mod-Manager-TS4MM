using Sims4ModManager.Core.Conflicts;
using Sims4ModManager.Core.Models;

namespace Sims4ModManager.Core.Tests;

public class ConflictDecisionStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "S4MM_Decisions_" + Guid.NewGuid() + ".json");

    public void Dispose()
    {
        foreach (var f in new[] { _path, _path + ".bak" })
            if (File.Exists(f)) File.Delete(f);
    }

    private static ModFileInfo File_(string name) => new()
    {
        AbsolutePath = "C:/Mods/" + name,
        RelativePathInMod = name,
        Kind = ModFileKind.Package,
        IsEnabled = true,
        SizeBytes = 0
    };

    private static ModEntry Mod(string name, DateTime? modified = null) => new()
    {
        Id = name.ToLowerInvariant(),
        DisplayName = name,
        AbsolutePath = "C:/Mods/" + name,
        IsFolder = false,
        Files = new[] { File_(name + ".package") },
        LastModifiedUtc = modified ?? DateTime.UtcNow
    };

    private static ConflictGroup Group(params ModEntry[] mods) => new()
    {
        Mods = mods,
        Items = new[]
        {
            new ConflictItem
            {
                Kind = ConflictItemKind.Resource, Key = new ResourceKey(1, 2, 3), TypeName = "t",
                Severity = ConflictSeverity.Low,
                Sources = mods.Select(m => new ConflictSource(m, m.Files[0])).ToList()
            }
        }
    };

    private static ConflictReport Report(params ConflictGroup[] groups) => new()
    {
        Groups = groups, UnreadableFiles = Array.Empty<UnreadableModFile>(), IgnoredIdenticalCount = 3
    };

    private static ResolutionProposal Proposal(ModEntry keep, ModEntry change) => new()
    {
        Kind = ResolutionKind.DuplicateFile, Action = ResolutionAction.DisableFile, Title = "t", Explanation = "e",
        Keep = new ConflictSource(keep, keep.Files[0]), Change = new ConflictSource(change, change.Files[0])
    };

    [Fact]
    public void SignatureIgnoresOrderCaseAndVolatileData()
    {
        var a1 = Mod("A", new DateTime(2020, 1, 1)); var b1 = Mod("B");
        var a2 = Mod("A", new DateTime(2024, 5, 5)); var b2 = Mod("B");
        Assert.Equal(ConflictDecisionStore.SignatureOf(Group(a1, b1)), ConflictDecisionStore.SignatureOf(Group(b2, a2)));
    }

    [Fact]
    public void SignatureChangesWhenMembershipChanges()
    {
        Assert.NotEqual(ConflictDecisionStore.SignatureOf(Group(Mod("A"), Mod("B"))),
            ConflictDecisionStore.SignatureOf(Group(Mod("A"), Mod("B"), Mod("C"))));
    }

    [Fact]
    public void DismissedGroupIsFilteredAndResurfacesWhenAnotherModJoins()
    {
        var store = new ConflictDecisionStore(_path);
        store.Dismiss(Group(Mod("A"), Mod("B")));

        var (visible, dismissed) = store.Filter(Report(Group(Mod("B"), Mod("A")), Group(Mod("C"), Mod("D"))));
        Assert.Single(visible.Groups);
        Assert.Single(dismissed);
        Assert.Equal(3, visible.IgnoredIdenticalCount);

        var (visible2, dismissed2) = store.Filter(Report(Group(Mod("A"), Mod("B"), Mod("C"))));
        Assert.Single(visible2.Groups);
        Assert.Empty(dismissed2);
    }

    [Fact]
    public void RestoreBringsGroupBack()
    {
        var store = new ConflictDecisionStore(_path);
        var g = Group(Mod("A"), Mod("B"));
        store.Dismiss(g);
        Assert.True(store.IsDismissed(g));
        Assert.True(store.Forget(ConflictDecisionKind.Dismissed, ConflictDecisionStore.SignatureOf(g)));
        Assert.False(store.IsDismissed(g));
        Assert.Empty(store.Filter(Report(g)).Dismissed);
        Assert.False(store.Forget(ConflictDecisionKind.Dismissed, "nope"));
    }

    [Fact]
    public void DecisionsSurviveRestartAndDoNotDuplicate()
    {
        var store = new ConflictDecisionStore(_path);
        var g = Group(Mod("A"), Mod("B"));
        store.Dismiss(g);
        store.Dismiss(g);
        store.RecordApplied(Proposal(Mod("A"), Mod("B")));

        var reloaded = new ConflictDecisionStore(_path);
        Assert.Single(reloaded.Dismissed);
        Assert.Equal("A ↔ B", reloaded.Dismissed[0].Label);
        Assert.Single(reloaded.Applied);
        Assert.True(reloaded.IsDismissed(g));
    }

    [Fact]
    public void MissingOrCorruptFileYieldsEmptyStore()
    {
        Assert.Empty(new ConflictDecisionStore(_path).Dismissed);
        File.WriteAllText(_path, "{ not json");
        var store = new ConflictDecisionStore(_path);
        Assert.Empty(store.Dismissed);
        Assert.Empty(store.Applied);
        store.Dismiss(Group(Mod("A"), Mod("B")));
        Assert.Single(new ConflictDecisionStore(_path).Dismissed);
    }

    [Fact]
    public void AppliedProposalsAreNotProposedAgain()
    {
        var store = new ConflictDecisionStore(_path);
        var done = Proposal(Mod("A"), Mod("B"));
        var other = Proposal(Mod("A"), Mod("C"));
        store.RecordApplied(done);

        var remaining = new ConflictDecisionStore(_path).Filter(new[] { Proposal(Mod("A"), Mod("B")), other });
        Assert.Single(remaining);
        Assert.Same(other, remaining[0]);
        Assert.True(store.IsApplied(done));
    }
}
