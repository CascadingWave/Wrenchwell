using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2, REF-18 (red first, PARTIAL): the leak-rate run is code, exact and stored: replay match, the charge correction supersedes (old
/// run kept), the exact strictly-greater decision on unrounded values, the non-terminating quotient, person-only runs (K507), parameters only
/// from approved, materialized DRAFT sets (spec 2.7, RC15, F1327), the refresh after approval, replay x5, the appliance lock and isolation.
/// </summary>
public sealed class RefrigerantR2Ref18Tests(TestDatabase fx)
{
    private static Task<HttpResponseMessage> ReplayAsync(ApiClient c, Guid run) => R9Calc.OpPostAsync(c, $"{RunsApi}/{run}/replay", new { });

    [Fact] // REF-18-AC1: the stored run of a 15 lb addition replays with match true and the same result hash twice; the stored inputs name the transaction, the charge and the attribute input source
    public async Task REF18_AC1_GivenStoredRun_WhenReplayedTwice_ThenMatch()
    {
        var l = await LeakWorldAsync(fx, "18a1");
        var tx = TxId(await AddOkAsync(l, D(58), "15.0000"));
        var run = Guid.Parse((await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized))[8]);
        var hash = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT result_hash FROM app.calc_run WHERE id = @r", ("r", run)));
        for (var i = 0; i < 2; i++)
        {
            var replay = await R9Calc.OkAsync(await ReplayAsync(l.Dana, run), "replay");
            Assert.Equal("true", R9Calc.S(replay, "match"));
            Assert.Equal(hash, R9Calc.S(replay, "replayedResultHash"));
        }

        var inputs = await InputsAsync(fx, l.Org, run);
        Assert.Equal(tx.ToString(), R9Calc.S(inputs, "transaction_id"));
        Assert.StartsWith("100.0", R9Calc.S(inputs, "full_charge_pounds"), StringComparison.Ordinal);
        Assert.Contains(FullCharge, await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(input_sources::text, '') FROM app.calc_run WHERE id = @r", ("r", run))), StringComparison.Ordinal);
    }

    [Fact] // REF-18-AC2: a correction of the full charge from 100.000 to 90.000 from the start: the recompute supersedes the run with 90; the calculation read shows the current run with 90 and the chain keeps the 100 run
    public async Task REF18_AC2_GivenChargeCorrection_WhenRecomputed_ThenOldRunVisibleNewRunNinety()
    {
        var l = await LeakWorldAsync(fx, "18a2");
        var tx = TxId(await AddOkAsync(l, D(58), "15.0000"));
        var old = Guid.Parse((await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized))[8]);
        Now = T(D(60), 9);
        await SetAttrOkAsync(l.Dana, l.A, FullCharge, "90.000", Ds(B.AddDays(-1)), "correction", "Nameplate re-read: 90 lb");
        await R2Pack.RunQueuedAsync(l.Org, T(D(60), 10));
        var cur = await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized);
        Assert.NotEqual(old.ToString(), cur[8]);
        Assert.StartsWith("90.0", R9Calc.S(await InputsAsync(fx, l.Org, Guid.Parse(cur[8])), "full_charge_pounds"), StringComparison.Ordinal);
        Assert.StartsWith("100.0", R9Calc.S(await InputsAsync(fx, l.Org, old), "full_charge_pounds"), StringComparison.Ordinal);
        var read = await R9Calc.OkAsync(await CalcReadAsync(l.Dana, tx), "the calculation read");
        Assert.Equal(cur[8], R9Calc.S(read, "runId"));
        var chain = (read["chain"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        Assert.Contains(chain, c => R9Calc.G(c, "runId") == old);
        Assert.False(string.IsNullOrEmpty(R9Calc.S(read, "parameterSetCode")), "the read names the parameter set code");
    }

    [Theory] // REF-18-AC3: rolling, limit 20, scale 2, charge 100.000: 20.0000 does not exceed (flag 0, no event), 20.0040 exceeds although 20.00 shows (exact 20.004000000000, event once), 20.0001 exceeds (exact 20.000100000000)
    [InlineData("20.0000", "does_not_exceed", "0", "20.000000000000", 0)]
    [InlineData("20.0040", "exceeds", "1", "20.004000000000", 1)]
    [InlineData("20.0001", "exceeds", "1", "20.000100000000", 1)]
    public async Task REF18_AC3_GivenNearLimit_WhenPosted_ThenUnroundedDecision(string lb, string state, string flag, string exact, long events)
    {
        var l = await LeakWorldAsync(fx, "18a3" + lb[^2..], method: "rolling_average", category: Commercial);
        var tx = TxId(await AddOkAsync(l, D(58), lb));
        var run = await OneCurrentAsync(fx, l.Org, l.A, tx, Rolling);
        Assert.Equal([state, "20.00", flag], [run[2], run[4], run[5]]);
        Assert.Equal(exact, R9Calc.S(await ResultsAsync(fx, l.Org, Guid.Parse(run[8])), "rate_percent_exact"));
        Assert.Equal(events, await EmittedAsync(fx, l.Org, Guid.Parse(run[8])));
    }

    [Fact] // REF-18-AC4: limit 1738.095238095238 (a new set version), charge 3.000, 1 lb seven days after 1 lb: rate_percent_exact 1738.095238095238, exceeds_flag 1, the event emitted
    public async Task REF18_AC4_GivenNonTerminatingQuotient_WhenPosted_ThenExactDecision()
    {
        var l = await LeakWorldAsync(fx, "18a4", charge: "3.000");
        await NewSetVersionAsync(l.W, SetCode("84_106", Comfort, "annualizing"), D(1), ("limit", "1738.095238095238"));
        await AddOkAsync(l, D(10), "1.0000");
        var tx = TxId(await AddOkAsync(l, D(17), "1.0000"));
        var run = await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized);
        Assert.Equal(["exceeds", "1"], [run[2], run[5]]);
        Assert.Equal("1738.095238095238", R9Calc.S(await ResultsAsync(fx, l.Org, Guid.Parse(run[8])), "rate_percent_exact"));
        Assert.Equal(1L, await EmittedAsync(fx, l.Org, Guid.Parse(run[8])));
    }

    [Fact] // REF-18-AC6: an AI actor, a rule, an import, an API key and a sync replay posting an addition are refused and store no run; an AI actor and an API key calling the leak-rate run are 403 calculation_actor_not_allowed with calculations.run.refused
    public async Task REF18_AC6_GivenNonPersons_WhenPostingOrRunning_ThenRefusedNoRun()
    {
        var l = await LeakWorldAsync(fx, "18a6");
        foreach (var (kind, source, _) in R12Rec.NonPersons().Where(n => n.Kind != ActorKind.User || n.Source == "sync"))
        {
            var ex = await R12Rec.InvokeAsync(l.Org, kind, Guid.CreateVersion7(), source, "RefrigerantTransactionService", "PostAsync", AddBody(l.A, l.Type, "2.0000", T(D(30))));
            Assert.True(Is403(ex), $"{kind}/{source}: the post is refused: {R12Rec.Show(ex)}");
        }

        var seq = await R12Rec.SeqAsync(fx, l.Org);
        var body = new Dictionary<string, object?>
        {
            ["calculation"] = Annualized, ["version"] = 1, ["occurredAt"] = Iso(T(D(30))), ["siteId"] = l.W.Plant1, ["subjectKind"] = "asset", ["subjectId"] = l.A,
            ["seriesKey"] = "appliance:" + l.A, ["parameterSetCode"] = SetCode("84_106", Comfort, "annualizing"),
            ["inputs"] = new Dictionary<string, object?>
            {
                ["added_pounds"] = "2.0000", ["addition_date"] = Ds(D(30)), ["full_charge_pounds"] = "100.000", ["rule_set"] = "rule_84_106", ["category"] = Comfort,
                ["reason_code"] = "leak_service", ["transaction_id"] = Guid.CreateVersion7().ToString(),
            },
        };
        var ai = await R12Rec.InvokeAsync(l.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "CalcRunService", "RunAsync", body);
        Assert.True(Is403(ai, CalcActorNotAllowed), "the AI actor's run is refused: " + R12Rec.Show(ai));
        var key = await KeyClientAsync(fx, l.W, "calculations.view", "calculations.create");
        await R9Calc.RefusedAsync(await KeySendAsync(key, HttpMethod.Post, RunsApi, body), 403, CalcActorNotAllowed, null, "an API key runs the leak rate");
        var since = await R12Rec.AuditSinceAsync(fx, l.Org, seq);
        Assert.True(since.Count(r => r.StartsWith(RunRefused + "|", StringComparison.Ordinal)) >= 2, "calculations.run.refused for each (AI and API key): " + string.Join(" || ", since));
        Assert.Equal(0L, await RunCountAsync(fx, l.Org, l.A));
        Assert.Equal(0L, await TxCountAsync(fx, l.Org, l.A));
    }

    [Fact] // REF-18-AC7 / RC15 / F1327: switch-on materializes 23 DRAFT sets once (a second site switch-on adds none) created by the system actor; Ines approves one; Dana's hand-drafted set approved by herself is 403; a post before approval saves the row with no run and rate.not_run parameters_not_approved; after approval a refresh stores the run
    public async Task REF18_AC7_GivenMaterializedDrafts_WhenApprovedAndRefreshed_ThenRunFromApprovedData()
    {
        var l = await LeakWorldAsync(fx, "18a7", approve: []);
        await SwitchOnAsync(l.W.X, l.W.PackId, l.W.Plant2, HvacRoot());
        // Run 14 R3 (H13, disclosed; F1329): the shadow sets (codes ending _shadow) are R3 items; the 23 official sets are pinned here
        var drafts = await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_parameter_set WHERE pack_code = @p AND status = 'draft' AND code NOT LIKE '%\\_shadow' AND code NOT LIKE '%.chronic\\_leaker%'", ("p", Pack)); // Run 14 R5 (H25, disclosed): the R5 chronic sets
        Assert.Equal(23L, drafts);
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_parameter_set WHERE pack_code = @p AND status = 'approved'", ("p", Pack)));
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_parameter_set WHERE pack_code = @p AND created_by = @u", ("p", Pack), ("u", l.W.DanaId)));
        Assert.True(await AuditAsync(fx, l.Org, SetDrafted) >= 23, "calculations.parameterset.drafted per materialized set");

        var tx = TxId(await AddOkAsync(l, D(30), "6.0000"));
        Assert.Equal(0L, await RunCountAsync(fx, l.Org, l.A));
        Assert.Contains(ParametersNotApproved, await AuditTextAsync(fx, l.Org, RateNotRun, tx), StringComparison.Ordinal);

        var hand = new Dictionary<string, object?>
        {
            ["code"] = "qa.hand." + Hex(6), ["calculation"] = Annualized, ["calculationVersion"] = 1, ["citation"] = "QA hand-drafted set", ["effectiveFrom"] = Ds(D(40)),
            // Run 13b FX5-D3 (disclosed test alignment, the FX13b-1 design): the hand-drafted code qa.hand.* is not listed by the refrigerant pack, so
            // naming the pack is refused (422 packCode); the hand set is the organization's own (packCode empty); the two-person approval under
            // test (Dana cannot approve her own draft, 403) is unchanged
            ["effectiveTo"] = null, ["packCode"] = null, ["parameters"] = new Dictionary<string, object?> { ["days_per_year"] = "365", ["exceeds_floor"] = "0", ["rounding_mode"] = "half_away_from_zero", ["rounding_scale"] = "2" },
        };
        var handId = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.DraftAsync(l.Dana, hand), "Dana drafts a set by hand"));
        Assert.Equal(403, (int)(await R9Calc.ApproveAsync(l.Dana, handId)).StatusCode);
        await ApproveSetsAsync(l.W, SetCode("84_106", Comfort, "annualizing"));
        Assert.True(await AuditAsync(fx, l.Org, SetApproved) >= 1, "calculations.parameterset.approved");
        Now = T(D(31), 9);
        var refreshed = await RefreshAsync(l.Dana, l.A);
        Assert.True(refreshed.IsSuccessStatusCode, $"the refresh: {(int)refreshed.StatusCode} {await BodyAsync(refreshed)}");
        Assert.Single(await CurrentAsync(fx, l.Org, l.A, tx, Annualized));
        Assert.Equal(1L, await AuditAsync(fx, l.Org, RateRefreshed));
    }

    [Fact] // RS audit: with refrigerant.rate.refreshed refused the refresh rolls back (no run stored)
    public async Task REF18_AC7_GivenFailingRefreshAudit_WhenRefreshed_ThenRolledBack()
    {
        var l = await LeakWorldAsync(fx, "18fa", approve: []);
        await AddOkAsync(l, D(30), "6.0000");
        await ApproveSetsAsync(l.W, SetCode("84_106", Comfort, "annualizing"));
        Now = T(D(31), 9);
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.Org, RateRefreshed, () => RefreshAsync(l.Dana, l.A));
        Assert.False(res.IsSuccessStatusCode, $"the refresh fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await RunCountAsync(fx, l.Org, l.A));
    }

    [Fact] // REF-18-AC9: Bravo reading Alpha's calculation and replaying its run get the unknown-id 404; K7 five times gives one row and one run; two additions at once are serialized and both runs store their priors
    public async Task REF18_AC9_GivenBravoReplayAndRace_WhenReading_Then404OneAndPriors()
    {
        var l = await LeakWorldAsync(fx, "18a9", method: "rolling_average");
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "3.0000", T(D(30)));
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body, op), "K7"));
        for (var i = 0; i < 4; i++) Is(await PostAsync(l.Dana, body, op), HttpStatusCode.OK, "a K7 replay");
        Assert.Equal(1L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(1L, await RunCountAsync(fx, l.Org, l.A));
        var run = Guid.Parse((await OneCurrentAsync(fx, l.Org, l.A, tx, Rolling))[8]);
        var bravo = await BravoAsync(fx, "18a9");
        await SameNotFoundAsync(() => CalcReadAsync(bravo.AdminA, Guid.CreateVersion7()), () => CalcReadAsync(bravo.AdminA, tx), "Bravo reads the calculation");
        await SameNotFoundAsync(() => ReplayAsync(bravo.AdminA, Guid.CreateVersion7()), () => ReplayAsync(bravo.AdminA, run), "Bravo replays the run");
        var tomas = await TomasAsync(fx, l.W);
        Now = T(D(40), 10, 5);
        var race = await Task.WhenAll(PostAsync(l.Dana, AddBody(l.A, l.Type, "2.0000", T(D(40)))), PostAsync(tomas.Client, AddBody(l.A, l.Type, "1.0000", T(D(40), 10, 1))));
        Assert.All(race, r => Is(r, HttpStatusCode.Created, "a racing post"));
        await RecomputeAsync(l.Org); // QA fix after r2_int1: the racing posts commit in either order; the later-occurring run is restated by the recompute job (PEN-09)
        var priorCounts = await fx.AsAppAsync(l.Org, c => Sql.RowsAsync(c, "SELECT cardinality(r.prior_run_ids)::text FROM app.calc_run r WHERE r.series_key = @k AND NOT EXISTS (SELECT 1 FROM app.calc_run s WHERE s.org_id = r.org_id AND s.supersedes_run_id = r.id) ORDER BY r.occurred_at, r.created_at", ("k", "appliance:" + l.A)));
        Assert.Equal(["0", "1", "2"], priorCounts);
    }

    [Fact] // REF-18-AC9 NC1/NC2: Dana reads her calculation (200) and replays her run (200)
    public async Task NC2_REF18_AC9_GivenOwnRun_WhenReadAndReplayed_ThenServed()
    {
        var l = await LeakWorldAsync(fx, "18a9n");
        var tx = TxId(await AddOkAsync(l, D(30), "3.0000"));
        await R9Calc.OkAsync(await CalcReadAsync(l.Dana, tx), "NC1");
        await R9Calc.OkAsync(await ReplayAsync(l.Dana, Guid.Parse((await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized))[8])), "NC2");
    }
}
