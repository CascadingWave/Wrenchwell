using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R8;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R8, WOM-62 project roll-ups (AC1-AC5) and WOM-63 progress and closing (AC1-AC5), against contract J5, J6 and J8 in <see cref="R8"/>.
/// Binding forks: K148 (read-time only, no stored totals; visible orders only; cost figures only with work_orders.view_costs; capital
/// classification only if the data has it, else deferred), K149 (progress counts open / completed / closed / cancelled; close needs
/// projects.administer, 403 otherwise, overrides nothing) and K154 (supersedes the K148/K149 "n orders not visible" wording: spec 7.3 / R-J3 win;
/// a partial view says partialView WITHOUT any hidden-order count; the K154_* tests assert the count is absent).
/// Cost set-up (R8 set-up helpers): other cost lines and stopped time entries with a 40 USD/h rate snapshot written in SQL; downtime through the
/// Run 3 order route. WOM-62-AC1 "3,500" is read as the cost-line sum (other cost); labour is 37 h x 40 = 1,480; total = labour + other = 4,980
/// (no part lines in that test; parts are asserted on their own because spec 7.3 and the Run 3 cost view disagree on whether parts enter the total).
/// </summary>
public sealed class ProjectRollupTests(TestDatabase fx)
{
    /// <summary>Three Active-project members at Site A with other cost 1,000 / 2,000 / 500 and hours 12 / 20 / 5 (40 USD/h snapshot).</summary>
    private async Task<(R2Pm.Ctx C, Guid P, Guid[] Orders)> AcOneAsync(string key)
    {
        var c = await CtxAsync(fx, key);
        var p = await ProjectAsync(c, plannedBudgetCost: 6000m, plannedHours: 40m);
        var orders = new[] { await ApprovedAsync(c), await ApprovedAsync(c), await ApprovedAsync(c) };
        await LinkOkAsync(c.Admin, p, orders);
        (decimal Cost, decimal Hours)[] lines = [(1000m, 12m), (2000m, 20m), (500m, 5m)];
        for (var i = 0; i < 3; i++)
        {
            await OtherCostAsync(fx, c, orders[i], lines[i].Cost);
            await TimeAsync(fx, c, orders[i], lines[i].Hours);
        }

        return (c, p, orders);
    }

    // ============================================================================ WOM-62-AC1 live totals

    [Fact] // WOM-62-AC1 / spec 7.3 / K148: a user with view_costs sees other cost 3,500, 37 h, labour 1,480 and total 4,980 computed live with an as-of time; planned vs actual shows the planned figures
    public async Task WOM62_AC1_GivenThreeMembersWithCosts_WhenCostUserOpensRollup_ThenLiveTotalsWithAsOf()
    {
        var (c, p, _) = await AcOneAsync("r62-ac1");
        var pln = await UserAsync(fx, c, "PLN", "r8cost");

        var r = await RollupOkAsync(pln.Client, p);

        Assert.Equal(3500m, OtherCost(r));
        Assert.Equal(37m, LaborHours(r));
        Assert.Equal(1480m, LaborCost(r));
        Assert.Equal(4980m, TotalCost(r));
        Assert.Equal(6000m, Num(r, "plannedBudgetCost", "plannedBudgetCostUsd"));
        Assert.Equal(40m, Num(r, "plannedHours"));
        Assert.True((r["asOf"] ?? r["asOfTime"] ?? r["computedAt"]) is JsonValue, $"the roll-up carries an as-of time: {r.ToJsonString()}");
        Assert.NotEqual(true, Partial(r));
    }

    [Fact] // WOM-62-AC1 "computed live" / D23: a cost line added after the first read shows on the next read (nothing cached or stored)
    public async Task WOM62_AC1_GivenRollupRead_WhenCostLineAdded_ThenNextReadIncludesIt()
    {
        var (c, p, orders) = await AcOneAsync("r62-live");
        Assert.Equal(3500m, OtherCost(await RollupOkAsync(c.Admin, p)));

        await OtherCostAsync(fx, c, orders[0], 250m);

        Assert.Equal(3750m, OtherCost(await RollupOkAsync(c.Admin, p)));
    }

