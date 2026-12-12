// Run 3 R6b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R6B (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public sealed record ReopenFacts(string Status, bool? SealedRegulated, string CloseoutLevel, bool TypeRegulatedLive, DateTimeOffset? LastClosedAt);
//   public sealed record ReopenVerdict(bool Allowed, string? Code, string? Reason, DateOnly? LastAllowedDate);
//   public static class ReopenRules
//   {
//       public const string SealedRegulatedCode = "wo_sealed_regulated";
//       public const string WindowCode = "wo_reopen_window";
//       public const string RegulatedReason = "Regulated records take addenda only";
//       // F91/F108: the snapshot when present (closed after M041); else the live rule (level regulated_inspection or the type flag)
//       public static bool IsSealedRegulated(bool? snapshot, string closeoutLevel, bool typeRegulatedLive);
//       // F108 guard order: not Closed -> Code wo_invalid_transition; sealed regulated -> SealedRegulatedCode (whatever the window);
//       // now - LastClosedAt > windowDays (inclusive: exactly windowDays is inside) -> WindowCode with LastAllowedDate (UTC date of
//       // LastClosedAt + windowDays); else Allowed. The window comes in as a number (rule data), never a literal.
//       public static ReopenVerdict Check(ReopenFacts facts, int windowDays, DateTimeOffset now);
//       public static int DaysLeft(DateTimeOffset lastClosedAt, int windowDays, DateTimeOffset now);   // whole days, never below 0
//       // V6 at reopen: the round states that become superseded (every state but superseded itself)
//       public static bool SupersededAtReopen(string roundState);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R6b: the reopen guard as a pure function (WOM-31 AC1, AC3; WOM-30 AC4; Closeout spec 6.3 SL5, 6.1 V6; contract F90, F91, F108).
/// ReopenTests (integration) proves the HTTP side, the supersede and the cost.
/// </summary>
public sealed class ReopenRulesTests
{
    private static readonly DateTimeOffset Closed = new(2026, 10, 21, 15, 40, 0, TimeSpan.Zero);
    private const int Window = 7;

    private static ReopenFacts Facts(bool? snapshot = false, string level = "routine", bool typeRegulated = false, string status = "closed", DateTimeOffset? closedAt = null) =>
        new(status, snapshot, level, typeRegulated, closedAt ?? Closed);

    [Fact] // WOM-31-AC1: a plain Closed order one day after closing may be reopened
    public void WOM31_AC1_GivenPlainOrderInsideWindow_WhenChecked_ThenAllowed()
    {
        var v = ReopenRules.Check(Facts(), Window, Closed.AddDays(1));
        Assert.True(v.Allowed);
        Assert.Null(v.Code);
    }

    [Theory] // WOM-31-AC3 window boundaries (inclusive). Run 4 R1b CO-1 (CSE-15 ruling 3, disclosed edit): the window is business dates, so
             // seconds past day 7 are still inside on the last allowed date; the next date is outside (was: one second past is outside)
    [InlineData(0, true)]
    [InlineData(6.99, true)]
    [InlineData(7, true)]
    [InlineData(7.00002, true)]
    [InlineData(8, false)]
    [InlineData(30, false)]
    public void WOM31_AC3_GivenAge_WhenChecked_ThenWindowInclusive(double days, bool allowed)
    {
        var v = ReopenRules.Check(Facts(), Window, Closed.AddDays(days));
        Assert.Equal(allowed, v.Allowed);
        if (!allowed)
        {
            Assert.Equal(ReopenRules.WindowCode, v.Code);
            Assert.Equal(new DateOnly(2026, 10, 28), v.LastAllowedDate);
        }
    }

    [Theory] // F90 rule data: the window is an input (1 and 365 are the settings range); nothing assumes 7
    [InlineData(1, 1.5, false)]
    [InlineData(1, 0.5, true)]
    [InlineData(365, 300, true)]
    [InlineData(14, 10, true)]
    public void WOM31_GivenWindowSetting_WhenChecked_ThenSettingGoverns(int window, double days, bool allowed) =>
        Assert.Equal(allowed, ReopenRules.Check(Facts(), window, Closed.AddDays(days)).Allowed);

    [Theory] // WOM-30-AC4 / WOM-31-AC3 / F91: sealed regulated is refused 409 wo_sealed_regulated with the words, inside or outside the window (regulated wins)
    [InlineData(1)]
    [InlineData(40)]
    public void WOM31_AC3_GivenSealedRegulated_WhenChecked_ThenRegulatedCodeFirst(double days)
    {
        var v = ReopenRules.Check(Facts(snapshot: true), Window, Closed.AddDays(days));
        Assert.False(v.Allowed);
        Assert.Equal("wo_sealed_regulated", v.Code);
        Assert.Equal("Regulated records take addenda only", v.Reason);
        Assert.Equal(ReopenRules.RegulatedReason, v.Reason);
    }

    [Theory] // F91: the snapshot governs when present; the live rule (level or type flag) only for orders closed before M041 (null)
    [InlineData(true, "routine", false, true)]
    [InlineData(false, "regulated_inspection", true, false)] // closed plain; a later type flag or level reading never rewrites it
    [InlineData(null, "regulated_inspection", false, true)]
    [InlineData(null, "routine", true, true)]
    [InlineData(null, "routine", false, false)]
    [InlineData(null, "breakdown", false, false)]
    public void WOM31_GivenSnapshotOrLiveRule_WhenRead_ThenSnapshotFirst(bool? snapshot, string level, bool typeRegulated, bool sealedRegulated) =>
        Assert.Equal(sealedRegulated, ReopenRules.IsSealedRegulated(snapshot, level, typeRegulated));

    [Theory] // WO15: only a Closed order is reopened
    [InlineData("completed")]
    [InlineData("in_progress")]
    [InlineData("cancelled")]
    public void WOM31_GivenNotClosed_WhenChecked_ThenRefused(string status)
    {
        var v = ReopenRules.Check(Facts(status: status), Window, Closed.AddDays(1));
        Assert.False(v.Allowed);
        Assert.NotEqual(ReopenRules.SealedRegulatedCode, v.Code);
        Assert.NotEqual(ReopenRules.WindowCode, v.Code);
    }

    [Theory] // scr-wom-closeout reopen mode "days left in the window": whole days, never negative
    [InlineData(0, 7)]
    [InlineData(1, 6)]
    [InlineData(6.5, 0)]
    [InlineData(7, 0)]
    [InlineData(12, 0)]
    public void WOM31_GivenAge_WhenDaysLeft_ThenWholeDaysNotNegative(double days, int left) =>
        Assert.Equal(left, ReopenRules.DaysLeft(Closed, Window, Closed.AddDays(days)));

    [Theory] // V6 at reopen: every live or decided round becomes superseded; an already superseded one stays as it is
    [InlineData("recorded", true)]
    [InlineData("certified", true)]
    [InlineData("verified", true)]
    [InlineData("remote_verified", true)]
    [InlineData("superseded", false)]
    public void WOM31_AC2_GivenRoundState_WhenReopened_ThenSuperseded(string state, bool superseded) => Assert.Equal(superseded, ReopenRules.SupersededAtReopen(state));
}
