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
/// Run 14 R4, REF-43 (red first, PARTIAL; H6; spec 2.2, 4.4): the initial verification test entry (held or failed, method from the content
/// list, date not in the future, late reason past the late margin) and the addition warning observer (an addition posted while an open
/// chain has no held initial test: one addition_warning entry per chain and transaction, never blocking, tile refrigerant.added_before_test);
/// a failed test never restarts the window; replay; person-only and isolation.
/// </summary>
public sealed class RefrigerantR4Ref43Tests(TestDatabase fx)
{
    [Fact] // REF-43-AC1: an initial_test for leak 1, method from the list, occurred 12 Mar 09:40 site time, held: date 12 Mar stored, method, result, performer Marcus, stamp fields present (empty until R6), records.packentry.added, the leak shows the test
    public async Task REF43_AC1_GivenInitialTest_WhenAdded_ThenFieldsStored()
    {
        var c = await ChainWorldAsync(fx, "43a1");
        var marcus = await MarcusAsync(fx, c.L);
        var leak = await LeakOkAsync(marcus.Client, c.Record, Date(3, 2));
        Now = T(Date(3, 12), 10);
        var test = await TestOkAsync(marcus.Client, c.Record, "initial_test", "held", Date(3, 12), leak);
        var row = (await EntryRowsAsync(fx, c.L.Org, c.Record, "initial_test")).Single().Split('|');
        Assert.Equal("held", row[2]);
        Assert.Contains($"\"performed_on\": \"{Ds(Date(3, 12))}\"", row[3].Replace("\":\"", "\": \"", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("electronic_detector", row[3], StringComparison.Ordinal);
        Assert.Contains(marcus.Id.ToString(), row[3], StringComparison.Ordinal);
        Assert.Contains("performer_cert", row[3], StringComparison.Ordinal);
        Assert.True(await R12Rec.SeqAsync(fx, c.L.Org) > 0 && await AuditAsync(fx, c.L.Org, R12Rec.EntryAdded) >= 2, "records.packentry.added for the leak and the test");
        Assert.Contains(test.ToString(), Arr(await DetailAsync(marcus.Client, c.Record), "leaks").Single().ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // REF-43-AC2: an open chain with no held initial test and an addition of 6 lb on 10 Mar: saved (no block), one addition_warning entry for the transaction ("added before initial verification test"), addition_flagged written, the tile counts the appliance
    public async Task REF43_AC2_GivenOpenChain_WhenAdditionBeforeTest_ThenWarningEntry()
    {
        var c = await ChainWorldAsync(fx, "43a2");
        var marcus = await MarcusAsync(fx, c.L);
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(marcus.Client, AddBody(c.L.A, c.L.Type, "6.0000", T(Date(3, 10)))), "6 lb on 10 Mar"));
        var warnings = await EntryRowsAsync(fx, c.L.Org, c.Record, "addition_warning");
        Assert.Single(warnings);
        Assert.Contains(tx.ToString(), warnings[0], StringComparison.Ordinal);
        Assert.Contains("added_before_initial_test", warnings[0], StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, AdditionFlagged));
        Assert.Contains("added before initial verification test", Arr(await DetailAsync(c.L.Dana, c.Record), "warnings").Single().ToJsonString(), StringComparison.Ordinal);
        var coordinator = await TemplatePersonAsync(fx, c.L.W, "ElenaT", "refrigerant_coordinator", "refrigerant.view", "assets.view", "reports.view", "clocks.view");
        R6Dash.Figure(await R6Dash.HomeAsync(coordinator.Client, "Elena"), AddedBeforeTestTile, 1m);
    }

    [Fact] // REF-43-AC3: RK-1A with a held initial test on 12 Mar and RK-5 with no open chain: additions on 14 Mar make no warning entry
    public async Task REF43_AC3_GivenHeldTestOrNoChain_WhenAddition_ThenNoWarning()
    {
        var c = await ChainWorldAsync(fx, "43a3");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        Now = T(Date(3, 12), 10);
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "held", Date(3, 12), leak);
        var rk5 = await OtherApplianceAsync(fx, c.L, "RK-5 circuit 1");
        await SmallAddAsync(c.L, T(Date(3, 14)));
        await SmallAddAsync(c.L, T(Date(3, 14), 11), rk5);
        Assert.Empty(await EntryRowsAsync(fx, c.L.Org, c.Record, "addition_warning"));
        Assert.Equal(0L, await AuditAsync(fx, c.L.Org, AdditionFlagged));
    }

