using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5 (RS isolation and atomicity; spec 8, 9 isolation and concurrency rows): R5 adds no tenant table, so isolation is per endpoint and
/// per record type. Bravo's administrator and a Plant 2-only coordinator get the unknown-id 404 body on every new route of Alpha's Plant 1
/// appliance (inspection schedule, ALD alert resolve, chronic leakers list and run, eligible signers, retire blockers) and on reading, signing
/// and packaging Alpha's R5 records; each paired with NC1_ (Alpha's own person, 200) and NC2_ (Bravo on its own appliance, 200). Every new
/// write path audits in its own unit: with its event refused the write leaves nothing (failing-audit rollback: start sign and flag, leak
/// inspection sign and PM cycle, chronic batch and its runs, alert resolve and its clock). Dates per R14R5 V1.
/// </summary>
public sealed class RefrigerantR5IsolationTests(TestDatabase fx)
{
    [Fact] // spec 8 RS isolation: the six new routes answer Bravo and the Plant 2-only coordinator with the unknown-id 404 body; NC1 Alpha's coordinator reads 200, NC2 Bravo reads its own appliance 200
    public async Task ISO_GivenOtherOrgAndSite_WhenNewRoutes_ThenSame404WithControls()
    {
        var s = await SchedWorldAsync(fx, "iso5a", alsoPlant2: true);
        // QA H23 (disclosed world fix, probe evidence 2026-11-25): Bravo's world resets the mutable clock to its own base date (2 Jan), which is before
        // Ravi's role assignment (24 Mar), so Ravi then held no permission at all and met the route's generic 403; Bravo is built first and the
        // clock restored before Ravi is created (the route and the service were right: Ravi gets the unknown 404 when his grants are in force)
        var keep = Now;
        var bravo = await LeakWorldAsync(fx, "5iso5ab");
        Now = keep;
        // F1436 (Developer decision, disclosed test alignment): the cross-site coordinator is created without release_schedule so the route admits him and the service answers the unknown 404
        var ravi = await CoordAsync(fx, s.L, "RaviR5", release: false, site: s.L.W.Plant2);
        var y = Date(1, 1).Year;
        foreach (var (who, c) in new[] { ("Bravo", bravo.Dana), ("Ravi", ravi.Client) })
        {
            await SameNotFoundAsync(() => c.GetAsync(SchedulePath(Guid.CreateVersion7())), () => c.GetAsync(SchedulePath(s.A)), $"{who} reads the inspection schedule");
            await SameNotFoundAsync(() => ResolveAsync(c, Guid.CreateVersion7(), "calculated"), () => ResolveAsync(c, s.Ex, "calculated"), $"{who} resolves an Alpha record as an alert");
            await SameNotFoundAsync(() => c.GetAsync(BlockersPath(Guid.CreateVersion7())), () => c.GetAsync(BlockersPath(s.A)), $"{who} reads the retire blockers");
            await SameNotFoundAsync(() => c.GetAsync($"{Chronic}?siteId={Guid.CreateVersion7()}&year={y}"), () => c.GetAsync($"{Chronic}?siteId={s.L.W.Plant1}&year={y}"), $"{who} lists Alpha's chronic leakers");
            await SameNotFoundAsync(() => ChronicRunAsync(c, Guid.CreateVersion7(), y - 1), () => ChronicRunAsync(c, s.L.W.Plant1, y - 1), $"{who} runs Alpha's chronic batch");
            await SameNotFoundAsync(() => c.GetAsync(EligiblePath(PlanType, Guid.CreateVersion7())), () => c.GetAsync(EligiblePath(PlanType, s.L.W.Plant1)), $"{who} lists Alpha's eligible signers");
        }

        var coord = await CoordAsync(fx, s.L);
        await ScheduleReadAsync(coord.Client, s.A); // NC1
        await R9Calc.OkAsync(await coord.Client.GetAsync(BlockersPath(s.A)), "NC1: Alpha's coordinator reads the blockers");
        await R9Calc.OkAsync(await coord.Client.GetAsync(EligiblePath(PlanType, s.L.W.Plant1)), "NC1: Alpha's coordinator lists the eligible signers");
        await R9Calc.OkAsync(await coord.Client.GetAsync($"{Chronic}?siteId={s.L.W.Plant1}&year={y}"), "NC1: Alpha's coordinator lists the chronic leakers");
        await ScheduleReadAsync(bravo.Dana, bravo.A); // NC2
        await R9Calc.OkAsync(await bravo.Dana.GetAsync(BlockersPath(bravo.A)), "NC2: Bravo reads its own blockers");
    }

