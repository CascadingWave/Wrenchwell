using System.Reflection;

namespace Wrenchwell.Tests.Unit.Run16;

/// <summary>
/// Run 16 R4, FX16-16 (Run 15 final review C9; ruling RS-R16-16; spec R4 4 "one mapping SigningRefusalEvents.For(area, routeKind)"): the pure
/// mapping from a refused sign verb's area and the route kind to the audit event of the delegate signing refusal row. Grounding correction
/// SA-R16-13: no route requires healthcare.sign or refrigerant.sign today, so the healthcare and refrigerant arms (FX16-16-AC3) are proven HERE
/// on the function, and the work_orders / pack_records arms also through the API (Run16RoundR4DelegateRefusalEventTests).
/// QA contract (the Developer builds to it): a public static class SigningRefusalEvents with
///     public static string For(string area, SigningRouteKind routeKind)
/// and a public enum SigningRouteKind { WorkOrder, RecordSlot } in the SAME namespace (WorkOrder is the kind of a route without metadata).
/// Location: the unit project does not reference Wrenchwell.Api, so the type is found BY NAME in any Wrenchwell.*.dll of this test's output
/// folder (recommended: Wrenchwell.Modules.Identity.Contracts, which the spec names beside the Api infrastructure; the Api's PermissionFilter
/// calls it). Found by name so this project compiles before the round exists. Red first: every case fails until the type exists.
/// Expected: (work_orders, WorkOrder) workorders.signature.refused; (work_orders, RecordSlot) records.signature.refused; pack_records (either
/// kind) records.signature.refused; healthcare (either kind) healthcare.impairment.sign_refused; refrigerant and any other area (either kind)
/// records.signature.refused, never the work-order event.
/// </summary>
public sealed class Run16R4SigningRefusalEventsTests
{
    private const string WorkOrderEvent = "workorders.signature.refused";
    private const string RecordsEvent = "records.signature.refused";
    private const string HealthcareEvent = "healthcare.impairment.sign_refused";

    private static readonly Lazy<Type?> Mapping = new(() => FindType("SigningRefusalEvents"));

    private static Type? FindType(string name)
    {
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Wrenchwell.", StringComparison.Ordinal) == true))
            if (TypesOf(a).FirstOrDefault(t => t.Name == name) is { } hit) return hit;
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "Wrenchwell.*.dll"))
        {
            if (Path.GetFileName(file).StartsWith("Wrenchwell.Tests.", StringComparison.Ordinal)) continue;
            if (TypesOf(Assembly.LoadFrom(file)).FirstOrDefault(t => t.Name == name) is { } hit) return hit;
        }

        return null;
    }

    private static Type[] TypesOf(Assembly a)
    {
        try
        {
            return a.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return [.. ex.Types.OfType<Type>()];
        }
    }

    /// <summary>SigningRefusalEvents.For(area, kind) invoked by reflection; the kind is the enum member of that name of the method's second parameter.</summary>
    private static string For(string area, string kind)
    {
        var type = Mapping.Value;
        Assert.True(type is not null, "SigningRefusalEvents exists in an assembly the unit project loads (recommended Wrenchwell.Modules.Identity.Contracts; FX16-16)");
        var method = type!.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(m => m.Name == "For" && m.ReturnType == typeof(string) && m.GetParameters() is [{ ParameterType: var p0 }, { ParameterType: { IsEnum: true } }] && p0 == typeof(string));
        Assert.True(method is not null, "public static string For(string area, SigningRouteKind routeKind)");
        var enumType = method!.GetParameters()[1].ParameterType;
        Assert.Equal("SigningRouteKind", enumType.Name);
        Assert.True(Enum.GetNames(enumType).Contains(kind), $"SigningRouteKind has the member {kind}");
        return (string)method.Invoke(null, [area, Enum.Parse(enumType, kind)])!;
    }

    [Fact] // FX16-16-AC2 (the work-order route keeps its event): work_orders on a work-order route
    public void FX16_16_GivenWorkOrdersOnWorkOrderRoute_WhenMapped_ThenWorkOrderEvent() =>
        Assert.Equal(WorkOrderEvent, For("work_orders", "WorkOrder"));

    [Fact] // FX16-16-AC1: work_orders on a record-slot route (the permit slot sign route)
    public void FX16_16_GivenWorkOrdersOnRecordSlotRoute_WhenMapped_ThenRecordsEvent() =>
        Assert.Equal(RecordsEvent, For("work_orders", "RecordSlot"));

    [Theory] // FX16-16 (pack_records keeps its event whatever the route kind)
    [InlineData("WorkOrder")]
    [InlineData("RecordSlot")]
    public void FX16_16_GivenPackRecords_WhenMapped_ThenRecordsEvent(string kind) => Assert.Equal(RecordsEvent, For("pack_records", kind));

    // Disclosed amendment (Run 16 Gate 4, F1877, W6 rule: no healthcare literal in a core module): the healthcare arm moved out of the core mapping;
    // the Api pipeline maps the healthcare area to the Healthcare module's own constant (pinned in Run16RoundR4Tests S5). Here: that constant is the
    // healthcare event, and the core mapping no longer names it (healthcare falls to the regulated default like any other area)
    [Fact] // FX16-16-AC3 (amended): the Healthcare module's sign-refused event is the healthcare event
    public void FX16_16_AC3_GivenHealthcareModuleEvent_WhenRead_ThenHealthcareEvent()
    {
        var events = FindType("HcfR2Events");
        Assert.True(events is not null, "HcfR2Events exists");
        Assert.Equal(HealthcareEvent, events!.GetField("SignRefused")?.GetValue(null) as string);
    }

    [Theory] // FX16-16 (the regulated default): refrigerant (a sign verb with no sign-refused event of its own) and any future area write the record event, never the work-order event
    [InlineData("refrigerant", "WorkOrder")]
    [InlineData("refrigerant", "RecordSlot")]
    [InlineData("future_pack", "WorkOrder")]
    [InlineData("future_pack", "RecordSlot")]
    public void FX16_16_GivenOtherSignArea_WhenMapped_ThenRecordsEventNeverWorkOrder(string area, string kind)
    {
        var e = For(area, kind);
        Assert.Equal(RecordsEvent, e);
        Assert.NotEqual(WorkOrderEvent, e);
    }

    [Fact] // FX16-16 (catalog form): every name the mapping produces is a three-segment event name
    public void FX16_16_GivenEveryArm_WhenMapped_ThenThreeSegmentNames()
    {
        foreach (var (area, kind) in new[] { ("work_orders", "WorkOrder"), ("work_orders", "RecordSlot"), ("pack_records", "WorkOrder"), ("refrigerant", "WorkOrder") })
            Assert.Equal(3, For(area, kind).Split('.').Length);
    }
}
