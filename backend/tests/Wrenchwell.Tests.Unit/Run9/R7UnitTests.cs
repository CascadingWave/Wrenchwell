using System.Reflection;

namespace Wrenchwell.Tests.Unit.Run9;

/// <summary>
/// Run 9 R7 (QA, red first): the pure rules of the round pushed down to the cheapest layer (boundary cases), found by name so the project compiles
/// before R7 exists. QA seams (the Developer honours them or raises them at Gate 4; the integration contract is R7Support.cs T3, T5, T7):
/// U1. CoverSheetBuilder.Status(bool found, bool needsValidThrough, DateOnly? validThrough, DateOnly asOfLocalDate) answers "present", "expired"
///     or "missing" (PEN-48 design: present when found and valid through the as-of site-local date or no date needed; expired before it).
/// U2. InstallCheckService.RollUp(IEnumerable&lt;string&gt; checkOutcomes) answers "pass", "warn" or "fail" (PEN-50: any fail is fail; warn and
///     not_available never fail; warn makes warn).
/// U3. PackSwitchService.BlockedMessage(string packName, int openPermits, int openRegulatedClocks, int pendingSignatures, int openHolds) answers the
///     refusal sentence (PEN-52-AC1: plural and singular nouns, zero kinds omitted).
/// </summary>
public sealed class R7UnitTests
{
    private static MethodInfo Static(string assembly, string type, string method, params Type[] parameters)
    {
        Type[] types;
        try
        {
            types = Assembly.Load(new AssemblyName(assembly)).GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = [.. e.Types.OfType<Type>()];
        }

        var t = types.FirstOrDefault(x => x.Name == type);
        Assert.True(t is not null, $"{type} exists in {assembly} (Run 9 R7)");
        var m = t!.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, parameters);
        Assert.True(m is not null, $"{type}.{method}({string.Join(", ", parameters.Select(p => p.Name))}) is a static method (R7UnitTests seam)");
        return m!;
    }

    private static string Status(bool found, bool needs, DateOnly? validThrough, DateOnly asOf) =>
        (string)Static("Wrenchwell.Modules.Reporting", "CoverSheetBuilder", "Status", typeof(bool), typeof(bool), typeof(DateOnly?), typeof(DateOnly)).Invoke(null, [found, needs, validThrough, asOf])!;

    [Theory] // PEN-48 (cover status boundaries, U1): valid through the as-of date itself is present; the day before is expired; not found is missing; no date needed is present
    [InlineData(true, true, "2027-03-15", "present")]
    [InlineData(true, true, "2027-03-16", "present")]
    [InlineData(true, true, "2027-03-14", "expired")]
    [InlineData(true, true, "2027-02-28", "expired")]
    [InlineData(false, true, null, "missing")]
    [InlineData(false, false, null, "missing")]
    [InlineData(true, false, null, "present")]
    public void PEN48_GivenFoundAndDates_WhenStatusEvaluated_ThenPresentExpiredOrMissing(bool found, bool needs, string? validThrough, string expected)
    {
        var asOf = new DateOnly(2027, 3, 15);
        Assert.Equal(expected, Status(found, needs, validThrough is null ? null : DateOnly.Parse(validThrough, System.Globalization.CultureInfo.InvariantCulture), asOf));
    }

    private static string RollUp(params string[] outcomes) =>
        (string)Static("Wrenchwell.Modules.Operations", "InstallCheckService", "RollUp", typeof(IEnumerable<string>)).Invoke(null, [outcomes])!;

    [Fact] // PEN-50 (self-check roll-up, U2): all pass with not_available is pass; any warn is warn; any fail is fail even with warns
    public void PEN50_GivenCheckOutcomes_WhenRolledUp_ThenFailBeatsWarnBeatsPass()
    {
        Assert.Equal("pass", RollUp("pass", "pass", "pass", "pass", "pass", "not_available"));
        Assert.Equal("warn", RollUp("pass", "warn", "not_available"));
        Assert.Equal("fail", RollUp("pass", "warn", "fail", "not_available"));
        Assert.Equal("fail", RollUp("fail"));
    }

    private static string Message(string pack, int permits, int clocks, int signatures, int holds) =>
        (string)Static("Wrenchwell.Modules.Config", "PackSwitchService", "BlockedMessage", typeof(string), typeof(int), typeof(int), typeof(int), typeof(int))
            .Invoke(null, [pack, permits, clocks, signatures, holds])!;

    [Fact] // PEN-52-AC1 (message, U3): the entry's sentence with plural and singular nouns; zero kinds are omitted
    public void PEN52_GivenCounts_WhenMessageFormatted_ThenEntrySentence()
    {
        Assert.Equal("Cannot switch off Safety: 2 open permits, 1 open regulated clock, 1 pending signature, 1 open hold. Close or reassign them first.", Message("Safety", 2, 1, 1, 1));
        Assert.Equal("Cannot switch off Safety: 1 pending signature, 1 open hold. Close or reassign them first.", Message("Safety", 0, 0, 1, 1));
        Assert.Equal("Cannot switch off Fleet: 1 open permit, 2 open regulated clocks, 3 pending signatures, 2 open holds. Close or reassign them first.", Message("Fleet", 1, 2, 3, 2));
    }
}
