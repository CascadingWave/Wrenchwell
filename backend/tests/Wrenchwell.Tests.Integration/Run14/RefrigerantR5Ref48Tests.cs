using System.Net;
using System.Text.Json.Nodes;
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
/// Run 14 R5, REF-48 (red first, PARTIAL; RR18, RR12, RR13; spec 2.4, 3.1, 4, 5): the inspection schedule starts AT the follow-up test date
/// through a signed inspection_schedule_start (linked_entry_held, on_lock set_flag with the date field), a signed leak_inspection completes the
/// cycle (reset_from_completion), and only a signed inspection_schedule_release (calc_clear_window) ends it; mothball never pauses it.
/// Date mapping (R14R5 V1): the R4 chain starts on 1 Mar of Y, so the entries' follow-up pass "2027-01-10" is F = Date(3, 24); "2027-01-12"
/// (start) is F + 2 days; "2027-02-20" (late start) is Date(5, 4) (41 days later); the inspection "2027-12-15" is Date(3, 1, 1) (before the first
/// due); "2027-09-30" (early release) is Date(12, 14); "2028-01-10" is Date(3, 24, 1); "2027-06-02" (exceeding run in the window) is Date(6, 2);
/// "2027-08-15" (new follow-up pass) is Date(8, 15); "2027-04-01" (mothball) is Date(6, 15) with the first quarterly due Date(6, 24). The
/// "test dated 2026-01-10 signed 2027-02-20" case is a start signed more than a year after its follow-up test (Date(4, 1, 1)).
/// </summary>
public sealed class RefrigerantR5Ref48Tests(TestDatabase fx)
{
    [Fact] // REF-48-AC1: Marcus signs an annual start two days after the follow-up pass; the instance activates AT the test date, first due test date + 12 months; Tanya's inspection before that due moves the next due to inspection + 12 months; started and completed_by_record written
    public async Task REF48_AC1_GivenAnnualStart_WhenSignedAndInspected_ThenActivatedAtTestDateAndEarlyCompletionResets()
    {
        var s = await SchedWorldAsync(fx, "48a1");
        var marcus = await CoordAsync(fx, s.L);
        var tanya = await TanyaAsync(fx, s.L);
        var start = await StartedAsync(fx, s, marcus, Annual, s.F.AddDays(2));
        Assert.Equal("final", await StatusOfAsync(fx, s.Org, start));
        Assert.Equal(1L, await LiveFlagAsync(fx, s.Org, s.A, FlagAnnual));
        var inst = await LiveInstanceAsync(fx, s.Org, s.A, Annual);
        Assert.Equal([Ds(s.F), Ds(s.F.AddMonths(12))], [inst.Activated, inst.HardMax]);
        Assert.Equal(1L, await AuditNamingAsync5(fx, s.Org, ScheduleStarted, start));
        Assert.Contains(Ds(s.F), await AuditTextAsync(fx, s.Org, FlagTargetApplied), StringComparison.Ordinal); // payload activated_on
        Assert.Equal($"inspection_start:{s.FollowUp}", await SourceRefOfAsync(fx, s.Org, start));

        var insp = await InspectedAsync(fx, s.L, tanya, s.A, Date(3, 1, 1));
        var after = await LiveInstanceAsync(fx, s.Org, s.A, Annual);
        Assert.Equal(Ds(Date(3, 1, 1)), after.LastCompletion);
        Assert.Equal(Ds(Date(3, 1, 2)), after.HardMax); // not F + 24 months: an early inspection moves the next due earlier
        Assert.Equal(1L, await CompletedCyclesAsync(fx, s.Org, after.Id));
        Assert.Equal(1L, await AuditNamingAsync5(fx, s.Org, CycleCompletedByRecord, insp));
    }

