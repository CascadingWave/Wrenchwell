using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Meters;

/// <summary>
/// Meters on an asset (AST-22; PMS-20 owns meters, panel review 1 section 3): define with a unit from the "Meter unit"
/// configuration list, a kind (cumulative or gauge), a source and, for a cumulative register, its rollover value;
/// edit (the unit and kind are fixed once readings exist: a different unit is a new meter); retire, never delete
/// (PLT-15, AST-16 by analogy); and Replace meter, which ends the current epoch and starts a new one so total life
/// continues (AST-22 S6). Every change writes one audit event in the same transaction (PLT-22).
/// </summary>
public sealed class MeterService(AppDbContext db, IAuditWriter audit, MeterAccess access, MeterReadingService readings, IRetentionStamper retention, IClock clock)
{
    public const string RecordType = "meter";
    public const string EpochRecordType = "meter_epoch";
    public const string UnitListArea = "meters";
    public const string UnitListKind = "unit_of_measure";

    // ---------------------------------------------------------------- reads

    public async Task<MeterLookups> LookupsAsync(CancellationToken ct = default)
    {
        var units = await UnitsQuery().OrderBy(u => u.SortOrder).ThenBy(u => u.Label)
            .Select(u => new MeterUnit(u.Id, u.Code, u.Label, u.Active)).ToListAsync(ct);
        return new MeterLookups(units, MeterKinds.All, MeterSources.Definable, await readings.FutureToleranceSecondsAsync(ct));
    }

    public async Task<AssetMeters> ForAssetAsync(Guid assetId, CancellationToken ct = default)
    {
        var asset = await access.AssetAsync(assetId, ct);
        var meters = await db.Set<Meter>().Where(m => m.AssetId == assetId).OrderBy(m => m.Status == MeterStatuses.Retired).ThenBy(m => m.NameNormalized).ToListAsync(ct);
        var summaries = new List<MeterSummary>();
        foreach (var m in meters) summaries.Add(await SummaryAsync(m, ct));
        return new AssetMeters(asset.Id, asset.Label, asset.TimeZone, await PermissionsAsync(asset, ct), summaries);
    }

    public async Task<MeterDetail> DetailAsync(Guid meterId, CancellationToken ct = default)
    {
        var (meter, asset) = await access.MeterAsync(meterId, ct);
        var epochs = await db.Set<MeterEpoch>().Where(e => e.MeterId == meterId).OrderBy(e => e.EpochNo)
            .Select(e => new MeterEpochRow(e.EpochNo, e.Reason, e.StartedAt, e.EndedAt, e.StartingOffset)).ToListAsync(ct);
        return new MeterDetail(await SummaryAsync(meter, ct), asset.Label, asset.Status, asset.TimeZone, await PermissionsAsync(asset, ct), epochs);
    }

    // ---------------------------------------------------------------- define

