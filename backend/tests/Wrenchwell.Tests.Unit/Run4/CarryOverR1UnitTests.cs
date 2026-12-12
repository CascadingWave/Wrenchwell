using System.Globalization;
using System.Reflection;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run4;

/// <summary>
/// Run 4 R1b, CO-1 (CSE-15, F19): the reopen guard counts the window from the FIRST close by business date in the site zone (CO-1 AC1, AC2;
/// Chicago 23:50 and a DST change inside the window). Pure function, fake "now".
/// Expected contract (QA proposal; the R1b types do not exist yet, so the facts are built and the guard called by reflection and this file
/// compiles today - red until the Developer adds them; parameter names are matched case-insensitively):
///   ReopenFacts gains FirstClosedAt (DateTimeOffset?) and the site zone (a string parameter named SiteTimeZone, TimeZone, SiteTzId or ZoneId);
///   ReopenRules.Check(facts, windowDays, now) (a separate zone string parameter is also accepted) answers LastAllowedDate = the site-local date
///   of FirstClosedAt + windowDays, Allowed while the site-local date of now is not after it, and a Reason naming that date (yyyy-MM-dd) and
///   the zone label.
/// CO-4 AC1 (ContactMailer log text) is in the integration project (Run4/CarryOverR1Tests.CO4_AC1...): ContactMailer reads the mail server
/// through the tenant AppDbContext and MailSettingsService, which have no database-free form.
/// </summary>
public sealed class CarryOverR1UnitTests
{
    private const string Chicago = "America/Chicago";
    private const int Window = 7;

    private static readonly string[] ZoneNames = ["sitetimezone", "timezone", "sitetzid", "zoneid", "sitezone", "zone"];

    private static DateTimeOffset At(int y, int m, int d, int h, int min, string zone = Chicago) =>
        SiteDateMath.ResolveLocalTime(new DateOnly(y, m, d), new TimeOnly(h, min), zone);

    private static object? ArgFor(ParameterInfo p, DateTimeOffset firstClose, DateTimeOffset lastClose, string zone)
    {
        var n = p.Name!.ToLowerInvariant();
        if (n == "status") return WorkOrderStatuses.Closed;
        if (n == "sealedregulated") return (bool?)false;
        if (n == "closeoutlevel") return "routine";
        if (n == "typeregulatedlive") return false;
        if (n == "lastclosedat") return (DateTimeOffset?)lastClose;
        if (n == "firstclosedat") return (DateTimeOffset?)firstClose;
        if (ZoneNames.Contains(n)) return zone;
        if (p.HasDefaultValue) return p.DefaultValue;
        throw new InvalidOperationException($"ReopenFacts parameter '{p.Name}' is not part of the QA contract");
    }

    private static object Facts(DateTimeOffset firstClose, DateTimeOffset lastClose, string zone = Chicago)
    {
        var ctor = typeof(ReopenFacts).GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var ps = ctor.GetParameters();
        Assert.True(ps.Any(p => string.Equals(p.Name, "FirstClosedAt", StringComparison.OrdinalIgnoreCase)), "contract: ReopenFacts carries FirstClosedAt (CO-1, F19)");
        Assert.True(ps.Any(p => ZoneNames.Contains(p.Name!.ToLowerInvariant())), "contract: ReopenFacts carries the site zone (CO-1-AC2)");
        return ctor.Invoke([.. ps.Select(p => ArgFor(p, firstClose, lastClose, zone))]);
    }

