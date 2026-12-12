using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run4.R1b;
using static Wrenchwell.Tests.Integration.Run4.R2Pm;
using Csv = Wrenchwell.Tests.Integration.Run4.R4Pm.Csv;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R1a, CO-R7-8 (Run 4 CSE A11, Tier-1 candidate; rulings register row CO-R7-8; spec 4.3, PM2/PM4), red first: on an ACTIVE or
/// SUSPENDED regulated PM, activeTo, targets and seasonMonths are protected attributes (PmScheduleSupport.ProtectedNames): a direct PUT
/// changing one answers 409 pm_proposal_required naming it and changes nothing; the proposal path carries and applies them; Drafts,
/// non-regulated PMs, unprotected edits and a no-op re-save (identical targets, including a multi-site PM) are unaffected; the PM CSV import
/// follows the same list (a target change of a regulated active PM is a proposal op). The Run 4 PmChangeControlTests / PmScheduleApiTests
/// patterns and helpers are reused (R2Pm, R3Pm, R4Pm); no existing test is edited. Synthetic data only.
/// </summary>
public sealed class PmProtectedAttributesTests(TestDatabase fx)
{
    private const string Key = "r7pm-a11";
    private const string KeyB = "r7pm-a11-orgb";

    private Task<Ctx> CtxAsync(string key = Key) => SetupAsync(fx, key);

    /// <summary>An ACTIVE regulated PM (12 months maximum) on two fresh assets of the main site, no season restriction, no end date.</summary>
    private async Task<(Guid Id, Guid[] Assets, JsonObject View)> TwoTargetRegulatedAsync(Ctx c, Guid? secondLocation = null, Guid? secondSite = null, string? name = null)
    {
        var a1 = await R3Pm.NewAssetAsync(c);
        var a2 = await R3Pm.NewAssetAsync(c, secondLocation);
        var view = await ActiveRegulatedAsync(fx, c, Regulated(Input(c, name: name, targets: [AssetTarget(a1, c.Site), AssetTarget(a2, secondSite ?? c.Site)])));
        return (Id(view), [a1, a2], view);
    }

    private static readonly int[] SixMonths = [4, 5, 6, 7, 8, 9];

    private static void Change(Dictionary<string, object?> i, string attribute, Guid removeAsset)
    {
        switch (attribute)
        {
            case "activeTo": i["activeTo"] = Day(Today.AddDays(90)); break;
            case "targets":
                i["targets"] = ((List<Dictionary<string, object?>>)i["targets"]!).Where(t => !string.Equals(t["assetId"]?.ToString(), removeAsset.ToString(), StringComparison.OrdinalIgnoreCase)).ToList();
                break;
            case "seasonMonths": i["seasonMonths"] = SixMonths; break;
        }
    }

    private Task<long> LiveInstancesAsync(Ctx c, Guid pm) => fx.CountAsync(c.Org, "SELECT count(*) FROM app.pm_instance WHERE pm_schedule_id = @p AND state <> 'retired'", ("p", pm));

    public static TheoryData<string> A11Attributes => new() { "activeTo", "targets", "seasonMonths" };

    // ================================================================================================ AC1 red: each needs a proposal

    [Theory] // CO-R7-8-AC1: an ACTIVE regulated PM with two asset targets and no season: a PUT by a scheduling.edit holder that (a) sets activeTo, (b) removes one target, (c) sets seasonMonths to six months answers 409 pm_proposal_required naming the attribute; the PM is unchanged (row version, targets, instances) and no scheduling.pmschedule.edited row is written
    [MemberData(nameof(A11Attributes))]
    public async Task CO_R7_8_AC1_GivenActiveRegulated_WhenA11AttributeChangedDirectly_Then409NamingIt(string attribute)
    {
        var c = await CtxAsync();
        var (id, assets, view) = await TwoTargetRegulatedAsync(c);
        var instances = await InstanceRowsAsync(fx, c.Org, id);
        var planner = await UserAsync(fx, c, "PLN", "a11pln", c.Site);

        var refusal = await CodeAsync(await EditAsync(planner.Client, id, i => Change(i, attribute, assets[1])), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, attribute);

        Assert.Contains(attribute, refusal.ToJsonString(), StringComparison.Ordinal);
        var after = await ViewAsync(c.Admin, id);
        Assert.Equal(Rv(view), Rv(after));
        Assert.Equal(2, Items(after, "targets").Length);
        Assert.True(after["activeTo"] is null, "activeTo unchanged (none): " + after["activeTo"]?.ToJsonString());
        Assert.True(after["seasonMonths"] is null || (after["seasonMonths"] is JsonArray s && (s.Count == 0 || s.Count == 12)), "season unchanged: " + after["seasonMonths"]?.ToJsonString());
        Assert.Equal(instances, await InstanceRowsAsync(fx, c.Org, id));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
    }

