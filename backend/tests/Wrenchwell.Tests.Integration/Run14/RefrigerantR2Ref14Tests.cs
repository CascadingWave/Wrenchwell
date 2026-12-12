using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2, REF-14 (red first, PARTIAL): append-only reversal and correction (POST /refrigerant/transactions/{id}/reverse and /correct):
/// a reversal row naming reverses_id, a correction = reversal plus a new row naming corrects_id in ONE transaction, the original run
/// superseded with voided true, later runs restated by the recompute job in occurred-at order, once only, own row by refrigerant.create and
/// another's by refrigerant.edit, replay x5, races, DB immutability, isolation and the complete audit trail. Rolling method, commercial
/// refrigeration, limit 20, charge 100.000 lb.
/// </summary>
public sealed class RefrigerantR2Ref14Tests(TestDatabase fx)
{
    private Task<LW> RollingAsync(string key) => LeakWorldAsync(fx, key, method: "rolling_average", category: Commercial);

    [Fact] // REF-14-AC1: 8 lb typed for 18 lb: three rows (original, reversal with the same quantity, new 18 lb naming corrects_id); the 13.00 run superseded with voided true, the new run 23.00 exceeds with calc.limit_exceeded once; corrected written once
    public async Task REF14_AC1_GivenTypo_WhenCorrected_ThenThreeRowsAndRestatedRun()
    {
        var l = await RollingAsync("14a1");
        await AddOkAsync(l, D(10), "5.0000");
        var tx = TxId(await AddOkAsync(l, D(68), "8.0000"));
        var old = await OneCurrentAsync(fx, l.Org, l.A, tx, Rolling);
        Assert.Equal(["does_not_exceed", "13.00", "0"], [old[2], old[4], old[5]]);
        Now = T(D(69), 9);
        Is(await CorrectAsync(l.Dana, tx, "Typed 8, tank gauge showed 18", NewEntry(l.A, l.Type, "18.0000", T(D(68)))), HttpStatusCode.Created, "the correction");
        var rev = await ReversalOfAsync(fx, l.Org, tx);
        var fresh = await CorrectionOfAsync(fx, l.Org, tx);
        Assert.NotEqual(Guid.Empty, rev);
        Assert.NotEqual(Guid.Empty, fresh);
        Assert.Equal("8.0000", await TxColumnAsync(fx, l.Org, rev, "quantity_lb"));
        Assert.Equal("Typed 8, tank gauge showed 18", await TxColumnAsync(fx, l.Org, rev, "reason_text"));
        Assert.Equal("18.0000", await TxColumnAsync(fx, l.Org, fresh, "quantity_lb"));
        var voided = await OneCurrentAsync(fx, l.Org, l.A, tx, Rolling);
        Assert.Equal(["not_required", "voided_by_reversal", "true"], [voided[2], voided[3], voided[7]]);
        var run = await OneCurrentAsync(fx, l.Org, l.A, fresh, Rolling);
        Assert.Equal(["exceeds", "23.00", "1"], [run[2], run[4], run[5]]);
        Assert.Equal(1L, await EmittedAsync(fx, l.Org, Guid.Parse(run[8])));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Corrected, tx));
    }

    [Fact] // REF-14-AC2: reversing again is 409 already_reversed, reversing the reversal 409 reversal_of_reversal, a 4-character reason 422 on reason; no rows added; a direct reversal insert with another quantity is refused by the trigger
    public async Task REF14_AC2_GivenReversedRow_WhenReversedAgain_ThenRefused()
    {
        var l = await RollingAsync("14a2");
        var tx = TxId(await AddOkAsync(l, D(10), "5.0000"));
        var other = TxId(await AddOkAsync(l, D(11), "2.0000"));
        Is(await ReverseAsync(l.Dana, tx), HttpStatusCode.Created, "the reversal");
        var rev = await ReversalOfAsync(fx, l.Org, tx);
        await R9Calc.RefusedAsync(await ReverseAsync(l.Dana, tx), 409, AlreadyReversed, null, "reverse again");
        await R9Calc.RefusedAsync(await ReverseAsync(l.Dana, rev), 409, ReversalOfReversal, null, "reverse the reversal");
        var errors = await F13Errors(await ReverseAsync(l.Dana, other, "Oops"), "a 4-character reason");
        Assert.True(errors.ContainsKey("reason"), "the 422 names reason: " + string.Join(", ", errors.Keys));
        Assert.Equal(3L, await TxCountAsync(fx, l.Org, l.A));
        var copy = await R9Calc.RowCopyAsync(fx, l.Org, "refrigerant_transaction", o =>
        {
            o["reverses_id"] = other.ToString(); o["quantity_lb"] = 9.0m; o["reason_code"] = null; o["reason_text"] = "Reversal with another quantity"; o["operation_key"] = null;
        }, "id = @t", ("t", other));
        var insert = await R9Calc.InsertCopySqlAsync(fx, "refrigerant_transaction");
        Assert.NotNull(await fx.AsAppAsync(l.Org, c => R9Calc.TryAsync(c, insert, ("j", copy))));
    }

    private static Task<Dictionary<string, string[]>> F13Errors(HttpResponseMessage res, string what) => Run13.F13.ErrorsAsync(res, what);

    [Fact] // REF-14-AC3: a correction citing a retired cylinder (409) and one with corrected refused in the audit both leave no reversal, no new row, no superseded run and no audit row; the original row and run unchanged
    public async Task REF14_AC3_GivenInvalidNewEntryOrFailingAudit_WhenCorrected_ThenAtomic()
    {
        var l = await RollingAsync("14a3");
        var tx = TxId(await AddOkAsync(l, D(10), "8.0000"));
        var run = (await OneCurrentAsync(fx, l.Org, l.A, tx, Rolling))[8];
        var cyl = await CylinderOkAsync(l.Dana, l.W.Plant1, "CYL-" + Hex(4).ToUpperInvariant(), l.Type);
        await RetireOkAsync(l.Dana, cyl);
        Now = T(D(11), 9);
        await R9Calc.RefusedAsync(await CorrectAsync(l.Dana, tx, "Typed 8, tank gauge showed 18", NewEntry(l.A, l.Type, "18.0000", T(D(10)), cylinder: cyl)), 409, CylinderRetired, null, "retired cylinder");
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.Org, Corrected, () => CorrectAsync(l.Dana, tx, "Typed 8, tank gauge showed 18", NewEntry(l.A, l.Type, "18.0000", T(D(10)))));
        Assert.False(res.IsSuccessStatusCode, $"the correction fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(1L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(run, (await OneCurrentAsync(fx, l.Org, l.A, tx, Rolling))[8]);
        Assert.Equal(0L, await AuditNamingAsync(fx, l.Org, Reversed, tx));
        Assert.Equal(0L, await AuditNamingAsync(fx, l.Org, Corrected, tx));
    }

    [Fact] // REF-14-AC4: 5, 4 and 3 lb (5.00, 9.00, 12.00); correcting the first to 10 lb restates the later runs to 14.00 and 17.00 after the recompute job; each old run stays readable with its successor; no later row edited
    public async Task REF14_AC4_GivenBackDatedCorrection_WhenRecomputed_ThenLaterRunsRestated()
    {
        var l = await RollingAsync("14a4");
        var t1 = TxId(await AddOkAsync(l, D(10), "5.0000"));
        var t2 = TxId(await AddOkAsync(l, D(41), "4.0000"));
        var t3 = TxId(await AddOkAsync(l, D(69), "3.0000"));
        var before = new[] { (await OneCurrentAsync(fx, l.Org, l.A, t2, Rolling))[8], (await OneCurrentAsync(fx, l.Org, l.A, t3, Rolling))[8] };
        Assert.Equal("12.00", (await OneCurrentAsync(fx, l.Org, l.A, t3, Rolling))[4]);
        Now = T(D(70), 9);
        Is(await CorrectAsync(l.Dana, t1, "Gauge read 10 on the first visit", NewEntry(l.A, l.Type, "10.0000", T(D(10)))), HttpStatusCode.Created, "correct the first row");
        await RecomputeAsync(l.Org);
        Assert.Equal("14.00", (await OneCurrentAsync(fx, l.Org, l.A, t2, Rolling))[4]);
        Assert.Equal("17.00", (await OneCurrentAsync(fx, l.Org, l.A, t3, Rolling))[4]);
        var runs = (await RunsAsync(fx, l.Org, l.A)).Select(Cells).ToList();
        foreach (var id in before) Assert.Contains(runs, r => r[8] == id && r[6] == "false");
        Assert.Equal("4.0000", await TxColumnAsync(fx, l.Org, t2, "quantity_lb"));
    }

    [Fact] // REF-14-AC5: K4 five times gives one reversal row, one superseded run and one reversed row (200 on repeats); two reversals at once: one 201, one 409 already_reversed; two corrections at once: one winner, one 409
    public async Task REF14_AC5_GivenReplayAndRaces_WhenReversedOrCorrected_ThenOnce()
    {
        var l = await RollingAsync("14a5");
        var tx = TxId(await AddOkAsync(l, D(10), "5.0000"));
        var op = Guid.NewGuid().ToString();
        Is(await ReverseAsync(l.Dana, tx, op: op), HttpStatusCode.Created, "K4");
        for (var i = 0; i < 4; i++) Is(await ReverseAsync(l.Dana, tx, op: op), HttpStatusCode.OK, "a K4 replay");
        Assert.Equal(2L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Reversed, tx));
        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_run WHERE series_key = @k AND supersedes_run_id IS NOT NULL", ("k", "appliance:" + l.A)));

        var leo = await LeoAsync(fx, l.W);
        var t2 = TxId(await AddOkAsync(l, D(11), "2.0000"));
        var race = await Task.WhenAll(ReverseAsync(l.Dana, t2), ReverseAsync(leo.Client, t2));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], race.Select(r => r.StatusCode).OrderBy(s => (int)s).ToArray());
        Assert.Contains(AlreadyReversed, await BodyAsync(race.First(r => r.StatusCode == HttpStatusCode.Conflict)), StringComparison.Ordinal);

        var t3 = TxId(await AddOkAsync(l, D(12), "3.0000"));
        Now = T(D(12), 11);
        var corr = await Task.WhenAll(CorrectAsync(l.Dana, t3, "Gauge read 4 at the unit", NewEntry(l.A, l.Type, "4.0000", T(D(12)))),
            CorrectAsync(leo.Client, t3, "Gauge read 5 at the unit", NewEntry(l.A, l.Type, "5.0000", T(D(12)))));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], corr.Select(r => r.StatusCode).OrderBy(s => (int)s).ToArray());
        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.refrigerant_transaction WHERE corrects_id = @t", ("t", t3)));
    }

    [Fact] // REF-14-AC6: Omar (create only) reversing Dana's row is 403, Leo (edit) succeeds; Bravo's reverse and correct are the unknown-id 404; an AI actor is refused with an audited refusal; UPDATE and DELETE as ww_app refused
    public async Task REF14_AC6_GivenOtherPeopleAndActors_WhenReversing_ThenPermissionsAndImmutability()
    {
        var l = await RollingAsync("14a6");
        var tx = TxId(await AddOkAsync(l, D(10), "5.0000"));
        var omar = await WithVerbsAsync(fx, l.W, "Omar", [l.W.Plant1], "refrigerant.view", "refrigerant.create", "calculations.create");
        Assert.Equal(HttpStatusCode.Forbidden, (await ReverseAsync(omar.Client, tx)).StatusCode);
        var bravo = await BravoAsync(fx, "14a6");
        await SameNotFoundAsync(() => ReverseAsync(bravo.AdminA, Guid.CreateVersion7()), () => ReverseAsync(bravo.AdminA, tx), "Bravo reverses");
        await SameNotFoundAsync(() => CorrectAsync(bravo.AdminA, Guid.CreateVersion7(), "Bravo tries a correction", NewEntry(l.A, l.Type, "1.0000", T(D(10)))),
            () => CorrectAsync(bravo.AdminA, tx, "Bravo tries a correction", NewEntry(l.A, l.Type, "1.0000", T(D(10)))), "Bravo corrects");
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        var ai = await R12Rec.InvokeAsync(l.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "RefrigerantReversalService", "ReverseAsync", new Dictionary<string, object?> { ["reason"] = "AI says reverse it" }, ids: [tx]);
        Assert.True(Is403(ai), "an AI actor is refused: " + R12Rec.Show(ai));
        Assert.Contains(await R12Rec.AuditSinceAsync(fx, l.Org, seq), r => r.StartsWith(RegulatedRefused + "|", StringComparison.Ordinal));
        Assert.Equal(1L, await TxCountAsync(fx, l.Org, l.A));
        var leo = await LeoAsync(fx, l.W);
        Is(await ReverseAsync(leo.Client, tx), HttpStatusCode.Created, "Leo (edit) reverses Dana's row");
        foreach (var sql in new[] { "UPDATE app.refrigerant_transaction SET reason_text = 'changed text' WHERE id = @t", "DELETE FROM app.refrigerant_transaction WHERE id = @t" })
            Assert.NotNull(await fx.AsAppAsync(l.Org, c => R9Calc.TryAsync(c, sql, ("t", tx))));
    }

    [Fact] // REF-14-AC6 NC1/NC2: Dana reverses her own row (201, refrigerant.create); Leo reads the lineage (200)
    public async Task NC2_REF14_AC6_GivenOwnRow_WhenReversedAndRead_ThenServed()
    {
        var l = await RollingAsync("14a6n");
        var tomas = await TomasAsync(fx, l.W);
        var own = TxId(await AddOkAsync(l, D(10), "5.0000", c: tomas.Client));
        Is(await ReverseAsync(tomas.Client, own), HttpStatusCode.Created, "NC1 (the technician reverses his own row)");
        var leo = await LeoAsync(fx, l.W);
        var view = await R9Calc.OkAsync(await TxGetAsync(leo.Client, own), "NC2");
        Assert.Contains((await ReversalOfAsync(fx, l.Org, own)).ToString(), view.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // REF-14-AC7: the correction's audit: one posted per posted row, one reversed, one corrected (original, reversal, new ids, reason), calculations.run.superseded for the old run and run.completed for the new, all one request id
    public async Task REF14_AC7_GivenCorrection_WhenAuditRead_ThenCompleteTrailOneRequest()
    {
        var l = await RollingAsync("14a7");
        var tx = TxId(await AddOkAsync(l, D(68), "8.0000"));
        var oldRun = Guid.Parse((await OneCurrentAsync(fx, l.Org, l.A, tx, Rolling))[8]);
        Now = T(D(69), 9);
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        Is(await CorrectAsync(l.Dana, tx, "Typed 8, tank gauge showed 18", NewEntry(l.A, l.Type, "18.0000", T(D(68)))), HttpStatusCode.Created, "the correction");
        var rev = await ReversalOfAsync(fx, l.Org, tx);
        var fresh = await CorrectionOfAsync(fx, l.Org, tx);
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Posted, fresh));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Reversed, tx));
        var corrected = await AuditTextAsync(fx, l.Org, Corrected, tx);
        foreach (var id in new[] { tx, rev, fresh }) Assert.Contains(id.ToString(), corrected, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Typed 8, tank gauge showed 18", corrected, StringComparison.Ordinal);
        Assert.True(await AuditNamingAsync(fx, l.Org, RunSuperseded, oldRun) >= 1, "calculations.run.superseded names the old run");
        var newRun = Guid.Parse((await OneCurrentAsync(fx, l.Org, l.A, fresh, Rolling))[8]);
        Assert.True(await AuditNamingAsync(fx, l.Org, RunCompleted, newRun) >= 1, "calculations.run.completed names the new run");
        var requests = await fx.AsAppAsync(l.Org, c => Sql.RowsAsync(c, "SELECT DISTINCT request_id::text FROM audit.audit_event WHERE seq > @s AND action = ANY(@a)",
            ("s", seq), ("a", new[] { Posted, Reversed, Corrected, RunSuperseded, RunCompleted })));
        Assert.Single(requests);
    }
}
