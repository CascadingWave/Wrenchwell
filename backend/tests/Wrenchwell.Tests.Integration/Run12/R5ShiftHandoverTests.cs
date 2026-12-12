using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first): SAF-42 shift and personnel change (Functional Spec Safety R5 3.4, 4 LockoutShiftJobs; Addendum S16 (shift end
/// from the site calendar), S27; F504). The responsible entry (one current per role), the handover (off-going then on-coming, each under its
/// own user, the transfer in the on-coming's transaction), the supervisor path (approve and a reason), the shift-end sweep (Plant 1 Monday to
/// Friday 06:00-14:30, America/Chicago: 2027-03-08 14:30 CST = 20:30Z; key lockout_no_responsible:{recordId}:202703082030; one notice per
/// recipient, one records.lockoutrecord.shift_end_alerted per key; no shift end - no alert and the screen says so). Contract:
/// R12LockoutSupport.cs L2, L3, L5, L7. Isolation (SAF-42-AC5) is in R5LockoutIsolationTests.
/// </summary>
public sealed class R5ShiftHandoverTests(TestDatabase fx)
{
    private sealed record Shift(W W, Guid Rec, R2Pack.Person Dan);

    /// <summary>Plant 1's calendar day shift; LR-0007 on the pinned WO-1042 opened by Ana at 07:10; Dan (template, no authorized qualification).</summary>
    private async Task<Shift> ShiftAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var dan = await AuthorizedAsync(fx, w, "Dan");
        await CalendarAsync(w.X.AdminA, w.Site);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        return new Shift(w, await OpenAsync(w.Ana.Client, wo), dan);
    }

    private static readonly DateTimeOffset At2035 = Utc(2027, 3, 8, 20, 35);

    // ============================================================================ AC1

    [Fact] // SAF-42-AC1: no responsible at 14:30 CST: the sweep at 20:25Z sends nothing; at 20:35Z Carla and Dev each get one lockout_no_responsible with key lockout_no_responsible:{rec}:202703082030 and one shift_end_alerted is written; at 20:50Z (twice at once) nothing new
    public async Task SAF42_AC1_GivenNoResponsible_WhenSweptAroundShiftEnd_ThenOneAlertPerRecipient()
    {
        var s = await ShiftAsync("42ac1");
        var w = s.W;
        await ShiftSweepAsync(w.Org, Utc(2027, 3, 8, 20, 25));
        Assert.Empty(await NoticeRowsAsync(fx, w.Org, NoResponsibleType));

        await ShiftSweepAsync(w.Org, At2035);
        var key = $"lockout_no_responsible:{s.Rec}:202703082030";
        Assert.Equal([key], await KeysAsync(fx, w.Org, NoResponsibleType, w.Carla.Id));
        Assert.Equal([key], await KeysAsync(fx, w.Org, NoResponsibleType, w.Dev.Id));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.Org, ShiftEndAlerted, s.Rec));
        Assert.All(await NoticeRowsAsync(fx, w.Org, NoResponsibleType), r => Assert.EndsWith($"|pack_record|{s.Rec}", r, StringComparison.Ordinal));

        await ShiftSweepAsync(w.Org, Utc(2027, 3, 8, 20, 50), times: 2);
        Assert.Single(await KeysAsync(fx, w.Org, NoResponsibleType, w.Carla.Id));
        Assert.Single(await KeysAsync(fx, w.Org, NoResponsibleType, w.Dev.Id));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.Org, ShiftEndAlerted, s.Rec));
        Assert.Equal("open", await RecordStatusAsync(fx, w.Org, s.Rec));
        Assert.Empty(await RowsAsync(fx, w.Org, s.Rec));
    }

    // ============================================================================ AC2

    [Fact] // SAF-42-AC2: Ana (current) acknowledges off-going naming Dan at 14:20 and Dan on-coming at 14:28: Ana transferred, Dan current with basis handover; both acknowledgments under their own user and time; no alert at shift end
    public async Task SAF42_AC2_GivenHandover_WhenBothAcknowledge_ThenTransferredAndNoAlert()
    {
        var s = await ShiftAsync("42ac2");
        var w = s.W;
        Now = Mar8(7, 15);
        var ana = R9Calc.Id(await R12Rec.CreatedAsync(await NameAsync(w.Ana.Client, s.Rec, w.Ana.Id), "Ana is responsible"));
        Now = Mar8(14, 20);
        await R12Rec.CreatedAsync(await HandoverAsync(w.Ana.Client, s.Rec, "offgoing", s.Dan.Id), "Ana hands over to Dan");
        Now = Mar8(14, 28);
        await R12Rec.CreatedAsync(await HandoverAsync(s.Dan.Client, s.Rec, "oncoming"), "Dan accepts");

        Assert.Equal("transferred", (await RowAsync(fx, w.Org, s.Rec, ana)).Status);
        var current = Assert.Single(await RowsAsync(fx, w.Org, s.Rec, "responsible"), r => r.Status == "current");
        Assert.Contains(s.Dan.Id.ToString(), current.FieldsText, StringComparison.Ordinal);
        Assert.Equal("handover", current.F("basis"));
        var acks = await RowsAsync(fx, w.Org, s.Rec, "handover_ack");
        Assert.Equal(2, acks.Count);
        Assert.Contains(acks, a => a.Actor == w.Ana.Id && a.OccurredAt == Utc(2027, 3, 8, 20, 20));
        Assert.Contains(acks, a => a.Actor == s.Dan.Id && a.OccurredAt == Utc(2027, 3, 8, 20, 28));

        await ShiftSweepAsync(w.Org, At2035);
        Assert.Empty(await NoticeRowsAsync(fx, w.Org, NoResponsibleType));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, w.Org, ShiftEndAlerted, s.Rec));
    }

    // ============================================================================ AC3

    [Fact] // SAF-42-AC3: with a pending hand-over to Dan, Cole's on-coming is 403 not_the_incoming_employee "Only Dan ... can accept this handover."; Ana naming herself is 409 handover_same_person; Ana stays current
    public async Task SAF42_AC3_GivenWrongOrSamePerson_WhenAcknowledging_ThenRefused()
    {
        var s = await ShiftAsync("42ac3");
        var w = s.W;
        var cole = await AuthorizedAsync(fx, w, "Cole");
        Now = Mar8(7, 15);
        var ana = R9Calc.Id(await R12Rec.CreatedAsync(await NameAsync(w.Ana.Client, s.Rec, w.Ana.Id), "Ana is responsible"));
        Now = Mar8(14, 20);
        await R9Calc.RefusedAsync(await HandoverAsync(w.Ana.Client, s.Rec, "offgoing", w.Ana.Id), 409, SamePerson, null, "Ana hands over to herself");
        await R12Rec.CreatedAsync(await HandoverAsync(w.Ana.Client, s.Rec, "offgoing", s.Dan.Id), "Ana hands over to Dan");
        await R9Calc.RefusedAsync(await HandoverAsync(cole.Client, s.Rec, "oncoming"), 403, NotIncoming, $"Only {s.Dan.Name} can accept this handover.", "Cole accepts Dan's handover");
        Assert.Equal("current", (await RowAsync(fx, w.Org, s.Rec, ana)).Status);
        Assert.Single(await RowsAsync(fx, w.Org, s.Rec, "responsible"));
    }

    [Fact] // spec 3.4: an off-going acknowledgment by someone who is not the current responsible is refused (403) and writes nothing
    public async Task SAF42_GivenNotCurrent_WhenHandingOver_ThenRefused()
    {
        var s = await ShiftAsync("42nc");
        var w = s.W;
        Now = Mar8(7, 15);
        await R12Rec.CreatedAsync(await NameAsync(w.Ana.Client, s.Rec, w.Ana.Id), "Ana is responsible");
        Now = Mar8(14, 20);
        Assert.Equal(403, (int)(await HandoverAsync(w.Ben.Client, s.Rec, "offgoing", s.Dan.Id)).StatusCode);
        Assert.Empty(await RowsAsync(fx, w.Org, s.Rec, "handover_ack"));
    }

    // ============================================================================ AC4

    [Fact] // SAF-42-AC4: Dan (no authorized qualification) accepts: the hand-over completes with warning not_authorized_for_procedure stored on the entry and recorded by the SAF-35 path; nothing is blocked
    public async Task SAF42_AC4_GivenUnauthorizedIncoming_WhenAccepting_ThenWarnedNotBlocked()
    {
        var s = await ShiftAsync("42ac4");
        var w = s.W;
        Now = Mar8(7, 15);
        await R12Rec.CreatedAsync(await NameAsync(w.Ana.Client, s.Rec, w.Ana.Id), "Ana is responsible");
        Now = Mar8(14, 20);
        await R12Rec.CreatedAsync(await HandoverAsync(w.Ana.Client, s.Rec, "offgoing", s.Dan.Id), "Ana hands over to Dan");
        Now = Mar8(14, 28);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var body = await R12Rec.CreatedAsync(await HandoverAsync(s.Dan.Client, s.Rec, "oncoming"), "Dan accepts");
        Assert.Contains(NotAuthorized, WarningsText(body), StringComparison.Ordinal);
        Assert.Contains(await RowsAsync(fx, w.Org, s.Rec), r => r.Kind is "handover_ack" or "responsible" && r.FieldsText.Contains(NotAuthorized, StringComparison.Ordinal));
        Assert.Single(await RowsAsync(fx, w.Org, s.Rec, "responsible"), r => r.Status == "current");
        Assert.Contains(await R12Rec.AuditSinceAsync(fx, w.Org, seq), r => r.StartsWith(WarningShown + "|", StringComparison.Ordinal));
    }

    // ============================================================================ supervisor path (spec 3.4)

    [Fact] // spec 3.4: with Ana gone, Dev (pack_records.approve) names Dan with a reason: basis named_by_supervisor, Ana transferred; without a reason 422; Ben (no approve) replacing the current responsible is 403
    public async Task SAF42_GivenSupervisor_WhenNamingReplacement_ThenNamedBySupervisor()
    {
        var s = await ShiftAsync("42sup");
        var w = s.W;
        Now = Mar8(7, 15);
        var ana = R9Calc.Id(await R12Rec.CreatedAsync(await NameAsync(w.Ana.Client, s.Rec, w.Ana.Id), "Ana is responsible"));
        Now = Mar8(14, 40);
        Assert.Equal(403, (int)(await NameAsync(w.Ben.Client, s.Rec, w.Ben.Id, reason: "Ana went home ill")).StatusCode);
        Assert.Equal(422, (int)(await NameAsync(w.Dev.Client, s.Rec, s.Dan.Id)).StatusCode);
        Assert.Equal("current", (await RowAsync(fx, w.Org, s.Rec, ana)).Status);
        await R12Rec.CreatedAsync(await NameAsync(w.Dev.Client, s.Rec, s.Dan.Id, reason: "Ana went home ill; Dan takes over the job"), "Dev names Dan");
        Assert.Equal("transferred", (await RowAsync(fx, w.Org, s.Rec, ana)).Status);
        var current = Assert.Single(await RowsAsync(fx, w.Org, s.Rec, "responsible"), r => r.Status == "current");
        Assert.Equal(("named_by_supervisor", w.Dev.Id), (current.F("basis"), current.Actor));
    }

    // ============================================================================ AC6

    [Fact] // SAF-42-AC6: Plant 3 (here Main Plant) has no shift end in its calendar: the sweep sends no notice and writes no audit row; the lockout screen says "Shift end is not set"
    public async Task SAF42_AC6_GivenSiteWithoutShiftEnd_WhenSwept_ThenSilentAndScreenSays()
    {
        var w = await WorldAsync(fx, "42ac6");
        await R12Rec.ShippedOnAsync(fx, w.X, w.X.Main);
        var mia = await AuthorizedAsync(fx, w, "Mia", w.X.Main);
        await CalendarAsync(w.X.AdminA, w.Site);
        var line = await R2Pack.AssetAsync(fx, w.X, w.X.Main, "Press line 9", "PL9");
        var wo = await OrderAsync(fx, w, line, "WO-2201 line 9 guard");
        Now = Mar8(7, 10);
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(mia.Client, CreateBody(wo, null, noProcedureReason: "No procedure on file for press line 9 guard")), "Mia opens a record at Plant 3"));
        await ShiftSweepAsync(w.Org, At2035);
        await ShiftSweepAsync(w.Org, Utc(2027, 3, 9, 3, 0));
        Assert.Empty(await NoticeRowsAsync(fx, w.Org, NoResponsibleType));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, w.Org, ShiftEndAlerted, rec));
        Assert.Contains(ShiftEndNotSet, await ViewTextAsync(mia.Client, rec), StringComparison.Ordinal);
    }

    // ============================================================================ AC7

    [Fact] // SAF-42-AC7: with records.packentry.added refused Dan's on-coming acknowledgment stores nothing and Ana stays current; the passing case writes the acknowledgment and the transfer events
    public async Task SAF42_AC7_GivenAuditFails_WhenAccepting_ThenNothingThenTransfer()
    {
        var s = await ShiftAsync("42ac7");
        var w = s.W;
        Now = Mar8(7, 15);
        var ana = R9Calc.Id(await R12Rec.CreatedAsync(await NameAsync(w.Ana.Client, s.Rec, w.Ana.Id), "Ana is responsible"));
        Now = Mar8(14, 20);
        await R12Rec.CreatedAsync(await HandoverAsync(w.Ana.Client, s.Rec, "offgoing", s.Dan.Id), "Ana hands over to Dan");
        Now = Mar8(14, 28);
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, EntryAdded, () => HandoverAsync(s.Dan.Client, s.Rec, "oncoming"));
        Assert.False(res.IsSuccessStatusCode, "the acknowledgment fails with its audit row");
        Assert.Equal("current", (await RowAsync(fx, w.Org, s.Rec, ana)).Status);
        Assert.DoesNotContain(await RowsAsync(fx, w.Org, s.Rec), r => r.Actor == s.Dan.Id);

        await R12Rec.CreatedAsync(await HandoverAsync(s.Dan.Client, s.Rec, "oncoming"), "Dan accepts");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.Org, EntryStatusChanged, ana));
        Assert.Equal(2L, await EntryAuditAsync(fx, w.Org, s.Rec, EntryAdded, "handover_ack"));
    }

    [Fact] // spec 3.4 (handover race): Dan accepts from two sessions at once with different operation ids: one succeeds, the other is 409; exactly one transfer and one current responsible
    public async Task SAF42_GivenTwoAcceptancesAtOnce_WhenAccepting_ThenOneTransfer()
    {
        var s = await ShiftAsync("42race");
        var w = s.W;
        Now = Mar8(7, 15);
        var ana = R9Calc.Id(await R12Rec.CreatedAsync(await NameAsync(w.Ana.Client, s.Rec, w.Ana.Id), "Ana is responsible"));
        Now = Mar8(14, 20);
        await R12Rec.CreatedAsync(await HandoverAsync(w.Ana.Client, s.Rec, "offgoing", s.Dan.Id), "Ana hands over to Dan");
        var second = await R3Sig.SignInAgainAsync(fx, w.X, s.Dan);
        Now = Mar8(14, 28);
        var both = await Task.WhenAll(HandoverAsync(s.Dan.Client, s.Rec, "oncoming"), HandoverAsync(second, s.Rec, "oncoming"));
        Assert.Single(both, r => r.IsSuccessStatusCode);
        Assert.Equal(409, (int)both.Single(r => !r.IsSuccessStatusCode).StatusCode);
        Assert.Single(await RowsAsync(fx, w.Org, s.Rec, "responsible"), r => r.Status == "current");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.Org, EntryStatusChanged, ana));
    }

    [Fact] // spec 3.4: a replayed on-coming acknowledgment (same operation id) transfers once
    public async Task SAF42_GivenReplay_WhenAccepting_ThenOneTransfer()
    {
        var s = await ShiftAsync("42op");
        var w = s.W;
        Now = Mar8(7, 15);
        var ana = R9Calc.Id(await R12Rec.CreatedAsync(await NameAsync(w.Ana.Client, s.Rec, w.Ana.Id), "Ana is responsible"));
        Now = Mar8(14, 20);
        await R12Rec.CreatedAsync(await HandoverAsync(w.Ana.Client, s.Rec, "offgoing", s.Dan.Id), "Ana hands over to Dan");
        Now = Mar8(14, 28);
        var op = Guid.NewGuid().ToString();
        var first = await HandoverAsync(s.Dan.Client, s.Rec, "oncoming", op: op);
        var again = await HandoverAsync(s.Dan.Client, s.Rec, "oncoming", op: op);
        Assert.Equal(R9Calc.Id(await R9Calc.OkAsync(first, "first")), R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        Assert.Single(await RowsAsync(fx, w.Org, s.Rec, "responsible"), r => r.Status == "current");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.Org, EntryStatusChanged, ana));
    }
}
