using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first): SAF-38 verification step and ordered steps (Functional Spec Safety R5 2.2, 3.3, 5; Addendum S16, S39; F504).
/// Steps never block (D4): a skip needs a reason (3 to 500), out of order is flagged, verification_continues keeps the record from closing,
/// never the work order. Contract: R12LockoutSupport.cs L2 to L4. QA reading (U3 of LockoutRulesTests, assumption A11): the flagged order is
/// shutdown, isolation, device_application, verification_of_isolation. Isolation (SAF-38-AC5) is in R5LockoutIsolationTests.
/// </summary>
public sealed class R5LockoutStepTests(TestDatabase fx)
{
    private async Task<(W W, Guid Wo, Guid Rec)> OpenRecordAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        return (w, wo, await OpenAsync(w.Ana.Client, wo));
    }

    // ============================================================================ AC1

    [Fact] // SAF-38-AC1: after shutdown, isolation and device_application, Ana records verification_of_isolation try_start at 07:25 local: stored verified_at 13:25Z, method try_start, actor Ana, done, out_of_order false
    public async Task SAF38_AC1_GivenEarlierSteps_WhenVerificationRecorded_ThenMethodTimeInOrder()
    {
        var (w, _, rec) = await OpenRecordAsync("38ac1");
        foreach (var code in new[] { "shutdown", "isolation", "device_application" }) await StepOkAsync(w.Ana.Client, rec, code);
        Now = Mar8(7, 26);
        await R12Rec.CreatedAsync(await StepAsync(w.Ana.Client, rec, "verification_of_isolation", "done", "try_start", verifiedAt: Mar8(7, 25)), "verification");
        var v = Assert.Single(await StepsAsync(fx, w.Org, rec, "verification_of_isolation"));
        Assert.Equal(("done", w.Ana.Id, "try_start"), (v.Status, v.Actor, v.F("method")));
        Assert.Equal(Utc(2027, 3, 8, 13, 25), DateTimeOffset.Parse(v.F("verified_at")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("false", v.F("out_of_order"));
    }

    [Fact] // SAF-38 design: a verification with no method, or a verifiedAt in the future, is 422 fields_invalid and writes nothing
    public async Task SAF38_GivenVerificationWithoutMethodOrFuture_WhenRecorded_Then422()
    {
        var (w, _, rec) = await OpenRecordAsync("38ver");
        Now = Mar8(7, 26);
        await R9Calc.RefusedAsync(await StepAsync(w.Ana.Client, rec, "verification_of_isolation", "done", null, verifiedAt: Mar8(7, 25)), 422, FieldsInvalid, null, "no method");
        await R9Calc.RefusedAsync(await StepAsync(w.Ana.Client, rec, "verification_of_isolation", "done", "try_start", verifiedAt: Mar8(8, 0)), 422, FieldsInvalid, null, "future time");
        await R9Calc.RefusedAsync(await StepAsync(w.Ana.Client, rec, "shutdown", "open"), 422, FieldsInvalid, null, "open on a plain step");
        Assert.Empty(await StepsAsync(fx, w.Org, rec));
    }

    // ============================================================================ AC2

    [Fact] // SAF-38-AC2: a skip without a reason is 422 skip_reason_required with the text and writes nothing; with the reason it is saved skipped, appears on Carla's skipped-steps view, and the work order is unchanged
    public async Task SAF38_AC2_GivenSkip_WhenNoReasonThenReason_ThenRefusedThenListed()
    {
        var (w, wo, rec) = await OpenRecordAsync("38ac2");
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        await R9Calc.RefusedAsync(await StepAsync(w.Ana.Client, rec, "stored_energy_relieved", "skipped"), 422, SkipReasonRequired, SkipReasonText, "skip without a reason");
        await R9Calc.RefusedAsync(await StepAsync(w.Ana.Client, rec, "stored_energy_relieved", "skipped", reason: "ok"), 422, SkipReasonRequired, null, "2 characters");
        await R9Calc.RefusedAsync(await StepAsync(w.Ana.Client, rec, "stored_energy_relieved", "skipped", reason: new string('r', 501)), 422, SkipReasonRequired, null, "501 characters");
        Assert.Empty(await StepsAsync(fx, w.Org, rec));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, w.Org, seq));

        const string reason = "Pneumatic line vented at source by Ben Okafor";
        await R12Rec.CreatedAsync(await StepAsync(w.Ana.Client, rec, "stored_energy_relieved", "skipped", reason: reason), "skip with the reason");
        var s = Assert.Single(await StepsAsync(fx, w.Org, rec, "stored_energy_relieved"));
        Assert.Equal("skipped", s.Status);
        Assert.Contains(reason, s.FieldsText, StringComparison.Ordinal);
        var list = await ItemsAsync(await SkippedAsync(w.Carla.Client, w.Site), "Carla's skipped steps");
        Assert.Contains(list, i => i.ToJsonString().Contains(reason, StringComparison.Ordinal) && i.ToJsonString().Contains(rec.ToString(), StringComparison.Ordinal));
        Assert.Equal("approved", await WoStatusAsync(fx, w.Org, wo));
    }

    // ============================================================================ AC3

    [Fact] // SAF-38-AC3: verification before shutdown is saved with out_of_order true, its records.packentry.added carries it, and the supervisor view lists it
    public async Task SAF38_AC3_GivenNoShutdown_WhenVerificationRecorded_ThenFlaggedNotRefused()
    {
        var (w, _, rec) = await OpenRecordAsync("38ac3");
        Now = Mar8(7, 26);
        var entry = R9Calc.Id(await R12Rec.CreatedAsync(await StepAsync(w.Ana.Client, rec, "verification_of_isolation", "done", "try_start", verifiedAt: Mar8(7, 25)), "verification first"));
        var v = await RowAsync(fx, w.Org, rec, entry);
        Assert.Equal("true", v.F("out_of_order"));
        var payload = Assert.Single(await R9Calc.AuditPayloadsAsync(fx, w.Org, EntryAdded, entry));
        Assert.Contains("out_of_order", payload, StringComparison.Ordinal);
        var list = await ItemsAsync(await SkippedAsync(w.Carla.Client, w.Site), "Carla's supervisor view");
        Assert.Contains(list, i => i.ToJsonString().Contains(entry.ToString(), StringComparison.Ordinal) || (R9Calc.G(i, "recordId") == rec && i.ToJsonString().Contains("verification_of_isolation", StringComparison.Ordinal)));
    }

    // ============================================================================ AC4

    [Fact] // SAF-38-AC4: an open verification_continues (07:30) makes the close 409 close_requirements_open naming it; Ana ends it at 11:45 with work_ended (one status move); the close then succeeds; the work order was never touched
    public async Task SAF38_AC4_GivenVerificationContinues_WhenClosedBeforeAndAfterEnd_ThenRefusedThenClosed()
    {
        var (w, wo, rec) = await OpenRecordAsync("38ac4");
        Now = Mar8(7, 30);
        await R12Rec.CreatedAsync(await StepAsync(w.Ana.Client, rec, "verification_continues", "open"), "verification continues");
        await ReleasedAsync(w.Ana.Client, rec, w.Ben.Id);
        Now = Mar8(11, 0);
        var body = await R9Calc.RefusedAsync(await CloseAsync(w.Carla.Client, rec), 409, CloseOpen, "verification_continues", "close with verification continuing");
        Assert.Equal("open", await RecordStatusAsync(fx, w.Org, rec));

        Now = Mar8(11, 45);
        await R9Calc.OkAsync(await StepAsync(w.Ana.Client, rec, "verification_continues", "done", continuesReason: "work_ended"), "Ana ends verification continues");
        var vc = Assert.Single(await StepsAsync(fx, w.Org, rec, "verification_continues"));
        Assert.Equal(("done", "work_ended"), (vc.Status, vc.StatusReason));
        await R9Calc.OkAsync(await CloseAsync(w.Carla.Client, rec), "close after the end");
        Assert.Equal("closed", await RecordStatusAsync(fx, w.Org, rec));
        Assert.Equal(1L, await R12Insp.AuditNamingAsync(fx, w.Org, PackClosed, rec));
        Assert.Equal("approved", await WoStatusAsync(fx, w.Org, wo));
        Assert.DoesNotContain("Device", body, StringComparison.Ordinal);
    }

    [Fact] // SAF-38 design: the end reason must be work_ended or hazard_ended (422 fields_invalid), the entry stays open
    public async Task SAF38_GivenBadEndReason_WhenEnded_Then422StillOpen()
    {
        var (w, _, rec) = await OpenRecordAsync("38end");
        Now = Mar8(7, 30);
        await R12Rec.CreatedAsync(await StepAsync(w.Ana.Client, rec, "verification_continues", "open"), "verification continues");
        await R9Calc.RefusedAsync(await StepAsync(w.Ana.Client, rec, "verification_continues", "done", continuesReason: "tired"), 422, FieldsInvalid, null, "a bad end reason");
        Assert.Equal("open", Assert.Single(await StepsAsync(fx, w.Org, rec, "verification_continues")).Status);
    }

    // ============================================================================ AC6

    [Fact] // SAF-38-AC6: with records.packentry.added refused no step entry exists; in the passing case exactly one records.packentry.added (step) carries the reason
    public async Task SAF38_AC6_GivenAuditFails_WhenSkipped_ThenNoEntryElseOneAuditWithReason()
    {
        var (w, _, rec) = await OpenRecordAsync("38ac6");
        const string reason = "Gravity hazard absent on this press";
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, EntryAdded, () => StepAsync(w.Ana.Client, rec, "stored_energy_relieved", "skipped", reason: reason));
        Assert.False(res.IsSuccessStatusCode, "the skip fails with its audit row");
        Assert.Empty(await StepsAsync(fx, w.Org, rec));

        var entry = R9Calc.Id(await R12Rec.CreatedAsync(await StepAsync(w.Ana.Client, rec, "stored_energy_relieved", "skipped", reason: reason), "skip"));
        Assert.Equal(1L, await EntryAuditAsync(fx, w.Org, rec, EntryAdded, "step"));
        Assert.Contains(reason, Assert.Single(await R9Calc.AuditPayloadsAsync(fx, w.Org, EntryAdded, entry)), StringComparison.Ordinal);
    }

    [Fact] // SAF-38 design: a step recorded with the same operation id twice is one entry (the replay 200 with the same id)
    public async Task SAF38_GivenSameOperationId_WhenRecordedTwice_ThenOneEntry()
    {
        var (w, _, rec) = await OpenRecordAsync("38op");
        var op = Guid.NewGuid().ToString();
        var first = await StepAsync(w.Ana.Client, rec, "shutdown", op: op);
        var again = await StepAsync(w.Ana.Client, rec, "shutdown", op: op);
        Assert.Equal(R9Calc.Id(await R9Calc.OkAsync(first, "first")), R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        Assert.Single(await StepsAsync(fx, w.Org, rec, "shutdown"));
    }
}
