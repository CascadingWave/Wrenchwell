using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R4, REF-39 (red first, PARTIAL; RR12, RR13; spec 2.2, 5, 8): the clock view of an exceedance chain (U7): the ids of the calculation
/// run and the transaction stored on the record (two taps), every display field (start event, zone, content version with citation and
/// effective date, length from content, variant, due, days left, pauses, extensions, parents), every change with actor type, who, when,
/// reason, old and new; a record without a stored transaction; permission and isolation; a moved appliance keeps the stored zone.
/// </summary>
public sealed class RefrigerantR4Ref39Tests(TestDatabase fx)
{
    [Fact] // REF-39-AC1: the clock's links name the calculation run and the transaction stored on the record; each opens in one read (run: inputs, parameter set, result exceeds; transaction: quantity, date, reason, who)
    public async Task REF39_AC1_GivenChainClock_WhenLinksFollowed_ThenRunAndTransaction()
    {
        var c = await ChainWorldAsync(fx, "39a1");
        var view = ClockOf(await DetailAsync(c.L.Dana, c.Record), Repair);
        Assert.True(view is not null, "spec 5: the detail lists the repair clock");
        var run = R9Calc.G(view!["links"], "calculationRunId");
        var tx = R9Calc.G(view["links"], "transactionId");
        Assert.Equal(await FieldAsync(fx, c.L.Org, c.Record, "calc_run_id"), run.ToString());
        Assert.Equal(c.Tx, tx);
        var runView = await R9Calc.GetRunAsync(c.L.Dana, run!.Value);
        Assert.NotNull(runView["inputs"]);
        Assert.Contains("exceeds", runView.ToJsonString(), StringComparison.Ordinal);
        var txView = await R9Calc.OkAsync(await TxGetAsync(c.L.Dana, tx!.Value), "the transaction view");
        Assert.Equal("12.0000", Lb4(R9Calc.S(Tx(txView), "quantityPounds") ?? R9Calc.S(Tx(txView), "quantity_lb") ?? "0"));
    }

