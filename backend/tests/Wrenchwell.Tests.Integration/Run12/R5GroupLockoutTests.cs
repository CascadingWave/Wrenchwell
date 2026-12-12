using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first): SAF-41 group lockout (Functional Spec Safety R5 2.2, 2.3, 3.4; Addendum S16 (PEN-27 group slots), S22; F504).
/// group_mode true; each person joins as themself (participant entry) and is assigned to slots 2 and 3 in the same transaction
/// (records.slotassignment.assigned); the exposure view; leaving with an applied device is refused; two crews without a coordinator warn.
/// Contract: R12LockoutSupport.cs L2, L3, L7. Isolation (SAF-41-AC4) is in R5LockoutIsolationTests.
/// </summary>
public sealed class R5GroupLockoutTests(TestDatabase fx)
{
    private sealed record Group(W W, Guid Rec, R2Pack.Person Cole);

    private async Task<Group> GroupAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var cole = await AuthorizedAsync(fx, w, "Cole");
        await R12Proc.ScopedAsync(fx, w.L, cole.Id, w.Doc, w.RevNo, "authorized", "2027-01-12");
        Now = Mar8(6, 30);
        var wo = await PinnedOrderAsync(fx, w, "WO-1051 die change");
        Now = Mar8(7, 5);
        var rec = await OpenAsync(w.Ana.Client, wo, group: true, what: "Ana opens LR-0009 in group mode");
        return new Group(w, rec, cole);
    }

    private static bool? Exposed(JsonObject view, Guid user) => Participant(view, user)?["exposed"] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    // ============================================================================ AC1

    [Fact] // SAF-41-AC1: Ana named responsible; Ana, Ben and Cole join and apply their own devices 07:12-07:31; exposure true until each removal; the roster of slots 2 and 3 holds the same three
    public async Task SAF41_AC1_GivenGroupOfThree_WhenApplyingAndRemoving_ThenExposureAndRoster()
    {
        var g = await GroupAsync("41ac1");
        var w = g.W;
        await R12Rec.CreatedAsync(await NameAsync(w.Ana.Client, g.Rec, w.Ana.Id), "Ana is the responsible authorized employee");
        foreach (var p in new[] { w.Ana, w.Ben, g.Cole }) await R12Rec.CreatedAsync(await JoinAsync(p.Client, g.Rec), $"{p.Name} joins");
        Now = Mar8(7, 12);
        var a = await AppliedAsync(w.Ana.Client, g.Rec, "L-118");
        Now = Mar8(7, 20);
        var b = await AppliedAsync(w.Ben.Client, g.Rec, "T-044", "tag", "Air supply valve", "pneumatic");
        Now = Mar8(7, 31);
        var c = await AppliedAsync(g.Cole.Client, g.Rec, "C-077");

        var roster = await RosterAsync(fx, w.Org, g.Rec);
        foreach (var slot in new[] { "2", "3" })
            Assert.Equal(new[] { w.Ana.Id, w.Ben.Id, g.Cole.Id }.Select(x => x.ToString()).Order(StringComparer.Ordinal),
                roster.Where(r => r.StartsWith(slot + "|", StringComparison.Ordinal)).Select(r => r.Split('|')[1]).Order(StringComparer.Ordinal));
        Assert.Equal(3L, await EntryAuditAsync(fx, w.Org, g.Rec, EntryAdded, "participant"));

        var view = await ViewAsync(w.Carla.Client, g.Rec);
        foreach (var p in new[] { w.Ana, w.Ben, g.Cole }) Assert.True(Exposed(view, p.Id), $"{p.Name} is exposed while a device is applied");
        Now = Mar8(11, 0);
        await R9Calc.OkAsync(await RemoveAsync(w.Ben.Client, g.Rec, b), "Ben removes T-044");
        view = await ViewAsync(w.Carla.Client, g.Rec);
        Assert.False(Exposed(view, w.Ben.Id) ?? true, "Ben is no longer exposed");
        Assert.True(Exposed(view, w.Ana.Id), "Ana is still exposed");
        await R9Calc.OkAsync(await RemoveAsync(w.Ana.Client, g.Rec, a), "Ana removes L-118");
        await R9Calc.OkAsync(await RemoveAsync(g.Cole.Client, g.Rec, c), "Cole removes C-077");
        view = await ViewAsync(w.Carla.Client, g.Rec);
        foreach (var p in new[] { w.Ana, w.Ben, g.Cole }) Assert.False(Exposed(view, p.Id) ?? true, $"{p.Name} is not exposed after the removal");
    }

    // ============================================================================ AC2

    [Fact] // SAF-41-AC2: Ben posting a participant entry for Cole is 422 entry_actor_is_caller; Cole leaving with C-077 applied is 409 participant_has_applied_device with the text; no row changes
    public async Task SAF41_AC2_GivenOtherPersonOrAppliedDevice_WhenJoiningOrLeaving_ThenRefused()
    {
        var g = await GroupAsync("41ac2");
        var w = g.W;
        await R9Calc.RefusedAsync(await JoinAsync(w.Ben.Client, g.Rec, userId: g.Cole.Id), 422, ActorIsCaller, null, "Ben adds Cole");
        Assert.Empty(await RowsAsync(fx, w.Org, g.Rec, "participant"));

        var cole = R9Calc.Id(await R12Rec.CreatedAsync(await JoinAsync(g.Cole.Client, g.Rec, "Electrical crew"), "Cole joins"));
        Now = Mar8(7, 31);
        await AppliedAsync(g.Cole.Client, g.Rec, "C-077");
        await R9Calc.RefusedAsync(await LeaveAsync(g.Cole.Client, g.Rec, cole), 409, HasAppliedDevice, HasAppliedDeviceText, "Cole leaves with C-077");
        Assert.Equal("active", (await RowAsync(fx, w.Org, g.Rec, cole)).Status);
        Assert.Contains(await RosterAsync(fx, w.Org, g.Rec), r => r == $"2|{g.Cole.Id}");
    }

    [Fact] // SAF-41 design: a participant with no applied device leaves with a reason: left, the slot 2 and 3 assignments withdrawn; another person cannot leave for them
    public async Task SAF41_GivenNoDevice_WhenLeaving_ThenLeftAndWithdrawn()
    {
        var g = await GroupAsync("41lv");
        var w = g.W;
        var ben = R9Calc.Id(await R12Rec.CreatedAsync(await JoinAsync(w.Ben.Client, g.Rec), "Ben joins"));
        var other = await LeaveAsync(w.Ana.Client, g.Rec, ben);
        Assert.False(other.IsSuccessStatusCode, $"Ana makes Ben leave: {(int)other.StatusCode}");
        await R9Calc.OkAsync(await LeaveAsync(w.Ben.Client, g.Rec, ben), "Ben leaves");
        var row = await RowAsync(fx, w.Org, g.Rec, ben);
        Assert.Equal(("left", w.Ben.Id), (row.Status, row.StatusBy));
        Assert.DoesNotContain(await RosterAsync(fx, w.Org, g.Rec), r => r.EndsWith("|" + w.Ben.Id, StringComparison.Ordinal));
    }

    // ============================================================================ AC3

    [Fact] // SAF-41-AC3: two crews and no coordinator: the detail warns "No overall coordinator named"; after Ana names Dev coordinator it does not; nothing was refused
    public async Task SAF41_AC3_GivenTwoCrews_WhenNoCoordinator_ThenWarningUntilNamed()
    {
        var g = await GroupAsync("41ac3");
        var w = g.W;
        await R12Rec.CreatedAsync(await JoinAsync(w.Ana.Client, g.Rec, "Press crew"), "Ana joins");
        await R12Rec.CreatedAsync(await JoinAsync(w.Ben.Client, g.Rec, "Press crew"), "Ben joins");
        await R12Rec.CreatedAsync(await JoinAsync(g.Cole.Client, g.Rec, "Electrical crew"), "Cole joins");
        Assert.Contains(NoCoordinatorText, await ViewTextAsync(w.Ana.Client, g.Rec), StringComparison.Ordinal);
        await R12Rec.CreatedAsync(await NameAsync(w.Ana.Client, g.Rec, w.Dev.Id, "coordinator"), "Ana names Dev coordinator");
        Assert.DoesNotContain(NoCoordinatorText, await ViewTextAsync(w.Ana.Client, g.Rec), StringComparison.Ordinal);
        var coordinator = Assert.Single(await RowsAsync(fx, w.Org, g.Rec, "responsible"));
        Assert.Equal(("current", w.Ana.Id), (coordinator.Status, coordinator.Actor));
        Assert.Contains(w.Dev.Id.ToString(), coordinator.FieldsText, StringComparison.Ordinal);
    }

    // ============================================================================ AC5

    [Fact] // SAF-41-AC5: Cole joins with X-Client-Operation-Id 0192f0aa-4100-7000-8000-000000000001 twice: one participant entry and one records.packentry.added (participant), the replay the same entry
    public async Task SAF41_AC5_GivenSameOperationId_WhenJoiningTwice_ThenOneEntry()
    {
        var g = await GroupAsync("41ac5a");
        const string op = "0192f0aa-4100-7000-8000-000000000001";
        var first = await JoinAsync(g.Cole.Client, g.Rec, op: op);
        var again = await JoinAsync(g.Cole.Client, g.Rec, op: op);
        Assert.Equal(R9Calc.Id(await R9Calc.OkAsync(first, "first")), R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        Assert.Single(await RowsAsync(fx, g.W.Org, g.Rec, "participant"));
        Assert.Equal(1L, await EntryAuditAsync(fx, g.W.Org, g.Rec, EntryAdded, "participant"));
    }

    [Fact] // SAF-41-AC5: Cole and Ben join at the same moment: both succeed with two rows; a forced audit failure leaves no entry and no roster row
    public async Task SAF41_AC5_GivenConcurrentJoinsOrAuditFailure_WhenJoining_ThenTwoRowsOrNone()
    {
        var g = await GroupAsync("41ac5b");
        var w = g.W;
        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.Org, EntryAdded, () => JoinAsync(w.Ana.Client, g.Rec));
        Assert.False(failed.IsSuccessStatusCode, "the join fails with its audit row");
        Assert.Empty(await RowsAsync(fx, w.Org, g.Rec, "participant"));
        Assert.Empty(await RosterAsync(fx, w.Org, g.Rec));

        var both = await Task.WhenAll(JoinAsync(g.Cole.Client, g.Rec), JoinAsync(w.Ben.Client, g.Rec));
        Assert.All(both, r => Assert.True(r.StatusCode == HttpStatusCode.Created, $"both joins succeed: {(int)r.StatusCode}"));
        Assert.Equal(2, (await RowsAsync(fx, w.Org, g.Rec, "participant")).Count);
    }
}
