using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R1a, INV-09 (storerooms and bins): a storeroom gets bin MAIN automatically (contract 4), bin codes unique per storeroom (422 code_taken),
/// closing a location with stock refused (409 location_not_empty - INV-09-AC4 says location_has_stock; the contract governs), a closed bin refuses
/// posting (409 location_closed), site scope (out-of-site 404 with the body of a missing record) and permissions. Red until the module exists.
/// </summary>
public sealed class R1LocationTests(TestDatabase fx)
{
    private Task<Ctx> CtxAsync() => Inv.CtxAsync(fx, "locations");

    [Fact] // INV-09-AC1 / contract 4: a Storeroom user at site A creates a storeroom (site A) which gets bin MAIN (default) automatically, and bins A-01, A-02; each creation audits inventory.location.created
    public async Task INV09_AC1_GivenStoreroomUser_WhenStoreroomAndBinsCreated_ThenMainBinAutoAndAudited()
    {
        var x = await CtxAsync();
        var store = await x.StoreroomAAsync(fx);
        var seq = await MaxSeqAsync(fx, x.Org);

        var (room, main) = await StoreroomAsync(fx, x, x.SiteA, store.Client);
        var a1 = await BinAsync(x, room, "A-01", store.Client);
        var a2 = await BinAsync(x, room, "A-02", store.Client);

        Assert.Equal(x.SiteA, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT site_id FROM app.stock_location WHERE id = @r", ("r", room))));
        var bins = await ListAsync(store.Client, $"{Inv.Locations}?siteId={x.SiteA}&kind=bin");
        Assert.Contains(bins, b => Id(b) == main);
        Assert.Contains(bins, b => Id(b) == a1);
        Assert.Contains(bins, b => Id(b) == a2);
        Assert.True(await AuditSinceAsync(fx, x.Org, LocationCreated, seq) >= 3, "storeroom and bins audited inventory.location.created");
        // bins carry an opaque short code B-... (INV-08)
        Assert.All(await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT short_code FROM app.stock_location WHERE parent_id = @r", ("r", room))),
            code => Assert.StartsWith("B-", code, StringComparison.Ordinal));
    }

    [Fact] // INV-09-AC3: "a-01 " in the same storeroom is refused 422 code_taken; "A-01" in another storeroom succeeds
    public async Task INV09_AC3_GivenBinCode_WhenSameCodeDifferentCase_ThenCodeTaken_AndOtherStoreroomAccepts()
    {
        var x = await CtxAsync();
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var (crib, _) = await StoreroomAsync(fx, x, x.SiteA);
        await BinAsync(x, room, "A-01");

        await RefusedAsync(await CreateBinAsync(x.Admin, room, "a-01 "), 422, "code_taken", "same code, other case");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_location WHERE parent_id = @r AND code_key = 'a-01'", ("r", room)));
        await BinAsync(x, crib, "A-01");
    }

    [Fact] // INV-09-AC4: a bin holding 5 is not closed (409 location_not_empty listing the part), nor its storeroom (409); nothing closed, no event
    public async Task INV09_AC4_GivenStock_WhenBinOrStoreroomClosed_ThenRefused409AndNothingClosed()
    {
        var x = await CtxAsync();
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        var part = await PartAsync(x);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each);
        var seq = await MaxSeqAsync(fx, x.Org);

        var body = await RefusedAsync(await CloseAsync(x.Admin, main), 409, "location_not_empty", "close bin with stock");
        Assert.Contains(part.ToString(), body.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        await StatusAsync(await CloseAsync(x.Admin, room), HttpStatusCode.Conflict, "close storeroom with stock");

        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_location WHERE id IN (@a, @b) AND status = 'closed'", ("a", main), ("b", room)));
        Assert.Equal(0L, await AuditSinceAsync(fx, x.Org, LocationClosed, seq));
    }

    [Fact] // INV-09-AC5: an empty bin is closed (audited with the actor); a receipt against it is refused 409 location_closed; its ledger stays visible
    public async Task INV09_AC5_GivenEmptyBin_WhenClosed_ThenPostingRefusedLocationClosed()
    {
        var x = await CtxAsync();
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var bin = await BinAsync(x, room);
        var part = await PartAsync(x);
        var tx = await ReceiveOkAsync(x.Admin, part, bin, 2m, x.Each);
        await StatusAsync(await ReverseAsync(x.Admin, tx, await ReasonAsync(fx, x.Org)), HttpStatusCode.Created, "reverse to empty the bin");
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await CloseAsync(x.Admin, bin), "close empty bin");
        Assert.Equal("closed", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.stock_location WHERE id = @b", ("b", bin))));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND seq > @s AND actor_id = @u",
            ("a", LocationClosed), ("s", seq), ("u", x.O.Org.AdminId)));

