using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3, REF-30 (red first, PARTIAL; RR12, RC3, F1330, F1331, F1333, H1, H4): the ref84.repair review-task clock starts from the
/// calculation event of the posting (start = the addition's occurred-at, never a work order date), on the exceedance record the locator answers
/// (T6), only for the 84.106 rule set (the event payload names calculation_name, rule_set and parameter_set_code); a start that cannot be made
/// leaves clocks.clock.start_refused (not_effective, no_record) and one admin notice without stopping the job; a recompute of the same root
/// never makes a second clock; the extension-request clock does not start on an exceedance (RC7, F1331); person-only; isolation; replay and
/// two workers.
/// </summary>
public sealed class RefrigerantR3Ref30Tests(TestDatabase fx)
{
    [Fact] // REF-30-AC1: an exceeding addition on 1 Mar; a leak work order opened 9 Mar; the starter: ref84.repair starts 1 Mar, due 31 Mar, its source run is the calculation, on the exceedance record; the order changes nothing
    public async Task REF30_AC1_GivenExceedingAddition_WhenStarterRuns_ThenRepairClockFromAdditionDate()
    {
        var (l, record) = await ExWorldAsync(fx, "30a1");
        var tx = TxId(await ExceedAsync(l, T(Date(3, 1))));
        var run = RunOf(await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized));
        Now = T(Date(3, 9), 9);
        _ = await OrderAsync(fx, l.W.X, title: "Leak repair CH-2");
        await StartJobAsync(l.Org, T(Date(3, 9), 10));
        var k = await OneClockAsync(fx, l.Org, Repair);
        Assert.Equal([Ds(Date(3, 1)), Ds(Date(3, 31)), "running"], [k.Start, k.Due, k.Status]);
        // H20 (Run 14 R4, disclosed edit): the posting creates the real exceedance record and starts the clock on it (H3, H4), not on the T6 stand-in
        _ = record;
        Assert.Equal((await R14R4.OneExAsync(fx, l.Org, l.A)).ToString(), k.Subject);
        Assert.Equal(run.ToString(), k.SourceRun);
        Assert.StartsWith("calc:" + run.ToString("D"), k.StartRef, StringComparison.Ordinal);
        Assert.Equal(1L, await ReviewTasksAsync(fx, l.Org, Repair));
        Assert.Equal(1L, await ClockAuditAsync(fx, l.Org, Started, k.Id));
    }

    [Fact] // REF-30-AC2: one appliance on 84.106 and one on 82.157 exceed on 1 Mar with only the 84 clock content: only the 84 appliance gets ref84.repair, the 82 event starts nothing and writes no error; both event payloads name rule_set, parameter_set_code and calculation_name (F1330)
    public async Task REF30_AC2_GivenTwoRuleSets_WhenStarterRuns_ThenOnly84Starts()
    {
        var (l, _) = await ExWorldAsync(fx, "30a2", approve: [SetCode("84_106", Comfort, "annualizing"), SetCode("82_157", Comfort, "annualizing"), SeasonalSet]);
        var a82 = await OtherApplianceAsync(fx, l, "CH-82 circuit 1", "rule_82_157");
        await StandInAsync(fx, l.W, a82);
        var t84 = TxId(await ExceedAsync(l, T(Date(3, 1))));
        var t82 = TxId(await ExceedAsync(l, T(Date(3, 1), 11), a82));
        await StartJobAsync(l.Org, T(Date(3, 2), 9));
        var clocks = await ClocksAsync(fx, l.Org);
        Assert.Single(clocks);
        Assert.Equal(Repair, clocks[0].Code);
        Assert.Equal(0L, await AuditAsync(fx, l.Org, StartRefused));
        var p84 = await EmittedTextAsync(fx, l.Org, RunOf(await OneCurrentAsync(fx, l.Org, l.A, t84, Annualized)));
        var p82 = await EmittedTextAsync(fx, l.Org, RunOf(await OneCurrentAsync(fx, l.Org, a82, t82, Annualized)));
        foreach (var (p, rule) in new[] { (p84, "84_106"), (p82, "82_157") })
        {
            Assert.Contains($"\"rule_set\": \"{rule}\"", p.Replace("\":\"", "\": \"", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Contains("parameter_set_code", p, StringComparison.Ordinal);
            Assert.Contains("\"calculation_name\"", p, StringComparison.Ordinal);
        }
    }

    [Fact] // REF-30-AC3 / REF-35-AC4: a start before the template's first effective date (set-up: version 1 from 1 Apr) and an exceedance with no record: no clock, clocks.clock.start_refused with reasons not_effective and no_record, one ref_clock_start_refused notice to the administrators; the job goes on (a later valid start in the same cycle)
    public async Task REF30_AC3_GivenNotEffectiveAndNoRecord_WhenStarterRuns_ThenRefusedTracedJobContinues()
    {
        var (l, _) = await ExWorldAsync(fx, "30a3");
        await VersionFromSqlAsync(fx, l.Org, Repair, 1, Date(4, 1)); // set-up: the template's version 1 takes effect 1 Apr (the entry's 2026-01-01 boundary)
        var orphan = await OtherApplianceAsync(fx, l, "CH-77 circuit 1");
        var valid = await OtherApplianceAsync(fx, l, "CH-78 circuit 1");
        await StandInAsync(fx, l.W, valid);
        await ExceedAsync(l, T(Date(3, 15)));           // before the effective date
        await ExceedAsync(l, T(Date(4, 10)), orphan);   // no exceedance record
        await ExceedAsync(l, T(Date(4, 11)), valid);    // a later valid start in the same cycle
        // QA H18 (disclosed set-up fix): these R3 job services swap the locator for the T6 proxy, which answers registered stand-ins only, so the
        // orphan's REAL R4 record (created by the 10 Apr posting) was invisible to the starter and it wrote no_record (not a product fault: the
        // production locator is ExceedanceRecordLocator). The orphan's R4 record is registered with the proxy, as the real locator would answer
        LocatorProxy.Records[orphan] = await R14R4.OneExAsync(fx, l.Org, orphan);
        await StartJobAsync(l.Org, T(Date(4, 12), 9));
        // H20 (Run 14 R4, disclosed edit): from R4 a person's exceeding post creates the exceedance record (H3), so the orphan of the 10 Apr post has
        // its own record and clock: no_record no longer arises from a post; the not_effective refusal and the later valid start stay asserted
        var refusals = await AuditTextAsync(fx, l.Org, StartRefused);
        var refusedRows = await AuditAsync(fx, l.Org, StartRefused);
        Assert.True(refusedRows == 1L, $"one start_refused row, found {refusedRows}: {refusals}"); // QA H18: same assertion, the rows in the message
        Assert.Contains("not_effective", refusals, StringComparison.Ordinal);
        Assert.Contains(Repair, refusals, StringComparison.Ordinal);
        Assert.True(await NoticesToAsync(fx, l.Org, StartRefusedNotice, l.W.DanaId) >= 1, "the administrators are told (ref_clock_start_refused)");
        var clocks = await ClocksAsync(fx, l.Org);
        Assert.Equal([Ds(Date(4, 10)), Ds(Date(4, 11))], clocks.Select(k => k.Start).Order().ToArray());
        await StartJobAsync(l.Org, T(Date(4, 13), 9));
        Assert.Equal(1L, await AuditAsync(fx, l.Org, StartRefused)); // written once
        _ = orphan;
    }

    [Fact] // REF-30-AC4: a late entry supersedes the exceeding run with another exceeding run of the same root: the start key calc:<root>:limit_exceeded exists, no second clock or task; the clock notes the restated run
    public async Task REF30_AC4_GivenRecomputeOfSameRoot_WhenStarterRunsAgain_ThenOneClock()
    {
        var (l, _) = await ExWorldAsync(fx, "30a4");
        var tx = TxId(await ExceedAsync(l, T(Date(3, 1))));
        await StartJobAsync(l.Org, T(Date(3, 2), 9));
        var k = await OneClockAsync(fx, l.Org, Repair);
        Now = T(Date(3, 5), 9);
        await PostAsync(l.Dana, AddBody(l.A, l.Type, "1.0000", T(Date(2, 20)), lateReason: "Found on the paper log"));
        await RecomputeJobAsync(l.Org);
        var cur = await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized);
        Assert.Equal("exceeds", cur[2]);
        Assert.NotEqual(k.SourceRun, cur[8]);
        await StartJobAsync(l.Org, T(Date(3, 6), 9));
        Assert.Single(await ClocksAsync(fx, l.Org));
        Assert.Equal(1L, await ReviewTasksAsync(fx, l.Org, Repair));
        var again = await OneClockAsync(fx, l.Org, Repair);
        Assert.True(again.Explanation.Contains(cur[8], StringComparison.Ordinal) || await ClockAuditAsync(fx, l.Org, Retargeted, k.Id) >= 1,
            "the clock records the restated run (explanation line or workorders.clock.retargeted)");
    }

    [Fact] // RC7 / F1331: an exceedance starts the repair clock and NOT ref84.extension_request (started by hook when a request record is created, R4)
    public async Task F1331_GivenExceedance_WhenStarterRuns_ThenNoExtensionRequestClock()
    {
        var (l, _) = await ExWorldAsync(fx, "3f1331");
        await ExceedAsync(l, T(Date(3, 1)));
        await StartJobAsync(l.Org, T(Date(3, 2), 9));
        Assert.Equal([Repair], (await ClocksAsync(fx, l.Org)).Select(k => k.Code).Distinct().ToList());
    }

    [Fact] // REF-30-AC5: a rule, an AI session and an import cannot post the transaction (no event row); a technician without refrigerant.create is 403; a manual start of ref84.repair is refused for the technician (clocks.administer missing) and for a rule; Luis (refrigerant.create) gets 201 (NC1, NC2)
    public async Task REF30_AC5_GivenNonPersonsAndTechnician_WhenPostingOrStarting_ThenRefused()
    {
        var (l, _) = await ExWorldAsync(fx, "30a5");
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai"), (ActorKind.SystemJob, "import_batch") })
        {
            var ex = await R12Rec.InvokeAsync(l.Org, kind, Guid.CreateVersion7(), source, "RefrigerantTransactionService", "PostAsync", AddBody(l.A, l.Type, "12.0000", T(Date(3, 1))));
            Assert.True(Is403(ex), $"{kind}: refused: {R12Rec.Show(ex)}");
        }

        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'calculations.event.emitted'"));
        var noCreate = await WithVerbsAsync(fx, l.W, "Nora", [l.W.Plant1], "refrigerant.view", "assets.view", "work_orders.view", "work_orders.create");
        Is(await PostAtAsync(noCreate.Client, AddBody(l.A, l.Type, "12.0000", T(Date(3, 1)))), HttpStatusCode.Forbidden, "no refrigerant.create");
        var tid = await TemplateIdAsync(fx, l.Org, Repair);
        var wo = await OrderAsync(fx, l.W.X);
        Is(await R1b.StartClockAsync(noCreate.Client, wo, tid, T(Date(3, 1))), HttpStatusCode.Forbidden, "a manual start without clocks.administer");
        var rule = await R12Rec.InvokeAsync(l.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "DeadlineClocks", "StartAsync",
            new { templateId = tid, startAt = T(Date(3, 1)) }, [wo]);
        Assert.True(rule is not null, "a rule cannot start a regulated clock by hand: " + R12Rec.Show(rule));
        var luis = await TomasAsync(fx, l.W, "Luis");
        Is(await PostAtAsync(luis.Client, AddBody(l.A, l.Type, "12.0000", T(Date(3, 2)))), HttpStatusCode.Created, "NC1/NC2: Luis posts");
    }

    [Fact] // REF-30-AC6: Bravo reading the appliance clocks panel and the clock instance gets the unknown-id 404 body; Bravo's own list is unaffected
    public async Task REF30_AC6_GivenBravo_WhenReadingAlphaClocks_ThenSame404()
    {
        var (l, _) = await ExWorldAsync(fx, "30a6");
        await ExceedAsync(l, T(Date(3, 1)));
        await StartJobAsync(l.Org, T(Date(3, 2), 9));
        var k = await OneClockAsync(fx, l.Org, Repair);
        var bravo = await BravoWorldAsync(fx, "30a6");
        await SameNotFoundAsync(() => bravo.Dana.GetAsync(ClocksPath(Guid.CreateVersion7())), () => bravo.Dana.GetAsync(ClocksPath(l.A)), "Bravo reads the clocks panel");
        await SameNotFoundAsync(() => bravo.Dana.GetAsync($"{Instances}/{Guid.CreateVersion7()}"), () => bravo.Dana.GetAsync($"{Instances}/{k.Id}"), "Bravo reads the clock");
        Assert.DoesNotContain(await InstancesAsync(bravo.Dana), i => R9Calc.G(i, "id") == k.Id);
        Assert.NotEmpty(PanelItems(await PanelAsync(l.Dana, l.A))); // NC1
    }

    [Fact] // REF-30-AC7: the post replayed five times and the starter on two workers at once: one run, one event row, one clock; the second worker's unique conflict counts as done (one started row)
    public async Task REF30_AC7_GivenReplayAndTwoWorkers_WhenDone_ThenOneOfEach()
    {
        var (l, _) = await ExWorldAsync(fx, "30a7");
        var op = Guid.NewGuid().ToString();
        var body = AddBody(l.A, l.Type, "12.0000", T(Date(3, 1)));
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, body, op), "first"));
        for (var i = 0; i < 4; i++) Is(await PostAsync(l.Dana, body, op), HttpStatusCode.OK, "replay");
        var run = RunOf(await OneCurrentAsync(fx, l.Org, l.A, tx, Annualized));
        Assert.Equal(1L, await EmittedRowsAsync(fx, l.Org, run));
        await StartJobAsync(l.Org, T(Date(3, 2), 9), times: 2);
        var k = await OneClockAsync(fx, l.Org, Repair);
        Assert.Equal(1L, await ClockAuditAsync(fx, l.Org, Started, k.Id));
        Assert.Equal(1L, await ReviewTasksAsync(fx, l.Org, Repair));
    }
}
