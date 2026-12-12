using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R4, FLT-46 (red first): the qualification check at assignment (periodic inspection order: warn, never block, D6) and at signing of
/// the R3 periodic inspection report (requirement 1, record_type periodic_inspection_report, slot 1, warn: 409 qualification_warning without a
/// reason, signed with qualificationAckReason, SigningWarningOverridden, one identity.qualification.override_notice_sent and one notice of type
/// fleet_qualification_signing_override to each Supervisor/Approver at the record's site), the per-requirement block setting (409
/// qualification_required, SigningBlocked, no notice; block at assignment refused, F505) and the retry idempotency. Seam G5.
/// FL15 reading (contradiction raised at Gate 4): the core seal of the Fleet periodic PM's tracker is refused 409 pm_completion_by_record (R3,
/// contract r3 item 6) before any gate, so FLT-46-AC4's "Hector seals and notifies once" cannot occur for the shipped content; AC4 is written as
/// the guard that the seal path never answers a qualification code and stays refused.
/// </summary>
public sealed class FleetR4Flt46Tests(TestDatabase fx)
{
    private sealed record Sw(Pi P, R2Pack.Person Paul, R2Pack.Person Gina);

    private async Task<Sw> SigningWorldAsync(string key, bool alsoSouth = false)
    {
        var p = await R4WorldAsync(fx, key, alsoSouth: alsoSouth);
        var paul = await InspectorAsync(fx, p.W, "Paul");
        var gina = await SupervisorAsync(fx, p.W, "Gina", p.North);
        return new Sw(p, paul, gina);
    }

    private async Task<Guid> ReportByPaulAsync(Sw s, DateOnly date, string title)
    {
        await MoveAsync(fx, s.P.W, R5.Chi(date.Year, date.Month, date.Day, 14));
        var rec = await ReportAsync(s.Paul.Client, s.P.North, s.P.Trk101, ReportFields(s.Paul.Id, date, s.P.Trk101), title);
        await ComponentsAsync(s.Paul.Client, rec, FourPass);
        return rec;
    }

