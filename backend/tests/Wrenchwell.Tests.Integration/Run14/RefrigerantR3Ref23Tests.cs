using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3, REF-23 (red first, PARTIAL): the five result states through the one result read (F1346, T2), strictly greater on the exact value
/// (the decision is the stored state and exceeds_flag, F1323), unknown for a blank charge with a data-quality item, the pending-content path
/// (no approved set: 201, unknown with R2's reason parameters_not_approved, F1324) and its catch-up through R2's refresh (F1325, T3), needs
/// review and not required as results, person-only, cross-organization and out-of-site 404, replay and concurrency, and the presumed-set
/// provisional_exceeds result of an undetermined appliance that is likely covered (RC6, F1326).
/// </summary>
public sealed class RefrigerantR3Ref23Tests(TestDatabase fx)
{
    private static async Task<(LW L, Guid A2)> ThousandAsync(TestDatabase fx, string key)
    {
        var l = await LeakWorldAsync(fx, "3" + key, charge: "1000.000");
        var a2 = await LeakApplianceAsync(fx, l.W, "CH-3 circuit 1", "1000.000");
        return (l, a2);
    }

    [Fact] // REF-23-AC1: limit 10, charge 1000, first use (a full year): 100 lb is 10.00 does not exceed (no event); 100.1 lb is 10.01 exceeds (limit_exceeded); 100.04 lb on another appliance shows 10.00 and exact 10.004, exceeds
    public async Task REF23_AC1_GivenThresholdCases_WhenPostedAndRead_ThenStrictlyGreaterOnExact()
    {
        var (l, a2) = await ThousandAsync(fx, "23a1");
        var a3 = await LeakApplianceAsync(fx, l.W, "CH-4 circuit 1", "1000.000");
        var t1 = TxId(await AddOkAsync(l, D(30), "100.0000"));
        var t2 = TxId(await AddOkAsync(l, D(31), "100.1000", appliance: a2));
        var t3 = TxId(await AddOkAsync(l, D(32), "100.0400", appliance: a3));

        var r1 = await CalcOkAsync(l.Dana, t1);
        Assert.Equal(["does_not_exceed", "10.00"], [R9Calc.S(r1, "state"), R9Calc.S(r1, "ratePercent")]);
        Assert.Equal(0L, await EmittedRowsAsync(fx, l.Org, RunOf(await OneCurrentAsync(fx, l.Org, l.A, t1, Annualized))));
        var r2 = await CalcOkAsync(l.Dana, t2);
        Assert.Equal(["exceeds", "10.01"], [R9Calc.S(r2, "state"), R9Calc.S(r2, "ratePercent")]);
        Assert.Equal(1L, await EmittedRowsAsync(fx, l.Org, RunOf(await OneCurrentAsync(fx, l.Org, a2, t2, Annualized))));
        var r3 = await CalcOkAsync(l.Dana, t3);
        Assert.Equal(["exceeds", "10.00"], [R9Calc.S(r3, "state"), R9Calc.S(r3, "ratePercent")]);
        Assert.StartsWith("10.004", R9Calc.S(r3, "ratePercentExact") ?? string.Empty, StringComparison.Ordinal);
        Assert.StartsWith("10", R9Calc.S(r3, "thresholdExact") ?? string.Empty, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(R9Calc.S(r3, "parameterSetCode")), "the read names the parameter set");
        Assert.Equal("84_106", R9Calc.S(r3, "ruleSet")?.Replace("rule_", string.Empty, StringComparison.Ordinal));
        R14.NoClaim(await BodyAsync(await CalcReadAsync(l.Dana, t3)), "the result read", advisory: false);
    }

    [Fact] // REF-23-AC2: a blank full charge: the post saves (201), the read says unknown with full_charge_missing, no rate keys and no zero, the appliance is in the incomplete list, no event
    public async Task REF23_AC2_GivenBlankCharge_WhenPosted_ThenUnknownNoZeroDataQuality()
    {
        var l = await LeakWorldAsync(fx, "323a2", charge: null);
        var answer = await AddOkAsync(l, D(30), "12.0000");
        var tx = TxId(answer);
        var read = await CalcOkAsync(l.Dana, tx);
        Assert.Equal(["unknown", "full_charge_missing"], [R9Calc.S(read, "state"), R9Calc.S(read, "stateReason")]);
        foreach (var k in new[] { "ratePercent", "ratePercentExact" }) Assert.True(read[k] is null, $"no {k} when the charge is blank: {read.ToJsonString()}");
        Assert.DoesNotMatch(new System.Text.RegularExpressions.Regex(@"""ratePercent""\s*:\s*""0(\.0+)?"""), read.ToJsonString());
        Assert.NotNull(RowOf(await AppliancesAsync(l.Dana, "?incomplete=true"), l.A));
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'calculations.event.emitted'"));
    }

