using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R6a;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 Gate 4, stream 3 (planning, work orders, projects, availability): red-first tests for the CSE-C findings G4-C1 to G4-C5 and the cheap
/// lows G4-C6, G4-C8, G4-C9 (with the CSE-C inspection note), each with its sibling path, plus the cheap gap (work order list projectId filter and
/// create with projectId). Rulings: Runs\Run4\work\dev_scratch\briefs\g4_fixes.md (stream 3). Helpers: R6a (R6aSupport), R6b, R8, R5Ins, WoQa.
/// Assumptions encoded here (QA; the fix builder rules if they differ):
/// Q1. G4-C1: the Run 3 refusal is 409 with top-level code schedule_use_planning and its body names the route /scheduling/work-orders/.
/// Q2. G4-C2 / C3 / C4 (edit verb): a missing permission answers 403 (a bulk row is "refused"); C4's leak fix keeps 409 site_has_members.
/// Q3. G4-C9 inspection: block mode answers 422 with the schedule command's code schedule_hard_max_blocked; warn mode keeps the reason rule.
/// Q4. G4-C5 service account: driven through IPlanningService in a unit of work whose ActorContext is a real service account holding
///     scheduling.move by its credential scopes (machine keys cannot carry move through the API; the finding is about the code path).
/// Q5. Cheap gap: create with a project at another site, or an On hold project, is refused 409 or 422 with a top-level code; no order row.
/// Every test that enables a freeze rule owns its organization (G1).
/// </summary>
public sealed class Gate4Stream3Tests(TestDatabase fx)
{
    private const string UsePlanning = "schedule_use_planning";
    private const string SiteHasMembers = "site_has_members";
    private const string FieldChanged = "workorders.workorder.field_changed";

    private static string Key(string s) => "g4s3-" + s;

    private static DateOnly Tue => NextWeekday(Today().AddDays(7), DayOfWeek.Tuesday);

    // ------------------------------------------------------------------------------------------- local helpers

    private static async Task<HttpResponseMessage> TransitionScheduleAsync(ApiClient c, Guid wo, DateTimeOffset start) =>
        await WoQa.MoveAsync(c, wo, WoQa.Transition("schedule", await RvAsync(c, wo), scheduledStart: start));

    private static async Task<HttpResponseMessage> PatchDueAsync(ApiClient c, Guid wo, DateOnly due) =>
        await WoQa.PatchAsync(c, wo, new Dictionary<string, object?> { ["dueDate"] = Day(due), ["rowVersion"] = await RvAsync(c, wo) });

    private static object DueParams(DateOnly due, string reason = "Shutdown moved (synthetic)") =>
        new Dictionary<string, object?> { ["dueDate"] = Day(due), ["reason"] = reason };

    private async Task<string?> DueOfAsync(Guid org, Guid wo) => S(await OrderRowAsync(fx, org, wo), "due_date");

    private Task<long> FieldChangedAsync(Guid org, Guid wo) => R6bQa.AuditAsync(fx, org, FieldChanged, wo);

    private static readonly string[] MoveScopes = ["scheduling.move", "scheduling.view", "work_orders.view", "work_orders.edit"];

    /// <summary>Q4: a real service account and key; returns (account id, key id).</summary>
    private static async Task<(Guid Account, Guid Key)> ServiceAccountAsync(R2Pm.Ctx c)
    {
        var account = await R6.ServiceAccountAsync(c.Admin, R2Pm.AdminId(c), "QA planning gateway " + Guid.NewGuid().ToString("N")[..6], "work_orders.view");
        var key = await R6.KeyAsync(c.Admin, account, Today().AddDays(30), "work_orders.view");
        return (account, Guid.Parse((string)key["id"]!));
    }

    /// <summary>Q4: the schedule command run as the service account (credential scopes include scheduling.move).</summary>
    private Task<ScheduleResult> AsServiceAccountAsync(R2Pm.Ctx c, (Guid Account, Guid Key) sa, Guid wo, ScheduleCommand cmd) =>
        fx.RunAsync(c.Org, async sp =>
        {
            sp.GetRequiredService<ActorContext>().SetServiceAccount(c.Org, sa.Account, "QA planning gateway", sa.Key, MoveScopes);
            return await sp.GetRequiredService<IPlanningService>().ScheduleAsync(wo, cmd);
        });

    private static ScheduleCommand Cmd(DateTimeOffset start, int rowVersion, string? reasonCode = null, string? reasonText = null, string[]? confirm = null) =>
        new(null, null, null, start, null, reasonCode, reasonText, confirm ?? [], false, rowVersion, "dialog");