    [Fact] // REF-43-AC4: the repair clock due 31 Mar and a failed initial test on 13 Mar (day 12), then a held one on 21 Mar (day 20): the repair due is still 31 Mar, the R3 follow-up clock starts 21 Mar and is due 31 Mar; the failed test stays listed
    public async Task REF43_AC4_GivenFailedThenHeld_WhenStarterRuns_ThenWindowNotRestarted()
    {
        var c = await ChainWorldAsync(fx, "43a4");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        Now = T(Date(3, 13), 10);
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "failed", Date(3, 13), leak);
        Now = T(Date(3, 21), 10);
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "held", Date(3, 21), leak);
        await Starter4Async(c.L.Org, T(Date(3, 21), 11));
        Assert.Equal(Ds(Date(3, 31)), (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);
        var f = await ChainClockAsync(fx, c.L.Org, c.Record, Followup);
        Assert.Equal([Ds(Date(3, 21)), Ds(Date(3, 31))], [f.Start, f.Due]);
        Assert.Equal(2, (await EntryRowsAsync(fx, c.L.Org, c.Record, "initial_test")).Count);
    }

    [Fact] // REF-43-AC5: a method not in the list, a test dated tomorrow and one dated 40 days ago without a late reason: each 422 naming the field, nothing saved; with a 3 to 500 character late reason the old one saves and is shown "late entry"
    public async Task REF43_AC5_GivenBadMethodFutureOld_WhenSaved_Then422OrLate()
    {
        var c = await ChainWorldAsync(fx, "43a5");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        Now = T(Date(4, 20), 10);
        await IsCodeAsync(await TestAsync(c.L.Dana, c.Record, "initial_test", "held", Date(4, 20), leak, method: "sniffing_by_nose"), 422, "test_method", "a method not in the list");
        await IsCodeAsync(await TestAsync(c.L.Dana, c.Record, "initial_test", "held", Date(4, 21), leak), 422, "occurred", "a test dated tomorrow");
        await IsCodeAsync(await TestAsync(c.L.Dana, c.Record, "initial_test", "held", Date(3, 11), leak), 422, "late_reason", "40 days ago without a late reason");
        Assert.Empty(await EntryRowsAsync(fx, c.L.Org, c.Record, "initial_test"));
        await R12Rec.CreatedAsync(await TestAsync(c.L.Dana, c.Record, "initial_test", "held", Date(3, 11), leak, lateReason: "Paper test sheet found in the van"), "with a late reason");
        Assert.Contains("late entry", Arr(await DetailAsync(c.L.Dana, c.Record), "tests").Single().ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // REF-43-AC6: the posting of AC2 sent five times with one operation id and again through the offline queue (same operation): one transaction and one warning entry
    public async Task REF43_AC6_GivenReplays_WhenAdditionBeforeTest_ThenOneWarning()
    {
        var c = await ChainWorldAsync(fx, "43a6");
        var op = Guid.NewGuid().ToString();
        var body = AddBody(c.L.A, c.L.Type, "6.0000", T(Date(3, 10)));
        await R12Rec.CreatedAsync(await PostAtAsync(c.L.Dana, body, op), "first");
        for (var i = 0; i < 5; i++) Is(await PostAsync(c.L.Dana, body, op), HttpStatusCode.OK, "replay");
        Assert.Equal(2L, await TxCountAsync(fx, c.L.Org, c.L.A)); // the exceeding addition and the 6 lb one
        Assert.Single(await EntryRowsAsync(fx, c.L.Org, c.Record, "addition_warning"));
    }

    [Fact] // REF-43-AC7: a user without refrigerant.create 403; an API key refused; Ravi and Nadia the same 404 body adding a test or acknowledging a warning; NC1 Marcus adds a test 200; NC2 Marcus acknowledges a warning with a reason 200
    public async Task REF43_AC7_GivenNoVerbKeyOtherSiteOrg_WhenTestOrAck_ThenRefused()
    {
        var c = await ChainWorldAsync(fx, "43a7", alsoPlant2: true);
        await R12Rec.CreatedAsync(await PostAtAsync(c.L.Dana, AddBody(c.L.A, c.L.Type, "6.0000", T(Date(3, 10)))), "6 lb");
        var warning = Guid.Parse((await EntryRowsAsync(fx, c.L.Org, c.Record, "addition_warning")).Single().Split('|')[0]);
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        Now = T(Date(3, 12), 10);
        var viewer = await WithVerbsAsync(fx, c.L.W, "Vic", [c.L.W.Plant1], "refrigerant.view", "pack_records.view", "pack_records.edit");
        Is(await TestAsync(viewer.Client, c.Record, "initial_test", "held", Date(3, 12), leak), HttpStatusCode.Forbidden, "no refrigerant.create");
        await KeyRefusedAsync(fx, c.L, R12Rec.EntriesPath(c.Record), R12Rec.EntryBody("initial_test", new() { ["status"] = "held" }, T(Date(3, 12), 9)), "an API key adds a test");
        var ravi = await RaviAsync(fx, c.L);
        var bravo = await BravoWorldAsync(fx, "43a7");
        foreach (var (who, client) in new[] { ("Ravi", ravi.Client), ("Nadia", bravo.Dana) })
        {
            await SameNotFoundAsync(() => TestAsync(client, Guid.CreateVersion7(), "initial_test", "held", Date(3, 12), leak), () => TestAsync(client, c.Record, "initial_test", "held", Date(3, 12), leak),
                $"{who} adds a test");
            await SameNotFoundAsync(() => R12Rec.EntryStatusAsync(client, Guid.CreateVersion7(), warning, new { status = "acknowledged", reason = "Seen by the lead" }),
                () => R12Rec.EntryStatusAsync(client, c.Record, warning, new { status = "acknowledged", reason = "Seen by the lead" }), $"{who} acknowledges");
        }

        var marcus = await MarcusAsync(fx, c.L);
        await TestOkAsync(marcus.Client, c.Record, "initial_test", "held", Date(3, 12), leak); // NC1
        await R9Calc.OkAsync(await LeakStatusAsync(marcus.Client, fx, c.L.Org, c.Record, warning, "acknowledged", "Seen by the lead; test booked for Friday"), "NC2: Marcus acknowledges");
    }
}