    [Fact] // spec 8 RS isolation per record type: Bravo cannot read, sign or package Alpha's signed start record or its draft release (same 404 body as a missing id); NC1 Alpha reads 200; NC2 Bravo reads its own R5 record 200
    public async Task ISO_GivenAlphaRecords_WhenBravoReadsSignsPackages_ThenSame404()
    {
        var s = await SchedWorldAsync(fx, "iso5b");
        var coord = await CoordAsync(fx, s.L);
        var start = await StartedAsync(fx, s, coord, Annual, Date(3, 26));
        var release = R9Calc.Id(await R12Rec.CreatedAsync(await NewReleaseAsync(coord.Client, s, start), "a release draft"));
        var b = await SchedWorldAsync(fx, "iso5bb");
        var bCoord = await CoordAsync(fx, b.L, "BravoCoord");
        foreach (var rec in new[] { start, release })
        {
            await SameNotFoundAsync(() => b.L.Dana.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => b.L.Dana.GetAsync($"{R2Pack.PackRecords}/{rec}"), "Bravo reads an Alpha R5 record");
            await SameNotFoundAsync(() => SignRecAsync(fx, bCoord, Guid.CreateVersion7()), () => SignRecAsync(fx, bCoord, rec), "Bravo signs an Alpha R5 record");
            await SameNotFoundAsync(() => PackageAsync(b.L.Dana, Guid.CreateVersion7()), () => PackageAsync(b.L.Dana, rec), "Bravo packages an Alpha R5 record");
        }

        Assert.Equal("draft", await StatusOfAsync(fx, s.Org, release));
        await R2Pack.GetAsync(coord.Client, start); // NC1
        var bStart = await StartedAsync(fx, b, bCoord, Annual, Date(3, 26));
        await R2Pack.GetAsync(b.L.Dana, bStart); // NC2
    }