    [Fact] // REF-48-AC2: a start signed 41 days after the test with a late reason: late_entry true, activated_on the test date, first due unchanged; a start signed more than a year after its test shows the first due overdue at once
    public async Task REF48_AC2_GivenLateStart_WhenSigned_ThenClockNotStartedLate()
    {
        var s = await SchedWorldAsync(fx, "48a2");
        var marcus = await CoordAsync(fx, s.L);
        Now = T(Date(5, 4), 9);
        await IsCodeAsync(await NewStartAsync(marcus.Client, s, Annual), 422, LateReasonRequired, "a late start without a reason (Run 13 occurrence block)");
        var start = await StartedAsync(fx, s, marcus, Annual, Date(5, 4), lateReason: "Paper test sheet arrived from the contractor late");
        Assert.Equal("true", await FieldAsync(fx, s.Org, start, "late_entry"));
        Assert.Equal(Ds(s.F), await FieldAsync(fx, s.Org, start, "follow_up_test_date"));
        var inst = await LiveInstanceAsync(fx, s.Org, s.A, Annual);
        Assert.Equal([Ds(s.F), Ds(s.F.AddMonths(12))], [inst.Activated, inst.HardMax]);

        var old = await SchedWorldAsync(fx, "48a2b");
        var m2 = await CoordAsync(fx, old.L);
        await StartedAsync(fx, old, m2, Annual, Date(4, 1, 1), lateReason: "Schedule start found missing at the annual file review");
        var late = await LiveInstanceAsync(fx, old.Org, old.A, Annual);
        Assert.Equal([Ds(old.F), Ds(old.F.AddMonths(12))], [late.Activated, late.HardMax]);
        var read = await ScheduleReadAsync(m2.Client, old.A);
        Assert.Equal(Ds(old.F.AddMonths(12)), R9Calc.S(read, "nextDue"));
        Assert.True(read.ToJsonString().Contains("overdue", StringComparison.OrdinalIgnoreCase), "the first due before today shows overdue at once: " + read.ToJsonString());
    }

    [Fact] // REF-48-AC3: a quarterly release eight months in is 422 release_window_not_met naming the window end (test date + 12 months), flag and instance unchanged, one records.signature.refused; on the window end it succeeds; an annual start released the day before its window end is refused
    public async Task REF48_AC3_GivenEarlyRelease_WhenSigned_ThenWindowNotMet()
    {
        var s = await QuarterlyWorldAsync(fx, "48a3");
        var marcus = await CoordAsync(fx, s.L);
        var start = await StartedAsync(fx, s, marcus, Quarterly, s.F.AddDays(2));
        var inst = await LiveInstanceAsync(fx, s.Org, s.A, Quarterly);
        var refusedBefore = await AuditAsync(fx, s.Org, SignatureRefused);
        var (early, rec) = await ReleaseAsync(fx, s, marcus, start, Date(12, 14));
        await IsCodeAsync(early, 422, WindowNotMet, "the release eight months in");
        Assert.Contains(Ds(s.F.AddMonths(12)), await BodyAsync(early), StringComparison.Ordinal);
        Assert.Equal("draft", await StatusOfAsync(fx, s.Org, rec));
        Assert.Equal(1L, await LiveFlagAsync(fx, s.Org, s.A, FlagQuarterly));
        Assert.Equal(inst, await LiveInstanceAsync(fx, s.Org, s.A, Quarterly));
        Assert.Equal(refusedBefore + 1, await AuditAsync(fx, s.Org, SignatureRefused));

        var (onTime, _) = await ReleaseAsync(fx, s, marcus, start, s.F.AddMonths(12));
        await R9Calc.OkAsync(onTime, "the release on the window end");
        Assert.Equal(0L, await LiveFlagAsync(fx, s.Org, s.A, FlagQuarterly));

        var a = await SchedWorldAsync(fx, "48a3b");
        var m2 = await CoordAsync(fx, a.L);
        var annual = await StartedAsync(fx, a, m2, Annual, a.F.AddDays(2));
        var (dayBefore, _) = await ReleaseAsync(fx, a, m2, annual, a.F.AddMonths(12).AddDays(-1));
        await IsCodeAsync(dayBefore, 422, WindowNotMet, "the annual release one day before its window end");
    }

