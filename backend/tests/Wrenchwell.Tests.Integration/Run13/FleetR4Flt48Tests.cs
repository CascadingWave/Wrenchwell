using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R4, FLT-48 (red first): the official out-of-service order (record type out_of_service_order). The create sets the vehicle out of
/// service in the same transaction (source official_order, reason "official order", assets.outofservice.set_by_order; an open episode is
/// reused); each required repair gets its work order; a repair completes only when its order is Completed or with a completion note
/// (409 repair_work_order_not_completed); the close needs every repair completed (409 status_clearance_required); the return is refused
/// 409 official_order_open with no override while the order is open (assets.outofservice.return_refused_order) and then still needs the
/// return-to-service sign-off (409 signoff_required, as built); sticker ticks record who and when (before_repairs_complete); the disposal
/// guard lists the open order (blocker kind out_of_service_order, F1224). Seam G7.
/// </summary>
public sealed class FleetR4Flt48Tests(TestDatabase fx)
{
    private sealed record Ow(Pi P, R2Pack.Person Gina, Guid T114);

    private async Task<Ow> OrderWorldAsync(string key, bool alsoSouth = false)
    {
        var p = await R4WorldAsync(fx, key, alsoSouth: alsoSouth);
        var gina = await GinaAsync(fx, p.W);
        var t114 = await F2.TruckAsync(fx, p.W, "T-114");
        await MoveAsync(fx, p.W, At(3, 10, 8, 15));
        return new Ow(p, gina, t114);
    }

    private Task<Oos> OrderAsync(Ow o, string title = "OOS-0310") => OrderWithRepairsAsync(fx, o.P.W, o.Gina.Client, o.T114, At(3, 10, 8, 15), title);

    private Task<R2Pack.Person> AllStatusPlannerAsync(Ow o) =>
        R4P.PersonAsync(fx, o.P.X, "Pat", [o.P.North], "assets.view", "assets.edit", "assets.administer", "work_orders.view", "work_orders.edit", "work_orders.verify", "work_orders.override");

