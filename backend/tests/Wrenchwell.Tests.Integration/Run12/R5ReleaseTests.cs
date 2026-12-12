using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first): SAF-39 release record (Functional Spec Safety R5 3.1, 3.2, 5; Addendum S5c, S16, S39; F504, F590; B-3, B-31).
/// Removal is a status move by the applier only; the close needs every removal and the release steps; a closed record is sealed. Contract:
/// R12LockoutSupport.cs L2 to L4. Isolation (SAF-39-AC5) is in R5LockoutIsolationTests.
/// </summary>
public sealed class R5ReleaseTests(TestDatabase fx)
{
    private sealed record Job(W W, Guid Wo, Guid Rec, Guid L118, Guid T044);

    /// <summary>LR on the pinned WO-1042 opened by Ana at 07:10 with a before notice; L-118 by Ana at 07:12 and T-044 by Ben at 07:20.</summary>
    private async Task<Job> JobAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        await R12Rec.CreatedAsync(await NoticeAsync(w.Ana.Client, rec, "before", [w.Ben.Id]), "the before notice");
        Now = Mar8(7, 12);
        var l118 = await AppliedAsync(w.Ana.Client, rec, "L-118");
        Now = Mar8(7, 20);
        var t044 = await AppliedAsync(w.Ben.Client, rec, "T-044", "tag", "Air supply valve", "pneumatic");
        return new Job(w, wo, rec, l118, t044);
    }

    // ============================================================================ AC1

    [Fact] // SAF-39-AC1: with the release steps done, Ana removes L-118 at 11:50 local: status removed, removed_by Ana, removed_at 17:50Z (status_occurred_at), the status change on the database clock; the after notice names Ben and the method
    public async Task SAF39_AC1_GivenApplier_WhenRemoving_ThenRemovedWithBothNames()
    {
        var j = await JobAsync("39ac1");
        Now = Mar8(11, 40);
        await StepOkAsync(j.W.Ana.Client, j.Rec, "area_inspected");
        await StepOkAsync(j.W.Ana.Client, j.Rec, "employees_positioned");
        Now = Mar8(11, 50);
        await R9Calc.OkAsync(await RemoveAsync(j.W.Ana.Client, j.Rec, j.L118), "Ana removes L-118");
        var db = await R12Rec.DbNowAsync(fx);
        var row = await RowAsync(fx, j.W.Org, j.Rec, j.L118);
        Assert.Equal(("removed", j.W.Ana.Id, j.W.Ana.Id), (row.Status, row.Actor, row.StatusBy));
        Assert.Equal(Utc(2027, 3, 8, 17, 50), row.StatusOccurredAt);
        R12Rec.IsDbClock(row.StatusChangedAt, db, row.StatusOccurredAt!.Value, "status_changed_at of the removal");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, j.W.Org, EntryStatusChanged, j.L118));

        await R12Rec.CreatedAsync(await NoticeAsync(j.W.Ana.Client, j.Rec, "after", [j.W.Ben.Id], null, "in_person"), "the after notice");
        var after = (await RowsAsync(fx, j.W.Org, j.Rec, "notification")).Single(n => n.F("phase") == "after");
        Assert.Contains(j.W.Ben.Id.ToString(), after.FieldsText, StringComparison.Ordinal);
        Assert.Contains("in_person", after.FieldsText, StringComparison.Ordinal);
    }

    // ============================================================================ AC2

    [Fact] // SAF-39-AC2: Ana removing Ben's T-044 is 403 removal_by_applier_only with the text; the row, the entries and the audit are unchanged; the generic entry status route cannot do it either
    public async Task SAF39_AC2_GivenOtherPerson_WhenRemoving_Then403Unchanged()
    {
        var j = await JobAsync("39ac2");
        Now = Mar8(11, 50);
        var seq = await R12Rec.SeqAsync(fx, j.W.Org);
        await R9Calc.RefusedAsync(await RemoveAsync(j.W.Ana.Client, j.Rec, j.T044), 403, ApplierOnly, ApplierOnlyText, "Ana removes Ben's device");
        Assert.Equal("applied", (await RowAsync(fx, j.W.Org, j.Rec, j.T044)).Status);
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, j.W.Org, seq));

        // the R1 generic route is not a back door (L2): a status move of another person's device is refused and changes nothing
        foreach (var to in new[] { "removed", "removed_by_other" })
        {
            var generic = await R12Rec.EntryStatusAsync(j.W.Ana.Client, j.Rec, j.T044, new { status = to, reason = "Removed at the end of the job" });
            Assert.False(generic.IsSuccessStatusCode, $"the generic entry route moves Ben's device to {to}: {(int)generic.StatusCode}");
        }

        Assert.Equal("applied", (await RowAsync(fx, j.W.Org, j.Rec, j.T044)).Status);
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, j.W.Org, EntryStatusChanged, j.T044));
    }

    // ============================================================================ AC3

    [Fact] // SAF-39-AC3: WO-1042 Completed, T-044 applied: Carla's close is 409 close_requirements_open "Device T-044 is still applied."; Ben removes, release recorded, the close succeeds (records.packrecord.closed); the order stays Completed; the closed record is sealed (entry 409 record_sealed, reopen 409 record_sealed_regulated)
    public async Task SAF39_AC3_GivenAppliedDevice_WhenClosing_ThenRefusedThenClosedAndSealed()
    {
        var j = await JobAsync("39ac3");
        await CompletedBySqlAsync(fx, j.Wo);
        Now = Mar8(11, 50);
        await R9Calc.OkAsync(await RemoveAsync(j.W.Ana.Client, j.Rec, j.L118), "Ana removes L-118");
        await ReleasedAsync(j.W.Ana.Client, j.Rec, j.W.Ben.Id);
        await R9Calc.RefusedAsync(await CloseAsync(j.W.Carla.Client, j.Rec), 409, CloseOpen, "Device T-044 is still applied.", "close with T-044 applied");
        Assert.Equal("open", await RecordStatusAsync(fx, j.W.Org, j.Rec));

        Now = Mar8(12, 5);
        await R9Calc.OkAsync(await RemoveAsync(j.W.Ben.Client, j.Rec, j.T044), "Ben removes T-044");
        Now = Mar8(12, 10);
        await R9Calc.OkAsync(await CloseAsync(j.W.Carla.Client, j.Rec), "Carla closes");
        Assert.Equal(1L, await R12Insp.AuditNamingAsync(fx, j.W.Org, PackClosed, j.Rec));
        Assert.Equal("completed", await WoStatusAsync(fx, j.W.Org, j.Wo));
        var lockRow = await R12Rec.LockRowAsync(fx, j.W.Org, j.Rec);
        Assert.True(lockRow.Closed && lockRow.Sealed, "the closed lockout record is sealed (sealed_regulated)");

        await R9Calc.RefusedAsync(await ApplyAsync(j.W.Ana.Client, j.Rec, DeviceBody("L-150")), 409, RecordSealed, null, "an entry after the close");
        await R9Calc.RefusedAsync(await CloseAsync(j.W.Carla.Client, j.Rec, "open"), 409, SealedRegulated, null, "reopen");
    }

    // ============================================================================ AC4

    [Fact] // SAF-39-AC4: with no area_inspected row Ana's removal is saved with warning release_steps_incomplete; the close stays refused (naming area_inspected) until the step is skipped with a reason
    public async Task SAF39_AC4_GivenReleaseStepsIncomplete_WhenRemoving_ThenWarnedAndCloseWaits()
    {
        var j = await JobAsync("39ac4");
        Now = Mar8(11, 50);
        var removed = await R9Calc.OkAsync(await RemoveAsync(j.W.Ana.Client, j.Rec, j.L118), "Ana removes L-118 without the release steps");
        Assert.Contains(ReleaseIncomplete, WarningsText(removed), StringComparison.Ordinal);
        Assert.Equal("removed", (await RowAsync(fx, j.W.Org, j.Rec, j.L118)).Status);
        await R9Calc.OkAsync(await RemoveAsync(j.W.Ben.Client, j.Rec, j.T044), "Ben removes T-044");
        await StepOkAsync(j.W.Ana.Client, j.Rec, "employees_positioned");
        await R12Rec.CreatedAsync(await NoticeAsync(j.W.Ana.Client, j.Rec, "after", [j.W.Ben.Id]), "the after notice");
        await R9Calc.RefusedAsync(await CloseAsync(j.W.Carla.Client, j.Rec), 409, CloseOpen, "area_inspected", "close without area_inspected");

        await StepOkAsync(j.W.Ana.Client, j.Rec, "area_inspected", "skipped", "Area walked by the supervisor instead");
        await R9Calc.OkAsync(await CloseAsync(j.W.Carla.Client, j.Rec), "close after the skip with a reason");
    }

    // ============================================================================ AC6

    [Fact] // SAF-39-AC6: the same operation id sent twice at once (two sessions of Ana): one records.packentry.status_changed and the same 200 result
    public async Task SAF39_AC6_GivenSameOperationIdAtOnce_WhenRemoving_ThenOneRemoval()
    {
        var j = await JobAsync("39ac6a");
        var second = await R3Sig.SignInAgainAsync(fx, j.W.X, j.W.Ana);
        Now = Mar8(11, 50);
        const string op = "0192f0aa-3900-7000-8000-000000000001";
        var both = await Task.WhenAll(RemoveAsync(j.W.Ana.Client, j.Rec, j.L118, op: op), RemoveAsync(second, j.Rec, j.L118, op: op));
        Assert.All(both, r => Assert.True(r.StatusCode == HttpStatusCode.OK, $"the replay answers 200: {(int)r.StatusCode}"));
        Assert.Equal(R9Calc.Id(await R9Calc.OkAsync(both[0], "a")), R9Calc.Id(await R9Calc.OkAsync(both[1], "b")));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, j.W.Org, EntryStatusChanged, j.L118));
    }

    [Fact] // SAF-39-AC6: two removals with different operation ids at once: one 200, the loser 409 entry_already_removed; exactly one audit row
    public async Task SAF39_AC6_GivenTwoOperationsAtOnce_WhenRemoving_ThenOneWins409()
    {
        var j = await JobAsync("39ac6b");
        var second = await R3Sig.SignInAgainAsync(fx, j.W.X, j.W.Ana);
        Now = Mar8(11, 50);
        var both = await Task.WhenAll(RemoveAsync(j.W.Ana.Client, j.Rec, j.L118), RemoveAsync(second, j.Rec, j.L118));
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.OK);
        await R9Calc.RefusedAsync(both.Single(r => r.StatusCode != HttpStatusCode.OK), 409, AlreadyRemoved, null, "the loser");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, j.W.Org, EntryStatusChanged, j.L118));
        Assert.Equal("removed", (await RowAsync(fx, j.W.Org, j.Rec, j.L118)).Status);
        await R9Calc.RefusedAsync(await RemoveAsync(j.W.Ana.Client, j.Rec, j.L118), 409, AlreadyRemoved, null, "a later removal");
    }

    [Fact] // SAF-39-AC6: with records.packentry.status_changed refused the removal fails and the device stays applied
    public async Task SAF39_AC6_GivenAuditFails_WhenRemoving_ThenStillApplied()
    {
        var j = await JobAsync("39ac6c");
        Now = Mar8(11, 50);
        var res = await R9Calc.WithAuditRefusedAsync(fx, j.W.Org, EntryStatusChanged, () => RemoveAsync(j.W.Ana.Client, j.Rec, j.L118));
        Assert.False(res.IsSuccessStatusCode, "the removal fails with its audit row");
        Assert.Equal("applied", (await RowAsync(fx, j.W.Org, j.Rec, j.L118)).Status);
    }

    [Fact] // SAF-39 design: removedAt before the application or in the future is refused (422) and nothing moves
    public async Task SAF39_GivenRemovedAtOutOfRange_WhenRemoving_Then422()
    {
        var j = await JobAsync("39at");
        Now = Mar8(11, 50);
        Assert.Equal(422, (int)(await RemoveAsync(j.W.Ana.Client, j.Rec, j.L118, Mar8(7, 0))).StatusCode);
        Assert.Equal(422, (int)(await RemoveAsync(j.W.Ana.Client, j.Rec, j.L118, Mar8(12, 30))).StatusCode);
        Assert.Equal("applied", (await RowAsync(fx, j.W.Org, j.Rec, j.L118)).Status);
    }
}
