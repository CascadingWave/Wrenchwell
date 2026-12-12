using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R2a, the parts component of the one readiness evaluator (PLN-06-R5, INV-16; r2_design.md section 6): no part lines is
/// not_applicable; every catalogue line reserved in full or covered by available is ok; a short catalogue line is not_ok; any text line makes
/// parts unknown and unknown is never Ready. Readiness is read through GET /scheduling/work-orders/{id}/readiness (the Run 4 R6b route,
/// components [{key, state, reason}], overall ready|not_ready). Orders are Approved orders of the Run 4 R6b helper (plain pump, Main Plant)
/// with a checklist. Red until R2a exists.
/// </summary>
public sealed class R2ReadinessTests(TestDatabase fx)
{
    private async Task<(R2Pm.Ctx C, Ctx I, Guid Wo)> OrderAsync(string key)
    {
        var c = await R6a.CtxAsync(fx, "r5r2-ready-" + key);
        var inv = await ForWoAsync(fx, c.X);
        var wo = await R6b.OrderAsync(c, await R6b.ChecklistAsync(c));
        return (c, inv, wo);
    }

    private static async Task<JsonObject> PartsAsync(ApiClient c, Guid wo) => R6b.Component(await R6b.ReadinessOkAsync(c, wo), "parts");

    private static async Task<string?> OverallAsync(ApiClient c, Guid wo) => R6a.S(await R6b.ReadinessOkAsync(c, wo), "overall");

    [Fact] // PLN-06-R5-AC4: an order with no part lines: parts is not_applicable and does not hold the order back
    public async Task PLN06_R5_AC4_GivenNoPartLines_WhenReadinessRead_ThenNotApplicable()
    {
        var (c, _, wo) = await OrderAsync("none");

        var parts = await PartsAsync(c.Admin, wo);

        Assert.Equal("not_applicable", R6a.S(parts, "state"));
        Assert.Matches("(?i)no parts", R6a.S(parts, "reason") ?? string.Empty);
    }

    [Fact] // PLN-06-R5-AC1 / INV-16-AC1/AC2: a line reserved in full and a line covered by available stock: parts is ok
    public async Task PLN06_R5_AC1_GivenReservedAndAvailableLines_WhenReadinessRead_ThenPartsOk()
    {
        var (c, inv, wo) = await OrderAsync("ok");
        var (reservedPart, room, main) = await StockedAsync(fx, inv, c.Site, 2m);
        var availablePart = await PartAsync(inv);
        await ReceiveOkAsync(c.Admin, availablePart, main, 4m, inv.Each);
        var reserved = await CatalogueLineAsync(c.Admin, wo, reservedPart, 2m, room);
        await CatalogueLineAsync(c.Admin, wo, availablePart, 3m, room);
        await OkAsync(await ReserveAsync(c.Admin, wo, reserved), "reserve");

        Assert.Equal("ok", R6a.S(await PartsAsync(c.Admin, wo), "state"));
    }

    [Fact] // PLN-06-R5-AC2 / INV-16-AC3: a line of 5 with 2 on hand (reserved 2, backorder 3): parts is not_ok with a "short" reason and the order is not ready
    public async Task PLN06_R5_AC2_GivenShortLine_WhenReadinessRead_ThenNotOkAndNotReady()
    {
        var (c, inv, wo) = await OrderAsync("short");
        var (part, room, _) = await StockedAsync(fx, inv, c.Site, 2m);
        var line = await CatalogueLineAsync(c.Admin, wo, part, 5m, room);
        await OkAsync(await ReserveAsync(c.Admin, wo, line), "reserve short");

        var parts = await PartsAsync(c.Admin, wo);

        Assert.Equal("not_ok", R6a.S(parts, "state"));
        Assert.Matches("(?i)short", R6a.S(parts, "reason") ?? string.Empty);
        Assert.Equal(R6b.NotReadyOverall, await OverallAsync(c.Admin, wo));
    }

    [Fact] // PLN-06-R5-AC3 / INV-16-AC5: a text (non-catalogue) line beside a fully available catalogue line: parts is unknown ("not checked") and the order is never Ready
    public async Task PLN06_R5_AC3_GivenTextLine_WhenReadinessRead_ThenUnknownNeverReady()
    {
        var (c, inv, wo) = await OrderAsync("text");
        var (part, room, _) = await StockedAsync(fx, inv, c.Site, 5m);
        await CatalogueLineAsync(c.Admin, wo, part, 1m, room);
        await TextLineAsync(c.Admin, wo, "Teflon tape, 1/2 in (synthetic)");

        var parts = await PartsAsync(c.Admin, wo);

        Assert.Equal("unknown", R6a.S(parts, "state"));
        Assert.Matches("(?i)not checked", R6a.S(parts, "reason") ?? string.Empty);
        Assert.Equal(R6b.NotReadyOverall, await OverallAsync(c.Admin, wo));
    }

    [Fact] // PLN-06-R5-AC5 / INV-16-AC7: a line of 5 with 2 on hand is not_ok; after a receive of 3 the next read is ok with no stale answer
    public async Task PLN06_R5_AC5_GivenShortLine_WhenStockReceived_ThenOkOnNextRead()
    {
        var (c, inv, wo) = await OrderAsync("recompute");
        var (part, room, main) = await StockedAsync(fx, inv, c.Site, 2m);
        await CatalogueLineAsync(c.Admin, wo, part, 5m, room);
        Assert.Equal("not_ok", R6a.S(await PartsAsync(c.Admin, wo), "state"));

        await ReceiveOkAsync(c.Admin, part, main, 3m, inv.Each);

        Assert.Equal("ok", R6a.S(await PartsAsync(c.Admin, wo), "state"));
    }

    [Fact] // PLN-06-R5-AC7 / INV-16-AC8: organization B reading readiness of A's order answers 404 with the body of a missing order; no stock figure leaks
    public async Task PLN06_R5_AC7_GivenOtherOrg_WhenReadinessRead_Then404()
    {
        var (c, inv, wo) = await OrderAsync("iso");
        var (part, room, _) = await StockedAsync(fx, inv, c.Site, 7m);
        await CatalogueLineAsync(c.Admin, wo, part, 1m, room);
        var b = await R6a.CtxAsync(fx, "r5r2-ready-iso-b");

        var missing = await NotFoundBodyAsync(await R6b.ReadinessAsync(b.Admin, Guid.CreateVersion7()), "missing order");
        var other = await R6b.ReadinessAsync(b.Admin, wo);
        Assert.Equal(missing, await NotFoundBodyAsync(other, "A's order"));
        Assert.Equal(HttpStatusCode.OK, (await R6b.ReadinessAsync(c.Admin, wo)).StatusCode); // control
    }
}