    [Fact] // REF-39-AC2: start 1 Mar (Central), version 1 in force, length from content, no variant, due 31 Mar, today 20 Mar: start event "refrigerant added, leak rate exceeded" with date, zone, content version 1 with citation and effective date, length, variant none, days left 11, empty pauses, extensions and changes
    public async Task REF39_AC2_GivenRepairClock_WhenRead_ThenEveryField()
    {
        var c = await ChainWorldAsync(fx, "39a2");
        Now = T(Date(3, 20), 9);
        var k = ClockOf(await DetailAsync(c.L.Dana, c.Record), Repair)!;
        Assert.Contains("refrigerant added, leak rate exceeded", k["startEvent"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal([Ds(Date(3, 1)), Chicago, Ds(Date(3, 31)), "11"], [R9Calc.S(k, "startLocalDate"), R9Calc.S(k, "siteTzId"), R9Calc.S(k, "dueLocalDate"), R9Calc.S(k, "daysLeft")]);
        Assert.Equal("1", R9Calc.S(k, "contentVersion") ?? R9Calc.S(k, "templateVersion"));
        Assert.Contains("84.106", R9Calc.S(k, "citation") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("2026-01-01", R9Calc.S(k, "effectiveFrom"));
        Assert.Equal(ContentInt(Repair, "value").ToString(System.Globalization.CultureInfo.InvariantCulture), R9Calc.S(k, "length"));
        Assert.True(k["variant"] is null || R9Calc.S(k, "variant") == "null", "variant none");
        foreach (var list in new[] { "pauses", "extensions", "changes" }) Assert.Empty(Arr(k, list));
    }

    [Fact] // REF-39-AC3 (F1398, QA H18: the restatement job only flags; Elena's start_record_move is the start correction, a person with the restatement cause): a start correction (Elena, cause), a variant change (Elena, reason) and a pause and resume: each change shows actor type, who, when, reason, old and new values; the pause shows both dates; nothing is editable
    public async Task REF39_AC3_GivenCorrectionVariantPause_WhenChangesRead_ThenActorAndValues()
    {
        var c = await ChainWorldAsync(fx, "39a3");
        Now = T(Date(3, 5), 9);
        await R9Calc.OkAsync(await CorrectAsync(c.L.Dana, c.Tx, "Date corrected from the site log", NewEntry(c.L.A, c.L.Type, "12.0000", T(Date(2, 27)))), "the correction");
        await RecomputeAndNoticeAsync(c.L.Org);
        await RestatementJobAsync(c.L.Org, T(Date(3, 5), 10));
        var elena = await ElenaAsync(fx, c.L);
        await R12Rec.CreatedAsync(await DecideExAsync(elena.Client, c.Record, "start_record_move", "approved", "Site log shows the addition on 27 Feb; apply the restated start"), "start_record_move");
        await R12Rec.CreatedAsync(await DecideExAsync(elena.Client, c.Record, "shutdown_required", "approved", "Rack feeds the blast freezer; shutting it for repair is required per plant manager"), "variant");
        Now = T(Date(3, 8), 9);
        await MothballOkAsync(c.L.Dana, c.L.A);
        await Starter4Async(c.L.Org, T(Date(3, 8), 10));
        await SmallAddAsync(c.L, T(Date(3, 12)));
        await Starter4Async(c.L.Org, T(Date(3, 12), 11));
        var changes = Arr(ClockOf(await DetailAsync(c.L.Dana, c.Record), Repair), "changes");
        Assert.True(changes.Length >= 3, "start correction, variant change and pause: " + string.Join(" || ", changes.Select(x => x.ToJsonString())));
        Assert.Contains(changes, x => R9Calc.S(x, "actorKind") == "user" && R9Calc.G(x, "actorId") == elena.Id && (R9Calc.S(x, "kind") ?? string.Empty).Contains("start", StringComparison.Ordinal)
            && (R9Calc.S(x, "reason") ?? string.Empty).Contains("27 Feb", StringComparison.Ordinal));
        Assert.DoesNotContain(changes, x => R9Calc.S(x, "actorKind") == "system" && (R9Calc.S(x, "kind") ?? string.Empty).Contains("start", StringComparison.Ordinal)); // F1398
        Assert.Contains(changes, x => R9Calc.S(x, "actorKind") == "user" && R9Calc.G(x, "actorId") == elena.Id && (R9Calc.S(x, "reason") ?? string.Empty).Contains("blast freezer", StringComparison.Ordinal));
        Assert.All(changes, x => Assert.False(string.IsNullOrEmpty(R9Calc.S(x, "at")), "when (database clock)"));
        Assert.Contains(changes, x => x["oldValue"] is not null && x["newValue"] is not null);
        var pause = Arr(ClockOf(await DetailAsync(c.L.Dana, c.Record), Repair), "pauses").Single();
        Assert.Contains(Ds(Date(3, 8)), pause.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(Ds(Date(3, 12)), pause.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // REF-39-AC4: a clock whose record has no stored transaction (fixture) shows the calculation link and "transaction not stored" without an error; a variant clock shows "industrial process shutdown" with the decision's reason and the content variant length
    public async Task REF39_AC4_GivenNoTransactionAndVariant_WhenRead_ThenNotStoredAndVariant()
    {
        var c = await ChainWorldAsync(fx, "39a4");
        // set-up (never asserted): a record made before the transaction link existed (C-R2 fixture)
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = fields - 'transaction_id' WHERE id = @r", ("r", c.Record));
        var detail = await DetailAsync(c.L.Dana, c.Record);
        var k = ClockOf(detail, Repair)!;
        Assert.NotNull(R9Calc.G(k["links"], "calculationRunId"));
        Assert.Contains("transaction not stored", k.ToJsonString() + detail.ToJsonString(), StringComparison.Ordinal);
        var v = await ChainWorldAsync(fx, "39a4b");
        await R12Rec.CreatedAsync(await DecideExAsync(v.L.Dana, v.Record, "shutdown_required", "approved", "Rack feeds the blast freezer; shutdown needed"), "variant");
        var vk = ClockOf(await DetailAsync(v.L.Dana, v.Record), Repair)!;
        Assert.Contains("industrial process shutdown", vk.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("blast freezer", vk.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(ContentInt(Repair, "variant_length").ToString(System.Globalization.CultureInfo.InvariantCulture), R9Calc.S(vk, "length"));
    }

    [Fact] // REF-39-AC5: refrigerant.view at Depot South only, and a user with neither clocks.view nor refrigerant.view: 404 for the record and the clock (unknown-id body); NC1 Elena 200; NC2 a clocks.view-only user reads the generic clock route 200 without the exceedance panel
    public async Task REF39_AC5_GivenNoPermission_WhenReading_ThenSame404()
    {
        var c = await ChainWorldAsync(fx, "39a5", alsoPlant2: true);
        var south = await WithVerbsAsync(fx, c.L.W, "Sid", [c.L.W.Plant2], "refrigerant.view", "clocks.view");
        var none = await WithVerbsAsync(fx, c.L.W, "Nils", [c.L.W.Plant1], "assets.view");
        foreach (var (who, client) in new[] { ("Depot South viewer", south.Client), ("no verbs", none.Client) })
        {
            await SameNotFoundAsync(() => client.GetAsync(ExPath(Guid.CreateVersion7())), () => client.GetAsync(ExPath(c.Record)), $"{who} reads the exceedance");
            await SameNotFoundAsync(() => client.GetAsync($"{Instances}/{Guid.CreateVersion7()}"), () => client.GetAsync($"{Instances}/{c.Repair.Id}"), $"{who} reads the clock");
        }

        var elena = await ElenaAsync(fx, c.L);
        await DetailAsync(elena.Client, c.Record); // NC1
        var clocksOnly = await WithVerbsAsync(fx, c.L.W, "Cleo", [c.L.W.Plant1], "clocks.view");
        await InstanceAsync(clocksOnly.Client, c.Repair.Id); // NC2
        Assert.NotEqual(HttpStatusCode.OK, (await clocksOnly.Client.GetAsync(ExPath(c.Record))).StatusCode);
    }

    [Fact] // REF-39-AC6: RK-1A moved to an Eastern site after the start: the clock still shows zone Central and start 1 Mar; Nadia (Bravo) gets 404 on the clock route
    public async Task REF39_AC6_GivenMovedAppliance_WhenRead_ThenStoredZoneAnd404()
    {
        var c = await ChainWorldAsync(fx, "39a6", alsoPlant2: true);
        // set-up (never asserted): Plant 2 is an Eastern site and the appliance moves there
        // QA H18 (disclosed set-up fix): app.site bumps row_version (tg_bump_row_version, 40001 otherwise); the update carries the row's current version + 1
        await fx.SuperExecAsync("UPDATE app.site SET time_zone = 'America/New_York', row_version = row_version + 1 WHERE id = @s", ("s", c.L.W.Plant2));
        var room = await RoomAsync(fx, c.L.W, c.L.W.Plant2, "Eastern cooler");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET location_id = @l WHERE id = @a", ("l", room), ("a", c.L.A));
        var k = ClockOf(await DetailAsync(c.L.Dana, c.Record), Repair)!;
        Assert.Equal([Chicago, Ds(Date(3, 1))], [R9Calc.S(k, "siteTzId"), R9Calc.S(k, "startLocalDate")]);
        var bravo = await BravoWorldAsync(fx, "39a6");
        await SameNotFoundAsync(() => bravo.Dana.GetAsync($"{Instances}/{Guid.CreateVersion7()}"), () => bravo.Dana.GetAsync($"{Instances}/{c.Repair.Id}"), "Nadia reads the clock");
    }
}