    /// <summary>G4-C8: projects.view/edit and work_orders.view on every site, plus work_orders.view_costs at the main site only (second assignment).</summary>
    private async Task<R3bQa.U> CostsAtMainSiteOnlyAsync(R2Pm.Ctx c)
    {
        var u = await R8.RoleUserAsync(fx, c, "g4c8", [], "projects.view", "projects.edit", "work_orders.view");
        var role = await Rb.CreatedAsync(await c.Admin.PostAsync("/api/v1/roles", new
        {
            name = $"QA G4 costs {Guid.NewGuid():N}"[..28], description = "G4 stream 3 QA role", sessionTimeoutOverrideMinutes = (int?)null,
            permissions = new[] { "work_orders.view", "work_orders.view_costs" }, rowVersion = (int?)null,
        }), "create role");
        await R2.OkJsonAsync(await c.Admin.PostAsync($"/api/v1/users/{u.Id}/role-assignments",
            new { roleId = R1b.Id(role), allSites = false, siteIds = new[] { c.Site }, reason = "G4 QA costs at one site" }));
        return u with { Client = await fx.SessionAsync(c.X.O.Org.Code, u.Email) };
    }

    // ============================================================================ G4-C1 (HIGH) the Run 3 schedule transition

    [Fact] // G4-C1: a PM order (pm_cycle_id) in block mode scheduled through POST /work-orders/{id}/transitions past its hard maximum: 409 schedule_use_planning naming the planning route; nothing written (status, start, status event, Run 3 scheduled audit, schedule_change, any schedule audit); also refused inside the maximum; the schedule command still works (control)
    public async Task G4C1_GivenPmOrderInBlockMode_WhenScheduledThroughRun3Transition_Then409UsePlanningAndNothingWritten()
    {
        var c = await CtxAsync(fx, Key("c1-pm"));
        var (pm, wo, _) = await PmOrderAsync(fx, c);
        var max = Today().AddDays(20);
        await SetHardMaxAsync(fx, c.Org, wo, max);
        await SetHardMaxModeAsync(fx, pm, PmHardMaxActions.Block);
        var status = S(await OrderRowAsync(fx, c.Org, wo), "status");
        var before = await AnyScheduleAuditAsync(fx, c.Org, wo);

        var json = await R1b.CodeAsync(await TransitionScheduleAsync(c.Admin, wo, At(max.AddDays(2), 9)), HttpStatusCode.Conflict, UsePlanning,
            "Run 3 schedule transition of a PM order past its hard maximum");
        Assert.Contains("/scheduling/work-orders/", json.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        await R1b.CodeAsync(await TransitionScheduleAsync(c.Admin, wo, At(max.AddDays(-2), 9)), HttpStatusCode.Conflict, UsePlanning,
            "Run 3 schedule transition of a PM order inside its hard maximum");

        var row = await OrderRowAsync(fx, c.Org, wo);
        Assert.Equal(status, S(row, "status"));
        Assert.Null(row["scheduled_start"]);
        Assert.Equal(0L, await fx.StatusEventsAsync(c.Org, wo, "schedule"));
        Assert.Equal(0L, await fx.AuditAsync(c.Org, WoScheduled, wo));
        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo));
        Assert.Equal(before, await AnyScheduleAuditAsync(fx, c.Org, wo));