    [Fact] // spec 7.3 / E20: a time entry without a rate snapshot never counts as 0 money: the body says "Rate missing" and the hours still count
    public async Task WOM62_GivenEntryWithoutRate_WhenRollupRead_ThenRateMissingAndHoursCount()
    {
        var c = await CtxAsync(fx, "r62-rate");
        var p = await ProjectAsync(c);
        var wo = await ApprovedAsync(c);
        await LinkOkAsync(c.Admin, p, wo);
        await TimeAsync(fx, c, wo, 3m, rateUsd: null);

        var r = await RollupOkAsync(c.Admin, p);

        Assert.Equal(3m, LaborHours(r));
        Assert.Equal(true, (bool?)r["rateMissing"]); // K154 rollup contract
        Assert.NotEqual(0m, LaborCost(r) ?? -1m); // never 0 for a missing rate (absent or null is fine)
    }

    [Fact] // spec 7.3 / K148 parts: a placeholder part line of 2 x 120 is reported (parts cost 240 or one part line); whether parts enter the total is NOT asserted (spec 7.3 vs Run 3 "Parts not included", flagged)
    public async Task WOM62_GivenPartLine_WhenRollupRead_ThenPartsReported()
    {
        var c = await CtxAsync(fx, "r62-parts");
        var p = await ProjectAsync(c);
        var wo = await ApprovedAsync(c);
        await LinkOkAsync(c.Admin, p, wo);
        await PartLineAsync(fx, c, wo, 2m, 120m);

        var r = await RollupOkAsync(c.Admin, p);

        Assert.True(Num(r, "partsCost", "partsCostUsd") == 240m || Num(r, "partLineCount", "partLines", "partsLineCount") == 1m,
            $"the roll-up reports the part line: {r.ToJsonString()}");
    }

    [Fact] // spec 7.3 downtime: downtime recorded from two member orders (2 h and 1 h on different assets) sums to 3 h from asset_status_event
    public async Task WOM62_GivenDowntimeOnTwoMembers_WhenRollupRead_ThenThreeHours()
    {
        var c = await CtxAsync(fx, "r62-down");
        var tec = await UserAsync(fx, c, "TEC", "r8down", c.Site);
        var p = await ProjectAsync(c);
        var (a1, _) = await R4aQa.AssetAsync(c.X, "R8 downtime pump");
        var (a2, _) = await R4aQa.AssetAsync(c.X, "R8 downtime fan");
        var w1 = await R5aQa.InProgressAsync(fx, c.X, tec, [a1]);
        var w2 = await R5aQa.InProgressAsync(fx, c.X, tec, [a2]);
        await LinkOkAsync(c.Admin, p, w1, w2);
        var reason = await R5aQa.ReasonAsync(fx, c.Org);
        var now = DateTimeOffset.UtcNow;
        var h = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
        await R5aQa.DowntimeOkAsync(tec.Client, w1, a1, true, h.AddHours(-4), reason, "Entered after the repair");
        await R5aQa.DowntimeOkAsync(tec.Client, w1, a1, false, h.AddHours(-2), lateReason: "Entered after the repair");
        await R5aQa.DowntimeOkAsync(tec.Client, w2, a2, true, h.AddHours(-3), reason, "Entered after the repair");
        await R5aQa.DowntimeOkAsync(tec.Client, w2, a2, false, h.AddHours(-2), lateReason: "Entered after the repair");

        var r = await RollupOkAsync(c.Admin, p);

        Assert.True(Downtime(r) is { } d && Math.Abs(d - 3m) < 0.02m, $"downtime 3 h: {r.ToJsonString()}");
    }

    // ============================================================================ WOM-62-AC2 capital classification (deferred)

    [Fact] // WOM-62-AC2 / K148 / spec 1 and R-J6: cost_class is DEFERRED (no column on the Run 3 cost tables, no registry audit event): no cost_class column exists and the roll-up carries no capital field. Flip when the Orchestrator builds it.
    public async Task WOM62_AC2_GivenDeferral_WhenSchemaAndRollupRead_ThenNoCapitalClassification()
    {
        var (c, p, _) = await AcOneAsync("r62-ac2");

        var columns = await fx.CountAsync(c.Org, """
            SELECT count(*) FROM information_schema.columns
            WHERE table_schema = 'app' AND column_name IN ('cost_class', 'capital', 'is_capital') AND table_name IN ('work_order_other_cost', 'time_entry', 'work_order_part_line', 'project')
            """);
        var r = await RollupOkAsync(c.Admin, p);

        Assert.Equal(0L, columns);
        Assert.DoesNotContain(AllKeys(r), k => k.Contains("capital", StringComparison.OrdinalIgnoreCase) || k.Contains("costClass", StringComparison.OrdinalIgnoreCase));
    }