        await RefusedAsync(await ReceiveAsync(x.Admin, ReceiveBody(part, bin, 1m, x.Each)), 409, "location_closed", "receive into a closed bin");
        Assert.Equal(2L, await LedgerRowsAsync(fx, x.Org, part));
        Assert.Equal(2, (await ListAsync(x.Admin, $"{Transactions}?binId={bin}")).Length);
    }

    [Fact] // contract 4: a bin cannot be created in a closed storeroom (409 location_closed); a storeroom closes once its bins are closed
    public async Task INV09_AC5_GivenClosedStoreroom_WhenBinCreated_ThenRefusedLocationClosed()
    {
        var x = await CtxAsync();
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        await OkAsync(await CloseAsync(x.Admin, main), "close MAIN");
        await OkAsync(await CloseAsync(x.Admin, room), "close storeroom");

        await RefusedAsync(await CreateBinAsync(x.Admin, room), 409, "location_closed", "bin in closed storeroom");
    }

    [Fact] // INV-09-AC7: a site-A-only Storeroom user gets 404 (the body of a missing record) for a site-B storeroom (edit, bin create, setting) and the lists omit it
    public async Task INV09_AC7_GivenSiteAOnlyUser_WhenSiteBStoreroomTouched_Then404SameBodyAndListsOmit()
    {
        var x = await CtxAsync();
        var store = await x.StoreroomAAsync(fx);
        var (roomB, mainB) = await StoreroomAsync(fx, x, x.SiteB);
        var part = await PartAsync(x);
        var missing = Guid.CreateVersion7();

        var bodyB = await NotFoundBodyAsync(await CreateBinAsync(store.Client, roomB), "bin under site-B storeroom");
        var bodyMissing = await NotFoundBodyAsync(await CreateBinAsync(store.Client, missing), "bin under missing storeroom");
        Assert.Equal(bodyMissing, bodyB);

        Assert.Equal(await NotFoundBodyAsync(await store.Client.PutAsync($"{Inv.Locations}/{missing}", new { code = "X1", name = "Renamed", description = (string?)null, rowVersion = 1 }), "PUT missing"),
            await NotFoundBodyAsync(await store.Client.PutAsync($"{Inv.Locations}/{roomB}", new { code = "X1", name = "Renamed", description = (string?)null, rowVersion = 1 }), "PUT site-B"));
        Assert.Equal(await NotFoundBodyAsync(await CloseAsync(store.Client, missing), "close missing"), await NotFoundBodyAsync(await CloseAsync(store.Client, mainB), "close site-B bin"));
        var setting = new { minQuantity = 5m, maxQuantity = 20m, leadTimeDays = 7, safetyStock = (decimal?)null, reorderEnabled = true, defaultBinId = (Guid?)null };
        Assert.Equal(await NotFoundBodyAsync(await store.Client.PutAsync($"{Parts}/{part}/storerooms/{missing}", setting), "setting missing"),
            await NotFoundBodyAsync(await store.Client.PutAsync($"{Parts}/{part}/storerooms/{roomB}", setting), "setting site-B"));

        var all = await ListAsync(store.Client, Inv.Locations);
        Assert.DoesNotContain(all, l => Id(l) == roomB || Id(l) == mainB);
        Assert.Contains(await ListAsync(x.Admin, Inv.Locations), l => Id(l) == roomB); // control: the administrator sees it
    }

    [Fact] // INV-09-AC7: a site-A-only Storeroom user cannot create a storeroom at site B (404 like a missing site, or 403); nothing created
    public async Task INV09_AC7_GivenSiteAOnlyUser_WhenStoreroomCreatedAtSiteB_ThenRefusedAndNothingCreated()
    {
        var x = await CtxAsync();
        var store = await x.StoreroomAAsync(fx);
        var code = Unique("SB");

        var res = await CreateStoreroomAsync(store.Client, x.SiteB, code);
        Assert.True(res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"site-B storeroom by a site-A user: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_location WHERE code = @c", ("c", code)));
    }

    [Fact] // INV-09-AC9: a user with inventory.view only (Technician) gets 403 posting a storeroom, a bin or a setting; nothing changes
    public async Task INV09_AC9_GivenViewOnlyUser_WhenWriting_Then403AndNothingChanges()
    {
        var x = await CtxAsync();
        var tech = await x.TechnicianAsync(fx);
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var part = await PartAsync(x);
        var code = Unique("TC");

        await StatusAsync(await CreateStoreroomAsync(tech.Client, x.SiteA, code), HttpStatusCode.Forbidden, "storeroom");
        await StatusAsync(await CreateBinAsync(tech.Client, room, code), HttpStatusCode.Forbidden, "bin");
        await StatusAsync(await tech.Client.PutAsync($"{Parts}/{part}/storerooms/{room}",
            new { minQuantity = 5m, maxQuantity = 20m, leadTimeDays = 7, safetyStock = (decimal?)null, reorderEnabled = true, defaultBinId = (Guid?)null }), HttpStatusCode.Forbidden, "setting");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_location WHERE code = @c", ("c", code)));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.part_storeroom_setting WHERE part_id = @p", ("p", part)));
    }

    [Fact] // INV-09-AC6: min 5, max 20, lead time 7 is stored per part and storeroom (audited inventory.part.updated); max 3 is refused 422 max_below_min
    public async Task INV09_AC6_GivenStoreroomSetting_WhenMaxBelowMin_ThenRefused_AndValidStored()
    {
        var x = await CtxAsync();
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var part = await PartAsync(x);
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await x.Admin.PutAsync($"{Parts}/{part}/storerooms/{room}",
            new { minQuantity = 5m, maxQuantity = 20m, leadTimeDays = 7, safetyStock = (decimal?)null, reorderEnabled = true, defaultBinId = (Guid?)null }), "setting");
        Assert.Equal("5.0000|20.0000|7", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT min_quantity::text || '|' || max_quantity::text || '|' || lead_time_days FROM app.part_storeroom_setting WHERE part_id = @p AND storeroom_id = @r", ("p", part), ("r", room))));
        Assert.True(await AuditSinceAsync(fx, x.Org, PartUpdated, seq) >= 1);

        await RefusedAsync(await x.Admin.PutAsync($"{Parts}/{part}/storerooms/{room}",
            new { minQuantity = 5m, maxQuantity = 3m, leadTimeDays = 7, safetyStock = (decimal?)null, reorderEnabled = true, defaultBinId = (Guid?)null }), 422, "max_below_min", "max 3");
        Assert.Equal("20.0000", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT max_quantity::text FROM app.part_storeroom_setting WHERE part_id = @p AND storeroom_id = @r", ("p", part), ("r", room))));
    }
}
