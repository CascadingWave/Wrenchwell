using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 13 Gate 4, Developer self-review round 2 (code review of b8f1df4a; red first).
/// CR2-2: PackPmDueNotices decides "pack on at the site" with PackSwitchService.Effective (reached through IPackSwitches, the one implementation
/// of the effective switch), never with its own comparison of switch rows. The no-row behaviour is G4Cr2Tests.CR2_2 in the integration suite.
/// CR2-5: PackRecordService never resolves IPackRecordIntakeHandler (that builds FleetDriverService and its whole dependency graph on every
/// generic create); it reads the lightweight PackRecordIntakeRoutes registry (a singleton of type code to create route) filled at registration.
/// The behaviour (F1293) is G4CsRecordTests.CS13_15.
/// </summary>
public sealed class Run13G4CodeReviewR2Tests
{
    private static string Retention(string file) => File.ReadAllText(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Modules.Retention", file));

    [Fact] // CR2-2 (red): PackPmDueNotices asks IPackSwitches (PackSwitchService.Effective) and reads no app.pack_switch row of its own
    public void CR2_2_GivenPackPmDueNotices_WhenRead_ThenSwitchDecidedByEffective()
    {
        var code = Retention("PackPmDueNotices.cs");
        Assert.Contains("IPackSwitches", code, StringComparison.Ordinal);
        Assert.Contains("IsActiveAsync(", code, StringComparison.Ordinal);
        Assert.DoesNotContain("Set<PackSwitch>", code, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex("==\\s*\"on\""), code);
    }

    [Fact] // CR2-5 (red): PackRecordService does not resolve IPackRecordIntakeHandler; the generic create reads PackRecordIntakeRoutes
    public void CR2_5_GivenPackRecordService_WhenRead_ThenNoIntakeHandlerResolved()
    {
        var code = Retention("PackRecordService.cs");
        Assert.DoesNotContain("IPackRecordIntakeHandler", code, StringComparison.Ordinal);
        Assert.Contains("PackRecordIntakeRoutes", code, StringComparison.Ordinal);
    }

    [Fact] // CR2-5 (red): the registry is filled at registration, beside the intake handler it mirrors (FleetR2Registration)
    public void CR2_5_GivenFleetR2Registration_WhenRead_ThenIntakeRouteRegistered()
    {
        var code = File.ReadAllText(Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Hosting", "FleetR2Registration.cs"));
        Assert.Contains("PackRecordIntakeRoute(", code, StringComparison.Ordinal);
        Assert.Contains("IPackRecordIntakeHandler", code, StringComparison.Ordinal);
    }
}
