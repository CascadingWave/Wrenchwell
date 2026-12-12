using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Csv = Wrenchwell.Tests.Integration.Run4.R4Pm.Csv;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 Gate 4 self-close review (/code-review medium 67b1d1d...43bcc15, Podium2_Environment_Notes.md CR-1): red-first tests, each with its
/// sibling path, for the confirmed findings CR-1 (PM loop guard misses the "(pm)" actor of WorkOrderGeneration.AsSystemAsync), CR-2 (the PM
/// export hides a visible class target when the same class is targeted at a hidden site), CR-4 (a person who changed the targets of a
/// regulated draft could still activate it), CR-5 (a clock correction could push the due by the cap on a template allowing no extensions) and
/// CR-6 (the work order view names its PM cycle, the field the server's Run 3 schedule refusal keys on). Every test owns its organization.
/// </summary>
public sealed class Gate4SelfReviewTests(TestDatabase fx)
{
    private static DateOnly T => G4S1.T;

    private static string Key(string name) => "r4g4cr-" + name;

    // ============================================================================ CR-1 PM loop guard: both PM system actor names

    private async Task<(R2Pm.Ctx C, Guid Pm, Guid Wo)> EventPmWithOrderAsync(string key)
    {
        var c = await R3Pm.CtxAsync(fx, Key(key));
        var asset = await R3Pm.NewAssetAsync(c);
        var wo = WoQa.Id(await WoQa.CreateOkAsync(c.Admin, WoQa.NewWo(c.X, title: "Ordinary order on the event asset (CR-1)", assets: [asset])));
        var view = await R3Pm.ActivateAsync(fx, c, R4Pm.BodyWith(c, asset, [R4Pm.EventTrigger(PmEventCodes.WorkOrderCompleted)]));
        await R4Pm.SweepAsync(c.Org);
        return (c, R1b.Id(view), wo);
    }

    [Fact] // CR-1: an allow-listed event row written as the PM work actor of WorkOrderGeneration.AsSystemAsync ("Wrenchwell system (pm)": Generate now by a person, PM follow-ups) never triggers an event PM: no cycle, no order
    public async Task CR1_GivenEventRowWrittenByPmWorkActor_WhenSwept_ThenNoCycle()
    {
        var (c, pm, wo) = await EventPmWithOrderAsync("cr1-pm-work");
        Assert.Empty(await R3Pm.CyclesAsync(fx, c.Org, pm));

        await G4S1.ForgeJobRowAsync(fx, c.Org, "workorders.workorder.completed", wo, $"{SystemActor.Name} (pm)");
        await R4Pm.SweepAsync(c.Org);

        Assert.Empty(await R3Pm.CyclesAsync(fx, c.Org, pm));
        Assert.Empty(await R3Pm.OrdersAsync(fx, c.Org, pm));
    }

