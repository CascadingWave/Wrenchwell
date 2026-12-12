using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 Gate 4 security fix loop CSE-16 (QA30 writer E, red first; head 3b26a0b9), the validator half: PackManifestValidation.cs (record type
/// retention, about lines 213-224) checks period_value &gt;= 1 and floor_value &gt;= 1 separately, so a pack retention period below its own floor
/// validates and the stamper later uses the period. QA contract (the Developer honours it or raises it):
/// U16a. (red) period 1 day with floor 36 months: a problem under record_types[0].retention (period_value or floor_value; the message is the
///       Developer's).
/// U16b. (red, sibling: units mixed) period 11 months with floor 1 year: a problem under record_types[0].retention.
/// U16c. (guard) period equal to the floor (36 / 36 months) and a longer period in another unit (4 years over a 36-month floor) validate.
/// Assumption: the Developer fixes CSE-16 by refusal (validator and handler). If the fix is "stamp max(period, floor)" instead, U16a/U16b are
/// withdrawn (disclosed) and the integration twin CSERetentionTests E16a/E16b carries the contract.
/// </summary>
public sealed class CSERetentionRulesTests
{
    private static string DataFile(string name) => Path.Combine(AppContext.BaseDirectory, "Run12", "Data", name);

    private static readonly PackManifestSchema Schema = new(
        new HashSet<string>([.. PackManifestValidatorTests.ExistingKeys, .. PackManifestValidatorTests.R1HandledKeys, .. PackManifestValidatorTests.LaterRoundKeys], StringComparer.Ordinal),
        new HashSet<string>([.. PackManifestValidatorTests.ExistingKeys, .. PackManifestValidatorTests.R1HandledKeys], StringComparer.Ordinal));

    private static PackManifestResult WithRetention(int period, string periodUnit, int floor, string floorUnit)
    {
        var file = (JsonNode.Parse(File.ReadAllText(DataFile("valid_structure.pack.json"))) as JsonObject)!;
        var r = (file["content"]!["record_types"]![0]!["retention"] as JsonObject)!;
        r["period_value"] = period;
        r["period_unit"] = periodUnit;
        r["floor_value"] = floor;
        r["floor_unit"] = floorUnit;
        return PackManifestValidator.Validate("qa.pack.json", Encoding.UTF8.GetBytes(file.ToJsonString()), Schema, PackSource.Folder);
    }

    private static string Show(PackManifestResult r) => string.Join(" | ", r.Problems.Select(p => $"{p.Path}: {p.Message}"));

    private static void RetentionProblem(PackManifestResult r, string what)
    {
        Assert.False(r.Valid, $"{what}: a period below its floor is refused; the file validated");
        Assert.True(r.Problems.Any(p => p.Path.Contains("record_types[0].retention", StringComparison.Ordinal)), $"{what}: a problem under record_types[0].retention; got: {Show(r)}");
    }

    [Fact] // U16a (red): period 1 day with floor 36 months -> a problem under record_types[0].retention (today valid)
    public void CSE16_GivenPeriodOneDayBelowFloor36Months_WhenValidated_ThenRetentionProblem() =>
        RetentionProblem(WithRetention(1, "day", 36, "month"), "1 day under 36 months");

    [Fact] // U16b (red, sibling): period 11 months with floor 1 year (units mixed) -> a problem under record_types[0].retention (today valid)
    public void CSE16_Sibling_GivenPeriod11MonthsBelowFloorOneYear_WhenValidated_ThenRetentionProblem() =>
        RetentionProblem(WithRetention(11, "month", 1, "year"), "11 months under 1 year");

    [Fact] // U16c (guard): period equal to the floor, and 4 years over a 36-month floor, validate
    public void CSE16_Guard_GivenPeriodAtOrAboveFloor_WhenValidated_ThenValid()
    {
        var equal = WithRetention(36, "month", 36, "month");
        Assert.True(equal.Valid, "36 / 36 months: " + Show(equal));
        var longer = WithRetention(4, "year", 36, "month");
        Assert.True(longer.Valid, "4 years over 36 months: " + Show(longer));
    }
}
