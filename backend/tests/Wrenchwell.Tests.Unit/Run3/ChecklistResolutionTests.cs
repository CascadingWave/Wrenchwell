// Run 3 R4a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R4A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3):
//   public static class ChecklistTargetKinds { const string WorkOrderType = "work_order_type", AssetClass = "asset_class", Asset = "asset"; }
//   public sealed record AttachmentRule(string TargetKind, Guid TargetId, bool AutoAttach);
//   // PublishedVersionId null = never published (a draft only); Withdrawn = checklist_template.status withdrawn
//   public sealed record CandidateTemplate(Guid TemplateId, Guid? PublishedVersionId, bool Withdrawn, IReadOnlyList<AttachmentRule> Rules);
//   public sealed record AssetRef(Guid AssetId, Guid ClassId);
//   // Attached: copied onto the order (explicit + auto-attach, each once, in that order); Offered: the picker's other candidates
//   public sealed record ChecklistResolution(IReadOnlyList<Guid> Attached, IReadOnlyList<Guid> Offered);
//   public static class ChecklistResolver
//   {
//       // spec 6: explicit choice first, then every auto-attach rule matching the type, an asset or an asset's class; non-auto matches are
//       //   offered, never attached silently; withdrawn or unpublished templates are neither attached nor offered
//       public static ChecklistResolution Resolve(IReadOnlyList<Guid> explicitIds, IReadOnlyList<CandidateTemplate> templates, Guid typeId, IReadOnlyList<AssetRef> assets);
//       // null when an explicit choice may be copied; "template_withdrawn" or "template_not_published" otherwise
//       public static string? ExplicitRefusal(CandidateTemplate template);
//       // spec 5: where one step definition is copied - once per asset line (repeat_per_asset with lines) or once for the order (null)
//       public static IReadOnlyList<Guid?> CopyTargets(bool repeatPerAsset, IReadOnlyList<Guid> assetLineIds);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R4a: attaching and choosing checklists at work order creation (Checklists spec 5 copy at creation, 6 resolution order;
/// contract F59 "copying at creation takes the current published version only"; WOM-13-AC2 class attach). Pure decisions; the copy
/// itself and version pinning are proved by ChecklistTemplateTests.
/// </summary>
public sealed class ChecklistResolutionTests
{
    private static readonly Guid TypePm = Guid.CreateVersion7();
    private static readonly Guid TypeCorrective = Guid.CreateVersion7();
    private static readonly Guid Pumps = Guid.CreateVersion7();
    private static readonly Guid Fans = Guid.CreateVersion7();
    private static readonly AssetRef Pump1 = new(Guid.CreateVersion7(), Pumps);
    private static readonly AssetRef Fan1 = new(Guid.CreateVersion7(), Fans);

    private static CandidateTemplate T(bool published = true, bool withdrawn = false, params AttachmentRule[] rules) =>
        new(Guid.CreateVersion7(), published ? Guid.CreateVersion7() : null, withdrawn, rules);

    private static AttachmentRule Rule(string kind, Guid target, bool auto) => new(kind, target, auto);

    [Fact] // spec 6: an explicit choice is attached even with no attachment rule
    public void WOM13_GivenExplicitChoice_WhenResolved_ThenAttached()
    {
        var t = T();
        var r = ChecklistResolver.Resolve([t.TemplateId], [t], TypePm, [Pump1]);
        Assert.Equal([t.TemplateId], r.Attached.ToArray());
        Assert.Empty(r.Offered);
    }

    [Theory] // spec 6 / WOM-13-AC2: auto-attach by asset class, by asset and by work order type
    [InlineData("asset_class")]
    [InlineData("asset")]
    [InlineData("work_order_type")]
    public void WOM13_AC2_GivenAutoAttachRule_WhenMatching_ThenAttached(string kind)
    {
        var target = kind switch { "asset_class" => Pumps, "asset" => Pump1.AssetId, _ => TypePm };
        var t = T(true, false, Rule(kind, target, true));
        Assert.Equal([t.TemplateId], ChecklistResolver.Resolve([], [t], TypePm, [Pump1]).Attached.ToArray());
    }

    [Fact] // spec 6: a rule for another class, asset or type does not match
    public void WOM13_GivenRulesForOtherTargets_WhenResolved_ThenNothing()
    {
        var templates = new[] { T(true, false, Rule("asset_class", Fans, true)), T(true, false, Rule("asset", Fan1.AssetId, false)), T(true, false, Rule("work_order_type", TypeCorrective, true)) };
        var r = ChecklistResolver.Resolve([], templates, TypePm, [Pump1]);
        Assert.Empty(r.Attached);
        Assert.Empty(r.Offered);
    }

