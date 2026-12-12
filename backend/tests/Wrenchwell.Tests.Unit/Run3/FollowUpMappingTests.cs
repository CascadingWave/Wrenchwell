// Run 3 R6b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R6B (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public sealed record FollowUpParent(Guid Id, string Title, string? Description, string? CloseoutNote, string Status, Guid PriorityId, Guid LocationId,
//       IReadOnlyList<Guid> AssetIds, bool PlannedWork, IReadOnlyList<Guid> FileIds);
//   public sealed record FollowUpDraft(string Title, string? Description, Guid PriorityId, Guid LocationId, IReadOnlyList<Guid> AssetIds, bool PlannedWork,
//       string Source, Guid ParentWorkOrderId, IReadOnlyList<Guid> FileIds, string TypeCode);
//   public static class FollowUpMapping
//   {
//       public const string Source = "follow_up";
//       public const string TitlePrefix = "Follow-up: ";
//       public const string DefaultTypeCode = "corrective";
//       public const int TitleMax = ...;                      // the work order title cap; a long parent title is cut so prefix + title fits
//       public static bool Allowed(string parentStatus);      // Completed or Closed only (spec 10.2)
//       // spec 10.2: title "Follow-up: <parent title>" unless one is given; description = the closeout note when there is one, else the parent's
//       // description, unless one is given; priority = the parent's unless one is given; assets, location and files by reference (same ids);
//       // planned false always; source follow_up; parent id; type corrective. No assignee, no signatures, no time, no failure data.
//       public static FollowUpDraft Map(FollowUpParent parent, string? title, string? description, Guid? priorityId);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R6b: the follow-up carry-over as a pure function (WOM-32 AC1, AC3; Closeout spec 10.2; contract F109). FollowUpTests (integration)
/// proves the creation through WorkOrderCreation, the safety flag derived afresh, the parent untouched and the idempotent client id.
/// </summary>
public sealed class FollowUpMappingTests
{
    private static readonly Guid ParentId = Guid.NewGuid();
    private static readonly Guid Priority = Guid.NewGuid();
    private static readonly Guid Location = Guid.NewGuid();
    private static readonly Guid AssetA = Guid.NewGuid();
    private static readonly Guid AssetB = Guid.NewGuid();
    private static readonly Guid Photo = Guid.NewGuid();

    private static FollowUpParent Parent(string status = "completed", bool planned = true, string title = "Replace seal on transfer pump 2", string? note = "Belt worn; order a new one",
        string? description = "Seal leaking at drive end") =>
        new(ParentId, title, description, note, status, Priority, Location, [AssetA, AssetB], planned, [Photo]);

    [Theory] // spec 10.2: allowed when the parent is Completed or Closed only
    [InlineData("completed", true)]
    [InlineData("closed", true)]
    [InlineData("in_progress", false)]
    [InlineData("on_hold", false)]
    [InlineData("cancelled", false)]
    [InlineData("draft", false)]
    public void WOM32_GivenParentStatus_WhenAllowed_ThenCompletedOrClosed(string status, bool allowed) => Assert.Equal(allowed, FollowUpMapping.Allowed(status));

    [Fact] // WOM-32-AC1: one step with assets, location and photos by reference; source follow_up; the parent link; type Corrective; title prefixed
    public void WOM32_AC1_GivenParent_WhenMapped_ThenCarriedOver()
    {
        var d = FollowUpMapping.Map(Parent(), null, null, null);

        Assert.Equal("Follow-up: Replace seal on transfer pump 2", d.Title);
        Assert.Equal([AssetA, AssetB], d.AssetIds.ToArray());
        Assert.Equal(Location, d.LocationId);
        Assert.Equal([Photo], d.FileIds.ToArray()); // the same file objects, never copies
        Assert.Equal("follow_up", d.Source);
        Assert.Equal(FollowUpMapping.Source, d.Source);
        Assert.Equal(ParentId, d.ParentWorkOrderId);
        Assert.Equal("corrective", d.TypeCode);
        Assert.Equal(Priority, d.PriorityId);
    }

    [Theory] // spec 10.2 / WOM-32 SME note: a follow-up is unplanned, never the parent's flag
    [InlineData(true)]
    [InlineData(false)]
    public void WOM32_AC1_GivenParentPlannedFlag_WhenMapped_ThenUnplanned(bool parentPlanned) => Assert.False(FollowUpMapping.Map(Parent(planned: parentPlanned), null, null, null).PlannedWork);

    [Fact] // spec 10.2: the description comes from the closeout note; without one, the parent's description
    public void WOM32_GivenCloseoutNote_WhenMapped_ThenDescriptionFromNoteElseParent()
    {
        Assert.Equal("Belt worn; order a new one", FollowUpMapping.Map(Parent(), null, null, null).Description);
        Assert.Equal("Seal leaking at drive end", FollowUpMapping.Map(Parent(note: null), null, null, null).Description);
        Assert.Equal("Seal leaking at drive end", FollowUpMapping.Map(Parent(note: "   "), null, null, null).Description);
    }

    [Fact] // the closeout confirm may edit title, description and priority (editable priority, spec 10.2); blanks fall back to the defaults
    public void WOM32_GivenEdits_WhenMapped_ThenEditsWinAndBlanksFallBack()
    {
        var other = Guid.NewGuid();
        var d = FollowUpMapping.Map(Parent(), "Order and fit a new belt", "Belt B-88 is on back order", other);
        Assert.Equal("Order and fit a new belt", d.Title);
        Assert.Equal("Belt B-88 is on back order", d.Description);
        Assert.Equal(other, d.PriorityId);
        Assert.Equal("Follow-up: Replace seal on transfer pump 2", FollowUpMapping.Map(Parent(), "  ", null, null).Title);
    }

    [Fact] // checklist max length: a parent title at the cap still gives a title within the cap that starts with the prefix
    public void WOM32_GivenLongParentTitle_WhenMapped_ThenTitleWithinCap()
    {
        var d = FollowUpMapping.Map(Parent(title: new string('t', FollowUpMapping.TitleMax)), null, null, null);
        Assert.True(d.Title.Length <= FollowUpMapping.TitleMax, $"title length {d.Title.Length}");
        Assert.StartsWith(FollowUpMapping.TitlePrefix, d.Title, StringComparison.Ordinal);
    }

    [Fact] // WOM-32-AC3: mapping never reads or changes the parent (the record is unchanged after Map)
    public void WOM32_AC3_GivenParent_WhenMapped_ThenParentUnchanged()
    {
        var p = Parent(status: "closed");
        var copy = p with { };
        _ = FollowUpMapping.Map(p, null, null, null);
        Assert.Equal(copy, p);
    }
}
