using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first): the pure rules of the per-job lockout record pushed down to the unit layer (Functional Spec Safety R5 sections 3,
/// 4 and 9 "Unit: entry rules, close_requires evaluator, dedupe key builders, shift end computation with the site time zone, handover state
/// machine"; SAF-37 to SAF-44; Addendum S16, S39; forks F504, F590). The contract skeleton is
/// Wrenchwell.Modules.Retention.Contracts/LockoutR12Rules.cs (every rule throws until built). QA readings (each lives here once):
/// U1. Dedupe keys (spec 4, entries SAF-42-AC1, SAF-44-AC1/AC4): lockout_open_at_completion:{recordId}:{yyyy-MM-dd site-local};
///     lockout_no_responsible:{recordId}:{shiftEndUtc yyyyMMddHHmm}; lockout_removed_by_other:{deviceEntryId}. The record id is the GUID in its
///     default "D" form (the entries' "LR-0007" is a display label).
/// U2. Shift end (S16, SAF-42): the latest end of the weekday's working periods of the site calendar, in the site zone (America/Chicago: 14:30
///     CST on 2027-03-08 = 20:30Z; 14:30 CDT on 2027-03-15 = 19:30Z, the day after the change); no period that day = no shift end (null).
/// U3. Steps (SAF-38): out of order = an earlier code of the layout's ordered sequence has no row. QA reading of the entries (SAF-38-AC1 lists
///     only shutdown, isolation and device_application before verification and expects out_of_order false; AC3 a verification with no
///     shutdown row expects true): the shipped ordered sequence is shutdown, isolation, device_application, verification_of_isolation;
///     energy_hazard_knowledge and stored_energy_relieved are recorded in rule order on screen but do not flag (spec-accuracy finding for the
///     Orchestrator, assumption A11 of the hand-back). The rule itself takes the sequence as data.
/// U4. Close requirements (S39): generic kinds all_in_status, latest_in_status, codes_present (with an alternative), slots_signed; the device
///     message is the entries' "Device T-044 is still applied."; the exchange's "Slot 2 (contractor acknowledged) is not signed.".
/// U5. Handover (spec 3.4): offgoing by the current responsible naming another person, oncoming by exactly that person.
/// </summary>
public sealed class LockoutRulesTests
{
    private const string Chicago = "America/Chicago";
    private static readonly Guid Rec = Guid.Parse("0192f0aa-3700-7000-8000-0000000000a7");
    private static readonly Guid Ana = Guid.Parse("0192f0aa-3700-7000-8000-0000000000a1");
    private static readonly Guid Ben = Guid.Parse("0192f0aa-3700-7000-8000-0000000000b1");
    private static readonly Guid Dan = Guid.Parse("0192f0aa-3700-7000-8000-0000000000d1");
    private static readonly Guid Cole = Guid.Parse("0192f0aa-3700-7000-8000-0000000000c1");

    private static DateTimeOffset Z(int y, int m, int d, int h, int min = 0) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    // ============================================================================ U1 dedupe keys

    [Fact] // SAF-44-AC1: the per-site-local-day key
    public void SAF44_GivenRecordAndLocalDay_WhenKeyBuilt_ThenOpenAtCompletionKey() =>
        Assert.Equal($"lockout_open_at_completion:{Rec}:2027-03-08", LockoutDedupeKeys.OpenAtCompletion(Rec, new DateOnly(2027, 3, 8)));

    [Fact] // SAF-44-AC4: the next local day is a new key
    public void SAF44_GivenNextLocalDay_WhenKeyBuilt_ThenKeyEndsWithThatDay()
    {
        var a = LockoutDedupeKeys.OpenAtCompletion(Rec, new DateOnly(2027, 3, 8));
        var b = LockoutDedupeKeys.OpenAtCompletion(Rec, new DateOnly(2027, 3, 9));
        Assert.NotEqual(a, b);
        Assert.EndsWith(":2027-03-09", b, StringComparison.Ordinal);
    }

    [Fact] // SAF-42-AC1: the shift end key in UTC minutes (14:30 CST = 20:30Z)
    public void SAF42_GivenShiftEnd_WhenKeyBuilt_ThenNoResponsibleKeyInUtcMinutes() =>
        Assert.Equal($"lockout_no_responsible:{Rec}:202703082030", LockoutDedupeKeys.NoResponsible(Rec, Z(2027, 3, 8, 20, 30)));

    [Fact] // SAF-42: a shift end given with an offset is keyed in UTC
    public void SAF42_GivenOffsetShiftEnd_WhenKeyBuilt_ThenUtc() =>
        Assert.Equal($"lockout_no_responsible:{Rec}:202703082030", LockoutDedupeKeys.NoResponsible(Rec, new DateTimeOffset(2027, 3, 8, 14, 30, 0, TimeSpan.FromHours(-6))));

    [Fact] // SAF-40 design: the removal-by-other notice key is per device entry
    public void SAF40_GivenDeviceEntry_WhenKeyBuilt_ThenRemovedByOtherKey() =>
        Assert.Equal($"lockout_removed_by_other:{Ana}", LockoutDedupeKeys.RemovedByOther(Ana));

    [Fact] // the keys fit the notification dedupe_key column (1 to 200 characters)
    public void Keys_GivenAnyRecord_WhenBuilt_ThenWithinColumnLimit()
    {
        Assert.InRange(LockoutDedupeKeys.OpenAtCompletion(Rec, new DateOnly(2027, 12, 31)).Length, 1, 200);
        Assert.InRange(LockoutDedupeKeys.NoResponsible(Rec, Z(2027, 12, 31, 23, 59)).Length, 1, 200);
    }

    // ============================================================================ U2 shift end from the site calendar

    [Fact] // SAF-42-AC1: Plant 1 day shift 06:00-14:30 on Monday 2027-03-08 (CST) ends 20:30Z
    public void SAF42_AC1_GivenDayShift_WhenShiftEndComputed_Then2030Z() =>
        Assert.Equal(Z(2027, 3, 8, 20, 30), LockoutShiftRules.ShiftEndUtc(new DateOnly(2027, 3, 8), [new(new TimeOnly(6, 0), new TimeOnly(14, 30))], Chicago));

    [Fact] // SAF-42 / DST: on 2027-03-15 (CDT, after the 2027-03-14 change) 14:30 local is 19:30Z
    public void SAF42_GivenDaylightTime_WhenShiftEndComputed_Then1930Z() =>
        Assert.Equal(Z(2027, 3, 15, 19, 30), LockoutShiftRules.ShiftEndUtc(new DateOnly(2027, 3, 15), [new(new TimeOnly(6, 0), new TimeOnly(14, 30))], Chicago));

    [Fact] // SAF-42 / S16: two periods (a split day) - the latest end is the shift end
    public void SAF42_GivenSplitDay_WhenShiftEndComputed_ThenLatestEnd() =>
        Assert.Equal(Z(2027, 3, 8, 23, 0), LockoutShiftRules.ShiftEndUtc(new DateOnly(2027, 3, 8),
            [new(new TimeOnly(13, 0), new TimeOnly(17, 0)), new(new TimeOnly(6, 0), new TimeOnly(11, 0))], Chicago));

    [Fact] // SAF-42-AC6: no period that day - no shift end (nothing is invented)
    public void SAF42_AC6_GivenNoPeriod_WhenShiftEndComputed_ThenNull() =>
        Assert.Null(LockoutShiftRules.ShiftEndUtc(new DateOnly(2027, 3, 8), [], Chicago));

    [Fact] // SAF-42-AC1: 20:35Z after the 20:30Z end, opened 13:10Z, no responsible: due; 20:25Z: not yet
    public void SAF42_AC1_GivenNoResponsible_WhenAfterShiftEnd_ThenDueElseNot()
    {
        var end = Z(2027, 3, 8, 20, 30);
        Assert.True(LockoutShiftRules.AlertDue(Z(2027, 3, 8, 20, 35), end, Z(2027, 3, 8, 13, 10), hasCurrentResponsible: false));
        Assert.True(LockoutShiftRules.AlertDue(end, end, Z(2027, 3, 8, 13, 10), hasCurrentResponsible: false));
        Assert.False(LockoutShiftRules.AlertDue(Z(2027, 3, 8, 20, 25), end, Z(2027, 3, 8, 13, 10), hasCurrentResponsible: false));
    }

    [Fact] // SAF-42-AC2: a current responsible (handover done) - no alert; a record opened after the shift end - no alert; no shift end - no alert
    public void SAF42_GivenResponsibleOrLateOpenOrNoShiftEnd_WhenChecked_ThenNoAlert()
    {
        var end = Z(2027, 3, 8, 20, 30);
        Assert.False(LockoutShiftRules.AlertDue(Z(2027, 3, 8, 20, 35), end, Z(2027, 3, 8, 13, 10), hasCurrentResponsible: true));
        Assert.False(LockoutShiftRules.AlertDue(Z(2027, 3, 8, 20, 50), end, Z(2027, 3, 8, 20, 40), hasCurrentResponsible: false));
        Assert.False(LockoutShiftRules.AlertDue(Z(2027, 3, 8, 20, 35), null, Z(2027, 3, 8, 13, 10), hasCurrentResponsible: false));
    }

    // ============================================================================ removal, participants, actor

    [Fact] // SAF-39-AC1: the applier removes her own device
    public void SAF39_AC1_GivenApplier_WhenRemoving_ThenRemoved()
    {
        var d = LockoutEntryRules.Remove(LockoutValues.Applied, Ana, Ana);
        Assert.True(d.Allowed);
        Assert.Equal(LockoutValues.Removed, d.Outcome);
    }

    [Fact] // SAF-39-AC2: another person is 403 removal_by_applier_only
    public void SAF39_AC2_GivenOtherPerson_WhenRemoving_Then403()
    {
        var d = LockoutEntryRules.Remove(LockoutValues.Applied, Ben, Ana);
        Assert.Equal((403, LockoutCodes.RemovalByApplierOnly), (d.Status, d.Code));
    }

    [Theory] // SAF-39-AC6 / SAF-40-AC6: a removed device takes no second move (forward only), whoever asks
    [InlineData("removed")]
    [InlineData("removed_by_other")]
    public void SAF39_AC6_GivenRemovedDevice_WhenRemovedAgain_Then409AlreadyRemoved(string status)
    {
        Assert.Equal((409, LockoutCodes.EntryAlreadyRemoved), (LockoutEntryRules.Remove(status, Ana, Ana).Status, LockoutEntryRules.Remove(status, Ana, Ana).Code));
        var other = LockoutEntryRules.RemoveByOther(status, exceptionDefined: true, callerHoldsApprove: true);
        Assert.Equal((409, LockoutCodes.EntryAlreadyRemoved), (other.Status, other.Code));
    }

    [Fact] // SAF-40-AC1/AC2/AC3: approve first (403 forbidden), then the exception flag (409), then allowed removed_by_other
    public void SAF40_GivenRemovalByOther_WhenDecided_ThenOrderOfChecks()
    {
        var noApprove = LockoutEntryRules.RemoveByOther(LockoutValues.Applied, exceptionDefined: false, callerHoldsApprove: false);
        Assert.Equal((403, LockoutCodes.Forbidden), (noApprove.Status, noApprove.Code));
        var noException = LockoutEntryRules.RemoveByOther(LockoutValues.Applied, exceptionDefined: false, callerHoldsApprove: true);
        Assert.Equal((409, LockoutCodes.RemovalExceptionNotDefined), (noException.Status, noException.Code));
        var ok = LockoutEntryRules.RemoveByOther(LockoutValues.Applied, exceptionDefined: true, callerHoldsApprove: true);
        Assert.True(ok.Allowed);
        Assert.Equal(LockoutValues.RemovedByOther, ok.Outcome);
    }

    private static RemovalFacts Facts(string? by = "Plant manager L. Gray", string? efforts = "Called mobile twice and left voicemail; spouse reached at 16:30, Ana is off site",
        string? informed = "before_resuming", DateTimeOffset? informedAt = null, DateTimeOffset? verifiedAt = null) =>
        new(by, verifiedAt ?? Z(2027, 3, 8, 22, 20), efforts, informed, informedAt);

    [Fact] // SAF-40-AC1: the three facts of the entry are valid
    public void SAF40_AC1_GivenEntryFacts_WhenValidated_ThenValid() => Assert.Empty(LockoutEntryRules.FactsInvalid(Facts(), Z(2027, 3, 8, 22, 40)));

    [Fact] // SAF-40-AC3: contactEfforts "tried" (5 characters) names the field and the range
    public void SAF40_AC3_GivenShortEfforts_WhenValidated_ThenNamed() =>
        Assert.Contains("contactEfforts needs 10 to 1000 characters", LockoutEntryRules.FactsInvalid(Facts(efforts: "tried"), Z(2027, 3, 8, 22, 40)));

    [Theory] // SAF-40 design boundaries: contactEfforts 9 / 10 / 1000 / 1001 (trimmed), whitespace only
    [InlineData(9, false)]
    [InlineData(10, true)]
    [InlineData(1000, true)]
    [InlineData(1001, false)]
    public void SAF40_GivenEffortsLength_WhenValidated_ThenBoundary(int length, bool valid) =>
        Assert.Equal(valid, !LockoutEntryRules.FactsInvalid(Facts(efforts: new string('e', length)), Z(2027, 3, 8, 22, 40)).Any(p => p.StartsWith("contactEfforts", StringComparison.Ordinal)));

    [Fact] // SAF-40: whitespace-only efforts and a 1-character verifier are invalid; the verifier at 2 and 200 characters is valid, 201 is not
    public void SAF40_GivenBlankOrShortFields_WhenValidated_ThenEachNamed()
    {
        var now = Z(2027, 3, 8, 22, 40);
        Assert.Contains(LockoutEntryRules.FactsInvalid(Facts(efforts: "            "), now), p => p.StartsWith("contactEfforts", StringComparison.Ordinal));
        Assert.Contains(LockoutEntryRules.FactsInvalid(Facts(by: "L"), now), p => p.StartsWith("verifiedBy", StringComparison.Ordinal));
        Assert.DoesNotContain(LockoutEntryRules.FactsInvalid(Facts(by: "LG"), now), p => p.StartsWith("verifiedBy", StringComparison.Ordinal));
        Assert.DoesNotContain(LockoutEntryRules.FactsInvalid(Facts(by: new string('v', 200)), now), p => p.StartsWith("verifiedBy", StringComparison.Ordinal));
        Assert.Contains(LockoutEntryRules.FactsInvalid(Facts(by: new string('v', 201)), now), p => p.StartsWith("verifiedBy", StringComparison.Ordinal));
        Assert.Contains(LockoutEntryRules.FactsInvalid(Facts(by: null), now), p => p.StartsWith("verifiedBy", StringComparison.Ordinal));
    }

    [Fact] // SAF-40: verifiedAt after now is invalid; applierInformed outside the two choices is invalid; informed needs informedAt
    public void SAF40_GivenFutureVerificationOrBadChoice_WhenValidated_ThenNamed()
    {
        var now = Z(2027, 3, 8, 22, 40);
        Assert.Contains(LockoutEntryRules.FactsInvalid(Facts(verifiedAt: now.AddMinutes(1)), now), p => p.StartsWith("verifiedAt", StringComparison.Ordinal));
        Assert.Contains(LockoutEntryRules.FactsInvalid(Facts(informed: "maybe"), now), p => p.StartsWith("applierInformed", StringComparison.Ordinal));
        Assert.Contains(LockoutEntryRules.FactsInvalid(Facts(informed: "informed"), now), p => p.StartsWith("informedAt", StringComparison.Ordinal));
        Assert.Empty(LockoutEntryRules.FactsInvalid(Facts(informed: "informed", informedAt: now.AddMinutes(-5)), now));
    }

    [Fact] // SAF-41-AC2: leaving with an applied device is 409 participant_has_applied_device; with none it is allowed
    public void SAF41_AC2_GivenAppliedDevice_WhenLeaving_Then409ElseLeft()
    {
        var refused = LockoutEntryRules.Leave(1);
        Assert.Equal((409, LockoutCodes.ParticipantHasAppliedDevice), (refused.Status, refused.Code));
        Assert.True(LockoutEntryRules.Leave(0).Allowed);
    }

    [Fact] // SAF-37-AC2 / SAF-41-AC2: an entry names the caller only (422 entry_actor_is_caller)
    public void SAF37_AC2_GivenOtherPersonNamed_WhenChecked_Then422()
    {
        var d = LockoutEntryRules.ActorIsCaller(Ben, Ana);
        Assert.Equal((422, LockoutCodes.EntryActorIsCaller), (d.Status, d.Code));
        Assert.True(LockoutEntryRules.ActorIsCaller(Ben, Ben).Allowed);
        Assert.True(LockoutEntryRules.ActorIsCaller(Ben, null).Allowed);
    }

    // ============================================================================ U3 steps

    private static readonly string[] Ordered = ["shutdown", "isolation", "device_application", "verification_of_isolation"];

    [Fact] // SAF-38-AC1: shutdown, isolation, device_application recorded: the verification is in order
    public void SAF38_AC1_GivenEarlierStepsRecorded_WhenVerification_ThenInOrder() =>
        Assert.False(LockoutStepRules.IsOutOfOrder("verification_of_isolation", Ordered, ["shutdown", "isolation", "device_application"]));

    [Fact] // SAF-38-AC3: no shutdown row: the verification is out of order (flagged, never refused)
    public void SAF38_AC3_GivenNoShutdown_WhenVerification_ThenOutOfOrder() =>
        Assert.True(LockoutStepRules.IsOutOfOrder("verification_of_isolation", Ordered, ["isolation", "device_application"]));

    [Fact] // SAF-38 design: a skipped earlier step counts as recorded; the first code of the sequence is never out of order; a code outside the sequence never is
    public void SAF38_GivenSkippedOrFirstOrUnordered_WhenChecked_ThenNotOutOfOrder()
    {
        Assert.False(LockoutStepRules.IsOutOfOrder("shutdown", Ordered, []));
        Assert.False(LockoutStepRules.IsOutOfOrder("stored_energy_relieved", Ordered, []));
        Assert.False(LockoutStepRules.IsOutOfOrder("verification_continues", Ordered, []));
        Assert.True(LockoutStepRules.IsOutOfOrder("isolation", Ordered, []));
    }

    private static readonly DateTimeOffset Opened = Z(2027, 3, 8, 13, 10);
    private static readonly DateTimeOffset At = Z(2027, 3, 8, 13, 30);

    [Theory] // SAF-38-AC2: a skip needs 3 to 500 characters (trimmed); boundaries 2/3/500/501, empty, whitespace
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("ab", false)]
    [InlineData("abc", true)]
    [InlineData("  ab  ", false)]
    public void SAF38_AC2_GivenSkipReason_WhenChecked_ThenSkipReasonRequiredUnlessValid(string? reason, bool valid) =>
        Assert.Equal(valid ? null : LockoutCodes.SkipReasonRequired, LockoutStepRules.Problem("stored_energy_relieved", "skipped", reason, null, null, null, Opened, At));

    [Fact] // SAF-38-AC2: 500 characters accepted, 501 refused
    public void SAF38_AC2_GivenLongSkipReason_WhenChecked_ThenBoundary()
    {
        Assert.Null(LockoutStepRules.Problem("shutdown", "skipped", new string('r', 500), null, null, null, Opened, At));
        Assert.Equal(LockoutCodes.SkipReasonRequired, LockoutStepRules.Problem("shutdown", "skipped", new string('r', 501), null, null, null, Opened, At));
    }

    [Fact] // SAF-38-AC1: the verification needs a method and verifiedAt between the opening and now; other needs a note
    public void SAF38_AC1_GivenVerification_WhenChecked_ThenMethodAndTimeRequired()
    {
        const string v = "verification_of_isolation";
        Assert.Null(LockoutStepRules.Problem(v, "done", null, "try_start", null, Z(2027, 3, 8, 13, 25), Opened, At));
        Assert.Equal(LockoutCodes.FieldsInvalid, LockoutStepRules.Problem(v, "done", null, null, null, Z(2027, 3, 8, 13, 25), Opened, At));
        Assert.Equal(LockoutCodes.FieldsInvalid, LockoutStepRules.Problem(v, "done", null, "try_start", null, null, Opened, At));
        Assert.Equal(LockoutCodes.FieldsInvalid, LockoutStepRules.Problem(v, "done", null, "try_start", null, At.AddMinutes(1), Opened, At));
        Assert.Equal(LockoutCodes.FieldsInvalid, LockoutStepRules.Problem(v, "done", null, "try_start", null, Opened.AddMinutes(-1), Opened, At));
        Assert.Equal(LockoutCodes.FieldsInvalid, LockoutStepRules.Problem(v, "done", null, "guess", null, Z(2027, 3, 8, 13, 25), Opened, At));
        Assert.Equal(LockoutCodes.FieldsInvalid, LockoutStepRules.Problem(v, "done", null, "other", null, Z(2027, 3, 8, 13, 25), Opened, At));
        Assert.Null(LockoutStepRules.Problem(v, "done", null, "other", "Voltage tester on the load side", Z(2027, 3, 8, 13, 25), Opened, At));
    }

    [Fact] // SAF-38 design: open only for verification_continues; an unknown code is invalid; release steps are valid codes
    public void SAF38_GivenOpenOrUnknownCode_WhenChecked_ThenFieldsInvalid()
    {
        Assert.Null(LockoutStepRules.Problem("verification_continues", "open", null, null, null, null, Opened, At));
        Assert.Equal(LockoutCodes.FieldsInvalid, LockoutStepRules.Problem("shutdown", "open", null, null, null, null, Opened, At));
        Assert.Equal(LockoutCodes.FieldsInvalid, LockoutStepRules.Problem("shutdown_now", "done", null, null, null, null, Opened, At));
        Assert.Null(LockoutStepRules.Problem("area_inspected", "done", null, null, null, null, Opened, At));
    }

    [Theory] // SAF-38-AC4: verification continues ends with work_ended or hazard_ended only
    [InlineData("work_ended", true)]
    [InlineData("hazard_ended", true)]
    [InlineData("tired", false)]
    [InlineData(null, false)]
    public void SAF38_AC4_GivenContinuesReason_WhenEnded_ThenOnlyTwoReasons(string? reason, bool valid) =>
        Assert.Equal(valid ? null : LockoutCodes.FieldsInvalid, LockoutStepRules.EndProblem(reason));

    // ============================================================================ U5 handover

    [Fact] // SAF-42-AC2: Ana (current) hands over to Dan: pending; Dan accepts: transferred
    public void SAF42_AC2_GivenCurrentAndIncoming_WhenBothAcknowledge_ThenTransferred()
    {
        var off = LockoutHandoverRules.Decide(Ana, null, "offgoing", Ana, Dan);
        Assert.True(off.Allowed);
        Assert.Equal("pending", off.Outcome);
        var on = LockoutHandoverRules.Decide(Ana, Dan, "oncoming", Dan, null);
        Assert.True(on.Allowed);
        Assert.Equal("transferred", on.Outcome);
    }

    [Fact] // SAF-42-AC3: Cole accepting Dan's handover is 403 not_the_incoming_employee; Ana naming herself is 409 handover_same_person
    public void SAF42_AC3_GivenWrongOrSamePerson_WhenAcknowledging_ThenRefused()
    {
        var cole = LockoutHandoverRules.Decide(Ana, Dan, "oncoming", Cole, null);
        Assert.Equal((403, LockoutCodes.NotTheIncomingEmployee), (cole.Status, cole.Code));
        var self = LockoutHandoverRules.Decide(Ana, null, "offgoing", Ana, Ana);
        Assert.Equal((409, LockoutCodes.HandoverSamePerson), (self.Status, self.Code));
    }

    [Fact] // spec 3.4: only the current responsible hands over; an oncoming with nothing pending is refused; an unknown side is 422
    public void SAF42_GivenNotCurrentOrNothingPending_WhenAcknowledging_ThenRefused()
    {
        var notCurrent = LockoutHandoverRules.Decide(Ana, null, "offgoing", Ben, Dan);
        Assert.Equal((403, LockoutCodes.NotTheCurrentResponsible), (notCurrent.Status, notCurrent.Code));
        var nothing = LockoutHandoverRules.Decide(Ana, null, "oncoming", Dan, null);
        Assert.Equal((409, LockoutCodes.NoHandoverPending), (nothing.Status, nothing.Code));
        var noTarget = LockoutHandoverRules.Decide(Ana, null, "offgoing", Ana, null);
        Assert.False(noTarget.Allowed);
        var side = LockoutHandoverRules.Decide(Ana, null, "sideways", Ana, Dan);
        Assert.Equal((422, LockoutCodes.FieldsInvalid), (side.Status, side.Code));
    }

    // ============================================================================ U4 close requirements (S39, data driven)

    private static readonly CloseRequirement Devices = new("all_in_status", "device", ["removed", "removed_by_other"], Message: "Device {code} is still applied.");
    private static readonly CloseRequirement StepsLatest = new("latest_in_status", "step", ["done", "skipped"]);
    private static readonly CloseRequirement Release = new("codes_present", "step", ["done", "skipped"], ["area_inspected", "employees_positioned"]);
    private static readonly CloseRequirement NotifiedAfter = new("codes_present", "step", ["skipped"], ["affected_notified_after"],
        Or: new CloseRequirement("codes_present", "notification", null, ["after"]));
    private static readonly CloseRequirement[] Lockout = [Devices, StepsLatest, Release, NotifiedAfter];

    private static CloseFacts Cf(params CloseEntry[] entries) => new(entries, []);

    private static CloseEntry[] CleanRelease(int seq) =>
    [
        new("step", "area_inspected", "done", seq), new("step", "employees_positioned", "done", seq + 1), new("notification", "after", "recorded", seq + 2),
    ];

    [Fact] // SAF-39-AC3 / SAF-44-AC3: T-044 still applied is named in the entries' text
    public void SAF39_AC3_GivenAppliedDevice_WhenClosing_ThenDeviceNamed()
    {
        var open = PackCloseRequirements.OpenItems(Lockout, Cf([new("device", "L-118", "removed", 1), new("device", "T-044", "applied", 2), .. CleanRelease(3)]));
        Assert.Equal(["Device T-044 is still applied."], open);
    }

    [Fact] // SAF-39-AC3: every device removed (by the applier or by another), release steps done, after notice recorded: nothing open
    public void SAF39_AC3_GivenAllRemovedAndReleased_WhenClosing_ThenNothingOpen() =>
        Assert.Empty(PackCloseRequirements.OpenItems(Lockout, Cf([new("device", "L-118", "removed", 1), new("device", "T-044", "removed_by_other", 2), .. CleanRelease(3)])));

    [Fact] // SAF-38-AC4: an open verification_continues is listed by its code; ended (latest done) it is not
    public void SAF38_AC4_GivenOpenVerificationContinues_WhenClosing_ThenListed()
    {
        var open = PackCloseRequirements.OpenItems(Lockout, Cf([new("step", "verification_continues", "open", 1), .. CleanRelease(2)]));
        Assert.Equal(["verification_continues"], open);
        Assert.Empty(PackCloseRequirements.OpenItems(Lockout, Cf([new("step", "verification_continues", "open", 1), new("step", "verification_continues", "done", 5), .. CleanRelease(2)])));
    }

    [Fact] // SAF-38 design: the latest row by seq is current - a skip later recorded done satisfies; done later skipped (reason) also satisfies
    public void SAF38_GivenSeveralRowsOfOneCode_WhenClosing_ThenLatestBySeqDecides() =>
        Assert.Empty(PackCloseRequirements.OpenItems(Lockout, Cf([new("step", "shutdown", "skipped", 1), new("step", "shutdown", "done", 2), .. CleanRelease(3)])));

    [Fact] // SAF-39-AC4: a missing area_inspected keeps the close refused (named); the after notice is satisfied by a skipped step instead of a notice
    public void SAF39_AC4_GivenMissingReleaseStep_WhenClosing_ThenNamed()
    {
        var open = PackCloseRequirements.OpenItems(Lockout, Cf(new("step", "employees_positioned", "done", 1), new("step", "affected_notified_after", "skipped", 2)));
        Assert.Equal(["area_inspected"], open);
    }

    [Fact] // SAF-39 design: no after notice and no skip of affected_notified_after - listed; a before notice does not satisfy it
    public void SAF39_GivenNoAfterNotice_WhenClosing_ThenListed()
    {
        var open = PackCloseRequirements.OpenItems(Lockout, Cf(new("step", "area_inspected", "done", 1), new("step", "employees_positioned", "done", 2), new("notification", "before", "recorded", 3)));
        Assert.Equal(["affected_notified_after"], open);
    }

    [Fact] // the order of the open items: requirement order, then entry order
    public void Close_GivenSeveralOpen_WhenEvaluated_ThenRequirementThenEntryOrder()
    {
        var open = PackCloseRequirements.OpenItems(Lockout, Cf(new("device", "L-118", "applied", 1), new("device", "T-044", "applied", 2), new("step", "verification_continues", "open", 3)));
        Assert.Equal(["Device L-118 is still applied.", "Device T-044 is still applied.", "verification_continues", "area_inspected", "employees_positioned", "affected_notified_after"], open);
    }

    [Fact] // SAF-43-AC3: slots_signed [1, 2] with slot 1 only: "Slot 2 (contractor acknowledged) is not signed."
    public void SAF43_AC3_GivenOnlySlotOne_WhenClosing_ThenSlotTwoNamed()
    {
        var requires = new[] { new CloseRequirement("slots_signed", Slots: [1, 2]) };
        var labels = new Dictionary<int, string> { [1] = "on-site employer informed", [2] = "contractor acknowledged" };
        Assert.Equal(["Slot 2 (contractor acknowledged) is not signed."], PackCloseRequirements.OpenItems(requires, new CloseFacts([], [1], labels)));
        Assert.Empty(PackCloseRequirements.OpenItems(requires, new CloseFacts([], [1, 2], labels)));
    }

    [Fact] // no requirements (every other pack type): nothing open, whatever the entries
    public void Close_GivenNoRequirements_WhenEvaluated_ThenNothingOpen() =>
        Assert.Empty(PackCloseRequirements.OpenItems([], Cf(new CloseEntry("device", "L-118", "applied", 1))));
}
