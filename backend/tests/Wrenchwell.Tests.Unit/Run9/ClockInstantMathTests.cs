using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run9;

/// <summary>
/// Run 9 R1b (QA, red first, D31: one table-driven test per rule type): the pure arithmetic of hour clocks (PEN-02), minimum waits (PEN-03)
/// and pauses (PEN-04) in <see cref="ClockInstantMath"/> (Work.Contracts, ClockRun9Contracts.cs; signatures binding, K-forks). The tables are
/// DATA FILES under Run9/Data (clock_hour_cases.json, clock_minwait_cases.json, clock_pause_cases.json, copied to the output): a changed row
/// changes the expected result with no code change. DST crossings in America/Chicago both directions and the spring gap are rows (H1, H2,
/// H4, H5, W2, W3, W5, W6, I2). Also: the PEN-01-AC15 regression guard (the Run 4 table clock_due_cases.json is byte-for-byte the committed
/// file), and the PM allow-list entries of PEN-11 and AM-03. Red until R1b: NotImplementedException from the stubs.
/// QA readings (stated): the explanation of an hour clock names the start and the due in the site zone as "yyyy-MM-dd HH:mm ABBR" and the
/// length as "n hours" (PEN-02 Design example "Started 2027-11-06 23:00 CDT, plus 10 hours of real time, due 2027-11-07 08:00 CST").
/// </summary>
public sealed class ClockInstantMathTests
{
    private static JsonElement Load(string file)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Run9", "Data", file);
        Assert.True(File.Exists(path), $"{file} is copied to the test output (csproj Content Run9/Data/clock_*.json)");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    private static readonly Lazy<JsonElement> Hours = new(() => Load("clock_hour_cases.json"));
    private static readonly Lazy<JsonElement> Waits = new(() => Load("clock_minwait_cases.json"));
    private static readonly Lazy<JsonElement> Pauses = new(() => Load("clock_pause_cases.json"));

    private static TheoryData<string> Ids(JsonElement root, string array)
    {
        var data = new TheoryData<string>();
        foreach (var c in root.GetProperty(array).EnumerateArray()) data.Add(c.GetProperty("id").GetString()!);
        return data;
    }

    private static JsonElement Row(JsonElement root, string array, string id) =>
        root.GetProperty(array).EnumerateArray().Single(c => c.GetProperty("id").GetString() == id);

    public static TheoryData<string> HourIds => Ids(Hours.Value, "cases");

    public static TheoryData<string> WaitIds => Ids(Waits.Value, "cases");

    public static TheoryData<string> PauseDayIds => Ids(Pauses.Value, "days");

    public static TheoryData<string> PauseInstantIds => Ids(Pauses.Value, "instant");

