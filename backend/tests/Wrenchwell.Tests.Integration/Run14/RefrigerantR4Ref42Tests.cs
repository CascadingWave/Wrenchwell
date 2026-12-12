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
/// Run 14 R4, REF-42 (red first, REUSE; spec 2.2, 3.4): leaks are entries of kind leak on the exceedance record through the existing entry
/// routes (layout data only): required fields by status, post_lock on a locked record, row-version concurrency, components and failure codes
/// never touch a clock, person-only, isolation and replay.
/// </summary>
public sealed class RefrigerantR4Ref42Tests(TestDatabase fx)
{
    [Fact] // REF-42-AC1: two leaks, one repaired on 5 Mar and tested held, one not repaired with a reason: the detail lists both with the test and the reason, each status change has its history row and status_reason, entry and status events written
    public async Task REF42_AC1_GivenTwoLeaks_WhenRepairedAndNotRepaired_ThenListedWithHistory()
    {
        var c = await ChainWorldAsync(fx, "42a1");
        var marcus = await MarcusAsync(fx, c.L);
        Now = T(Date(3, 2), 11);
        var leak1 = await LeakOkAsync(marcus.Client, c.Record, Date(3, 2), LeakFields("Condenser coil, row 3 return bend", "condenser", Date(3, 2)));
        var leak2 = await LeakOkAsync(marcus.Client, c.Record, Date(3, 2), LeakFields("Liquid line, north wall sleeve", null, Date(3, 2)));
        Now = T(Date(3, 5), 11);
        await RepairedOkAsync(marcus.Client, fx, c.L.Org, c.Record, leak1, Date(3, 5));
        await TestOkAsync(marcus.Client, c.Record, "initial_test", "held", Date(3, 5), leak1);
        await R9Calc.OkAsync(await LeakStatusAsync(marcus.Client, fx, c.L.Org, c.Record, leak2, "not_repaired", "Needs shutdown of the freezer; scheduled for the outage",
            new() { ["not_repaired_reason"] = "Needs shutdown of the freezer; scheduled for the outage" }), "leak 2 not repaired");
        var detail = await DetailAsync(marcus.Client, c.Record);
        var leaks = Arr(detail, "leaks");
        Assert.Equal(2, leaks.Length);
        Assert.Contains(leaks, l => R9Calc.G(l, "id") == leak1 && R9Calc.S(l, "status") == "repaired" && l.ToJsonString().Contains("held", StringComparison.Ordinal));
        Assert.Contains(leaks, l => R9Calc.G(l, "id") == leak2 && l.ToJsonString().Contains("scheduled for the outage", StringComparison.Ordinal));
        Assert.Equal(1L, await StatusHistoryAsync(fx, c.L.Org, leak1));
        Assert.Equal(1L, await StatusHistoryAsync(fx, c.L.Org, leak2));
        Assert.True(await AuditAsync(fx, c.L.Org, R12Rec.EntryAdded) >= 3, "records.packentry.added for both leaks and the test");
        Assert.All((await EntryRowsAsync(fx, c.L.Org, c.Record, "leak")).Select(r => r.Split('|')), p => Assert.NotEqual(string.Empty, p[5]));
    }

    [Fact] // REF-42-AC2: repaired without repaired_on, not_repaired without a reason and a leak without a location: each 422 naming the field; no entry or status changes
    public async Task REF42_AC2_GivenMissingFields_WhenSaved_Then422Named()
    {
        var c = await ChainWorldAsync(fx, "42a2");
        var marcus = await MarcusAsync(fx, c.L);
        var leak = await LeakOkAsync(marcus.Client, c.Record, Date(3, 2));
        var a = await LeakStatusAsync(marcus.Client, fx, c.L.Org, c.Record, leak, "repaired", "Brazed the bend", new() { ["repaired_on"] = null });
        await IsCodeAsync(a, 422, "repaired_on", "repaired without repaired_on");
        var b = await LeakStatusAsync(marcus.Client, fx, c.L.Org, c.Record, leak, "not_repaired", "Waiting", new() { ["not_repaired_reason"] = null });
        await IsCodeAsync(b, 422, "not_repaired_reason", "not repaired without a reason");
        await IsCodeAsync(await LeakAsync(marcus.Client, c.Record, LeakFields(location: null), Date(3, 2)), 422, "location", "a leak without a location");
        var rows = await EntryRowsAsync(fx, c.L.Org, c.Record, "leak");
        Assert.Single(rows);
        Assert.Equal("identified", rows[0].Split('|')[2]);
    }

