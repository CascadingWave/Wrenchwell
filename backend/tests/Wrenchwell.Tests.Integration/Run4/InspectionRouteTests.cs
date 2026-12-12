using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R5Ins;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R5, inspection routes (PMS-24 AC1-AC5; Functional Spec Inspections v1 sections 6.3, 10, 14 E21/E22; forks K82, K88). Assumptions
/// I1-I8 in R5Support, G1-G6 (R3Support). Also:
/// Q1. A route of three ASSET stops, each with its own published checklist; work_order_asset.asset_id is NOT NULL and unique per order, so a
///     location stop cannot be a line (K82 "a line note or the closest existing model - report"): location stops are not asserted here.
/// Q2. A stop's checklist lands on its own line: work_order_step.work_order_asset_id = the stop's line and source_template_id = the stop's template.
/// Q3. "Results on each asset's history" = the route order is listed among each stop asset's orders (the existing timeline reads
///     work_order_asset) and each line's steps carry the recorded results.
/// Q4. A retired stop asset is auto-skipped at generation: its line exists with outcome not_applicable and a skip_reason note, OR it has no
///     line and the order row names the skip (the Developer reports which; both accepted).
/// Q5. The failed step at a stop uses the existing failed-step follow-up route (Run 3 R4a), replayed with the same client operation id.
/// Red until the round exists.
/// </summary>
public sealed class InspectionRouteTests(TestDatabase fx)
{
    private sealed record Route(R2Pm.Ctx C, Guid Pm, Guid Wo, Guid[] Assets, Guid[] Templates);

    private async Task<Guid> TemplateAsync(R2Pm.Ctx c, string name) =>
        (await R4aQa.PublishedAsync(c.Admin, R4aQa.Unique(name), [R4aQa.Step("check", name + " guard in place"), R4aQa.Step("check", name + " no leaks")])).Template;

    /// <summary>A route PM over three new Site-A assets (each with its own checklist), activated and swept: the one generated order.</summary>
    private async Task<Route> RouteAsync(string key, Func<R2Pm.Ctx, Guid[], Task>? beforeSweep = null)
    {
        var c = await R3Pm.CtxAsync(fx, key);
        Guid[] assets = [await R3Pm.NewAssetAsync(c), await R3Pm.NewAssetAsync(c), await R3Pm.NewAssetAsync(c)];
        Guid[] templates = [await TemplateAsync(c, "Pump bay"), await TemplateAsync(c, "Compressor"), await TemplateAsync(c, "Boiler room")];
        var view = await R2Pm.ActiveAsync(c, RouteBody(c, assets.Select((a, i) => Stop(a, null, templates[i], i + 1))));
        var pm = R1b.Id(view);
        if (beforeSweep is not null) await beforeSweep(c, assets);
        await SweepAsync(c.Org);
        var order = Assert.Single(await R3Pm.OrdersAsync(fx, c.Org, pm));
        return new Route(c, pm, Gid(order, "id"), assets, templates);
    }

    private async Task<Guid> LineOfAsync(Route r, Guid asset) =>
        Gid((await LinesOfAsync(fx, r.C.Org, r.Wo)).Single(l => S(l, "asset_id") == asset.ToString()), "id");

