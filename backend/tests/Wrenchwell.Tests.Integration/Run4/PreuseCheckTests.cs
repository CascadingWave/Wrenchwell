using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R5Ins;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R5, pre-use checks (PMS-23 AC1-AC5; Functional Spec Inspections v1 sections 6.2, 7.4, 9, 14 E19/E20; forks K81, K88). Assumptions
/// I1-I8 in R5Support, G1-G6 (R3Support). Also:
/// P1. Every test owns its organization and sets the site's weekly pattern through the existing calendar route (I7): all seven days working
///     unless the test is about the pattern, so "today" is always a working day for the submission tests.
/// P2. The check view (GET .../preuse/{cycleId}) and the submit need checklists.execute at the asset's site (K81); out of site or organization 404.
/// P3. The defect order is found through inspection_preuse_check.defect_work_order_id (its source value is the Developer's, K81).
/// P4. A missed day is set up as a past cycle row (superuser, A4: "the check was due two days ago and nobody did it"); the sweep then records
///     outcome missed and the Pre-use tab shows not_done for preuse_missed_visible_days days.
/// P5. K98: every submission also creates one inspection_instance (tier preuse, source preuse_submission, the PM, its instance, the cycle and the
///     asset; recorded by = the submitter): Sealed with sealed_by = the submitter when all pass (the operator's own record), Failed with
///     follow_up_work_order_id = the defect order when a step fails. PreuseCheckView.InspectionId carries its id.
/// P6. K98 correction (PMS-23 AC4 second half): POST /scheduling/inspections/{inspectionId}/addenda kind correction. The submitter correcting
///     their own submission answers 403 ins_separation_of_duties (asserted with the code for an Administrator submitter, who holds
///     scheduling.approve; an Operator submitter is asserted 403 only, as the permission check may answer first); a site Supervisor is accepted.
///     The correction's After carries a note key only (QA assumption: K98 names no correctable field set for a pre-use record).
/// Red until the round exists.
/// </summary>
public sealed class PreuseCheckTests(TestDatabase fx)
{
    private const string Horn = "Horn works";
    private const string Forks = "Forks free of cracks";

    private sealed record Setup(R2Pm.Ctx C, Guid Asset, Guid Pm, Guid Checklist);

    /// <summary>All days working at both sites, a pre-use PM on a new Site-A asset, swept now.</summary>
    private async Task<Setup> SetupAsync(string key, bool sweep = true)
    {
        var c = await R3Pm.CtxAsync(fx, key);
        await AllDaysWorkingAsync(c.Admin, c.Site);
        await AllDaysWorkingAsync(c.Admin, c.Site2);
        var checklist = await PreuseChecklistAsync(c);
        var asset = await R3Pm.NewAssetAsync(c);
        var pm = await PreusePmAsync(c, asset, checklist);
        if (sweep) await SweepAsync(c.Org);
        return new Setup(c, asset, pm, checklist);
    }

    private async Task<JsonObject?> CycleOfDayAsync(Guid org, Guid pm, DateOnly day) =>
        (await CycleRowsAsync(fx, org, pm)).SingleOrDefault(x => S(x, "cycle_key") == R1b.Day(day));

    private async Task<Guid> TodayCycleAsync(Guid org, Guid pm, string zone = Chicago)
    {
        var cycle = await CycleOfDayAsync(org, pm, R1b.LocalToday(zone));
        Assert.True(cycle is not null, "today's pre-use cycle exists (keyed by the site-local date)");
        return Gid(cycle!, "id");
    }

    // ============================================================================ PMS-23 AC1 all pass

