using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Meters;

/// <summary>Shared row helpers for the two meter templates.</summary>
public sealed partial class MeterImportSupport(AppDbContext db, MeterAccess access)
{
    private readonly Dictionary<Guid, bool> _batches = [];

    public static string? Value(IReadOnlyDictionary<string, string?> values, string column) =>
        values.TryGetValue(column, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    /// <summary>The live asset with this tag, if the importer may act on meters at its site; null with a message otherwise (no existence leak across sites).</summary>
    public async Task<(MeterAsset? Asset, string? Error)> AssetByTagAsync(string tag, string action, CancellationToken ct)
    {
        var normalized = Spaces().Replace(tag.Trim(), " ").ToLowerInvariant();
        var id = await db.Set<Asset>().Where(a => a.TagNormalized == normalized && a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed)
            .Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        var asset = id is { } x ? await access.FindAssetAsync(x, ct) : null;
        if (asset is null || !await access.HasForSiteAsync(Actions.View, asset.SiteId, ct)) return (null, $"No active asset with tag {tag} in your sites.");
        if (!await access.HasForSiteAsync(action, asset.SiteId, ct)) return (null, $"You do not have permission to import meter data for asset {tag}.");
        return (asset, null);
    }

    /// <summary>The import batch row when the framework created one (stamped on created rows for traceability); null in a direct call.</summary>
    public async Task<Guid?> BatchAsync(Guid batchId, CancellationToken ct)
    {
        if (!_batches.TryGetValue(batchId, out var exists))
        {
            exists = await db.Set<ImportBatch>().AnyAsync(b => b.Id == batchId, ct);
            _batches[batchId] = exists;
        }

        return exists ? batchId : null;
    }

    /// <summary>ISO 8601 with an offset, or a local date and time read in the site's time zone (the database converts, as everywhere else).</summary>
    public async Task<DateTimeOffset?> ParseTimeAsync(string text, string zone, CancellationToken ct)
    {
        if (HasOffset().IsMatch(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset)) return withOffset;
        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return null;
        var rows = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT ((@d)::timestamp AT TIME ZONE @z) AS \"Value\"",
            new NpgsqlParameter("d", NpgsqlDbType.Timestamp) { Value = DateTime.SpecifyKind(local, DateTimeKind.Unspecified) }, new NpgsqlParameter("z", zone)).ToListAsync(ct);
        return rows[0];
    }

    public static decimal? Number(string? text) =>
        text is not null && decimal.TryParse(text.Replace(",", string.Empty, StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;

    public static ImportMessage[] Messages(DomainException ex) => ex is ValidationException v
        ? v.Errors.SelectMany(e => e.Value.Select(m => new ImportMessage(Column(e.Key), m))).ToArray()
        : [new ImportMessage(null, ex.Message)];

    private static string? Column(string field) => field switch
    {
        "value" or "correctedValue" => "value",
        "observedAt" => "observed_at",
        "sourceRef" => "external_key",
        "name" => "meter_name",
        "unitValueId" => "unit",
        "rolloverValue" => "rollover_value",
        "kind" => "kind",
        "source" => "source",
        _ => null,
    };

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"(Z|[+-]\d{2}:?\d{2})$", RegexOptions.IgnoreCase)]
    private static partial Regex HasOffset();
}

/// <summary>
/// CSV import of meter readings (PLT-34 AC4; PLT-31 owns the framework). Each row goes through the same submission
/// path as manual entry and the API (<see cref="MeterReadingService.SubmitAsync"/>): idempotency on the external key
/// (re-importing a row is "unchanged"; the same key with a different value or time is an error), the future-time
/// refusal, decrease and rollover rules. A unit column, when given, must match the meter's unit. Readings are history:
/// a committed batch of readings cannot be undone row by row; a wrong reading is corrected instead.
/// </summary>
public sealed class MeterReadingImportTemplate(AppDbContext db, MeterImportSupport support, MeterAccess access, MeterReadingService readings) : IImportTemplate
{
    public string TargetKind => "meter_readings";

    public int Version => 1;

