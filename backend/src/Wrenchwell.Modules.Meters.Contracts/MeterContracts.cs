namespace Wrenchwell.Modules.Meters.Contracts;

/// <summary>Meter kinds (app.meter.kind): a cumulative register only counts up (wrapping at its rollover value); a gauge goes up and down.</summary>
public static class MeterKinds
{
    public const string Cumulative = "cumulative";
    public const string Gauge = "gauge";

    public static readonly string[] All = [Cumulative, Gauge];
}

/// <summary>Where readings come from (app.meter.source and app.meter_reading.source). "scan" arrives with the mobile app (1b).</summary>
public static class MeterSources
{
    public const string Manual = "manual";
    public const string Api = "api";
    public const string Csv = "csv";
    public const string Scan = "scan";

    public static readonly string[] Definable = [Manual, Api, Csv];
}

public static class MeterStatuses
{
    public const string Active = "active";
    public const string Replaced = "replaced";
    public const string Retired = "retired";
}

/// <summary>
/// Flags on a reading (app.meter_reading.flags). A "decrease", "conflict" or "outlier" reading is stored but is not current
/// and counts in no total (and feeds no PM meter trigger) until a reason supersedes it; "future_time" (observed ahead of the
/// server within the clock-skew tolerance) is informational. "outlier" (M050, PMS-20 AC5, fork K75): the rise from the
/// previous counted reading is more than <see cref="MeterRuleKeys.OutlierDeltaFactor"/> times the average rise of the previous
/// <see cref="MeterRuleKeys.OutlierMinReadings"/> counted readings (rule data).
/// </summary>
public static class ReadingFlags
{
    public const string Decrease = "decrease";
    public const string Conflict = "conflict";
    public const string FutureTime = "future_time";
    public const string Outlier = "outlier";

    public static readonly string[] Blocking = [Decrease, Conflict, Outlier];
}

/// <summary>Rule data of the reading rules (rule set meters.readings; values "orchestrator default, to confirm"; fork K75).</summary>
public static class MeterRuleKeys
{
    public const string RuleSet = "meters.readings";

    /// <summary>A new reading whose rise is more than this many times the average rise of the previous counted readings is flagged outlier.</summary>
    public const string OutlierDeltaFactor = "outlier_delta_factor";

    /// <summary>The number of previous counted readings (in the epoch) needed before any reading can be flagged outlier.</summary>
    public const string OutlierMinReadings = "outlier_min_readings";
}

/// <summary>The reasons a flagged reading is resolved with (AST-22 S2, PLT-34 AC3).</summary>
public static class ResolveReasons
{
    public const string Rollover = "rollover";
    public const string Replaced = "replaced";
    public const string Correction = "correction";

    public static readonly string[] All = [Rollover, Replaced, Correction];
}

/// <summary>Per-reading outcome of a submission (PLT-34 AC1).</summary>
public static class ReadingOutcomes
{
    public const string Accepted = "accepted";
    public const string Duplicate = "duplicate";
    public const string Rejected = "rejected";
}

/// <summary>Reason codes for a rejected reading; the API answers each with a sentence too.</summary>
public static class RejectCodes
{
    public const string NotFound = "not_found";
    public const string Forbidden = "forbidden";
    public const string Validation = "validation";
    public const string FutureTime = "future_time";
    public const string KeyConflict = "key_conflict";
    public const string Retired = "meter_retired";
}

// ------------------------------------------------------------------ meters

public sealed record MeterUnit(Guid Id, string Code, string Label, bool Active);

public sealed record MeterLookups(IReadOnlyList<MeterUnit> Units, IReadOnlyList<string> Kinds, IReadOnlyList<string> Sources, int FutureToleranceSeconds);

public sealed record CreateMeter(string? Name, string? Kind, Guid? UnitValueId, string? Source, decimal? RolloverValue, decimal? PlausibleMin, decimal? PlausibleMax);

public sealed record UpdateMeter(string? Name, Guid? UnitValueId, string? Source, decimal? RolloverValue, decimal? PlausibleMin, decimal? PlausibleMax, int RowVersion);

public sealed record RetireMeter(string? Reason, int RowVersion);

/// <summary>Replace meter (AST-22 S6): the old register ends at <see cref="ReplacedAt"/>, the new one starts at <see cref="InitialValue"/>, and total life continues.</summary>
public sealed record ReplaceMeter(DateTimeOffset? ReplacedAt, decimal? InitialValue, string? Reason, int RowVersion);

public sealed record MeterEpochRow(int EpochNo, string Reason, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, decimal StartingOffset);

public sealed record CurrentReading(Guid Id, decimal Value, decimal LifetimeValue, DateTimeOffset ObservedAt, string Source);

public sealed record MeterPermissions(bool CanRecord, bool CanEdit);