    [Fact] // CO-R7-8-AC1 / PM4: a SUSPENDED regulated PM is protected the same way: removing a target is 409 pm_proposal_required naming targets
    public async Task CO_R7_8_AC1_GivenSuspendedRegulated_WhenTargetRemovedDirectly_Then409()
    {
        var c = await CtxAsync();
        var (id, assets, _) = await TwoTargetRegulatedAsync(c);
        await R1b.OkAsync(await SuspendAsync(c.Admin, id), "suspend");

        var refusal = await CodeAsync(await EditAsync(c.Admin, id, i => Change(i, "targets", assets[1])), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, "suspended targets");

        Assert.Contains("targets", refusal.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(2, Items(await ViewAsync(c.Admin, id), "targets").Length);
    }

    // ================================================================================================ AC2 the proposal path carries and applies them

    [Fact] // CO-R7-8-AC2: one proposal carrying all three changes (activeTo, one target removed, six-month season): changedAttributes names activeTo, targets and seasonMonths; the proposer is refused 403 pm_separation_of_duties; the second administrator approves; the new version has the end date, one target and the season; after a sweep the removed target's instance is retired and the kept one is live
    public async Task CO_R7_8_AC2_GivenProposalOfA11Changes_WhenApprovedBySecondPerson_ThenAppliedAndRebased()
    {
        var c = await CtxAsync();
        var (id, assets, _) = await TwoTargetRegulatedAsync(c);
        var end = Today.AddDays(90);

        var p = await ProposeOkAsync(c.Admin, id, i =>
        {
            i["activeTo"] = Day(end);
            Change(i, "targets", assets[1]);
            i["seasonMonths"] = SixMonths;
        }, "Line 2 asset leaves the regulated scope (QA A11)");
        var changed = p["changedAttributes"]!.AsArray().Select(n => (string)n!).ToArray();
        foreach (var a in new[] { "activeTo", "targets", "seasonMonths" }) Assert.Contains(a, changed);

        await CodeAsync(await DecideAsync(c.Admin, Id(p), true), HttpStatusCode.Forbidden, SchedulingCodes.SeparationOfDuties, "proposer approves own A11 proposal");
        await R1b.OkAsync(await DecideAsync(await Admin2Async(fx, c), Id(p), true), "second administrator approves");

        var view = await ViewAsync(c.Admin, id);
        Assert.Equal(2, (int)view["version"]!);
        Assert.Equal(end, ParseDay(view["activeTo"]!));
        var targets = Items(view, "targets");
        Assert.Equal(assets[0].ToString(), (string?)Assert.Single(targets)["assetId"]);
        Assert.Equal(SixMonths, view["seasonMonths"]!.AsArray().Select(n => (int)n!).Order().ToArray());

        await R4Pm.SweepAsync(c.Org);
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.pm_instance WHERE pm_schedule_id = @p AND asset_id = @a AND state <> 'retired'", ("p", id), ("a", assets[1])));
        Assert.Equal(1L, await LiveInstancesAsync(c, id));
    }

    // ================================================================================================ AC3 sibling paths unchanged

    [Fact] // CO-R7-8-AC3: a DRAFT regulated PM edits activeTo, targets and season directly (no proposal; the Draft rules are unchanged)
    public async Task CO_R7_8_AC3_GivenDraftRegulated_WhenA11AttributesEdited_ThenSavedDirectly()
    {
        var c = await CtxAsync();
        var a1 = await R3Pm.NewAssetAsync(c);
        var a2 = await R3Pm.NewAssetAsync(c);
        var id = Id(await CreateOkAsync(c.Admin, Regulated(Input(c, targets: [AssetTarget(a1, c.Site), AssetTarget(a2, c.Site)]))));

        await R1b.OkAsync(await EditAsync(c.Admin, id, i => { Change(i, "activeTo", a2); Change(i, "targets", a2); Change(i, "seasonMonths", a2); }), "draft A11 edit");

        var view = await ViewAsync(c.Admin, id);
        Assert.Single(Items(view, "targets"));
        Assert.NotNull(view["activeTo"]);
        Assert.Equal(0L, await ProposalRowsAsync(fx, c.Org, id));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
    }

    [Fact] // CO-R7-8-AC3: an ACTIVE NON-regulated PM edits activeTo, targets and season directly (audited edited, no proposal)
    public async Task CO_R7_8_AC3_GivenActiveNonRegulated_WhenA11AttributesEdited_ThenSavedDirectly()
    {
        var c = await CtxAsync();
        var a1 = await R3Pm.NewAssetAsync(c);
        var a2 = await R3Pm.NewAssetAsync(c);
        var id = Id(await ActiveAsync(c, Input(c, targets: [AssetTarget(a1, c.Site), AssetTarget(a2, c.Site)])));

        await R1b.OkAsync(await EditAsync(c.Admin, id, i => { Change(i, "activeTo", a2); Change(i, "targets", a2); Change(i, "seasonMonths", a2); }), "non-regulated A11 edit");

        var view = await ViewAsync(c.Admin, id);
        Assert.Single(Items(view, "targets"));
        Assert.Equal(0L, await ProposalRowsAsync(fx, c.Org, id));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
    }

    [Fact] // CO-R7-8-AC3: an ACTIVE regulated PM edited only in unprotected attributes (name, description, lead time) is saved directly with one edited row and no proposal
    public async Task CO_R7_8_AC3_GivenActiveRegulated_WhenOnlyUnprotectedEdited_ThenSavedDirectly()
    {
        var c = await CtxAsync();
        var (id, _, _) = await TwoTargetRegulatedAsync(c);
        var name = Unique("QA PM renamed");

        await R1b.OkAsync(await EditAsync(c.Admin, id, i => { i["name"] = name; i["description"] = "Renamed for the new line layout (QA)"; i["leadTimeDays"] = 21; }), "unprotected edit");

        var view = await ViewAsync(c.Admin, id);
        Assert.Equal(name, (string?)view["name"]);
        Assert.Equal(21, (int)view["leadTimeDays"]!);
        Assert.Equal(0L, await ProposalRowsAsync(fx, c.Org, id));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
    }

    [Fact] // CO-R7-8-AC3: a no-op re-save of an ACTIVE regulated PM (identical targets, activeTo and season as read) succeeds; no proposal
    public async Task CO_R7_8_AC3_GivenActiveRegulated_WhenResavedUnchanged_ThenSucceeds()
    {
        var c = await CtxAsync();
        var (id, _, _) = await TwoTargetRegulatedAsync(c);

        await R1b.OkAsync(await EditAsync(c.Admin, id, _ => { }), "no-op re-save");

        Assert.Equal(2, Items(await ViewAsync(c.Admin, id), "targets").Length);
        Assert.Equal(0L, await ProposalRowsAsync(fx, c.Org, id));
    }

    [Fact] // CO-R7-8-AC3 (multi-site, Gate 3 note): an ACTIVE regulated PM with targets at BOTH sites, re-saved with a name change only (targets as read, in the order read): succeeds, no spurious targets proposal
    public async Task CO_R7_8_AC3_GivenMultiSiteActiveRegulated_WhenNameOnlyEdited_ThenNoSpuriousTargetsProposal()
    {
        var c = await CtxAsync();
        var (id, _, view) = await TwoTargetRegulatedAsync(c, c.X.S.Site2Room, c.Site2);
        Assert.Equal(2, Items(view, "targets").Select(t => (string?)t["siteId"]).Distinct().Count());
        var name = Unique("QA PM two sites");

        await R1b.OkAsync(await EditAsync(c.Admin, id, i =>
        {
            i["name"] = name;
            i["targets"] = ((List<Dictionary<string, object?>>)i["targets"]!).AsEnumerable().Reverse().ToList(); // same set, other order
        }), "multi-site name-only edit");

        var after = await ViewAsync(c.Admin, id);
        Assert.Equal(name, (string?)after["name"]);
        Assert.Equal(2, Items(after, "targets").Length);
        Assert.Equal(0L, await ProposalRowsAsync(fx, c.Org, id));
    }

    // ================================================================================================ AC4 CSV import follows the same list

    private static async Task<(string[] Header, string[] Row)> ExportOneAsync(ApiClient c, string name)
    {
        var rows = Csv.Parse(await R4Pm.ExportOkAsync(c, q: name));
        var data = rows.Skip(1).Where(r => r.Length > 1).ToArray();
        return (rows[0], Assert.Single(data));
    }

    [Fact] // CO-R7-8-AC4: a PM CSV row that drops one asset tag of an ACTIVE regulated PM is previewed as a PROPOSAL op (0 updates) and committed as one proposed change; the PM keeps both targets until approved
    public async Task CO_R7_8_AC4_GivenCsvChangingTargetsOfActiveRegulated_WhenCommitted_ThenProposalAndPmUnchanged()
    {
        var c = await CtxAsync("r7pm-a11-csv");
        var name = "QA7R" + Guid.NewGuid().ToString("N")[..8] + " regulated";
        var (id, assets, _) = await TwoTargetRegulatedAsync(c, name: name);
        var keep = await R3Pm.AssetTagAsync(fx, c.Org, assets[0]);
        var (header, row) = await ExportOneAsync(c.Admin, name);
        var changed = (string[])row.Clone();
        changed[Csv.Col(header, R4Pm.ColAssetTag)] = keep!;
        var csv = Csv.Write([header, changed]);

        var preview = await R4Pm.PreviewOkAsync(c.Admin, csv);
        Assert.Empty(R4Pm.Errors(preview));
        Assert.Equal(1, R4Pm.N(preview, "proposals"));
        Assert.Equal(0, R4Pm.N(preview, "updates"));

        var committed = await R4Pm.CommitOkAsync(c.Admin, R4Pm.BatchId(preview));

        Assert.Equal(1, R4Pm.N(committed, "proposals"));
        Assert.Equal(2, Items(await ViewAsync(c.Admin, id), "targets").Length);
        var proposal = Assert.Single(await R4Pm.ProposalsOfAsync(fx, c.Org, id));
        Assert.Equal(PmProposalStates.Proposed, (string?)proposal["state"]);
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
    }

    [Fact] // CO-R7-8-AC4 sibling: a PM CSV row that changes only the NAME of an ACTIVE regulated PM is an update (no proposal)
    public async Task CO_R7_8_AC4_GivenCsvChangingOnlyName_WhenPreviewed_ThenUpdate()
    {
        var c = await CtxAsync("r7pm-a11-csv");
        var name = "QA7N" + Guid.NewGuid().ToString("N")[..8] + " regulated";
        await TwoTargetRegulatedAsync(c, name: name);
        var (header, row) = await ExportOneAsync(c.Admin, name);
        var changed = (string[])row.Clone();
        changed[Csv.Col(header, R4Pm.ColName)] = name + " renamed";

        var preview = await R4Pm.PreviewOkAsync(c.Admin, Csv.Write([header, changed]));

        Assert.Empty(R4Pm.Errors(preview));
        Assert.Equal(1, R4Pm.N(preview, "updates"));
        Assert.Equal(0, R4Pm.N(preview, "proposals"));
    }

    // ================================================================================================ AC5 tenant isolation and audit

    [Fact] // CO-R7-8-AC5: organization B's administrator sending A's PM id with a targets change gets 404 and nothing changes; A's own A11 proposal is audited version_proposed with the attribute names (changed_attributes) and ids
    public async Task CO_R7_8_AC5_GivenOtherOrganization_WhenEditingPm_Then404AndProposalAuditNamesAttributes()
    {
        var c = await CtxAsync();
        var b = await CtxAsync(KeyB);
        var (id, assets, view) = await TwoTargetRegulatedAsync(c);

        await NotFoundAsync(await EditAsync(b.Admin, id, i => Change(i, "targets", assets[1]), reader: c.Admin), "org B edits A's PM");
        Assert.Equal(Rv(view), Rv(await ViewAsync(c.Admin, id)));

        var p = await ProposeOkAsync(c.Admin, id, i => Change(i, "targets", assets[1]), "Asset moved to a non-regulated duty (QA A11)");
        var text = await AuditTextAsync(fx, c.Org, SchedulingEvents.PmVersionProposed, id);
        Assert.Contains("targets", text, StringComparison.Ordinal);
        Assert.Contains(Id(p).ToString(), text, StringComparison.OrdinalIgnoreCase);
    }
}
