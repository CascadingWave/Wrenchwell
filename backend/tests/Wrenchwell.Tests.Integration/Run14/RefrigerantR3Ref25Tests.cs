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
/// Run 14 R3, REF-25 (red first, NET-NEW; RR9, F1329): the shadow result is a SEPARATE registered calculation (the other method of the site,
/// leak_rate_rolling_shadow for an annualizing site) that declares no events, so it never starts a clock, review task, candidate or notice; it is
/// shown in a gray section "not the record" of the one result read (T2), "not available, content not approved" while its sets are draft, and
/// the method lock (REF-21) ignores it. Data: 6 lb on day 10 and 6 lb on day 310 of a 100 lb comfort-cooling circuit: annualizing 7.30
/// (does not exceed), rolling 12.00 (exceeds).
/// </summary>
public sealed class RefrigerantR3Ref25Tests(TestDatabase fx)
{
    private async Task<(LW L, Guid Tx)> ShadowAsync(string key, bool approveShadow = true, bool withRecord = true)
    {
        var (l, _) = await ExWorldAsync(fx, key, withRecord);
        if (approveShadow) await ApproveShadowAsync(l.W);
        await AddOkAsync(l, D(10), "6.0000");
        var tx = TxId(await AddOkAsync(l, D(310), "6.0000"));
        return (l, tx);
    }

