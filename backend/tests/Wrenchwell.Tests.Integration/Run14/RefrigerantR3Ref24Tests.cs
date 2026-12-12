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
/// Run 14 R3, REF-24 (red first, REUSE + read model): a late entry restates later results in occurred-at order (PEN-09 as built), the
/// appliance series shows "as calculated" and "restated" side by side (T4), the restatement read model app.refrigerant_restatement and the admin
/// notice ref_status_restated written once per changed appliance (T5), a charge correction restates with trigger charge_correction, a
/// recompute-found exceedance is a candidate only (RR11, F1352: nothing is created on the regulated side), two workers and a replay, the
/// failing-audit rollback of the notice job, isolation and person-only supersession.
/// </summary>
public sealed class RefrigerantR3Ref24Tests(TestDatabase fx)
{
    /// <summary>REF-24-AC1 world: RTU-4 (100 lb, limit 10, annualizing), 8 lb on 5 Jun (first use, 8.00 does not exceed), then on 14 Oct a late 12 lb dated 10 Apr, recomputed.</summary>
    private async Task<(LW L, Guid June, Guid April)> LateAsync(string key, bool recompute = true)
    {
        var l = await LeakWorldAsync(fx, "3" + key);
        var june = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, AddBody(l.A, l.Type, "8.0000", T(Date(6, 5)))), "5 Jun 8 lb"));
        Now = T(Date(10, 14), 9);
        var april = TxId(await R12Rec.CreatedAsync(await PostAsync(l.Dana, AddBody(l.A, l.Type, "12.0000", T(Date(4, 10)), lateReason: "Missed service sheet found in October")),
            "the late 10 Apr entry"));
        if (recompute) await RecomputeJobAsync(l.Org);
        return (l, june, april);
    }

    [Fact] // REF-24-AC1: the 10 Apr run exceeds (12.00); the 5 Jun run is superseded by a run with 56 days and 52.14, exceeds; the 8.00 result stays listed as restated by the system job with its time and reason, old and new shown
    public async Task REF24_AC1_GivenLateEntry_WhenRecomputed_ThenLaterResultRestatedOldKept()
    {
        var (l, june, april) = await LateAsync("24a1");
        var a = await OneCurrentAsync(fx, l.Org, l.A, april, Annualized);
        Assert.Equal(["exceeds", "12.00"], [a[2], a[4]]);
        var j = await OneCurrentAsync(fx, l.Org, l.A, june, Annualized);
        Assert.Equal(["exceeds", "52.14"], [j[2], j[4]]);
        Assert.Equal("56", R9Calc.S(await ResultsAsync(fx, l.Org, RunOf(j)), "days_since_last_addition"));
        var series = await SeriesAsync(l.Dana, l.A);
        var old = series.FirstOrDefault(r => R9Calc.G(r, "transactionId") == june && R9Calc.S(r, "superseded") == "true");
        Assert.True(old is not null, "T4: the 8.00 result is still listed, superseded: " + string.Join(" || ", series.Select(s => s.ToJsonString())));
        Assert.Equal("8.00", R9Calc.S(old, "ratePercent"));
        Assert.Equal(RunOf(j).ToString(), R9Calc.S(old, "supersededByRunId"));
        Assert.Contains("system", R9Calc.S(old, "actorKind") ?? R9Calc.S(series.First(r => R9Calc.S(r, "runId") == RunOf(j).ToString()), "actorKind") ?? string.Empty, StringComparison.Ordinal);
        var read = await CalcOkAsync(l.Dana, june);
        var restated = (read["restated"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        Assert.Contains(restated, r => R9Calc.S(r, "oldState") == "does_not_exceed" && R9Calc.S(r, "newState") == "exceeds");
    }

    [Fact] // REF-24-AC2: the notice job lists RTU-4 (does not exceed to exceeds) and not a second appliance whose late entry changed no state; refrigerant.status.restated once (the job run twice)
    public async Task REF24_AC2_GivenTwoRestatedAppliances_WhenNoticeJobRuns_ThenOnlyChangedListedOnce()
    {
        var (l, _, _) = await LateAsync("24a2", recompute: false);
        var calm = await LeakApplianceAsync(fx, l.W, "RTU-5 circuit 1");
        Now = T(Date(6, 5), 10, 5);
        await PostAsync(l.Dana, AddBody(calm, l.Type, "1.0000", T(Date(6, 5))));
        Now = T(Date(10, 14), 10);
        await PostAsync(l.Dana, AddBody(calm, l.Type, "1.0000", T(Date(4, 10)), lateReason: "Paper log"));
        await RecomputeJobAsync(l.Org);
        await NoticeJobAsync(l.Org);
        await NoticeJobAsync(l.Org);
        Assert.Equal(1L, await AuditAsync(fx, l.Org, StatusRestated));
        var text = await AuditTextAsync(fx, l.Org, StatusRestated);
        Assert.Contains(l.A.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain(calm.ToString(), text, StringComparison.Ordinal);
        await OneNoticePerRecipientAsync(fx, l.Org, RestatedNotice); // Developer (F1392, disclosed): one per recipient of the audience
        Assert.True(await RestatementRowsAsync(fx, l.Org, l.A) >= 1, "a restatement row of RTU-4");
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.refrigerant_restatement WHERE appliance_asset_id = @a AND status_changed", ("a", calm)));
    }

    [Fact] // REF-24-AC3: a correction of the full charge from 100 to 90 restates the run in occurred-at order, keeps the old one, and the restatement rows carry trigger_kind charge_correction
    public async Task REF24_AC3_GivenChargeCorrection_WhenRestated_ThenTriggerChargeCorrection()
    {
        var l = await LeakWorldAsync(fx, "324a3");
        var tx = TxId(await AddOkAsync(l, D(58), "9.5000"));
        var old = RunOf(await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized));
        Now = T(D(60), 9);
        await SetAttrOkAsync(l.Dana, l.A, FullCharge, "90.000", Ds(B.AddDays(-1)), "correction", "Nameplate re-read: 90 lb");
        await R2Pack.RunQueuedAsync(l.Org, T(D(60), 10));
        await RecomputeJobAsync(l.Org);
        await NoticeJobAsync(l.Org);
        var cur = await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized);
        Assert.NotEqual(old, RunOf(cur));
        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_run WHERE id = @r", ("r", old)));
        var kinds = await fx.AsAppAsync(l.Org, c => Sql.RowsAsync(c, "SELECT trigger_kind || '|' || old_state || '|' || new_state || '|' || status_changed::text FROM app.refrigerant_restatement WHERE old_run_id = @o", ("o", old)));
        Assert.Equal(["charge_correction|does_not_exceed|exceeds|true"], kinds);
    }

    [Fact] // REF-24-AC4 / RR11 / F1352: an exceedance found only by the recompute creates no record, work order, clock or pack addendum; candidate_found once (jobs run twice) and an admin notification name the appliance and the occurred date
    public async Task REF24_AC4_GivenRecomputeFoundExceedance_WhenJobsRun_ThenCandidateOnly()
    {
        var (l, june, _) = await LateAsync("24a4");
        var orders = await fx.CountAsync(l.Org, "SELECT count(*) FROM app.work_order");
        var records = await fx.CountAsync(l.Org, "SELECT count(*) FROM app.pack_record");
        // H20 (Run 14 R4, disclosed edit): the exceeding posts of the set-up have their own R4 chains; the candidate adds no clock to them
        var clocksBefore = (await ClocksAsync(fx, l.Org, "ref84")).Count;
        await NoticeJobAsync(l.Org);
        await StartJobAsync(l.Org);
        await RecomputeJobAsync(l.Org);
        await NoticeJobAsync(l.Org);
        Assert.Equal(1L, await AuditAsync(fx, l.Org, CandidateFound));
        var text = await AuditTextAsync(fx, l.Org, CandidateFound);
        Assert.Contains(l.A.ToString(), text, StringComparison.Ordinal);
        Assert.Contains(Ds(Date(6, 5)), text, StringComparison.Ordinal);
        await OneNoticePerRecipientAsync(fx, l.Org, CandidateNotice); // Developer (F1392, disclosed): one per recipient of the audience
        Assert.Equal(orders, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.work_order"));
        Assert.Equal(records, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.pack_record"));
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.pack_record_addendum"));
        Assert.Equal(clocksBefore, (await ClocksAsync(fx, l.Org, "ref84")).Count);
        _ = june;
    }

    [Fact] // REF-24-AC5: two workers claim the recompute at once: each later run superseded once, recompute.completed once, one restatement row and one notification per pair; a replay writes nothing
    public async Task REF24_AC5_GivenTwoWorkersAndReplay_WhenRecomputed_ThenOncePerPair()
    {
        var (l, june, _) = await LateAsync("24a5", recompute: false);
        await RecomputeJobAsync(l.Org, times: 2);
        await NoticeJobAsync(l.Org, times: 2);
        var supersededTwice = await fx.CountAsync(l.Org, "SELECT count(*) FROM (SELECT supersedes_run_id FROM app.calc_run WHERE supersedes_run_id IS NOT NULL AND series_key = @k GROUP BY supersedes_run_id HAVING count(*) > 1) x",
            ("k", "appliance:" + l.A));
        Assert.Equal(0L, supersededTwice);
        Assert.Equal(1L, await AuditAsync(fx, l.Org, RecomputeCompleted));
        var rows = await RestatementRowsAsync(fx, l.Org, l.A);
        Assert.Equal(1L, rows);
        await OneNoticePerRecipientAsync(fx, l.Org, RestatedNotice); // Developer (F1392, disclosed): one per recipient of the audience
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        await RecomputeJobAsync(l.Org);
        await NoticeJobAsync(l.Org);
        Assert.Equal(rows, await RestatementRowsAsync(fx, l.Org, l.A));
        Assert.DoesNotContain(await R12Rec.AuditSinceAsync(fx, l.Org, seq), r => r.StartsWith(StatusRestated + "|", StringComparison.Ordinal) || r.StartsWith(RecomputeCompleted + "|", StringComparison.Ordinal));
        _ = june;
    }

    [Fact] // RS audit: with refrigerant.status.restated refused the notice job writes no restatement row and no notification (one transaction); the next cycle writes both
    public async Task REF24_AC2_GivenFailingRestatedAudit_WhenNoticeJobRuns_ThenRolledBackThenRetried()
    {
        var (l, _, _) = await LateAsync("24fa");
        await R9Calc.WithAuditRefusedAsync(fx, l.Org, StatusRestated, async () =>
        {
            await Record.ExceptionAsync(() => NoticeJobAsync(l.Org));
            return 0;
        });
        Assert.Equal(0L, await RestatementRowsAsync(fx, l.Org));
        Assert.Equal(0L, await NotificationsOfAsync(fx, l.Org, RestatedNotice));
        await NoticeJobAsync(l.Org);
        Assert.True(await RestatementRowsAsync(fx, l.Org) >= 1, "the next cycle writes the restatement");
        await OneNoticePerRecipientAsync(fx, l.Org, RestatedNotice); // Developer (F1392, disclosed): one per recipient of the audience
    }

    [Fact] // REF-24-AC6: Bravo gets the unknown-id 404 on the series; an Alpha user without refrigerant.view gets 403; Dana gets 200 (NC1, NC2); a rule and an AI session cannot supersede a run (403 calculation_actor_not_allowed)
    public async Task REF24_AC6_GivenBravoNoViewAndNonPersons_WhenReadingOrSuperseding_ThenRefused()
    {
        var (l, june, _) = await LateAsync("24a6");
        var bravo = await BravoAsync(fx, "324a6");
        await SameNotFoundAsync(() => bravo.AdminA.GetAsync(ResultsPath(Guid.CreateVersion7())), () => bravo.AdminA.GetAsync(ResultsPath(l.A)), "Bravo reads the series");
        var blind = await WithVerbsAsync(fx, l.W, "Blind", [l.W.Plant1], "assets.view");
        Is(await blind.Client.GetAsync(ResultsPath(l.A)), HttpStatusCode.Forbidden, "no refrigerant.view");
        Assert.NotEmpty(await SeriesAsync(l.Dana, l.A)); // NC1
        var run = RunOf(await OneCurrentAsync(fx, l.Org, l.A, june, Annualized));
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai") })
        {
            var ex = await R12Rec.InvokeAsync(l.Org, kind, Guid.CreateVersion7(), source, "CalcRunService", "SupersedeAsync",
                new { inputs = new Dictionary<string, object?> { ["added_pounds"] = "1.0000" }, reason = "rule correction" }, [run]);
            Assert.True(Is403(ex, CalcActorNotAllowed), $"{kind}: refused: {R12Rec.Show(ex)}");
        }
    }
}