    [Fact] // spec 6 "no choice is made silently": non-auto matches are offered (the picker), not attached
    public void WOM13_GivenTwoNonAutoCandidates_WhenResolved_ThenBothOfferedNoneAttached()
    {
        var a = T(true, false, Rule("asset_class", Pumps, false));
        var b = T(true, false, Rule("asset", Pump1.AssetId, false));
        var r = ChecklistResolver.Resolve([], [a, b], TypePm, [Pump1]);
        Assert.Empty(r.Attached);
        Assert.Equal(new[] { a.TemplateId, b.TemplateId }.Order().ToArray(), r.Offered.Order().ToArray());
    }

    [Fact] // spec 6: explicit and auto together, each once; an explicitly chosen candidate is no longer offered
    public void WOM13_GivenExplicitPlusAuto_WhenResolved_ThenBothOnceExplicitFirst()
    {
        var auto = T(true, false, Rule("asset_class", Pumps, true), Rule("asset", Pump1.AssetId, true));
        var chosen = T(true, false, Rule("asset_class", Pumps, false));
        var other = T(true, false, Rule("work_order_type", TypePm, false));
        var r = ChecklistResolver.Resolve([chosen.TemplateId, chosen.TemplateId], [auto, chosen, other], TypePm, [Pump1]);
        Assert.Equal([chosen.TemplateId, auto.TemplateId], r.Attached.ToArray());
        Assert.Equal([other.TemplateId], r.Offered.ToArray());
    }

    [Fact] // TV5 / F59: withdrawn and never-published templates are neither attached nor offered
    public void WOM13_GivenWithdrawnOrUnpublished_WhenResolved_ThenIgnored()
    {
        var withdrawn = T(true, true, Rule("asset_class", Pumps, true));
        var draftOnly = T(false, false, Rule("asset_class", Pumps, true));
        var offeredWithdrawn = T(true, true, Rule("asset_class", Pumps, false));
        var r = ChecklistResolver.Resolve([], [withdrawn, draftOnly, offeredWithdrawn], TypePm, [Pump1]);
        Assert.Empty(r.Attached);
        Assert.Empty(r.Offered);
    }

    [Theory] // F59: an explicit withdrawn or unpublished template is refused; a published active one is not
    [InlineData(true, false, null)]
    [InlineData(true, true, "template_withdrawn")]
    [InlineData(false, false, "template_not_published")]
    public void WOM13_GivenExplicitTemplate_WhenChecked_ThenRefusalOrNull(bool published, bool withdrawn, string? code) =>
        Assert.Equal(code, ChecklistResolver.ExplicitRefusal(T(published, withdrawn)));

    [Fact] // spec 6: an order with no assets matches only type rules
    public void WOM13_GivenNoAssets_WhenResolved_ThenOnlyTypeRules()
    {
        var byType = T(true, false, Rule("work_order_type", TypePm, true));
        var byClass = T(true, false, Rule("asset_class", Pumps, true));
        Assert.Equal([byType.TemplateId], ChecklistResolver.Resolve([], [byType, byClass], TypePm, []).Attached.ToArray());
    }

    [Fact] // spec 6 multi-asset: a class rule matching any of the order's assets attaches once
    public void WOM13_GivenTwoAssetsOfDifferentClasses_WhenResolved_ThenMatchedOnce()
    {
        var pumps = T(true, false, Rule("asset_class", Pumps, true));
        Assert.Equal([pumps.TemplateId], ChecklistResolver.Resolve([], [pumps], TypePm, [Pump1, Fan1, new AssetRef(Guid.CreateVersion7(), Pumps)]).Attached.ToArray());
    }

    [Fact] // spec 5 repeat_per_asset: once per line with lines; once for the order without the flag or without lines
    public void WOM13_GivenRepeatPerAsset_WhenCopyTargetsAsked_ThenPerLineOrOnce()
    {
        var l1 = Guid.CreateVersion7();
        var l2 = Guid.CreateVersion7();
        Assert.Equal(new Guid?[] { l1, l2 }, ChecklistResolver.CopyTargets(true, [l1, l2]).ToArray());
        Assert.Equal(new Guid?[] { null }, ChecklistResolver.CopyTargets(false, [l1, l2]).ToArray());
        Assert.Equal(new Guid?[] { null }, ChecklistResolver.CopyTargets(true, []).ToArray());
    }
}
