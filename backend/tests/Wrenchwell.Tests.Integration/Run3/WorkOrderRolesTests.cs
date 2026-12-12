using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1a: the baseline-role matrix of WorkOrders spec 8 (binding over the contract's summary) at HTTP level, per role and
/// route (WOM-41, PEN-31): 200/201 where the role holds the verb, 403 where it does not, 404 out of site or organization.
/// Role codes (spec 2.8): ADM, PLN, SUP, TEC, STR, REQ, OPR (Operator and Driver), AUD.
/// Technician visibility ("TEC scoped": assigned, own, or the pickable queue) depends on assignment (R2); here the technician
/// works only on orders they created. Red until the Work module and the four-place permission areas exist.
/// </summary>
public sealed class WorkOrderRolesTests(TestDatabase fx)
{
    private static object Body(Ctx x) => NewWo(x, type: x.TypeRoutinePm, estimatedCost: 99m);

    [Theory] // spec 8 create column: ADM PLN SUP TEC yes; STR REQ OPR AUD no (403, nothing written)
    [InlineData("ADM", true)]
    [InlineData("PLN", true)]
    [InlineData("SUP", true)]
    [InlineData("TEC", true)]
    [InlineData("STR", false)]
    [InlineData("REQ", false)]
    [InlineData("OPR", false)]
    [InlineData("AUD", false)]
    public async Task WOM41_Matrix_GivenRole_WhenCreatingWorkOrder_ThenAllowedOr403(string role, bool allowed)
    {
        var x = await SetupAsync(fx, "r3-roles");
        var u = await fx.WoUserAsync(x.O, Roles(role), role.ToLowerInvariant());
        var orders = await fx.OrdersAsync(x.Org);

        var res = await CreateAsync(u.Client, Body(x));

        if (allowed)
        {
            await RefusedAsync(res, HttpStatusCode.Created, null, $"{role} create");
            Assert.Equal(orders + 1, await fx.OrdersAsync(x.Org));
        }
        else
        {
            await RefusedAsync(res, HttpStatusCode.Forbidden, null, $"{role} create");
            Assert.Equal(orders, await fx.OrdersAsync(x.Org));
        }
    }

    [Theory] // spec 8 view column on an administrator's order: ADM PLN SUP STR AUD 200 (by id and in the list); REQ OPR 403 (no work_orders access, R-15)
    [InlineData("ADM", HttpStatusCode.OK)]
    [InlineData("PLN", HttpStatusCode.OK)]
    [InlineData("SUP", HttpStatusCode.OK)]
    [InlineData("STR", HttpStatusCode.OK)]
    [InlineData("AUD", HttpStatusCode.OK)]
    [InlineData("REQ", HttpStatusCode.Forbidden)]
    [InlineData("OPR", HttpStatusCode.Forbidden)]
    public async Task WOM41_Matrix_GivenRole_WhenViewingWorkOrder_ThenStatusPerMatrix(string role, HttpStatusCode expected)
    {
        var x = await SetupAsync(fx, "r3-roles");
        var view = await CreateOkAsync(x.Admin, Body(x));
        var u = await fx.WoUserAsync(x.O, Roles(role), role.ToLowerInvariant());

        await RefusedAsync(await GetAsync(u.Client, Id(view)), expected, null, $"{role} view");
        await RefusedAsync(await u.Client.GetAsync($"{Base}?q={(string)view["number"]!}"), expected, null, $"{role} list");
        await RefusedAsync(await u.Client.GetAsync($"{Base}/{Id(view)}/history"), expected, null, $"{role} history");
    }

    [Theory] // spec 8 / 6.1 transitions on an administrator's order: approve from Draft needs edit (PLN SUP yes; STR AUD 403); start needs execute (SUP yes; PLN STR AUD 403); hold needs execute or edit (PLN SUP yes); cancel needs edit (PLN SUP yes; AUD STR 403)
    [InlineData("PLN", "draft", "approve", true)]
    [InlineData("SUP", "draft", "approve", true)]
    [InlineData("STR", "draft", "approve", false)]
    [InlineData("AUD", "draft", "approve", false)]
    [InlineData("SUP", "approved", "start", true)]
    [InlineData("PLN", "approved", "start", false)]
    [InlineData("STR", "approved", "start", false)]
    [InlineData("AUD", "approved", "start", false)]
    [InlineData("PLN", "in_progress", "hold", true)]
    [InlineData("SUP", "in_progress", "hold", true)]
    [InlineData("AUD", "in_progress", "hold", false)]
    [InlineData("PLN", "approved", "cancel", true)]
    [InlineData("STR", "approved", "cancel", false)]
    [InlineData("AUD", "approved", "cancel", false)]
    public async Task WOM41_Matrix_GivenRole_WhenTakingTransition_ThenAllowedOr403WithNoChange(string role, string from, string transition, bool allowed)
    {
        var x = await SetupAsync(fx, "r3-roles");
        var (id, view) = await OrderInAsync(fx, x, from);
        var u = await fx.WoUserAsync(x.O, Roles(role), role.ToLowerInvariant());
        Guid? reason = transition switch
        {
            "hold" => await R4Assets.ListValueAsync(fx, x.Org, ListHold, "parts"),
            "cancel" => await R4Assets.ListValueAsync(fx, x.Org, ListCancel, "duplicate"),
            _ => null,
        };
        var audits = await fx.WoAuditTotalAsync(x.Org, id);

        var res = await MoveAsync(u.Client, id, Transition(transition, Rv(view), reasonId: reason));

        if (allowed)
        {
            await OkAsync(res, $"{role} {transition}");
            Assert.Equal(audits + 1, await fx.WoAuditTotalAsync(x.Org, id));
        }
        else
        {
            await RefusedAsync(res, HttpStatusCode.Forbidden, null, $"{role} {transition}");
            Assert.Equal(from, await fx.DbStatusAsync(x.Org, id));
            Assert.Equal(audits, await fx.WoAuditTotalAsync(x.Org, id));
        }
    }

    [Theory] // spec 8 complete needs execute (SUP yes; PLN 403) - R6a F103 (disclosed edit; were the matrix rows SUP/PLN in_progress complete): /transitions answers 409 use_closeout for both; POST /closeout completes for SUP and answers 403 for PLN with no change
    [InlineData("SUP", true)]
    [InlineData("PLN", false)]
    public async Task WOM41_Matrix_GivenRole_WhenCompleting_ThenOnlyThroughCloseoutAllowedOr403(string role, bool allowed)
    {
        var x = await SetupAsync(fx, "r3-roles");
        var (id, view) = await OrderInAsync(fx, x, "in_progress");
        var u = await fx.WoUserAsync(x.O, Roles(role), role.ToLowerInvariant());
        var audits = await fx.WoAuditTotalAsync(x.Org, id);

        await RefusedAsync(await MoveAsync(u.Client, id, Transition("complete", Rv(view))), HttpStatusCode.Conflict, R6aQa.UseCloseoutCode, $"{role} complete via /transitions");
        Assert.Equal(audits, await fx.WoAuditTotalAsync(x.Org, id));

        var res = await R6aQa.CompleteViaCloseoutAsync(u.Client, id);
        if (allowed)
        {
            await OkAsync(res, $"{role} complete via /closeout");
            Assert.Equal("completed", await fx.DbStatusAsync(x.Org, id));
            Assert.True(await fx.WoAuditTotalAsync(x.Org, id) > audits, "the completion is audited");
        }
        else
        {
            await RefusedAsync(res, HttpStatusCode.Forbidden, null, $"{role} complete via /closeout");
            Assert.Equal("in_progress", await fx.DbStatusAsync(x.Org, id));
            Assert.Equal(audits, await fx.WoAuditTotalAsync(x.Org, id));
        }
    }

    [Theory] // WOM-41-AC1 (work order half; the request half is R2): a Requester or an Operator calling start gets 403 with no state change (no execute, PEN-31)
    [InlineData("REQ")]
    [InlineData("OPR")]
    public async Task WOM41_AC1_GivenRequesterOrOperator_WhenCallingStart_Then403NoStateChange(string role)
    {
        var x = await SetupAsync(fx, "r3-roles");
        var (id, view) = await OrderInAsync(fx, x, "approved");
        var u = await fx.WoUserAsync(x.O, Roles(role), role.ToLowerInvariant());

        await RefusedAsync(await MoveAsync(u.Client, id, Transition("start", Rv(view))), HttpStatusCode.Forbidden, null, $"{role} start");

        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, id));
        Assert.Equal(0L, await fx.StatusEventsAsync(x.Org, id, "start"));
    }

    [Fact] // WOM-41-AC3: a Read-only/Auditor opens an order (200, no transitions offered) and every create, edit, transition, safety-flag and settings call answers 403; no change event is written
    public async Task WOM41_AC3_GivenAuditor_WhenCallingAnyChange_ThenEach403AndNoChangeAudited()
    {
        var x = await SetupAsync(fx, "r3-roles");
        var (id, view) = await OrderInAsync(fx, x, "approved", NewWo(x, type: x.TypeRoutinePm, assets: [x.SafetyAsset]));
        var aud = await fx.WoUserAsync(x.O, Roles("AUD"), "aud");
        var audits = await fx.WoAuditTotalAsync(x.Org, id);

        var seen = await ViewAsync(aud.Client, id);
        Assert.Empty(Allowed(seen));
        await RefusedAsync(await CreateAsync(aud.Client, Body(x)), HttpStatusCode.Forbidden, null, "auditor create");
        await RefusedAsync(await PatchAsync(aud.Client, id, new { rowVersion = Rv(view), title = "Auditor edit" }), HttpStatusCode.Forbidden, null, "auditor patch");
        foreach (var t in new[] { "plan", "schedule", "start", "hold", "cancel" })
        {
            await RefusedAsync(await MoveAsync(aud.Client, id, Transition(t, Rv(view), reasonId: Guid.CreateVersion7(), scheduledStart: DateTimeOffset.UtcNow.AddDays(1))),
                HttpStatusCode.Forbidden, null, $"auditor {t}");
        }

        await RefusedAsync(await aud.Client.PostAsync($"{Base}/{id}/safety-flag", new { flag = false, reason = "Auditor", rowVersion = Rv(view) }), HttpStatusCode.Forbidden, null, "auditor override");
        Assert.Equal(audits, await fx.WoAuditTotalAsync(x.Org, id));
        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, id));
    }

    [Fact] // spec 8 / PEN-31: Supervisor holds override; Planner and Technician do not (403)
    public async Task WOM41_Matrix_GivenRoles_WhenOverridingSafetyFlag_ThenOnlySupervisorAndAdministrator()
    {
        var x = await SetupAsync(fx, "r3-roles");
        foreach (var (role, ok) in new[] { ("PLN", false), ("SUP", true) })
        {
            var view = await CreateOkAsync(x.Admin, NewWo(x, assets: [x.SafetyAsset]));
            var u = await fx.WoUserAsync(x.O, Roles(role), role.ToLowerInvariant());
            var res = await u.Client.PostAsync($"{Base}/{Id(view)}/safety-flag", new { flag = false, reason = "Checked on site", rowVersion = Rv(view) });
            if (ok) await OkAsync(res, $"{role} override");
            else await RefusedAsync(res, HttpStatusCode.Forbidden, null, $"{role} override");
        }

        var tec = await fx.WoUserAsync(x.O, Roles("TEC"), "tecover");
        var own = await CreateOkAsync(tec.Client, NewWo(x, assets: [x.SafetyAsset]));
        await RefusedAsync(await tec.Client.PostAsync($"{Base}/{Id(own)}/safety-flag", new { flag = false, reason = "Mine", rowVersion = Rv(own) }), HttpStatusCode.Forbidden, null, "TEC override");
    }

    [Fact] // spec 8: the Technician creates, reads its own order and may not plan or schedule it (no work_orders.edit beyond its own draft; no assign); TEC has no view_costs, so estimatedCost is omitted
    public async Task WOM41_Matrix_GivenTechnician_WhenWorkingOnOwnOrder_ThenCreateAndReadButNoPlanningAndNoCosts()
    {
        var x = await SetupAsync(fx, "r3-roles");
        var tec = await fx.WoUserAsync(x.O, Roles("TEC"), "tecown");
        var view = await CreateOkAsync(tec.Client, Body(x));
        var id = Id(view);
        Assert.True(view["estimatedCost"] is null, $"TEC must not receive estimatedCost: {view.ToJsonString()}");
        var approved = await StepAsync(x.Admin, id, "approve");

        var mine = await ViewAsync(tec.Client, id);
        Assert.True(mine["estimatedCost"] is null);
        Assert.DoesNotContain("plan", Allowed(mine));
        Assert.DoesNotContain("schedule", Allowed(mine));
        await RefusedAsync(await MoveAsync(tec.Client, id, Transition("plan", Rv(approved))), HttpStatusCode.Forbidden, null, "TEC plan");
        await RefusedAsync(await MoveAsync(tec.Client, id, Transition("schedule", Rv(approved), scheduledStart: DateTimeOffset.UtcNow.AddDays(1))), HttpStatusCode.Forbidden, null, "TEC schedule");
        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, id));
    }

    [Fact] // WOM-41-AC5 (API half; the phone menu is E2E/R2): a Planner scoped to site 1 requests an order of site 2 -> 404 by id, history, PATCH and transitions; the site 2 planner sees it
    public async Task WOM41_AC5_GivenPlannerScopedToSiteOne_WhenRequestingSiteTwoOrder_Then404()
    {
        var x = await SetupAsync(fx, "r3-roles");
        var view = await CreateOkAsync(x.Admin, NewWo(x, location: x.S.Site2Room, assets: [x.Site2Asset]));
        var id = Id(view);
        var site1 = await fx.WoUserAsync(x.O, Roles("PLN"), "pln1", x.O.Org.SiteId);
        var site2 = await fx.WoUserAsync(x.O, Roles("PLN"), "pln2", x.S.Site2);

        await RefusedAsync(await GetAsync(site1.Client, id), HttpStatusCode.NotFound, null, "site 1 planner GET");
        await RefusedAsync(await site1.Client.GetAsync($"{Base}/{id}/history"), HttpStatusCode.NotFound, null, "site 1 planner history");
        await RefusedAsync(await PatchAsync(site1.Client, id, new { rowVersion = Rv(view), title = "Out of my site" }), HttpStatusCode.NotFound, null, "site 1 planner PATCH");
        await RefusedAsync(await MoveAsync(site1.Client, id, Transition("approve", Rv(view))), HttpStatusCode.NotFound, null, "site 1 planner approve");
        Assert.Equal("draft", await fx.DbStatusAsync(x.Org, id));

        Assert.Equal((string?)view["number"], (string?)(await ViewAsync(site2.Client, id))["number"]);
    }

    [Fact] // WOM-41 / spec 2.1: an id of organization B answers 404 for every route of A's administrator (never 403)
    public async Task WOM41_GivenOtherOrganizationsId_WhenAnyRoute_Then404()
    {
        var x = await SetupAsync(fx, "r3-roles");
        var b = await SetupAsync(fx, "r3-roles-b");
        var bView = await CreateOkAsync(b.Admin, Body(b));
        var id = Id(bView);

        await RefusedAsync(await GetAsync(x.Admin, id), HttpStatusCode.NotFound, null, "GET");
        await RefusedAsync(await x.Admin.GetAsync($"{Base}/{id}/history"), HttpStatusCode.NotFound, null, "history");
        await RefusedAsync(await PatchAsync(x.Admin, id, new { rowVersion = Rv(bView), title = "Cross org" }), HttpStatusCode.NotFound, null, "PATCH");
        await RefusedAsync(await MoveAsync(x.Admin, id, Transition("approve", Rv(bView))), HttpStatusCode.NotFound, null, "transition");
        await RefusedAsync(await x.Admin.PostAsync($"{Base}/{id}/safety-flag", new { flag = true, reason = "Cross org", rowVersion = Rv(bView) }), HttpStatusCode.NotFound, null, "safety-flag");
        Assert.Equal("draft", await fx.DbStatusAsync(b.Org, id));
        Assert.Equal("Replace seal on transfer pump 2", (string?)(await ViewAsync(b.Admin, id))["title"]);
    }
}