    public int ImportOrder => 60;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("external_key", false, "Your reference for the reading; a re-imported row with the same key is skipped. Left empty, the asset tag, meter and time are the key.", "PLC7-000123"),
        new("asset_tag", true, "Tag of the asset the meter is on.", "CWP-01"),
        new("meter_name", true, "Name of the meter on that asset.", "Running hours"),
        new("observed_at", true, "When the meter showed the value: ISO 8601 with an offset, or a local date and time in the site's time zone.", "2026-10-30T08:00:00-05:00"),
        new("value", true, "The value the meter showed.", "4120.5"),
        new("unit", false, "The meter's unit (code or label); checked against the meter.", "hours"),
        new("note", false, "A note kept with the reading's audit record.", null),
    ];

    public (string Area, string Action) Permission => (Areas.Meters, Actions.Create);

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var tag = MeterImportSupport.Value(values, "asset_tag");
        var meterName = MeterImportSupport.Value(values, "meter_name");
        var observedText = MeterImportSupport.Value(values, "observed_at");
        var valueText = MeterImportSupport.Value(values, "value");
        var unitText = MeterImportSupport.Value(values, "unit");
        var key = MeterImportSupport.Value(values, "external_key");
        var errors = new List<ImportMessage>();
        if (tag is null) errors.Add(new("asset_tag", "Asset tag is required."));
        if (meterName is null) errors.Add(new("meter_name", "Meter name is required."));
        if (observedText is null) errors.Add(new("observed_at", "Observed time is required."));
        var value = MeterImportSupport.Number(valueText);
        if (valueText is null) errors.Add(new("value", "Value is required."));
        else if (value is null) errors.Add(new("value", $"'{valueText}' is not a number."));
        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);

        var (asset, error) = await support.AssetByTagAsync(tag!, Actions.Create, ct);
        if (asset is null) return ImportRowOutcome.Fail(key, new ImportMessage("asset_tag", error!));
        var meterId = await db.Set<Meter>().Where(m => m.AssetId == asset.Id && m.NameNormalized == meterName!.ToLower()).Select(m => (Guid?)m.Id).SingleOrDefaultAsync(ct);
        if (meterId is null) return ImportRowOutcome.Fail(key, new ImportMessage("meter_name", $"Asset {tag} has no meter named {meterName}."));
        var observed = await support.ParseTimeAsync(observedText!, asset.TimeZone, ct);
        if (observed is null) return ImportRowOutcome.Fail(key, new ImportMessage("observed_at", $"'{observedText}' is not a date and time."));

        var (meter, _) = await access.MeterAsync(meterId.Value, ct, forUpdate: true);
        if (unitText is not null)
        {
            var unit = await db.Set<ConfigListValue>().Where(v => v.Id == meter.UnitValueId).Select(v => new { v.Code, v.Label }).SingleAsync(ct);
            if (!string.Equals(unit.Code, unitText, StringComparison.OrdinalIgnoreCase) && !string.Equals(unit.Label, unitText, StringComparison.OrdinalIgnoreCase))
            {
                return ImportRowOutcome.Fail(key, new ImportMessage("unit", $"Meter {meter.Name} reads in {unit.Label}, not '{unitText}'."));
            }
        }

        var sourceRef = key ?? $"csv:{tag!.ToLowerInvariant()}|{meter.NameNormalized}|{observed.Value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture)}";
        try
        {
            var result = await readings.SubmitAsync(meter, asset, value, observed, sourceRef, MeterImportSupport.Value(values, "note"), null, null, MeterSources.Csv,
                await support.BatchAsync(context.BatchId, ct), ct);
            if (result.Outcome == ReadingOutcomes.Duplicate) return new ImportRowOutcome(ImportOutcomes.Unchanged, MeterReadingService.RecordType, result.ReadingId, key, []);
            var messages = new List<ImportMessage>();
            if (result.Flags.Contains(ReadingFlags.Decrease)) messages.Add(new("value", "Stored but flagged: lower than the previous reading. It needs a reason before it counts.", true));
            if (result.Flags.Contains(ReadingFlags.Conflict)) messages.Add(new("value", "Stored but flagged: does not fit the readings around it. It needs a reason before it counts.", true));
            if (result.Flags.Contains(ReadingFlags.Outlier)) messages.Add(new("value", "Stored but flagged: a much larger rise than the recent readings. It needs a reason before it counts.", true));
            if (result.Rollover) messages.Add(new("value", "Read as a rollover of the meter; a new epoch started.", true));
            return new ImportRowOutcome(ImportOutcomes.Created, MeterReadingService.RecordType, result.ReadingId, key, messages);
        }
        catch (DomainException ex)
        {
            return ImportRowOutcome.Fail(key, MeterImportSupport.Messages(ex));
        }
    }

    public Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default) =>
        Task.FromResult<string?>("Meter readings are kept as history and cannot be undone; correct a wrong reading on the meter's history screen.");

    public Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default) =>
        throw new ConflictException("Meter readings are kept as history and cannot be undone; correct a wrong reading instead.");
}

/// <summary>
/// CSV import of meter definitions (target kind "meters"): one row per meter on an asset, keyed by asset tag and meter
/// name. Re-importing an identical row is "unchanged"; a differing row is updated in update mode (the unit only while
/// the meter has no readings) and refused in create-only mode. Undo retires a meter that has no readings.
/// </summary>
public sealed class MeterImportTemplate(AppDbContext db, MeterImportSupport support, MeterService meters) : IImportTemplate
{
    public string TargetKind => "meters";