    [Fact] // RS audit / REF-48-AC8: the start signature with records.inspectionschedule.started refused leaves the record draft, no flag, no activated instance, no effect row; it signs cleanly once the refusal is gone
    public async Task RS_FailingAudit_GivenStartSign_WhenStartedEventRefused_ThenNothingWritten()
    {
        var s = await SchedWorldAsync(fx, "iso5c");
        var coord = await CoordAsync(fx, s.L);
        Now = T(Date(3, 26), 9);
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await NewStartAsync(coord.Client, s, Annual), "the start draft"));
        var res = await R9Calc.WithAuditRefusedAsync(fx, s.Org, ScheduleStarted, () => SignRecAsync(fx, coord, rec));
        Assert.False(res.IsSuccessStatusCode, $"the signature fails with its started row: {(int)res.StatusCode}");
        Assert.Equal(0L, await LockedAsync(fx, s.Org, rec));
        Assert.Equal(0L, await FlagRowsAsync(fx, s.Org, s.A, FlagAnnual));
        Assert.DoesNotContain(await BandInstancesAsync(fx, s.Org, s.A, Annual), i => i.State != "retired");
        Assert.Equal(0L, await AuditNamingAsync5(fx, s.Org, EffectApplied, rec));
        await SignRecOkAsync(fx, coord, rec, 1, "the start signs once the audit writer works");
        Assert.Equal(1L, await LiveFlagAsync(fx, s.Org, s.A, FlagAnnual));
    }

    [Fact] // RS audit / REF-49-AC4: a leak inspection signature with scheduling.pmcycle.completed_by_record refused leaves the record draft and the cycle uncompleted
    public async Task RS_FailingAudit_GivenInspectionSign_WhenCycleEventRefused_ThenDraftAndCycleOpen()
    {
        var s = await SchedWorldAsync(fx, "iso5d");
        var coord = await CoordAsync(fx, s.L);
        await StartedAsync(fx, s, coord, Annual, Date(3, 26));
        var inst = await LiveInstanceAsync(fx, s.Org, s.A, Annual);
        var tanya = await TanyaAsync(fx, s.L);
        Now = T(Date(6, 4), 15);
        var rec = await InspectionDraftAsync(tanya.Client, s.L.W.Plant1, s.A, tanya.Id, Date(6, 4));
        var res = await R9Calc.WithAuditRefusedAsync(fx, s.Org, CycleCompletedByRecord, () => SignRecAsync(fx, tanya, rec));
        Assert.False(res.IsSuccessStatusCode, $"the signature fails with its completion row: {(int)res.StatusCode}");
        Assert.Equal("draft", await StatusOfAsync(fx, s.Org, rec));
        Assert.Equal(0L, await CompletedCyclesAsync(fx, s.Org, inst.Id));
        Assert.Equal(inst.Next, (await LiveInstanceAsync(fx, s.Org, s.A, Annual)).Next);
    }

    [Fact] // RS audit / REF-55: the person-run chronic batch with calculations.chronicleaker.batch_run refused stores no run and no statement draft
    public async Task RS_FailingAudit_GivenChronicBatch_WhenBatchEventRefused_ThenNoRunNoStatement()
    {
        var l = await LeakWorldAsync(fx, "5iso5e");
        await AddOkAsync(l, Date(2, 1), "130.0000");
        var coord = await CoordAsync(fx, l);
        Now = T(Date(1, 5, 1), 9);
        var runs = await RunCountAsync(fx, l.Org, l.A);
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.Org, ChronicBatchRun, () => ChronicRunAsync(coord.Client, l.W.Plant1, Date(1, 1).Year));
        Assert.False(res.IsSuccessStatusCode, $"the batch fails with its batch_run row: {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_run WHERE calculation_name = @c", ("c", ChronicCalc)));
        Assert.Equal(runs, await RunCountAsync(fx, l.Org, l.A));
        Assert.Equal(0L, await RecCountAsync(fx, l.Org, StatementType));
    }

    [Fact] // spec 9 concurrency / REF-48-AC8: two coordinators sign two start records for the same follow-up entry at the same moment: one wins, the other is 409 schedule_already_active; one flag, one live instance
    public async Task CON_GivenTwoStartsForOneFollowUp_WhenSignedTogether_ThenOneWins()
    {
        var s = await SchedWorldAsync(fx, "iso5f");
        var a = await CoordAsync(fx, s.L, "CoordA");
        var b = await CoordAsync(fx, s.L, "CoordB");
        Now = T(Date(3, 26), 9);
        // F1429 (Developer decision, disclosed test alignment): the start key is unique at insert, so the race is decided at create: one 201,
        // the other 409 schedule_already_active, exactly one draft; the winner signs and one flag and one live instance follow
        var both = await Task.WhenAll(NewStartAsync(a.Client, s, Annual), NewStartAsync(b.Client, s, Annual));
        Assert.Single(both, x => x.IsSuccessStatusCode);
        var loser = both.Single(x => !x.IsSuccessStatusCode);
        await IsCodeAsync(loser, 409, ScheduleActive, "the second create for the same follow-up entry");
        Assert.Equal(1L, await RecCountAsync(fx, s.Org, StartType, s.A));
        var won = R9Calc.Id(await R12Rec.CreatedAsync(both.Single(x => x.IsSuccessStatusCode), "the winning draft"));
        await SignRecOkAsync(fx, both[0].IsSuccessStatusCode ? a : b, won, 1, "the winner signs");
        Assert.Equal(1L, await LiveFlagAsync(fx, s.Org, s.A, FlagAnnual));
        _ = await LiveInstanceAsync(fx, s.Org, s.A, Annual);
    }
}