    public async Task<CreatedMeter> CreateAsync(Guid assetId, CreateMeter req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var asset = await access.AssetAsync(assetId, ct);
        await access.EnsureAsync(Actions.Edit, asset, "You do not have permission to define meters at this site.", ct);
        if (!asset.Live) throw new ConflictException("This asset is retired or disposed; it takes no new meters.");

        var errors = new Dictionary<string, string[]>();
        var name = Clean(req.Name);
        if (name is null) errors["name"] = ["Name is required."];
        else if (name.Length > 100) errors["name"] = ["Keep the name to 100 characters."];
        else if (await db.Set<Meter>().AnyAsync(m => m.AssetId == assetId && m.NameNormalized == name.ToLower(), ct))
        {
            errors["name"] = [$"This asset already has a meter named {name}."];
        }

        if (req.Kind is not (MeterKinds.Cumulative or MeterKinds.Gauge)) errors["kind"] = ["Choose cumulative or gauge."];
        if (req.Source is null || !MeterSources.Definable.Contains(req.Source)) errors["source"] = ["Choose manual, API or CSV."];
        await ValidateUnitAsync(errors, req.UnitValueId, null, ct);
        ValidateNumbers(errors, req.Kind, req.RolloverValue, req.PlausibleMin, req.PlausibleMax);
        if (errors.Count > 0) throw new ValidationException(errors);

        var now = clock.UtcNow;
        var meter = new Meter
        {
            OrgId = orgId, Id = Ids.New(), AssetId = assetId, Name = name!, Kind = req.Kind!, UnitValueId = req.UnitValueId!.Value, Source = req.Source!,
            RolloverValue = req.RolloverValue, PlausibleMin = req.PlausibleMin, PlausibleMax = req.PlausibleMax, Status = MeterStatuses.Active, CurrentEpochNo = 1,
        };
        db.Add(meter);
        await db.SaveChangesAsync(ct);
        db.Add(new MeterEpoch { OrgId = orgId, Id = Ids.New(), MeterId = meter.Id, EpochNo = 1, StartingOffset = 0m, StartedAt = now, Reason = "initial" });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("meter.created", RecordType, meter.Id, null, new
        {
            asset_id = assetId, meter.Name, meter.Kind, unit_value_id = meter.UnitValueId, meter.Source, rollover_value = meter.RolloverValue,
            plausible_min = meter.PlausibleMin, plausible_max = meter.PlausibleMax,
        }, SiteId: asset.SiteId), ct);
        return new CreatedMeter(meter.Id);
    }

    public async Task<MeterDetail> UpdateAsync(Guid meterId, UpdateMeter req, CancellationToken ct = default)
    {
        var (meter, asset) = await access.MeterAsync(meterId, ct, forUpdate: true);
        await access.EnsureAsync(Actions.Edit, asset, "You do not have permission to change meters at this site.", ct);
        if (meter.Status == MeterStatuses.Retired) throw new ConflictException("This meter is retired and cannot be changed.");
        if (req.RowVersion != meter.RowVersion) throw new ConcurrencyException();

        var hasReadings = await db.Set<MeterReading>().AnyAsync(r => r.MeterId == meterId, ct);
        var errors = new Dictionary<string, string[]>();
        var name = Clean(req.Name);
        if (name is null) errors["name"] = ["Name is required."];
        else if (name.Length > 100) errors["name"] = ["Keep the name to 100 characters."];
        else if (await db.Set<Meter>().AnyAsync(m => m.AssetId == meter.AssetId && m.Id != meterId && m.NameNormalized == name.ToLower(), ct))
        {
            errors["name"] = [$"This asset already has a meter named {name}."];
        }

        if (req.Source is null || !MeterSources.Definable.Contains(req.Source)) errors["source"] = ["Choose manual, API or CSV."];
        if (req.UnitValueId != meter.UnitValueId)
        {
            // AST-22 S1: the unit is fixed once readings exist (also enforced by tg_meter_unit_freeze)
            if (hasReadings) errors["unitValueId"] = ["The unit is fixed once readings exist. Add a new meter for a different unit."];
            else await ValidateUnitAsync(errors, req.UnitValueId, null, ct);
        }

        ValidateNumbers(errors, meter.Kind, req.RolloverValue, req.PlausibleMin, req.PlausibleMax);
        if (errors.Count > 0) throw new ValidationException(errors);

        var old = new { meter.Name, unit_value_id = meter.UnitValueId, meter.Source, rollover_value = meter.RolloverValue, plausible_min = meter.PlausibleMin, plausible_max = meter.PlausibleMax };
        meter.Name = name!;
        meter.UnitValueId = req.UnitValueId!.Value;
        meter.Source = req.Source!;
        meter.RolloverValue = req.RolloverValue;
        meter.PlausibleMin = req.PlausibleMin;
        meter.PlausibleMax = req.PlausibleMax;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("meter.updated", RecordType, meter.Id, old, new
        {
            meter.Name, unit_value_id = meter.UnitValueId, meter.Source, rollover_value = meter.RolloverValue, plausible_min = meter.PlausibleMin, plausible_max = meter.PlausibleMax,
        }, SiteId: asset.SiteId), ct);
        return await DetailAsync(meterId, ct);
    }

    /// <summary>Retire, never delete: the meter and its readings stay as history; no reading is accepted afterwards.</summary>
    public async Task<MeterDetail> RetireAsync(Guid meterId, RetireMeter req, CancellationToken ct = default)
    {
        var (meter, asset) = await access.MeterAsync(meterId, ct, forUpdate: true);
        await access.EnsureAsync(Actions.Edit, asset, "You do not have permission to retire meters at this site.", ct);
        if (req.RowVersion != meter.RowVersion) throw new ConcurrencyException();
        if (meter.Status == MeterStatuses.Retired) throw new ConflictException("This meter is already retired.");
        var reason = Clean(req.Reason);
        if (reason is null) throw new ValidationException("reason", "Give a reason for retiring the meter.");
        if (reason.Length > 500) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        var now = clock.UtcNow;
        var open = await db.Set<MeterEpoch>().SingleOrDefaultAsync(e => e.MeterId == meterId && e.EndedAt == null, ct);
        if (open is not null && open.StartedAt < now) open.EndedAt = now;
        var oldStatus = meter.Status;
        meter.Status = MeterStatuses.Retired;
        await db.SaveChangesAsync(ct);
        await retention.StampAsync(RecordType, meter.Id, now, ct);
        await audit.WriteAsync(new AuditEntry("meter.retired", RecordType, meter.Id, new { status = oldStatus }, new { status = meter.Status }, reason, asset.SiteId), ct);
        return await DetailAsync(meterId, ct);
    }

    /// <summary>
    /// Replace meter (AST-22 S6): the current epoch ends at the replacement time, a new epoch starts there with reason
    /// "replacement", and the new register's first reading is recorded. The new epoch's offset keeps total life flat at
    /// the swap: lifetime = offset + register value continues from the old meter's last counted reading.
    /// </summary>
    public async Task<MeterDetail> ReplaceAsync(Guid meterId, ReplaceMeter req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var (meter, asset) = await access.MeterAsync(meterId, ct, forUpdate: true);
        await access.EnsureAsync(Actions.Edit, asset, "You do not have permission to replace meters at this site.", ct);
        if (req.RowVersion != meter.RowVersion) throw new ConcurrencyException();
        if (meter.Status == MeterStatuses.Retired) throw new ConflictException("This meter is retired. Add a new meter instead.");

        var now = clock.UtcNow;
        var at = (req.ReplacedAt ?? now).ToUniversalTime();
        var errors = new Dictionary<string, string[]>();
        var reason = Clean(req.Reason);
        if (reason is null) errors["reason"] = ["Give a reason for the replacement."];
        else if (reason.Length > 500) errors["reason"] = ["Keep the reason to 500 characters."];
        if (req.InitialValue is not { } initial) errors["initialValue"] = ["Enter the new meter's first reading."];
        else if (initial < 0 && meter.Kind == MeterKinds.Cumulative) errors["initialValue"] = ["A cumulative reading cannot be negative."];
        else if (meter.RolloverValue is { } r && initial >= r) errors["initialValue"] = [$"The reading must be below the rollover value of {ReadingRules.Format(r)}."];
        if (at > now.AddSeconds(await readings.FutureToleranceSecondsAsync(ct))) errors["replacedAt"] = ["The replacement time cannot be in the future."];

        var open = await db.Set<MeterEpoch>().SingleAsync(e => e.MeterId == meterId && e.EndedAt == null, ct);
        var last = await readings.LatestCountedAsync(meterId, open.Id, ct);
        if (at <= open.StartedAt || (last is not null && at <= last.ObservedAt))
        {
            errors["replacedAt"] = ["The replacement time must be after the current meter's last reading and the start of its epoch."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);

        var offset = ReadingRules.NextOffset(ResolveReasons.Replaced, open.StartingOffset, last?.Value ?? 0m, req.InitialValue!.Value, null);
        open.EndedAt = at;
        meter.CurrentEpochNo = open.EpochNo + 1;
        await db.SaveChangesAsync(ct);
        var epoch = new MeterEpoch { OrgId = orgId, Id = Ids.New(), MeterId = meterId, EpochNo = open.EpochNo + 1, StartingOffset = offset, StartedAt = at, Reason = "replacement" };
        db.Add(epoch);
        await db.SaveChangesAsync(ct);
        var reading = new MeterReading
        {
            OrgId = orgId, Id = Ids.New(), MeterId = meterId, MeterEpochId = epoch.Id, Value = req.InitialValue.Value, ObservedAt = at, ReceivedAt = now,
            Source = MeterSources.Manual, SourceRef = $"replacement:{epoch.Id}", FlagReason = $"First reading of the replacement meter: {reason}",
        };
        db.Add(reading);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("meter.replaced", RecordType, meter.Id,
            new { epoch_no = open.EpochNo, last_value = last?.Value, lifetime = open.StartingOffset + (last?.Value ?? 0m) },
            new { epoch_no = epoch.EpochNo, epoch_id = epoch.Id, replaced_at = at, starting_offset = offset, initial_value = reading.Value, initial_reading_id = reading.Id },
            reason, asset.SiteId), ct);
        return await DetailAsync(meterId, ct);
    }

    // ---------------------------------------------------------------- helpers

    internal async Task<MeterSummary> SummaryAsync(Meter m, CancellationToken ct)
    {
        var unit = await db.Set<ConfigListValue>().Where(v => v.Id == m.UnitValueId).Select(v => new { v.Code, v.Label }).SingleAsync(ct);
        var current = await readings.CurrentAsync(m.Id, ct);
        var flagged = await readings.NeedsReasonAsync(m.Id, ct);
        var latestFlagged = flagged.OrderByDescending(f => f.ObservedAt).FirstOrDefault();
        var hasReadings = current is not null || flagged.Count > 0 || await db.Set<MeterReading>().AnyAsync(r => r.MeterId == m.Id, ct);
        return new MeterSummary(m.Id, m.AssetId, m.Name, m.Kind, m.UnitValueId, unit.Code, unit.Label, m.Source, m.RolloverValue, m.PlausibleMin, m.PlausibleMax, m.Status,
            m.CurrentEpochNo, current, flagged.Count, latestFlagged?.Id, latestFlagged?.Value, hasReadings, m.RowVersion);
    }

    internal async Task<MeterPermissions> PermissionsAsync(MeterAsset asset, CancellationToken ct) =>
        new(await access.HasForSiteAsync(Actions.Create, asset.SiteId, ct) && asset.Live, await access.HasForSiteAsync(Actions.Edit, asset.SiteId, ct) && asset.Live);

    private IQueryable<ConfigListValue> UnitsQuery() =>
        from v in db.Set<ConfigListValue>()
        join l in db.Set<ConfigList>() on v.ListId equals l.Id
        where l.OwningArea == UnitListArea && l.Kind == UnitListKind
        select v;

    internal async Task<ConfigListValue?> UnitByCodeOrLabelAsync(string text, CancellationToken ct)
    {
        var t = text.Trim().ToLowerInvariant();
        return await UnitsQuery().Where(v => v.Code == t || v.Label.ToLower() == t).OrderByDescending(v => v.Active).FirstOrDefaultAsync(ct);
    }

    private async Task ValidateUnitAsync(Dictionary<string, string[]> errors, Guid? unitId, Guid? current, CancellationToken ct)
    {
        if (unitId is null) { errors["unitValueId"] = ["Choose a unit."]; return; }
        var unit = await UnitsQuery().SingleOrDefaultAsync(v => v.Id == unitId, ct);
        if (unit is null || (!unit.Active && unit.Id != current)) errors["unitValueId"] = ["Choose an active unit from the list."];
    }

    private static void ValidateNumbers(Dictionary<string, string[]> errors, string? kind, decimal? rollover, decimal? min, decimal? max)
    {
        if (rollover is { } r)
        {
            if (kind != MeterKinds.Cumulative) errors["rolloverValue"] = ["Only a cumulative meter has a rollover value."];
            else if (r <= 0) errors["rolloverValue"] = ["The rollover value must be greater than zero."];
            else if (r >= 100_000_000_000_000m) errors["rolloverValue"] = ["The rollover value is too large."];
        }

        if (min is { } a && max is { } b && b < a) errors["plausibleMax"] = ["The highest plausible value must not be below the lowest."];
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
