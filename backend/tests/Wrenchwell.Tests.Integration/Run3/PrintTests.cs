using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R7aQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7a, WOM-38 print (AC1 data path, AC3, AC4; spec 7.10; F125): the print view is HTML in the browser (no PDF engine); the server
/// side is the audited "printed" event (the R6 gap) and the data the sheet reads. Assumption H10 (R7aQa). The sheet's content is the E2E's
/// (run3-r7a.spec.ts); the R6 sealed-copy content stays as R6b proved it.
/// </summary>
public sealed class PrintTests(TestDatabase fx)
{
    [Fact] // F125: opening the print view records workorders.workorder.printed on the order, once per call (an open order and a Closed one)
    public async Task WOM38_F125_GivenOpenAndClosedOrders_WhenPrinted_ThenOnePrintedEventPerPrint()
    {
        var c = await R6bQa.ClosedAsync(fx, "r7a-print-ev");
        var x = c.X;
        var (open, _) = await OrderInAsync(fx, x, "in_progress");

        foreach (var wo in new[] { open, c.Wo })
        {
            var res = await PrintedAsync(x.Admin, wo);
            Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent, $"printed: {(int)res.StatusCode} {await BodyAsync(res)}");
            Assert.Equal(1L, await AuditAsync(fx, x.Org, Printed, wo));
        }

        await PrintedAsync(x.Admin, open);
        Assert.Equal(2L, await AuditAsync(fx, x.Org, Printed, open));
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, c.Wo)); // the event is audit only: the sealed order is untouched
    }

    [Fact] // spec 7.10 "Printing requires work_orders.view": the assigned technician may print; the event names them
    public async Task WOM38_GivenTechnicianWithView_WhenPrinted_ThenAllowedAndAudited()
    {
        var x = await SetupAsync(fx, "r7a-print-tec");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "r7aprt", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec);

        var res = await PrintedAsync(tec.Client, wo);
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent, $"technician prints: {(int)res.StatusCode}");
        Assert.Equal(tec.Id, await R6aQa.AuditActorAsync(fx, x.Org, Printed, wo));
    }

    [Fact] // WOM-38-AC3: organization B and an out-of-site user get 404; no work_orders.view 403; no session 401; nothing audited for any of them
    public async Task WOM38_AC3_GivenOtherOrgOutOfSiteNoViewNoSession_WhenPrinted_ThenRefusedAndNothingAudited()
    {
        var x = await SetupAsync(fx, "r7a-print-ac3");
        var b = await SetupAsync(fx, "r7a-print-ac3-b");
        var (wo, _) = await OrderInAsync(fx, x, "approved", NewWo(x, type: x.TypeRoutinePm, location: x.S.Site2Room, assets: [x.Site2Asset]));
        var limited = await R3bQa.UserAsync(fx, x, "PLN", "r7aprl", x.O.Org.SiteId);
        var requester = await R3bQa.UserAsync(fx, x, "REQ", "r7aprq");

        Assert.Equal(HttpStatusCode.NotFound, (await PrintedAsync(b.Admin, wo)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PrintedAsync(limited.Client, wo)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PrintedAsync(requester.Client, wo)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).PostAsync($"{Base}/{wo}/printed", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PrintedAsync(x.Admin, Guid.CreateVersion7())).StatusCode);
        Assert.Equal(0L, await AuditAsync(fx, x.Org, Printed, wo));
    }

    [Fact] // WOM-38-AC1 data path: the sheet's time and part sections read the existing endpoints - the order's time entries and placeholder part lines are there to print
    public async Task WOM38_AC1_GivenTimeAndParts_WhenPrintDataRead_ThenTimeAndPartsAvailable()
    {
        var x = await SetupAsync(fx, "r7a-print-ac1");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "r7apr1", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec);
        await R5aQa.AddTimeOkAsync(tec.Client, wo, 1.5m);
        await R5aQa.CreatedOrOkAsync(await R5aQa.AddPartAsync(tec.Client, wo, R5aQa.PartBody("Mechanical seal 35 mm", 1m)), "part");

        var time = await R5aQa.TimeAsync(x.Admin, wo);
        Assert.Single(R5aQa.Items(time));
        var parts = R5aQa.Items(await R5aQa.OkNodeAsync(await R5aQa.PartsAsync(x.Admin, wo), "parts"));
        Assert.Equal("Mechanical seal 35 mm", (string?)parts.Single()["description"]);
    }

    [Fact] // WOM-38-AC4: an Operator or Technician (no view_costs) reads the order without cost fields - the print shows what the screen shows
    public async Task WOM38_AC4_GivenTechnicianWithoutViewCosts_WhenOrderRead_ThenNoCostFields()
    {
        var x = await SetupAsync(fx, "r7a-print-ac4");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "r7apr4", x.O.Org.SiteId);
        var (wo, _) = await OrderInAsync(fx, x, "approved", NewWo(x, type: x.TypeRoutinePm, estimatedCost: 999.99m));
        var v = await ViewAsync(tec.Client, wo);
        Assert.Null(v["estimatedCost"]);
        Assert.DoesNotContain("999.99", v.ToJsonString(), StringComparison.Ordinal);
        Assert.NotEqual(HttpStatusCode.OK, (await R6aQa.CostViewAsync(tec.Client, wo)).StatusCode);
    }
}
