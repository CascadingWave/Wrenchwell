using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run4.R1b;
using static Wrenchwell.Tests.Integration.Run4.R2Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R2, PM change control (PMS-13 AC1-AC7; PMS-01 AC3; PMS-03 AC5 AI case; spec 4.3 protected attributes, 6.1 PM2-PM6, 6.4 CP1-CP4, 7.7, 8).
/// Proposals: POST /scheduling/pm/{id}/proposals (scheduling.edit), GET /scheduling/pm/proposals[?state=] and /{pid} (scheduling.view),
/// POST /proposals/{pid}/decide (scheduling.approve, not the proposer: 403 pm_separation_of_duties), POST /proposals/{pid}/withdraw (the proposer).
/// Activation of a regulated PM (PM3) needs scheduling.approve by a person other than the author. Actor kind ai is refused at the service
/// (no API path carries an AI actor): those tests call IPmScheduleService inside a tenant scope with ActorKind.Ai.
/// R3-deferred: open orders keep their snapshot and get a change notice (PMS-13 AC1/AC4), the next generated order uses the new values; bulk
/// edits (PMS-13 AC6 bulk part) are not built in R2 and CSV import (actor kind import) is R4. Red until the round exists.
/// </summary>
public sealed class PmChangeControlTests(TestDatabase fx)
{
    private const string Key = "r4pm-cc";
    private const string KeyB = "r4pm-orgb";

    private Task<Ctx> CtxAsync() => SetupAsync(fx, Key);

    private static DateOnly NextMonday()
    {
        var d = Today.AddDays(1);
        while (d.DayOfWeek != DayOfWeek.Monday) d = d.AddDays(1);
        return d;
    }

    // ============================================================================ PM3 activation separation (regulated)

    [Fact] // PM3: the author of a regulated PM cannot activate it (403 pm_separation_of_duties), a Planner (no scheduling.approve) gets 403, a second person with approve activates it; activated audited once by that person
    public async Task PMS13_PM3_GivenRegulatedDraft_WhenAuthorOrPlannerActivates_Then403AndOtherApproverActivates()
    {
        var c = await CtxAsync();
        var planner = await UserAsync(fx, c, "PLN", "ccpln", c.Site);
        var id = Id(await CreateOkAsync(c.Admin, Regulated(Input(c))));

        await CodeAsync(await ActivateAsync(c.Admin, id), HttpStatusCode.Forbidden, SchedulingCodes.SeparationOfDuties, "author activates");
        await R1b.StatusAsync(await ActivateAsync(planner.Client, id, c.Admin), HttpStatusCode.Forbidden, "planner activates");
        Assert.Equal(PmStates.Draft, (string?)(await ViewAsync(c.Admin, id))["state"]);
        Assert.Equal(0L, await InstanceRowsAsync(fx, c.Org, id));

        var view = await ActivateOkAsync(await Admin2Async(fx, c), id);

        Assert.Equal(PmStates.Active, (string?)view["state"]);
        Assert.Equal(1L, await AuditByAsync(fx, c.Org, SchedulingEvents.PmActivated, id, Admin2Id(c)));
    }

    [Fact] // Developer test (R2b fix, the server decision exposed): allowedTransitions offers "activate" on a regulated draft only to a scheduling.approve holder who is not the author; sibling path: a non-regulated draft offers it to its author
    public async Task PM3_GivenRegulatedDraft_WhenViewed_ThenActivateOfferedOnlyToAnotherApprover()
    {
        var c = await CtxAsync();
        var planner = await UserAsync(fx, c, "PLN", "ccpln2", c.Site);
        var regulated = Id(await CreateOkAsync(c.Admin, Regulated(Input(c))));
        var plain = Id(await CreateOkAsync(c.Admin, Input(c)));

        Assert.DoesNotContain("activate", Allowed(await ViewAsync(c.Admin, regulated)));
        Assert.DoesNotContain("activate", Allowed(await ViewAsync(planner.Client, regulated)));
        Assert.Contains("activate", Allowed(await ViewAsync(await Admin2Async(fx, c), regulated)));
        Assert.Contains("activate", Allowed(await ViewAsync(c.Admin, plain)));
    }

    // ============================================================================ PMS-13 AC1 non-regulated edit, PM2 controls