    /// <summary>Approve and start; record every pending check step passed except those on <paramref name="skipLines"/> lines.</summary>
    private async Task WorkAsync(R2Pm.Ctx c, Guid wo, params Guid[] skipLines)
    {
        var status = (string?)(await WoQa.ViewAsync(c.Admin, wo))["status"];
        if (status is "draft" or "pending_approval") status = (string?)(await WoQa.StepAsync(c.Admin, wo, "approve"))["status"];
        if (status is "approved" or "planned" or "scheduled") await WoQa.StepAsync(c.Admin, wo, "start");
        var skipped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in skipLines)
        foreach (var id in await fx.AsAppAsync(c.Org, conn => Sql.RowsAsync(conn, "SELECT id::text FROM app.work_order_step WHERE work_order_asset_id = @l", ("l", line))))
            skipped.Add(id.Trim('"'));
        foreach (var step in await R4aQa.StepsAsync(c.Admin, wo))
        {
            if ((string?)step["result"] is not ("pending" or null) || skipped.Contains(S(step, "id")!)) continue;
            await R4aQa.RecordOkAsync(c.Admin, wo, R1b.Id(step), "passed");
        }
    }

    // ============================================================================ PMS-24 AC1

    [Fact] // PMS-24-AC1 / K82: a route of three stops makes ONE order per cycle with one asset line per stop in stop order, each line carrying its own stop checklist; the order view says pmScheduleKind route; once worked and completed each asset's orders include the route order and each line's steps carry their results
    public async Task PMS24_AC1_GivenRouteOfThreeStops_WhenGeneratedAndCompleted_ThenOneOrderResultsOnEachAsset()
    {
        var r = await RouteAsync("r4r5-route-ac1");
        var c = r.C;

        var lines = await LinesOfAsync(fx, c.Org, r.Wo);
        Assert.Equal(r.Assets.Select(a => a.ToString()), lines.Select(l => S(l, "asset_id")));
        for (var i = 0; i < 3; i++)
            Assert.True(await LineStepsFromTemplateAsync(fx, c.Org, Gid(lines[i], "id"), r.Templates[i]) >= 2, $"stop {i + 1}'s checklist is on its own line");
        Assert.Equal(0L, await LineStepsFromTemplateAsync(fx, c.Org, Gid(lines[0], "id"), r.Templates[1]));
        var woView = await WoQa.ViewAsync(c.Admin, r.Wo);
        Assert.Equal(KindRoute, S(woView, "pmScheduleKind"));
        Assert.Equal(0, (int?)woView["skippedStopCount"]);
        var pmView = await R2Pm.ViewAsync(c.Admin, r.Pm);
        Assert.Equal(new[] { 1, 2, 3 }, R1b.Items(pmView, "stops").Select(x => (int)x["sequence"]!).ToArray());

        await WorkAsync(c, r.Wo);
        await R6aQa.CompleteOkAsync(c.Admin, r.Wo, await R3Pm.PmCloseoutAsync(c.Admin, r.Wo));

        Assert.Equal("completed", await fx.DbStatusAsync(c.Org, r.Wo));
        foreach (var asset in r.Assets)
        {
            Assert.Contains(await R3Pm.OrdersOnAssetAsync(fx, c.Org, asset), o => S(o, "id") == r.Wo.ToString());
            Assert.True(await fx.CountAsync(c.Org, """
                SELECT count(*) FROM app.work_order_step s JOIN app.work_order_asset a ON a.org_id = s.org_id AND a.id = s.work_order_asset_id
                WHERE a.work_order_id = @w AND a.asset_id = @a AND s.result = 'passed'
                """, ("w", r.Wo), ("a", asset)) >= 2, "the stop's results are stored against its asset");
        }

        Assert.Single(await R3Pm.OrdersAsync(fx, c.Org, r.Pm));
    }

    // ============================================================================ PMS-24 AC2 skip with reason

    [Fact] // PMS-24-AC2 / K82 / K88: skipping a stop without a reason (missing or blank) 422 reason; an Auditor 403; another organization 404; with a reason the line is not_applicable with the reason; the order completes with the skipped stop and reports skippedStopCount 1 (line skipReason shown); a skip after completion 409
    public async Task PMS24_AC2_GivenStop_WhenSkipped_ThenReasonRequiredAndOrderClosesFlagged()
    {
        var r = await RouteAsync("r4r5-route-skip");
        var c = r.C;
        var b = await R3Pm.CtxAsync(fx, "r4r5-route-skip-b");
        var auditor = await R2Pm.UserAsync(fx, c, "AUD", "rtskipaud");
        var line = await LineOfAsync(r, r.Assets[1]);
        const string reason = "Compressor house locked by the landlord (synthetic)";

        await R1b.FieldErrorAsync(await SkipStopAsync(c.Admin, r.Wo, line, null), "skip without reason", "reason");
        await R1b.FieldErrorAsync(await SkipStopAsync(c.Admin, r.Wo, line, "   "), "skip with blank reason", "reason");
        await R1b.FieldErrorAsync(await SkipStopAsync(c.Admin, r.Wo, line, new string('x', 2001)), "skip reason over the cap", "reason");
        await R1b.StatusAsync(await SkipStopAsync(auditor.Client, r.Wo, line, reason), HttpStatusCode.Forbidden, "auditor skips");
        await R2Pm.NotFoundAsync(await SkipStopAsync(b.Admin, r.Wo, line, reason), "other organization skips");
        Assert.Null((await R6aQa.LineRowAsync(fx, c.Org, line))["skip_reason"]);

        await R1b.OkAsync(await SkipStopAsync(c.Admin, r.Wo, line, reason), "skip stop");

        var row = await R6aQa.LineRowAsync(fx, c.Org, line);
        Assert.Equal("not_applicable", S(row, "outcome"));
        Assert.Equal(reason, S(row, "skip_reason"));
        await WorkAsync(c, r.Wo, line);
        await R6aQa.CompleteOkAsync(c.Admin, r.Wo, await R3Pm.PmCloseoutAsync(c.Admin, r.Wo));
        Assert.Equal("completed", await fx.DbStatusAsync(c.Org, r.Wo));
        var view = await WoQa.ViewAsync(c.Admin, r.Wo);
        Assert.Equal(1, (int?)view["skippedStopCount"]);
        Assert.Equal(reason, S(R5aQa.Lines(view).Single(l => S(l, "lineId") == line.ToString()), "skipReason"));

        var other = await LineOfAsync(r, r.Assets[2]);
        await R1b.StatusAsync(await SkipStopAsync(c.Admin, r.Wo, other, reason), HttpStatusCode.Conflict, "skip after completion (K88)");
    }

    // ============================================================================ PMS-24 AC3 retired stop

    [Fact] // PMS-24-AC3 / E21 / Q4: the third stop's asset is retired after the route was defined: at generation that stop is auto-skipped with a note, the other two stops get their lines and checklists
    public async Task PMS24_AC3_GivenRetiredStopAsset_WhenGenerated_ThenAutoSkippedWithNoteOthersProceed()
    {
        var r = await RouteAsync("r4r5-route-retired", (c, assets) => R2Pm.AssetStatusAsync(fx, assets[2], "retired"));
        var c = r.C;

        var lines = await LinesOfAsync(fx, c.Org, r.Wo);
        for (var i = 0; i < 2; i++)
        {
            var l = lines.Single(x => S(x, "asset_id") == r.Assets[i].ToString());
            Assert.NotEqual("not_applicable", S(l, "outcome"));
            Assert.True(await LineStepsFromTemplateAsync(fx, c.Org, Gid(l, "id"), r.Templates[i]) >= 2);
        }

        var retired = lines.SingleOrDefault(x => S(x, "asset_id") == r.Assets[2].ToString());
        if (retired is not null)
        {
            Assert.Equal("not_applicable", S(retired, "outcome"));
            Assert.False(string.IsNullOrWhiteSpace(S(retired, "skip_reason")), "the auto-skip carries a note");
        }
        else
        {
            Assert.Contains("retired", (await R3Pm.OrderRowAsync(fx, c.Org, r.Wo)).ToJsonString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    // ============================================================================ PMS-24 AC4 defect at a stop

    [Fact] // PMS-24-AC4 / Q5: a failed item at stop 2, its follow-up saved twice (same client operation): ONE corrective order, linked to that stop's asset only
    public async Task PMS24_AC4_GivenFailedItemAtStop_WhenFollowUpSavedTwice_ThenOneOrderLinkedToThatAsset()
    {
        var r = await RouteAsync("r4r5-route-defect");
        var c = r.C;
        await WorkAsync(c, r.Wo, await LineOfAsync(r, r.Assets[1]));
        var line = await LineOfAsync(r, r.Assets[1]);
        var step = await R4aQa.StepIdAsync(c.Admin, r.Wo, "Compressor no leaks", line);
        await R4aQa.RecordOkAsync(c.Admin, r.Wo, step, "failed", note: "Oil weeping at the shaft seal (synthetic)");
        var op = Guid.CreateVersion7().ToString();

        var first = await R4aQa.FollowUpOkAsync(c.Admin, r.Wo, step, op: op);
        var second = await R4aQa.FollowUpOkAsync(c.Admin, r.Wo, step, op: op);

        Assert.Equal(first, second);
        Assert.Equal(1L, await FollowUpsOnAssetAsync(fx, c.Org, r.Assets[1]));
        Assert.Equal(0L, await FollowUpsOnAssetAsync(fx, c.Org, r.Assets[0]));
        Assert.Equal(new[] { r.Assets[1].ToString() }, (await LinesOfAsync(fx, c.Org, first)).Select(l => S(l, "asset_id")).ToArray());
    }

    // ============================================================================ rule data limit

    [Fact] // K82 / spec 11: route_stop_max (100, rule data) + 1 stops refused 422 on stops and nothing saved; control: the rule value is read from scheduling.inspections; fewer than 2 stops refused (scr-pm-route-form validation)
    public async Task PMS24_GivenTooManyOrTooFewStops_WhenRouteSaved_Then422()
    {
        var c = await R3Pm.CtxAsync(fx, "r4r5-route-max");
        var max = await RuleIntAsync(fx, c.Org, "route_stop_max");
        Assert.Equal(100, max);
        var template = await TemplateAsync(c, "Walkdown");
        var stops = new List<Dictionary<string, object?>>();
        for (var i = 0; i <= max; i++) stops.Add(Stop(await fx.AssetAsync(c.Org, c.X.S.PumpClass, c.X.S.Room1, "RT" + Guid.NewGuid().ToString("N")[..10]), null, template, i + 1));
        var body = RouteBody(c, stops);

        await R1b.FieldErrorAsync(await R2Pm.CreateAsync(c.Admin, body), "route over route_stop_max", "stops");
        Assert.Equal(0L, await R2Pm.PmRowsByNameAsync(fx, c.Org, (string)body["name"]!));
        var one = RouteBody(c, [Stop(await R3Pm.NewAssetAsync(c), null, template, 1)]);
        await R1b.FieldErrorAsync(await R2Pm.CreateAsync(c.Admin, one), "route of one stop", "stops");
        var noChecklist = RouteBody(c, [Stop(await R3Pm.NewAssetAsync(c), null, null, 1), Stop(await R3Pm.NewAssetAsync(c), null, template, 2)]);
        await R1b.FieldErrorAsync(await R2Pm.CreateAsync(c.Admin, noChecklist), "stop without a checklist", "stops", "checklistTemplateId");
        var neither = RouteBody(c, [Stop(null, null, template, 1), Stop(await R3Pm.NewAssetAsync(c), null, template, 2)]);
        await R1b.FieldErrorAsync(await R2Pm.CreateAsync(c.Admin, neither), "stop with neither asset nor location", "stops", "assetId", "locationId");
    }

    // ============================================================================ PMS-24 AC5 scope and isolation

    [Fact] // PMS-24-AC5 / E23: another organization never sees the route (PM 404, order 404, not in the kind=route list); a Site-B-only planner gets 404 on the Site-A route and its order; the kind=route list (K88) lists the route for the administrator and not a maintenance PM
    public async Task PMS24_AC5_GivenRoute_WhenOutOfScopeUsersAsk_Then404AndNeverListed()
    {
        var r = await RouteAsync("r4r5-route-iso");
        var c = r.C;
        var b = await R3Pm.CtxAsync(fx, "r4r5-route-iso-b");
        var plannerB = await R2Pm.UserAsync(fx, c, "PLN", "rtisopln", c.Site2);
        var maintenance = R1b.Id(await R2Pm.ActiveAsync(c, R2Pm.Input(c, targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site)])));

        await R2Pm.NotFoundAsync(await R2Pm.GetAsync(b.Admin, r.Pm), "other organization reads the route");
        await R2Pm.NotFoundAsync(await WoQa.GetAsync(b.Admin, r.Wo), "other organization reads the route order");
        await R2Pm.NotFoundAsync(await R2Pm.GetAsync(plannerB.Client, r.Pm), "Site-B planner reads the Site-A route");
        await R2Pm.NotFoundAsync(await WoQa.GetAsync(plannerB.Client, r.Wo), "Site-B planner reads the route order");

        var listed = R1b.Items(await R1b.OkAsync(await c.Admin.GetAsync($"{R2Pm.Pm}?kind={KindRoute}"), "GET PM list kind=route"));
        Assert.Contains(listed, x => S(x, "id") == r.Pm.ToString());
        Assert.DoesNotContain(listed, x => S(x, "id") == maintenance.ToString());
        Assert.All(listed, x => Assert.Equal(KindRoute, S(x, "kind")));
        Assert.DoesNotContain(R1b.Items(await R1b.OkAsync(await b.Admin.GetAsync($"{R2Pm.Pm}?kind={KindRoute}"), "B kind=route")), x => S(x, "id") == r.Pm.ToString());
        Assert.DoesNotContain(R1b.Items(await R1b.OkAsync(await plannerB.Client.GetAsync($"{R2Pm.Pm}?kind={KindRoute}"), "Site-B kind=route")), x => S(x, "id") == r.Pm.ToString());
    }
}