    private Task<Guid> SigningRowAsync(Guid org) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT id FROM app.qualification_requirement WHERE subject_kind = 'record_type' AND subject_code = @t AND retired_at IS NULL ORDER BY created_at LIMIT 1
            """, ("t", Report)));

    private Task<Guid> AssignmentRowAsync(Guid org, Guid template) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT id FROM app.qualification_requirement WHERE subject_kind = 'checklist_template' AND subject_id = @t AND retired_at IS NULL ORDER BY created_at LIMIT 1
            """, ("t", template)));

    [Fact] // FLT-46-AC1: assigning Paul (no periodic_vehicle_inspector) to a periodic inspection order on 12 April answers 409 qualification_warning naming the type; with "Marcel signs the report" it succeeds and stores the reason; no call answers qualification_required
    public async Task FLT46_AC1_GivenUnqualifiedTech_WhenAssignedToPeriodicOrder_ThenWarnsNeverBlocks()
    {
        var s = await SigningWorldAsync("46a1");
        await MoveAsync(fx, s.P.W, At(4, 12, 9));
        var wo = await ApprovedOrderAsync(fx, s.P.W, s.P.Trk101, "PI-2027-0031 Periodic inspection");
        await StepFromTemplateAsync(fx, s.P.W, wo, PeriodicTemplate);
        var planner = await AssignerAsync(fx, s.P.W);
        var first = await R3bQa.AssignAsync(planner.Client, wo, [s.Paul.Id]);
        Assert.DoesNotContain(QualRequired, await first.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var warned = await WoQa.RefusedAsync(first, HttpStatusCode.Conflict, QualWarning, "assign without acknowledging");
        Assert.Contains(R3bQa.Warnings(warned), x => (string?)x["typeName"] == TypeName(PeriodicType));
        await R3bQa.AssignOkAsync(planner.Client, wo, [s.Paul.Id], ack: true, reason: "Marcel signs the report");
        Assert.Equal(1L, await R3bQa.OverridesAsync(fx, s.P.Org, s.Paul.Id, wo));
        Assert.Contains("Marcel signs the report", await AuditTextAsync(fx, s.P.Org, WarningOverridden, s.Paul.Id), StringComparison.Ordinal);
    }

    [Fact] // FLT-46-AC2: Paul signs PIR-0007 on 14 April without a reason: 409 qualification_warning and no signature; with the reason: signed, SigningWarningOverridden, one override_notice_sent and Gina (Supervisor at Depot North) gets one notice naming Paul, PIR-0007, the vehicle's company number and the reason
    public async Task FLT46_AC2_GivenWarnRow_WhenSignedWithoutThenWithReason_ThenSupervisorNotified()
    {
        var s = await SigningWorldAsync("46a2");
        var rec = await ReportByPaulAsync(s, Date(4, 14), "PIR-0007");
        await RefusedAsync(await SignSlotAsync(fx, s.Paul, rec), 409, QualWarning, "sign without a reason", TypeName(PeriodicType));
        Assert.Equal(0L, await SignaturesAsync(fx, s.P.Org, rec));
        Assert.Equal(0L, await NoticesAsync(fx, s.P.Org, OverrideNotice, s.Gina.Id));

        const string Reason = "Marcel was out; report reviewed by Gina on return";
        await R9Calc.OkAsync(await SignSlotAsync(fx, s.Paul, rec, Reason), "sign with the reason");
        Assert.Equal(1L, await SignaturesAsync(fx, s.P.Org, rec));
        Assert.True(await AuditAboutAsync(fx, s.P.Org, SigningOverridden, rec) >= 1 || await R9Calc.AuditAsync(fx, s.P.Org, SigningOverridden) == 1, "SigningWarningOverridden written");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, s.P.Org, OverrideNoticeSent));
        Assert.Equal(1L, await NoticesAsync(fx, s.P.Org, OverrideNotice, s.Gina.Id));
        var text = await NoticeTextAsync(fx, s.P.Org, OverrideNotice, s.Gina.Id);
        foreach (var t in new[] { s.Paul.Name, "PIR-0007", "T-101", Reason }) Assert.Contains(t, text, StringComparison.Ordinal);
        Assert.Equal(0L, await NoticesAsync(fx, s.P.Org, OverrideNotice, s.Paul.Id));
    }

    [Fact] // FLT-46-AC3: an administrator sets requirement 1 to block ("Board decision 2027-04-20"); Paul signs PIR-0008 on 22 April with a reason: 409 qualification_required, SigningBlocked, no signature and no notice
    public async Task FLT46_AC3_GivenBlockRow_WhenSignedWithReason_Then409RequiredNoNotice()
    {
        var s = await SigningWorldAsync("46a3");
        await MoveAsync(fx, s.P.W, At(4, 20, 9));
        await R9Calc.OkAsync(await R4P.EnforceAsync(s.P.Dana, await SigningRowAsync(s.P.Org), "block", "Board decision 2027-04-20"), "set requirement 1 to block");
        var rec = await ReportByPaulAsync(s, Date(4, 22), "PIR-0008");
        await RefusedAsync(await SignSlotAsync(fx, s.Paul, rec, "I was trained last week"), 409, QualRequired, "sign a block row with a reason");
        Assert.Equal(0L, await SignaturesAsync(fx, s.P.Org, rec));
        Assert.True(await R9Calc.AuditAsync(fx, s.P.Org, SigningBlocked) >= 1, "SigningBlocked audited");
        Assert.Equal(0L, await NoticesAsync(fx, s.P.Org, OverrideNotice, s.Gina.Id));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, s.P.Org, OverrideNoticeSent));
    }

    [Fact] // FLT-46-AC3 (F505): block on the assignment requirement of the periodic inspection template is refused when the requirement is saved; the row stays warn
    public async Task FLT46_AC3_GivenAssignmentRow_WhenSetToBlock_ThenRefused()
    {
        var s = await SigningWorldAsync("46a3b");
        var row = await AssignmentRowAsync(s.P.Org, await ChecklistAsync(fx, s.P.Org, PeriodicTemplate));
        var res = await R4P.EnforceAsync(s.P.Dana, row, "block", "Board decision 2027-04-20");
        Assert.False(res.IsSuccessStatusCode, $"block at assignment is refused (F505): {(int)res.StatusCode}");
        Assert.Equal("warn", R9Calc.S(await R4P.ReqAsync(s.P.Dana, row), "enforcement"));
    }

    // Gate 5 in-flight fix (orchestrator final-head code review, Confirmed Medium, RS roles; red first): F505 was checked only when the enforcement
    // value flipped, so a pack requirement already on block at [signing] could be re-saved with the same enforcement and checkAt [assignment];
    // WorkOrderAssignments would then treat it as blocking at assignment (D6: assignment never blocks)
    [Fact]
    public async Task G5_F505_GivenPackRowOnBlockAtSigning_WhenCheckAtChangedToAssignment_Then422AndRowUnchanged()
    {
        var s = await SigningWorldAsync("g5f505");
        var row = await SigningRowAsync(s.P.Org);
        await R9Calc.OkAsync(await R4P.EnforceAsync(s.P.Dana, row, "block", "Board decision 2027-04-20"), "set the pack requirement to block at signing");
        var cur = await R4P.ReqAsync(s.P.Dana, row);
        var body = new Dictionary<string, object?>();
        foreach (var (k, v) in cur) body[k] = v?.DeepClone();
        body["enforcement"] = "block";
        body["checkAt"] = new System.Text.Json.Nodes.JsonArray("assignment");
        body["reason"] = null;
        body["rowVersion"] = (int)cur["rowVersion"]!;
        await RefusedAsync(await R4P.PutReqAsync(s.P.Dana, row, body), 422, "requirement_invalid", "block at assignment on a pack requirement without a flip");
        var after = await R4P.ReqAsync(s.P.Dana, row);
        Assert.Equal("block", R9Calc.S(after, "enforcement"));
        // the assignment gate reads checkAt: the row still names signing only, so assignment never blocks on it
        Assert.Equal("[\"signing\"]", after["checkAt"]!.ToJsonString());
    }

    [Fact] // Gate 5 in-flight fix, control: the same re-save with checkAt [signing] stays accepted
    public async Task G5_F505_NC_GivenPackRowOnBlockAtSigning_WhenResavedAtSigning_ThenAccepted()
    {
        var s = await SigningWorldAsync("g5f505n");
        var row = await SigningRowAsync(s.P.Org);
        await R9Calc.OkAsync(await R4P.EnforceAsync(s.P.Dana, row, "block", "Board decision 2027-04-20"), "set the pack requirement to block at signing");
        var cur = await R4P.ReqAsync(s.P.Dana, row);
        var body = new Dictionary<string, object?>();
        foreach (var (k, v) in cur) body[k] = v?.DeepClone();
        body["checkAt"] = new System.Text.Json.Nodes.JsonArray("signing");
        body["reason"] = null;
        body["rowVersion"] = (int)cur["rowVersion"]!;
        await R9Calc.OkAsync(await R4P.PutReqAsync(s.P.Dana, row, body), "re-save at signing");
    }

    [Fact] // FLT-46-AC4 (guard, FL15 wins): the seal of the Fleet periodic PM's tracker by planner Hector (not the recorder, no inspector qualification) stays 409 pm_completion_by_record and never answers a qualification code
    public async Task FLT46_AC4_GivenPackPmTracker_WhenSealedByUnqualifiedPlanner_ThenRefusedByRecordCompletion()
    {
        var s = await SigningWorldAsync("46a4");
        await QualifyAsync(fx, s.P.W, s.P.Luis.Id);
        var pm = await PeriodicPmAsync(fx, s.P.Org);
        await SweepAsync(s.P.Org, At(2, 2, 5));
        await SignedReportAsync(fx, s.P, Date(5, 3), FourPass);
        var inst = await InstanceOkAsync(fx, s.P.Org, pm, s.P.Trk101);
        var tracker = await TrackerAsync(fx, s.P.Org, inst.Id) ?? throw new Xunit.Sdk.XunitException("the tracker instance exists");
        var hector = await ApproverAsync(fx, s.P.W, "Hector");
        var res = await Wrenchwell.Tests.Integration.Run4.R5Ins.SealAsync(hector.Client, tracker, reader: s.P.Dana);
        var body = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain(QualWarning, body, StringComparison.Ordinal);
        Assert.DoesNotContain(QualRequired, body, StringComparison.Ordinal);
        await RefusedAsync(res, 409, PmCompletionByRecord, "the core seal of the pack PM tracker");
    }

    [Fact] // FLT-46-AC5: the signing of AC2 with operation id 91ad-02 retried after a timeout replays the first answer; override_notice_sent has one row and Gina one notice
    public async Task FLT46_AC5_GivenOverrideSigning_WhenRetriedWithSameOperation_ThenOneNotice()
    {
        var s = await SigningWorldAsync("46a5");
        var rec = await ReportByPaulAsync(s, Date(4, 14), "PIR-0007");
        const string Reason = "Marcel was out; report reviewed by Gina on return";
        var op = "91ad-02-" + Guid.NewGuid().ToString("N")[..8];
        var first = await R9Calc.OkAsync(await SignSlotAsync(fx, s.Paul, rec, Reason, op: op), "sign with the reason");
        var retry = await SignSlotAsync(fx, s.Paul, rec, Reason, op: op);
        Assert.True(Ok(retry), $"the retry replays: {(int)retry.StatusCode} {await retry.Content.ReadAsStringAsync()}");
        Assert.Equal(R9Calc.S(first, "id"), R9Calc.S(await R9Calc.OkAsync(retry, "replay"), "id"));
        Assert.Equal(1L, await SignaturesAsync(fx, s.P.Org, rec));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, s.P.Org, OverrideNoticeSent));
        Assert.Equal(1L, await NoticesAsync(fx, s.P.Org, OverrideNotice, s.Gina.Id));
    }

    [Fact] // FLT-46 (spec 4, same transaction): with the override_notice_sent audit refused the signing fails and leaves no signature and no notice
    public async Task FLT46_GivenNoticeAuditRefused_WhenSignedWithReason_ThenRolledBack()
    {
        var s = await SigningWorldAsync("46tx");
        var rec = await ReportByPaulAsync(s, Date(4, 14), "PIR-0009");
        var res = await WithAuditRefusedAsync(fx, s.P.Org, OverrideNoticeSent, () => SignSlotAsync(fx, s.Paul, rec, "Reviewed by the supervisor"));
        Assert.False(Ok(res), "the signing fails with the notice audit refused");
        Assert.Equal(0L, await SignaturesAsync(fx, s.P.Org, rec));
        Assert.Equal(0L, await NoticesAsync(fx, s.P.Org, OverrideNotice, s.Gina.Id));
    }

    [Fact] // FLT-46-AC6: a supervisor of Bravo and an Alpha supervisor at Depot South only see no notice and get the unknown-record 404 for PIR-0007
    public async Task FLT46_AC6_GivenOtherOrgOrOtherSiteSupervisor_WhenListingAndReading_ThenNothing()
    {
        var s = await SigningWorldAsync("46a6", alsoSouth: true);
        var southSup = await SupervisorAsync(fx, s.P.W, "Sid", s.P.South);
        var bravo = await F2.BravoFleetAsync(fx, s.P.W, "46a6");
        var rec = await ReportByPaulAsync(s, Date(4, 14), "PIR-0007");
        await R9Calc.OkAsync(await SignSlotAsync(fx, s.Paul, rec, "Marcel was out; report reviewed by Gina on return"), "sign with the reason");
        Assert.Equal(0L, await NoticesAsync(fx, s.P.Org, OverrideNotice, southSup.Id));
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (southSup.Client, "Depot South supervisor") })
        {
            var inbox = await R9Calc.ListAsync(c, F4.Notifications); // Developer fix (R4 copy-in compile): the namespace Wrenchwell.Tests.Integration.Notifications hides F4.Notifications
            Assert.DoesNotContain(inbox, n => n.ToJsonString().Contains("PIR-0007", StringComparison.Ordinal));
            await SameNotFoundAsync(() => c.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{R2Pack.PackRecords}/{rec}"), who);
        }
    }

    [Fact] // FLT-46-AC6 negative controls: NC1 Gina reads her notice (200); NC2 Gina acknowledges it (200)
    public async Task FLT46_AC6_NC_GivenGina_WhenReadingAndAcknowledging_ThenServed()
    {
        var s = await SigningWorldAsync("46a6n");
        var rec = await ReportByPaulAsync(s, Date(4, 14), "PIR-0007");
        await R9Calc.OkAsync(await SignSlotAsync(fx, s.Paul, rec, "Marcel was out; report reviewed by Gina on return"), "sign with the reason");
        var notice = Assert.Single(await NoticeIdsAsync(fx, s.P.Org, OverrideNotice, s.Gina.Id));
        await R9Calc.OkAsync(await s.Gina.Client.GetAsync($"{F4.Notifications}/{notice}"), "NC1 read the notice");
        await R9Calc.OkAsync(await s.Gina.Client.PostAsync($"{F4.Notifications}/{notice}/acknowledge", new { }), "NC2 acknowledge"); // Developer fix (R4 copy-in compile): F4.Notifications (namespace clash), both lines
    }
}