    // ============================================================================ WOM-62-AC3 no cost permission

    [Fact] // WOM-62-AC3 / spec 3.7, E4: without work_orders.view_costs every money key is ABSENT from the roll-up (not null, not 0) and from the project view; hours and downtime still show
    public async Task WOM62_AC3_GivenNoViewCosts_WhenRollupRead_ThenMoneyAbsentHoursShown()
    {
        var (c, p, _) = await AcOneAsync("r62-ac3");
        var nocost = await RoleUserAsync(fx, c, "r8nocost", [], "projects.view", "work_orders.view");

        var r = await RollupOkAsync(nocost.Client, p);
        var view = await ViewAsync(nocost.Client, p);

        Assert.Equal(37m, LaborHours(r));
        var keys = AllKeys(r).Concat(AllKeys(view)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var money in MoneyKeys) Assert.False(keys.Contains(money), $"money key {money} is absent without view_costs: {r.ToJsonString()} {view.ToJsonString()}");
        Assert.DoesNotContain("3500", r.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("6000", view.ToJsonString(), StringComparison.Ordinal); // planned budget is money too (spec 5.1)
    }

    // ============================================================================ WOM-62-AC4 unlink changes totals

    [Fact] // WOM-62-AC4 / E13: unlinking the 2,000 / 20 h member drops the totals on the next read (1,500 and 17 h) and writes projects.membership.removed
    public async Task WOM62_AC4_GivenMember_WhenUnlinked_ThenTotalsDropAndRemovalAudited()
    {
        var (c, p, orders) = await AcOneAsync("r62-ac4");

        var res = await UnlinkAsync(c.Admin, p, "Belongs to the next shutdown (synthetic)", orders[1]);

        Assert.True(res.IsSuccessStatusCode, $"unlink: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        var r = await RollupOkAsync(c.Admin, p);
        Assert.Equal(1500m, OtherCost(r));
        Assert.Equal(17m, LaborHours(r));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, MemberRemoved, p));
    }

    // ============================================================================ WOM-62-AC5 site scope and isolation

    /// <summary>A two-site project with one Site A member (1,000 / 4 h) and one Site B member (700 / 6 h), and a Planner limited to Site A.</summary>
    private async Task<(R2Pm.Ctx C, Guid P, R3bQa.U SiteA)> TwoSitesAsync(string key)
    {
        var c = await CtxAsync(fx, key);
        var p = await ProjectAsync(c, siteIds: [c.Site, c.Site2]);
        var a = await ApprovedAsync(c);
        var b = await ApprovedAsync(c, site2: true);
        await LinkOkAsync(c.Admin, p, a, b);
        await OtherCostAsync(fx, c, a, 1000m);
        await TimeAsync(fx, c, a, 4m);
        await OtherCostAsync(fx, c, b, 700m);
        await TimeAsync(fx, c, b, 6m);
        return (c, p, await UserAsync(fx, c, "PLN", "r8partial", c.Site));
    }

