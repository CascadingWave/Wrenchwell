using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2, REF-12 (red first, PARTIAL): the closed reason vocabulary on app.refrigerant_transaction (reason_code, reason_text; CHECK
/// ck_refrigerant_transaction_reason), exempt codes as parameter-set data (exempt_reasons, exempt_counts_in_sum), the not_required result
/// stored as a run, recode by correction (refrigerant.transaction.recoded), unknown never zero, replay x5, the appliance lock and isolation.
/// </summary>
public sealed class RefrigerantR2Ref12Tests(TestDatabase fx)
{
    [Fact] // REF-12-AC1: new_installation 40 lb gives a not_required / exempt_reason run with no rate and refrigerant.transaction.exempted; the correction to leak_service keeps three rows and stores 40.00 percent (first use, 365 days), exceeds over 10, with refrigerant.transaction.recoded
    public async Task REF12_AC1_GivenNewInstallation_WhenPostedThenRecoded_ThenNotRequiredThenExceeds()
    {
        var l = await LeakWorldAsync(fx, "12a1");
        var d = D(30);
        var tx = TxId(await AddOkAsync(l, d, "40.0000", "new_installation", "Initial charge after install"));
        var first = await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized);
        Assert.Equal(["not_required", "exempt_reason", "-", "-"], first[2..6]);
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Exempted, tx));

        Now = T(D(32), 9);
        var res = await CorrectAsync(l.Dana, tx, "Mis-coded, unit was a leak top-off", NewEntry(l.A, l.Type, "40.0000", T(d), "leak_service"));
        Is(res, HttpStatusCode.Created, "the recode by correction");
        var lines = await TxLinesAsync(fx, l.Org, l.A);
        Assert.Equal(3, lines.Count);
        var fresh = await CorrectionOfAsync(fx, l.Org, tx);
        Assert.NotEqual(Guid.Empty, fresh);
        Assert.NotEqual(Guid.Empty, await ReversalOfAsync(fx, l.Org, tx));
        var run = await OneCurrentAsync(fx, l.Org, l.A, fresh, Annualized);
        Assert.Equal(["exceeds", "40.00", "1"], [run[2], run[4], run[5]]);
        Assert.Equal("365", R9Calc.S(await ResultsAsync(fx, l.Org, Guid.Parse(run[8])), "days_used"));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Recoded, tx));
        var voided = await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized);
        Assert.Equal("true", voided[7]);
    }

    [Fact] // REF-12-AC2: post_retrofit without a text and other with "x" are both 422 on reasonText, no row and no run; a direct insert breaking ck_refrigerant_transaction_reason is refused
    public async Task REF12_AC2_GivenExemptCodeWithoutText_WhenPosted_Then422AndCheck()
    {
        var l = await LeakWorldAsync(fx, "12a2");
        foreach (var (code, text) in new[] { ("post_retrofit", (string?)null), ("other", "x") })
        {
            var errors = await F13.ErrorsAsync(await PostAtAsync(l.Dana, AddBody(l.A, l.Type, "5.0000", T(D(30)), code, text)), $"{code} with text {text ?? "none"}");
            Assert.True(errors.ContainsKey("reasonText"), $"{code}: the 422 names reasonText: {string.Join(", ", errors.Keys)}");
        }

        Assert.Equal(0L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(0L, await RunCountAsync(fx, l.Org, l.A));
        var ok = TxId(await AddOkAsync(l, D(31), "1.0000"));
        var copy = await R9Calc.RowCopyAsync(fx, l.Org, "refrigerant_transaction", o => { o["reason_code"] = "post_retrofit"; o["reason_text"] = null; o["operation_key"] = null; }, "id = @t", ("t", ok));
        var insert = await R9Calc.InsertCopySqlAsync(fx, "refrigerant_transaction");
        var ex = await fx.AsAppAsync(l.Org, c => R9Calc.TryAsync(c, insert, ("j", copy)));
        Assert.True(ex?.SqlState == "23514", $"the reason CHECK refuses the insert: {ex?.SqlState} {ex?.MessageText}");
        var bad = await R9Calc.RowCopyAsync(fx, l.Org, "refrigerant_transaction", o => { o["reason_code"] = "seasonal_removal"; o["operation_key"] = null; }, "id = @t", ("t", ok));
        var ex2 = await fx.AsAppAsync(l.Org, c => R9Calc.TryAsync(c, insert, ("j", bad)));
        Assert.True(ex2?.SqlState == "23514", $"a removal code on an add row is refused: {ex2?.SqlState} {ex2?.MessageText}");
    }

    [Fact] // REF-12-AC3: rolling, exempt 30 lb then leak 5 lb sums 35.0000 (35.00); a new approved version with exempt_counts_in_sum false from a later date gives the third run 7.00 (does not exceed); each run names its set version and the second is not restated
    public async Task REF12_AC3_GivenExemptCountsFlag_WhenNewSetVersion_ThenLaterSumOnly()
    {
        var l = await LeakWorldAsync(fx, "12a3", method: "rolling_average");
        await AddOkAsync(l, D(30), "30.0000", "new_installation", "Initial charge after install");
        var second = TxId(await AddOkAsync(l, D(58), "5.0000"));
        var r2 = await OneCurrentAsync(fx, l.Org, l.A, second, Rolling);
        Assert.Equal("35.00", r2[4]);
        await NewSetVersionAsync(l.W, SetCode("84_106", Comfort, "rolling"), D(89), ("exempt_counts_in_sum", "false"));
        var third = TxId(await AddOkAsync(l, D(93), "2.0000"));
        var r3 = await OneCurrentAsync(fx, l.Org, l.A, third, Rolling);
        Assert.Equal(["does_not_exceed", "7.00"], [r3[2], r3[4]]);
        Assert.Equal(r2[8], (await OneCurrentAsync(fx, l.Org, l.A, second, Rolling))[8]); // not restated
        var sets = await fx.AsAppAsync(l.Org, c => Sql.RowsAsync(c, "SELECT parameter_set_id::text FROM app.calc_run WHERE id = ANY(@r::uuid[])", ("r", new[] { Guid.Parse(r2[8]), Guid.Parse(r3[8]) })));
        Assert.Equal(2, sets.Distinct().Count());
    }

    [Fact] // REF-12-AC4: no full charge gives the row and an unknown / full_charge_missing run with no rate_percent, rate_percent_exact or exceeds_flag and no calc.limit_exceeded; charge but no category gives category_missing
    public async Task REF12_AC4_GivenBlankChargeOrCategory_WhenPosted_ThenUnknownNeverZero()
    {
        var l = await LeakWorldAsync(fx, "12a4", charge: null, approve: [SetCode("84_106", Comfort, "annualizing"), "refrigerant.undetermined.annualizing"]);
        var tx = TxId(await AddOkAsync(l, D(30), "8.0000"));
        var run = await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized);
        Assert.Equal(["unknown", "full_charge_missing", "-", "-"], run[2..6]);
        var results = await ResultsAsync(fx, l.Org, Guid.Parse(run[8]));
        Assert.Null(results["rate_percent_exact"]);
        Assert.Equal(0L, await EmittedAsync(fx, l.Org, Guid.Parse(run[8])));
        Assert.Equal("unknown", R9Calc.S(await InputsAsync(fx, l.Org, Guid.Parse(run[8])), "full_charge_pounds"));
        var noCat = await LeakApplianceAsync(fx, l.W, "WALKIN-4 circuit 1", category: null);
        var tx2 = TxId(await AddOkAsync(l, D(31), "8.0000", appliance: noCat));
        Assert.Equal("category_missing", (await OneCurrentAsync(fx, l.Org, noCat, tx2, Annualized))[3]);
    }

    [Fact] // REF-12-AC5: a new_installation post with one key five times gives one row, one run and one exempted row; two technicians posting at the same moment are serialized by the appliance lock (one run names the other as its prior)
    public async Task REF12_AC5_GivenReplayAndRace_WhenPosted_ThenOneAndSerialized()
    {
        var l = await LeakWorldAsync(fx, "12a5");
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "30.0000", T(D(30)), "new_installation", "Initial charge after install");
        var first = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body, op), "K2"));
        for (var i = 0; i < 4; i++)
        {
            var again = await PostAsync(l.Dana, body, op);
            Is(again, HttpStatusCode.OK, "a K2 replay");
            Assert.Equal(first, TxId(await R9Calc.OkAsync(again, "replay")));
        }

        Assert.Equal(1L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(1L, await RunCountAsync(fx, l.Org, l.A));
        Assert.Equal(1L, await AuditNamingAsync(fx, l.Org, Exempted, first));
        var tomas = await TomasAsync(fx, l.W);
        Now = T(D(40), 10, 5);
        var race = await Task.WhenAll(PostAsync(l.Dana, AddBody(l.A, l.Type, "2.0000", T(D(40), 10))), PostAsync(tomas.Client, AddBody(l.A, l.Type, "3.0000", T(D(40), 10, 1))));
        Assert.All(race, r => Is(r, HttpStatusCode.Created, "a racing post"));
        await RecomputeAsync(l.Org); // QA fix after r2_int1: the racing posts commit in either order; the later-occurring run is restated by the recompute job (PEN-09)
        var withPrior = await fx.CountAsync(l.Org, """
            SELECT count(*) FROM app.calc_run r WHERE r.series_key = @k AND r.inputs->>'transaction_id' = ANY(@t)
              AND NOT EXISTS (SELECT 1 FROM app.calc_run s WHERE s.org_id = r.org_id AND s.supersedes_run_id = r.id)
              AND (SELECT count(*) FROM app.calc_run p WHERE p.id = ANY(r.prior_run_ids) AND p.inputs->>'transaction_id' = ANY(@t)) = 1
            """, ("k", "appliance:" + l.A), ("t", new[] { TxId(await R9Calc.OkAsync(race[0], "a")).ToString(), TxId(await R9Calc.OkAsync(race[1], "b")).ToString() }));
        Assert.Equal(1L, withPrior);
    }

    [Fact] // REF-12-AC6: Bravo posting to Alpha's appliance gets the unknown-id 404; an API key posting new_installation is refused (R1 person-only, no run); nothing written
    public async Task REF12_AC6_GivenBravoAndApiKey_WhenPosting_Then404AndRefused()
    {
        var l = await LeakWorldAsync(fx, "12a6");
        var bravo = await BravoAsync(fx, "12a6");
        Now = T(D(30), 10, 5);
        await SameNotFoundAsync(() => PostAsync(bravo.AdminA, AddBody(Guid.CreateVersion7(), l.Type, "5.0000", T(D(30)))), () => PostAsync(bravo.AdminA, AddBody(l.A, l.Type, "5.0000", T(D(30)))), "Bravo posts");
        var key = await KeyClientAsync(fx, l.W, "refrigerant.view", "refrigerant.create", "calculations.create");
        var res = await KeySendAsync(key, HttpMethod.Post, Transactions, AddBody(l.A, l.Type, "5.0000", T(D(30)), "new_installation", "Initial charge after install"));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(0L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(0L, await RunCountAsync(fx, l.Org, l.A));
    }

    [Fact] // REF-12-AC6 NC1/NC2: Dana posts a coded addition (201) and reads it (200)
    public async Task NC2_REF12_AC6_GivenOwnAppliance_WhenPostingAndReading_ThenServed()
    {
        var l = await LeakWorldAsync(fx, "12a6n");
        var tx = TxId(await AddOkAsync(l, D(30), "5.0000", "post_retrofit", "Charge after the R-22 retrofit"));
        await R9Calc.OkAsync(await TxGetAsync(l.Dana, tx), "NC1");
        Assert.Equal("post_retrofit", await TxColumnAsync(fx, l.Org, tx, "reason_code"));
    }

    [Fact] // RS audit: with refrigerant.transaction.exempted refused the exempt post rolls back whole (no row, no run)
    public async Task REF12_AC1_GivenFailingExemptedAudit_WhenPosted_ThenRolledBack()
    {
        var l = await LeakWorldAsync(fx, "12fa");
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.Org, Exempted, () => PostAtAsync(l.Dana, AddBody(l.A, l.Type, "30.0000", T(D(30)), "new_installation", "Initial charge after install")));
        Assert.False(res.IsSuccessStatusCode, $"the post fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await TxCountAsync(fx, l.Org, l.A));
        Assert.Equal(0L, await RunCountAsync(fx, l.Org, l.A));
    }
}