    [Fact] // PMS-23-AC1 / K81: today's check is a cycle (trigger_kind calendar, key = site-local date, NO order); an Operator at the site opens it (the checklist's steps) and submits all pass: stamped with the user and server time, device time and device id stored, site zone kept, no order, cycle completed, the Pre-use tab shows done; scheduling.inspection.performed once
    public async Task PMS23_AC1_GivenOperator_WhenAllPassSubmitted_ThenStampedNoOrderCycleCompleted()
    {
        var s = await SetupAsync("r4r5-pre-pass");
        var c = s.C;
        var op = await R2Pm.UserAsync(fx, c, "OPR", "prepassop", c.Site);
        var cycleId = await TodayCycleAsync(c.Org, s.Pm);
        var cycle = (await CycleRowsAsync(fx, c.Org, s.Pm)).Single(x => S(x, "id") == cycleId.ToString());
        Assert.Equal("calendar", S(cycle, "trigger_kind"));
        Assert.Null(cycle["work_order_id"]);
        Assert.Empty(await R3Pm.OrdersAsync(fx, c.Org, s.Pm));

        var view = await PreuseCheckOkAsync(op.Client, cycleId);
        Assert.Equal(new[] { Horn, Forks }, R1b.Items(view, "steps").Select(x => S(x, "label")).ToArray());
        Assert.Equal(s.Asset.ToString(), S(view, "assetId"));
        Assert.Null(view["submissionId"]);
        var clientTime = DateTimeOffset.UtcNow.AddMinutes(-2);
        var started = DateTimeOffset.UtcNow;

        var submitted = await SubmitPreuseOkAsync(op.Client, cycleId, PreuseBody(view, clientTime: clientTime, deviceId: "qa-phone-320"));

        Assert.NotNull(submitted["submissionId"]);
        Assert.Equal(op.Id.ToString(), S(submitted, "submittedBy"));
        Assert.True(B(submitted, "allPass"));
        Assert.Null(submitted["defectWorkOrderId"]);
        var row = Assert.Single(await PreuseRowsAsync(fx, c.Org, s.Pm));
        Assert.Equal(op.Id.ToString(), S(row, "submitted_by"));
        Assert.Equal(cycleId.ToString(), S(row, "pm_cycle_id"));
        Assert.Equal(s.Asset.ToString(), S(row, "asset_id"));
        Assert.Equal(c.Site.ToString(), S(row, "site_id"));
        Assert.Equal(Chicago, S(row, "site_tz_id"));
        Assert.Equal("qa-phone-320", S(row, "device_id"));
        Assert.True(B(row, "all_pass"));
        Assert.Null(row["defect_work_order_id"]);
        var at = DateTimeOffset.Parse(S(row, "submitted_at")!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(at >= started.AddSeconds(-5) && at <= DateTimeOffset.UtcNow.AddSeconds(5), $"submitted_at {at} is the server time");
        var device = DateTimeOffset.Parse(S(row, "client_time")!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(Math.Abs((device - clientTime).TotalSeconds) < 2, "the device time is stored beside it");
        Assert.Equal(2, row["results"]!.AsArray().Count);

        Assert.Empty(await R3Pm.OrdersAsync(fx, c.Org, s.Pm));
        Assert.Empty(await R3Pm.OrdersOnAssetAsync(fx, c.Org, s.Asset));
        Assert.Equal(PmCycleOutcomes.Completed, S(await CycleOfDayAsync(c.Org, s.Pm, T) ?? new JsonObject(), "outcome"));
        Assert.Equal(1L, await PreuseAuditAsync(fx, c.Org, SchedulingEvents.InspectionPerformed, cycleId));
        Assert.Equal(0L, await PreuseAuditAsync(fx, c.Org, SchedulingEvents.InspectionFailed, cycleId));
        var tab = await PreuseListOkAsync(c.Admin);
        Assert.Equal("done", S(tab.Single(x => S(x, "cycleId") == cycleId.ToString()), "status"));

        // K98: the submission is also a Sealed preuse inspection instance, recorded and sealed by the submitter
        var inspectionId = GidN(submitted, "inspectionId");
        Assert.NotNull(inspectionId);
        Assert.Equal(inspectionId.ToString(), S(await PreuseCheckOkAsync(op.Client, cycleId), "inspectionId"));
        var ins = Assert.Single(await InstancesOfPmAsync(fx, c.Org, s.Pm));
        Assert.Equal(inspectionId.ToString(), S(ins, "id"));
        Assert.Equal(InspectionTiers.Preuse, S(ins, "tier"));
        Assert.Equal(InspectionSources.PreuseSubmission, S(ins, "source"));
        Assert.Equal(InspectionStates.Sealed, S(ins, "state"));
        Assert.Equal(cycleId.ToString(), S(ins, "pm_cycle_id"));
        Assert.NotNull(ins["pm_instance_id"]);
        Assert.Equal(s.Asset.ToString(), S(ins, "asset_id"));
        Assert.Equal(op.Id.ToString(), S(ins, "result_recorded_by"));
        Assert.Equal(op.Id.ToString(), S(ins, "sealed_by"));
        Assert.NotNull(ins["sealed_at"]);
        Assert.Null(ins["follow_up_work_order_id"]);
    }

    // ============================================================================ PMS-23 AC2 defect

    [Fact] // PMS-23-AC2 / E19 / K81: one failed item, submitted and double-tapped: the same submission both times, exactly ONE corrective order (type corrective) linked to the submission and the asset, the Site-A Supervisor notified once (inspection_defect), scheduling.inspection.failed once; the tab shows defect
    public async Task PMS23_AC2_GivenFailedItem_WhenSubmittedTwice_ThenOneCorrectiveOrderAndOneNotice()
    {
        var s = await SetupAsync("r4r5-pre-defect");
        var c = s.C;
        var op = await R2Pm.UserAsync(fx, c, "OPR", "predefop", c.Site);
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "predefsup", c.Site);
        var cycleId = await TodayCycleAsync(c.Org, s.Pm);
        var view = await PreuseCheckOkAsync(op.Client, cycleId);
        var body = PreuseBody(view, failing: [Forks]);

        var first = await SubmitPreuseOkAsync(op.Client, cycleId, body);
        var second = await SubmitPreuseOkAsync(op.Client, cycleId, body);

        Assert.Equal(S(first, "submissionId"), S(second, "submissionId"));
        var row = Assert.Single(await PreuseRowsAsync(fx, c.Org, s.Pm));
        Assert.False(B(row, "all_pass"));
        var defect = GidN(row, "defect_work_order_id");
        Assert.NotNull(defect);
        Assert.Equal(defect.ToString(), S(second, "defectWorkOrderId"));
        var orders = await R3Pm.OrdersOnAssetAsync(fx, c.Org, s.Asset);
        Assert.Equal(defect.ToString(), S(Assert.Single(orders), "id"));
        Assert.Equal(c.X.TypeCorrective.ToString(), S(orders[0], "type_id"));
        Assert.Single(await R3Pm.NotificationsAsync(fx, c.Org, sup.Id, DefectNotice));
        Assert.Equal(1L, await PreuseAuditAsync(fx, c.Org, SchedulingEvents.InspectionFailed, cycleId));
        Assert.Equal("defect", S((await PreuseListOkAsync(c.Admin)).Single(x => S(x, "cycleId") == cycleId.ToString()), "status"));

        // K98: ONE Failed preuse instance (double tap included) with the defect order linked
        var ins = Assert.Single(await InstancesOfPmAsync(fx, c.Org, s.Pm));
        Assert.Equal(S(first, "inspectionId"), S(second, "inspectionId"));
        Assert.Equal(S(ins, "id"), S(second, "inspectionId"));
        Assert.Equal(InspectionTiers.Preuse, S(ins, "tier"));
        Assert.Equal(InspectionSources.PreuseSubmission, S(ins, "source"));
        Assert.Equal(InspectionStates.Failed, S(ins, "state"));
        Assert.Equal(defect.ToString(), S(ins, "follow_up_work_order_id"));
        Assert.Equal(cycleId.ToString(), S(ins, "pm_cycle_id"));
        Assert.Equal(op.Id.ToString(), S(ins, "result_recorded_by"));

        var malformed = await SubmitPreuseAsync(op.Client, cycleId, new Dictionary<string, object?> { ["results"] = null, ["clientTime"] = null, ["deviceId"] = null });
        Assert.True(malformed.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity,
            $"a body after the submission never makes a second record: {(int)malformed.StatusCode}");
        Assert.Single(await PreuseRowsAsync(fx, c.Org, s.Pm));
        Assert.Single(await R3Pm.OrdersOnAssetAsync(fx, c.Org, s.Asset));
    }

    [Fact] // floor: a submission without results, with an unknown result value, or missing a step answers 422 (results); nothing is stored and the cycle stays open
    public async Task PMS23_GivenInvalidSubmission_WhenSubmitted_Then422AndNothingStored()
    {
        var s = await SetupAsync("r4r5-pre-invalid");
        var c = s.C;
        var cycleId = await TodayCycleAsync(c.Org, s.Pm);
        var view = await PreuseCheckOkAsync(c.Admin, cycleId);

        await R1b.FieldErrorAsync(await SubmitPreuseAsync(c.Admin, cycleId, new Dictionary<string, object?> { ["results"] = null, ["deviceId"] = "x" }), "no results", "results");
        var unknown = PreuseBody(view);
        ((List<Dictionary<string, object?>>)unknown["results"]!)[0]["result"] = "probably";
        await R1b.FieldErrorAsync(await SubmitPreuseAsync(c.Admin, cycleId, unknown), "unknown result", "results", "result");
        var partial = PreuseBody(view);
        ((List<Dictionary<string, object?>>)partial["results"]!).RemoveAt(1);
        await R1b.FieldErrorAsync(await SubmitPreuseAsync(c.Admin, cycleId, partial), "a step missing", "results");

        Assert.Empty(await PreuseRowsAsync(fx, c.Org, s.Pm));
        Assert.Equal(PmCycleOutcomes.Open, S((await CycleOfDayAsync(c.Org, s.Pm, T))!, "outcome"));
        await R2Pm.NotFoundAsync(await SubmitPreuseAsync(c.Admin, Guid.CreateVersion7(), PreuseBody(view)), "unknown cycle");
    }

    // ============================================================================ PMS-23 AC3 missed

    [Fact] // PMS-23-AC3 / P4: a check due two days ago never submitted: after the sweep its cycle is missed, the Pre-use tab shows not_done for that day, no order exists and nothing is back-filled; a day older than preuse_missed_visible_days is not listed
    public async Task PMS23_AC3_GivenDayWithoutSubmission_WhenTabOpened_ThenNotDoneAndNoOrder()
    {
        var s = await SetupAsync("r4r5-pre-missed");
        var c = s.C;
        var visible = await RuleIntAsync(fx, c.Org, "preuse_missed_visible_days");
        Assert.Equal(7, visible);
        var recent = await PastPreuseCycleAsync(fx, c.Org, s.Pm, T.AddDays(-2));
        var old = await PastPreuseCycleAsync(fx, c.Org, s.Pm, T.AddDays(-(visible + 3)));

        await SweepAsync(c.Org);

        var cycles = await CycleRowsAsync(fx, c.Org, s.Pm);
        Assert.Equal(PmCycleOutcomes.Missed, S(cycles.Single(x => S(x, "id") == recent.ToString()), "outcome"));
        var tab = await PreuseListOkAsync(c.Admin);
        var row = tab.Single(x => S(x, "cycleId") == recent.ToString());
        Assert.Equal("not_done", S(row, "status"));
        Assert.Equal(T.AddDays(-2), D(row, "dayLocalDate"));
        Assert.Null(row["submissionId"]);
        Assert.DoesNotContain(tab, x => S(x, "cycleId") == old.ToString());
        Assert.Empty(await PreuseRowsAsync(fx, c.Org, s.Pm));
        Assert.Empty(await R3Pm.OrdersOnAssetAsync(fx, c.Org, s.Asset));
        var late = await SubmitPreuseAsync(c.Admin, recent, PreuseBody(await PreuseCheckOkAsync(c.Admin, await TodayCycleAsync(c.Org, s.Pm))));
        Assert.True(late.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, $"a missed day is never back-filled: {(int)late.StatusCode}");
        Assert.Empty(await PreuseRowsAsync(fx, c.Org, s.Pm));
    }

    // ============================================================================ cadence (K81, K88)

    [Fact] // K81 / K88: one cycle per WORKING day: with a Monday-Friday pattern a Saturday makes no cycle; a closed day of the site calendar makes no cycle while the next working day does; no pre-use cycle ever carries an order
    public async Task PMS23_GivenWeeklyPatternAndClosedDay_WhenSwept_ThenCyclesOnlyOnWorkingDays()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-pre-cadence");
        await PatternAsync(c.Admin, c.Site, [1, 2, 3, 4, 5]);
        var asset = await R3Pm.NewAssetAsync(c);
        var pm = await PreusePmAsync(c, asset, await PreuseChecklistAsync(c));
        var saturday = R3Pm.NextWeekday(T.AddDays(1), DayOfWeek.Saturday);
        var closed = R3Pm.NextWeekday(saturday, DayOfWeek.Tuesday);
        await ClosedDayAsync(c.Admin, c.Site, closed);

        await SweepAsync(c.Org, Morning(saturday));
        await SweepAsync(c.Org, Morning(closed));
        await SweepAsync(c.Org, Morning(closed.AddDays(1)));

        Assert.Null(await CycleOfDayAsync(c.Org, pm, saturday));
        Assert.Null(await CycleOfDayAsync(c.Org, pm, saturday.AddDays(1)));
        Assert.Null(await CycleOfDayAsync(c.Org, pm, closed));
        Assert.NotNull(await CycleOfDayAsync(c.Org, pm, closed.AddDays(1)));
        Assert.All(await CycleRowsAsync(fx, c.Org, pm), x => Assert.Null(x["work_order_id"]));
        Assert.Empty(await R3Pm.OrdersOnAssetAsync(fx, c.Org, asset));
    }

