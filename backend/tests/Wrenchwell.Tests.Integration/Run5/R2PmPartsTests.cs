using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R2a, PM parts through the real adapter (PMS-17-R5-AC1/AC2/AC6, INV-15-AC12; r2_design.md section 5). A PM part line may pick a
/// catalogue part (trailing PartId on PmPartLineInput/View); generation copies part_id onto the order line and InventoryPmPartsEvents reserves it;
/// suspend, retire and skip release the reservations of not-started orders. The sweeps run through R3Pm.SweepAsync, whose job provider is the
/// production registration (no IPmPartsEvents swap), so the REAL adapter is exercised; the Run 4 recording-adapter tests are untouched. Each test
/// owns its organization so its first storeroom is the site's default storeroom (the reservation target of a generated line). Red until R2a.
/// </summary>
public sealed class R2PmPartsTests(TestDatabase fx)
{
    private static DateOnly T => R3Pm.TodayIn(R1b.Chicago);

    private sealed record Pm(R2Pm.Ctx C, Ctx I, Guid Part, Guid Room, Guid Main, Guid PmId, JsonObject View);

    private static Dictionary<string, object?> CatalogueLine(Guid part, string unitCode, decimal quantity = 2m) => new()
    {
        ["id"] = null, ["itemCode"] = null, ["description"] = "Drive belt B-88 (synthetic)", ["quantity"] = quantity, ["unit"] = unitCode, ["partId"] = part,
    };

