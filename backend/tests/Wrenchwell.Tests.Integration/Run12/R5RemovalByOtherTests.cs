using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first): SAF-40 removal by someone other than the applier (Functional Spec Safety R5 3.2, 5; Addendum S16, S22, S26,
/// S27; F504; B-3). Offered only where the pinned revision's header carries removal_exception_defined (layout data, set on the header by Dev,
/// a holder of approve); the remover holds pack_records.approve; the three facts are required; one transaction writes the removal_exception
/// entry (ref_entry_id = the device), the device's move to removed_by_other, the notices (lockout_removed_by_other to the site supervisors and
/// Safety Coordinator holders) and one review task (lockout_removed_by_other_review). Contract: R12LockoutSupport.cs L2, L3, L5, L7. Isolation
/// (SAF-40-AC4) is in R5LockoutIsolationTests.
/// </summary>
public sealed class R5RemovalByOtherTests(TestDatabase fx)
{
    private sealed record Job(W W, Guid Rec, Guid L118);

    private async Task<Job> JobAsync(string key, bool exceptionDefined = true)
    {
        var w = await WorldAsync(fx, key, exceptionDefined: exceptionDefined);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        Now = Mar8(7, 12);
        return new Job(w, rec, await AppliedAsync(w.Ana.Client, rec, "L-118"));
    }

    private static bool? Available(System.Text.Json.Nodes.JsonObject view, Guid entry) =>
        DeviceView(view, entry)?["removalByOtherAvailable"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    // ============================================================================ AC1

    [Fact] // SAF-40-AC1: Dev removes Ana's L-118 at 16:40 with the three facts: removed_by_other by Dev, a removal_exception entry naming the device and holding the facts, Carla and Dev notified once (key lockout_removed_by_other:{entry}), one open review task of lockout_removed_by_other_review on the record, the events together
    public async Task SAF40_AC1_GivenExceptionDefined_WhenRemovedByOther_ThenFactsNoticesAndReview()
    {
        var j = await JobAsync("40ac1");
        Assert.True(Available(await ViewAsync(j.W.Dev.Client, j.Rec), j.L118), "removalByOtherAvailable true on the detail");
        Now = Mar8(16, 40);
        await R9Calc.OkAsync(await RemoveByOtherAsync(j.W.Dev.Client, j.Rec, j.L118, FactsBody(Mar8(16, 20))), "Dev removes L-118");

        var device = await RowAsync(fx, j.W.Org, j.Rec, j.L118);
        Assert.Equal(("removed_by_other", j.W.Ana.Id, j.W.Dev.Id), (device.Status, device.Actor, device.StatusBy));
        var exception = Assert.Single(await RowsAsync(fx, j.W.Org, j.Rec, "removal_exception"));
        Assert.Equal((j.L118, j.W.Dev.Id), (exception.Ref, exception.Actor));
        foreach (var fact in new[] { "Plant manager L. Gray", "Called mobile twice", "before_resuming" })
            Assert.Contains(fact, exception.FieldsText, StringComparison.Ordinal);

        var key = $"lockout_removed_by_other:{j.L118}";
        Assert.Equal([key], await KeysAsync(fx, j.W.Org, RemovedByOtherType, j.W.Carla.Id));
        Assert.Equal([key], await KeysAsync(fx, j.W.Org, RemovedByOtherType, j.W.Dev.Id));
        var task = Assert.Single(await ReviewTasksAsync(fx, j.W.Org, j.Rec));
        Assert.StartsWith("open|", task, StringComparison.Ordinal);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, j.W.Org, EntryStatusChanged, j.L118));
        Assert.Equal(1L, await R12Insp.AuditNamingAsync(fx, j.W.Org, ReviewTaskCreated, j.Rec));
    }

    // ============================================================================ AC2

    [Fact] // SAF-40-AC2: without the exception on the header: removalByOtherAvailable false, the route 409 removal_exception_not_defined with the text, no row and no audit
    public async Task SAF40_AC2_GivenNoException_WhenRemovedByOther_Then409NothingWritten()
    {
        var j = await JobAsync("40ac2", exceptionDefined: false);
        Assert.False(Available(await ViewAsync(j.W.Dev.Client, j.Rec), j.L118) ?? true, "removalByOtherAvailable false on the detail");
        Now = Mar8(16, 40);
        var seq = await R12Rec.SeqAsync(fx, j.W.Org);
        await R9Calc.RefusedAsync(await RemoveByOtherAsync(j.W.Dev.Client, j.Rec, j.L118, FactsBody(Mar8(16, 20))), 409, ExceptionNotDefined, ExceptionNotDefinedText, "no exception");
        Assert.Equal("applied", (await RowAsync(fx, j.W.Org, j.Rec, j.L118)).Status);
        Assert.Empty(await RowsAsync(fx, j.W.Org, j.Rec, "removal_exception"));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, j.W.Org, seq));
    }

    // ============================================================================ AC3

    [Fact] // SAF-40-AC3: Carla (no approve verb) is 403 forbidden; Dev with contactEfforts "tried" is 422 fields_invalid "contactEfforts needs 10 to 1000 characters"; the device stays applied
    public async Task SAF40_AC3_GivenNoApproveOrShortFacts_WhenRemovedByOther_ThenRefused()
    {
        var j = await JobAsync("40ac3");
        Now = Mar8(16, 40);
        await R9Calc.RefusedAsync(await RemoveByOtherAsync(j.W.Carla.Client, j.Rec, j.L118, FactsBody(Mar8(16, 20))), 403, Forbidden, null, "Carla without approve");
        await R9Calc.RefusedAsync(await RemoveByOtherAsync(j.W.Dev.Client, j.Rec, j.L118, FactsBody(Mar8(16, 20), "tried")), 422, FieldsInvalid,
            "contactEfforts needs 10 to 1000 characters", "five-character efforts");
        Assert.Equal("applied", (await RowAsync(fx, j.W.Org, j.Rec, j.L118)).Status);
        Assert.Empty(await RowsAsync(fx, j.W.Org, j.Rec, "removal_exception"));
    }

    [Fact] // SAF-40 design: applierInformed informed needs informedAt (422 fields_invalid); a verifiedAt in the future is 422; nothing moves
    public async Task SAF40_GivenInformedWithoutTimeOrFutureVerification_WhenRemovedByOther_Then422()
    {
        var j = await JobAsync("40inf");
        Now = Mar8(16, 40);
        await R9Calc.RefusedAsync(await RemoveByOtherAsync(j.W.Dev.Client, j.Rec, j.L118, FactsBody(Mar8(16, 20), informed: "informed")), 422, FieldsInvalid, "informedAt", "informed, no time");
        await R9Calc.RefusedAsync(await RemoveByOtherAsync(j.W.Dev.Client, j.Rec, j.L118, FactsBody(Mar8(17, 0))), 422, FieldsInvalid, "verifiedAt", "a future verification");
        Assert.Equal("applied", (await RowAsync(fx, j.W.Org, j.Rec, j.L118)).Status);
    }

    // ============================================================================ AC5

    [Fact] // SAF-40-AC5: when the review task cannot be created (reviews.task.created refused) nothing is stored: the device stays applied, no exception entry, no notice, no status event
    public async Task SAF40_AC5_GivenReviewTaskFails_WhenRemovedByOther_ThenNothingStored()
    {
        var j = await JobAsync("40ac5");
        Now = Mar8(16, 40);
        var res = await R9Calc.WithAuditRefusedAsync(fx, j.W.Org, ReviewTaskCreated, () => RemoveByOtherAsync(j.W.Dev.Client, j.Rec, j.L118, FactsBody(Mar8(16, 20))));
        Assert.False(res.IsSuccessStatusCode, "the removal fails with its review task");
        Assert.Equal("applied", (await RowAsync(fx, j.W.Org, j.Rec, j.L118)).Status);
        Assert.Empty(await RowsAsync(fx, j.W.Org, j.Rec, "removal_exception"));
        Assert.Empty(await NoticeRowsAsync(fx, j.W.Org, RemovedByOtherType));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, j.W.Org, EntryStatusChanged, j.L118));
        Assert.Empty(await ReviewTasksAsync(fx, j.W.Org, j.Rec));
    }

    // ============================================================================ AC6

    [Fact] // SAF-40-AC6: Ana's own removal and Dev's removal by another at the same moment: one wins, the loser 409 entry_already_removed; one status event; a review task exists only if Dev won
    public async Task SAF40_AC6_GivenApplierAndOtherAtOnce_WhenRemoving_ThenOneWins()
    {
        var j = await JobAsync("40ac6");
        Now = Mar8(16, 40);
        var both = await Task.WhenAll(RemoveAsync(j.W.Ana.Client, j.Rec, j.L118), RemoveByOtherAsync(j.W.Dev.Client, j.Rec, j.L118, FactsBody(Mar8(16, 20))));
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.OK);
        await R9Calc.RefusedAsync(both.Single(r => r.StatusCode != HttpStatusCode.OK), 409, AlreadyRemoved, null, "the loser");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, j.W.Org, EntryStatusChanged, j.L118));
        var status = (await RowAsync(fx, j.W.Org, j.Rec, j.L118)).Status;
        var tasks = await ReviewTasksAsync(fx, j.W.Org, j.Rec);
        if (status == "removed")
        {
            Assert.Empty(tasks);
            Assert.Empty(await RowsAsync(fx, j.W.Org, j.Rec, "removal_exception"));
        }
        else
        {
            Assert.Equal("removed_by_other", status);
            Assert.Single(tasks);
        }
    }

    [Fact] // S27 / F502: an import replay (a user behind it) removing another person's device through the service is refused person-only with one refusal row
    public async Task S27_GivenImport_WhenRemovingDevice_ThenPersonOnly()
    {
        var j = await JobAsync("40np");
        Now = Mar8(16, 40);
        var seq = await R12Rec.SeqAsync(fx, j.W.Org);
        var ex = await R12Rec.InvokeAsync(j.W.Org, Wrenchwell.SharedKernel.ActorKind.User, j.W.Ana.Id, "import_batch", "LockoutRecordService", "RemoveDeviceAsync", new { removedAt = (DateTimeOffset?)null },
            [j.Rec, j.L118]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"an import removes a device: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, j.W.Org, seq, "user", "import removes a device");
        Assert.Equal("applied", (await RowAsync(fx, j.W.Org, j.Rec, j.L118)).Status);
    }
}