        await ScheduleOkAsync(c.Admin, wo, At(max, 9)); // control: the schedule command is the way for a PM order
    }

    [Fact] // G4-C1: a plain order at a site with an ENABLED freeze rule is refused through the Run 3 transition (409 schedule_use_planning, not scheduled, no status event); sibling: a plain order at the other site of the same organization (no freeze rule) still schedules through the transition
    public async Task G4C1_GivenSiteWithFreezeRule_WhenPlainOrderScheduledThroughRun3Transition_Then409WhileOtherSiteSchedules()
    {
        var c = await CtxAsync(fx, Key("c1-freeze")); // owns its organization (G1)
        await EnableFreezeAsync(fx, c.Org, c.Site);
        var wo = await OrderAsync(c, 2m);
        var depot = await OrderAsync(c, 2m, site2: true);
        var start = At(FutureMonday().AddDays(1), 9);

        await R1b.CodeAsync(await TransitionScheduleAsync(c.Admin, wo, start), HttpStatusCode.Conflict, UsePlanning, "Run 3 schedule transition at a freeze site");

        var row = await OrderRowAsync(fx, c.Org, wo);
        Assert.NotEqual("scheduled", S(row, "status"));
        Assert.Null(row["scheduled_start"]);
        Assert.Equal(0L, await fx.StatusEventsAsync(c.Org, wo, "schedule"));
        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo));

        var view = await WoQa.OkAsync(await TransitionScheduleAsync(c.Admin, depot, start), "Run 3 schedule transition at a site without a freeze rule");
        Assert.Equal("scheduled", (string?)view["status"]);
    }

    [Fact] // G4-C1 sibling (ruling, listed): a non-PM order at a site without a freeze rule still schedules through the Run 3 transition (Scheduled, start kept, one status event, the Run 3 scheduled audit) and writes NO schedule_change row
    public async Task G4C1_Sibling_GivenPlainOrderWithoutFreezeRule_WhenScheduledThroughRun3Transition_ThenScheduledWithoutScheduleChange()
    {
        var c = await CtxAsync(fx, Key("c1-plain"));
        var wo = await OrderAsync(c, 2m);
        var start = At(Tue, 9);

        var view = await WoQa.OkAsync(await TransitionScheduleAsync(c.Admin, wo, start), "Run 3 schedule transition of a plain order");

        Assert.Equal("scheduled", (string?)view["status"]);
        Assert.Equal(start, Instant((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]));
        Assert.Equal(1L, await fx.StatusEventsAsync(c.Org, wo, "schedule"));
        Assert.Equal(1L, await fx.AuditAsync(c.Org, WoScheduled, wo));
        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo));
    }

    // ============================================================================ G4-C2 (MEDIUM, K22) due date of a regulated or hard-max-bound PM order

    [Fact] // G4-C2 single PATCH: a Planner (work_orders.edit, no override) changing the due date of a REGULATED PM order is refused 403 and nothing changes (due date, field_changed); a Supervisor (work_orders.override) changes it
    public async Task G4C2_GivenRegulatedPmOrder_WhenPlannerPatchesDueDate_Then403ThenSupervisorWithOverrideChangesIt()
    {
        var c = await CtxAsync(fx, Key("c2-patch"));
        var planner = await UserAsync(fx, c, "PLN", "g4c2pln");
        var sup = await UserAsync(fx, c, "SUP", "g4c2sup");
        var (_, wo, _) = await PmOrderAsync(fx, c);
        var due = await DueOfAsync(c.Org, wo);
        var audits = await FieldChangedAsync(c.Org, wo);
        var newDue = Today().AddDays(40);

        await R1b.StatusAsync(await PatchDueAsync(planner.Client, wo, newDue), HttpStatusCode.Forbidden, "planner moves a regulated PM order's due date");

        Assert.Equal(due, await DueOfAsync(c.Org, wo));
        Assert.Equal(audits, await FieldChangedAsync(c.Org, wo));

        await R1b.OkAsync(await PatchDueAsync(sup.Client, wo, newDue), "supervisor (work_orders.override) moves the due date");
        Assert.Equal(Day(newDue), await DueOfAsync(c.Org, wo));
        Assert.Equal(audits + 1, await FieldChangedAsync(c.Org, wo));
    }

    [Fact] // G4-C2 bulk + single: a NON-regulated PM order whose cycle has a hard maximum: the Planner's bulk Change due date refuses that row (the plain order in the same run applies) and the single PATCH is 403; the Supervisor's bulk applies it
    public async Task G4C2_GivenHardMaxBoundPmOrder_WhenPlannerBulkOrPatchChangesDueDate_ThenRefusedRowAnd403ButSupervisorApplies()
    {
        var c = await CtxAsync(fx, Key("c2-bulk"));
        var planner = await UserAsync(fx, c, "PLN", "g4c2bpln");
        var sup = await UserAsync(fx, c, "SUP", "g4c2bsup");
        var (_, wo, _) = await PmOrderAsync(fx, c, regulated: false);
        await SetHardMaxAsync(fx, c.Org, wo, Today().AddDays(30));
        var plain = await OrderAsync(c, 1m, title: "Plain order for the bulk due date (QA G4)");
        var due = await DueOfAsync(c.Org, wo);
        var newDue = Today().AddDays(45);

        var bulk = await R7aQa.BulkOkAsync(planner.Client, "change_due_date", [wo, plain], DueParams(newDue));

        Assert.Equal(new[] { plain }, R7aQa.Applied(bulk));
        Assert.Equal("refused", R7aQa.Outcome(bulk, wo));
        Assert.False(string.IsNullOrWhiteSpace((string?)R7aQa.ResultOf(bulk, wo)["code"]), "the refused row carries a code");
        Assert.Equal(due, await DueOfAsync(c.Org, wo));
        Assert.Equal(Day(newDue), await DueOfAsync(c.Org, plain));
        await R1b.StatusAsync(await PatchDueAsync(planner.Client, wo, newDue), HttpStatusCode.Forbidden, "planner PATCH of a hard-max-bound PM order's due date");
        Assert.Equal(due, await DueOfAsync(c.Org, wo));

        var bySup = await R7aQa.BulkOkAsync(sup.Client, "change_due_date", [wo], DueParams(newDue, "Authority visit rebooked (synthetic)"));
        Assert.Equal(new[] { wo }, R7aQa.Applied(bySup));
        Assert.Equal(Day(newDue), await DueOfAsync(c.Org, wo));
    }

    [Fact] // G4-C2 sibling: a non-PM order's due date still changes with work_orders.edit alone (Planner PATCH 200, field_changed once)
    public async Task G4C2_Sibling_GivenPlainOrder_WhenPlannerPatchesDueDate_ThenChanged()
    {
        var c = await CtxAsync(fx, Key("c2-plain"));
        var planner = await UserAsync(fx, c, "PLN", "g4c2ppln");
        var wo = await OrderAsync(c, 1m);
        var newDue = Today().AddDays(12);

        await R1b.OkAsync(await PatchDueAsync(planner.Client, wo, newDue), "planner PATCH of a plain order's due date");

        Assert.Equal(Day(newDue), await DueOfAsync(c.Org, wo));
        Assert.Equal(1L, await FieldChangedAsync(c.Org, wo));
    }

    // ============================================================================ G4-C3 (MEDIUM) every-site availability entries

    [Fact] // G4-C3: a Planner limited to the main site cannot ADD an every-site (siteId null) leave or working-hours entry (403, nothing written); sibling: the same planner adds an own-site entry and an all-sites planner adds an every-site entry
    public async Task G4C3_GivenSiteLimitedPlanner_WhenEverySiteEntryAdded_Then403WhileOwnSiteAndAllSitesPlannerSave()
    {
        var c = await CtxAsync(fx, Key("c3-add"));
        var ana = await UserAsync(fx, c, "TEC", "g4c3ana", c.Site);
        var siteA = await UserAsync(fx, c, "PLN", "g4c3a", c.Site);
        var all = await UserAsync(fx, c, "PLN", "g4c3all");
        var lt = await LeaveTypeAsync(fx, c.Org);

        await R2Pm.ForbiddenAsync(await AddAvailabilityAsync(siteA.Client, Leave(ana.Id, null, Tue, lt)), "site-limited planner adds every-site leave");
        await R2Pm.ForbiddenAsync(await AddAvailabilityAsync(siteA.Client, WorkingHours(ana.Id, null, Today())), "site-limited planner adds every-site working hours");
        Assert.Equal(0L, await AvailabilityCountAsync(fx, c.Org, ana.Id));

        await AddAvailabilityOkAsync(siteA.Client, Leave(ana.Id, c.Site, Tue, lt));
        await AddAvailabilityOkAsync(all.Client, Leave(ana.Id, null, Tue.AddDays(1), lt));
        Assert.Equal(2L, await AvailabilityCountAsync(fx, c.Org, ana.Id));
    }

    [Fact] // G4-C3: the site-limited Planner cannot edit or remove an every-site entry, nor edit an own-site entry TO every site (403; entry, site and row version unchanged); sibling: own-site edit keeping the site saves, and an all-sites planner edits and removes the every-site entry
    public async Task G4C3_GivenEverySiteEntry_WhenSiteLimitedPlannerEditsOrRemoves_Then403WhileAllSitesPlannerMay()
    {
        var c = await CtxAsync(fx, Key("c3-edit"));
        var ana = await UserAsync(fx, c, "TEC", "g4c3eana", c.Site);
        var siteA = await UserAsync(fx, c, "PLN", "g4c3ea", c.Site);
        var all = await UserAsync(fx, c, "PLN", "g4c3eall");
        var lt = await LeaveTypeAsync(fx, c.Org);
        var every = R1b.Id(await AddAvailabilityOkAsync(c.Admin, Leave(ana.Id, null, Tue, lt)));
        var own = R1b.Id(await AddAvailabilityOkAsync(c.Admin, Leave(ana.Id, c.Site, Tue.AddDays(2), lt)));
        var everyRv = (int)(await AvailabilityRowAsync(fx, c.Org, every))["row_version"]!;
        var ownRv = (int)(await AvailabilityRowAsync(fx, c.Org, own))["row_version"]!;

        await R2Pm.ForbiddenAsync(await EditAvailabilityAsync(siteA.Client, every, Leave(ana.Id, null, Tue.AddDays(1), lt), everyRv), "site-limited edit of an every-site entry");
        await R2Pm.ForbiddenAsync(await RemoveAvailabilityAsync(siteA.Client, every), "site-limited remove of an every-site entry");
        await R2Pm.ForbiddenAsync(await EditAvailabilityAsync(siteA.Client, own, Leave(ana.Id, null, Tue.AddDays(2), lt), ownRv), "site-limited edit of an own-site entry to every site");

        var everyRow = await AvailabilityRowAsync(fx, c.Org, every);
        Assert.Equal("active", S(everyRow, "state"));
        Assert.Equal(everyRv, (int)everyRow["row_version"]!);
        var ownRow = await AvailabilityRowAsync(fx, c.Org, own);
        Assert.Equal(c.Site.ToString(), S(ownRow, "site_id"));
        Assert.Equal(ownRv, (int)ownRow["row_version"]!);

        await R6a.OkAsync(await EditAvailabilityAsync(siteA.Client, own, Leave(ana.Id, c.Site, Tue.AddDays(3), lt), ownRv), "site-limited edit of an own-site entry keeping the site");
        await R6a.OkAsync(await EditAvailabilityAsync(all.Client, every, Leave(ana.Id, null, Tue.AddDays(1), lt), everyRv), "all-sites edit of an every-site entry");
        await R6a.OkAsync(await RemoveAvailabilityAsync(all.Client, every), "all-sites remove of an every-site entry");
        Assert.Equal("removed", S(await AvailabilityRowAsync(fx, c.Org, every), "state"));
    }

    [Fact] // G4-C3 / R-P5: the private reason of an every-site leave entry is not answered to a site-limited availability holder; sibling: the same holder reads the reason of an own-site entry, and an all-sites holder reads the every-site reason
    public async Task G4C3_GivenEverySiteLeaveWithReason_WhenSiteLimitedPlannerLists_ThenReasonHiddenButOwnSiteReasonShown()
    {
        var c = await CtxAsync(fx, Key("c3-reason"));
        var ana = await UserAsync(fx, c, "TEC", "g4c3rana", c.Site);
        var siteA = await UserAsync(fx, c, "PLN", "g4c3ra", c.Site);
        var all = await UserAsync(fx, c, "PLN", "g4c3rall");
        var lt = await LeaveTypeAsync(fx, c.Org);
        const string Secret = "QA-G4C3-PRIVATE-4417";
        const string OwnReason = "QA-G4C3-OWNSITE-2290";
        await AddAvailabilityOkAsync(c.Admin, Leave(ana.Id, null, Tue, lt, reason: "Medical appointment " + Secret));
        await AddAvailabilityOkAsync(c.Admin, Leave(ana.Id, c.Site, Tue.AddDays(2), lt, reason: "Training course " + OwnReason));

        var limited = await R1b.StatusAsync(await ListAvailabilityAsync(siteA.Client, ana.Id, Today(), Today().AddDays(40)), HttpStatusCode.OK, "site-limited planner lists availability");
        var full = await R1b.StatusAsync(await ListAvailabilityAsync(all.Client, ana.Id, Today(), Today().AddDays(40)), HttpStatusCode.OK, "all-sites planner lists availability");

        Assert.DoesNotContain(Secret, limited, StringComparison.Ordinal);
        Assert.Contains(OwnReason, limited, StringComparison.Ordinal);
        Assert.Contains(Secret, full, StringComparison.Ordinal);
    }

    // ============================================================================ G4-C4 (MEDIUM) project site removal

    [Fact] // G4-C4: removing a site with a member order the caller cannot view (projects.view/edit everywhere, no work_orders.view) answers 409 site_has_members WITHOUT the hidden order number; sibling: the administrator (who sees the order) gets the number listed; the site stays in both cases
    public async Task G4C4_GivenHiddenMemberAtRemovedSite_WhenSiteRemoved_Then409WithoutTheOrderNumber()
    {
        var c = await R8.CtxAsync(fx, Key("c4-leak"));
        var p = await R8.ProjectAsync(c, siteIds: [c.Site, c.Site2]);
        var woB = await R8.ApprovedAsync(c, site2: true);
        await R8.LinkOkAsync(c.Admin, p, woB);
        var number = await R8.NumberAsync(c.Admin, woB);
        var blind = await R8.RoleUserAsync(fx, c, "g4c4blind", [], "projects.view", "projects.edit");

        var view = await R8.ViewAsync(blind.Client, p);
        var hidden = await R1b.CodeAsync(await R8.PutAsync(blind.Client, p, R8.Body(c, name: (string?)view["name"], siteIds: [c.Site]), R8.Rv(view)), HttpStatusCode.Conflict,
            SiteHasMembers, "site removal by a caller who cannot see the member");
        Assert.DoesNotContain(number, hidden.ToJsonString(), StringComparison.Ordinal);

        var adminView = await R8.ViewAsync(c.Admin, p);
        var shown = await R1b.CodeAsync(await R8.PutAsync(c.Admin, p, R8.Body(c, name: (string?)adminView["name"], siteIds: [c.Site]), R8.Rv(adminView)), HttpStatusCode.Conflict,
            SiteHasMembers, "site removal by the administrator");
        Assert.Contains(number, shown.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(c.Site2.ToString(), (await R8.ProjectRowAsync(fx, c.Org, p))["site_ids"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // G4-C4: removing a site needs projects.edit AT that site: a caller with projects.edit at the main site only gets 403 removing Second Depot and the site stays; sibling: the same caller renames the project keeping both sites (200), and the administrator removes the site (200)
    public async Task G4C4_GivenEditAtOneSiteOnly_WhenOtherSiteRemoved_Then403WhileRenameAndAdminRemovalSave()
    {
        var c = await R8.CtxAsync(fx, Key("c4-verb"));
        var p = await R8.ProjectAsync(c, siteIds: [c.Site, c.Site2]);
        var siteA = await R8.RoleUserAsync(fx, c, "g4c4sitea", [c.Site], "projects.view", "projects.edit", "work_orders.view");

        var view = await R8.ViewAsync(siteA.Client, p);
        var name = (string?)view["name"];
        await R1b.StatusAsync(await R8.PutAsync(siteA.Client, p, R8.Body(c, name: name, siteIds: [c.Site]), R8.Rv(view)), HttpStatusCode.Forbidden, "remove a site without projects.edit there");
        Assert.Contains(c.Site2.ToString(), (await R8.ProjectRowAsync(fx, c.Org, p))["site_ids"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);

        var renamed = R8.Unique("G4 renamed");
        await R1b.OkAsync(await R8.PutAsync(siteA.Client, p, R8.Body(c, name: renamed, siteIds: [c.Site, c.Site2]), R8.Rv(await R8.ViewAsync(siteA.Client, p))),
            "rename keeping both sites");
        await R1b.OkAsync(await R8.PutAsync(c.Admin, p, R8.Body(c, name: renamed, siteIds: [c.Site]), R8.Rv(await R8.ViewAsync(c.Admin, p))), "administrator removes the site");
        Assert.DoesNotContain(c.Site2.ToString(), (await R8.ProjectRowAsync(fx, c.Org, p))["site_ids"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ G4-C5 (MEDIUM) reasons and the override flag for every evaluated actor

    [Fact] // G4-C5: a SERVICE ACCOUNT's warn-mode move past the hard maximum, confirmed but without a reason, is refused 422 on the reason and nothing moves; sibling: with a reason it saves with override true
    public async Task G4C5_GivenServiceAccountWarnModeMove_WhenNoReason_Then422ThenWithReasonOverrideTrue()
    {
        var c = await CtxAsync(fx, Key("c5-sa"));
        var (_, wo, _) = await PmOrderAsync(fx, c, warn: true);
        var max = Today().AddDays(20);
        await SetHardMaxAsync(fx, c.Org, wo, max);
        var sa = await ServiceAccountAsync(c);
        var target = At(max.AddDays(2), 9);
        var rv = await RvAsync(c.Admin, wo);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => AsServiceAccountAsync(c, sa, wo, Cmd(target, rv, confirm: [GHardMaxWarned])));
        Assert.Contains(ex.Errors.Keys, k => k.StartsWith("reason", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo, "moved"));
        Assert.Null((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]);

        var result = await AsServiceAccountAsync(c, sa, wo, Cmd(target, await RvAsync(c.Admin, wo), await ReasonCodeAsync(fx, c.Org), "Gateway rebooked the inspector (synthetic)",
            [GHardMaxWarned]));
        Assert.True(result.Override, "a warn-mode maximum overridden by a service account records override true");
        var moved = Assert.Single(await ChangesAsync(fx, c.Org, wo), x => S(x, "outcome") == "moved");
        Assert.True(B(moved, "override"));
        Assert.Contains(GHardMaxWarned, Guards(moved));
    }

    [Fact] // G4-C5: isOverride = the guards contain hard_max_warned regardless of reason: a RULE move past the warn-mode maximum (confirmed, no reason needed: SC10) records override true on the row and in the audit payload
    public async Task G4C5_GivenRuleWarnModeMoveWithoutReason_WhenSaved_ThenOverrideTrue()
    {
        var c = await CtxAsync(fx, Key("c5-rule"));
        var (_, wo, _) = await PmOrderAsync(fx, c, warn: true);
        var max = Today().AddDays(20);
        await SetHardMaxAsync(fx, c.Org, wo, max);

        await ScheduleAsActorAsync(fx, c.Org, wo, Body(At(max.AddDays(2), 9), await RvAsync(c.Admin, wo), confirm: [GHardMaxWarned], moveKind: "rule"), ActorKind.Rule);

        var moved = Assert.Single(await ChangesAsync(fx, c.Org, wo), x => S(x, "outcome") == "moved");
        Assert.Contains(GHardMaxWarned, Guards(moved));
        Assert.True(B(moved, "override"), $"a warn-mode maximum passed by a rule records override true: {moved.ToJsonString()}");
        Assert.Matches("\"override\":\\s*true", await OrderAuditTextAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo));
    }

    // ============================================================================ G4-C6 (LOW) per-person craft routes site-scoped

    [Fact] // G4-C6: a Planner limited to the main site reading or setting the crafts of a Second Depot-only technician gets 404 and the primary is unchanged; sibling: a main-site technician's crafts read 200 and an all-sites planner reads the depot technician's crafts
    public async Task G4C6_GivenTechnicianAtOtherSite_WhenSiteLimitedPlannerUsesPersonCraftRoutes_Then404WhileInScopeReads()
    {
        var c = await CtxAsync(fx, Key("c6"));
        var siteA = await UserAsync(fx, c, "PLN", "g4c6a", c.Site);
        var all = await UserAsync(fx, c, "PLN", "g4c6all");
        var depotTec = await UserAsync(fx, c, "TEC", "g4c6depot", c.Site2);
        var mainTec = await UserAsync(fx, c, "TEC", "g4c6main", c.Site);
        var craft = await R6b.CraftAsync(c, depotTec.Id, "Welder");

        await R2Pm.NotFoundAsync(await R6b.CraftsAsync(siteA.Client, depotTec.Id), "site-limited planner reads a depot technician's crafts");
        await R2Pm.NotFoundAsync(await R6b.SetPrimaryAsync(siteA.Client, depotTec.Id, craft.Qualification), "site-limited planner sets a depot technician's primary craft");
        Assert.NotEqual(true, await R6b.IsPrimaryAsync(fx, c.Org, craft.Qualification));

        await R1b.OkAsync(await R6b.CraftsAsync(siteA.Client, mainTec.Id), "site-limited planner reads a main-site technician's crafts");
        await R1b.OkAsync(await R6b.CraftsAsync(all.Client, depotTec.Id), "all-sites planner reads the depot technician's crafts");
    }

    // ============================================================================ G4-C8 (LOW) one CostsVisible rule for the planned budget

    [Fact] // G4-C8: a caller with work_orders.view_costs at the main site only, on a two-site project with a Second Depot member: the planned budget is hidden in the LIST as in the detail, and an edit sending a new budget keeps the stored one; sibling: the administrator sees the budget in list and detail
    public async Task G4C8_GivenCostsAtOneSiteAndMemberElsewhere_WhenListedOrEdited_ThenBudgetHiddenAndUnchanged()
    {
        var c = await R8.CtxAsync(fx, Key("c8"));
        var p = await R8.ProjectAsync(c, siteIds: [c.Site, c.Site2], plannedBudgetCost: 5000m);
        await R8.LinkOkAsync(c.Admin, p, await R8.ApprovedAsync(c, site2: true));
        var caller = await CostsAtMainSiteOnlyAsync(c);

        var detail = await R8.ViewAsync(caller.Client, p);
        Assert.Null((decimal?)detail["plannedBudgetCost"]);
        var item = (await R8.ListOkAsync(caller.Client)).Single(i => (string?)i["id"] == p.ToString());
        Assert.Null((decimal?)item["plannedBudgetCost"]);

        await R1b.OkAsync(await R8.PutAsync(caller.Client, p, R8.Body(c, name: (string?)detail["name"], siteIds: [c.Site, c.Site2], plannedBudgetCost: 1m), R8.Rv(detail)),
            "edit by a caller who cannot see the budget");
        Assert.Equal(5000m, (decimal?)(await R8.ProjectRowAsync(fx, c.Org, p))["planned_budget_cost"]);

        Assert.Equal(5000m, (decimal?)(await R8.ViewAsync(c.Admin, p))["plannedBudgetCost"]);
        Assert.Equal(5000m, (decimal?)(await R8.ListOkAsync(c.Admin)).Single(i => (string?)i["id"] == p.ToString())["plannedBudgetCost"]);
    }

    // ============================================================================ G4-C9 (LOW, conservative) hard maximum on the scheduled END

    [Fact] // G4-C9: block mode: a 48 h job starting ON the latest allowed date ends two days past it: 422 schedule_hard_max_blocked and not scheduled; sibling: a 3 h job on that date saves
    public async Task G4C9_GivenBlockMode_WhenJobEndsPastHardMax_Then422WhileShortJobSaves()
    {
        var c = await CtxAsync(fx, Key("c9-block"));
        var (pm, wo, _) = await PmOrderAsync(fx, c);
        var max = Today().AddDays(20);
        await SetHardMaxAsync(fx, c.Org, wo, max);
        await SetHardMaxModeAsync(fx, pm, PmHardMaxActions.Block);

        await R1b.CodeAsync(await ScheduleAtAsync(c.Admin, wo, At(max, 9), duration: 48m), HttpStatusCode.UnprocessableEntity, HardMaxBlockedCode, "a job ending past the hard maximum (block)");
        Assert.Null((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]);
        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo, "moved"));

        await ScheduleOkAsync(c.Admin, wo, At(max, 9), duration: 3m);
        Assert.Equal(At(max, 9), Instant((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]));
    }

    [Fact] // G4-C9: warn mode: a job starting on the maximum and ending past it asks the confirm (409 schedule_confirm_required naming hard_max_warned) and nothing is written
    public async Task G4C9_GivenWarnMode_WhenJobEndsPastHardMax_ThenConfirmRequired()
    {
        var c = await CtxAsync(fx, Key("c9-warn"));
        var (_, wo, _) = await PmOrderAsync(fx, c, warn: true);
        var max = Today().AddDays(20);
        await SetHardMaxAsync(fx, c.Org, wo, max);

        await ConfirmRequiredAsync(await ScheduleAtAsync(c.Admin, wo, At(max, 9), duration: 48m), "a job ending past the hard maximum (warn)", GHardMaxWarned);

        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo, "moved"));
        Assert.Null((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]);
    }

    [Fact] // G4-C9 / CSE-C note: an inspection of a block-mode PM scheduled past its latest allowed date is refused (422 schedule_hard_max_blocked) even WITH a reason; the instance stays Due with no scheduled audit; sibling: on the maximum itself it schedules
    public async Task G4C9_GivenBlockModeInspection_WhenScheduledPastHardMaxWithReason_Then422WhileOnTheMaximumSchedules()
    {
        var c = await CtxAsync(fx, Key("c9-ins-block"));
        var pm = await R5Ins.RegulatoryAsync(fx, c, [await R3Pm.NewAssetAsync(c)]);
        await SetHardMaxModeAsync(fx, pm, PmHardMaxActions.Block);
        var id = R5Ins.Gid(Assert.Single(await R5Ins.InstancesOfPmAsync(fx, c.Org, pm)), "id");
        var max = R5Ins.T.AddDays(20);
        await R5Ins.BackdateInstanceAsync(fx, id, R5Ins.T.AddDays(5), max);
        var late = R3Pm.At(Chicago, max.AddDays(2), 9);

        await R1b.CodeAsync(await R5Ins.ScheduleAsync(c.Admin, id, late, late.AddHours(2)), HttpStatusCode.UnprocessableEntity, HardMaxBlockedCode,
            "inspection past the hard maximum (block) with a reason");
        Assert.Equal(InspectionStates.Due, R5Ins.S(await R5Ins.InstanceRowAsync(fx, c.Org, id), "state"));
        Assert.Equal(0L, await R5Ins.InsAuditAsync(fx, c.Org, SchedulingEvents.InspectionScheduled, id));

        var onMax = R3Pm.At(Chicago, max, 9);
        Assert.Equal(InspectionStates.Scheduled, R5Ins.S(await R1b.OkAsync(await R5Ins.ScheduleAsync(c.Admin, id, onMax, onMax.AddHours(2)), "inspection on the maximum"), "state"));
    }

    [Fact] // G4-C9 sibling: an inspection of a warn-mode PM past its maximum still needs a reason (422 on reason without one) and schedules with one
    public async Task G4C9_Sibling_GivenWarnModeInspection_WhenScheduledPastHardMax_ThenReasonRequiredThenScheduled()
    {
        var c = await CtxAsync(fx, Key("c9-ins-warn"));
        var pm = await R5Ins.RegulatoryAsync(fx, c, [await R3Pm.NewAssetAsync(c)]);
        await SetHardMaxModeAsync(fx, pm, PmHardMaxActions.Warn);
        var id = R5Ins.Gid(Assert.Single(await R5Ins.InstancesOfPmAsync(fx, c.Org, pm)), "id");
        var max = R5Ins.T.AddDays(20);
        await R5Ins.BackdateInstanceAsync(fx, id, R5Ins.T.AddDays(5), max);
        var late = R3Pm.At(Chicago, max.AddDays(2), 9);

        await R1b.FieldErrorAsync(await R5Ins.ScheduleAsync(c.Admin, id, late, late.AddHours(2), reason: null), "warn-mode inspection past the maximum without a reason", "reason");
        var view = await R1b.OkAsync(await R5Ins.ScheduleAsync(c.Admin, id, late, late.AddHours(2)), "warn-mode inspection past the maximum with a reason");

        Assert.Equal(InspectionStates.Scheduled, R5Ins.S(view, "state"));
    }

    // ============================================================================ cheap gap: work order list projectId filter, create with projectId

    [Fact] // cheap gap: GET /work-orders?projectId= lists only the project's members; sibling: the same search without the filter lists the non-member too
    public async Task Gap_GivenProjectMembers_WhenWorkOrderListFilteredByProject_ThenOnlyMembers()
    {
        var c = await R8.CtxAsync(fx, Key("gap-list"));
        var stamp = R7aQa.Stamp();
        var p = await R8.ProjectAsync(c, siteIds: [c.Site]);
        var member = await OrderAsync(c, 1m, title: $"G4 gap {stamp} member");
        var other = await OrderAsync(c, 1m, title: $"G4 gap {stamp} other");
        await R8.LinkOkAsync(c.Admin, p, member);

        var filtered = R7aQa.Ids(await R7aQa.ListOkAsync(c.Admin, ("q", stamp), ("projectId", p)));
        var unfiltered = R7aQa.Ids(await R7aQa.ListOkAsync(c.Admin, ("q", stamp)));

        Assert.Equal(new[] { member }, filtered);
        Assert.Contains(member, unfiltered);
        Assert.Contains(other, unfiltered);
    }

    [Fact] // cheap gap: POST /work-orders with projectId makes the order a member of that Active project at its site; refused (409/422 with a code, no order row) for a project at another site and for an On hold project (M056 site and state rules)
    public async Task Gap_GivenProjectId_WhenWorkOrderCreated_ThenMemberOrRefusedBySiteAndStateRules()
    {
        var c = await R8.CtxAsync(fx, Key("gap-create"));
        var p = await R8.ProjectAsync(c, siteIds: [c.Site]);
        var body = WoQa.NewWo(c.X, title: "Created into a project (QA G4)");
        body["projectId"] = p;

        var wo = WoQa.Id(await WoQa.CreateOkAsync(c.Admin, body));
        Assert.Equal(p, await R8.ProjectOfAsync(fx, c.Org, wo));

        var depotProject = await R8.ProjectAsync(c, siteIds: [c.Site2]);
        var held = await R8.ProjectAsync(c, siteIds: [c.Site]);
        await R8.TransitionOkAsync(c.Admin, held, "on_hold", "Budget review (synthetic)");
        foreach (var (project, what) in new[] { (depotProject, "a project at another site"), (held, "an On hold project") })
        {
            var id = Guid.CreateVersion7();
            var bad = WoQa.NewWo(c.X, title: $"Refused create into {what} (QA G4)", id: id);
            bad["projectId"] = project;
            await R8.RefusedAsync(await WoQa.CreateAsync(c.Admin, bad), $"create into {what}", HttpStatusCode.Conflict, (HttpStatusCode)422);
            Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", id)));
        }
    }
}