    [Fact] // PMS-13-AC1: a non-regulated PM's lead time changed by a scheduling.edit holder is saved directly with scheduling.pmschedule.edited carrying before (14) and after (21); no proposal
    public async Task PMS13_AC1_GivenNonRegulated_WhenLeadTimeChanged_ThenEditedWithBeforeAndAfter()
    {
        var c = await CtxAsync();
        var planner = await UserAsync(fx, c, "PLN", "ccpln1", c.Site);
        var id = Id(await ActiveAsync(c));

        await R1b.OkAsync(await EditAsync(planner.Client, id, i => i["leadTimeDays"] = 21, reason: "Parts lead time grew"), "edit lead time");

        Assert.Equal(21, (int)(await ViewAsync(c.Admin, id))["leadTimeDays"]!);
        Assert.Equal(1L, await AuditByAsync(fx, c.Org, SchedulingEvents.PmEdited, id, planner.Id));
        var text = await AuditTextAsync(fx, c.Org, SchedulingEvents.PmEdited, id);
        Assert.Contains("14", text, StringComparison.Ordinal);
        Assert.Contains("21", text, StringComparison.Ordinal);
        Assert.Equal(0L, await ProposalRowsAsync(fx, c.Org, id));
        // R3 TODO (PMS-13-AC1): the next generated order uses 21 days; the open order shows a change notice without being rewritten.
    }

    [Fact] // PM2 / 4.3: a NON-protected change (estimated hours, priority) to an Active regulated PM applies directly and is audited edited; version unchanged
    public async Task PMS13_PM2_GivenActiveRegulated_WhenNonProtectedFieldChanged_ThenAppliedDirectly()
    {
        var c = await CtxAsync();
        var id = Id(await ActiveRegulatedAsync(fx, c));

        await R1b.OkAsync(await EditAsync(c.Admin, id, i => { i["estimatedHours"] = 4.0m; i["priorityId"] = c.X.PrioUrgent; }), "non-protected edit");

        var view = await ViewAsync(c.Admin, id);
        Assert.Equal(4.0m, (decimal)view["estimatedHours"]!);
        Assert.Equal(1, (int)view["version"]!);
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
        Assert.Equal(0L, await ProposalRowsAsync(fx, c.Org, id));
    }

    [Fact] // brief / 6.1 PM4 "Active; Suspended": a Draft regulated PM edits its maximum directly (no proposal yet), a Suspended one is refused 409 pm_proposal_required
    public async Task PMS13_PM4_GivenDraftOrSuspendedRegulated_WhenMaximumChanged_ThenDraftDirectSuspendedRefused()
    {
        var c = await CtxAsync();
        var draft = Id(await CreateOkAsync(c.Admin, Regulated(Input(c))));
        var suspended = Id(await ActiveRegulatedAsync(fx, c));
        await R1b.OkAsync(await SuspendAsync(c.Admin, suspended), "suspend");

        await R1b.OkAsync(await EditAsync(c.Admin, draft, i => i["hardMaxValue"] = 18), "draft maximum edit");
        await CodeAsync(await EditAsync(c.Admin, suspended, i => i["hardMaxValue"] = 18), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, "suspended maximum edit");

        Assert.Equal(18, (int)(await ViewAsync(c.Admin, draft))["hardMaxValue"]!);
        Assert.Equal(12, (int)(await ViewAsync(c.Admin, suspended))["hardMaxValue"]!);
    }

    public static TheoryData<string> ProtectedChanges => new()
    {
        "hardMaxValue", "hardMaxUnit", "sourceCitation", "intervalEffectiveDate", "procedureRevision", "earlyCompletionRule", "triggerInterval", "earliestAllowed",
    };