    [Fact] // REF-42-AC3: the record locked by a signature (set-up): a leak is added and a leak status changes (post_lock); a header field change is 409 record_locked
    public async Task REF42_AC3_GivenLockedRecord_WhenLeakEntries_ThenPostLockAndHeaderRefused()
    {
        var c = await ChainWorldAsync(fx, "42a3");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        // set-up (never asserted): the record locked as an R5 signed plan would lock it. QA H18 (disclosed set-up fix): the lock names its signature
        // (M114 ck_pack_record_lock: locked_at and locked_by_signature_id together); replica-mode set-up with a placeholder signature id, the
        // Run 12 RF_DTests.MainInspectionAsync precedent (the exceedance layout has no sign step in R4: the signature path is R5)
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET status = 'locked', locked_at = now(), locked_by_signature_id = @sig WHERE id = @r",
            ("sig", Guid.CreateVersion7()), ("r", c.Record));
        await LeakOkAsync(c.L.Dana, c.Record, Date(3, 3), LeakFields("Suction line at the evaporator", "evaporator", Date(3, 3)));
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(3, 4));
        var rec = await R2Pack.GetAsync(c.L.Dana, c.Record);
        await IsCodeAsync(await R2Pack.PatchAsync(c.L.Dana, c.Record, new() { ["leak_first_suspected"] = Ds(Date(2, 27)) }, R2Pack.RowVersion(rec)), 409, R12Rec.RecordLocked, "a header change");
    }

    [Fact] // REF-42-AC4: two technicians change the same leak status with the same row version at once: one wins, the other 409; the history shows one transition
    public async Task REF42_AC4_GivenSameRowVersion_WhenBothChange_ThenOneWins()
    {
        var c = await ChainWorldAsync(fx, "42a4");
        var m = await MarcusAsync(fx, c.L);
        var t = await MarcusAsync(fx, c.L, "Tess");
        var leak = await LeakOkAsync(m.Client, c.Record, Date(3, 2));
        var both = await Task.WhenAll(
            LeakStatusAsync(m.Client, fx, c.L.Org, c.Record, leak, "repaired", "Brazed the bend", new() { ["repaired_on"] = Ds(Date(3, 3)) }, 1),
            LeakStatusAsync(t.Client, fx, c.L.Org, c.Record, leak, "not_repaired", "Needs the outage", new() { ["not_repaired_reason"] = "Needs the outage" }, 1));
        Assert.Single(both, r => r.IsSuccessStatusCode);
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1L, await StatusHistoryAsync(fx, c.L.Org, leak));
    }

    [Fact] // REF-42-AC5: a leak with component valve and a failure code, saved and changed: no clock, due date or outcome changes; the fields are kept as entered
    public async Task REF42_AC5_GivenComponentAndFailureCode_WhenSavedAndChanged_ThenNoClockChange()
    {
        var c = await ChainWorldAsync(fx, "42a5");
        var before = await ChainAsync(fx, c.L.Org, c.Record);
        var outcome = R9Calc.S((await DetailAsync(c.L.Dana, c.Record))["outcome"], "state");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2), LeakFields("Service valve packing", "valve", Date(3, 2), failureCode: "packing_worn"));
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(3, 4));
        Assert.Equal(before.Select(k => k.Due + k.Status), (await ChainAsync(fx, c.L.Org, c.Record)).Select(k => k.Due + k.Status));
        Assert.Equal(outcome, R9Calc.S((await DetailAsync(c.L.Dana, c.Record))["outcome"], "state"));
        var f = (await EntryRowsAsync(fx, c.L.Org, c.Record, "leak")).Single().Split('|')[3];
        Assert.Contains("packing_worn", f, StringComparison.Ordinal);
        Assert.Contains("valve", f, StringComparison.Ordinal);
    }

    [Fact] // REF-42-AC6: a user without refrigerant.create 403; an import batch and an API key refused regulated_action_person_only; Ravi and Nadia the same 404 body; NC1 Marcus adds 200; NC2 Marcus reads the list 200
    public async Task REF42_AC6_GivenNoVerbNonPersonOtherSiteOrg_WhenAddingLeak_ThenRefused()
    {
        var c = await ChainWorldAsync(fx, "42a6", alsoPlant2: true);
        var viewer = await WithVerbsAsync(fx, c.L.W, "Vic", [c.L.W.Plant1], "refrigerant.view", "pack_records.view", "pack_records.edit");
        Is(await LeakAsync(viewer.Client, c.Record, LeakFields(identified: Date(3, 2)), Date(3, 2)), HttpStatusCode.Forbidden, "no refrigerant.create");
        await KeyRefusedAsync(fx, c.L, R12Rec.EntriesPath(c.Record), R12Rec.EntryBody("leak", LeakFields(identified: Date(3, 2)), T(Date(3, 2), 9)), "an API key adds a leak");
        var ex = await R12Rec.InvokeAsync(c.L.Org, Wrenchwell.SharedKernel.ActorKind.SystemJob, Guid.CreateVersion7(), "import_batch", "PackRecordEntryService", "AddAsync",
            R12Rec.EntryBody("leak", LeakFields(identified: Date(3, 2)), T(Date(3, 2), 9)), [c.Record]);
        Assert.True(R12Rec.IsPersonOnly(ex) || Is403(ex, PersonOnly), "an import row is refused (entries are human only): " + R12Rec.Show(ex));
        var ravi = await RaviAsync(fx, c.L);
        var bravo = await BravoWorldAsync(fx, "42a6");
        foreach (var (who, client) in new[] { ("Ravi", ravi.Client), ("Nadia", bravo.Dana) })
            await SameNotFoundAsync(() => LeakAsync(client, Guid.CreateVersion7(), LeakFields(identified: Date(3, 2)), Date(3, 2)), () => LeakAsync(client, c.Record, LeakFields(identified: Date(3, 2)), Date(3, 2)),
                $"{who} adds a leak");
        Assert.Empty(await EntryRowsAsync(fx, c.L.Org, c.Record, "leak"));
        var marcus = await MarcusAsync(fx, c.L);
        await LeakOkAsync(marcus.Client, c.Record, Date(3, 2)); // NC1
        Assert.Single(await R12Rec.EntriesAsync(marcus.Client, c.Record), e => R9Calc.S(e, "entryKind") == "leak" || R9Calc.S(e, "kind") == "leak"); // NC2
    }

    [Fact] // REF-42-AC7: the add-leak request sent twice with the same operation id: one entry (the second returns the stored one), seq numbers without a gap
    public async Task REF42_AC7_GivenSameOperation_WhenAddedTwice_ThenOneEntryNoGap()
    {
        var c = await ChainWorldAsync(fx, "42a7");
        var op = Guid.NewGuid().ToString();
        var first = await R12Rec.CreatedAsync(await LeakAsync(c.L.Dana, c.Record, LeakFields(identified: Date(3, 2)), Date(3, 2), op), "first");
        var again = await LeakAsync(c.L.Dana, c.Record, LeakFields(identified: Date(3, 2)), Date(3, 2), op);
        Is(again, HttpStatusCode.OK, "the replay");
        Assert.Equal(R9Calc.Id(first), R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        await LeakOkAsync(c.L.Dana, c.Record, Date(3, 3));
        var seqs = (await EntryRowsAsync(fx, c.L.Org, c.Record)).Select(r => int.Parse(r.Split('|')[4], System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(Enumerable.Range(seqs[0], seqs.Count), seqs);
        Assert.Equal(2, (await EntryRowsAsync(fx, c.L.Org, c.Record, "leak")).Count);
    }
}
