using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6b, retention banner and no user delete (WOM-49 AC1-AC5 server side; WorkOrders spec 7.12; Closeout spec 9.2 rule 6; contract
/// F110). work_order_addendum and work_order_correction_request are registered record types following work_order (regulated as their
/// parent); the detail's banner reads "Retention: held" or "Retention: kept" with the record type and period for records.view holders; no
/// delete exists in the API (structural test over every Work route: Run3RoundR6bTests) or the database. Purge is not supported for work
/// orders (D18; R1b RetentionRegistryTests and R5 RetentionAnchorTests prove the hold and the no-purge path), so AC2's "unheld follow the
/// policy" is the R1b ruling. Shapes: <see cref="R6bQa"/> H9, H11.
/// </summary>
public sealed class RetentionBannerTests(TestDatabase fx)
{
    private async Task<T> SuperScalarAsync<T>(string sql, params (string, object?)[] p)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<T>(c, sql, p);
    }

    [Theory] // F110 / WOM-49: the two R6b tables are registered record types following work_order on work_order_id, regulated like their parent
    [InlineData("app.work_order_addendum")]
    [InlineData("app.work_order_correction_request")]
    public async Task WOM49_GivenRun3Seed_WhenCatalogRead_ThenR6bTablesFollowWorkOrder(string table)
    {
        var row = await SuperScalarAsync<string>("""
            SELECT coalesce((SELECT p.code || '|' || c.follows_column || '|' || c.regulated FROM rules.record_type c JOIN rules.record_type p ON p.id = c.follows_record_type_id
            WHERE c.table_name = @t), '')
            """, ("t", table));
        Assert.Equal("work_order|work_order_id|true", row); // bool || text renders lowercase (disclosed edit, R6b)
    }

    [Fact] // WOM-49-AC1: no delete inside retention - DELETE on the order route is refused (404/405, never 2xx); a direct database delete of the order, an addendum and a correction request is rejected (WW002 or no grant) and the rows stay
    public async Task WOM49_AC1_GivenClosedOrderWithAddendumAndRequest_WhenDeleted_ThenRefusedEverywhere()
    {
        var c = await ClosedAsync(fx, "r6b-ret-ac1");
        var x = c.X;
        var addendum = WoQa.Id(await AddAddendumOkAsync(x.Admin, c.Wo, Addendum()));
        var request = WoQa.Id(await R5bQa.CreatedAsync(await RequestCorrectionAsync(c.Tec.Client, c.Wo, "other", null, "Finding was wrong"), "request"));

        var api = await x.Admin.SendAsync(HttpMethod.Delete, $"{Base}/{c.Wo}", null);
        Assert.True((int)api.StatusCode is 404 or 405, $"DELETE work order answered {(int)api.StatusCode}");
        Assert.True((int)(await x.Admin.SendAsync(HttpMethod.Delete, $"{Base}/{c.Wo}/addenda/{addendum}", null)).StatusCode is 404 or 405);
        Assert.True((int)(await x.Admin.SendAsync(HttpMethod.Delete, $"{Base}/{c.Wo}/correction-requests/{request}", null)).StatusCode is 404 or 405);

        foreach (var (sql, id) in new[]
                 {
                     ("DELETE FROM app.work_order WHERE id = @i", c.Wo),
                     ("DELETE FROM app.work_order_addendum WHERE id = @i", addendum),
                     ("DELETE FROM app.work_order_correction_request WHERE id = @i", request),
                 })
        {
            var pg = await fx.AsAppAsync(x.Org, conn => Sql.RaisesAsync(conn, sql, ("i", id)));
            Assert.True(pg.SqlState is "WW002" or "42501" or "WW001", $"{sql}: {pg.SqlState} {pg.MessageText}");
        }

        Assert.Equal(1L, await AddendumRowsAsync(fx, x.Org, c.Wo));
        Assert.Equal(1L, await CorrectionRequestRowsAsync(fx, x.Org, c.Wo));
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, c.Wo));
    }

    [Fact] // WOM-49-AC3 / AC5 data: with no hold the banner says "Retention: kept" with the record type work_order; WOM-49-AC2: after a legal hold on the order it says "Retention: held"
    public async Task WOM49_AC2_AC3_GivenOrder_WhenHeldOrNot_ThenBannerKeptThenHeld()
    {
        var c = await ClosedAsync(fx, "r6b-ret-banner");
        var x = c.X;

        var kept = await WoQa.OkAsync(await RetentionAsync(x.Admin, c.Wo), "retention banner");
        Assert.Equal("kept", (string?)kept["status"]);
        Assert.Equal("Retention: kept", (string?)kept["label"]);
        Assert.Equal("work_order", (string?)kept["recordType"]);
        Assert.False((bool?)kept["legalHold"] ?? true);

        await R2.OkJsonAsync(await HoldAsync(x.Admin, c.Wo));

        var held = await WoQa.OkAsync(await RetentionAsync(x.Admin, c.Wo), "retention banner after hold");
        Assert.Equal("held", (string?)held["status"]);
        Assert.Equal("Retention: held", (string?)held["label"]);
        Assert.True((bool?)held["legalHold"] ?? false);
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, c.Wo));
    }

    [Fact] // WOM-49-AC4: the banner needs records.view (technician 403; an auditor holds it); a user without retention administration and an auditor cannot place a hold (403); organization B gets 404 on the banner and on a hold for A's order
    public async Task WOM49_AC4_GivenRolesAndOrgB_WhenBannerOrHold_Then403And404()
    {
        var c = await ClosedAsync(fx, "r6b-ret-perm");
        var x = c.X;
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "retaud");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "retpln");
        var b = await WoQa.SetupAsync(fx, "r6b-ret-perm-b");

        await WoQa.RefusedAsync(await RetentionAsync(c.Tec.Client, c.Wo), HttpStatusCode.Forbidden, null, "technician banner");
        await WoQa.OkAsync(await RetentionAsync(aud.Client, c.Wo), "auditor banner");
        await WoQa.RefusedAsync(await RetentionAsync(b.Admin, c.Wo), HttpStatusCode.NotFound, null, "org B banner");

        await WoQa.RefusedAsync(await HoldAsync(aud.Client, c.Wo), HttpStatusCode.Forbidden, null, "auditor hold");
        await WoQa.RefusedAsync(await HoldAsync(pln.Client, c.Wo), HttpStatusCode.Forbidden, null, "planner hold");
        var bHold = await HoldAsync(b.Admin, c.Wo);
        Assert.True((int)bHold.StatusCode is 404 or 422, $"org B hold on A's order: {(int)bHold.StatusCode}");
        Assert.Equal("kept", (string?)(await WoQa.OkAsync(await RetentionAsync(x.Admin, c.Wo), "banner unchanged"))["status"]);
    }
}
