using System.Text.Json.Nodes;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R2b (QA, red first): the pure permit rules of S17 against the skeleton Wrenchwell.Modules.Work.Contracts.PermitR12Rules (spec R2 section
/// 9 unit row): condition evaluator, required_when, datetime and person kinds, the completeness check naming every empty field, anchor and minimum
/// wait, selector pick, the duration rule, effective_from and the version in force, locked keys and the depends_on cycle check. Boundary cases
/// per the QA checklist (zero, negative, maximum, empty, whitespace). Synthetic values only.
/// </summary>
public sealed class PermitRulesR12Tests
{
    private static readonly string[] Basis = ["Combustibles within 35 feet", "Openings in walls or floors"];

    private static JsonObject In(string key, params string[] values) => new() { ["field_key"] = key, ["in"] = new JsonArray([.. values.Select(v => (JsonNode?)JsonValue.Create(v))]) };

    private static JsonObject EqualsTo(string key, string value) => new() { ["field_key"] = key, ["equals"] = value };

    private static JsonObject Values(params (string Key, string? Value)[] values)
    {
        var o = new JsonObject();
        foreach (var (k, v) in values) o[k] = v;
        return o;
    }

    private static PermitFieldDef F(string key, string label, string type = "text", bool required = true, bool postSign = false, JsonObject? when = null, bool locked = false) =>
        new(key, label, type, required, type == "choice" ? ["yes", "no"] : null, postSign ? true : null, locked ? true : null, when);

    // ------------------------------------------------------------------------------------------- condition evaluator

    [Fact] // spec 2.2: in[] holds when the value is one of the list
    public void Condition_GivenValueInList_ThenHolds() => Assert.True(PermitR12Rules.ConditionHolds(In("fire_watch_basis", Basis), Values(("fire_watch_basis", Basis[0]))));

    [Fact] // a value outside the list does not hold
    public void Condition_GivenValueNotInList_ThenNot() => Assert.False(PermitR12Rules.ConditionHolds(In("fire_watch_basis", Basis), Values(("fire_watch_basis", "Other"))));

    [Theory] // empty, whitespace-only and missing values never hold
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Condition_GivenEmptyValue_ThenNot(string? value) => Assert.False(PermitR12Rules.ConditionHolds(In("fire_watch_basis", Basis), Values(("fire_watch_basis", value))));

    [Fact] // the key absent from the values does not hold
    public void Condition_GivenKeyAbsent_ThenNot() => Assert.False(PermitR12Rules.ConditionHolds(In("fire_watch_basis", Basis), Values(("precautions", "Shield"))));

    [Fact] // equals compares the trimmed text
    public void Condition_GivenEquals_ThenTrimmedMatch()
    {
        Assert.True(PermitR12Rules.ConditionHolds(EqualsTo("area_inspected", "yes"), Values(("area_inspected", " yes "))));
        Assert.False(PermitR12Rules.ConditionHolds(EqualsTo("area_inspected", "yes"), Values(("area_inspected", "no"))));
    }

    [Fact] // spec 2.2: min_wait_condition absent means always
    public void Condition_GivenNullCondition_ThenHolds() => Assert.True(PermitR12Rules.ConditionHolds(null, Values()));

    // ------------------------------------------------------------------------------------------- required_when

    [Fact] // required_when: fire_watch is required only while the basis is in the list
    public void RequiredWhen_GivenCondition_ThenRequiredOnlyWhenHolds()
    {
        var fireWatch = F("fire_watch", "Fire watch", "person", required: false, when: In("fire_watch_basis", Basis));
        Assert.True(PermitR12Rules.IsRequiredNow(fireWatch, Values(("fire_watch_basis", Basis[1]))));
        Assert.False(PermitR12Rules.IsRequiredNow(fireWatch, Values(("fire_watch_basis", null))));
        Assert.True(PermitR12Rules.IsRequiredNow(F("space", "Space"), Values()));
        Assert.False(PermitR12Rules.IsRequiredNow(F("precautions", "Precautions", required: false), Values()));
    }

    // ------------------------------------------------------------------------------------------- completeness at signing and at cancel

    [Fact] // SAF-47 AC1 / S17b: every empty required non-post-sign field is returned in schema order (never only the first); post_sign and filled fields are not
    public void MissingAtSigning_GivenSeveralGaps_ThenEveryOneInOrder()
    {
        IReadOnlyList<PermitFieldDef> fields =
        [
            F("space", "Space to be entered"), F("entrants", "Authorized entrants"), F("hazards", "Hazards"), F("test_results", "Test results", required: true, postSign: true),
            F("precautions", "Precautions", required: false), F("fire_watch", "Fire watch", "person", required: false, when: In("fire_watch_basis", Basis)),
        ];
        var missing = PermitR12Rules.MissingAtSigning(fields, Values(("space", "Tank T-4"), ("entrants", "  "), ("fire_watch_basis", Basis[0])));
        Assert.Equal(["entrants", "hazards", "fire_watch"], missing.Select(f => f.Key).ToArray());
    }

    [Fact] // all filled: nothing missing
    public void MissingAtSigning_GivenComplete_ThenEmpty() =>
        Assert.Empty(PermitR12Rules.MissingAtSigning([F("space", "Space"), F("entrants", "Authorized entrants")], Values(("space", "Tank"), ("entrants", "R. Diaz"))));

    [Fact] // SAF-47 AC1: the message names the label of the one field ("Enter Authorized entrants before signing") and every label when several are missing
    public void MissingMessage_GivenOneAndMany_ThenNamesEveryLabel()
    {
        Assert.Contains("Enter Authorized entrants before signing", PermitR12Rules.MissingMessage([F("entrants", "Authorized entrants")]), StringComparison.Ordinal);
        var many = PermitR12Rules.MissingMessage([F("entrants", "Authorized entrants"), F("hazards", "Hazards"), F("communication", "Communication procedures")]);
        foreach (var label in new[] { "Authorized entrants", "Hazards", "Communication procedures" }) Assert.Contains(label, many, StringComparison.Ordinal);
    }

    [Fact] // spec 2.2: required plus post_sign is required at cancel: missing unless entered before or given in the cancel; required_when applies too
    public void MissingAtCancel_GivenPostSignRequired_ThenUnlessEntered()
    {
        IReadOnlyList<PermitFieldDef> fields =
        [
            F("clearance_reading", "Clearance reading", postSign: true), F("problems_noted", "Problems noted", required: false, postSign: true),
            F("work_ended_at", "Hot work ended at", "datetime", required: false, postSign: true, when: In("fire_watch_basis", Basis)), F("space", "Space"),
        ];
        var values = Values(("fire_watch_basis", Basis[0]), ("space", "Tank"));
        Assert.Equal(["clearance_reading", "work_ended_at"], PermitR12Rules.MissingAtCancel(fields, values, []).Select(f => f.Key).ToArray());
        Assert.Empty(PermitR12Rules.MissingAtCancel(fields, values, ["clearance_reading", "work_ended_at"]));
        Assert.Equal(["clearance_reading"], PermitR12Rules.MissingAtCancel(fields, Values(("space", "Tank")), []).Select(f => f.Key).ToArray());
    }

    // ------------------------------------------------------------------------------------------- datetime and person kinds

    [Theory] // kind datetime: ISO 8601 with an offset or Z, stored in UTC
    [InlineData("2027-04-06T10:00:00-05:00", "2027-04-06T15:00:00Z")]
    [InlineData("2027-04-06T15:00:00Z", "2027-04-06T15:00:00Z")]
    [InlineData("2027-03-14T01:59:00-06:00", "2027-03-14T07:59:00Z")]
    [InlineData("2027-12-31T23:59:59+00:00", "2027-12-31T23:59:59Z")]
    public void DateTime_GivenOffset_ThenUtc(string text, string utc)
    {
        Assert.True(PermitR12Rules.TryDateTime(text, out var value));
        Assert.Equal(TimeSpan.Zero, value.Offset);
        Assert.Equal(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture), value);
    }

    [Theory] // no offset, a date only, a bad month, empty and whitespace are refused
    [InlineData("2027-04-06T10:00:00")]
    [InlineData("2027-04-06")]
    [InlineData("2027-13-06T10:00:00Z")]
    [InlineData("10:00 AM")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void DateTime_GivenNoOffsetOrBad_ThenFalse(string? text) => Assert.False(PermitR12Rules.TryDateTime(text, out _));

    [Fact] // kind person: a user id; a name, empty or whitespace is refused
    public void Person_GivenUuidOrName_ThenOnlyUuid()
    {
        var id = Guid.CreateVersion7();
        Assert.True(PermitR12Rules.TryPerson(id.ToString(), out var parsed));
        Assert.Equal(id, parsed);
        Assert.False(PermitR12Rules.TryPerson("Dana Reyes", out _));
        Assert.False(PermitR12Rules.TryPerson("", out _));
        Assert.False(PermitR12Rules.TryPerson("  ", out _));
        Assert.False(PermitR12Rules.TryPerson(null, out _));
    }

    // ------------------------------------------------------------------------------------------- anchor and minimum wait

    private static readonly DateTimeOffset Issued = new(2027, 4, 6, 12, 0, 0, TimeSpan.Zero); // 07:00 CDT
    private static readonly DateTimeOffset Ended = new(2027, 4, 6, 15, 0, 0, TimeSpan.Zero); // 10:00 CDT

    private static PermitMinimumWait Wait(JsonObject values, DateTimeOffset? anchor, DateTimeOffset now, string? anchorField = "work_ended_at", int? minutes = 30) =>
        PermitR12Rules.MinimumWait(In("fire_watch_basis", Basis), values, anchorField, anchor, minutes, Issued, now);

    [Fact] // SAF-50 AC2: 10:10 CDT is before 10:30 (not reached, earliest 15:30Z); 10:31 reached; exactly 10:30 reached (the boundary counts as passed)
    public void MinimumWait_GivenAnchor_ThenFromWorkEnded()
    {
        var basis = Values(("fire_watch_basis", Basis[0]));
        var early = Wait(basis, Ended, Ended.AddMinutes(10));
        Assert.Equal(PermitMinimumWait.NotReached, early.Outcome);
        Assert.Equal(Ended.AddMinutes(30), early.EarliestCloseAt);
        Assert.Equal(PermitMinimumWait.Reached, Wait(basis, Ended, Ended.AddMinutes(31)).Outcome);
        Assert.Equal(PermitMinimumWait.Reached, Wait(basis, Ended, Ended.AddMinutes(30)).Outcome);
        Assert.Equal(PermitMinimumWait.NotReached, Wait(basis, Ended, Ended.AddMinutes(30).AddTicks(-1)).Outcome);
    }

    [Fact] // SAF-50 AC3: condition holds, no anchor: anchor missing (never issue + 30, even hours after issue)
    public void MinimumWait_GivenNoAnchor_ThenAnchorMissing() =>
        Assert.Equal(PermitMinimumWait.AnchorMissing, Wait(Values(("fire_watch_basis", Basis[0])), null, Issued.AddHours(5)).Outcome);

    [Fact] // SAF-50 AC4: the condition does not hold (basis empty): no wait, no anchor needed
    public void MinimumWait_GivenConditionFalse_ThenNone() => Assert.Equal(PermitMinimumWait.None, Wait(Values(("fire_watch_basis", null)), null, Issued.AddMinutes(20)).Outcome);

    [Fact] // Run 9 PEN-34-AC6 kept: no anchor field on the version: the wait runs from issue (07:20 is before 07:30; 07:30 reached); no minimum wait: none
    public void MinimumWait_GivenNoAnchorField_ThenFromIssue()
    {
        var early = PermitR12Rules.MinimumWait(null, Values(), null, null, 30, Issued, Issued.AddMinutes(20));
        Assert.Equal(PermitMinimumWait.NotReached, early.Outcome);
        Assert.Equal(Issued.AddMinutes(30), early.EarliestCloseAt);
        Assert.Equal(PermitMinimumWait.Reached, PermitR12Rules.MinimumWait(null, Values(), null, null, 30, Issued, Issued.AddMinutes(30)).Outcome);
        Assert.Equal(PermitMinimumWait.None, PermitR12Rules.MinimumWait(null, Values(), null, null, null, Issued, Issued).Outcome);
        Assert.Equal(PermitMinimumWait.None, PermitR12Rules.MinimumWait(null, Values(), null, null, 30, null, Issued).Outcome);
    }

    // ------------------------------------------------------------------------------------------- selector

    [Fact] // S17j / SAF-50 AC1: the flag state picks the template whose when_flag equals it
    public void Selector_GivenFlagState_ThenMatchingTemplate()
    {
        var covered = Guid.CreateVersion7();
        var internalT = Guid.CreateVersion7();
        PermitSelectorFact[] group = [new(covered, true), new(internalT, false)];
        Assert.Equal(covered, PermitR12Rules.SelectByFlag(group, true));
        Assert.Equal(internalT, PermitR12Rules.SelectByFlag(group, false));
    }

    [Fact] // a group with no template for the state, or two for the same state, picks nothing (never a guess)
    public void Selector_GivenNoneOrAmbiguous_ThenNull()
    {
        Assert.Null(PermitR12Rules.SelectByFlag([new(Guid.CreateVersion7(), true)], false));
        Assert.Null(PermitR12Rules.SelectByFlag([new(Guid.CreateVersion7(), true), new(Guid.CreateVersion7(), true)], true));
        Assert.Null(PermitR12Rules.SelectByFlag([], true));
    }

    // ------------------------------------------------------------------------------------------- duration

    [Theory] // S17h / SAF-48 AC1: 1 up to the maximum inclusive; 0, negative and maximum + 1 are refused
    [InlineData(240, 480, true)]
    [InlineData(480, 480, true)]
    [InlineData(1, 480, true)]
    [InlineData(481, 480, false)]
    [InlineData(600, 480, false)]
    [InlineData(0, 480, false)]
    [InlineData(-30, 480, false)]
    public void Duration_GivenRequested_ThenWithinMax(int requested, int max, bool ok) => Assert.Equal(ok, PermitR12Rules.DurationWithin(requested, max));

    [Fact] // SAF-48 AC1: the end is issued + the requested duration (08:10 + 240 = 12:10); without one the version maximum (Run 9)
    public void ExpiresAt_GivenRequestedDuration_ThenIssuedPlusIt()
    {
        var issued = new DateTimeOffset(2027, 3, 2, 14, 10, 0, TimeSpan.Zero);
        Assert.Equal(issued.AddMinutes(240), PermitR12Rules.ExpiresAt(issued, 240, 480));
        Assert.Equal(issued.AddMinutes(480), PermitR12Rules.ExpiresAt(issued, null, 480));
    }

    // ------------------------------------------------------------------------------------------- effective_from and the version in force

    [Theory] // SAF-01 AC2: effective_from not before the publish day; the publish day itself and later pass; null means the publish day
    [InlineData("2027-01-01", "2027-02-03", false)]
    [InlineData("2027-02-02", "2027-02-03", false)]
    [InlineData("2027-02-03", "2027-02-03", true)]
    [InlineData("2027-02-04", "2027-02-03", true)]
    [InlineData(null, "2027-02-03", true)]
    public void EffectiveFrom_GivenPublishDay_ThenNotPast(string? from, string publishDay, bool ok) =>
        Assert.Equal(ok, PermitR12Rules.EffectiveFromAllowed(from is null ? null : DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture),
            DateOnly.Parse(publishDay, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact] // SAF-01 AC2: v1 from 2027-01-10, v2 from 2027-02-01: 2027-01-12 is v1, 2027-01-31 v1, 2027-02-01 v2, 2027-02-02 v2; before 2027-01-10 none; a Run 9 version without a date is in force since always but loses to a dated one in force
    public void InForce_GivenEffectiveDates_ThenLatestOnOrBeforeToday()
    {
        var v1 = Guid.CreateVersion7();
        var v2 = Guid.CreateVersion7();
        PermitVersionFact[] published = [new(v1, 1, new DateOnly(2027, 1, 10)), new(v2, 2, new DateOnly(2027, 2, 1))];
        Assert.Null(PermitR12Rules.InForce(published, new DateOnly(2027, 1, 9)));
        Assert.Equal(v1, PermitR12Rules.InForce(published, new DateOnly(2027, 1, 12)));
        Assert.Equal(v1, PermitR12Rules.InForce(published, new DateOnly(2027, 1, 31)));
        Assert.Equal(v2, PermitR12Rules.InForce(published, new DateOnly(2027, 2, 1)));
        Assert.Equal(v2, PermitR12Rules.InForce(published, new DateOnly(2027, 2, 2)));
        var legacy = Guid.CreateVersion7();
        Assert.Equal(legacy, PermitR12Rules.InForce([new(legacy, 1, null)], new DateOnly(2027, 1, 1)));
        Assert.Equal(v1, PermitR12Rules.InForce([new(legacy, 1, null), new(v1, 2, new DateOnly(2027, 1, 10))], new DateOnly(2027, 1, 12)));
    }

    // ------------------------------------------------------------------------------------------- locked keys

    [Fact] // SAF-47 AC2: dropping, retyping or un-requiring a locked field is named; adding a field or changing an unlocked one is not
    public void LockedKeys_GivenNextVersion_ThenDropsRetypesUnrequiresNamed()
    {
        IReadOnlyList<PermitFieldDef> prior = [F("space", "Space", locked: true), F("rescue_services", "Rescue", locked: true), F("hazards", "Hazards", locked: true),
            F("entry_date", "Date", "date", locked: true), F("problems_noted", "Problems", required: false, postSign: true)];
        IReadOnlyList<PermitFieldDef> next = [F("space", "Space renamed", locked: true), F("hazards", "Hazards", required: false, locked: true), F("entry_date", "Date", "text", locked: true),
            F("air_monitor_id", "Air monitor id", required: false)];
        Assert.Equal(["entry_date", "hazards", "rescue_services"], PermitR12Rules.LockedKeysMissing(prior, next).OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Empty(PermitR12Rules.LockedKeysMissing(prior, [.. prior, F("air_monitor_id", "Air monitor id", required: false)]));
    }

    // ------------------------------------------------------------------------------------------- depends_on cycles

    [Fact] // SAF-51: a direct cycle, an indirect cycle and a self link are cycles; a sibling or a new branch is not
    public void Cycle_GivenLinks_ThenAncestorsRefused()
    {
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7(), c = Guid.CreateVersion7(), d = Guid.CreateVersion7();
        PermitDependency[] open = [new(a, b), new(b, c)];
        Assert.True(PermitR12Rules.CreatesCycle(open, b, a));
        Assert.True(PermitR12Rules.CreatesCycle(open, c, a));
        Assert.True(PermitR12Rules.CreatesCycle(open, a, a));
        Assert.False(PermitR12Rules.CreatesCycle(open, a, c));
        Assert.False(PermitR12Rules.CreatesCycle(open, a, d));
        Assert.False(PermitR12Rules.CreatesCycle([], a, b));
    }
}
