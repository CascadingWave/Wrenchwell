using System.Diagnostics;
using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R4bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R4b, the technician surface API (WOM-16, MOB-26; WorkOrders spec 9.1 scr-wom-my-work and scr-wom-execute, 11; contract
/// F66, F67): the My work tabs (assigned to me, unassigned for me, recently done), the pick race message, read-only for an order
/// that is not the technician's, site scope, organization isolation and the cost/rate omission. Routes: <see cref="R4bQa"/> D11
/// (GET /work/my?tab=). WOM-16-AC4 (asset history "Load more") has no API in the R4b contract: not covered here (Gate 3).
/// </summary>
public sealed class TechnicianViewTests(TestDatabase fx)
{
    private sealed record World(WoQa.Ctx X, R3bQa.U Tec, R3bQa.U Other, Guid Mine, Guid Queue, Guid Theirs, Guid FarSite, Guid Done);

    private async Task<World> WorldAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "tara", x.O.Org.SiteId);
        var other = await R3bQa.UserAsync(fx, x, "TEC", "otto", x.O.Org.SiteId);

        var (mine, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: "Replace seal on transfer pump 2", type: x.TypeRoutinePm, estimatedCost: 1200m,
            description: "Seal leaking at drive end"));
        await R3bQa.AssignOkAsync(x.Admin, mine, [tec.Id]);
        var (queue, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: "Grease conveyor bearings", type: x.TypeRoutinePm));
        var (theirs, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: "Check boiler feed pump", type: x.TypeRoutinePm));
        await R3bQa.AssignOkAsync(x.Admin, theirs, [other.Id]);
        var (far, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: "Depot compressor service", type: x.TypeRoutinePm, location: x.S.Site2Room, assets: [x.Site2Asset]));
        var (done, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: "Replace belt guard", type: x.TypeRoutinePm));
        await R3bQa.AssignOkAsync(x.Admin, done, [tec.Id]);
        await WoQa.OkAsync(await StartAsync(tec.Client, done), "start the done order");
        await WoQa.OkAsync(await R4aQa.CompleteAsync(tec.Client, done), "complete the done order");
        return new World(x, tec, other, mine, queue, theirs, far, done);
    }

    // ============================================================================ tabs (MOB-26-AC1, spec 9.1)

    [Fact] // MOB-26-AC1 / spec 9.1: Assigned to me holds only the technician's open orders, Unassigned for me only pickable orders at their site, Recently done their completed work; none of another technician's work or another site's
    public async Task MOB26_AC1_GivenTechnician_WhenOpeningMyWorkTabs_ThenOnlyOwnPickableAndRecent()
    {
        var w = await WorldAsync("r4b-tech-tabs");

        var assigned = await MyWorkIdsAsync(w.Tec.Client, "assigned");
        Assert.Contains(w.Mine, assigned);
        Assert.DoesNotContain(w.Queue, assigned);
        Assert.DoesNotContain(w.Theirs, assigned);
        Assert.DoesNotContain(w.FarSite, assigned);
        Assert.DoesNotContain(w.Done, assigned);

        var unassigned = await MyWorkIdsAsync(w.Tec.Client, "unassigned");
        Assert.Contains(w.Queue, unassigned);
        Assert.DoesNotContain(w.Mine, unassigned);
        Assert.DoesNotContain(w.Theirs, unassigned);
        Assert.DoesNotContain(w.FarSite, unassigned); // site scope

        var recent = await MyWorkIdsAsync(w.Tec.Client, "recent");
        Assert.Contains(w.Done, recent);
        Assert.DoesNotContain(w.Mine, recent);
        Assert.DoesNotContain(w.Theirs, recent);

        // large rows carry the number and title (spec 9.1)
        var row = (await MyWorkAsync(w.Tec.Client, "assigned")).Single(o => Guid.Parse((string?)o["workOrderId"] ?? (string)o["id"]!) == w.Mine);
        Assert.Equal("Replace seal on transfer pump 2", (string?)row["title"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)row["number"]));
    }

    [Fact] // spec 9.1 already-taken / WOM-09 AS2 / MOB-26-AC5: the technician takes a queue order (it moves to Assigned to me); the other technician's late take is 409 naming the winner; pick and complete are audited with the technician as actor
    public async Task MOB26_AC5_GivenQueueOrder_WhenTakenAndCompletedFromPhone_ThenMovesTabsRaceNamedAndAuditedAsTechnician()
    {
        var w = await WorldAsync("r4b-tech-take");

        await WoQa.OkAsync(await R3bQa.PickAsync(w.Tec.Client, w.Queue), "take this job");
        var late = await R3bQa.PickAsync(w.Other.Client, w.Queue, await R3bQa.RvAsync(w.X.Admin, w.Queue));
        var body = await WoQa.RefusedAsync(late, HttpStatusCode.Conflict, "wo_already_taken", "late take");
        Assert.Contains($"Already taken by {w.Tec.Name}", body!.ToJsonString(), StringComparison.Ordinal);

        Assert.Contains(w.Queue, await MyWorkIdsAsync(w.Tec.Client, "assigned"));
        Assert.DoesNotContain(w.Queue, await MyWorkIdsAsync(w.Other.Client, "unassigned"));

        await WoQa.OkAsync(await StartAsync(w.Tec.Client, w.Queue), "start");
        await WoQa.OkAsync(await R4aQa.CompleteAsync(w.Tec.Client, w.Queue), "mark complete");
        foreach (var action in new[] { "workorders.assignment.picked", "workorders.workorder.completed" })
        {
            var byTec = await fx.CountAsync(w.X.Org, """
                SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u
                AND (entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_assignment WHERE work_order_id = @w))
                """, ("a", action), ("u", w.Tec.Id), ("w", w.Queue));
            Assert.True(byTec == 1, $"{action} once with the technician as actor ({byTec})");
        }
    }

    // ============================================================================ access (WOM-16-AC3, MOB-26-AC2)

    [Fact] // WOM-16-AC3: an order assigned to someone else opens read-only (no start or complete offered) or 403, and its start and step recording are refused; another site's order and organization B's are 404 and absent from My work
    public async Task WOM16_AC3_GivenOthersOrderOtherSiteAndOrgB_WhenOpenedById_ThenReadOnlyOr403And404()
    {
        var w = await WorldAsync("r4b-tech-access");
        var b = await WoQa.SetupAsync(fx, "r4b-tech-access-b");

        var res = await WoQa.GetAsync(w.Tec.Client, w.Theirs);
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Forbidden, $"someone else's order: expected 200 read-only or 403, got {(int)res.StatusCode}");
        if (res.StatusCode == HttpStatusCode.OK)
        {
            var allowed = WoQa.Allowed(await WoQa.OkAsync(res, "GET someone else's order"));
            Assert.DoesNotContain("start", allowed);
            Assert.DoesNotContain("complete", allowed);
        }

        var start = await StartAsync(w.Tec.Client, w.Theirs, rvFrom: w.X.Admin);
        Assert.True(start.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict, $"start someone else's order: expected 403/409, got {(int)start.StatusCode}");
        Assert.Equal("approved", await fx.DbStatusAsync(w.X.Org, w.Theirs));

        await WoQa.RefusedAsync(await WoQa.GetAsync(w.Tec.Client, w.FarSite), HttpStatusCode.NotFound, null, "another site's order");
        await WoQa.RefusedAsync(await WoQa.GetAsync(b.Admin, w.Mine), HttpStatusCode.NotFound, null, "organization B opens the technician's order");
        Assert.DoesNotContain(w.Mine, await MyWorkIdsAsync(b.Admin, "assigned"));
        Assert.DoesNotContain(w.Queue, await MyWorkIdsAsync(b.Admin, "unassigned"));
        await WoQa.RefusedAsync(await new ApiClient(fx.Api).GetAsync($"{MyWork}?tab=assigned"), HttpStatusCode.Unauthorized, null, "My work without a session");
        var requester = await R3bQa.UserAsync(fx, w.X, "REQ", "rex");
        await WoQa.RefusedAsync(await requester.Client.GetAsync($"{MyWork}?tab=assigned"), HttpStatusCode.Forbidden, null, "My work without work_orders.view");
    }

    [Fact] // WOM-16-AC3 / MOB-26-AC2 / spec 8: no cost, rate or total field anywhere in the technician's order view or My work rows; the administrator's view of the same order carries estimatedCost (negative control)
    public async Task WOM16_AC3_GivenTechnician_WhenReadingOrderAndMyWork_ThenNoCostRateOrTotalFields()
    {
        var w = await WorldAsync("r4b-tech-cost");

        var admin = await WoQa.ViewAsync(w.X.Admin, w.Mine);
        Assert.NotEmpty(MoneyKeys(admin)); // the scan finds estimatedCost when it is there

        Assert.Empty(MoneyKeys(await WoQa.ViewAsync(w.Tec.Client, w.Mine)));
        foreach (var tab in new[] { "assigned", "unassigned", "recent" })
        {
            var rows = await MyWorkAsync(w.Tec.Client, tab);
            Assert.All(rows, r => Assert.Empty(MoneyKeys(r)));
        }
    }

    // ============================================================================ sections on load (WOM-16-AC1)

    [Fact] // WOM-16-AC1: the assigned order's view carries what the execute screen shows on load: asset, location, problem, the safety panel data and the steps
    public async Task WOM16_AC1_GivenAssignedOrder_WhenTechnicianLoadsIt_ThenAssetLocationProblemSafetyAndSteps()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-tech-sections");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "tia", x.O.Org.SiteId);
        var (t, _) = await TemplateAsync(x, "Sections", [R4aQa.Step("check", "Seal seated")], [R4aQa.Safety("hazard", "Hot surface")]);
        var wo = await AssignedOrderAsync(fx, x, t, tec.Id);

        var view = await WoQa.ViewAsync(tec.Client, wo);
        Assert.NotEmpty(view["assets"]!.AsArray());
        Assert.False(string.IsNullOrWhiteSpace((string?)view["locationPath"] ?? (string?)view["locationName"]));
        Assert.Equal("Seal leaking at drive end", (string?)view["description"]);
        Assert.Contains(SafetyItems(view), i => (string?)i["text"] == "Hot surface");
        Assert.Single(await R4aQa.StepsAsync(tec.Client, wo));
    }

    // ============================================================================ performance (QA rule: one case per list with real volume)

    [Fact] // QA performance floor: Assigned to me with 40 open orders answers within 2 seconds
    public async Task MOB26_GivenFortyAssignedOrders_WhenListingMyWork_ThenWithinTwoSeconds()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-tech-volume");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "vic", x.O.Org.SiteId);
        for (var i = 0; i < 40; i++)
        {
            var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: $"Volume order {i:D2}", type: x.TypeRoutinePm));
            await R3bQa.AssignOkAsync(x.Admin, wo, [tec.Id]);
        }

        await MyWorkAsync(tec.Client, "assigned"); // warm
        var sw = Stopwatch.StartNew();
        var rows = await MyWorkAsync(tec.Client, "assigned");
        sw.Stop();
        Assert.True(rows.Length >= 20, $"at least a first page (20) of the 40 orders is listed ({rows.Length})");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"My work answered in {sw.ElapsedMilliseconds} ms");
    }
}