    [Fact] // REF-23-AC3: no approved set: 201 with calculation unknown / parameters_not_approved and refrigerant.rate.not_run; after approval the catch-up (refresh, T3) twice with one operation id runs the pending rows in occurred-at order once and the replay answers the first body
    public async Task REF23_AC3_GivenPendingContent_WhenPostedThenCaughtUpTwice_ThenDeferredOnceRun()
    {
        var l = await LeakWorldAsync(fx, "323a3", approve: []);
        var late = AddBody(l.A, l.Type, "3.0000", T(D(20)), lateReason: "Found on the paper log");
        var first = await AddOkAsync(l, D(30), "6.0000");
        Now = T(D(31), 9);
        var second = await R12Rec.CreatedAsync(await PostAsync(l.Dana, late), "a late addition dated before the first");
        var calc = CalcOf(first);
        Assert.True(calc is not null, "spec 3.1 / T2: the post answer carries the derived state when no set is approved: " + first.ToJsonString());
        Assert.Equal(["unknown", ParametersNotApproved], [R9Calc.S(calc, "state"), R9Calc.S(calc, "stateReason")]);
        Assert.True(await AuditAsync(fx, l.Org, RateNotRun, TxId(first)) >= 1, "refrigerant.rate.not_run (the deferred audit, F1345)");
        Assert.Equal(["unknown", ParametersNotApproved], [R9Calc.S(await CalcOkAsync(l.Dana, TxId(first)), "state"), R9Calc.S(await CalcOkAsync(l.Dana, TxId(first)), "stateReason")]);

        await ApproveSetsAsync(l.W, SetCode("84_106", Comfort, "annualizing"));
        Now = T(D(32), 9);
        var op = Guid.NewGuid().ToString();
        var a = await RefreshAsync(l.Dana, l.A, op);
        Assert.True(a.IsSuccessStatusCode, $"the catch-up: {(int)a.StatusCode} {await BodyAsync(a)}");
        var b = await RefreshAsync(l.Dana, l.A, op);
        Assert.True(b.IsSuccessStatusCode, $"the catch-up replay: {(int)b.StatusCode}");
        Assert.Equal(await BodyAsync(a), await BodyAsync(b));
        Assert.Equal(2L, await RunCountAsync(fx, l.Org, l.A));
        var runs = (await RunsAsync(fx, l.Org, l.A)).Select(Cells).ToList();
        Assert.Equal([TxId(second).ToString(), TxId(first).ToString()], runs.Select(r => r[1]).ToList()); // occurred-at order
        Assert.Equal(2L, await AuditAsync(fx, l.Org, RateRefreshed));
    }