    public int Version => 1;

    public int ImportOrder => 50;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("asset_tag", true, "Tag of the asset the meter is on.", "CWP-01"),
        new("meter_name", true, "Name of the meter, unique on the asset.", "Running hours"),
        new("kind", true, "cumulative (only counts up) or gauge (goes up and down).", "cumulative"),
        new("unit", true, "Unit from the Meter unit list (code or label).", "hours"),
        new("source", false, "manual, api or csv; csv when empty.", "manual"),
        new("rollover_value", false, "For a cumulative meter: the value at which the register wraps to zero.", "100000"),
    ];

    public (string Area, string Action) Permission => (Areas.Meters, Actions.Edit);

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var tag = MeterImportSupport.Value(values, "asset_tag");
        var name = MeterImportSupport.Value(values, "meter_name");
        var kind = MeterImportSupport.Value(values, "kind")?.ToLowerInvariant();
        var unitText = MeterImportSupport.Value(values, "unit");
        var source = MeterImportSupport.Value(values, "source")?.ToLowerInvariant() ?? MeterSources.Csv;
        var rolloverText = MeterImportSupport.Value(values, "rollover_value");
        var rollover = MeterImportSupport.Number(rolloverText);
        var key = tag is null || name is null ? null : $"{tag}|{name}";
        var errors = new List<ImportMessage>();
        if (tag is null) errors.Add(new("asset_tag", "Asset tag is required."));
        if (name is null) errors.Add(new("meter_name", "Meter name is required."));
        if (kind is null) errors.Add(new("kind", "Kind is required (cumulative or gauge)."));
        if (unitText is null) errors.Add(new("unit", "Unit is required."));
        if (rolloverText is not null && rollover is null) errors.Add(new("rollover_value", $"'{rolloverText}' is not a number."));
        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);

        var (asset, error) = await support.AssetByTagAsync(tag!, Actions.Edit, ct);
        if (asset is null) return ImportRowOutcome.Fail(key, new ImportMessage("asset_tag", error!));
        var unit = await meters.UnitByCodeOrLabelAsync(unitText!, ct);
        if (unit is null || !unit.Active) return ImportRowOutcome.Fail(key, new ImportMessage("unit", $"'{unitText}' is not an active unit in the Meter unit list."));

        var existing = await db.Set<Meter>().SingleOrDefaultAsync(m => m.AssetId == asset.Id && m.NameNormalized == name!.ToLower(), ct);
        try
        {
            if (existing is null)
            {
                var created = await meters.CreateAsync(asset.Id, new CreateMeter(name, kind, unit.Id, source, rollover, null, null), ct);
                if (await support.BatchAsync(context.BatchId, ct) is { } batch)
                {
                    var m = await db.Set<Meter>().SingleAsync(x => x.Id == created.Id, ct);
                    m.ImportBatchId = batch;
                    await db.SaveChangesAsync(ct);
                }

                return new ImportRowOutcome(ImportOutcomes.Created, MeterService.RecordType, created.Id, key, []);
            }

            if (existing.Kind == kind && existing.UnitValueId == unit.Id && existing.Source == source && existing.RolloverValue == rollover)
            {
                return new ImportRowOutcome(ImportOutcomes.Unchanged, MeterService.RecordType, existing.Id, key, []);
            }

            if (context.Mode != "update") return ImportRowOutcome.Fail(key, new ImportMessage("meter_name", $"Asset {tag} already has a meter named {name} with other details."));
            if (existing.Kind != kind) return ImportRowOutcome.Fail(key, new ImportMessage("kind", "A meter's kind cannot change; add a new meter."));
            await meters.UpdateAsync(existing.Id, new UpdateMeter(existing.Name, unit.Id, source, rollover, existing.PlausibleMin, existing.PlausibleMax, existing.RowVersion), ct);
            return new ImportRowOutcome(ImportOutcomes.Updated, MeterService.RecordType, existing.Id, key, []);
        }
        catch (DomainException ex)
        {
            return ImportRowOutcome.Fail(key, MeterImportSupport.Messages(ex));
        }
    }

    public async Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default) =>
        await db.Set<MeterReading>().AnyAsync(r => r.MeterId == targetRecordId, ct) ? "The meter has readings since the import." : null;

    public async Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default)
    {
        var meter = await db.Set<Meter>().SingleOrDefaultAsync(m => m.Id == targetRecordId, ct) ?? throw new NotFoundException("Meter");
        if (meter.Status == MeterStatuses.Retired) return;
        await meters.RetireAsync(meter.Id, new RetireMeter($"Import undone: {reason}", meter.RowVersion), ct);
    }
}
