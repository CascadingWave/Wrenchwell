using System.Reflection;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 R2b, CO-R7-18 AC1 (row 2, lead d2): the custody condition list was named in two places, CustodyRules.ConditionList
/// ("custody condition", matched against config_list.name_normalized) and CustodyRecord.ConditionListName ("Custody condition",
/// used by ConfigListService). Fix: one source, ConditionList = ConditionListName.ToLowerInvariant() (a const becomes static
/// readonly). The value is read by reflection (const or static field or property), so this test compiles either way; it guards
/// the two names from drifting (it passes today because the two literals agree; it fails the moment either is edited alone).
/// </summary>
public sealed class R2bCustodyConstantTests
{
    private static string ConditionListValue()
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var t = typeof(CustodyRules);
        var value = t.GetField("ConditionList", Flags)?.GetValue(null) ?? t.GetProperty("ConditionList", Flags)?.GetValue(null);
        Assert.True(value is string, "CustodyRules.ConditionList is a string field or property");
        return (string)value!;
    }

    [Fact] // CO-R7-18-AC1 (row 2): the normalized condition list name equals the display name lower-cased (one source)
    public void CO_R7_18_AC1_GivenTwoConditionListConstants_WhenCompared_ThenEqualNormalized()
    {
        Assert.Equal(CustodyRecord.ConditionListName.ToLowerInvariant(), ConditionListValue());
        Assert.Equal("custody condition", ConditionListValue());
    }
}