    [Fact] // CR-1 sibling: a job whose name only CONTAINS "pm" elsewhere (the reminder job) is still an ordinary event: one cycle
    public async Task CR1_GivenEventRowWrittenByReminderJob_WhenSwept_ThenOneCycle()
    {
        var (c, pm, wo) = await EventPmWithOrderAsync("cr1-other");

        await G4S1.ForgeJobRowAsync(fx, c.Org, "workorders.workorder.completed", wo, $"{SystemActor.Name} ({Wrenchwell.Hosting.ReminderJobs.Kind})");
        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await R3Pm.CyclesAsync(fx, c.Org, pm));
    }

    // ============================================================================ CR-2 export key of a class target carries its site

    private async Task<(R2Pm.Ctx C, Guid Pm, string Name, Guid Class)> ClassTwoSitePmAsync(string key)
    {
        var c = await R2Pm.SetupAsync(fx, Key(key));
        var cls = await fx.ClassAsync(c.Org, "CR2 class " + Guid.NewGuid().ToString("N")[..6]);
        var name = "QAC" + Guid.NewGuid().ToString("N")[..8] + " class two sites";
        var pm = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c, name: name, targets: [R2Pm.ClassTarget(cls, c.Site), R2Pm.ClassTarget(cls, c.Site2)])));
        return (c, pm, name, cls);
    }

    private Task<long> LiveClassTargetAsync(Guid org, Guid pm, Guid cls, Guid site) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pm_target WHERE pm_schedule_id = @p AND asset_class_id = @c AND site_id = @s AND removed_at IS NULL",
            ("p", pm), ("c", cls), ("s", site));

    [Fact] // CR-2: a Site-A-only exporter of a PM targeting class X at Site A and at Site B gets X@A in the class column (the hidden X@B must not hide it); Site B's id never appears
    public async Task CR2_GivenSameClassAtTwoSites_WhenSiteAOnlyUserExports_ThenSiteAClassTargetWritten()
    {
        var (c, _, name, cls) = await ClassTwoSitePmAsync("cr2-export");
        var limited = await R7.RoleUserAsync(fx, c, "cr2exp", [c.Site], "scheduling.view", "scheduling.export");

        var text = await R4Pm.ExportOkAsync(limited.Client, q: name);
        var rows = Csv.Parse(text);
        var row = Assert.Single(rows.Skip(1), r => r.Length > 1);
        var cell = row[Csv.Col(rows[0], ["class_targets"])];

        Assert.Contains(cls.ToString(), cell, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(c.Site.ToString(), cell, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(c.Site2.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // CR-2 round trip: the Site-A-only user's import of its own export is never an update or proposal and leaves BOTH class targets live (X@A not silently removed, X@B kept)
    public async Task CR2_GivenSameClassAtTwoSites_WhenSiteAOnlyRoundTrip_ThenBothClassTargetsKept()
    {
        var (c, pm, name, cls) = await ClassTwoSitePmAsync("cr2-roundtrip");
        var limited = await R7.RoleUserAsync(fx, c, "cr2rt", [c.Site], "scheduling.view", "scheduling.export", "scheduling.create", "scheduling.edit");
        var text = await R4Pm.ExportOkAsync(limited.Client, q: name);

        var report = await R4Pm.PreviewOkAsync(limited.Client, text, "cr2-roundtrip.csv");
        Assert.True(R4Pm.N(report, "updates") == 0 && R4Pm.N(report, "proposals") == 0, $"own export round trip changes nothing: {report.ToJsonString()}");
        if (R4Pm.Errors(report).Length == 0) await R4Pm.CommitOkAsync(limited.Client, R4Pm.BatchId(report));

        Assert.Equal(1L, await LiveClassTargetAsync(c.Org, pm, cls, c.Site));
        Assert.Equal(1L, await LiveClassTargetAsync(c.Org, pm, cls, c.Site2));
    }

    // ============================================================================ CR-4 targets edit of a regulated draft blocks activation

    [Fact] // CR-4: a Planner creates a regulated Draft, a Supervisor changes ONLY its targets (adds an asset): the Supervisor is not offered activate and gets 403 pm_separation_of_duties; the PM stays Draft; the second administrator activates it
    public async Task CR4_GivenRegulatedDraftWithTargetsEditBySupervisor_WhenSupervisorActivates_Then403()
    {
        var c = await R2Pm.SetupAsync(fx, Key("cr4-targets"));
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "cr4pln", c.Site);
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "cr4sup", c.Site);
        var id = R1b.Id(await R2Pm.CreateOkAsync(planner.Client, R2Pm.Regulated(R2Pm.Input(c))));
        var extra = await R3Pm.NewAssetAsync(c);

        await R1b.OkAsync(await R2Pm.EditAsync(sup.Client, id, i => i["targets"] = new List<Dictionary<string, object?>>
            { R2Pm.AssetTarget(c.X.PlainAsset, c.Site), R2Pm.AssetTarget(extra, c.Site) }), "supervisor adds a target to the draft");
        Assert.Equal(2, R1b.Items(await R2Pm.ViewAsync(c.Admin, id), "targets").Length);

        Assert.DoesNotContain("activate", R2Pm.Allowed(await R2Pm.ViewAsync(sup.Client, id)));
        await R1b.CodeAsync(await R2Pm.ActivateAsync(sup.Client, id), HttpStatusCode.Forbidden, SchedulingCodes.SeparationOfDuties, "targets editor activates");
        Assert.Equal(PmStates.Draft, (string?)(await R2Pm.ViewAsync(c.Admin, id))["state"]);

        var admin2 = await R2Pm.Admin2Async(fx, c);
        Assert.Equal(PmStates.Active, (string?)(await R2Pm.ActivateOkAsync(admin2, id))["state"]);
    }

    // CR-4 sibling path: G4A1_GivenRegulatedDraftWithNonProtectedEditBySupervisor_WhenSupervisorActivates_ThenActive (estimated hours only: still activates)

    [Fact] // CR-12 (delta review): a Supervisor who changes ONLY the job plan (checklist template) of a Planner's regulated draft is not offered activate and gets 403 pm_separation_of_duties
    public async Task CR12_GivenRegulatedDraftWithJobPlanEditBySupervisor_WhenSupervisorActivates_Then403()
    {
        var c = await R2Pm.SetupAsync(fx, Key("cr12-jobplan"));
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "cr12pln", c.Site);
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "cr12sup", c.Site);
        var id = R1b.Id(await R2Pm.CreateOkAsync(planner.Client, R2Pm.Regulated(R2Pm.Input(c))));
        var plan = await R3Pm.JobPlanAsync(c, "CR12 weaker plan " + Guid.NewGuid().ToString("N")[..4]);

        await R1b.OkAsync(await R2Pm.EditAsync(sup.Client, id, i => i["checklistTemplateId"] = plan), "supervisor swaps the job plan of the draft");

        Assert.DoesNotContain("activate", R2Pm.Allowed(await R2Pm.ViewAsync(sup.Client, id)));
        await R1b.CodeAsync(await R2Pm.ActivateAsync(sup.Client, id), HttpStatusCode.Forbidden, SchedulingCodes.SeparationOfDuties, "job plan editor activates");
        Assert.Equal(PmStates.Draft, (string?)(await R2Pm.ViewAsync(c.Admin, id))["state"]);
    }

    // ============================================================================ CR-11 extension cap counts from the earliest recorded start

    [Fact] // CR-11 (delta review): template cap 40 days, one extension. A correction moves the start 8 days later (due start+38, allowed by K157). An extension to first start + 45 is refused 422 (the cap counts from the FIRST recorded start); sibling path in the same clock: an extension to first start + 40 is accepted
    public async Task CR11_GivenStartCorrectedLater_WhenExtensionPastFirstStartCap_Then422AndInsideCapAccepted()
    {
        var x = await WoQa.SetupAsync(fx, Key("cr11-ext"));
        var today = R1b.LocalToday(R1b.Chicago);
        var tid = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(30, extensionMaxCount: 1, extensionCapDays: 40, effectiveFrom: today)));
        await R1b.BackdateTemplateAsync(fx, tid, today.AddDays(-90));
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        await R1b.BackdateOrderAsync(fx, wo, 25);
        var clock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow.AddDays(-20)));
        var first = R1b.ParseDay(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["startLocalDate"]);

        await R1b.OkAsync(await R1b.CorrectAsync(x.Admin, wo, clock, DateTimeOffset.UtcNow.AddDays(-12), "Event logged eight days late (synthetic)"), "correct the start later");
        Assert.Equal(first.AddDays(38), R1b.ParseDay(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["dueLocalDate"]));

        await R1b.FieldErrorAsync(await R1b.ExtendAsync(x.Admin, wo, clock, first.AddDays(45), "Parts on back order (synthetic)"),
            "extension past the cap from the first recorded start", "newDueLocalDate");
        await R3Pm.OkOrCreatedAsync(await R1b.ExtendAsync(x.Admin, wo, clock, first.AddDays(40), "Parts on back order (synthetic)"), "extension inside the cap from the first start");
    }

    // ============================================================================ CR-15 no correction of a clock with an extension

    [Fact] // CR-15 (second delta review, conservative): a clock with a PENDING extension request, and then with an APPROVED extension, refuses a start correction 409 ins/clock invalid transition; nothing is written and the approved due stays (sibling path: CR5_GivenTemplateWithoutExtensions_WhenCorrectedEarlier_ThenDueRecomputed and G4A8 earlier-start correction without extensions still work)
    public async Task CR15_GivenClockWithExtension_WhenCorrected_Then409AndApprovedDueKept()
    {
        var x = await WoQa.SetupAsync(fx, Key("cr15-ext"));
        var today = R1b.LocalToday(R1b.Chicago);
        var tid = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(30, extensionMaxCount: 1, extensionCapDays: 60, effectiveFrom: today)));
        await R1b.BackdateTemplateAsync(fx, tid, today.AddDays(-90));
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        await R1b.BackdateOrderAsync(fx, wo, 25);
        var clock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow.AddDays(-20)));
        var start = R1b.ParseDay(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["startLocalDate"]);
        await R3Pm.OkOrCreatedAsync(await R1b.ExtendAsync(x.Admin, wo, clock, start.AddDays(50), "Parts on back order (synthetic)"), "request an extension");

        var pending = await R1b.CorrectAsync(x.Admin, wo, clock, DateTimeOffset.UtcNow.AddDays(-19), "Event logged a day late (synthetic)");
        Assert.Equal(HttpStatusCode.Conflict, pending.StatusCode);

        var ext = R1b.Id(R1b.Items(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock), "extensions").Single());
        await R1b.OkAsync(await R1b.DecideAsync(await fx.Admin2Async(x.O), wo, clock, ext, approve: true), "approve the extension");
        var approved = await R1b.CorrectAsync(x.Admin, wo, clock, DateTimeOffset.UtcNow.AddDays(-19), "Event logged a day late (synthetic)");
        Assert.Equal(HttpStatusCode.Conflict, approved.StatusCode);

        Assert.Equal(0L, await R1b.CorrectionRowsAsync(fx, x.Org, clock));
        var d = R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock);
        Assert.Equal(start.AddDays(50), R1b.ParseDay(d["dueLocalDate"]));
        Assert.Equal("extended", (string?)d["status"]);
    }

    // ============================================================================ CR-16 any non-cosmetic draft edit blocks activation (fail closed)

    [Fact] // CR-16 (second delta review): a Supervisor who changes ONLY the lead time of a Planner's regulated draft (when its orders are made) is not offered activate and gets 403 pm_separation_of_duties (sibling path: G4A1 estimated-hours-only edit still activates)
    public async Task CR16_GivenRegulatedDraftWithLeadTimeEdit_WhenEditorActivates_Then403()
    {
        var c = await R2Pm.SetupAsync(fx, Key("cr16-lead"));
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "cr16pln", c.Site);
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "cr16sup", c.Site);
        var id = R1b.Id(await R2Pm.CreateOkAsync(planner.Client, R2Pm.Regulated(R2Pm.Input(c))));
        var lead = (int?)(await R2Pm.ViewAsync(c.Admin, id))["leadTimeDays"] ?? 0;

        await R1b.OkAsync(await R2Pm.EditAsync(sup.Client, id, i => i["leadTimeDays"] = lead + 7), "supervisor changes the lead time");
        Assert.Equal(lead + 7, (int?)(await R2Pm.ViewAsync(c.Admin, id))["leadTimeDays"]);

        Assert.DoesNotContain("activate", R2Pm.Allowed(await R2Pm.ViewAsync(sup.Client, id)));
        await R1b.CodeAsync(await R2Pm.ActivateAsync(sup.Client, id), HttpStatusCode.Forbidden, SchedulingCodes.SeparationOfDuties, "lead time editor activates");
    }

    // ============================================================================ CR-17 resolved values and the revert of a mistaken correction

    [Fact] // CR-17 (third delta review): a Supervisor who only renames a Planner's regulated draft, sending leadTimeDays null (the rule default, what the import and a minimal client send), is NOT made a protected editor: activate is offered and succeeds
    public async Task CR17_GivenRenameWithNullLeadTime_WhenSupervisorActivates_ThenActive()
    {
        var c = await R2Pm.SetupAsync(fx, Key("cr17-rename"));
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "cr17pln", c.Site);
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "cr17sup", c.Site);
        var id = R1b.Id(await R2Pm.CreateOkAsync(planner.Client, R2Pm.Regulated(R2Pm.Input(c))));

        await R1b.OkAsync(await R2Pm.EditAsync(sup.Client, id, i => { i["name"] = R2Pm.Unique(); i["leadTimeDays"] = null; i["kind"] = null; }), "supervisor renames the draft");

        Assert.Contains("activate", R2Pm.Allowed(await R2Pm.ViewAsync(sup.Client, id)));
        Assert.Equal(PmStates.Active, (string?)(await R2Pm.ActivateOkAsync(sup.Client, id))["state"]);
    }

    [Fact] // CR-17 (third delta review): a mistaken correction that moved the start 3 days EARLIER can be reverted to the original start (template cap 30 with extensions): the bound counts from the earlier of the original and the corrected start being set; two correction rows, due back to the original
    public async Task CR17_GivenMistakenEarlierCorrection_WhenRevertedToOriginalStart_ThenAccepted()
    {
        var x = await WoQa.SetupAsync(fx, Key("cr17-revert"));
        var today = R1b.LocalToday(R1b.Chicago);
        var tid = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(30, extensionMaxCount: 1, extensionCapDays: 30, effectiveFrom: today)));
        await R1b.BackdateTemplateAsync(fx, tid, today.AddDays(-90));
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        await R1b.BackdateOrderAsync(fx, wo, 25);
        var startAt = DateTimeOffset.UtcNow.AddDays(-20);
        var clock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, tid, startAt));
        var d0 = R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock);
        var due0 = R1b.ParseDay(d0["dueLocalDate"]);

        await R1b.OkAsync(await R1b.CorrectAsync(x.Admin, wo, clock, startAt.AddDays(-3), "Entered as three days earlier by mistake (synthetic)"), "mistaken earlier correction");
        await R1b.OkAsync(await R1b.CorrectAsync(x.Admin, wo, clock, startAt, "Back to the start actually recorded (synthetic)"), "revert to the original start");

        Assert.Equal(due0, R1b.ParseDay(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["dueLocalDate"]));
        Assert.Equal(2L, await R1b.CorrectionRowsAsync(fx, x.Org, clock));
    }

    // ============================================================================ CR-5 correction bound on a template without extensions

    private async Task<(WoQa.Ctx X, Guid Wo, Guid Clock, DateOnly Due)> NoExtensionClockAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, Key(key));
        var today = R1b.LocalToday(R1b.Chicago);
        var tid = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(30, extensionMaxCount: 0, extensionCapDays: null, effectiveFrom: today, capDays: 40)));
        await R1b.BackdateTemplateAsync(fx, tid, today.AddDays(-90));
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        await R1b.BackdateOrderAsync(fx, wo, 25);
        var clock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow.AddDays(-20)));
        var due = R1b.ParseDay(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["dueLocalDate"]);
        return (x, wo, clock, due);
    }

    [Fact] // CR-5: on a template that allows NO extensions (count 0, cap 40 days), a correction to a later start that moves the due past the original due (but inside start + 40) is refused 422 newStartAt and nothing is written
    public async Task CR5_GivenTemplateWithoutExtensions_WhenCorrectionMovesDueLater_Then422AndNothingWritten()
    {
        var (x, wo, clock, due) = await NoExtensionClockAsync("cr5-later");

        await R1b.FieldErrorAsync(await R1b.CorrectAsync(x.Admin, wo, clock, DateTimeOffset.UtcNow.AddDays(-15), "Event was really five days later (synthetic)"),
            "correction pushes the due on a template without extensions", "newStartAt", "startAt", "dueLocalDate");

        Assert.Equal(0L, await R1b.CorrectionRowsAsync(fx, x.Org, clock));
        Assert.Equal(0L, await R1b.DeadlineAuditAsync(fx, x.Org, R1b.ClockRetargeted, wo));
        Assert.Equal(due, R1b.ParseDay(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["dueLocalDate"]));
    }

    [Fact] // CR-5 sibling: on the same template a correction to an EARLIER start (after the order's creation) is accepted: due recomputed, one correction row
    public async Task CR5_GivenTemplateWithoutExtensions_WhenCorrectedEarlier_ThenDueRecomputed()
    {
        var (x, wo, clock, _) = await NoExtensionClockAsync("cr5-earlier");
        var at = DateTimeOffset.UtcNow.AddDays(-22);

        await R1b.OkAsync(await R1b.CorrectAsync(x.Admin, wo, clock, at, "Reported two days earlier (synthetic)"), "correct to an earlier start");

        Assert.Equal(SiteDateMath.ToSiteLocalDate(at, R1b.Chicago).AddDays(30), R1b.ParseDay(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["dueLocalDate"]));
        Assert.Equal(1L, await R1b.CorrectionRowsAsync(fx, x.Org, clock));
    }

    // ============================================================================ CR-6 the work order view names its PM cycle

    [Fact] // CR-6: an order generated from a PM (Generate now) names its PM cycle in GET /work-orders/{id} (pmCycleId = work_order.pm_cycle_id), so the client keys the planning route on the field the server refuses on
    public async Task CR6_GivenGeneratedOrder_WhenRead_ThenViewNamesPmCycle()
    {
        var c = await R3Pm.CtxAsync(fx, Key("cr6-generated"));
        var asset = await R3Pm.NewAssetAsync(c);
        var view = await R3Pm.ActivateAsync(fx, c, R3Pm.Body(c, asset, R2Pm.Monthly(T.AddDays(3))));
        await R3Pm.OkOrCreatedAsync(await R3Pm.GenerateNowAsync(c.Admin, R3Pm.InstanceId(view)), "generate now");
        var row = Assert.Single(await R3Pm.OrdersAsync(fx, c.Org, R1b.Id(view)));
        var cycle = (string?)row["pm_cycle_id"];
        Assert.False(string.IsNullOrEmpty(cycle), "pre-condition: the generated order has a cycle");

        var wo = await R1b.OkAsync(await c.Admin.GetAsync($"/api/v1/work-orders/{(string?)row["id"]}"), "GET generated order");
        Assert.Equal(cycle, (string?)wo["pmCycleId"]);
    }

    [Fact] // CR-6 sibling: a manual order names no PM cycle (pmCycleId null)
    public async Task CR6_GivenManualOrder_WhenRead_ThenNoPmCycle()
    {
        var x = await WoQa.SetupAsync(fx, Key("cr6-manual"));
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));

        var view = await R1b.OkAsync(await x.Admin.GetAsync($"/api/v1/work-orders/{wo}"), "GET manual order");
        Assert.Null((string?)view["pmCycleId"]);
    }
}