    /// <summary>A fresh org, a part with <paramref name="onHand"/> in the site's first (default) storeroom, and an active PM on a new asset due in 5 days (lead 14) with one catalogue line of 2.</summary>
    private async Task<Pm> ActivePmAsync(string key, decimal onHand = 5m)
    {
        var c = await R3Pm.CtxAsync(fx, "r5r2-pm-" + key);
        var inv = await ForWoAsync(fx, c.X);
        var (part, room, main) = await StockedAsync(fx, inv, c.Site, onHand);
        var body = R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14);
        body["partLines"] = new List<Dictionary<string, object?>> { CatalogueLine(part, await UnitCodeAsync(c.Admin, inv.Each)) };
        var view = await R3Pm.ActivateAsync(fx, c, body);
        return new Pm(c, inv, part, room, main, R1b.Id(view), view);
    }

    private async Task<(Guid Wo, Guid Line)> GeneratedAsync(Pm p)
    {
        await R3Pm.SweepAsync(p.C.Org);
        var wo = R3Pm.Gid(Assert.Single(await R3Pm.OrdersAsync(fx, p.C.Org, p.PmId)), "id");
        var line = Assert.Single(await R4Pm.OrderPartLinesAsync(fx, p.C.Org, wo));
        return (wo, Guid.Parse(R3Pm.S(line, "id")!));
    }

    private async Task<JsonObject> ReservationOfAsync(Guid org, Guid line) => Assert.Single(await ReservationsAsync(fx, org, line));

    [Fact] // PMS-17-R5-AC1: a PM part line picked from the catalogue stores part_id (read back in partLines); a free-text line beside it is still accepted with no part; a retired part is refused and no PM is saved
    public async Task PMS17_R5_AC1_GivenCataloguePick_WhenPmSaved_ThenPartIdStoredAndRetiredRefused()
    {
        var c = await R3Pm.CtxAsync(fx, "r5r2-pm-lines");
        var inv = await ForWoAsync(fx, c.X);
        var part = await PartAsync(inv);
        var retired = await PartAsync(inv);
        await OkAsync(await TransitionAsync(c.Admin, retired, "retire"), "retire");
        var code = await UnitCodeAsync(c.Admin, inv.Each);
        var asset = await R3Pm.NewAssetAsync(c);

        var body = R3Pm.Body(c, asset, R2Pm.Monthly(T.AddDays(20)), lead: 7);
        body["partLines"] = new List<Dictionary<string, object?>> { CatalogueLine(part, code), R4Pm.PartLine("Grease cartridge", 0.5m, "kg") };
        var view = await R2Pm.CreateOkAsync(c.Admin, body);

        var lines = R1b.Items(view, "partLines");
        Assert.Equal(part.ToString(), R3Pm.S(lines.Single(l => (int)l["lineNo"]! == 1), "partId"));
        Assert.Null(R3Pm.S(lines.Single(l => (int)l["lineNo"]! == 2), "partId"));
        Assert.Equal(part.ToString(), R3Pm.S((await R4Pm.PartLineRowsAsync(fx, c.Org, R1b.Id(view))).First(), "part_id"));

        var bad = R3Pm.Body(c, asset, R2Pm.Monthly(T.AddDays(20)), lead: 7);
        bad["partLines"] = new List<Dictionary<string, object?>> { CatalogueLine(retired, code) };
        var res = await R2Pm.CreateAsync(c.Admin, bad);
        Assert.True((int)res.StatusCode is 409 or 422, $"a retired part on a PM line is refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await R2Pm.PmRowsByNameAsync(fx, c.Org, (string)bad["name"]!));
    }

    [Fact] // PMS-17-R5-AC2 / INV-15-AC12: generation copies part_id onto the order line and the real adapter reserves 2 for that line in the site's default storeroom (reservation.created audited); exactly one active reservation
    public async Task PMS17_R5_AC2_GivenCataloguePmLine_WhenGenerated_ThenOrderLineCarriesPartAndIsReserved()
    {
        var p = await ActivePmAsync("generate");
        var seq = await MaxSeqAsync(fx, p.C.Org);

        var (wo, line) = await GeneratedAsync(p);

        var row = await LineRowAsync(fx, p.C.Org, line);
        Assert.Equal(p.Part.ToString(), S(row, "part_id"));
        Assert.Equal("pm", S(row, "source"));
        var r = await ReservationOfAsync(p.C.Org, line);
        Assert.Equal("active|2.0000", S(r, "state") + "|" + Dec(r, "quantity").ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(p.Room.ToString(), S(r, "storeroom_id"));
        Assert.Equal("reserved", S(row, "state"));
        Assert.True(await AuditSinceAsync(fx, p.C.Org, ReservationCreated, seq) >= 1);
        Assert.Equal(5m, await OnHandAsync(fx, p.C.Org, p.Part, p.Main)); // reserved, not issued
        Assert.Equal(1L, await fx.CountAsync(p.C.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", wo)));
    }

    [Fact] // PMS-17-R5-AC6 / INV-15-AC12 / section 5: suspending the PM releases the reservation of its not-started order (pm_suspended) and the line goes back to Planned
    public async Task PMS17_R5_AC6_GivenGeneratedReservation_WhenPmSuspended_ThenReleased()
    {
        var p = await ActivePmAsync("suspend");
        var (_, line) = await GeneratedAsync(p);
        Assert.Equal("active", S(await ReservationOfAsync(p.C.Org, line), "state"));

        await R1b.OkAsync(await R2Pm.SuspendAsync(p.C.Admin, p.PmId), "suspend");

        var r = await ReservationOfAsync(p.C.Org, line);
        Assert.Equal("released|pm_suspended", S(r, "state") + "|" + S(r, "released_reason"));
        Assert.Equal("planned", S(await LineRowAsync(fx, p.C.Org, line), "state"));
        Assert.Equal(0m, await HeldAsync(fx, p.C.Org, p.Part, p.Room));
    }

    [Fact] // PMS-17-R5-AC6 / INV-15-AC12: retiring the PM (its order cancelled by the retire decision) leaves no active reservation for the cycle (released pm_retired or order_cancelled)
    public async Task PMS17_R5_AC6_GivenGeneratedReservation_WhenPmRetired_ThenReleased()
    {
        var p = await ActivePmAsync("retire");
        var (_, line) = await GeneratedAsync(p);
        var items = R1b.Items(await R1b.OkAsync(await R2Pm.RetireCheckAsync(p.C.Admin, p.PmId), "retire-check"));
        var decisions = items.Select(i => R2Pm.Decision((string)i["itemType"]!, Guid.Parse((string)i["itemId"]!),
            ((string)i["itemType"]!).Contains("order", StringComparison.OrdinalIgnoreCase) ? PmRetireDecisions.Cancel : PmRetireDecisions.Keep)).ToList();

        await R1b.OkAsync(await R2Pm.RetireAsync(p.C.Admin, p.PmId, "Pump replaced by a sealed unit (QA)", decisions), "retire");

        var r = await ReservationOfAsync(p.C.Org, line);
        Assert.Equal("released", S(r, "state"));
        Assert.Contains(S(r, "released_reason"), new[] { "pm_retired", "order_cancelled" });
        Assert.Equal(0m, await HeldAsync(fx, p.C.Org, p.Part, p.Room));
    }

    [Fact] // PMS-17-R5-AC6 / INV-15-AC12: skipping the cycle releases the generated order's reservation (pm_skipped or order_cancelled); nothing stays active for the skipped cycle
    public async Task PMS17_R5_AC6_GivenGeneratedReservation_WhenCycleSkipped_ThenReleased()
    {
        var p = await ActivePmAsync("skip");
        var (_, line) = await GeneratedAsync(p);

        await R1b.OkAsync(await R3Pm.SkipAsync(p.C.Admin, R3Pm.InstanceId(p.View), "Line idle this month (synthetic)"), "skip");

        var r = await ReservationOfAsync(p.C.Org, line);
        Assert.Equal("released", S(r, "state"));
        Assert.Contains(S(r, "released_reason"), new[] { "pm_skipped", "order_cancelled" });
        Assert.Equal(0L, await ActiveForLineAsync(fx, p.C.Org, line));
    }

    [Fact] // PMS-17-R5-AC6 / section 5 (the ONE registration): the API host resolves exactly one IPmPartsEvents, and it is the Inventory adapter, not NoPmPartsEvents
    public void PMS17_R5_AC6_GivenApiHost_WhenPartsPortResolved_ThenOneRealAdapter()
    {
        using var scope = fx.Api.Services.CreateScope();
        var all = scope.ServiceProvider.GetServices<IPmPartsEvents>().ToList();

        var only = Assert.Single(all);
        Assert.NotEqual("NoPmPartsEvents", only.GetType().Name);
        Assert.Equal("InventoryPmPartsEvents", only.GetType().Name);
        Assert.StartsWith("Wrenchwell.Modules.Inventory", only.GetType().Assembly.GetName().Name, StringComparison.Ordinal);
    }
}
