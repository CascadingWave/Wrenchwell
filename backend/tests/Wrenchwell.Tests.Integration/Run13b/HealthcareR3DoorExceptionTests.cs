using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R3, HCF-32 (door exception report: one registered read-only source pack_door_exceptions; kinds prohibited_hardware from the HCF-30
/// evaluator, no_check_in_interval only when the licensee's interval exists, failed_check_open_order while the follow-up is not closed; an
/// interval_not_set row when the setting is missing so nothing is hidden). Red first: the report, its source and the setting do not exist.
/// Time runs on the ONE mutable clock: rounds are recorded on their day (Now), the report is read later (Now), so the ages are real.
/// CONTRACT: K6 of HR3 (GET /reports/hcf.door_exceptions/rows?siteId=: items with assetId and exceptionKinds; export.csv header carries the
/// applicability notice; a foreign or unknown site answers the same 404).
/// CONTRACT: "closed" for kind (c) is the follow-up order in status closed (the end state of the closeout); the set-up moves it there by SQL
/// (never asserted), as Run 9 R6 CloseBySqlAsync does.
/// </summary>
public sealed class HealthcareR3DoorExceptionTests(TestDatabase fx)
{
    private sealed record Doors(W W, Guid D114, Guid D120, Guid D121, Guid D122, Guid FollowUp);

    private async Task RoundAsync(W w, Guid door, bool latchingPass = true, bool rollerPass = true, string? failNote = "Latch does not engage (synthetic)")
    {
        var wo = await OrderWithAsync(fx, w, door, await LocationOfAsync(fx, w, door), await PackTemplateAsync(fx, w, DoorRound));
        await R4aQa.RecordOkAsync(w.Dana, wo, await StepOfAsync(fx, w, wo, DoorRound, "positive_latching_hardware_present"), latchingPass ? "passed" : "failed",
            note: latchingPass ? null : failNote);
        await R4aQa.RecordOkAsync(w.Dana, wo, await StepOfAsync(fx, w, wo, DoorRound, "no_roller_latch"), rollerPass ? "passed" : "failed", note: rollerPass ? null : failNote);
    }

    /// <summary>D-114 corridor + roller latch (checked today), D-120 flagged with a round 45 days ago, D-121 flagged with a failed latching item 6 days ago (follow-up open), D-122 flagged and checked today.</summary>
    private async Task<Doors> DoorsAsync(string key, bool interval = true)
    {
        var w = await WorldAsync(fx, key, At(3, 2, 9));
        var d114 = await DoorIdAsync(fx, w, "D-114");
        var d120 = await DoorIdAsync(fx, w, "D-120");
        var d121 = await DoorIdAsync(fx, w, "D-121");
        var d122 = await DoorIdAsync(fx, w, "D-122");
        foreach (var d in new[] { d114, d120, d121, d122 }) await FlagOkAsync(w.Dana, d, Corridor);
        await R9Calc.OkAsync(await SetHardwareAsync(w, w.Dana, d114, RollerLatch), "D-114 roller latch");
        Now = At(3, 2, 10);
        await RoundAsync(w, d120);
        Now = At(4, 10, 10);
        var wo = await OrderWithAsync(fx, w, d121, await LocationOfAsync(fx, w, d121), await PackTemplateAsync(fx, w, DoorRound));
        var latching = await StepOfAsync(fx, w, wo, DoorRound, "positive_latching_hardware_present");
        await R4aQa.RecordOkAsync(w.Dana, wo, latching, "failed", note: "Latch does not engage (synthetic)");
        await R4aQa.RecordOkAsync(w.Dana, wo, await StepOfAsync(fx, w, wo, DoorRound, "no_roller_latch"), "passed");
        var followUp = await R4aQa.FollowUpOkAsync(w.Dana, wo, latching);
        Now = At(4, 16, 8);
        await RoundAsync(w, d114);
        await RoundAsync(w, d122);
        if (interval) await SettingOkAsync(w, IntervalKey, 30, reason: "Our door program, section 2 (synthetic)");
        Now = At(4, 16, 9);
        return new Doors(w, d114, d120, d121, d122, followUp);
    }

    [Fact] // HCF-32-AC1: D-114 (roller latch), D-120 (last round 45 days ago, interval 30) and D-121 (failed latching item, follow-up open) each appear once with exactly their kind; healthy D-122 is absent
    public async Task HCF32_AC1_GivenThreeKinds_WhenReportRuns_ThenOneRowEachHealthyAbsent()
    {
        var d = await DoorsAsync("32a1");
        var rows = await DoorRowsAsync(d.W.Dana, d.W.Plant1);
        Assert.Equal(new[] { KindProhibited }, Kinds(Assert.Single(RowsOf(rows, d.D114))));
        Assert.Equal(new[] { KindNoCheck }, Kinds(Assert.Single(RowsOf(rows, d.D120))));
        var r121 = Assert.Single(RowsOf(rows, d.D121));
        Assert.Equal(new[] { KindFailedOpen }, Kinds(r121));
        Assert.Equal(d.FollowUp.ToString(), R9Calc.S(r121, "openFollowupWorkOrderId") ?? R9Calc.S(r121, "openFollowUpWorkOrderId"));
        Assert.Empty(RowsOf(rows, d.D122));
        Assert.DoesNotContain(rows, r => Kinds(r).Contains(KindIntervalNotSet));
        Assert.Equal("30", R9Calc.S(Assert.Single(RowsOf(rows, d.D120)), "intervalDays"));
    }

    [Fact] // HCF-32-AC1 (one row per door with all its kinds): a roller-latch door with no round at all and the interval set carries both prohibited_hardware and no_check_in_interval on one row
    public async Task HCF32_AC1_GivenTwoKindsOnOneDoor_ThenOneRowBothKinds()
    {
        var w = await WorldAsync(fx, "32a1b", At(4, 16, 8));
        var d = await DoorIdAsync(fx, w, "D-130");
        await FlagOkAsync(w.Dana, d, Flammable);
        await R9Calc.OkAsync(await SetHardwareAsync(w, w.Dana, d, RollerLatch), "roller latch");
        await SettingOkAsync(w, IntervalKey, 30, reason: "Our door program, section 2 (synthetic)");
        var row = Assert.Single(RowsOf(await DoorRowsAsync(w.Dana, w.Plant1), d));
        Assert.Equal(new[] { KindNoCheck, KindProhibited }, Kinds(row));
    }

    [Fact] // HCF-32-AC2 (negative): without hcf.door.check_interval_days no no_check_in_interval kind is derived and one interval_not_set row appears; the other kinds still show
    public async Task HCF32_AC2_GivenNoInterval_WhenReportRuns_ThenIntervalNotSetRow()
    {
        var d = await DoorsAsync("32a2", interval: false);
        var rows = await DoorRowsAsync(d.W.Dana, d.W.Plant1);
        Assert.Single(rows, r => Kinds(r).Contains(KindIntervalNotSet) || R9Calc.S(r, "code") == KindIntervalNotSet);
        Assert.DoesNotContain(rows, r => Kinds(r).Contains(KindNoCheck));
        Assert.Contains(KindProhibited, Kinds(Assert.Single(RowsOf(rows, d.D114))));
        Assert.Contains(KindFailedOpen, Kinds(Assert.Single(RowsOf(rows, d.D121))));
    }

    [Fact] // HCF-32-AC3: once D-121's follow-up order is closed, the report no longer shows kind failed_check_open_order for it
    public async Task HCF32_AC3_GivenFollowUpClosed_WhenReRun_ThenKindGone()
    {
        var d = await DoorsAsync("32a3");
        Assert.Contains(KindFailedOpen, Kinds(Assert.Single(RowsOf(await DoorRowsAsync(d.W.Dana, d.W.Plant1), d.D121))));
        await R6Q.CloseBySqlAsync(fx, d.FollowUp);
        Assert.Empty(RowsOf(await DoorRowsAsync(d.W.Dana, d.W.Plant1), d.D121));
    }

    [Fact] // HCF-32-AC4 (wording): the export header carries the applicability notice and none of compliant, compliance status or score; the report name carries the tag
    public async Task HCF32_AC4_GivenExport_WhenRead_ThenNoticeNoVerdict()
    {
        var d = await DoorsAsync("32a4w");
        var res = await d.W.Dana.GetAsync($"{HR1.Reports}/{DoorReport}/export.csv?siteId={d.W.Plant1}");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"export answers 2xx: {(int)res.StatusCode} {text}");
        var header = string.Join("\n", text.Split('\n').Take(6));
        Assert.Contains("applicability notice", header, StringComparison.OrdinalIgnoreCase);
        foreach (var bad in new[] { "compliant", "compliance status", "score" }) Assert.DoesNotContain(bad, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(d.D114.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(NoticeTag, (string?)Item(Root(), "report_definitions", DoorReport)["name"] ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // HCF-32-AC4 (cross-org): Nadia's run shows no Alpha door; Nadia asking for Alpha's site answers the unknown-site 404; NC1 Dana sees D-114; NC2 Nadia sees her own flagged roller-latch door
    public async Task HCF32_AC4_GivenBravo_WhenRunning_ThenOwnRowsOnly()
    {
        var d = await DoorsAsync("32a4x");
        var b = await BravoWorldAsync(fx, "32a4x");
        var own = await DoorIdAsync(fx, b, "D-B14");
        await FlagOkAsync(b.Dana, own, Corridor);
        await R9Calc.OkAsync(await SetHardwareAsync(b, b.Dana, own, RollerLatch), "Bravo roller latch");
        var bravoRows = await DoorRowsAsync(b.Dana, b.Plant1);
        Assert.Single(RowsOf(bravoRows, own)); // NC2
        foreach (var alpha in new[] { d.D114, d.D120, d.D121 }) Assert.Empty(RowsOf(bravoRows, alpha));
        var unknown = await b.Dana.GetAsync(ReportPath(DoorReport, Guid.CreateVersion7()));
        var foreign = await b.Dana.GetAsync(ReportPath(DoorReport, d.W.Plant1));
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(await NotFoundAsync(unknown, "unknown site"), await NotFoundAsync(foreign, "Alpha's site"));
        var noSite = await R9Calc.OkAsync(await b.Dana.GetAsync(ReportPath(DoorReport, null)), "Nadia without a site filter");
        Assert.DoesNotContain(d.D114.ToString(), noSite.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Single(RowsOf(await DoorRowsAsync(d.W.Dana, d.W.Plant1), d.D114)); // NC1
    }

    [Fact] // HCF-32 (site scope): Lena (administrator of Plant 2 only) asking for Plant 1 answers the unknown-site 404
    public async Task HCF32_GivenOtherSiteCaller_WhenAskingForPlant1_Then404()
    {
        var d = await DoorsAsync("32site");
        await SameNotFoundAsync(() => d.W.Lena.GetAsync(ReportPath(DoorReport, Guid.CreateVersion7())), () => d.W.Lena.GetAsync(ReportPath(DoorReport, d.W.Plant1)), "Lena asks for Plant 1");
    }
}