    [Fact] // WOM-62-AC5 / spec 7.3, E3: a Site A planner on a two-site project sees Site A totals only (1,000 / 4 h) with partialView; control: the administrator sees both sites (1,700 / 10 h) without a partial view
    public async Task WOM62_AC5_GivenSiteAUser_WhenRollupRead_ThenSiteATotalsOnlyWithPartialView()
    {
        var (c, p, siteA) = await TwoSitesAsync("r62-ac5");

        var r = await RollupOkAsync(siteA.Client, p);
        var all = await RollupOkAsync(c.Admin, p);

        Assert.Equal(1000m, OtherCost(r));
        Assert.Equal(4m, LaborHours(r));
        Assert.Equal(true, Partial(r));
        Assert.DoesNotContain("1700", r.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(1700m, OtherCost(all));
        Assert.Equal(10m, LaborHours(all));
        Assert.NotEqual(true, Partial(all));
    }

    [Fact] // K154 (supersedes K148 count wording) / spec 7.3 / R-J3: the partial roll-up and the project view say partialView WITHOUT any count of hidden orders; no field of the body is a hidden-order count
    public async Task K154_GivenSiteAUser_WhenRollupAndViewRead_ThenPartialViewWithoutHiddenCount()
    {
        var (_, p, siteA) = await TwoSitesAsync("r62-hidden");

        var r = await RollupOkAsync(siteA.Client, p);
        var view = await ViewAsync(siteA.Client, p);

        Assert.Equal(true, Partial(r));
        Assert.Equal(true, Partial(view));
        foreach (var body in new JsonNode[] { r, view })
            Assert.DoesNotContain(AllKeys(body), HiddenCountKey);
        Assert.Null(NotVisible(r));
    }

    [Fact] // WOM-62-AC5 isolation: an organization B user gets 404 on A's roll-up; control: A reads it
    public async Task WOM62_AC5_GivenOrgBUser_WhenRollupRequested_Then404()
    {
        var (c, p, _) = await AcOneAsync("r62-iso-a");
        var b = await CtxAsync(fx, "r62-iso-b");

        await R1b.StatusAsync(await RollupAsync(b.Admin, p), HttpStatusCode.NotFound, "B rollup");
        Assert.Equal(3500m, OtherCost(await RollupOkAsync(c.Admin, p)));
    }

    [Fact] // spec 3.1: Technician has no projects.view: roll-up and progress answer 403 (the order chip shows the name only, spec 7.1)
    public async Task WOM62_GivenTechnician_WhenRollupRequested_Then403()
    {
        var (c, p, _) = await AcOneAsync("r62-tec");
        var tec = await UserAsync(fx, c, "TEC", "r8tecr", c.Site);

        await R1b.StatusAsync(await RollupAsync(tec.Client, p), HttpStatusCode.Forbidden, "technician rollup");
        await R1b.StatusAsync(await ProgressAsync(tec.Client, p), HttpStatusCode.Forbidden, "technician progress");
    }

    // ============================================================================ WOM-63-AC1 progress figures

    [Fact] // WOM-63-AC1 / spec 7.4 / K149: 10 members (6 Closed, 3 In progress, 1 Approved and overdue) give 60 percent with the formula, overdue 1, closed 6, open 4
    public async Task WOM63_AC1_GivenTenMembers_WhenProgressRead_ThenSixtyPercentFormulaAndOverdueOne()
    {
        var c = await CtxAsync(fx, "r63-ac1");
        var p = await ProjectAsync(c);
        var closed = new List<Guid>();
        for (var i = 0; i < 6; i++) closed.Add(await OrderInAsync(fx, c, "completed"));
        var running = new List<Guid>();
        for (var i = 0; i < 3; i++) running.Add(await OrderInAsync(fx, c, "in_progress"));
        var late = await ApprovedAsync(c);
        await LinkOkAsync(c.Admin, p, [.. closed, .. running, late]);
        foreach (var wo in closed) await CloseOrderInDbAsync(fx, c, wo);
        await DueAsync(fx, late, Today().AddDays(-2));

        var pr = await ProgressOkAsync(c.Admin, p);

        Assert.Equal(60m, Percent(pr));
        Assert.Equal(1m, Overdue(pr));
        Assert.Equal(6m, CountOf(pr, "closed"));
        Assert.Equal(4m, CountOf(pr, "open"));
        Assert.True(CountOf(pr, "completed") is null or 0m);
        Assert.True(CountOf(pr, "cancelled") is null or 0m);
        Assert.Equal(10m, Num(pr, "total")); // K154: total over visible orders (the formula text is the screen's tooltip, frontend scope)
    }

    [Fact] // spec 7.4 / WOM-63 SME edge: Cancelled orders are out of the denominator (1 closed + 1 open + 1 cancelled = 50 percent); E22: zero members give no division by zero
    public async Task WOM63_GivenCancelledMember_WhenProgressRead_ThenExcludedFromDenominator_AndEmptyProjectAnswers()
    {
        var c = await CtxAsync(fx, "r63-denominator");
        var p = await ProjectAsync(c);
        var done = await OrderInAsync(fx, c, "completed");
        var open = await ApprovedAsync(c);
        var dropped = await ApprovedAsync(c);
        await LinkOkAsync(c.Admin, p, done, open, dropped);
        await CloseOrderInDbAsync(fx, c, done);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = 'cancelled' WHERE id = @w", ("w", dropped));

        var pr = await ProgressOkAsync(c.Admin, p);
        Assert.Equal(50m, Percent(pr));
        Assert.Equal(1m, CountOf(pr, "cancelled"));

        var empty = await ProjectAsync(c);
        var e = await ProgressOkAsync(c.Admin, empty);
        Assert.True(Percent(e) is null or 0m, $"zero members: {e.ToJsonString()}");
    }

    // ============================================================================ WOM-63-AC2 partial view

    [Fact] // WOM-63-AC2 / spec 7.4: a Site A user sees only the Site A order in the counts with partialView; Site B's order is absent; control: the administrator counts both
    public async Task WOM63_AC2_GivenSiteAUser_WhenProgressRead_ThenSiteAOnlyWithPartialView()
    {
        var (c, p, siteA) = await TwoSitesAsync("r63-ac2");

        var pr = await ProgressOkAsync(siteA.Client, p);
        var all = await ProgressOkAsync(c.Admin, p);

        Assert.Equal(1m, CountOf(pr, "open"));
        Assert.Equal(true, Partial(pr));
        Assert.Equal(2m, CountOf(all, "open"));
        Assert.NotEqual(true, Partial(all));
    }

    [Fact] // K154 (supersedes K149 count wording): the partial progress view says partialView without a hidden-order count, and total counts visible orders only (1, not 2)
    public async Task K154_GivenSiteAUser_WhenProgressRead_ThenPartialViewWithoutHiddenCount()
    {
        var (_, p, siteA) = await TwoSitesAsync("r63-hidden");

        var pr = await ProgressOkAsync(siteA.Client, p);

        Assert.Equal(true, Partial(pr));
        Assert.DoesNotContain(AllKeys(pr), HiddenCountKey);
        Assert.Null(NotVisible(pr));
        Assert.Equal(1m, Num(pr, "total"));
    }

    // ============================================================================ WOM-63-AC3 close overrides nothing

    [Fact] // WOM-63-AC3 / spec 6.1 PJ6 / K149: closing with 3 open members (one regulated safety-critical order) leaves every order row, status event, workorders.* audit row and signature unchanged; projects.project.closed records 3
    public async Task WOM63_AC3_GivenThreeOpenMembersOneRegulated_WhenClosed_ThenNothingOverriddenAndCountThree()
    {
        var c = await CtxAsync(fx, "r63-ac3");
        var p = await ProjectAsync(c);
        var regulated = await OrderInAsync(fx, c, "in_progress", type: c.X.TypeSafety, asset: c.X.SafetyAsset);
        var orders = new[] { regulated, await ApprovedAsync(c), await OrderInAsync(fx, c, "on_hold") };
        await LinkOkAsync(c.Admin, p, orders);
        var rows = new Dictionary<Guid, string>();
        var trails = new Dictionary<Guid, long>();
        foreach (var wo in orders)
        {
            rows[wo] = await OrderTextAsync(fx, c.Org, wo);
            trails[wo] = await OrderTrailAsync(fx, c.Org, wo);
        }

        var signatures = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.signature WHERE work_order_id = ANY(@w)", ("w", orders));
        var approvals = await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = ANY(@w) AND action LIKE '%approv%'", ("w", orders));

        await TransitionOkAsync(c.Admin, p, "closed");

        foreach (var wo in orders)
        {
            Assert.Equal(rows[wo], await OrderTextAsync(fx, c.Org, wo));
            Assert.Equal(trails[wo], await OrderTrailAsync(fx, c.Org, wo));
        }

        Assert.Equal(signatures, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.signature WHERE work_order_id = ANY(@w)", ("w", orders)));
        Assert.Equal(approvals, await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = ANY(@w) AND action LIKE '%approv%'", ("w", orders)));
        Assert.Equal(3, (int?)(await ProjectRowAsync(fx, c.Org, p))["open_orders_at_close"]);
        Assert.Contains("3", await AuditTextAsync(fx, c.Org, Closed, p), StringComparison.Ordinal);
        var after = await RollupOkAsync(c.Admin, p); // spec 7.4: roll-ups stay readable after close
        Assert.NotNull(after);
    }

    // ============================================================================ WOM-63-AC4 close needs administer

    [Fact] // WOM-63-AC4 / K149 / R-J2: a Planner (no projects.administer) closing or cancelling gets 403 and the project stays Active with no closed audit; linking on a Closed project answers 422 and nothing changes; control: the Supervisor closes
    public async Task WOM63_AC4_GivenPlanner_WhenClosing_Then403_AndLinkOnClosedProject422()
    {
        var c = await CtxAsync(fx, "r63-ac4");
        var pln = await UserAsync(fx, c, "PLN", "r8noadm");
        var sup = await UserAsync(fx, c, "SUP", "r8adm");
        var p = await ProjectAsync(c, as_: pln.Client);

        await R1b.StatusAsync(await TransitionAsync(pln.Client, p, "closed"), HttpStatusCode.Forbidden, "planner close");
        await R1b.StatusAsync(await TransitionAsync(pln.Client, p, "cancelled", "Planner attempt (synthetic)"), HttpStatusCode.Forbidden, "planner cancel");
        Assert.Equal("active", await DbStateAsync(fx, c.Org, p));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, Closed, p));

        await TransitionOkAsync(sup.Client, p, "closed"); // control
        Assert.Equal("closed", await DbStateAsync(fx, c.Org, p));

        var wo = await ApprovedAsync(c);
        await RefusedAsync(await LinkAsync(pln.Client, p, wo), "link on a Closed project", (HttpStatusCode)422);
        Assert.Null(await ProjectOfAsync(fx, c.Org, wo));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, MemberAdded, p));
    }

    [Fact] // spec 7.4 / E11: after close, unlink is blocked too (409 or 422) and the member stays
    public async Task WOM63_GivenClosedProject_WhenUnlinking_ThenRefusedAndMemberStays()
    {
        var c = await CtxAsync(fx, "r63-unlink-closed");
        var p = await ProjectAsync(c);
        var wo = await ApprovedAsync(c);
        await LinkOkAsync(c.Admin, p, wo);
        await TransitionOkAsync(c.Admin, p, "closed");

        await RefusedAsync(await UnlinkAsync(c.Admin, p, "After close (synthetic)", wo), "unlink on a Closed project", HttpStatusCode.Conflict, (HttpStatusCode)422);

        Assert.Equal(p, await ProjectOfAsync(fx, c.Org, wo));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, MemberRemoved, p));
    }

    // ============================================================================ WOM-63-AC5 isolation

    [Fact] // WOM-63-AC5: an organization B user gets 404 on A's progress; control: A reads it
    public async Task WOM63_AC5_GivenOrgBUser_WhenProgressRequested_Then404()
    {
        var a = await CtxAsync(fx, "r63-iso-a");
        var b = await CtxAsync(fx, "r63-iso-b");
        var p = await ProjectAsync(a);
        await LinkOkAsync(a.Admin, p, await ApprovedAsync(a));

        await R1b.StatusAsync(await ProgressAsync(b.Admin, p), HttpStatusCode.NotFound, "B progress");
        Assert.Equal(1m, CountOf(await ProgressOkAsync(a.Admin, p), "open"));
    }

    [Fact] // performance floor (role file): a roll-up and a progress read over 25 members with cost and time each answer within 3 s
    public async Task WOM62_GivenTwentyFiveMembers_WhenRollupAndProgressRead_ThenWithinThreshold()
    {
        var c = await CtxAsync(fx, "r62-volume");
        var p = await ProjectAsync(c);
        var orders = new List<Guid>();
        for (var i = 0; i < 25; i++) orders.Add(await OrderAsync(c));
        await LinkOkAsync(c.Admin, p, [.. orders]);
        foreach (var wo in orders)
        {
            await OtherCostAsync(fx, c, wo, 10m);
            await TimeAsync(fx, c, wo, 1m);
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await RollupOkAsync(c.Admin, p);
        await ProgressOkAsync(c.Admin, p);
        sw.Stop();

        Assert.Equal(250m, OtherCost(r));
        Assert.Equal(25m, LaborHours(r));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"roll-up and progress took {sw.Elapsed}");
    }
}