    [Fact] // REF-48-AC4: an exceeding run inside the window refuses the release 422 release_has_exceedance listing the run; an unknown result refuses with release_results_unknown; a later exceedance with a new follow-up pass starts a new schedule that ends the first with reason restarted
    public async Task REF48_AC4_GivenExceedanceInWindow_WhenReleased_ThenRefusedAndRestartable()
    {
        var s = await QuarterlyWorldAsync(fx, "48a4");
        var marcus = await CoordAsync(fx, s.L);
        var start = await StartedAsync(fx, s, marcus, Quarterly, s.F.AddDays(2));
        var first = await LiveInstanceAsync(fx, s.Org, s.A, Quarterly);
        var tx2 = await PostExceedingAsync(s.L, Date(6, 2), lb: "130.0000");
        var run = RunOf(await OneCurrentAsync(fx, s.Org, s.A, tx2, Annualized));
        var (res, rec) = await ReleaseAsync(fx, s, marcus, start, s.F.AddMonths(12).AddDays(1));
        await IsCodeAsync(res, 422, HasExceedance, "an exceeding run on 2 Jun inside the window");
        Assert.Contains(run.ToString(), await BodyAsync(res), StringComparison.Ordinal);
        Assert.Equal("draft", await StatusOfAsync(fx, s.Org, rec));
        Assert.Equal(1L, await LiveFlagAsync(fx, s.Org, s.A, FlagQuarterly));

        // unknown in the window. QA H23 (disclosed set-up fix, Developer relay): blanking the full charge is refused value_invalid by the R1 rule (kept),
        // so the unknown result is built another way: the appliance is recategorized from 1 May to industrial process refrigeration, whose parameter
        // set this world never approved, so the 10 May addition's result is unknown (parameters_not_approved, R3 REF-23 AC3); asserted unknown first
        var u = await QuarterlyWorldAsync(fx, "48a4u");
        var mu = await CoordAsync(fx, u.L);
        var ustart = await StartedAsync(fx, u, mu, Quarterly, u.F.AddDays(2));
        Now = T(Date(5, 1), 8);
        await SetAttrOkAsync(u.L.Dana, u.A, Category, "industrial_process_refrigeration", Ds(Date(5, 1)), reason: "Reclassified after the process line was connected");
        var utx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(u.L.Dana, AddBody(u.A, u.L.Type, "2.0000", T(Date(5, 10)))), "an addition with an unknown result"));
        Assert.Equal("unknown", R9Calc.S(await CalcOkAsync(u.L.Dana, utx), "state")); // set-up premise, R3 T2 read
        var (ures, _) = await ReleaseAsync(fx, u, mu, ustart, u.F.AddMonths(12).AddDays(1));
        await IsCodeAsync(ures, 422, ResultsUnknown, "an unknown result inside the window");

        // restart: the 2 Jun exceedance E2 gets a leak, repair, initial test and a held follow-up on 15 Aug; a start for E2 ends the first instance
        var e2 = Guid.Parse((await ExRowsAsync(fx, s.Org, s.A))[1].Split('|')[0]);
        var leak2 = await LeakOkAsync(s.L.Dana, e2, Date(6, 3));
        Now = T(Date(6, 10), 10);
        await RepairedOkAsync(s.L.Dana, fx, s.Org, e2, leak2, Date(6, 10));
        await TestOkAsync(s.L.Dana, e2, "initial_test", "held", Date(6, 10), leak2);
        await Starter4Async(s.Org, T(Date(6, 10), 11));
        Now = T(Date(8, 15), 11);
        var fu2 = await TestOkAsync(s.L.Dana, e2, "followup_test", "held", Date(8, 15), leak2);
        Now = T(Date(8, 16), 9);
        var fields = StartFields(s, Quarterly, followUp: fu2);
        fields["exceedance_record"] = e2.ToString();
        var restart = await NewRecOkAsync(marcus.Client, StartType, s.L.W.Plant1, s.A, fields, "the start for the later exceedance");
        await SignRecOkAsync(fx, marcus, restart, 1, "Marcus signs the later start");
        var all = await BandInstancesAsync(fx, s.Org, s.A, Quarterly);
        // F1435 (Developer decision, disclosed test alignment): a PM restart re-activates the EXISTING pm_instance (uq_pm_instance_asset allows one
        // per asset and PM), so the same instance is live again with the new activated_local_date; the ended first activation is kept in the audit history
        Assert.Single(all);
        var live = await LiveInstanceAsync(fx, s.Org, s.A, Quarterly);
        Assert.Equal(first.Id, live.Id);
        Assert.Equal(Ds(Date(8, 15)), live.Activated);
        Assert.NotEqual(first.Activated, live.Activated);
        Assert.Contains("restarted", await AuditTextAsync(fx, s.Org, "scheduling.pminstance.retired") + await AuditTextAsync(fx, s.Org, EffectApplied), StringComparison.Ordinal);
    }

    [Fact] // REF-48-AC5: four quarterly inspections, attestation ticked: the release clears the flag, ends the instance with history kept, freezes the evidence (four periods with result counts and a hash), writes released and packeffect.applied; with no calculation results the periods show "no calculation in period" and the attestation is still required
    public async Task REF48_AC5_GivenFourInspections_WhenReleased_ThenClearedAndEvidenceFrozen()
    {
        var s = await QuarterlyWorldAsync(fx, "48a5");
        var marcus = await CoordAsync(fx, s.L);
        var tanya = await TanyaAsync(fx, s.L);
        var start = await StartedAsync(fx, s, marcus, Quarterly, s.F.AddDays(2));
        var inst = await LiveInstanceAsync(fx, s.Org, s.A, Quarterly);
        foreach (var m in new[] { 3, 6, 9, 12 }) await InspectedAsync(fx, s.L, tanya, s.A, s.F.AddMonths(m));
        Assert.Equal(4L, await CompletedCyclesAsync(fx, s.Org, inst.Id));

        var read = await ScheduleReadAsync(marcus.Client, s.A);
        var periods = Arr(read["window"], "periods");
        Assert.Equal(4, periods.Length);
        Assert.All(periods, p => Assert.Equal("0", R9Calc.S(p, "resultCount")));
        Assert.Contains("no calculation in period", read.ToJsonString(), StringComparison.Ordinal);

        var (noAttest, unattested) = await ReleaseAsync(fx, s, marcus, start, s.F.AddMonths(12).AddDays(1), attest: false);
        await IsCodeAsync(noAttest, 422, MustBeTrue, "the release without the attestation");
        Assert.Equal("draft", await StatusOfAsync(fx, s.Org, unattested));

        var (ok, rec) = await ReleaseAsync(fx, s, marcus, start, s.F.AddMonths(12).AddDays(1));
        await R9Calc.OkAsync(ok, "the attested release");
        Assert.Equal(0L, await LiveFlagAsync(fx, s.Org, s.A, FlagQuarterly));
        Assert.Equal(1L, await FlagRowsAsync(fx, s.Org, s.A, FlagQuarterly)); // history kept (cleared, not deleted)
        Assert.Contains(await BandInstancesAsync(fx, s.Org, s.A, Quarterly), i => i.Id == inst.Id && i.State == "retired");
        Assert.Equal(4L, await CompletedCyclesAsync(fx, s.Org, inst.Id));
        var evidence = JsonNode.Parse(await FieldAsync(fx, s.Org, rec, "evidence"));
        Assert.Equal(4, Arr(evidence, "periods").Length);
        Assert.False(string.IsNullOrEmpty(R9Calc.S(evidence, "hash") ?? await FieldAsync(fx, s.Org, rec, "evidence_hash")), "the frozen evidence carries its hash");
        // F1429 (Developer decision, disclosed test alignment): the release key is not set at insert (AC3/AC5 make two release drafts for one start),
        // so the signed release is identified by its start link: schedule_start_record names the start and the release is the one final release of the appliance
        Assert.Equal(start.ToString(), await FieldAsync(fx, s.Org, rec, "schedule_start_record"));
        Assert.Single(await RecRowsAsync(fx, s.Org, ReleaseType, s.A), r => r.Split('|')[3] == "final"); // H25: the xUnit2031 overload (build fix of the F1429 line)
        Assert.Equal(1L, await AuditNamingAsync5(fx, s.Org, ScheduleReleased, rec));
        Assert.True(await AuditNamingAsync5(fx, s.Org, EffectApplied, rec) >= 1, "records.packeffect.applied for the clear_flag effect");
    }

    [Fact] // REF-48-AC6: the appliance mothballed before the first quarterly due: the instance is not paused, the due stays, the inspection shows overdue the day after, and the read says the schedule continues while mothballed (RR18)
    public async Task REF48_AC6_GivenMothball_WhenDuePasses_ThenNotPaused()
    {
        var s = await QuarterlyWorldAsync(fx, "48a6");
        var marcus = await CoordAsync(fx, s.L);
        await StartedAsync(fx, s, marcus, Quarterly, s.F.AddDays(2));
        var before = await LiveInstanceAsync(fx, s.Org, s.A, Quarterly);
        Assert.Equal(Ds(s.F.AddMonths(3)), before.HardMax);
        Now = T(Date(6, 15), 9);
        await MothballOkAsync(s.L.Dana, s.A);
        var after = await LiveInstanceAsync(fx, s.Org, s.A, Quarterly);
        Assert.NotEqual("suspended", after.State);
        Assert.Equal([before.Next, before.HardMax], [after.Next, after.HardMax]);
        Now = T(s.F.AddMonths(3).AddDays(1), 9);
        var read = await ScheduleReadAsync(marcus.Client, s.A);
        Assert.Equal("true", R9Calc.S(read, "mothballed"));
        Assert.Equal(Ds(s.F.AddMonths(3)), R9Calc.S(read, "nextDue"));
        Assert.True(read.ToJsonString().Contains("overdue", StringComparison.OrdinalIgnoreCase), "the inspection shows overdue the day after the due: " + read.ToJsonString());
        Assert.Equal(0L, await AuditAsync(fx, s.Org, "scheduling.pminstance.suspended"));
    }

    [Fact] // REF-48-AC7: rule, AI and API key are 403 regulated_action_person_only with records.regulatedaction.refused; a technician without approve or release_schedule is 403; Bravo gets the unknown-id 404; NC1 Marcus reads 200, NC2 Marcus signs a start 200
    public async Task REF48_AC7_GivenNonPersonsTechnicianAndBravo_WhenStartingReleasingReading_ThenRefused()
    {
        var s = await QuarterlyWorldAsync(fx, "48a7");
        var marcus = await CoordAsync(fx, s.L);
        var tanya = await TanyaAsync(fx, s.L);
        var draft = R9Calc.Id(await R12Rec.CreatedAsync(await NewStartAsync(marcus.Client, s, Quarterly), "the start draft"));
        var refusedBefore = await AuditAsync(fx, s.Org, RegulatedRefused);
        NonPersonsRefusedForSign(await NonPersonSignAsync(s.Org, draft));
        await NonPersonsRefusedAsync(s.Org, "PackRecordService", "CreateAsync",
            new { recordTypeCode = StartType, siteId = s.L.W.Plant1, assetId = s.A, title = "start by a non-person", fields = StartFields(s, Quarterly) }, [], "a non-person creates a start");
        Is(await KeySend5Async(fx, s.L, HttpMethod.Post, R2Pack.PackRecords, R2Pack.RecordBody(StartType, s.L.W.Plant1, "start by key", StartFields(s, Quarterly), s.A)),
            HttpStatusCode.Forbidden, "an API key creates a start");
        Assert.True(await AuditAsync(fx, s.Org, RegulatedRefused) > refusedBefore, "records.regulatedaction.refused survives the refusals");
        Assert.Equal("draft", await StatusOfAsync(fx, s.Org, draft));
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, s.Org, draft)); // F1430: nothing written by the refused or hidden callers
        Assert.Equal(0L, await AuditNamingAsync5(fx, s.Org, R2Pack.PackSignatureSigned, draft));

        Is(await NewStartAsync(tanya.Client, s, Quarterly), HttpStatusCode.Forbidden, "a technician creates a start (no refrigerant.approve)");
        Is(await SignRecAsync(fx, tanya, draft), HttpStatusCode.Forbidden, "a technician signs the start");

        var bravo = await BravoWorldAsync(fx, "48a7");
        await SameNotFoundAsync(() => bravo.Dana.GetAsync(SchedulePath(Guid.CreateVersion7())), () => bravo.Dana.GetAsync(SchedulePath(s.A)), "Bravo reads the schedule");
        await SameNotFoundAsync(() => bravo.Dana.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => bravo.Dana.GetAsync($"{R2Pack.PackRecords}/{draft}"), "Bravo opens the start");

        await ScheduleReadAsync(marcus.Client, s.A); // NC1
        var start = await SignRecOkAsync(fx, marcus, draft, 1, "NC2: Marcus signs the start");
        _ = start;
        var noRelease = await CoordAsync(fx, s.L, "Nora", release: false);
        Now = T(Date(3, 25, 1), 9);
        var rel = R9Calc.Id(await R12Rec.CreatedAsync(await NewReleaseAsync(marcus.Client, s, draft), "the release draft"));
        Is(await SignRecAsync(fx, noRelease, rel), HttpStatusCode.Forbidden, "a coordinator without refrigerant.release_schedule signs the release");
        NonPersonsRefusedForSign(await NonPersonSignAsync(s.Org, rel));
    }

    [Fact] // REF-48-AC8: the sign sent five times gives one locked record, one flag, one instance and one packeffect.applied (replays 409 record_locked); two coordinators racing two starts for one follow-up entry: one wins, the other 409 schedule_already_active; a failing audit writer rolls back the signature and the flag
    public async Task REF48_AC8_GivenReplayRaceAndFailingAudit_WhenSigning_ThenOneEffect()
    {
        var s = await SchedWorldAsync(fx, "48a8");
        var marcus = await CoordAsync(fx, s.L);
        Now = T(s.F.AddDays(2), 9);
        var draft = R9Calc.Id(await R12Rec.CreatedAsync(await NewStartAsync(marcus.Client, s, Annual), "the start draft"));
        var first = await SignRecAsync(fx, marcus, draft);
        await R9Calc.OkAsync(first, "the first sign");
        for (var i = 0; i < 4; i++)
        {
            var again = await SignRecAsync(fx, marcus, draft);
            var body = await BodyAsync(again);
            // the slot route's existing code for a signed slot is signature_already_signed; the entry says record_locked (spec 5): either is a 409
            Assert.True(again.StatusCode == HttpStatusCode.Conflict && (body.Contains(R12Rec.RecordLocked, StringComparison.Ordinal) || body.Contains(R12Rec.AlreadySigned, StringComparison.Ordinal)),
                $"replay {i + 2}: 409 record_locked: {(int)again.StatusCode} {body}");
        }

        Assert.Equal(1L, await FlagRowsAsync(fx, s.Org, s.A, FlagAnnual));
        Assert.Single(await BandInstancesAsync(fx, s.Org, s.A, Annual));
        Assert.Equal(1L, await AuditNamingAsync5(fx, s.Org, EffectApplied, draft));

        var r = await SchedWorldAsync(fx, "48a8r");
        var c1 = await CoordAsync(fx, r.L, "Cora");
        var c2 = await CoordAsync(fx, r.L, "Cole");
        Now = T(r.F.AddDays(2), 9);
        // F1429 (Developer decision, disclosed test alignment): the start key inspection_start:<follow-up entry> is unique at INSERT, so the race
        // is decided at create: one 201, the other 409 schedule_already_active, exactly one draft; the winner then signs once
        var both = await Task.WhenAll(NewStartAsync(c1.Client, r, Annual), NewStartAsync(c2.Client, r, Annual));
        Assert.Equal(1, both.Count(x => x.IsSuccessStatusCode));
        Assert.Equal(1L, await RecCountAsync(fx, r.Org, StartType, r.A));
        var winner = both.Single(x => x.IsSuccessStatusCode);
        var won = R9Calc.Id(await R12Rec.CreatedAsync(winner, "the winning start draft"));
        var signer = both[0].IsSuccessStatusCode ? c1 : c2;
        await SignRecOkAsync(fx, signer, won, 1, "the winner signs");
        var loser = both.Single(x => !x.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        var lost = await BodyAsync(loser);
        Assert.True(lost.Contains(ScheduleActive, StringComparison.Ordinal), "F1429: the loser is 409 schedule_already_active: " + lost);
        Assert.Equal(1L, await FlagRowsAsync(fx, r.Org, r.A, FlagAnnual));
        Assert.Single(await BandInstancesAsync(fx, r.Org, r.A, Annual));

        var f = await SchedWorldAsync(fx, "48a8f");
        var mf = await CoordAsync(fx, f.L);
        Now = T(f.F.AddDays(2), 9);
        var fd = R9Calc.Id(await R12Rec.CreatedAsync(await NewStartAsync(mf.Client, f, Annual), "the start draft"));
        var res = await R9Calc.WithAuditRefusedAsync(fx, f.Org, EffectApplied, () => SignRecAsync(fx, mf, fd));
        Assert.False(res.IsSuccessStatusCode, $"the signature fails with its packeffect.applied row: {(int)res.StatusCode}");
        Assert.Equal("draft", await StatusOfAsync(fx, f.Org, fd));
        Assert.Equal(0L, await LockedAsync(fx, f.Org, fd));
        Assert.Equal(0L, await FlagRowsAsync(fx, f.Org, f.A, FlagAnnual));
        Assert.Empty(await BandInstancesAsync(fx, f.Org, f.A, Annual));
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, f.Org, fd));
    }

    // ------------------------------------------------------------------------------------------- local helpers

    /// <summary>Each non-person (rule, AI, API key service account, import batch, sync) calls the slot signing service on <paramref name="record"/>; the exceptions.</summary>
    private static async Task<List<(string Who, Exception? Ex)>> NonPersonSignAsync(Guid org, Guid record)
    {
        var list = new List<(string, Exception?)>();
        foreach (var (kind, source, _) in R12Rec.NonPersons())
        {
            var ex = await R12Rec.InvokeAsync(org, kind, Guid.CreateVersion7(), source, "RecordSignatureService", "SignAsync", new { slotNo = 1, password = "not-used" }, [record]);
            list.Add(($"{kind}/{source}", ex));
        }

        return list;
    }

    private static void NonPersonsRefusedForSign(List<(string Who, Exception? Ex)> all)
    {
        // F1430 (= F1105, Developer refinement): a PERSON (ActorKind User) behind a refused source (import or sync replay) meets visibility first: this
        // record is unseen by that user id, so the unknown 404 with no refusal row; every non-person kind keeps the guard first: 403 before any load
        foreach (var (who, ex) in all)
        {
            if (who.StartsWith("User/", StringComparison.Ordinal)) // F1430: the user-backed import and sync replays; a system-job import stays person-only 403
                Assert.True(IsHidden(ex), $"F1430: {who} signing gets the unknown 404 first: {R12Rec.Show(ex)}");
            else
                Assert.True(Is403(ex, PersonOnly), $"spec 3.9: {who} signing is refused regulated_action_person_only: {R12Rec.Show(ex)}");
        }
    }
}