    [Fact] // REF-23-AC4: a second addition the same day is needs review with no number (201, a stored run); an exempt new installation is not required with its reason; neither is a 422
    public async Task REF23_AC4_GivenSameDayAndExempt_WhenPosted_ThenResultStatesNot422()
    {
        var l = await LeakWorldAsync(fx, "323a4");
        await AddOkAsync(l, D(40), "2.0000");
        var same = TxId(await AddOkAsync(l, D(40), "1.0000", hour: 15));
        var r = await CalcOkAsync(l.Dana, same);
        Assert.Equal("needs_review", R9Calc.S(r, "state"));
        Assert.True(r["ratePercent"] is null, "no number for needs review");
        Assert.False(string.IsNullOrEmpty(R9Calc.S(r, "runId")), "needs review is a stored run");
        var exempt = TxId(await AddOkAsync(l, D(41), "4.0000", reason: "new_installation"));
        var e = await CalcOkAsync(l.Dana, exempt);
        Assert.Equal(["not_required", "exempt_reason"], [R9Calc.S(e, "state"), R9Calc.S(e, "stateReason")]);
        Assert.Contains("new_installation", e.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // REF-23-AC5: a rule, an AI session, an import and an API key are refused with no run; a view-only user posting gets 403; Luis (refrigerant.create) gets 201 (NC1, NC2)
    public async Task REF23_AC5_GivenNonPersonsAndViewOnly_WhenPosting_ThenRefusedLuisCreated()
    {
        var l = await LeakWorldAsync(fx, "323a5");
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai"), (ActorKind.SystemJob, "import_batch") })
        {
            var ex = await R12Rec.InvokeAsync(l.Org, kind, Guid.CreateVersion7(), source, "RefrigerantTransactionService", "PostAsync", AddBody(l.A, l.Type, "2.0000", T(D(30))));
            Assert.True(Is403(ex), $"{kind}/{source}: refused: {R12Rec.Show(ex)}");
        }

        var key = await KeyClientAsync(fx, l.W, "refrigerant.view", "refrigerant.create");
        Now = T(D(30), 10, 5);
        Assert.Equal(403, (int)(await KeySendAsync(key, HttpMethod.Post, Transactions, AddBody(l.A, l.Type, "2.0000", T(D(30))))).StatusCode);
        Assert.Equal(0L, await RunCountAsync(fx, l.Org, l.A));
        var viewer = await WithVerbsAsync(fx, l.W, "Vic", [l.W.Plant1], "refrigerant.view", "assets.view");
        Is(await PostAtAsync(viewer.Client, AddBody(l.A, l.Type, "2.0000", T(D(31)))), HttpStatusCode.Forbidden, "view-only posts");
        var luis = await TomasAsync(fx, l.W, "Luis");
        Is(await PostAtAsync(luis.Client, AddBody(l.A, l.Type, "2.0000", T(D(32)))), HttpStatusCode.Created, "NC1/NC2: Luis posts");
    }

    [Fact] // REF-23-AC6: Bravo's administrator and an Alpha user scoped to the other site get the unknown-id 404 body on the result read; the Plant 1 administrator gets 200
    public async Task REF23_AC6_GivenBravoAndOutOfSite_WhenReadingResult_ThenSame404()
    {
        var l = await LeakWorldAsync(fx, "323a6");
        var tx = TxId(await AddOkAsync(l, D(30), "12.0000"));
        var bravo = await BravoAsync(fx, "323a6");
        await SameNotFoundAsync(() => CalcReadAsync(bravo.AdminA, Guid.CreateVersion7()), () => CalcReadAsync(bravo.AdminA, tx), "Bravo reads the result");
        await SameNotFoundAsync(() => CalcReadAsync(l.W.Lena, Guid.CreateVersion7()), () => CalcReadAsync(l.W.Lena, tx), "the Plant 2 user reads the result");
        var body = await BodyAsync(await CalcReadAsync(bravo.AdminA, tx));
        Assert.DoesNotContain("exceeds", body, StringComparison.Ordinal);
        Assert.DoesNotContain("12.00", body, StringComparison.Ordinal);
        await CalcOkAsync(l.Dana, tx); // NC1
    }

    [Fact] // REF-23-AC7: five posts with one operation id store one transaction and one run; two additions with the same occurred-at posted at once store two runs read in (occurred-at, root, id) order and the recompute queues no duplicate
    public async Task REF23_AC7_GivenReplayAndSameInstantRace_WhenPosted_ThenOneRunAndOrderedPair()
    {
        var l = await LeakWorldAsync(fx, "323a7");
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "3.0000", T(D(30)));
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body, op), "first"));
        for (var i = 0; i < 4; i++) Is(await PostAsync(l.Dana, body, op), HttpStatusCode.OK, "replay");
        Assert.Equal(1L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Single(await CurrentAsync(fx, l.Org, l.A, tx));
        var a2 = await LeakApplianceAsync(fx, l.W, "CH-9 circuit 1");
        Now = T(D(40), 10, 5);
        var race = await Task.WhenAll(PostAsync(l.Dana, AddBody(a2, l.Type, "2.0000", T(D(40)))), PostAsync(l.Ines, AddBody(a2, l.Type, "1.0000", T(D(40)))));
        Assert.All(race, r => Is(r, HttpStatusCode.Created, "a racing post"));
        await RecomputeJobAsync(l.Org);
        await RecomputeJobAsync(l.Org);
        var current = (await RunsAsync(fx, l.Org, a2)).Select(Cells).Where(c => c[6] == "true").ToList();
        Assert.Equal(2, current.Count);
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_recompute_request WHERE series_key = @k AND state = 'pending'", ("k", "appliance:" + a2)));
        var series = await SeriesAsync(l.Dana, a2);
        Assert.Equal(current.Select(c => c[8]).ToList(), series.Where(s => R9Calc.S(s, "superseded") != "true").Select(s => R9Calc.S(s, "runId") ?? string.Empty).ToList());
    }

    [Fact] // RC6 / F1326: rule set undetermined with the advisory "likely covered": the exceeding addition stores a provisional_exceeds result under the presumed set (never the record), emits no event and starts no clock
    public async Task F1326_GivenUndeterminedLikelyCovered_WhenExceeding_ThenProvisionalExceedsNoEvent()
    {
        var l = await LeakWorldAsync(fx, "3f1326", charge: null, ruleSet: "undetermined", approve: [SetCode("84_106", Comfort, "annualizing"), "refrigerant.undetermined.annualizing", SeasonalSet]);
        await LikelyCoveredAsync(l.W, l.A, Ds(B.AddDays(-1)), "100.000");
        var tx = TxId(await AddOkAsync(l, D(30), "15.0000"));
        var read = await CalcOkAsync(l.Dana, tx);
        Assert.Contains(ProvisionalExceeds, read.ToJsonString(), StringComparison.Ordinal);
        Assert.NotEqual("exceeds", R9Calc.S(read, "state"));
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'calculations.event.emitted'"));
        await StartJobAsync(l.Org);
        Assert.Empty(await ClocksAsync(fx, l.Org, "ref84"));
    }
}