    [Fact] // FLT-48-AC1: Gina records the order (State Highway Patrol, RI-2027-0310, sticker applied, two repairs) at 08:15 on 10 March: vehicle 114 is out of service with reason "official order" (source official_order, set_by_order), two work orders are linked and one records.packrecord.created row is written
    public async Task FLT48_AC1_GivenInServiceVehicle_WhenOrderRecorded_ThenOutOfServiceAndRepairOrders()
    {
        var o = await OrderWorldAsync("48a1");
        var order = await OrderAsync(o);
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
        var ev = await LastStatusEventAsync(fx, o.P.Org, o.T114);
        Assert.StartsWith("out_of_service|" + OfficialOrderSource + "|", ev, StringComparison.Ordinal);
        Assert.Contains(OfficialOrderLabel, ev, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await AuditAboutAsync(fx, o.P.Org, SetByOrder, o.T114));
        Assert.Equal(2, (await OrdersOfAsync(fx, o.P.Org, order.Record)).Length);
        Assert.Equal(1L, await AuditAboutAsync(fx, o.P.Org, Created, order.Record));
        var layout = Items(FleetRoot(), "record_layouts").FirstOrDefault(l => (string?)l["record_type_code"] == OosOrder);
        Assert.True(layout is not null, "the shipped layout of out_of_service_order");
        Assert.Contains("info_note", layout!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("unverified", layout.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FLT-48-AC1 (negative, design): a recorder without the out-of-service permission at the vehicle's site is refused 403 and no record and no episode exist
    public async Task FLT48_AC1_GivenNoOutOfServicePermission_WhenOrderRecorded_Then403AndNothing()
    {
        var o = await OrderWorldAsync("48a1n");
        var clerk = await R4P.PersonAsync(fx, o.P.X, "Clara", [o.P.North], "assets.view", "pack_records.view", "pack_records.create");
        var res = await CreateRecordAsync(clerk.Client, OosOrder, o.P.North, "OOS-NOPERM", OrderFields(o.T114, At(3, 10, 8, 15)), o.T114);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, o.P.Org, OosOrder));
        Assert.Equal(0L, await EpisodesAsync(fx, o.P.Org, o.T114));
    }

    [Fact] // FLT-48-AC1 (negative): an order with neither issuing agency nor issuing person is refused (one of the two is required) and the vehicle stays in service
    public async Task FLT48_AC1_GivenNoIssuer_WhenOrderRecorded_ThenRefused()
    {
        var o = await OrderWorldAsync("48a1i");
        var res = await CreateRecordAsync(o.Gina.Client, OosOrder, o.P.North, "OOS-NOISSUER", OrderFields(o.T114, At(3, 10, 8, 15), agency: null, person: null), o.T114);
        Assert.Equal(422, (int)res.StatusCode);
        Assert.Equal(0L, await EpisodesAsync(fx, o.P.Org, o.T114));
    }

    [Fact] // FLT-48-AC2 (negative): with the brake chamber repair completed and the air line open, a planner with every status permission returns the vehicle with "Shop lead approves": 409 official_order_open naming the open repair, return_refused_order audited, still out of service
    public async Task FLT48_AC2_GivenOpenRepair_WhenReturned_Then409NoOverride()
    {
        var o = await OrderWorldAsync("48a2");
        var order = await OrderAsync(o);
        await F2.OrderStatusAsync(fx, order.Orders[0], "completed");
        await R9Calc.OkAsync(await CompleteRepairAsync(o.Gina.Client, order.Record, order.Repairs[0]), "complete the brake chamber repair");
        await MoveAsync(fx, o.P.W, At(3, 11, 9));
        var pat = await AllStatusPlannerAsync(o);
        var text = await RefusedAsync(await ReturnAsync(pat.Client, o.T114, "Shop lead approves"), 409, OfficialOrderOpen, "return with an open repair", AirLine);
        Assert.DoesNotContain(Chamber, text, StringComparison.Ordinal);
        Assert.True(await AuditAboutAsync(fx, o.P.Org, ReturnRefusedOrder, o.T114) >= 1, "assets.outofservice.return_refused_order");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
    }

    [Fact] // FLT-48-AC3: a close with one repair open answers 409 status_clearance_required; with both repairs completed and the order closed by Gina's signature, the return without the sign-off answers 409 signoff_required and with the sign-off it succeeds and the episode closes
    public async Task FLT48_AC3_GivenClosedOrder_WhenReturned_ThenSignoffStillNeeded()
    {
        var o = await OrderWorldAsync("48a3");
        var order = await OrderAsync(o);
        await F2.OrderStatusAsync(fx, order.Orders[0], "completed");
        await R9Calc.OkAsync(await CompleteRepairAsync(o.Gina.Client, order.Record, order.Repairs[0]), "complete repair 1");
        await RefusedAsync(await SignSlotAsync(fx, o.Gina, order.Record), 409, ClearanceRequired, "close with a repair open", AirLine);
        await MoveAsync(fx, o.P.W, At(3, 12, 10));
        await F2.OrderStatusAsync(fx, order.Orders[1], "completed");
        await R9Calc.OkAsync(await CompleteRepairAsync(o.Gina.Client, order.Record, order.Repairs[1]), "complete repair 2");
        Assert.Equal(2L, await AuditAboutAsync(fx, o.P.Org, RepairCompleted, order.Record));
        await R9Calc.OkAsync(await SignSlotAsync(fx, o.Gina, order.Record), "Gina signs order cleared");
        Assert.Equal("true", (await RecordStateAsync(fx, o.P.Org, order.Record)).Split('|')[2]);

        var pat = await AllStatusPlannerAsync(o);
        await RefusedAsync(await ReturnAsync(pat.Client, o.T114, null), 409, SignoffRequired, "return without the sign-off");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
        await R6aQa.OkOrCreatedAsync(await R6aQa.ReturnToServiceAsync(o.P.Dana, order.Orders[1], o.T114), "return with the sign-off");
        Assert.Equal("in_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
    }

    [Fact] // FLT-48-AC4: the brake chamber entry linked to WO-2027-0431 in progress cannot be completed (409 repair_work_order_not_completed, entry open); a repair done elsewhere completes with the note "Done at Gulf Coast Truck Repair, invoice 8841" and no work order
    public async Task FLT48_AC4_GivenOpenWorkOrder_WhenRepairCompleted_Then409AndOutsideNoteAccepted()
    {
        var o = await OrderWorldAsync("48a4");
        var order = await OrderAsync(o);
        await F2.OrderStatusAsync(fx, order.Orders[0], "in_progress");
        await RefusedAsync(await CompleteRepairAsync(o.Gina.Client, order.Record, order.Repairs[0]), 409, RepairWoOpen, "complete with the order in progress");
        Assert.StartsWith("open|", await EntryRowAsync(fx, o.P.Org, order.Repairs[0]), StringComparison.Ordinal);

        var outside = R9Calc.Id(await R12Rec.CreatedAsync(await R12Rec.EntryAsync(o.Gina.Client, order.Record,
            R12Rec.EntryBody("required_repair", new Dictionary<string, object?> { ["description"] = "Replace mud flap bracket" })), "an outside repair entry"));
        Assert.Equal(422, (int)(await CompleteRepairAsync(o.Gina.Client, order.Record, outside, "ab")).StatusCode);
        await R9Calc.OkAsync(await CompleteRepairAsync(o.Gina.Client, order.Record, outside, "Done at Gulf Coast Truck Repair, invoice 8841"), "outside repair with a note");
        Assert.StartsWith("completed|", await EntryRowAsync(fx, o.P.Org, outside), StringComparison.Ordinal);
        Assert.Contains("invoice 8841", await EntryRowAsync(fx, o.P.Org, outside), StringComparison.Ordinal);
    }

    [Fact] // FLT-48-AC5: sticker applied by Gina at 08:20 on 10 March; "sticker removed" recorded by Lou on 11 March with a repair open: the entry stores Lou and the instant, carries before_repairs_complete true, and records.oosorder.sticker_recorded is written for each
    public async Task FLT48_AC5_GivenOpenRepair_WhenStickerRemoved_ThenFlaggedWithWhoAndWhen()
    {
        var o = await OrderWorldAsync("48a5");
        var order = await OrderAsync(o);
        await MoveAsync(fx, o.P.W, At(3, 10, 8, 20));
        await R12Rec.CreatedAsync(await StickerAsync(o.Gina.Client, order.Record, "applied"), "sticker applied");
        await MoveAsync(fx, o.P.W, At(3, 11, 7));
        var lou = await R4P.PersonAsync(fx, o.P.X, "Lou", [o.P.North], "assets.view", "pack_records.view", "pack_records.edit");
        var removed = R9Calc.Id(await R12Rec.CreatedAsync(await StickerAsync(lou.Client, order.Record, "removed"), "sticker removed"));
        var row = await EntryRowAsync(fx, o.P.Org, removed);
        Assert.Contains("\"before_repairs_complete\": true", row.Replace("\"before_repairs_complete\":true", "\"before_repairs_complete\": true"), StringComparison.Ordinal);
        Assert.EndsWith(lou.Id.ToString(), row, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2L, await AuditAboutAsync(fx, o.P.Org, StickerRecorded, order.Record));
        Assert.Contains("before_repairs_complete", await PayloadAsync(fx, o.P.Org, StickerRecorded, order.Record), StringComparison.Ordinal);
    }

    [Fact] // FLT-48-AC6: vehicle 114 already out of service for a transmission repair; the order sent with operation id c3d1-40 and retried: no second episode (episode_reused true), the retry replays the first answer and writes no second record or audit row
    public async Task FLT48_AC6_GivenOpenEpisode_WhenOrderCreatedAndRetried_ThenEpisodeReusedAndOneRecord()
    {
        var o = await OrderWorldAsync("48a6");
        await OutOfServiceAsync(fx, o.P.W, o.T114);
        var op = "c3d1-40-" + Guid.NewGuid().ToString("N")[..8];
        var fields = OrderFields(o.T114, At(3, 10, 8, 15));
        var first = await R12Rec.CreatedAsync(await CreateRecordAsync(o.Gina.Client, OosOrder, o.P.North, "OOS-REUSE", fields, o.T114, op), "create the order");
        var retry = await R12Rec.CreatedAsync(await CreateRecordAsync(o.Gina.Client, OosOrder, o.P.North, "OOS-REUSE", fields, o.T114, op), "retry");
        Assert.Equal(R9Calc.Id(first), R9Calc.Id(retry));
        Assert.Equal(1L, await RecordsOfTypeAsync(fx, o.P.Org, OosOrder));
        Assert.Equal(1L, await EpisodesAsync(fx, o.P.Org, o.T114));
        Assert.Equal(1L, await AuditAboutAsync(fx, o.P.Org, Created, R9Calc.Id(first)));
        var payload = await PayloadAsync(fx, o.P.Org, SetByOrder, o.T114) + await PayloadAsync(fx, o.P.Org, Created, R9Calc.Id(first));
        Assert.Matches("\"episode_reused\":\\s*true", payload);
    }

    [Fact] // FLT-48 (contract 7, F1224): disposing the vehicle while the order is open is 409 disposal_blocked listing a blocker of kind out_of_service_order
    public async Task FLT48_GivenOpenOrder_WhenDisposed_ThenBlockedByOrder()
    {
        var o = await OrderWorldAsync("48dg");
        var order = await OrderAsync(o);
        var blockers = await BlockersAsync(await DisposeAsync(o.P.Dana, o.P.Dana, o.T114, RealDay(-1), await ReasonAsync(fx, o.P.W, "sold")), "dispose with an open order");
        Assert.Contains(blockers, b => R9Calc.S(b, "kind") == OosOrder || R9Calc.S(b, "blockerKind") == OosOrder);
        Assert.Contains(blockers, b => b.ToJsonString().Contains(order.Record.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // FLT-48 (contract 11): with the set_by_order audit refused the order create fails and leaves no record, no episode and no work order
    public async Task FLT48_GivenSetByOrderAuditRefused_WhenCreated_ThenAllRolledBack()
    {
        var o = await OrderWorldAsync("48tx");
        var res = await WithAuditRefusedAsync(fx, o.P.Org, SetByOrder,
            () => CreateRecordAsync(o.Gina.Client, OosOrder, o.P.North, "OOS-TX", OrderFields(o.T114, At(3, 10, 8, 15)), o.T114));
        Assert.False(Ok(res), "the create fails with the audit writer refused");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, o.P.Org, OosOrder));
        Assert.Equal("in_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
    }

    [Fact] // FLT-48-AC7: Bravo's administrator and the Alpha administrator limited to Depot South get the unknown-record 404; an AI actor creating an order is refused 403 regulated_action_person_only with one refusal row and no episode
    public async Task FLT48_AC7_GivenOtherOrgOutOfSiteAndAi_WhenReadOrCreate_Then404And403()
    {
        var o = await OrderWorldAsync("48a7");
        var order = await OrderAsync(o);
        var bravo = await F2.BravoFleetAsync(fx, o.P.W, "48a7");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (o.P.X.OutOfSite, "Depot South only") })
            await SameNotFoundAsync(() => c.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{R2Pack.PackRecords}/{order.Record}"), who);

        var t207 = await F2.TruckAsync(fx, o.P.W, "T-207", company: "AF-207");
        var seq = await R12Rec.SeqAsync(fx, o.P.Org);
        var ex = await R12Rec.InvokeAsync(o.P.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "PackRecordService", "CreateAsync",
            R2Pack.RecordBody(OosOrder, o.P.North, "OOS-AI", OrderFields(t207, At(3, 10, 8, 15)), t207));
        Assert.True(ex is CodedException { Status: 403 } c1 && c1.Code == PersonOnly, $"AI: 403 {PersonOnly}, got {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, o.P.Org, seq, "ai", "an AI actor creates an order");
        Assert.Equal(0L, await EpisodesAsync(fx, o.P.Org, t207));
    }

    [Fact] // FLT-48-AC7 negative controls: NC1 Gina reads the order (200); NC2 Gina adds an addendum correcting the vehicle reference (200)
    public async Task FLT48_AC7_NC_GivenGina_WhenReadAndAddendum_ThenServed()
    {
        var o = await OrderWorldAsync("48a7n");
        var order = await OrderAsync(o);
        await R2Pack.GetAsync(o.Gina.Client, order.Record); // NC1
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(o.Gina.Client, order.Record, "inspection_report_ref", "RI-2027-0310-A", "Report number corrected by the agency"), "NC2 addendum");
    }
}
