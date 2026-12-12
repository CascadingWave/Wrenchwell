using Wrenchwell.Modules.Retention;

namespace Wrenchwell.Tests.Unit.Run13;

/// <summary>
/// Run 13 Gate 4 CSE supplement, CS13-26 (staged, red first). PackOfflineHoldRule.Unverified (FleetR5Rules.cs:32-37 at 6bf2429a) trusts a
/// holdCheckAsOf that is later than the capture, or later than the server's receipt: capturedAt - asOf is negative (never stale) and the window
/// (asOf, receivedAt] is empty or too late (no hold is ever found), so the report is stored unflagged. A hold check made after the capture says
/// nothing about the hold status at the capture, so the server must treat it as unverified (or the request is refused before the rule; see
/// G4CsSuppOfflineTests). Dates are scenario-year dates, as in FleetR5RulesTests.
/// </summary>
public sealed class G4CsSuppOfflineRuleTests
{
    private static readonly int Y = DateTime.UtcNow.Year + 1;

    private static DateTimeOffset T(int month, int day, int hour, int minute = 0) => new(Y, month, day, hour, minute, 0, TimeSpan.FromHours(-6));

    [Fact] // CS13-26 (red): capture 14:10, holdCheckAsOf 23:00 (after the capture and after the 18:40 receipt), a hold placed at 13:50 -> unverified
    public void CS13_26_GivenAsOfAfterReceipt_WhenCompared_ThenUnverified() =>
        Assert.True(PackOfflineHoldRule.Unverified(T(3, 2, 14, 10), T(3, 2, 23), 60, T(3, 2, 18, 40), [T(3, 2, 13, 50)]));

    [Fact] // CS13-26 (red): capture 14:10, holdCheckAsOf 14:30 (after the capture, before the receipt), a hold placed at 14:20 -> unverified
    public void CS13_26_GivenAsOfAfterCapture_WhenCompared_ThenUnverified() =>
        Assert.True(PackOfflineHoldRule.Unverified(T(3, 2, 14, 10), T(3, 2, 14, 30), 60, T(3, 2, 18, 40), [T(3, 2, 14, 20)]));

    [Fact] // CS13-26 control (green today, must stay green): a fresh check before the capture and no hold since -> verified
    public void CS13_26_NC_GivenFreshAsOfBeforeCapture_WhenCompared_ThenVerified() =>
        Assert.False(PackOfflineHoldRule.Unverified(T(3, 2, 14, 10), T(3, 2, 13, 40), 60, T(3, 2, 18, 40), []));
}