public sealed record MeterSummary(
    Guid Id,
    Guid AssetId,
    string Name,
    string Kind,
    Guid UnitValueId,
    string UnitCode,
    string UnitLabel,
    string Source,
    decimal? RolloverValue,
    decimal? PlausibleMin,
    decimal? PlausibleMax,
    string Status,
    int CurrentEpochNo,
    CurrentReading? Current,
    int NeedsReasonCount,
    Guid? LatestNeedsReasonId,
    decimal? LatestNeedsReasonValue,
    bool HasReadings,
    int RowVersion);

public sealed record AssetMeters(Guid AssetId, string AssetLabel, string TimeZone, MeterPermissions Permissions, IReadOnlyList<MeterSummary> Meters);

public sealed record MeterDetail(
    MeterSummary Meter,
    string AssetLabel,
    string AssetStatus,
    string TimeZone,
    MeterPermissions Permissions,
    IReadOnlyList<MeterEpochRow> Epochs);

public sealed record CreatedMeter(Guid Id);

// ------------------------------------------------------------------ readings

/// <summary>
/// One reading. <see cref="SourceRef"/> is the client-supplied idempotency key: a replay with the same key and payload
/// returns the original reading; the same key with a different payload is refused (409). The observed time is the
/// time on the meter (device time); the server stamps received_at.
/// </summary>
public sealed record RecordReading(decimal? Value, DateTimeOffset? ObservedAt, string? SourceRef, string? Note, DateTimeOffset? ClientTime, string? DeviceId,
    Guid? Id = null); // Run 8 MR8-10 (D10): optional client UUIDv7 id of the reading row; SourceRef dedupe stays first

/// <summary>A machine client's reading (PLT-34): the meter is named in the item.</summary>
public sealed record BatchReading(Guid? MeterId, decimal? Value, DateTimeOffset? ObservedAt, string? SourceRef, DateTimeOffset? ClientTime, string? DeviceId);

public sealed record BatchReadings(IReadOnlyList<BatchReading>? Readings);

public sealed record ReadingResult(
    string Outcome,
    Guid? ReadingId,
    Guid? MeterId,
    string? SourceRef,
    IReadOnlyList<string> Flags,
    bool Current,
    bool Rollover,
    string? Code,
    string? Message);

public sealed record BatchResult(int Accepted, int Duplicates, int Rejected, IReadOnlyList<ReadingResult> Results);

/// <summary>Give a reason for a flagged reading (AST-22 S2). Correction needs the corrected value.</summary>
public sealed record ResolveReading(string? Reason, decimal? CorrectedValue, string? Note);

/// <summary>Correct any reading (PLT-34 AC6): a superseding row is written; the original stays, with audit.</summary>
public sealed record CorrectReading(decimal? Value, string? Note);

public sealed record ReadingRow(
    Guid Id,
    decimal Value,
    decimal LifetimeValue,
    decimal? Delta,
    DateTimeOffset ObservedAt,
    DateTimeOffset ReceivedAt,
    string Source,
    string SourceRef,
    int EpochNo,
    IReadOnlyList<string> Flags,
    string? FlagReason,
    Guid? SupersedesReadingId,
    bool Superseded,
    bool NeedsReason,
    string? RecordedByName);

public sealed record ReadingQuery(DateOnly? From, DateOnly? To, int Page, int PageSize, Wrenchwell.SharedKernel.SortRequest? Sort = null);

public sealed record ReadingPage(IReadOnlyList<ReadingRow> Items, int Total, int PageNumber, int PageSize, string TimeZone);

/// <summary>One day (in the site's zone) of a meter's current readings: flagged and superseded readings are left out.</summary>
public sealed record DailyAggregate(
    DateOnly Day,
    int Readings,
    decimal Min,
    decimal Max,
    decimal Average,
    decimal Last,
    decimal LastLifetime,
    decimal Usage);

public sealed record DailyPage(IReadOnlyList<DailyAggregate> Items, int Total, int PageNumber, int PageSize, string TimeZone, string Kind, string UnitLabel);

/// <summary>
/// Run 3 R4a (F55): a number step of a work order checklist linked to a meter writes its reading through the one
/// submission path (MeterReadingService.SubmitAsync) with source_ref = the step id, so a retry, a replay or a later
/// revision of the step writes no second reading. Only when the meter belongs to <paramref name="assetId"/> (the
/// order line's asset). Returns true when a reading was written now, false when none was (another asset, or one exists).
/// </summary>
public interface IStepMeterReadings
{
    Task<bool> RecordFromStepAsync(Guid meterId, Guid assetId, decimal value, DateTimeOffset observedAt, string sourceRef, CancellationToken ct = default);
}

/// <summary>Run 13 R1: the meter event of a reading taken from a record.</summary>
public static class MeterRecordEvents
{
    public const string ReadingRecordedFromRecord = "meters.reading.recorded_from_record";
}