    [Fact] // K88: Generate now on a pre-use instance (today a working day) creates today's cycle without an order; a sweep afterwards adds no second cycle for today
    public async Task PMS23_GivenWorkingToday_WhenGenerateNow_ThenTodaysCycleWithoutOrder()
    {
        var s = await SetupAsync("r4r5-pre-gennow", sweep: false);
        var instance = R3Pm.InstanceId(await R2Pm.ViewAsync(s.C.Admin, s.Pm));

        await R3Pm.OkOrCreatedAsync(await R3Pm.GenerateNowAsync(s.C.Admin, instance), "generate now (pre-use)");
        await SweepAsync(s.C.Org);

        var today = (await CycleRowsAsync(fx, s.C.Org, s.Pm)).Where(x => S(x, "cycle_key") == R1b.Day(T)).ToArray();
        Assert.Single(today);
        Assert.Null(today[0]["work_order_id"]);
        Assert.Empty(await R3Pm.OrdersOnAssetAsync(fx, s.C.Org, s.Asset));
    }

    // ============================================================================ PMS-23 AC4 role limits

    [Fact] // PMS-23-AC4 / spec 9 / K81 least privilege: an Operator at the site submits but cannot read the tracker, the PM list or edit the PM (403); a Technician at the site submits; a user without checklists.execute 403; an Operator of the other site 404
    public async Task PMS23_AC4_GivenRoles_WhenSubmittingAndEditing_ThenOnlyExecuteHoldersSubmitAndOperatorEditsNothing()
    {
        var s = await SetupAsync("r4r5-pre-roles", sweep: false);
        var c = s.C;
        var asset2 = await R3Pm.NewAssetAsync(c);
        var pm2 = await PreusePmAsync(c, asset2, s.Checklist);
        await SweepAsync(c.Org);
        var op = await R2Pm.UserAsync(fx, c, "OPR", "preroleop", c.Site);
        var opOther = await R2Pm.UserAsync(fx, c, "OPR", "preroleop2", c.Site2);
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "preroletec", c.Site);
        var viewer = await R3bQa.RoleUserAsync(fx, c.X, "previewer", "scheduling.view", "assets.view", "checklists.view");
        var (c1, c2) = (await TodayCycleAsync(c.Org, s.Pm), await TodayCycleAsync(c.Org, pm2));
        var body = PreuseBody(await PreuseCheckOkAsync(c.Admin, c1));

