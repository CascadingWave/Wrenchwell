using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R5Ins;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R5, the regulatory inspection tracker (WOM-50 AC1-AC6; PMS-22 AC5 entered certificate, AC6 list filter; Functional Spec Inspections v1
/// sections 4, 5.1, 7.1-7.3, 8, 9, 13, 14; forks K79, K80, K83, K86). Assumptions I1-I8 in R5Support, G1-G6 (R3Support), B1-B5 (R2Support).
/// Also:
/// W1. K97 (WOM-50 AC2, replaces the K79 same-submit seal): a pass moves the instance to Passed; a DIFFERENT person holding scheduling.approve
///     seals it (POST .../{id}/seal); the seal does everything IS6 did (content freeze, PM instance advanced, valid-through and next due derived,
///     reminders re-registered, scheduling.inspection.sealed). The recorder sealing answers 403 ins_separation_of_duties; sealing anything not
///     Passed 409 ins_invalid_transition. A result posted on a Sealed or Failed instance answers 409 ins_invalid_transition (K79) - a different
///     result always, an identical double submit 200 (E15/E16 idempotency) or 409.
/// W4. Reminders between the pass and the seal (K97, QA expectation): a Passed-but-unsealed instance is still an open item for its due
///     reminders (the due threshold is sent exactly as for a Due instance); once sealed, the next run sends no further due reminder.
/// W2. Separation of duties on correction: the recorder is the default administrator; the second administrator (scheduling.approve) is the
///     other person.
/// W3. Next due after a pass is the PM instance's next due as the existing PM completion rule computes it (not re-derived here).
/// Not covered (stated): the out-of-service hand-off on fail (WOM-47 sign-off is Run 3 behaviour; the flag is stored only); 40 instances on a
/// class PM (3 asset targets show "one instance per asset"); TEC "own orders only" tracker scope (no rule in K79).
/// Red until the round exists.
/// </summary>
public sealed class InspectionTrackerTests(TestDatabase fx)
{
    private static readonly Regex InsNumber = new(@"^INS-[0-9]{6,}$", RegexOptions.Compiled);

    private Task<Guid> AssetAsync(R2Pm.Ctx c) => R3Pm.NewAssetAsync(c);

    private async Task<(Guid Pm, JsonObject Row)> OneAsync(R2Pm.Ctx c, bool certificateRequired = false, Guid? team = null)
    {
        var pm = await RegulatoryAsync(fx, c, [await AssetAsync(c)], certificateRequired, team: team);
        return (pm, Assert.Single(await InstancesOfPmAsync(fx, c.Org, pm)));
    }

    private static async Task SuperRefusedAsync(TestDatabase db, string sql, Guid id, string what)
    {
        await using var super = await db.OpenAsync(DbRole.Super);
        var ex = await Sql.RaisesAsync(super, sql, ("i", id));
        Assert.True(ex.SqlState == "WW001", $"{what}: expected WW001, got {ex.SqlState} {ex.MessageText}");
    }

    private static async Task<int> SuperExecAsync(TestDatabase db, string sql, Guid id)
    {
        await using var super = await db.OpenAsync(DbRole.Super);
        return await Sql.ExecAsync(super, sql, ("i", id));
    }

    private static async Task RefusedTransitionAsync(HttpResponseMessage res, string what) =>
        await R1b.CodeAsync(res, HttpStatusCode.Conflict, InspectionCodes.InvalidTransition, what);

    // ============================================================================ WOM-50 AC1 generation

    [Fact] // WOM-50-AC1 / IS1 / K79: a regulatory annual PM over 3 assets, swept: 3 Due instances (one per asset, tier periodic, source generated, INS-number), each on its own cycle with that cycle's order, the protected attributes snapshotted (authority, citation, requirement version 1); scheduling.inspection.due once each; later sweeps add nothing; the detail shows the hard maximum and the citation
    public async Task WOM50_AC1_GivenRegulatoryPmOverThreeAssets_WhenSwept_ThenOneDueInstancePerAssetOnItsCycle()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-gen");
        Guid[] assets = [await AssetAsync(c), await AssetAsync(c), await AssetAsync(c)];

        var pm = await RegulatoryAsync(fx, c, assets);

        var rows = await InstancesOfPmAsync(fx, c.Org, pm);
        Assert.Equal(3, rows.Length);
        Assert.Equal(assets.Order(), rows.Select(r => Gid(r, "asset_id")).Order());
        var cycles = (await CycleRowsAsync(fx, c.Org, pm)).ToDictionary(x => S(x, "id")!, x => x);
        Assert.Equal(3, rows.Select(r => S(r, "pm_cycle_id")).Distinct().Count());
        foreach (var r in rows)
        {
            Assert.Equal(InspectionStates.Due, S(r, "state"));
            Assert.Equal(InspectionTiers.Periodic, S(r, "tier"));
            Assert.Equal(InspectionSources.Generated, S(r, "source"));
            Assert.Matches(InsNumber, S(r, "number"));
            Assert.True(cycles.TryGetValue(S(r, "pm_cycle_id")!, out var cycle), "the instance's cycle is a cycle of the PM");
            Assert.NotNull(cycle!["work_order_id"]);
            Assert.Equal(S(cycle, "work_order_id"), S(r, "work_order_id"));
            Assert.Equal(T.AddDays(10), D(r, "due_local_date"));
            Assert.Equal(1, (int?)r["requirement_version"]);
            Assert.Equal(Authority, S(r, "authority"));
            Assert.Contains("QA synthetic rule 4.2.1", S(r, "citation") ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionDue, Gid(r, "id")));
        }

        await SweepAsync(c.Org);
        await R4Pm.SweepConcurrentlyAsync(c.Org);

        Assert.Equal(3, (await InstancesOfPmAsync(fx, c.Org, pm)).Length);
        foreach (var r in rows) Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionDue, Gid(r, "id")));
        var view = await ViewAsync(c.Admin, Gid(rows[0], "id"));
        Assert.Equal(InspectionStates.Due, S(view, "state"));
        Assert.NotNull(view["hardMaxLocalDate"]);
        Assert.Contains("QA synthetic rule 4.2.1", S(view, "citation") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(Authority, S(view, "authority"));
        Assert.Equal(RequirementText, S(view, "requirementText"));
        Assert.Equal(S(rows[0], "work_order_id"), S(view, "workOrderId"));
    }

    // ============================================================================ WOM-50 AC1 reminder through the one service

    [Fact] // WOM-50-AC1 / IS8 / K83 / E5: an instance due in 10 days, the reminder job run twice the next morning: only the most urgent crossed threshold ins-due-14 is sent (never ins-due-30/60), each key once; scheduling.inspection.reminded once per notice; the second run adds nothing
    public async Task WOM50_AC1_GivenDueInstance_WhenReminderRunsTwice_ThenOneReminderPerThreshold()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-remind");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "insrem", c.Site);
        await R2Pm.UserAsync(fx, c, "SUP", "insremsup", c.Site);
        var (_, row) = await OneAsync(c, team: await Rb.TeamAsync(c.Admin, "Inspection crew", c.Site, tech.Id));
        var id = Gid(row, "id");

        await RemindAsync(c.Org, Morning(T.AddDays(1)));
        var first = await InsReminderRowsAsync(fx, c.Org, id);
        var audits = await OrgAuditAsync(fx, c.Org, SchedulingEvents.InspectionReminded);
        await RemindAsync(c.Org, Morning(T.AddDays(1)).AddMinutes(30));

        var sent = Sent(first);
        Assert.NotEmpty(sent);
        Assert.All(sent, r => Assert.Equal("ins-due-14", S(r, "threshold")));
        Assert.Equal(first.Length, first.Select(r => $"{S(r, "threshold")}|{S(r, "due_local_date")}|{S(r, "recipient_user_id")}").Distinct().Count());
        Assert.True(audits > 0, "scheduling.inspection.reminded is audited");
        Assert.Equal(sent.Select(r => S(r, "notification_id")).Distinct().LongCount(), audits);
        Assert.Equal(first.Length, (await InsReminderRowsAsync(fx, c.Org, id)).Length);
        Assert.Equal(audits, await OrgAuditAsync(fx, c.Org, SchedulingEvents.InspectionReminded));
    }

    // ============================================================================ WOM-50 AC2 pass, then a second person seals (K97)

    [Fact] // WOM-50-AC2 / IS4-IS6 / E11 / K97: two instances passed with a certificate file: Passed at the pass (no sealed_at, the PM instance not yet advanced, scheduling.inspection.passed and no .sealed); the second administrator seals: Sealed (sealed_at, sealed_by = the sealer, recorded by = the recorder); valid-through derived = min(certificate expiry, performed + 12 months); next due = the PM instance's advanced next due; "expires before next due" flagged only when the expiry is earlier; performed, passed, sealed audited once each; content frozen (superuser UPDATE of result or certificate refused WW001; control: row_version may move)
    public async Task WOM50_AC2_GivenPerformedWithCertificate_WhenPassRecordedAndSecondPersonSeals_ThenSealedDerivedDatesAndContentFrozen()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-pass");
        var pm = await RegulatoryAsync(fx, c, [await AssetAsync(c), await AssetAsync(c)]);
        var rows = await InstancesOfPmAsync(fx, c.Org, pm);
        var (early, late) = (rows[0], rows[1]);
        var earlyExpiry = T.AddMonths(6);
        var lateExpiry = T.AddMonths(18);
        var file = await CertificateFileAsync(c.Admin, Gid(early, "work_order_id"));
        var earlyId = Gid(early, "id");
        var nextBefore = Dn(await R3Pm.InstanceRowAsync(fx, c.Org, Gid(early, "pm_instance_id")), "next_due_local_date");

        var passedEarly = await RecordOkAsync(c.Admin, earlyId, PassBody(earlyExpiry, "QA-CERT-7781", file));

        Assert.Equal(InspectionStates.Passed, S(passedEarly, "state"));
        Assert.Equal("pass", S(passedEarly, "result"));
        Assert.Null(passedEarly["sealedAt"]);
        Assert.Null(passedEarly["sealedBy"]);
        Assert.Equal(R2Pm.AdminId(c).ToString(), S(passedEarly, "recordedBy"));
        Assert.Null((await InstanceRowAsync(fx, c.Org, earlyId))["sealed_at"]);
        Assert.Equal(nextBefore, Dn(await R3Pm.InstanceRowAsync(fx, c.Org, Gid(early, "pm_instance_id")), "next_due_local_date")); // K97: the PM advances at the seal
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionPassed, earlyId));
        Assert.Equal(0L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionSealed, earlyId));
        Assert.DoesNotContain(InspectionActions.Seal, Allowed(passedEarly)); // the recorder is never offered the seal

        var admin2 = await R2Pm.Admin2Async(fx, c);
        Assert.Contains(InspectionActions.Seal, Allowed(await ViewAsync(admin2, earlyId)));
        var sealedEarly = await SealOkAsync(admin2, earlyId);
        var sealedLate = await PassAndSealAsync(fx, c, c.Admin, Gid(late, "id"), PassBody(lateExpiry, "QA-CERT-7782"), admin2);

        Assert.Equal(InspectionStates.Sealed, S(sealedEarly, "state"));
        Assert.Equal(InspectionStates.Sealed, S(sealedLate, "state"));
        Assert.Equal("pass", S(sealedEarly, "result"));
        Assert.NotNull(sealedEarly["sealedAt"]);
        Assert.Equal(R2Pm.Admin2Id(c).ToString(), S(sealedEarly, "sealedBy"));
        Assert.Equal(R2Pm.Admin2Id(c).ToString(), S(await InstanceRowAsync(fx, c.Org, earlyId), "sealed_by"));
        Assert.Equal(R2Pm.AdminId(c).ToString(), S(sealedEarly, "recordedBy")); // K88
        Assert.Equal(R2Pm.AdminId(c).ToString(), S(await InstanceRowAsync(fx, c.Org, earlyId), "result_recorded_by")); // M051 recorder column
        Assert.DoesNotContain(InspectionActions.RecordResult, Allowed(sealedEarly)); // a Sealed item renders read-only with "Add addendum" only (spec 10)
        Assert.DoesNotContain(InspectionActions.Seal, Allowed(sealedEarly));
        Assert.Contains(InspectionActions.Addendum, Allowed(sealedEarly));
        Assert.Equal(file.ToString(), S(sealedEarly, "certificateFileId"));
        Assert.Equal("QA-CERT-7781", S(sealedEarly, "certificateNumber"));
        Assert.Equal(earlyExpiry, Dn(sealedEarly, "validThroughLocalDate"));
        Assert.Equal(T.AddMonths(12), Dn(sealedLate, "validThroughLocalDate"));
        foreach (var (view, row) in new[] { (sealedEarly, early), (sealedLate, late) })
        {
            var pmInstance = await R3Pm.InstanceRowAsync(fx, c.Org, Gid(row, "pm_instance_id"));
            var next = Dn(view, "nextDueLocalDate");
            Assert.NotNull(next);
            Assert.Equal(D(pmInstance, "next_due_local_date"), next);
            Assert.True(next > T.AddDays(10), $"next due {next} advanced past the cycle's due");
        }

        Assert.True(B(sealedEarly, "expiresBeforeNextDue"), "a 6-month certificate expires before the next annual due");
        Assert.False(B(sealedLate, "expiresBeforeNextDue"), "an 18-month certificate does not");
        var id = Gid(early, "id");
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionPerformed, id));
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionPassed, id));
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionSealed, id));
        Assert.Equal(earlyExpiry, Dn(await InstanceRowAsync(fx, c.Org, id), "valid_through_local_date"));

        await SuperRefusedAsync(fx, "UPDATE app.inspection_instance SET result = 'fail', row_version = row_version + 1 WHERE id = @i", id, "result of a sealed instance");
        await SuperRefusedAsync(fx, "UPDATE app.inspection_instance SET certificate_number = 'TAMPERED', row_version = row_version + 1 WHERE id = @i", id, "certificate of a sealed instance");
        await SuperRefusedAsync(fx, "UPDATE app.inspection_instance SET performed_local_date = performed_local_date - 30, row_version = row_version + 1 WHERE id = @i", id, "back-dating a sealed instance");
        Assert.Equal(1, await SuperExecAsync(fx, "UPDATE app.inspection_instance SET row_version = row_version + 1 WHERE id = @i", id)); // control
        var after = await InstanceRowAsync(fx, c.Org, id);
        Assert.Equal("pass", S(after, "result"));
        Assert.Equal("QA-CERT-7781", S(after, "certificate_number"));
    }

    [Fact] // IS5 / K79 certificate_required: a PM that requires a certificate refuses a pass without certificate number or expiry (422 on the field; nothing recorded), then passes with them and the second person seals (K97); control: a PM without the flag passes and seals with no certificate
    public async Task WOM50_AC2_GivenCertificateRequired_WhenPassWithoutCertificate_Then422_AndOptionalOtherwise()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-certreq");
        var (_, row) = await OneAsync(c, certificateRequired: true);
        var id = Gid(row, "id");

        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, PassBody(certificateExpiry: null, certificateNumber: null)), "pass without a certificate", "certificateNumber",
            "certificateExpiryLocalDate");
        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, PassBody(certificateExpiry: T.AddMonths(12), certificateNumber: null)), "pass without a number", "certificateNumber");
        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, PassBody(certificateExpiry: null, certificateNumber: "QA-1")), "pass without an expiry", "certificateExpiryLocalDate");
        Assert.Equal(InspectionStates.Due, S(await InstanceRowAsync(fx, c.Org, id), "state"));
        Assert.Equal(0L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionPassed, id));
        Assert.True(B(await R2Pm.ViewAsync(c.Admin, Gid(row, "pm_schedule_id")), "certificateRequired"), "PmScheduleView.CertificateRequired round-trips");

        Assert.Equal(InspectionStates.Sealed, S(await PassAndSealAsync(fx, c, c.Admin, id, PassBody(T.AddMonths(12), "QA-CERT-REQ")), "state"));

        var (_, free) = await OneAsync(c);
        var view = await PassAndSealAsync(fx, c, c.Admin, Gid(free, "id"), PassBody(certificateExpiry: null, certificateNumber: null));
        Assert.Equal(InspectionStates.Sealed, S(view, "state"));
        Assert.Null(view["certificateNumber"]);
        Assert.Null(view["certificateExpiryLocalDate"]);
    }

    // ============================================================================ WOM-50 AC2 two-person seal guards (K97)

    [Fact] // WOM-50-AC2 / K97 (negative floor): the recorder sealing their own pass 403 ins_separation_of_duties; a Planner (no scheduling.approve) 403; an Auditor 403; another organization 404; a malformed body 400/422; sealing a Due or a Failed instance 409 ins_invalid_transition; nothing sealed, no scheduling.inspection.sealed; "seal" is in AllowedActions only for an eligible user (a different approver, on a Passed instance); then the second administrator seals
    public async Task WOM50_AC2_GivenPassedInstance_WhenRecorderOrNonApproverSeals_ThenRefusedAndOnlyAnotherApproverSeals()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-seal");
        var b = await R3Pm.CtxAsync(fx, "r4r5-ins-seal-b");
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "inssealpln", c.Site);
        var auditor = await R2Pm.UserAsync(fx, c, "AUD", "inssealaud");
        var admin2 = await R2Pm.Admin2Async(fx, c);
        var pm = await RegulatoryAsync(fx, c, [await AssetAsync(c), await AssetAsync(c), await AssetAsync(c)]);
        var rows = await InstancesOfPmAsync(fx, c.Org, pm);
        var (passedId, dueId, failedId) = (Gid(rows[0], "id"), Gid(rows[1], "id"), Gid(rows[2], "id"));
        await RecordOkAsync(c.Admin, failedId, FailBody());
        var passed = await RecordOkAsync(c.Admin, passedId, PassBody(T.AddMonths(12)));
        Assert.Equal(InspectionStates.Passed, S(passed, "state"));

        Assert.DoesNotContain(InspectionActions.Seal, Allowed(await ViewAsync(c.Admin, passedId))); // the recorder
        Assert.DoesNotContain(InspectionActions.Seal, Allowed(await ViewAsync(planner.Client, passedId)));
        Assert.DoesNotContain(InspectionActions.Seal, Allowed(await ViewAsync(auditor.Client, passedId)));
        Assert.Contains(InspectionActions.Seal, Allowed(await ViewAsync(admin2, passedId)));
        Assert.DoesNotContain(InspectionActions.Seal, Allowed(await ViewAsync(admin2, dueId))); // not Passed
        Assert.DoesNotContain(InspectionActions.Seal, Allowed(await ViewAsync(admin2, failedId)));

        await R1b.CodeAsync(await SealAsync(c.Admin, passedId), HttpStatusCode.Forbidden, InspectionCodes.SeparationOfDuties, "the recorder seals their own pass");
        await R1b.StatusAsync(await SealAsync(planner.Client, passedId), HttpStatusCode.Forbidden, "planner seals (no scheduling.approve)");
        await R1b.StatusAsync(await SealAsync(auditor.Client, passedId), HttpStatusCode.Forbidden, "auditor seals");
        await R2Pm.NotFoundAsync(await SealAsync(b.Admin, passedId, rowVersion: Rv(passed)), "other organization seals");
        var malformed = await admin2.PostAsync($"{Ins}/{passedId}/seal", new { rowVersion = "not-a-number" });
        Assert.True(malformed.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, $"malformed seal body: {(int)malformed.StatusCode}");
        await RefusedTransitionAsync(await SealAsync(admin2, dueId), "seal a Due instance");
        await RefusedTransitionAsync(await SealAsync(admin2, failedId), "seal a Failed instance");

        Assert.Equal(InspectionStates.Passed, S(await InstanceRowAsync(fx, c.Org, passedId), "state"));
        Assert.Null((await InstanceRowAsync(fx, c.Org, passedId))["sealed_at"]);
        Assert.Equal(InspectionStates.Due, S(await InstanceRowAsync(fx, c.Org, dueId), "state"));
        Assert.Equal(InspectionStates.Failed, S(await InstanceRowAsync(fx, c.Org, failedId), "state"));
        foreach (var id in new[] { passedId, dueId, failedId }) Assert.Equal(0L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionSealed, id));

        var sealedView = await SealOkAsync(admin2, passedId);
        Assert.Equal(InspectionStates.Sealed, S(sealedView, "state"));
        Assert.Equal(R2Pm.Admin2Id(c).ToString(), S(sealedView, "sealedBy"));
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionSealed, passedId));
    }

    [Fact] // K97 / K83 / W4: a Passed-but-unsealed instance due in 10 days is reminded the next morning at ins-due-14 exactly as an open item; after the second person seals it, a run three days later (when an open item would get ins-due-7) sends no further due reminder for it
    public async Task WOM50_AC2_GivenPassedNotSealed_WhenReminderRuns_ThenStillRemindedUntilSealed()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-seal-remind");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "inssealremtec", c.Site);
        var (_, row) = await OneAsync(c, team: await Rb.TeamAsync(c.Admin, "Inspection crew", c.Site, tech.Id));
        var id = Gid(row, "id");
        Assert.Equal(InspectionStates.Passed, S(await RecordOkAsync(c.Admin, id, PassBody(T.AddMonths(12))), "state"));

        await RemindAsync(c.Org, Morning(T.AddDays(1)));
        var dueSent = Sent(await InsReminderRowsAsync(fx, c.Org, id)).Where(r => S(r, "threshold")!.StartsWith("ins-due-", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(dueSent);
        Assert.All(dueSent, r => Assert.Equal("ins-due-14", S(r, "threshold")));

        await SealOkAsync(await R2Pm.Admin2Async(fx, c), id);
        var before = (await InsReminderRowsAsync(fx, c.Org, id)).Count(r => S(r, "threshold")!.StartsWith("ins-due-", StringComparison.Ordinal));
        await RemindAsync(c.Org, Morning(T.AddDays(4)));

        var after = await InsReminderRowsAsync(fx, c.Org, id);
        Assert.Equal(before, after.Count(r => S(r, "threshold")!.StartsWith("ins-due-", StringComparison.Ordinal)));
        Assert.DoesNotContain(after, r => S(r, "threshold") == "ins-due-7");
    }

    // ============================================================================ WOM-50 AC5 contractor and the result checklist

    [Fact] // WOM-50-AC5 / E13 / IS4 guards (negative floor): no result (no default) 422 result; a future performed date 422; a contractor without company 422; no inspector at all 422; a blank reason on an open order refused; nothing recorded. Then a contractor (name, company, qualification reference, no user) passes (Passed, K97) and is stored as such
    public async Task WOM50_AC5_GivenResultChecklist_WhenInvalidThenContractor_ThenRefusedThenStoredAsCompanyAndReference()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-contractor");
        var (_, row) = await OneAsync(c);
        var id = Gid(row, "id");

        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, ResultBody(result: null)), "no result", "result");
        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, ResultBody(result: "maybe")), "unknown result", "result");
        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, ResultBody(performed: T.AddDays(2))), "performed in the future", "performedLocalDate");
        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, ResultBody(performedByKind: "contractor", inspectorCompany: null)), "contractor without company", "inspectorCompany");
        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, ResultBody(inspectorName: null, inspectorUserId: null)), "no inspector", "inspectorName", "inspectorUserId");
        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, ResultBody(inspectorName: "   ")), "whitespace inspector", "inspectorName", "inspectorUserId");
        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, ResultBody(performedByKind: "robot")), "unknown performed-by kind", "performedByKind");
        var blank = await RecordAsync(c.Admin, id, ResultBody(reason: "   "));
        Assert.True(blank.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict or HttpStatusCode.BadRequest,
            $"IS4: an open order without a reason is refused: {(int)blank.StatusCode} {await blank.Content.ReadAsStringAsync()}");
        var malformed = await c.Admin.PostAsync($"{Ins}/{id}/result", new { performedLocalDate = "not-a-date", result = "pass" });
        Assert.True(malformed.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, $"malformed date: {(int)malformed.StatusCode}");
        Assert.Equal(0L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionPerformed, id));
        Assert.Equal(InspectionStates.Due, S(await InstanceRowAsync(fx, c.Org, id), "state"));

        var view = await RecordOkAsync(c.Admin, id, ResultBody(performedByKind: "contractor", inspectorName: "Dana Contractor (synthetic)",
            inspectorCompany: "QA Lifting Surveys Ltd (synthetic)", qualificationRef: "LEEA-QA-0042 (synthetic)", certificateNumber: "QA-C-1", certificateExpiry: T.AddMonths(12)));

        Assert.Equal(InspectionStates.Passed, S(view, "state")); // K97: sealed later by a second person
        var stored = await InstanceRowAsync(fx, c.Org, id);
        Assert.Equal("contractor", S(stored, "performed_by_kind"));
        Assert.Equal("Dana Contractor (synthetic)", S(stored, "inspector_name"));
        Assert.Equal("QA Lifting Surveys Ltd (synthetic)", S(stored, "inspector_company"));
        Assert.Equal("LEEA-QA-0042 (synthetic)", S(stored, "inspector_qualification_ref"));
        Assert.Null(stored["inspector_user_id"]);
        Assert.Equal(T, D(stored, "performed_local_date"));
        Assert.NotNull(stored["performed_at"]);
    }

    // ============================================================================ WOM-50 AC3 fail

    [Fact] // WOM-50-AC3 / IS7 / E16 / K79: fail without finding level or note 422; fail recorded: Failed, ONE follow-up order on the asset (follow_up_work_order_id), a retest instance Due now on cycle key retest:<id>, scheduling.inspection.failed once; the same fail again changes nothing (200 or 409); the failed record is content-frozen
    public async Task WOM50_AC3_GivenPerformedInspection_WhenFailRecordedTwice_ThenOneFollowUpAndOneRetest()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-fail");
        var asset = await AssetAsync(c);
        var pm = await RegulatoryAsync(fx, c, [asset]);
        var row = Assert.Single(await InstancesOfPmAsync(fx, c.Org, pm));
        var id = Gid(row, "id");

        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, FailBody(level: null)), "fail without finding level", "findingLevel");
        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, FailBody(level: "catastrophic")), "unknown finding level", "findingLevel");
        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, FailBody(note: null)), "fail without a note", "findingNote");
        await R1b.FieldErrorAsync(await RecordAsync(c.Admin, id, FailBody(note: "  ")), "fail with a blank note", "findingNote");
        Assert.Equal(0L, await FollowUpsOnAssetAsync(fx, c.Org, asset));

        var view = await RecordOkAsync(c.Admin, id, FailBody());

        Assert.Equal(InspectionStates.Failed, S(view, "state"));
        Assert.Equal("fail", S(view, "result"));
        Assert.Equal("major", S(view, "findingLevel"));
        var followUp = GidN(view, "followUpWorkOrderId");
        Assert.NotNull(followUp);
        Assert.Equal(followUp.ToString(), S(await InstanceRowAsync(fx, c.Org, id), "follow_up_work_order_id"));
        Assert.Equal(1L, await FollowUpsOnAssetAsync(fx, c.Org, asset));
        var retestOrNull = GidN(view, "retestInstanceId");
        Assert.NotNull(retestOrNull);
        var retestId = retestOrNull!.Value;
        var retest = await InstanceRowAsync(fx, c.Org, retestId);
        Assert.Equal(InspectionStates.Due, S(retest, "state"));
        Assert.Equal(asset.ToString(), S(retest, "asset_id"));
        Assert.Equal(pm.ToString(), S(retest, "pm_schedule_id"));
        var retestCycle = (await CycleRowsAsync(fx, c.Org, pm)).Single(x => S(x, "id") == S(retest, "pm_cycle_id"));
        Assert.Equal("retest:" + id, S(retestCycle, "cycle_key"));
        Assert.Equal("retest", S(retestCycle, "source")); // M051
        Assert.Equal(id.ToString(), S(retest, "retest_of_instance_id"));
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionFailed, id));
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionDue, retestId));

        var again = await RecordAsync(c.Admin, id, FailBody());
        Assert.True(again.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"fail double-tapped: 200 or 409, got {(int)again.StatusCode}");

        Assert.Equal(1L, await FollowUpsOnAssetAsync(fx, c.Org, asset));
        Assert.Equal(2, (await InstancesOfPmAsync(fx, c.Org, pm)).Length);
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionFailed, id));
        await SuperRefusedAsync(fx, "UPDATE app.inspection_instance SET fail_finding = 'softened', row_version = row_version + 1 WHERE id = @i", id, "finding of a failed instance");
    }

    // ============================================================================ WOM-50 AC4 overdue never cancelled

    [Fact] // WOM-50-AC4 / E17 / 7.3: an instance past its hard maximum is Overdue (derived; state stays Due); no cancel route and no cancel action exists; cancelling (or trying to cancel) its generated order leaves it Due and overdue on the tracker; the reminder service escalates it immediately
    public async Task WOM50_AC4_GivenPastHardMaximum_WhenCancelAttempted_ThenStillDueOverdueAndEscalated()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-overdue");
        await R2Pm.UserAsync(fx, c, "SUP", "insovsup", c.Site);
        var (_, row) = await OneAsync(c);
        var id = Gid(row, "id");
        var wo = Gid(row, "work_order_id");
        await BackdateInstanceAsync(fx, id, T.AddDays(-20), T.AddDays(-3));

        var view = await ViewAsync(c.Admin, id);
        Assert.True(B(view, "overdue"));
        Assert.Equal(InspectionStates.Due, S(view, "state"));
        Assert.DoesNotContain(Allowed(view), a => a.Contains("cancel", StringComparison.OrdinalIgnoreCase));
        var cancelRoute = await c.Admin.PostAsync($"{Ins}/{id}/cancel", new { reason = "Not needed" });
        Assert.True(cancelRoute.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"no cancel route: {(int)cancelRoute.StatusCode}");

        var reason = await R7aQa.CancelReasonAsync(fx, c.Org);
        await R3bQa.TransitionAsync(c.Admin, wo, "cancel", await R3bQa.RvAsync(c.Admin, wo), reason, "Contractor unavailable this month (synthetic)");

        Assert.Equal(InspectionStates.Due, S(await InstanceRowAsync(fx, c.Org, id), "state"));
        Assert.True(B(await ViewAsync(c.Admin, id), "overdue"));
        var listed = R1b.Items(await ListOkAsync(c.Admin, "tab=tracker"));
        Assert.True(B(listed.Single(i => S(i, "id") == id.ToString()), "overdue"));

        await RemindAsync(c.Org, Morning(T.AddDays(1)));
        var sent = Sent(await InsReminderRowsAsync(fx, c.Org, id));
        Assert.NotEmpty(sent);
        Assert.Contains(sent, r => S(r, "channel") == "immediate");
    }

    // ============================================================================ state table refusals and the schedule dialog

    [Fact] // 5.1 "Sealed or Failed to anything": a fail on a Sealed instance and a pass on a Failed instance answer 409 ins_invalid_transition and change nothing; scheduling a sealed one 409; sealing a Sealed one again 409 (K97)
    public async Task WOM50_GivenSealedOrFailed_WhenAnotherResultPosted_Then409InvalidTransition()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-invalid");
        var pm = await RegulatoryAsync(fx, c, [await AssetAsync(c), await AssetAsync(c)]);
        var rows = await InstancesOfPmAsync(fx, c.Org, pm);
        var (sealedId, failedId) = (Gid(rows[0], "id"), Gid(rows[1], "id"));
        await PassAndSealAsync(fx, c, c.Admin, sealedId, PassBody(T.AddMonths(12)));
        await RecordOkAsync(c.Admin, failedId, FailBody());

        await RefusedTransitionAsync(await RecordAsync(c.Admin, sealedId, FailBody()), "fail on a sealed instance");
        await RefusedTransitionAsync(await SealAsync(await R2Pm.Admin2Async(fx, c), sealedId), "seal a sealed instance again");
        await RefusedTransitionAsync(await RecordAsync(c.Admin, failedId, PassBody(T.AddMonths(12))), "pass on a failed instance");
        await RefusedTransitionAsync(await ScheduleAsync(c.Admin, sealedId, DateTimeOffset.UtcNow.AddDays(2), DateTimeOffset.UtcNow.AddDays(2).AddHours(2)), "schedule a sealed instance");

        Assert.Equal(InspectionStates.Sealed, S(await InstanceRowAsync(fx, c.Org, sealedId), "state"));
        Assert.Equal(InspectionStates.Failed, S(await InstanceRowAsync(fx, c.Org, failedId), "state"));
        Assert.Equal(0L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionFailed, sealedId));
        Assert.Equal(0L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionPassed, failedId));
    }

    [Fact] // IS2 / K79 schedule dialog (scheduling.move): a Planner schedules a Due instance: Scheduled with start and end, scheduling.inspection.scheduled once; no start 422; an Auditor 403; a pass from Scheduled is Passed and the second person seals (K97)
    public async Task WOM50_GivenDueInstance_WhenScheduledThroughDialog_ThenScheduledAndPassable()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-schedule");
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "insschpln", c.Site);
        var auditor = await R2Pm.UserAsync(fx, c, "AUD", "insschaud");
        var (_, row) = await OneAsync(c);
        var id = Gid(row, "id");
        var start = R3Pm.At(Chicago, T.AddDays(3), 9);

        await R1b.FieldErrorAsync(await ScheduleAsync(planner.Client, id, null, null), "schedule without a start", "scheduledStart");
        await R1b.StatusAsync(await ScheduleAsync(auditor.Client, id, start, start.AddHours(2)), HttpStatusCode.Forbidden, "auditor schedules");
        var view = await R1b.OkAsync(await ScheduleAsync(planner.Client, id, start, start.AddHours(2)), "schedule");

        Assert.Equal(InspectionStates.Scheduled, S(view, "state"));
        Assert.Equal(start, DateTimeOffset.Parse(S(view, "scheduledStart")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionScheduled, id));
        Assert.Equal(InspectionStates.Sealed, S(await PassAndSealAsync(fx, c, planner.Client, id, PassBody(T.AddMonths(12))), "state"));
    }

    // ============================================================================ addenda (WOM-50 AC2 "later changes only by addendum")

    [Fact] // 4.2 / K79 / E12: on a sealed instance: certificate_attached by the recorder is accepted and leaves the sealed certificate as it was; a correction by the recorder 403 ins_separation_of_duties; by the second administrator accepted with the original still visible; reason required (422); unknown kind 422; a Planner correction 403; addendum rows are append-only (WW001); each addendum audited as scheduling.inspection.performed with its action
    public async Task WOM50_AC2_GivenSealedInstance_WhenAddendaFiled_ThenAppendOnlyWithSeparationOfDuties()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-addenda");
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "insaddpln", c.Site);
        var (_, row) = await OneAsync(c);
        var id = Gid(row, "id");
        var wo = Gid(row, "work_order_id");
        var original = await CertificateFileAsync(c.Admin, wo, "certificate-original.jpg");
        var late = await CertificateFileAsync(c.Admin, wo, "certificate-signed.jpg");
        await PassAndSealAsync(fx, c, c.Admin, id, PassBody(T.AddMonths(12), "QA-CERT-0001", original)); // K97: recorder = admin, sealer = admin2

        await R1b.FieldErrorAsync(await AddendumAsync(c.Admin, id, AddendumBody(InspectionAddendumKinds.CertificateAttached, reason: null, fileId: late)), "addendum without reason", "reason");
        await R1b.FieldErrorAsync(await AddendumAsync(c.Admin, id, AddendumBody(InspectionAddendumKinds.CertificateAttached, reason: "  ", fileId: late)), "addendum with blank reason", "reason");
        await R1b.FieldErrorAsync(await AddendumAsync(c.Admin, id, AddendumBody("rewrite")), "unknown addendum kind", "kind");

        await R3Pm.OkOrCreatedAsync(await AddendumAsync(c.Admin, id, AddendumBody(InspectionAddendumKinds.CertificateAttached, fileId: late)), "certificate attached by the recorder");
        var corrected = new Dictionary<string, object?> { ["certificateNumber"] = "QA-CERT-0001-A" };
        await R1b.CodeAsync(await AddendumAsync(c.Admin, id, AddendumBody(InspectionAddendumKinds.Correction, "Typo in the certificate number (synthetic)", after: corrected)),
            HttpStatusCode.Forbidden, InspectionCodes.SeparationOfDuties, "correction by the recorder");
        await R1b.StatusAsync(await AddendumAsync(planner.Client, id, AddendumBody(InspectionAddendumKinds.Correction, "Typo (synthetic)", after: corrected)),
            HttpStatusCode.Forbidden, "planner correction (no scheduling.approve)");
        var admin2 = await R2Pm.Admin2Async(fx, c);
        await R3Pm.OkOrCreatedAsync(await AddendumAsync(admin2, id, AddendumBody(InspectionAddendumKinds.Correction, "Typo in the certificate number (synthetic)", after: corrected)),
            "correction by another approver");

        var addenda = await AddendaRowsAsync(fx, c.Org, id);
        Assert.Equal(new[] { InspectionAddendumKinds.CertificateAttached, InspectionAddendumKinds.Correction }, addenda.Select(a => S(a, "kind")).ToArray());
        Assert.Equal(late.ToString(), S(addenda[0], "file_id"));
        var stored = await InstanceRowAsync(fx, c.Org, id);
        Assert.Equal(InspectionStates.Sealed, S(stored, "state"));
        Assert.Equal("QA-CERT-0001", S(stored, "certificate_number")); // the original stays
        Assert.Equal(original.ToString(), S(stored, "certificate_file_id"));
        var view = await ViewAsync(c.Admin, id);
        Assert.Equal(R2Pm.AdminId(c).ToString(), S(view, "recordedBy")); // K88: the recorder the correction is compared with
        Assert.DoesNotContain(InspectionActions.Correction, Allowed(view)); // the recorder is not offered a correction
        Assert.Contains(InspectionActions.Correction, Allowed(await ViewAsync(admin2, id)));
        Assert.Equal(2, R1b.Items(view, "addenda").Length);
        Assert.Equal("QA-CERT-0001", S(view, "certificateNumber"));
        Assert.Equal(3L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionPerformed, id)); // the result + two addenda (spec 8, no new name)
        var text = await InsAuditTextAsync(fx, c.Org, SchedulingEvents.InspectionPerformed, id);
        Assert.Contains("certificate_attached", text, StringComparison.Ordinal);
        Assert.Contains("correction", text, StringComparison.Ordinal);
        await SuperRefusedAsync(fx, "UPDATE app.inspection_addendum SET reason = 'rewritten', row_version = row_version + 1 WHERE instance_id = @i", id, "an addendum row");
    }

    // ============================================================================ add existing certificate (spec 4.3, PMS-22 AC5 entry)

    [Fact] // 4.3 / K79 (G4-A4 disclosed edit: an entered certificate is Passed until a different approver seals it, K97): an existing certificate entered for an asset: Passed, source entered, no PM link, audited scheduling.inspection.passed with source entered (no sealed row yet); a location-only entry works; neither asset nor location 422; no or future performed date 422; Planner (scheduling.create) may, Auditor and Technician 403; a Site-A Planner entering for a Site-B asset 404
    public async Task WOM50_GivenExistingCertificate_WhenEntered_ThenSealedEnteredWithoutPm()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-existing");
        var asset = await AssetAsync(c);
        var siteBAsset = await R2Pm.AssetAsync(c, c.X.S.MotorClass, c.X.S.Site2Room);
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "insexpln", c.Site);
        var auditor = await R2Pm.UserAsync(fx, c, "AUD", "insexaud");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "insextec", c.Site);
        var expiry = T.AddMonths(11);

        var view = await ExistingOkAsync(c.Admin, ExistingBody(asset, null, expiry: expiry));

        var id = R1b.Id(view);
        Assert.Equal(InspectionStates.Passed, S(view, "state")); // G4-A4 (disclosed edit): was Sealed
        Assert.Equal(InspectionSources.Entered, S(view, "source"));
        Assert.Null(view["pmScheduleId"]);
        var row = await InstanceRowAsync(fx, c.Org, id);
        Assert.Null(row["pm_schedule_id"]);
        Assert.Null(row["pm_cycle_id"]);
        Assert.Equal(asset.ToString(), S(row, "asset_id"));
        Assert.Equal(expiry, D(row, "certificate_expiry_local_date"));
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionPassed, id)); // G4-A4 (disclosed edit): the entry is audited passed, the seal follows
        Assert.Contains(InspectionSources.Entered, await InsAuditTextAsync(fx, c.Org, SchedulingEvents.InspectionPassed, id), StringComparison.Ordinal);
        Assert.Equal(0L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionSealed, id));

        var building = await ExistingOkAsync(planner.Client, ExistingBody(null, c.X.S.Room1));
        Assert.Equal(c.X.S.Room1.ToString(), S(building, "locationId"));
        Assert.Null(building["assetId"]);

        await R1b.FieldErrorAsync(await ExistingAsync(c.Admin, ExistingBody(null, null)), "neither asset nor location", "assetId", "locationId");
        var noDate = ExistingBody(asset, null);
        noDate["performedLocalDate"] = null;
        await R1b.FieldErrorAsync(await ExistingAsync(c.Admin, noDate), "no performed date", "performedLocalDate");
        await R1b.FieldErrorAsync(await ExistingAsync(c.Admin, ExistingBody(asset, null, performed: T.AddDays(3))), "performed in the future", "performedLocalDate");
        await R1b.StatusAsync(await ExistingAsync(auditor.Client, ExistingBody(asset, null)), HttpStatusCode.Forbidden, "auditor enters a certificate");
        await R1b.StatusAsync(await ExistingAsync(tech.Client, ExistingBody(asset, null)), HttpStatusCode.Forbidden, "technician enters a certificate");
        await R1b.StatusAsync(await ExistingAsync(planner.Client, ExistingBody(siteBAsset, null)), HttpStatusCode.NotFound, "Site-A planner, Site-B asset");
    }

    // ============================================================================ export

    [Fact] // 7.1 / K79 export: text/csv through the server writer: every in-scope row, a formula-looking value neutralised (never starts with = + - @), audited scheduling.export.created with the row count; a Site-A Supervisor's file has no Site-B row; a filter narrows the file and is in the audit; Auditor 200, Planner 403
    public async Task WOM50_GivenTrackerRows_WhenExported_ThenNeutralisedScopedAndAudited()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-export");
        var marker = "QAX" + Guid.NewGuid().ToString("N")[..8];
        var assetA = await AssetAsync(c);
        var assetB = await R2Pm.AssetAsync(c, c.X.S.MotorClass, c.X.S.Site2Room);
        var supA = await R2Pm.UserAsync(fx, c, "SUP", "insexpsup", c.Site);
        var auditor = await R2Pm.UserAsync(fx, c, "AUD", "insexpaud");
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "insexppln", c.Site);
        await ExistingOkAsync(c.Admin, ExistingBody(assetA, null, requirementName: marker + " site A"));
        await ExistingOkAsync(c.Admin, ExistingBody(assetA, null, requirementName: "=HYPERLINK(\"http://evil.test\",\"" + marker + "\")"));
        await ExistingOkAsync(c.Admin, ExistingBody(assetB, null, requirementName: marker + " site B"));
        var before = await OrgAuditAsync(fx, c.Org, SchedulingEvents.ExportCreated);

        var csv = await ExportOkAsync(c.Admin);

        var rows = R4Pm.Csv.Parse(csv).Where(r => r.Length > 1).ToList();
        var cells = rows.SelectMany(r => r).ToList();
        Assert.Contains(cells, x => x.Contains(marker + " site A", StringComparison.Ordinal));
        Assert.Contains(cells, x => x.Contains(marker + " site B", StringComparison.Ordinal));
        var formula = Assert.Single(cells, x => x.Contains("HYPERLINK", StringComparison.Ordinal));
        Assert.False(formula.Length > 0 && "=+-@".Contains(formula[0]), $"formula not neutralised: {formula}");
        Assert.Equal(before + 1, await OrgAuditAsync(fx, c.Org, SchedulingEvents.ExportCreated));
        Assert.Matches(new Regex($@"(?<![\w.-]){rows.Count - 1}(?![\w.-])"), await R4Pm.LastExportAuditAsync(fx, c.Org));

        var scoped = R4Pm.Csv.Parse(await ExportOkAsync(supA.Client)).SelectMany(r => r).ToList();
        Assert.Contains(scoped, x => x.Contains(marker + " site A", StringComparison.Ordinal));
        Assert.DoesNotContain(scoped, x => x.Contains(marker + " site B", StringComparison.Ordinal));

        var filtered = R4Pm.Csv.Parse(await ExportOkAsync(c.Admin, $"assetId={assetB}")).SelectMany(r => r).ToList();
        Assert.Contains(filtered, x => x.Contains(marker + " site B", StringComparison.Ordinal));
        Assert.DoesNotContain(filtered, x => x.Contains(marker + " site A", StringComparison.Ordinal));
        Assert.Contains(assetB.ToString(), await R4Pm.LastExportAuditAsync(fx, c.Org), StringComparison.Ordinal);

        await ExportOkAsync(auditor.Client);
        await R1b.StatusAsync(await ExportAsync(planner.Client), HttpStatusCode.Forbidden, "planner export (no scheduling.export)");
    }

    // ============================================================================ expiry sweep (IS9)

    [Fact] // IS9 / K79 (G4-A4 disclosed edit: the entered certificate is sealed by the second administrator first, K97): a sealed certificate expiring tomorrow: the sweep today flags nothing; the daily sweep after the expiry (site-local) sets expired_at once and audits scheduling.inspection.expired once, the record stays Sealed; a later sweep changes nothing
    public async Task WOM50_GivenCertificateExpiry_WhenSweepPassesIt_ThenExpiredFlagOnceRecordStaysSealed()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-expire");
        var id = R1b.Id(await ExistingOkAsync(c.Admin, ExistingBody(await AssetAsync(c), null, expiry: T.AddDays(1))));
        await SealOkAsync(await R2Pm.Admin2Async(fx, c), id); // G4-A4 (disclosed edit): an entered certificate is Passed until another approver seals it

        await SweepAsync(c.Org);
        Assert.Null((await InstanceRowAsync(fx, c.Org, id))["expired_at"]);
        Assert.Equal(0L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionExpired, id));

        await SweepAsync(c.Org, Morning(T.AddDays(3)));
        var expired = await InstanceRowAsync(fx, c.Org, id);
        Assert.NotNull(expired["expired_at"]);
        Assert.Equal(InspectionStates.Sealed, S(expired, "state"));
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionExpired, id));

        await SweepAsync(c.Org, Morning(T.AddDays(4)));
        Assert.Equal(S(expired, "expired_at"), S(await InstanceRowAsync(fx, c.Org, id), "expired_at"));
        Assert.Equal(1L, await InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionExpired, id));
    }

    // ============================================================================ retention (WOM-50 AC6, K86)

    [Fact] // K86 / D25 / spec 13: inspection_instance, inspection_addendum and inspection_preuse_check are registered record types: regulated, never purged
    public async Task WOM50_AC6_GivenRecordTypes_WhenRead_ThenInspectionTablesRegulatedNeverPurged()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(
        [
            "inspection_addendum|app.inspection_addendum|true|false",
            "inspection_instance|app.inspection_instance|true|false",
            "inspection_preuse_check|app.inspection_preuse_check|true|false",
        ], await Sql.RowsAsync(owner, """
            SELECT t.code || '|' || t.table_name || '|' || t.regulated || '|' || t.purge_supported FROM rules.record_type t
            WHERE t.code IN ('inspection_instance','inspection_addendum','inspection_preuse_check') ORDER BY t.code COLLATE "C"
            """));
    }

    // ============================================================================ isolation and permissions (WOM-50 AC6, PMS-22 AC6, spec 9)

    [Fact] // WOM-50-AC6 / PMS-22-AC6 / spec 9 / E23: another organization 404 (read, result, addendum) and never lists A's rows; a Site-A Supervisor gets 404 on a Site-B instance and sees only Site-A rows and tiles (dueWithin=90 too); Auditor reads and exports but records 403; Planner records but corrects 403 and exports 403; Operator 403 on the tracker; the Auditor's allowed actions are fewer than the Administrator's
    public async Task WOM50_AC6_GivenTwoOrgsAndSites_WhenTrackerUsed_ThenScopeAndRolesHold()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-ins-iso-a");
        var b = await R3Pm.CtxAsync(fx, "r4r5-ins-iso-b");
        var siteA = Assert.Single(await InstancesOfPmAsync(fx, c.Org, await RegulatoryAsync(fx, c, [await AssetAsync(c)])));
        var siteBAsset = await R2Pm.AssetAsync(c, c.X.S.MotorClass, c.X.S.Site2Room);
        var siteB = Assert.Single(await InstancesOfPmAsync(fx, c.Org, await RegulatoryAsync(fx, c, [siteBAsset], site: c.Site2)));
        var (idA, idB) = (Gid(siteA, "id"), Gid(siteB, "id"));
        var supA = await R2Pm.UserAsync(fx, c, "SUP", "insisosup", c.Site);
        var auditor = await R2Pm.UserAsync(fx, c, "AUD", "insisoaud");
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "insisopln", c.Site);
        var operatorA = await R2Pm.UserAsync(fx, c, "OPR", "insisoopr", c.Site);

        await R2Pm.NotFoundAsync(await GetAsync(b.Admin, idA), "other organization reads");
        await R2Pm.NotFoundAsync(await RecordAsync(b.Admin, idA, PassBody(T.AddMonths(12))), "other organization records");
        await R2Pm.NotFoundAsync(await AddendumAsync(b.Admin, idA, AddendumBody(InspectionAddendumKinds.Note)), "other organization adds an addendum");
        Assert.DoesNotContain(R1b.Items(await ListOkAsync(b.Admin, "tab=tracker")), i => S(i, "id") == idA.ToString() || S(i, "id") == idB.ToString());

        await R2Pm.NotFoundAsync(await GetAsync(supA.Client, idB), "Site-A supervisor reads a Site-B instance");
        var scoped = await ListOkAsync(supA.Client, "tab=tracker&dueWithin=90");
        Assert.Contains(R1b.Items(scoped), i => S(i, "id") == idA.ToString());
        Assert.All(R1b.Items(scoped), i => Assert.Equal(c.Site.ToString(), S(i, "siteId")));
        var all = await ListOkAsync(c.Admin, "tab=tracker&dueWithin=90");
        Assert.Contains(R1b.Items(all), i => S(i, "id") == idB.ToString());
        Assert.True((int)all["tiles"]!["due30"]! > (int)scoped["tiles"]!["due30"]!, "the Site-B instance counts in the administrator's tile only");

        var audView = await ViewAsync(auditor.Client, idA);
        await ExportOkAsync(auditor.Client);
        await R1b.StatusAsync(await RecordAsync(auditor.Client, idA, PassBody(T.AddMonths(12))), HttpStatusCode.Forbidden, "auditor records");
        Assert.DoesNotContain(InspectionActions.RecordResult, Allowed(audView)); // K88: controls disabled with the reason
        Assert.DoesNotContain(InspectionActions.Schedule, Allowed(audView));
        var adminView = await ViewAsync(c.Admin, idA);
        Assert.Contains(InspectionActions.RecordResult, Allowed(adminView));
        Assert.Contains(InspectionActions.Schedule, Allowed(adminView));

        await R1b.StatusAsync(await ListAsync(operatorA.Client, "tab=tracker"), HttpStatusCode.Forbidden, "operator reads the tracker");
        var opRead = await GetAsync(operatorA.Client, idA);
        Assert.True(opRead.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"operator reads an instance: {(int)opRead.StatusCode}");

        Assert.Equal(InspectionStates.Sealed, S(await PassAndSealAsync(fx, c, planner.Client, idA, PassBody(T.AddMonths(12)), c.Admin), "state")); // the administrator is not the recorder here
        await R1b.StatusAsync(await AddendumAsync(planner.Client, idA, AddendumBody(InspectionAddendumKinds.Correction, "Typo (synthetic)",
            after: new Dictionary<string, object?> { ["certificateNumber"] = "X" })), HttpStatusCode.Forbidden, "planner correction");
        await R1b.StatusAsync(await ExportAsync(planner.Client), HttpStatusCode.Forbidden, "planner export");
    }
}