    private static DateTimeOffset Instant(JsonElement e, string name) => DateTimeOffset.Parse(e.GetProperty(name).GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private static DateOnly Date(JsonElement e, string name) => DateOnly.ParseExact(e.GetProperty(name).GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly? OptDate(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Date(e, name) : null;

    /// <summary>A duration rule in hours (PEN-02: hours only for kind duration); the length is the row's data.</summary>
    private static ClockRule HourRule(int length) => new("duration", ClockHourUnit.Hours, length, null, "start", null, null, 0, false, true, "none");

    // ============================================================================ PEN-02 (AC1, AC2, AC3): hours are absolute real time

    [Theory] // PEN-02-AC1/AC2/AC3 and the DST gap/overlap rows: due instant = start + length real hours, the site-local date of the due, the explanation in the site zone
    [MemberData(nameof(HourIds))]
    public void PEN02_GivenHourRuleRow_WhenComputeDueInstant_ThenAbsoluteInstantLocalDateAndExplanation(string id)
    {
        var c = Row(Hours.Value, "cases", id);
        var zone = c.GetProperty("zone").GetString()!;
        var start = Instant(c, "startAt");
        var exp = c.GetProperty("expected");

        var due = ClockInstantMath.ComputeDueInstant(HourRule(c.GetProperty("length").GetInt32()), start, zone);

        Assert.Equal(Instant(exp, "dueAt"), due.DueAt);
        Assert.Equal(TimeSpan.FromHours(c.GetProperty("length").GetInt32()), due.DueAt - start); // exactly n real hours, whatever the zone does
        Assert.Equal(Date(exp, "dueLocalDate"), due.DueLocalDate);
        var text = string.Join(" | ", due.Explanation);
        foreach (var part in exp.GetProperty("explanation").EnumerateArray().Select(p => p.GetString()!))
            Assert.True(text.Contains(part, StringComparison.Ordinal), $"{id}: the explanation names \"{part}\": {text}");
    }

    [Fact] // PEN-02-AC1 (source acceptance) pinned outside the data file: 23:00 CDT the night before the autumn change plus 10 hours is 08:00 CST, not 09:00
    public void PEN02_AC1_GivenTenHoursBeforeAutumnChange_WhenComputed_ThenEightOClockCst()
    {
        var due = ClockInstantMath.ComputeDueInstant(HourRule(10), new DateTimeOffset(2027, 11, 6, 23, 0, 0, TimeSpan.FromHours(-5)), "America/Chicago");
        Assert.Equal(new DateTimeOffset(2027, 11, 7, 14, 0, 0, TimeSpan.Zero), due.DueAt);
        Assert.Contains(due.Explanation, l => l.Contains("08:00 CST", StringComparison.Ordinal));
        Assert.DoesNotContain(due.Explanation, l => l.Contains("09:00", StringComparison.Ordinal));
    }

    // ============================================================================ PEN-03 (AC1, AC4): earliest close

    [Theory] // PEN-03-AC1/AC4 and the DST rows: hours absolute, days as site-local calendar days at the local start time (gap forward, overlap earlier)
    [MemberData(nameof(WaitIds))]
    public void PEN03_GivenMinimumWaitRow_WhenEarliestClose_ThenExpectedInstant(string id)
    {
        var c = Row(Waits.Value, "cases", id);
        var got = ClockInstantMath.EarliestClose(Instant(c, "startAt"), c.GetProperty("length").GetInt32(), c.GetProperty("unit").GetString()!, c.GetProperty("zone").GetString()!);
        Assert.Equal(Instant(c, "expected"), got);
    }

    [Fact] // PEN-03-AC4 pinned: two days across the spring change are two local days at the same local time (47 real hours), not 48 real hours
    public void PEN03_AC4_GivenTwoDaysAcrossSpringChange_WhenEarliestClose_ThenNotFortyEightHours()
    {
        var start = new DateTimeOffset(2027, 3, 13, 15, 0, 0, TimeSpan.Zero);
        var got = ClockInstantMath.EarliestClose(start, 2, "days", "America/Chicago");
        Assert.Equal(TimeSpan.FromHours(47), got - start);
    }

    [Theory] // PEN-03-AC7 (unit edge): an unknown minimum-wait unit is refused by the arithmetic too (never silently treated as days)
    [InlineData("weeks")]
    [InlineData("minutes")]
    [InlineData("")]
    public void PEN03_AC7_GivenUnknownUnit_WhenEarliestClose_ThenArgumentException(string unit)
    {
        Assert.ThrowsAny<ArgumentException>(() => ClockInstantMath.EarliestClose(new DateTimeOffset(2027, 6, 10, 19, 30, 0, TimeSpan.Zero), 1, unit, "America/Chicago"));
    }

    // ============================================================================ PEN-04 (AC1, AC2, AC4, AC5): pause shifts

    [Theory] // PEN-04-AC1/AC4/AC5: day clocks resume with the days that were left; an unshifted cap wins unless pause_extends_cap
    [MemberData(nameof(PauseDayIds))]
    public void PEN04_GivenDayPauseRow_WhenShiftDays_ThenExpectedDue(string id)
    {
        var c = Row(Pauses.Value, "days", id);
        var got = ClockInstantMath.ShiftDays(Date(c, "dueAtPause"), Date(c, "pause"), Date(c, "resume"), OptDate(c, "cap"), c.GetProperty("pauseExtendsCap").GetBoolean());
        Assert.Equal(Date(c, "expected"), got);
    }

    [Theory] // PEN-04-AC2: hour clocks shift by the paused span in absolute time
    [MemberData(nameof(PauseInstantIds))]
    public void PEN04_GivenInstantPauseRow_WhenShiftInstant_ThenDuePlusPausedSpan(string id)
    {
        var c = Row(Pauses.Value, "instant", id);
        var got = ClockInstantMath.ShiftInstant(Instant(c, "dueAt"), Instant(c, "pausedAt"), Instant(c, "resumedAt"));
        Assert.Equal(Instant(c, "expected"), got);
        Assert.Equal(Instant(c, "resumedAt") - Instant(c, "pausedAt"), got - Instant(c, "dueAt"));
    }

    [Fact] // PEN-04 edge: a resume before the pause is refused (never a negative shift)
    public void PEN04_GivenResumeBeforePause_WhenShifted_ThenArgumentException()
    {
        Assert.ThrowsAny<ArgumentException>(() => ClockInstantMath.ShiftInstant(new DateTimeOffset(2027, 6, 2, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 6, 1, 18, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 6, 1, 17, 0, 0, TimeSpan.Zero)));
        Assert.ThrowsAny<ArgumentException>(() => ClockInstantMath.ShiftDays(new DateOnly(2027, 3, 31), new DateOnly(2027, 3, 11), new DateOnly(2027, 3, 10), null, false));
    }

    // ============================================================================ PEN-01-AC15: the Run 4 table is unchanged (regression)

    /// <summary>SHA-256 of backend/tests/Wrenchwell.Tests.Unit/Run4/Data/clock_due_cases.json as committed at 03f7f06 (computed by QA R1b, LF line ends per .gitattributes).</summary>
    private const string ClockDueCasesSha256 = "9e1b3a6cde23cb3847a5af6d52bb4108e291f2cbd61684c3ced1b543525b8509";

    [Fact] // PEN-01-AC15: clock_due_cases.json (rows D1-D4, M1-M4, F1-F6, W1-W7, R1-R6, C1-C4, Z1-Z3, run by the untouched Run4 ClockComputeDueTests theory) is byte-for-byte the committed file
    public void PEN01_AC15_GivenRun4ClockDueTable_WhenHashed_ThenByteForByteUnchanged()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Run4", "Data", "clock_due_cases.json");
        Assert.True(File.Exists(path), "the Run 4 table is copied to the output");
        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        Assert.Equal(ClockDueCasesSha256, hash);

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var ids = doc.RootElement.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToHashSet(StringComparer.Ordinal);
        foreach (var prefix in new[] { "D", "M", "F", "W", "R", "C", "Z" }) Assert.Contains(ids, i => i.StartsWith(prefix, StringComparison.Ordinal)); // every row family named by AC15 is still there
    }

    [Fact] // PEN-01-AC15 detector control: the hash check fails on one changed byte
    public void PEN01_AC15_Control_GivenOneChangedByte_WhenHashed_ThenDiffers()
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Run4", "Data", "clock_due_cases.json"));
        bytes[^2] ^= 0x01;
        Assert.NotEqual(ClockDueCasesSha256, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    // ============================================================================ PEN-11 / AM-03: PM allow-list entries

    [Theory] // PEN-11 (SAF-K1-29) asset_checked_out maps to assets.custody.checked_out; AM-03 calculation_event maps to calculations.event.emitted
    [InlineData("asset_checked_out", "assets.custody.checked_out")]
    [InlineData("calculation_event", "calculations.event.emitted")]
    public void PEN11_AM03_GivenPmEventCode_WhenLookedUp_ThenAllowedAndMappedToTheAuditEvent(string code, string audit)
    {
        Assert.True(PmEventCodes.IsAllowed(code), $"{code} is on the PM allow-list");
        Assert.Equal(audit, PmEventCodes.AuditEventOf[code]);
    }

    [Fact] // PEN-11-AC3 control: an unregistered code stays refused; the five R4/R5 codes are unchanged
    public void PEN11_AC3_GivenUnregisteredCode_WhenLookedUp_ThenRefusedAndOldCodesKept()
    {
        Assert.False(PmEventCodes.IsAllowed("asset_borrowed"));
        Assert.Equal("workorders.workorder.completed", PmEventCodes.AuditEventOf[PmEventCodes.WorkOrderCompleted]);
        Assert.Equal("asset.status_changed", PmEventCodes.AuditEventOf[PmEventCodes.AssetStatusChanged]);
        Assert.Equal(15, PmEventCodes.AuditEventOf.Count); // Run 15 R7 (disclosed amendment, F1703): calibration_approved (an approved calibration record completes a calibration PM, FDA-36); Run 13 Gate 4 (disclosed amendment, F1297): Run 13 R3 adds pack_record_signed (a signed pack record completes a PM, FLT-41); Run 12 R3 (disclosed amendment, F509: three event codes added); Run 12 R4 (disclosed amendment, QA17 owed: asset_created, asset_altered, pack_record_created)
    }
}