        await R1b.StatusAsync(await SubmitPreuseAsync(viewer.Client, c1, body), HttpStatusCode.Forbidden, "no checklists.execute");
        await R2Pm.NotFoundAsync(await SubmitPreuseAsync(opOther.Client, c1, body), "operator of the other site");
        await R2Pm.NotFoundAsync(await PreuseCheckAsync(opOther.Client, c1), "operator of the other site reads the check");
        Assert.Empty(await PreuseRowsAsync(fx, c.Org, s.Pm));

        await SubmitPreuseOkAsync(op.Client, c1, body);
        await SubmitPreuseOkAsync(tech.Client, c2, PreuseBody(await PreuseCheckOkAsync(tech.Client, c2)));
        Assert.Single(await PreuseRowsAsync(fx, c.Org, s.Pm));
        Assert.Single(await PreuseRowsAsync(fx, c.Org, pm2));

        await R1b.StatusAsync(await ListAsync(op.Client, "tab=tracker"), HttpStatusCode.Forbidden, "operator reads the tracker");
        await R1b.StatusAsync(await op.Client.GetAsync(R2Pm.Pm), HttpStatusCode.Forbidden, "operator reads the PM list");
        await R1b.StatusAsync(await R2Pm.EditAsync(op.Client, s.Pm, i => i["name"] = "Operator rename", reader: c.Admin), HttpStatusCode.Forbidden, "operator edits the PM");
    }

    // ============================================================================ PMS-23 AC4 correction by addendum (K98)

    [Fact] // PMS-23-AC4 / K98 / P6: a submitted check is corrected only by addendum on its inspection instance: the submitter correcting their own submission 403 (ins_separation_of_duties for an Administrator submitter); a Supervisor at the site is accepted; the original submission row and the check view are unchanged (frozen), the instance stays Sealed and its detail lists the correction addendum with its reason and effective date
    public async Task PMS23_AC4_GivenSubmittedCheck_WhenCorrected_ThenOnlyAnotherApproverByAddendumAndOriginalStays()
    {
        var s = await SetupAsync("r4r5-pre-correct", sweep: false);
        var c = s.C;
        var asset2 = await R3Pm.NewAssetAsync(c);
        var pm2 = await PreusePmAsync(c, asset2, s.Checklist);
        await SweepAsync(c.Org);
        var op = await R2Pm.UserAsync(fx, c, "OPR", "precorrop", c.Site);
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "precorrsup", c.Site);
        var (opCycle, adminCycle) = (await TodayCycleAsync(c.Org, s.Pm), await TodayCycleAsync(c.Org, pm2));
        var opSubmitted = await SubmitPreuseOkAsync(op.Client, opCycle, PreuseBody(await PreuseCheckOkAsync(op.Client, opCycle)));
        var adminSubmitted = await SubmitPreuseOkAsync(c.Admin, adminCycle, PreuseBody(await PreuseCheckOkAsync(c.Admin, adminCycle)));
        var opIns = Gid(opSubmitted, "inspectionId");
        var adminIns = Gid(adminSubmitted, "inspectionId");
        var originalRow = Assert.Single(await PreuseRowsAsync(fx, c.Org, s.Pm));
        var reason = "The operator ticked the horn by mistake; it was weak, not silent (synthetic)";
        Dictionary<string, object?> Correction() =>
            AddendumBody(InspectionAddendumKinds.Correction, reason, effective: T, after: new Dictionary<string, object?> { ["note"] = "Horn weak but audible (synthetic)" });

        await R1b.StatusAsync(await AddendumAsync(op.Client, opIns, Correction()), HttpStatusCode.Forbidden, "the operator corrects their own submission");
        await R1b.CodeAsync(await AddendumAsync(c.Admin, adminIns, Correction()), HttpStatusCode.Forbidden, InspectionCodes.SeparationOfDuties,
            "the administrator corrects their own submission");
        Assert.Empty(await AddendaRowsAsync(fx, c.Org, opIns));
        Assert.Empty(await AddendaRowsAsync(fx, c.Org, adminIns));

        await R3Pm.OkOrCreatedAsync(await AddendumAsync(sup.Client, opIns, Correction()), "a site supervisor corrects the operator's submission");
        await R3Pm.OkOrCreatedAsync(await AddendumAsync(sup.Client, adminIns, Correction()), "a site supervisor corrects the administrator's submission");

        var addendum = Assert.Single(await AddendaRowsAsync(fx, c.Org, opIns));
        Assert.Equal(InspectionAddendumKinds.Correction, S(addendum, "kind"));
        Assert.Equal(sup.Id.ToString(), S(addendum, "actor_id"));
        var row = Assert.Single(await PreuseRowsAsync(fx, c.Org, s.Pm));
        Assert.Equal(originalRow["results"]!.ToJsonString(), row["results"]!.ToJsonString()); // the original submission stays
        Assert.Equal(B(originalRow, "all_pass"), B(row, "all_pass"));
        Assert.Equal(S(originalRow, "submitted_by"), S(row, "submitted_by"));
        var check = await PreuseCheckOkAsync(op.Client, opCycle);
        Assert.Equal(opIns.ToString(), S(check, "inspectionId"));
        Assert.All(R1b.Items(check, "results"), r => Assert.Equal("pass", S(r, "result")));

        var view = await ViewAsync(sup.Client, opIns);
        Assert.Equal(InspectionStates.Sealed, S(view, "state"));
        Assert.Equal(InspectionSources.PreuseSubmission, S(view, "source"));
        Assert.Equal(op.Id.ToString(), S(view, "recordedBy"));
        var listed = Assert.Single(R1b.Items(view, "addenda"));
        Assert.Equal(InspectionAddendumKinds.Correction, S(listed, "kind"));
        Assert.Equal(reason, S(listed, "reason"));
        Assert.Equal(T, D(listed, "effectiveLocalDate"));
        Assert.Equal(InspectionStates.Sealed, S(await InstanceRowAsync(fx, c.Org, opIns), "state"));
    }

    // ============================================================================ PMS-23 AC5 time zone and isolation

    [Fact] // PMS-23-AC5 / E20: Site B in Auckland, Site A in Chicago: at Chicago 20:00 the sweep's day is the Chicago date for the Site-A check and already the next date for the Site-B check; a check submitted at Site B carries the Auckland zone and the Auckland day; another organization and a Site-A-only user get 404 on it; the submission row is frozen (superuser UPDATE WW001)
    public async Task PMS23_AC5_GivenSitesInTwoZones_WhenSweptAndSubmitted_ThenSiteLocalDayAndIsolation()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-pre-zone");
        var b = await R3Pm.CtxAsync(fx, "r4r5-pre-zone-b");
        await R1b.SetSiteZoneSqlAsync(fx, c.Site2, Auckland);
        await AllDaysWorkingAsync(c.Admin, c.Site);
        await AllDaysWorkingAsync(c.Admin, c.Site2);
        var checklist = await PreuseChecklistAsync(c);
        var chicagoPm = await PreusePmAsync(c, await R3Pm.NewAssetAsync(c), checklist);
        var aucklandAsset = await R2Pm.AssetAsync(c, c.X.S.MotorClass, c.X.S.Site2Room);
        var aucklandPm = await PreusePmAsync(c, aucklandAsset, checklist, c.Site2);
        var techA = await R2Pm.UserAsync(fx, c, "TEC", "prezonea", c.Site);
        var techB = await R2Pm.UserAsync(fx, c, "TEC", "prezoneb", c.Site2);

        await SweepAsync(c.Org);
        var cycle = await TodayCycleAsync(c.Org, aucklandPm, Auckland);
        var submitted = await SubmitPreuseOkAsync(techB.Client, cycle, PreuseBody(await PreuseCheckOkAsync(techB.Client, cycle)));
        Assert.Equal(Auckland, S(submitted, "siteTzId"));
        Assert.Equal(R1b.LocalToday(Auckland), D(submitted, "dayLocalDate"));
        Assert.Equal(Auckland, S(Assert.Single(await PreuseRowsAsync(fx, c.Org, aucklandPm)), "site_tz_id"));
        await R2Pm.NotFoundAsync(await PreuseCheckAsync(b.Admin, cycle), "other organization reads the check");
        await R2Pm.NotFoundAsync(await SubmitPreuseAsync(b.Admin, cycle, PreuseBody(submitted)), "other organization submits");
        await R2Pm.NotFoundAsync(await PreuseCheckAsync(techA.Client, cycle), "Site-A user reads a Site-B check");
        Assert.DoesNotContain(await PreuseListOkAsync(techA.Client), x => S(x, "cycleId") == cycle.ToString());
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            var ex = await Sql.RaisesAsync(super, "UPDATE app.inspection_preuse_check SET all_pass = NOT all_pass WHERE pm_cycle_id = @c", ("c", cycle));
            Assert.Equal("WW001", ex.SqlState);
        }

        var day = R3Pm.NextWeekday(T.AddDays(2), DayOfWeek.Tuesday);
        await SweepAsync(c.Org, R3Pm.At(Chicago, day, 20));

        Assert.NotNull(await CycleOfDayAsync(c.Org, chicagoPm, day));
        Assert.Null(await CycleOfDayAsync(c.Org, chicagoPm, day.AddDays(1)));
        Assert.NotNull(await CycleOfDayAsync(c.Org, aucklandPm, day.AddDays(1)));
        Assert.Equal(Auckland, S((await CycleOfDayAsync(c.Org, aucklandPm, day.AddDays(1)))!, "site_tz_id"));
    }
}