    private static ReopenVerdict Check(object facts, int windowDays, DateTimeOffset now, string zone = Chicago)
    {
        var method = typeof(ReopenRules).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == "Check" && m.ReturnType == typeof(ReopenVerdict))
            .OrderByDescending(m => m.GetParameters().Length).First();
        var args = method.GetParameters().Select(p => p.ParameterType == typeof(ReopenFacts) ? facts
            : p.ParameterType == typeof(int) ? (object)windowDays
            : p.ParameterType == typeof(DateTimeOffset) ? (object)now
            : p.ParameterType == typeof(string) ? (object)zone
            : throw new InvalidOperationException($"ReopenRules.Check parameter '{p.Name}' is not part of the QA contract")).ToArray();
        return (ReopenVerdict)method.Invoke(null, args)!;
    }

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static void AssertRefusedNaming(ReopenVerdict v, DateOnly lastAllowed)
    {
        Assert.False(v.Allowed);
        Assert.Equal(ReopenRules.WindowCode, v.Code);
        Assert.Equal(lastAllowed, v.LastAllowedDate);
        Assert.Contains(Day(lastAllowed), v.Reason ?? string.Empty, StringComparison.Ordinal);
        Assert.Matches("America/Chicago|\\bCST\\b|\\bCDT\\b|Central", v.Reason ?? string.Empty);
    }

    // ============================================================================ CO-1-AC1 window from the first close

    [Fact] // CO-1-AC1: first closed Monday 2 Nov, reopened, closed again Friday 6 Nov: on Tuesday 10 Nov the reopen is refused (window ended 9 Nov = first close + 7), the reason names 2026-11-09 and the zone; the second close did not restart the window
    public void CO1_AC1_GivenSecondClose_WhenReopenedAfterFirstCloseWindow_ThenRefusedNamingLastAllowedDate()
    {
        var facts = Facts(At(2026, 11, 2, 9, 0), At(2026, 11, 6, 15, 0));

        var v = Check(facts, Window, At(2026, 11, 10, 10, 0));

        AssertRefusedNaming(v, new DateOnly(2026, 11, 9));
    }

    [Fact] // CO-1-AC1 control: on 9 November (the last allowed local date) the same order may be reopened
    public void CO1_AC1_GivenSecondClose_WhenReopenedOnLastAllowedDate_ThenAllowed()
    {
        var v = Check(Facts(At(2026, 11, 2, 9, 0), At(2026, 11, 6, 15, 0)), Window, At(2026, 11, 9, 16, 0));

        Assert.True(v.Allowed);
        Assert.Equal(new DateOnly(2026, 11, 9), v.LastAllowedDate);
    }

    // ============================================================================ CO-1-AC2 business date in the site zone, DST

    private static readonly Dictionary<string, (DateTimeOffset FirstClose, DateTimeOffset Now, bool Allowed, DateOnly LastAllowed)> LocalMidnight = new()
    {
        // label, first close (Chicago local), attempt (Chicago local), allowed, last allowed date
        ["AC2 23:50 close (UTC next day), 9 Nov 23:00"] = (At(2026, 11, 2, 23, 50), At(2026, 11, 9, 23, 0), true, new DateOnly(2026, 11, 9)),
        ["AC2 23:50 close (UTC next day), 10 Nov 00:10"] = (At(2026, 11, 2, 23, 50), At(2026, 11, 10, 0, 10), false, new DateOnly(2026, 11, 9)),
        ["AC2 spring forward inside the window (14 Mar 2027), 15 Mar 23:00 CDT"] = (At(2027, 3, 8, 23, 50), At(2027, 3, 15, 23, 0), true, new DateOnly(2027, 3, 15)),
        ["AC2 spring forward inside the window (14 Mar 2027), 16 Mar 00:10 CDT"] = (At(2027, 3, 8, 23, 50), At(2027, 3, 16, 0, 10), false, new DateOnly(2027, 3, 15)),
        ["AC2 fall back inside the window (1 Nov 2026), 4 Nov 23:00 CST"] = (At(2026, 10, 28, 23, 50), At(2026, 11, 4, 23, 0), true, new DateOnly(2026, 11, 4)),
        ["AC2 fall back inside the window (1 Nov 2026), 5 Nov 00:10 CST"] = (At(2026, 10, 28, 23, 50), At(2026, 11, 5, 0, 10), false, new DateOnly(2026, 11, 4)),
        ["AC2 00:10 close, 7 days later 23:59"] = (At(2026, 11, 3, 0, 10), At(2026, 11, 10, 23, 59), true, new DateOnly(2026, 11, 10)),
    };

    public static TheoryData<string> LocalMidnightCases => [.. LocalMidnight.Keys];

    [Theory] // CO-1-AC2: the window is business dates in the site zone (not exact hours, not UTC dates), the same across a DST change inside the window
    [MemberData(nameof(LocalMidnightCases))]
    public void CO1_AC2_GivenCloseNearLocalMidnight_WhenReopenAttempted_ThenSiteLocalBusinessDateDecides(string label)
    {
        var (firstClose, now, allowed, lastAllowed) = LocalMidnight[label];

        var v = Check(Facts(firstClose, firstClose), Window, now);

        Assert.True(v.Allowed == allowed, $"{label}: expected allowed={allowed}, got {v.Allowed} ({v.Reason})");
        Assert.Equal(lastAllowed, v.LastAllowedDate);
        if (!allowed) AssertRefusedNaming(v, lastAllowed);
    }

    [Fact] // CO-1-AC2 control of the zone: the same instants read in Pacific/Auckland give a different last allowed date (the site zone decides, never the server's or UTC)
    public void CO1_AC2_GivenAucklandSite_WhenSameInstant_ThenLastAllowedDateFromAucklandLocalDate()
    {
        var firstClose = At(2026, 11, 2, 23, 50); // Chicago 23:50 = Auckland 3 Nov 18:50
        var v = Check(Facts(firstClose, firstClose, "Pacific/Auckland"), Window, firstClose.AddDays(1), "Pacific/Auckland");

        Assert.True(v.Allowed);
        Assert.Equal(new DateOnly(2026, 11, 10), v.LastAllowedDate);
    }

    [Fact] // the window is rule data (closeout.reopen_window_days) passed in: a 10-day window from the first close allows a reopen on day 10 and refuses day 11
    public void CO1_GivenTenDayWindow_WhenReopened_ThenCountedFromFirstClose()
    {
        var facts = Facts(At(2026, 11, 2, 9, 0), At(2026, 11, 8, 9, 0));

        Assert.True(Check(facts, 10, At(2026, 11, 12, 12, 0)).Allowed);
        AssertRefusedNaming(Check(facts, 10, At(2026, 11, 13, 8, 0)), new DateOnly(2026, 11, 12));
    }

    [Fact] // unchanged guard order: a sealed regulated order is refused with the regulated code whatever the window (CO-1-AC4)
    public void CO1_AC4_GivenSealedRegulated_WhenInsideWindow_ThenRegulatedRefusal()
    {
        var ctor = typeof(ReopenFacts).GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var first = At(2026, 11, 2, 9, 0);
        var facts = ctor.Invoke([.. ctor.GetParameters().Select(p => string.Equals(p.Name, "SealedRegulated", StringComparison.OrdinalIgnoreCase) ? (object?)true : ArgFor(p, first, first, Chicago))]);

        var v = Check(facts, Window, first.AddDays(1));

        Assert.False(v.Allowed);
        Assert.Equal(ReopenRules.SealedRegulatedCode, v.Code);
    }
}