    private static Task<List<string>> ShadowRunsAsync(TestDatabase fx, Guid org, Guid appliance) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT r.id::text || '|' || coalesce(r.inputs->>'transaction_id', '') || '|' || coalesce(r.results->>'state', '') || '|' || cardinality(r.emitted_events)::text
            FROM app.calc_run r WHERE r.series_key = @k AND r.calculation_name LIKE '%\_shadow' ORDER BY r.occurred_at, r.created_at
            """, ("k", "appliance:" + appliance)));

    [Fact] // REF-25-AC1: the annualizing site's result read shows the official result as the record and a separate shadow section (rolling) labelled "not the record"
    public async Task REF25_AC1_GivenAnnualizingSite_WhenResultRead_ThenOfficialAndGrayShadow()
    {
        var (l, tx) = await ShadowAsync("25a1");
        var read = await CalcOkAsync(l.Dana, tx);
        Assert.Equal([Annualized, "does_not_exceed", "7.30"], [R9Calc.S(read, "calculation"), R9Calc.S(read, "state"), R9Calc.S(read, "ratePercent")]);
        var shadow = read["shadow"] as JsonObject;
        Assert.True(shadow is not null, "T2: the read carries a shadow section: " + read.ToJsonString());
        Assert.Equal([RollingShadow, "exceeds", "12.00"], [R9Calc.S(shadow, "calculation"), R9Calc.S(shadow, "state"), R9Calc.S(shadow, "ratePercent")]);
        Assert.Contains("not the record", R9Calc.S(shadow, "label") ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // REF-25-AC2: the shadow exceeds and the official does not: no calculations.event.emitted for the shadow, the starter makes no clock or review task, no candidate or notice; the official result is unchanged
    public async Task REF25_AC2_GivenShadowExceeds_WhenStarterRuns_ThenNothingStarts()
    {
        var (l, tx) = await ShadowAsync("25a2");
        var shadows = await ShadowRunsAsync(fx, l.Org, l.A);
        Assert.Contains(shadows, s => s.Split('|')[1] == tx.ToString() && s.Split('|')[2] == "exceeds" && s.Split('|')[3] == "0");
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'calculations.event.emitted'"));
        await StartJobAsync(l.Org);
        await NoticeJobAsync(l.Org);
        Assert.Empty(await ClocksAsync(fx, l.Org));
        Assert.Equal(0L, await ReviewTasksAsync(fx, l.Org, Repair));
        Assert.Equal(0L, await AuditAsync(fx, l.Org, CandidateFound));
        Assert.Equal(0L, await NotificationsOfAsync(fx, l.Org, CandidateNotice));
        Assert.Equal("does_not_exceed", (await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized))[2]);
    }

    [Fact] // REF-25-AC4: official sets approved, shadow sets draft: the post succeeds and the shadow section says not available, content not approved (no shadow run)
    public async Task REF25_AC4_GivenShadowDraft_WhenPosted_ThenShadowNotAvailable()
    {
        var (l, tx) = await ShadowAsync("25a4", approveShadow: false);
        var shadow = (await CalcOkAsync(l.Dana, tx))["shadow"] as JsonObject;
        Assert.True(shadow is not null, "the read carries the shadow section even when it cannot run");
        Assert.Equal("false", R9Calc.S(shadow, "available"));
        Assert.Contains("content not approved", R9Calc.S(shadow, "label") ?? R9Calc.S(shadow, "reason") ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await ShadowRunsAsync(fx, l.Org, l.A));
    }

    [Fact] // REF-25-AC4: a site whose only runs are shadow runs (official sets draft) is not locked: a method change is drafted (not 409 setting_locked)
    public async Task REF25_AC4_GivenOnlyShadowRuns_WhenMethodChanged_ThenNotLocked()
    {
        var (l, _) = await ExWorldAsync(fx, "25a4b", approve: [SeasonalSet]);
        await ApproveShadowAsync(l.W);
        await AddOkAsync(l, D(10), "6.0000");
        Assert.NotEmpty(await ShadowRunsAsync(fx, l.Org, l.A));
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_run WHERE calculation_name IN ('leak_rate_annualized', 'leak_rate_rolling')"));
        var res = await DraftSettingAsync(l.Dana, MethodKey, l.W.Plant1, "rolling_average", D(20), "Switch to rolling before the first official run");
        Assert.True(res.IsSuccessStatusCode, $"REF-21 lock ignores shadows: {(int)res.StatusCode} {await BodyAsync(res)}");
    }

    [Fact] // REF-25-AC5: Bravo 404 (same body), a user without refrigerant.view 403, Dana 200 with the shadow section (NC1, NC2); a rule cannot run the shadow (403 calculation_actor_not_allowed)
    public async Task REF25_AC5_GivenBravoNoViewAndRule_WhenReadingOrRunningShadow_ThenRefused()
    {
        var (l, tx) = await ShadowAsync("25a5");
        var bravo = await BravoAsync(fx, "325a5");
        await SameNotFoundAsync(() => CalcReadAsync(bravo.AdminA, Guid.CreateVersion7()), () => CalcReadAsync(bravo.AdminA, tx), "Bravo reads the result");
        var blind = await WithVerbsAsync(fx, l.W, "Blind", [l.W.Plant1], "assets.view");
        Is(await CalcReadAsync(blind.Client, tx), HttpStatusCode.Forbidden, "no refrigerant.view");
        Assert.NotNull((await CalcOkAsync(l.Dana, tx))["shadow"]);
        var body = new Dictionary<string, object?>
        {
            ["calculation"] = RollingShadow, ["version"] = 1, ["occurredAt"] = Iso(T(D(320))), ["siteId"] = l.W.Plant1, ["subjectKind"] = "asset", ["subjectId"] = l.A,
            ["seriesKey"] = "appliance:" + l.A, ["parameterSetCode"] = null,
            ["inputs"] = new Dictionary<string, object?> { ["added_pounds"] = "2.0000", ["addition_date"] = Ds(D(320)), ["full_charge_pounds"] = "100.000", ["rule_set"] = "rule_84_106", ["category"] = Comfort },
        };
        var ex = await R12Rec.InvokeAsync(l.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "CalcRunService", "RunAsync", body);
        Assert.True(Is403(ex, CalcActorNotAllowed), "a rule runs the shadow: " + R12Rec.Show(ex));
    }

    [Fact] // REF-25-AC6: five posts with one operation id give one official and one shadow run; a late entry recomputes both series in occurred-at order with no duplicate shadow run
    public async Task REF25_AC6_GivenReplayAndLateEntry_WhenRecomputed_ThenOneShadowPerAddition()
    {
        var (l, _) = await ExWorldAsync(fx, "25a6");
        await ApproveShadowAsync(l.W);
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "6.0000", T(D(100)));
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body, op), "first"));
        for (var i = 0; i < 4; i++) Is(await PostAsync(l.Dana, body, op), HttpStatusCode.OK, "replay");
        Assert.Single(await CurrentAsync(fx, l.Org, l.A, tx, Annualized));
        Assert.Single(await ShadowRunsAsync(fx, l.Org, l.A), s => s.Split('|')[1] == tx.ToString());
        Now = T(D(120), 9);
        await PostAsync(l.Dana, AddBody(l.A, l.Type, "1.0000", T(D(50)), lateReason: "Found on the paper log"));
        await RecomputeJobAsync(l.Org, times: 2);
        var currentShadows = await fx.CountAsync(l.Org, """
            SELECT count(*) FROM app.calc_run r WHERE r.series_key = @k AND r.calculation_name LIKE '%\_shadow' AND r.inputs->>'transaction_id' = @t
            AND NOT EXISTS (SELECT 1 FROM app.calc_run s WHERE s.org_id = r.org_id AND s.supersedes_run_id = r.id)
            """, ("k", "appliance:" + l.A), ("t", tx.ToString()));
        Assert.Equal(1L, currentShadows);
        Assert.Single(await CurrentAsync(fx, l.Org, l.A, tx, Annualized));
    }
}
