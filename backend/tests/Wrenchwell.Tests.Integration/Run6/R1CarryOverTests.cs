using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 round R1a carry-overs (CO-R6-2 reorder / readiness cluster, CO-R6-3 PM unit default and Low nits, CO-R6-4 clocks and CSE-27 audit
/// sites; Runs/Run6/work/grounding_C.md sections 2.2-2.11, 3.3-3.5). Written test-first against main 04482a9: everything is reached through
/// HTTP, SQL text, the test host's service provider and reflection by name, so the file compiles before the fix exists. Each item carries a
/// red test (the behaviour that changes) and a sibling-path test (the behaviour that must stay). CO-R6-1 (scrap-mode return) lives in
/// Run5\RF2ReviewFixTests.cs (D1 amended). Synthetic data only; every test owns its context key.
/// QA assumptions (each lives here once):
/// R6Q1. The four CSE-27 event names are the entry's: workorders.timeentry.limit_flagged, comments.comment.first_shown,
///       requests.intakelink.reviewer_deactivated, requests.request.retention_released (counted by action after a sequence mark, so QA does not
///       fix the entity id of the row).
/// R6Q2. The O3 withdrawal on close writes decision_reason "order closed" and a workorders.clock.retargeted row whose payload carries
///       "withdrawn" and the cause "close" (the cancel path's shape).
/// R6Q3. C9 counts database commands by the Npgsql ActivitySource (no product interceptor is registered and none is added): every Npgsql
///       activity whose trace is the test's own parent activity is one command. SuggestAsync runs through IUnitOfWork as the system actor.
/// </summary>
public sealed class R1CarryOverTests(TestDatabase fx)
{
    // ================================================================================================ CO-R6-2 C2 readiness and direct lines

    private async Task<(R2Pm.Ctx C, Ctx I, Guid Wo)> ReadyOrderAsync(string key)
    {
        var c = await R6a.CtxAsync(fx, "r6r1-ready-" + key);
        var inv = await ForWoAsync(fx, c.X);
        var wo = await R6b.OrderAsync(c, await R6b.ChecklistAsync(c));
        return (c, inv, wo);
    }

    private static async Task<JsonObject> PartsReadinessAsync(ApiClient c, Guid wo) => R6b.Component(await R6b.ReadinessOkAsync(c, wo), "parts");

    /// <summary>A direct purchase of <paramref name="quantity"/> of catalogue part <paramref name="part"/> recorded on <paramref name="wo"/> (requested by the first administrator, approved by the second); returns the direct line id.</summary>
    private async Task<Guid> DirectCatalogueLineAsync(Ctx inv, ApiClient admin, Guid site, Guid wo, Guid part, decimal quantity)
    {
        var req = await ReqAsync(admin, DirectBody(site, wo, ReqLine(part, quantity, 7.5m, null, unitText: "each")));
        await OkAsync(await SubmitAsync(admin, req), "submit direct");
        await OkAsync(await ApproveReqAsync(inv.Admin2, req), "approve direct");
        await OkAsync(await RecordPurchaseAsync(admin, req, 7.5m, quantity), "record direct purchase");
        var id = await fx.AsAppAsync(inv.Org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM app.work_order_part_line WHERE work_order_id = @w AND source = 'direct' AND part_id = @p", ("w", wo), ("p", part)));
        Assert.NotEqual(Guid.Empty, id);
        return id;
    }

    [Fact] // CO-R6-2-AC1 (C2): a direct purchase of 3 of a catalogue part with zero stock (source direct, state used) never makes the order short: parts readiness is ok or not_applicable, and the line view availability is not short
    public async Task C2_GivenDirectCatalogueLineAndNoStock_WhenReadinessRead_ThenNotShort()
    {
        var (c, inv, wo) = await ReadyOrderAsync("direct");
        var part = await PartAsync(inv);
        var line = await DirectCatalogueLineAsync(inv, c.Admin, c.Site, wo, part, 3m);

        var parts = await PartsReadinessAsync(c.Admin, wo);

        Assert.True(R6a.S(parts, "state") is "ok" or "not_applicable", $"a direct line is not an unmet need: {parts.ToJsonString()}");
        Assert.DoesNotMatch("(?i)short", R6a.S(parts, "reason") ?? string.Empty);
        var lineView = await LineViewAsync(c.Admin, wo, line);
        if (lineView["stock"] is JsonObject stock) Assert.NotEqual("short", (string?)stock["state"]);
    }

    [Fact] // CO-R6-2-AC2 (C2 sibling): the same order with a second, planned catalogue line of 5 and 2 available: not ready with "Parts short: 1 line" (the direct line is not counted)
    public async Task C2_Sibling_GivenDirectLineAndRealShortLine_WhenReadinessRead_ThenOneShortLine()
    {
        var (c, inv, wo) = await ReadyOrderAsync("direct-short");
        var direct = await PartAsync(inv);
        await DirectCatalogueLineAsync(inv, c.Admin, c.Site, wo, direct, 3m);
        var (shortPart, room, _) = await StockedAsync(fx, inv, c.Site, 2m);
        await CatalogueLineAsync(c.Admin, wo, shortPart, 5m, room);

        var parts = await PartsReadinessAsync(c.Admin, wo);

        Assert.Equal("not_ok", R6a.S(parts, "state"));
        Assert.Equal("Parts short: 1 line", R6a.S(parts, "reason"));
        Assert.Equal(R6b.NotReadyOverall, R6a.S(await R6b.ReadinessOkAsync(c.Admin, wo), "overall"));
    }

    // ================================================================================================ CO-R6-2 C8 closed bins

    /// <summary>Superuser, triggers off: the bin's status set as persisted fixture state (a bin holding stock cannot be closed through the API).</summary>
    private Task SetBinStatusAsync(Ctx x, Guid bin, bool closed) =>
        closed
            ? fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_location SET status = 'closed', closed_at = now(), closed_by = @u, closed_reason = 'Closed with stock (QA fixture)' WHERE id = @b",
                ("u", x.O.Org.AdminId), ("b", bin))
            : fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_location SET status = 'active', closed_at = NULL, closed_by = NULL, closed_reason = NULL WHERE id = @b", ("b", bin));

    [Fact] // CO-R6-2-AC3 (C8): 50 units in a CLOSED bin and 0 in active bins, min 10, max 40: the part is triggered with onHand 0 (not 50), reserved unaffected; reopening the bin removes the suggestion
    public async Task C8_GivenStockOnlyInClosedBin_WhenSuggestionsRead_ThenOnHandZeroAndTriggered()
    {
        var x = await CtxAsync(fx, "r6r1-c8-closed");
        var part = await PartAsync(x);
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var bin = await BinAsync(x, room);
        await ReceiveOkAsync(x.Admin, part, bin, 50m, x.Each, 3m);
        await OkAsync(await StockingAsync(x.Admin, part, room, 10m, 40m), "stocking levels");
        await SetBinStatusAsync(x, bin, closed: true);

        var row = await SuggestionAsync(x.Admin, part, room);

        Assert.NotNull(row);
        Assert.Equal(0m, Num(row!, "onHand"));
        Assert.Equal(0m, Num(row!, "reserved"));
        Assert.True((bool?)row!["triggered"] ?? false, $"0 on hand in active bins is below the point: {row.ToJsonString()}");

        await SetBinStatusAsync(x, bin, closed: false);
        var reopened = await SuggestionAsync(x.Admin, part, room);
        Assert.False((bool?)reopened?["triggered"] ?? false, $"50 in an active bin is above max 40: {reopened?.ToJsonString()}");
    }

    [Fact] // CO-R6-2-AC4 (C8 consistency): 20 in an active bin and 30 in a closed bin: part availability (IPartsAvailability) and the reorder row both state 20 on hand
    public async Task C8_GivenActiveAndClosedBins_WhenAvailabilityAndReorderRead_ThenOneOnHandDefinition()
    {
        var x = await CtxAsync(fx, "r6r1-c8-consistent");
        var part = await PartAsync(x);
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        var bin = await BinAsync(x, room);
        await ReceiveOkAsync(x.Admin, part, main, 20m, x.Each, 3m);
        await ReceiveOkAsync(x.Admin, part, bin, 30m, x.Each, 3m);
        await OkAsync(await StockingAsync(x.Admin, part, room, 10m, 40m), "stocking levels");
        await SetBinStatusAsync(x, bin, closed: true);

        var availability = await fx.RunAsync(x.Org, sp => sp.GetRequiredService<IPartsAvailability>().ForPartsAsync(x.SiteA, [part]));
        var row = (await SuggestionAsync(x.Admin, part, room))!;

        Assert.Equal(20m, availability.Where(a => a.PartId == part).Sum(a => a.OnHand));
        Assert.Equal(20m, Num(row, "onHand"));
    }

    // ================================================================================================ CO-R6-2 C9 query count

    private const string QaSourceName = "Wrenchwell.Tests.QA.Run6.C9";

    // the listener's ShouldListenTo runs inside this constructor for already-attached listeners, so it compares names, never this field
    private static readonly ActivitySource QaSource = new(QaSourceName);

    /// <summary>The number of Npgsql commands run inside <paramref name="work"/> (R6Q3): Npgsql activities in the trace of a QA parent activity.</summary>
    private static async Task<(int Commands, T Result)> CountCommandsAsync<T>(Func<Task<T>> work)
    {
        var count = 0;
        ActivityTraceId trace = default;
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s?.Name is "Npgsql" or QaSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = a =>
            {
                if (a.Source.Name == "Npgsql" && a.TraceId == trace) Interlocked.Increment(ref count);
            },
        };
        ActivitySource.AddActivityListener(listener);
        using var parent = QaSource.StartActivity("qa-c9-suggest");
        Assert.True(parent is not null, "the QA parent activity started (listener attached)");
        trace = parent!.TraceId;
        var result = await work();
        return (Volatile.Read(ref count), result);
    }

    /// <summary><paramref name="parts"/> parts with a stocking setting in each of two new storerooms at <paramref name="site"/> (2 x parts suggestion rows).</summary>
    private static async Task SuggestionRowsAsync(TestDatabase fx, Ctx x, Guid site, int parts)
    {
        var (r1, m1) = await StoreroomAsync(fx, x, site);
        var (r2, _) = await StoreroomAsync(fx, x, site);
        for (var i = 0; i < parts; i++)
        {
            var p = await PartAsync(x);
            if (i % 5 == 0) await ReceiveOkAsync(x.Admin, p, m1, 2m, x.Each, 3m);
            await OkAsync(await StockingAsync(x.Admin, p, r1, 5m, 20m), "stocking room 1");
            await OkAsync(await StockingAsync(x.Admin, p, r2, 5m, 20m), "stocking room 2");
        }
    }

    [Fact] // CO-R6-2-AC5 (C9): SuggestAsync runs the same number of SQL commands for 10 rows and for 100 rows (two storerooms each), at most 12 in total (R6Q3)
    public async Task C9_GivenTenAndHundredRows_WhenSuggestAsyncRuns_ThenCommandCountConstant()
    {
        var x = await CtxAsync(fx, "r6r1-c9-count");
        await SuggestionRowsAsync(fx, x, x.SiteA, 5);
        await SuggestionRowsAsync(fx, x, x.SiteB, 50);

        var (small, smallRows) = await CountCommandsAsync(() => fx.RunAsync(x.Org, sp => sp.GetRequiredService<IReorderSuggestions>().SuggestAsync(x.SiteA, null, null, false)));
        var (large, largeRows) = await CountCommandsAsync(() => fx.RunAsync(x.Org, sp => sp.GetRequiredService<IReorderSuggestions>().SuggestAsync(x.SiteB, null, null, false)));

        Assert.Equal(10, smallRows.Count);
        Assert.Equal(100, largeRows.Count);
        Assert.True(small > 0, "Npgsql activities were observed (else the counter cannot see commands and this test proves nothing)");
        Assert.True(small == large, $"commands for 10 rows: {small}, for 100 rows: {large} (per-row queries remain)");
        // Developer (K278, SF-R6-9): the AC's "at most 12" counted the per-request floor wrongly: the fixed floor (tenant scope, rule reads,
        // stocking rows, on order, open lines, vendors, demand) is 11 before the three grouped queries, so 14 is the constant; the N+1 proof
        // is small == large above. A ceiling of 14 pins the fix against a new per-storeroom or per-row query.
        Assert.True(large <= 14, $"at most 14 commands in total: {large}");
    }

    [Fact] // CO-R6-2-AC9 (C9 sibling, empty case): a storeroom with no settings, balances, reservations or transfers: suggestions are empty without error and readiness of an order without lines is not_applicable
    public async Task C9_Sibling_GivenEmptyStoreroom_WhenSuggestionsAndReadinessRead_ThenEmptyAndNotApplicable()
    {
        var x = await CtxAsync(fx, "r6r1-c9-empty");
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);

        Assert.Empty(await ListAsync(x.Admin, $"{ReorderPath}?storeroomId={room}"));
        var (c, _, wo) = await ReadyOrderAsync("empty");
        Assert.Equal("not_applicable", R6a.S(await PartsReadinessAsync(c.Admin, wo), "state"));
    }

    // ================================================================================================ CO-R6-2 D2 one in-transit definition

    private async Task<decimal> TransferServiceInTransitAsync(Guid org, Guid part, Guid room) =>
        await fx.RunAsync(org, async sp =>
        {
            var type = Type.GetType("Wrenchwell.Modules.Inventory.TransferService, Wrenchwell.Modules.Inventory");
            Assert.True(type is not null, "Wrenchwell.Modules.Inventory.TransferService exists");
            var svc = sp.GetService(type!) ?? ActivatorUtilities.CreateInstance(sp, type!);
            var method = type!.GetMethod("InTransitAsync", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.True(method is not null, "TransferService.InTransitAsync(partIds, storeroomIds, ct) exists");
            var task = (Task)method!.Invoke(svc, [new List<Guid> { part }, new List<Guid> { room }, CancellationToken.None])!;
            await task;
            var result = (System.Collections.IEnumerable)task.GetType().GetProperty("Result")!.GetValue(task)!;
            var sum = 0m;
            foreach (var kv in result)
            {
                var value = kv.GetType().GetProperty("Value")!.GetValue(kv);
                sum += (decimal)value!;
            }

            return sum;
        });

    [Fact] // CO-R6-2-AC6 (D2 sibling, behaviour unchanged): a shipped transfer of 4: IPartsAvailability in transit at the destination site equals TransferService.InTransitAsync for the part and storeroom (4)
    public async Task RFD2_GivenShippedTransfer_WhenBothInTransitFiguresRead_ThenEqual()
    {
        var x = await CtxAsync(fx, "r6r1-d2");
        var part = await PartAsync(x);
        var (from, fromMain) = await StoreroomAsync(fx, x, x.SiteA);
        var (to, toMain) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, fromMain, 6m, x.Each, 2m);
        var t = await CreateTransferOkAsync(x.Admin, from, to, TransferLine(part, fromMain, toMain, 4m));
        await OkAsync(await ShipAsync(x.Admin, Id(t)), "ship");

        var availability = (await fx.RunAsync(x.Org, sp => sp.GetRequiredService<IPartsAvailability>().ForPartsAsync(x.SiteA, [part]))).Where(r => r.PartId == part).Sum(r => r.InTransit);
        var transfer = await TransferServiceInTransitAsync(x.Org, part, to);

        Assert.Equal(4m, transfer);
        Assert.Equal(transfer, availability);
    }

    // ================================================================================================ CO-R6-3 C10 PM catalogue line unit default

    private static Dictionary<string, object?> PmLine(Guid? part, string? unit, decimal quantity = 2m, Guid? id = null, string? description = null) => new()
    {
        ["id"] = id, ["itemCode"] = null, ["description"] = description, ["quantity"] = quantity, ["unit"] = unit, ["partId"] = part,
    };

    private async Task<(R2Pm.Ctx C, Ctx I, Guid Part, string Code)> PmCtxAsync(string key)
    {
        var c = await R3Pm.CtxAsync(fx, "r6r1-pm-" + key);
        var inv = await ForWoAsync(fx, c.X);
        var part = await PartAsync(inv);
        return (c, inv, part, await UnitCodeAsync(c.Admin, inv.Each));
    }

    private static DateOnly T => R3Pm.TodayIn(R1b.Chicago);

    [Fact] // CO-R6-3-AC1 (C10): a PM saved with part line {partId, quantity 2} and no unit answers 200/201 on create and on update; the stored unit is the part's base unit code and unit_id its base unit
    public async Task C10_GivenCatalogueLineWithoutUnit_WhenPmCreatedAndUpdated_ThenUnitDefaultsFromPart()
    {
        var (c, inv, part, code) = await PmCtxAsync("unit-default");
        var body = R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(T.AddDays(20)), lead: 7);
        body["partLines"] = new List<Dictionary<string, object?>> { PmLine(part, null) };

        var view = await R2Pm.CreateOkAsync(c.Admin, body);

        var pm = R1b.Id(view);
        var row = (await R4Pm.PartLineRowsAsync(fx, c.Org, pm)).Single();
        Assert.Equal(code, R3Pm.S(row, "unit"));
        Assert.Equal(inv.Each.ToString(), R3Pm.S(row, "unit_id"));
        var lineId = R1b.Id(R1b.Items(view, "partLines").Single());

        var put = await R2Pm.EditAsync(c.Admin, pm, i => i["partLines"] = new List<Dictionary<string, object?>> { PmLine(part, null, 3m, lineId) });
        Assert.True(put.IsSuccessStatusCode, $"update with a catalogue line and no unit: {(int)put.StatusCode} {await put.Content.ReadAsStringAsync()}");
        var after = (await R4Pm.PartLineRowsAsync(fx, c.Org, pm)).Single(r => R3Pm.S(r, "retired_at") is null);
        Assert.Equal(code, R3Pm.S(after, "unit"));
    }

    [Fact] // CO-R6-3-AC2 (C10 siblings): a supplied unit "BX" on a catalogue line wins over the base unit; a custom (non-catalogue) line with no unit is still 422 on partLines[0].unit and no PM is saved
    public async Task C10_Sibling_GivenSuppliedUnitOrCustomLine_WhenPmSaved_ThenSuppliedWinsAndCustomStillRefused()
    {
        var (c, _, part, _) = await PmCtxAsync("unit-siblings");
        var asset = await R3Pm.NewAssetAsync(c);
        var body = R3Pm.Body(c, asset, R2Pm.Monthly(T.AddDays(20)), lead: 7);
        body["partLines"] = new List<Dictionary<string, object?>> { PmLine(part, "BX") };
        var pm = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, body));
        Assert.Equal("BX", R3Pm.S((await R4Pm.PartLineRowsAsync(fx, c.Org, pm)).Single(), "unit"));

        var custom = R3Pm.Body(c, asset, R2Pm.Monthly(T.AddDays(20)), lead: 7);
        custom["partLines"] = new List<Dictionary<string, object?>> { PmLine(null, null, description: "Grease cartridge (synthetic)") };
        await R1b.FieldErrorAsync(await R2Pm.CreateAsync(c.Admin, custom), "custom line without a unit", "partLines[0].unit");
        Assert.Equal(0L, await R2Pm.PmRowsByNameAsync(fx, c.Org, (string)custom["name"]!));
    }

    // ================================================================================================ CO-R6-3 D5 / D6 unreserve precedence and code

    private async Task<(Wo W, Guid Wo, Guid Planned, Guid Reserved)> UnreserveLinesAsync(string key)
    {
        var w = await WoAsync(fx, "r6r1-" + key);
        var (part, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var planned = await CatalogueLineAsync(w.Admin, wo, part, 1m, room);
        var reserved = await CatalogueLineAsync(w.Admin, wo, part, 2m, room, reserve: true);
        return (w, wo, planned, reserved);
    }

    private static Task<HttpResponseMessage> UnreserveAsync(ApiClient c, Guid wo, Guid line, string reason) =>
        LineActionAsync(c, wo, line, "unreserve", new Dictionary<string, object?> { ["reasonCode"] = reason });

    [Fact] // CO-R6-3-AC3 (D5): a too-short reason "x" sent to unreserve answers 404 for a line that does not exist, 409 for a planned line and 422 reason_required for a reserved line (state first, then the body)
    public async Task RFD5_GivenShortReason_WhenUnreserved_ThenNotFoundThenConflictThenReasonRequired()
    {
        var (w, wo, planned, reserved) = await UnreserveLinesAsync("d5");

        await StatusAsync(await UnreserveAsync(w.Admin, wo, Guid.CreateVersion7(), "x"), HttpStatusCode.NotFound, "unreserve a missing line");
        await StatusAsync(await UnreserveAsync(w.Admin, wo, planned, "x"), HttpStatusCode.Conflict, "unreserve a planned line");
        await RefusedAsync(await UnreserveAsync(w.Admin, wo, reserved, "x"), 422, "reason_required", "unreserve a reserved line with a 1-character reason");
        Assert.Equal(1L, await ActiveForLineAsync(fx, w.Org, reserved));
    }

    [Fact] // CO-R6-3-AC3 (D5 sibling): an empty reason on a reserved line releases it with the manual default
    public async Task RFD5_Sibling_GivenEmptyReason_WhenUnreserved_ThenReleasedManual()
    {
        var (w, wo, _, reserved) = await UnreserveLinesAsync("d5-empty");

        await OkAsync(await UnreserveAsync(w.Admin, wo, reserved, string.Empty), "unreserve with no reason");

        Assert.Equal("released|manual", string.Join("|", (await ReservationsAsync(fx, w.Org, reserved)).Select(r => S(r, "state") + "|" + S(r, "released_reason"))));
    }

    [Fact] // CO-R6-3-AC4 (D6): a 501-character reason answers 422 with the one code reason_required (no reason_invalid); the reservation stays
    public async Task RFD6_GivenTooLongReason_WhenUnreserved_Then422ReasonRequired()
    {
        var (w, wo, _, reserved) = await UnreserveLinesAsync("d6");

        await RefusedAsync(await UnreserveAsync(w.Admin, wo, reserved, new string('r', 501)), 422, "reason_required", "unreserve with a 501-character reason");

        Assert.Equal(1L, await ActiveForLineAsync(fx, w.Org, reserved));
    }

    // ================================================================================================ CO-R6-3 D7 revision allowlist

    private async Task<(Ctx X, Chain Po, U Viewer)> RevisedPoAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        var po = await PoChainAsync(fx, x, 10m, 5.4321m);
        await OkAsync(await RevisePoAsync(x.Admin, po.Po, po.PoLine, 9m), "revise 10 to 9");
        var viewer = await x.RoleUserAsync(fx, "r6d7view", "purchasing.view", "inventory.view");
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.purchase_order_revision
            SET after = after || jsonb_build_object('costRate', 9.99, 'lines', jsonb_build_array(jsonb_build_object(
                    'id', @l::text, 'lineNo', 1, 'quantityOrdered', 9, 'rate', 9.99, 'unitPriceUsd', 5.0000, 'expectedDate', '2026-12-01', 'cancelled', false)))
            WHERE purchase_order_id = @p
            """, ("l", po.PoLine.ToString()), ("p", po.Po));
        return (x, po, viewer);
    }

    [Fact] // CO-R6-3-AC5 (D7): a revision snapshot with an unknown field costRate and a nested line field rate (inserted as fixture state): a purchasing.view-only user sees neither, nor any usd/price/amount/total key; quantities, line numbers, expected date and cancelled remain
    public async Task RFD7_GivenUnknownKeysInRevision_WhenViewOnlyReads_ThenAllowlistDropsThem()
    {
        var (_, po, viewer) = await RevisedPoAsync("r6r1-d7");

        var view = await PoViewAsync(viewer.Client, po.Po);

        var revisions = Items(view["revisions"]);
        Assert.NotEmpty(revisions);
        var keys = revisions.SelectMany(r => AllKeys(r["after"]).Concat(AllKeys(r["before"]))).ToList();
        Assert.DoesNotContain("costRate", keys);
        Assert.DoesNotContain("rate", keys);
        Assert.DoesNotContain(keys, k => k.Contains("usd", StringComparison.OrdinalIgnoreCase) || k.Contains("price", StringComparison.OrdinalIgnoreCase)
                                         || k.Contains("amount", StringComparison.OrdinalIgnoreCase) || k.Contains("total", StringComparison.OrdinalIgnoreCase));
        foreach (var kept in new[] { "lineNo", "quantityOrdered", "expectedDate", "cancelled" }) Assert.Contains(kept, keys);
    }

    [Fact] // CO-R6-3-AC5 / AC6 (D7 siblings): the purchasing.order holder still sees the prices in the revision; a user of another organization gets 404 with the missing-record body
    public async Task RFD7_Sibling_GivenOrderHolderAndOtherOrg_WhenRevisionsRead_ThenPricesShownAndOtherOrg404()
    {
        var (x, po, _) = await RevisedPoAsync("r6r1-d7-sib");
        var other = await CtxAsync(fx, "r6r1-d7-other");

        var view = await PoViewAsync(x.Admin, po.Po);

        Assert.Contains("unitPriceUsd", Items(view["revisions"]).SelectMany(r => AllKeys(r["after"])));
        var missing = await NotFoundBodyAsync(await other.Admin.GetAsync($"{PurchaseOrders}/{Guid.CreateVersion7()}"), "a missing order");
        Assert.Equal(missing, await NotFoundBodyAsync(await other.Admin.GetAsync($"{PurchaseOrders}/{po.Po}"), "another organization's order"));
    }

    // ================================================================================================ CO-R6-4 O3 close withdraws pending extensions

    private async Task<(Guid Wo, R3bQa.U Tec)> InProgressOrderAsync(WoQa.Ctx x, string who)
    {
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", who, x.O.Org.SiteId);
        var asset = await R6aQa.LowRiskAssetAsync(fx, x, "Low-risk fan " + who);
        return (await R6aQa.InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset]), tec);
    }

    private async Task CompleteAndCloseAsync(WoQa.Ctx x, Guid wo, R3bQa.U tec)
    {
        await R6aQa.CompleteOkAsync(tec.Client, wo, await R6aQa.CloseoutBodyForAsync(tec.Client, wo));
        if (await fx.DbStatusAsync(x.Org, wo) != "closed") await WoQa.OkAsync(await R6aQa.CloseAsync(x.Admin, wo), "close");
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, wo));
    }

    private Task<JsonObject> ExtensionRowAsync(Guid org, Guid ext) =>
        R6aQa.RowAsync(fx, org, "SELECT to_jsonb(e)::text FROM app.work_order_clock_extension e WHERE id = @id", ext);

    private static async Task<Guid> RequestedExtensionAsync(ApiClient c, Guid wo, Guid clock, DateOnly newDue)
    {
        await R3Pm.OkOrCreatedAsync(await R1b.ExtendAsync(c, wo, clock, newDue, "Parts on back order (synthetic)"), "extension request");
        return R1b.Id(R1b.Items(R1b.DeadlineOf(await R1b.ClocksAsync(c, wo), clock), "extensions").Single(e => (string?)e["status"] == "requested"));
    }

    private async Task AssertWithdrawnOnCloseAsync(WoQa.Ctx x, Guid wo, Guid ext)
    {
        var row = await ExtensionRowAsync(x.Org, ext);
        Assert.Equal("withdrawn", (string?)row["status"]);
        Assert.NotNull((string?)row["decided_at"]);
        Assert.Null((string?)row["decided_by"]);
        Assert.Equal("order closed", (string?)row["decision_reason"]);
        var text = await R1b.DeadlineAuditTextAsync(fx, x.Org, R1b.ClockRetargeted, wo);
        Assert.Contains("\"withdrawn\"", text, StringComparison.Ordinal);
        Assert.Contains("close", text, StringComparison.Ordinal);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_clock_extension WHERE work_order_id = @w AND status = 'requested'", ("w", wo)));
    }

    [Fact] // CO-R6-4-AC1 (O3): a RUNNING clock with a requested extension: closing the order withdraws the request (decided_at set, no decider, reason "order closed", retargeted audited with cause close); the clock is satisfied
    public async Task O3_GivenRunningClockWithPendingExtension_WhenOrderClosed_ThenWithdrawn()
    {
        var x = await WoQa.SetupAsync(fx, "r6r1-o3-run");
        var tid = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(30, extensionMaxCount: 2, extensionCapDays: 120, effectiveFrom: R1b.LocalToday(R1b.Chicago))));
        var (wo, tec) = await InProgressOrderAsync(x, "o3run");
        var view = await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow);
        var clock = R1b.Id(view);
        var ext = await RequestedExtensionAsync(x.Admin, wo, clock, R1b.ParseDay(view["startLocalDate"]).AddDays(60));

        await CompleteAndCloseAsync(x, wo, tec);

        await AssertWithdrawnOnCloseAsync(x, wo, ext);
        Assert.Equal("satisfied", (string?)R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["status"]);
    }

    [Fact] // CO-R6-4-AC1 (O3, breached sibling) + AC3: a BREACHED clock with a requested extension: closing withdraws it the same way; approving the withdrawn request afterwards is 409 and the due date is unchanged
    public async Task O3_GivenBreachedClockWithPendingExtension_WhenOrderClosed_ThenWithdrawnAndApproveRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r6r1-o3-breach");
        var today = R1b.LocalToday(R1b.Chicago);
        var tid = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(1, extensionMaxCount: 2, extensionCapDays: 60, effectiveFrom: today)));
        await R1b.BackdateTemplateAsync(fx, tid, today.AddDays(-90));
        var (wo, tec) = await InProgressOrderAsync(x, "o3brc");
        await R1b.BackdateOrderAsync(fx, wo, 10);
        var view = await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow.AddDays(-5));
        var clock = R1b.Id(view);
        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.Zero);
        Assert.Equal("breached", (string?)R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["status"]);
        var ext = await RequestedExtensionAsync(x.Admin, wo, clock, R1b.ParseDay(view["startLocalDate"]).AddDays(20));
        var due = (string?)(await R1b.ClockRowAsync(fx, x.Org, clock))["due_local_date"];

        await CompleteAndCloseAsync(x, wo, tec);

        await AssertWithdrawnOnCloseAsync(x, wo, ext);
        var approve = await R1b.DecideAsync(await fx.Admin2Async(x.O), wo, clock, ext, approve: true);
        Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
        Assert.Equal(due, (string?)(await R1b.ClockRowAsync(fx, x.Org, clock))["due_local_date"]);
    }

    // CO-R6-4-AC2 (O3 cancel/decline siblings): Run4 ReviewFix2Tests G6_* and ReviewFix3Tests H2_* stay green unchanged (the cancel / decline withdrawal).

    // ================================================================================================ CO-R6-4 RV-a pinned

    // CO-R6-4-AC4 (RV-a, pinned as kept): a closed order with a chained clock started at close (DC7) accepts an extension request on that clock,
    // and another approver approves it. QA finding (Gate 3): on main 04482a9 the request is ALREADY refused, 409 "This record cannot be changed
    // this way." (a WW001/WW003 database seal refusal, Api Pipeline.cs:286) - the closed order's seal blocks the extension row - so the grounding's
    // reachability claim (grounding_C 3.5) does not hold as read; the AC as written needs a ruling (loosen the seal for chained clocks, or pin 409).
    [Fact]
    // Developer, Gate 3 ruling RS10 (K277): RV-a is kept AS IS, and as read on disk "as is" is the seal's 409: the test pins that behaviour
    // (no extension row is stored) instead of the AC's 200, which rested on the grounding's unreachable premise (SF-R6-8).
    public async Task RVa_GivenChainedClockOnClosedOrder_WhenExtensionRequested_ThenRefusedBySealAndNothingStored()
    {
        var x = await WoQa.SetupAsync(fx, "r6r1-rva-chain");
        var today = R1b.LocalToday(R1b.Chicago);
        var follow = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(10, extensionMaxCount: 2, extensionCapDays: 60, effectiveFrom: today)));
        var first = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(30, effectiveFrom: today), follow));
        var (wo, tec) = await InProgressOrderAsync(x, "rvach");
        var firstClock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, first, DateTimeOffset.UtcNow));
        await CompleteAndCloseAsync(x, wo, tec);
        var chained = R1b.Deadlines(await R1b.ClocksAsync(x.Admin, wo)).Single(d => (string?)d["id"] != firstClock.ToString());
        Assert.Equal("running", (string?)chained["status"]);
        var clock = R1b.Id(chained);

        var res = await R1b.ExtendAsync(x.Admin, wo, clock, R1b.ParseDay(chained["startLocalDate"]).AddDays(30), "After the close (synthetic)");

        Assert.Equal(409, (int)res.StatusCode);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_clock_extension WHERE clock_id = @c", ("c", clock)));
        Assert.Equal("running", (string?)R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock)["status"]);
    }

    [Fact] // CO-R6-4-AC4 (RV-a sibling): a cancelled order's clock refuses an extension request with 409 clk_invalid_transition
    public async Task RVa_Sibling_GivenCancelledOrder_WhenExtensionRequested_Then409InvalidTransition()
    {
        var x = await WoQa.SetupAsync(fx, "r6r1-rva-cancel");
        var tid = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(30, extensionMaxCount: 2, extensionCapDays: 60, effectiveFrom: R1b.LocalToday(R1b.Chicago))));
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        var view = await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow);
        await WoQa.StepAsync(x.Admin, wo, "cancel", reasonId: await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListCancel, "duplicate"));

        var res = await R1b.ExtendAsync(x.Admin, wo, R1b.Id(view), R1b.ParseDay(view["startLocalDate"]).AddDays(40), "After the cancel (synthetic)");

        await R1b.CodeAsync(res, HttpStatusCode.Conflict, R1b.InvalidTransitionCode, "extension on a cancelled order");
    }

    // ================================================================================================ CO-R6-4 CSE-27 audit sites

    private Task<long> ActionSinceAsync(Guid org, string action, long seq) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND seq > @s", ("a", action), ("s", seq));

    private Task<string> ActionTextSinceAsync(Guid org, string action, long seq) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(entity_id::text, '') || ' ' || coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action = @a AND seq > @s
            """, ("a", action), ("s", seq)));

    [Fact] // CO-R6-4-AC5 (CSE-27 #1): a running timer past the limit, the time sheet read twice: exactly one workorders.timeentry.limit_flagged row naming the entry and the order; the second read adds none
    public async Task CSE27_1_GivenTimerPastLimit_WhenSheetReadTwice_ThenLimitFlaggedAuditedOnce()
    {
        var x = await WoQa.SetupAsync(fx, "r6r1-cse27-timer");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "c27t", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec);
        var entry = await R5aQa.StartTimerOkAsync(tec.Client, wo);
        await R5aQa.BackdateStartAsync(fx, x.Org, entry, 13);
        var seq = await MaxSeqAsync(fx, x.Org);

        Assert.True((bool)R5aQa.Entry(await R5aQa.TimeAsync(tec.Client, wo), entry)["overLimit"]!);
        await R5aQa.TimeAsync(tec.Client, wo);

        Assert.Equal(1L, await ActionSinceAsync(x.Org, "workorders.timeentry.limit_flagged", seq));
        var text = await ActionTextSinceAsync(x.Org, "workorders.timeentry.limit_flagged", seq);
        Assert.Contains(entry.ToString(), text, StringComparison.Ordinal);
        Assert.Contains(wo.ToString(), text, StringComparison.Ordinal);
    }

    [Fact] // CO-R6-4-AC6 (CSE-27 #2): a requester-visible comment read on the status page twice: one comments.comment.first_shown row (ids, no comment text); an internal comment is never stamped or audited
    public async Task CSE27_2_GivenVisibleAndInternalComments_WhenStatusPageReadTwice_ThenFirstShownAuditedOnceWithoutText()
    {
        var t = await Tq.SetupAsync(fx, "r6r1-cse27-shown");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(t, sink);
        var k = await Tq.PublicRequestAsync(fx, t, sink, link);
        var shownText = $"The part arrives Friday {Guid.NewGuid():N}"[..32];
        var hiddenText = $"Internal note only {Guid.NewGuid():N}"[..30];
        var shown = await R5bQa.PostRqOkAsync(t.D.Client, k.Id, shownText, R5bQa.Visible);
        var hidden = await R5bQa.PostRqOkAsync(t.D.Client, k.Id, hiddenText, R5bQa.InternalVis);
        var seq = await MaxSeqAsync(fx, t.Org);

        await Tq.StatusOkAsync(fx, k);
        var stamp = await fx.AsAppAsync(t.Org, c => Sql.ScalarAsync<string>(c, "SELECT first_shown_to_requester_at::text FROM app.comment WHERE id = @c", ("c", shown)));
        await Tq.StatusOkAsync(fx, k);

        Assert.Equal(1L, await ActionSinceAsync(t.Org, "comments.comment.first_shown", seq));
        var text = await ActionTextSinceAsync(t.Org, "comments.comment.first_shown", seq);
        Assert.Contains(shown.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain(shownText, text, StringComparison.Ordinal);
        Assert.DoesNotContain(hidden.ToString(), text, StringComparison.Ordinal);
        Assert.Equal(stamp, await fx.AsAppAsync(t.Org, c => Sql.ScalarAsync<string>(c, "SELECT first_shown_to_requester_at::text FROM app.comment WHERE id = @c", ("c", shown))));
        Assert.Equal(0L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.comment WHERE id = @c AND first_shown_to_requester_at IS NOT NULL", ("c", hidden)));
    }

    [Fact] // CO-R6-4-AC7 (CSE-27 #3): a reviewer on two enabled links (one keeps another fallback, one falls below the minimum) is deactivated: two requests.intakelink.reviewer_deactivated rows; the link below the minimum is disabled by the system (audited); the other stays enabled
    public async Task CSE27_3_GivenReviewerOnTwoLinks_WhenDeactivated_ThenTwoReviewerRowsAndOneLinkDisabled()
    {
        var x = await RqQa.SetupAsync(fx, "r6r1-cse27-rev");
        await using var sink = new SmtpSink();
        var flo = await fx.CreateUserAsync(x.Org, "Flo Fallback", RqQa.Email("flo"), BaselineRoles.Supervisor);
        await RqQa.MailToAsync(x.Admin, sink);
        await Rb.SiteQueueAsync(x.Admin, x.Site, await Rb.TeamAsync(x.Admin, "Default queue", x.Site));
        var keeps = await RqQa.CreateLinkAsync(x.Admin, RqQa.NewLink(x, label: "Keeps a fallback (QA)"));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await RqQa.ReviewersAsync(x.Admin, keeps.Id, [x.Designated], [flo, x.Fallback]));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await RqQa.ActAsync(x.Admin, keeps.Id, "enable"));
        var falls = await RqQa.CreateLinkAsync(x.Admin, RqQa.NewLink(x, label: "Falls below (QA)"));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await RqQa.ReviewersAsync(x.Admin, falls.Id, [x.Designated], [flo]));
        await R2.AssertStatusAsync(HttpStatusCode.OK, await RqQa.ActAsync(x.Admin, falls.Id, "enable"));
        var seq = await MaxSeqAsync(fx, x.Org);

        var user = await WoQa.OkAsync(await x.Admin.GetAsync($"/api/v1/users/{flo}"), "GET user");
        var res = await x.Admin.PostAsync($"/api/v1/users/{flo}/deactivate", new { reason = "Left the company", rowVersion = (int)user["rowVersion"]! });
        Assert.True(res.IsSuccessStatusCode, $"deactivate: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");

        Assert.Equal(2L, await ActionSinceAsync(x.Org, "requests.intakelink.reviewer_deactivated", seq));
        Assert.Equal("disabled", await fx.LinkStatusAsync(x.Org, falls.Id));
        Assert.Equal("enabled", await fx.LinkStatusAsync(x.Org, keeps.Id));
        Assert.Equal(1L, await ActionSinceAsync(x.Org, "requests.intakelink.disabled", seq));
        Assert.Contains("by_system", await ActionTextSinceAsync(x.Org, "requests.intakelink.disabled", seq), StringComparison.Ordinal);
    }

    [Fact] // CO-R6-4-AC8 (CSE-27 #4): a request marked spam then restored: spam_restored and retention_released both written (retention_released carries the stamp count and retain-until); the stamps read retain_until 9999-12-31
    public async Task CSE27_4_GivenSpamRequest_WhenRestored_ThenRetentionReleasedAudited()
    {
        var x = await Tq.SetupAsync(fx, "r6r1-cse27-spam");
        var id = await Tq.StaffRequestAsync(x);
        await Tq.ActOkAsync(x.Admin, id, "spam", new { reason = "Junk (QA)" });
        var seq = await MaxSeqAsync(fx, x.Org);

        await Tq.ActOkAsync(x.Admin, id, "restore", new { reason = "A real leak after all" });

        Assert.Equal(1L, await ActionSinceAsync(x.Org, "requests.request.spam_restored", seq));
        Assert.Equal(1L, await ActionSinceAsync(x.Org, "requests.request.retention_released", seq));
        Assert.Contains("9999-12-31", await ActionTextSinceAsync(x.Org, "requests.request.retention_released", seq), StringComparison.Ordinal);
        // Developer (K278): DateOnly.MaxValue is stored by Npgsql as the date 'infinity'; the audit payload states it as 9999-12-31
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.retention_stamp WHERE record_id = @r AND status <> 'purged' AND retain_until <> 'infinity'::date", ("r", id)));
    }
}