    [Theory] // 4.3: each protected attribute of an Active regulated PM (maximum, unit, citation, interval effective date, procedure revision, early completion rule, a trigger's interval, earliest-allowed window) changed directly answers 409 pm_proposal_required and stores nothing
    [MemberData(nameof(ProtectedChanges))]
    public async Task PMS13_4_3_GivenActiveRegulated_WhenProtectedAttributeChangedDirectly_Then409(string attribute)
    {
        var c = await CtxAsync();
        var view = await ActiveRegulatedAsync(fx, c);
        var id = Id(view);

        await CodeAsync(await EditAsync(c.Admin, id, i =>
        {
            switch (attribute)
            {
                case "hardMaxValue": i["hardMaxValue"] = 18; break;
                case "hardMaxUnit": i["hardMaxUnit"] = "years"; i["hardMaxValue"] = 1; break;
                case "sourceCitation": i["sourceCitation"] = "QA synthetic rule 9.9 (changed)"; break;
                case "intervalEffectiveDate": i["intervalEffectiveDate"] = Day(Today.AddDays(30)); break;
                case "procedureRevision": i["procedureRevision"] = "Rev B"; break;
                case "earlyCompletionRule": i["earlyCompletionRule"] = PmEarlyCompletionRules.ResetFromCompletion; break;
                case "triggerInterval": CalendarOf(Triggers(i)[0])["intervalN"] = 2; break;
                case "earliestAllowed": i["earliestAllowedValue"] = 7; i["earliestAllowedUnit"] = "days"; break;
            }
        }), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, attribute);

        var after = await ViewAsync(c.Admin, id);
        Assert.Equal(Rv(view), Rv(after));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.TriggerEdited, id));
    }

    // ============================================================================ PMS-13 AC2 propose

    [Fact] // PMS-13-AC2: an editor proposes a longer maximum with a reason: 201 Proposed, base version 1, changed attributes name the maximum, current/proposed snapshots differ; version_proposed audited; the version in force is unchanged; listed under ?state=proposed
    public async Task PMS13_AC2_GivenActiveRegulated_WhenLongerMaximumProposed_ThenProposedAndOldVersionInForce()
    {
        var c = await CtxAsync();
        var view = await ActiveRegulatedAsync(fx, c);
        var id = Id(view);
        const string reason = "Authority bulletin QA-7 allows 18 months";

        var p = await ProposeOkAsync(c.Admin, id, i => i["hardMaxValue"] = 18, reason);
        var pid = Id(p);

        Assert.Equal(PmProposalStates.Proposed, (string?)p["state"]);
        Assert.Equal(id.ToString(), (string?)p["pmScheduleId"]);
        Assert.Equal(1, (int)p["baseVersion"]!);
        Assert.Equal(reason, (string?)p["reason"]);
        Assert.Equal(AdminId(c).ToString(), (string?)p["proposedBy"]);
        Assert.Contains(p["changedAttributes"]!.AsArray().Select(n => (string)n!), a => a.Contains("hardMax", StringComparison.OrdinalIgnoreCase) || a.Contains("hard_max", StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual(p["current"]!.ToJsonString(), p["proposed"]!.ToJsonString());
        var inForce = await ViewAsync(c.Admin, id);
        Assert.Equal(12, (int)inForce["hardMaxValue"]!);
        Assert.Equal(1, (int)inForce["version"]!);
        Assert.Equal(1L, await AuditByAsync(fx, c.Org, SchedulingEvents.PmVersionProposed, id, AdminId(c)));
        Assert.Contains(reason, await AuditTextAsync(fx, c.Org, SchedulingEvents.PmVersionProposed, id), StringComparison.Ordinal);
        var queue = Items(await R1b.OkAsync(await c.Admin.GetAsync($"{Proposals}?state=proposed"), "proposal queue"));
        Assert.Contains(queue, q => (string?)q["id"] == pid.ToString());
        Assert.Equal(PmProposalStates.Proposed, (string?)(await ProposalAsync(c.Admin, pid))["state"]);
        Assert.Contains(R1b.Items(inForce, "proposals"), q => (string?)q["id"] == pid.ToString());
        // R3 TODO (PMS-13-AC2): nothing changes on generation while the proposal is open.
    }

    [Theory] // CP1 / PM4: the reason is required (missing or whitespace -> 422 reason); nothing proposed, no audit
    [InlineData(null)]
    [InlineData("   ")]
    public async Task PMS13_AC2_GivenNoReason_WhenProposed_Then422Reason(string? reason)
    {
        var c = await CtxAsync();
        var id = Id(await ActiveRegulatedAsync(fx, c));

        await FieldErrorAsync(await ProposeAsync(c.Admin, id, i => i["hardMaxValue"] = 18, reason), "propose without reason", "reason");

        Assert.Equal(0L, await ProposalRowsAsync(fx, c.Org, id));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmVersionProposed, id));
    }

    [Fact] // brief: only one open proposal per PM: a second proposal while one is Proposed answers 409 pm_proposal_open
    public async Task PMS13_AC2_GivenOpenProposal_WhenSecondProposed_Then409ProposalOpen()
    {
        var c = await CtxAsync();
        var id = Id(await ActiveRegulatedAsync(fx, c));
        await ProposeOkAsync(c.Admin, id, i => i["hardMaxValue"] = 18);

        await CodeAsync(await ProposeAsync(c.Admin, id, i => i["hardMaxValue"] = 15, "Another idea"), HttpStatusCode.Conflict, SchedulingCodes.ProposalOpen, "second proposal");

        Assert.Equal(1L, await ProposalRowsAsync(fx, c.Org, id));
    }

    [Fact] // CP1 permission: a user without scheduling.edit (Auditor) proposing gets 403, a user of organization B gets 404; nothing proposed
    public async Task PMS13_CP1_GivenNoEditOrOtherOrg_WhenProposing_Then403Or404()
    {
        var c = await CtxAsync();
        var aud = await UserAsync(fx, c, "AUD", "ccaud", c.Site);
        var id = Id(await ActiveRegulatedAsync(fx, c));

        await R1b.StatusAsync(await ProposeAsync(aud.Client, id, i => i["hardMaxValue"] = 18, "Auditor idea"), HttpStatusCode.Forbidden, "auditor proposes");
        await R1b.StatusAsync(await ProposeAsync((await SetupAsync(fx, KeyB)).Admin, id, i => i["hardMaxValue"] = 18, "Other org", reader: c.Admin), HttpStatusCode.NotFound, "org B proposes");

        Assert.Equal(0L, await ProposalRowsAsync(fx, c.Org, id));
    }

    // ============================================================================ PMS-13 AC3 separation of duties

    [Fact] // PMS-13-AC3: the proposer, even holding scheduling.approve, cannot approve: 403 pm_separation_of_duties naming a different person; state stays Proposed, nothing applied
    public async Task PMS13_AC3_GivenOwnProposal_WhenProposerApproves_Then403SeparationAndStillProposed()
    {
        var c = await CtxAsync();
        var id = Id(await ActiveRegulatedAsync(fx, c));
        var pid = Id(await ProposeOkAsync(c.Admin, id, i => i["hardMaxValue"] = 18));

        var refusal = await CodeAsync(await DecideAsync(c.Admin, pid, true), HttpStatusCode.Forbidden, SchedulingCodes.SeparationOfDuties, "proposer approves");

        Assert.Contains("different", refusal.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(PmProposalStates.Proposed, await ProposalStateAsync(fx, c.Org, pid));
        Assert.Equal(12, (int)(await ViewAsync(c.Admin, id))["hardMaxValue"]!);
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmVersionApproved, id));
        // "the refusal is audited": the registry has no refusal name (spec 8, C3); which name the Developer uses is a Gate 4 item (see report).
    }

    // ============================================================================ PMS-13 AC4 approve

    [Fact] // PMS-13-AC4: a Supervisor with scheduling.approve at the site approves (effective next Monday in the site zone): Approved, version 2 with the new maximum, version 1 still viewable with its effective date, version_approved audited by the supervisor
    public async Task PMS13_AC4_GivenProposal_WhenSupervisorApproves_ThenVersion2AndVersion1Kept()
    {
        var c = await CtxAsync();
        var sup = await UserAsync(fx, c, "SUP", "ccsup", c.Site);
        var id = Id(await ActiveRegulatedAsync(fx, c));
        var monday = NextMonday();
        var pid = Id(await ProposeOkAsync(c.Admin, id, i => i["hardMaxValue"] = 18, effectiveDate: monday));

        var decided = await R1b.OkAsync(await DecideAsync(sup.Client, pid, true), "supervisor approves");

        Assert.Equal(PmProposalStates.Approved, (string?)decided["state"]);
        Assert.Equal(sup.Id.ToString(), (string?)decided["decidedBy"]);
        var view = await ViewAsync(c.Admin, id);
        Assert.Equal(2, (int)view["version"]!);
        Assert.Equal(18, (int)view["hardMaxValue"]!);
        var versions = R1b.Items(view, "versions");
        var v1 = versions.Single(v => (int)v["version"]! == 1);
        var v2 = versions.Single(v => (int)v["version"]! == 2);
        Assert.NotNull(v1["effectiveDate"]);
        Assert.Equal(monday, ParseDay(v2["effectiveDate"]));
        Assert.Equal(sup.Id.ToString(), (string?)v2["approvedBy"]);
        Assert.Equal(AdminId(c).ToString(), (string?)v2["proposedBy"]);
        Assert.Contains("12", v1["snapshot"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.True(await VersionRowsAsync(fx, c.Org, id) >= 2);
        Assert.Equal(1L, await AuditByAsync(fx, c.Org, SchedulingEvents.PmVersionApproved, id, sup.Id));
        // R3 TODO (PMS-13-AC4): open orders keep their snapshot; generation uses version 2 from its effective date.
    }

    // ============================================================================ PMS-13 AC5 reject and withdraw

    [Fact] // PMS-13-AC5: the approver rejects with a reason: Rejected, version_rejected audited with the reason, the PM unchanged; a rejected proposal cannot be re-approved (409); a new proposal is possible
    public async Task PMS13_AC5_GivenProposal_WhenRejected_ThenRejectedAuditedAndFinal()
    {
        var c = await CtxAsync();
        var id = Id(await ActiveRegulatedAsync(fx, c));
        var pid = Id(await ProposeOkAsync(c.Admin, id, i => i["hardMaxValue"] = 18));
        var approver = await Admin2Async(fx, c);
        const string reason = "The bulletin does not cover this equipment class";

        var decided = await R1b.OkAsync(await DecideAsync(approver, pid, false, reason), "reject");

        Assert.Equal(PmProposalStates.Rejected, (string?)decided["state"]);
        Assert.Equal(reason, (string?)decided["decisionReason"]);
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmVersionRejected, id));
        Assert.Contains(reason, await AuditTextAsync(fx, c.Org, SchedulingEvents.PmVersionRejected, id), StringComparison.Ordinal);
        var view = await ViewAsync(c.Admin, id);
        Assert.Equal(12, (int)view["hardMaxValue"]!);
        Assert.Equal(1, (int)view["version"]!);

        await R1b.StatusAsync(await DecideAsync(approver, pid, true), HttpStatusCode.Conflict, "re-approve a rejected proposal");
        Assert.Equal(PmProposalStates.Rejected, await ProposalStateAsync(fx, c.Org, pid));
        await ProposeOkAsync(c.Admin, id, i => i["hardMaxValue"] = 18, "New evidence attached");
    }

    [Theory] // CP3: a reject needs a reason (missing or whitespace -> 422 reason); approve flag missing -> 422; the proposal stays Proposed
    [InlineData(false, null)]
    [InlineData(false, "  ")]
    [InlineData(null, "Some reason")]
    public async Task PMS13_AC5_GivenRejectWithoutReasonOrNoDecision_WhenDecided_Then422(bool? approve, string? reason)
    {
        var c = await CtxAsync();
        var id = Id(await ActiveRegulatedAsync(fx, c));
        var pid = Id(await ProposeOkAsync(c.Admin, id, i => i["hardMaxValue"] = 18));

        var res = await DecideAsync(await Admin2Async(fx, c), pid, approve, reason);

        await FieldErrorAsync(res, $"decide approve={approve} reason='{reason}'", "reason", "approve");
        Assert.Equal(PmProposalStates.Proposed, await ProposalStateAsync(fx, c.Org, pid));
    }

    [Fact] // PMS-13-AC5 / CP4: the proposer withdraws: Withdrawn, audited version_rejected with withdrawn true, PM unchanged; another person withdrawing gets 403; a withdrawn proposal cannot be decided (409)
    public async Task PMS13_AC5_GivenProposal_WhenProposerWithdraws_ThenWithdrawnAuditedAsRejectedWithdrawn()
    {
        var c = await CtxAsync();
        var id = Id(await ActiveRegulatedAsync(fx, c));
        var pid = Id(await ProposeOkAsync(c.Admin, id, i => i["hardMaxValue"] = 18));
        var other = await Admin2Async(fx, c);

        await R1b.StatusAsync(await WithdrawAsync(other, pid), HttpStatusCode.Forbidden, "another person withdraws");
        Assert.Equal(PmProposalStates.Proposed, await ProposalStateAsync(fx, c.Org, pid));

        var withdrawn = await R1b.OkAsync(await WithdrawAsync(c.Admin, pid), "proposer withdraws");

        Assert.Equal(PmProposalStates.Withdrawn, (string?)withdrawn["state"]);
        Assert.Equal(1L, await AuditByAsync(fx, c.Org, SchedulingEvents.PmVersionRejected, id, AdminId(c)));
        var text = (await AuditTextAsync(fx, c.Org, SchedulingEvents.PmVersionRejected, id)).Replace(" ", string.Empty, StringComparison.Ordinal);
        Assert.Contains("\"withdrawn\":true", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(12, (int)(await ViewAsync(c.Admin, id))["hardMaxValue"]!);
        await R1b.StatusAsync(await DecideAsync(other, pid, true), HttpStatusCode.Conflict, "decide a withdrawn proposal");
    }

    // ============================================================================ PMS-13 AC6 class-wide edit

    [Fact] // PMS-13-AC6: a class-wide change of the regulated flag of a regulated class PM (several instances) is ONE proposal for the definition, not one per instance; nothing applies until approved
    public async Task PMS13_AC6_GivenRegulatedClassPm_WhenRegulatedFlagChanged_ThenOneProposalNothingApplied()
    {
        var c = await CtxAsync();
        var (cls, _) = await ClassWithAssetsAsync(fx, c, 4, c.X.S.Room1);
        var id = Id(await ActiveRegulatedAsync(fx, c, Regulated(Input(c, targets: [ClassTarget(cls, c.Site)]))));

        await CodeAsync(await EditAsync(c.Admin, id, i => i["regulated"] = false), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, "class-wide un-regulate");
        await ProposeOkAsync(c.Admin, id, i => i["regulated"] = false, "Equipment class reclassified by the client (synthetic)");

        Assert.Equal(1L, await ProposalRowsAsync(fx, c.Org, id));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmVersionProposed, id));
        Assert.True((bool)(await PmRowAsync(fx, c.Org, id))["regulated"]!);
        Assert.Equal(4L, await InstanceRowsAsync(fx, c.Org, id));
        // Not built in R2: the bulk edit path (one proposal for N PMs) and the CSV row with actor kind import (PMS-18, R4).
    }

    // ============================================================================ PMS-13 AC7 permission and isolation

    [Fact] // PMS-13-AC7: a user with scheduling.edit but not approve (Planner) gets 403 on decide; a Supervisor of another site and a user of organization B get 404 on open and decide; the proposal is unchanged
    public async Task PMS13_AC7_GivenPlannerOtherSiteAndOrgB_WhenApprovingOrOpening_Then403Or404()
    {
        var c = await CtxAsync();
        var planner = await UserAsync(fx, c, "PLN", "ccpln7", c.Site);
        var supB = await UserAsync(fx, c, "SUP", "ccsupb", c.Site2);
        var orgB = (await SetupAsync(fx, KeyB)).Admin;
        var id = Id(await ActiveRegulatedAsync(fx, c));
        var pid = Id(await ProposeOkAsync(c.Admin, id, i => i["hardMaxValue"] = 18));

        await R1b.StatusAsync(await DecideAsync(planner.Client, pid, true), HttpStatusCode.Forbidden, "planner approves");
        await R1b.StatusAsync(await supB.Client.GetAsync($"{Proposals}/{pid}"), HttpStatusCode.NotFound, "other-site supervisor opens");
        await R1b.StatusAsync(await DecideAsync(supB.Client, pid, true), HttpStatusCode.NotFound, "other-site supervisor approves");
        await R1b.StatusAsync(await orgB.GetAsync($"{Proposals}/{pid}"), HttpStatusCode.NotFound, "org B opens");
        await R1b.StatusAsync(await DecideAsync(orgB, pid, true), HttpStatusCode.NotFound, "org B approves");
        Assert.DoesNotContain(Items(await R1b.OkAsync(await supB.Client.GetAsync($"{Proposals}?state=proposed"), "other-site queue")), q => (string?)q["id"] == pid.ToString());

        Assert.Equal(PmProposalStates.Proposed, await ProposalStateAsync(fx, c.Org, pid));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmVersionApproved, id));
        await ProposalAsync(planner.Client, pid); // control: the in-site planner may open it (scheduling.view)
    }

    // ============================================================================ actor kind ai refused (PMS-01 AC3, PMS-03 AC5; spec 4.3 "AI never sets or changes them")

    private async Task<Exception?> AsAiAsync(Guid org, Guid userId, Func<IPmScheduleService, Task> call)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var actor = sp.GetRequiredService<ActorContext>();
        actor.SetUser(org, userId, "QA assistant", null);
        actor.ActorKind = ActorKind.Ai;
        actor.Source = "api";
        var db = sp.GetRequiredService<AppDbContext>();
        await db.BeginTenantScopeAsync(org);
        try
        {
            var ex = await Record.ExceptionAsync(() => call(sp.GetRequiredService<IPmScheduleService>()));
            if (db.InTenantScope) await db.CommitTenantScopeAsync(); // keep whatever the service wrote (a refusal audit), so "nothing applied" is real
            return ex;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync();
            throw;
        }
    }

    private static PmScheduleInput ContractInput(Dictionary<string, object?> input) =>
        JsonSerializer.Deserialize<PmScheduleInput>(JsonSerializer.Serialize(input, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;

    [Fact] // PMS-01-AC3 / PMS-03-AC5: an AI actor extending the hard maximum of an Active regulated PM, or proposing it, is refused; no proposal, maximum unchanged
    public async Task PMS01_AC3_GivenAiActor_WhenExtendingMaximumOrProposing_ThenRefusedAndUnchanged()
    {
        var c = await CtxAsync();
        var view = await ActiveRegulatedAsync(fx, c);
        var id = Id(view);
        var input = InputOf(view);
        input["hardMaxValue"] = 24;
        var contract = ContractInput(input);

        var edit = await AsAiAsync(c.Org, AdminId(c), s => s.UpdateAsync(id, new UpdatePmSchedule(contract, Rv(view), "AI suggestion")));
        var propose = await AsAiAsync(c.Org, AdminId(c), s => s.ProposeAsync(id, new ProposePmChange(contract, "AI suggestion", null, Rv(view))));

        Assert.NotNull(edit);
        Assert.NotNull(propose);
        Assert.Equal(12, (int)(await PmRowAsync(fx, c.Org, id))["hard_max_value"]!);
        Assert.Equal(0L, await ProposalRowsAsync(fx, c.Org, id));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmVersionProposed, id));
    }

    [Fact] // PMS-01-AC3: an AI actor setting the regulated flag (with its attributes) on a non-regulated PM is refused; the PM stays non-regulated
    public async Task PMS01_AC3_GivenAiActor_WhenSettingRegulatedFlag_ThenRefused()
    {
        var c = await CtxAsync();
        var view = await ActiveAsync(c);
        var id = Id(view);
        var contract = ContractInput(Regulated(InputOf(view)));

        var ex = await AsAiAsync(c.Org, AdminId(c), s => s.UpdateAsync(id, new UpdatePmSchedule(contract, Rv(view), "AI suggestion")));

        Assert.NotNull(ex);
        Assert.False((bool)(await PmRowAsync(fx, c.Org, id))["regulated"]!);
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));
    }

    [Fact] // control for the AI tests: the same service call as a human user with the same body is NOT refused for a non-protected change (the refusal is about the actor kind)
    public async Task PMS01_AC3_GivenHumanActorViaService_WhenNonProtectedChange_ThenApplied()
    {
        var c = await CtxAsync();
        var view = await ActiveAsync(c);
        var id = Id(view);
        var input = InputOf(view);
        input["estimatedHours"] = 6.5m;
        var contract = ContractInput(input);

        await using var scope = fx.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        sp.GetRequiredService<ActorContext>().SetUser(c.Org, AdminId(c), "QA admin", null);
        var db = sp.GetRequiredService<AppDbContext>();
        await db.BeginTenantScopeAsync(c.Org);
        await sp.GetRequiredService<IPmScheduleService>().UpdateAsync(id, new UpdatePmSchedule(contract, Rv(view), "Human edit"));
        await db.CommitTenantScopeAsync();

        Assert.Equal(6.5m, (decimal)(await ViewAsync(c.Admin, id))["estimatedHours"]!);
    }
}
