using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Meters;

/// <summary>
/// Run 13 R1 (FL2, FLT-15 AC1): the meters an asset class names in its pack_config. An auto_create meter exists once per asset (found by its
/// code, M211 app.meter.code; moving the asset out of the class and back finds the same meter); an on-demand meter is created when a person asks.
/// The unit is the unit-of-measure value whose code or label matches the pack's unit. Audited assets.meter.class_provisioned per meter created.
/// </summary>
public sealed class ClassMeterProvisioner(AppDbContext db, IAuditWriter audit, IClock clock) : IClassMeterProvisioner
{
    public async Task<int> EnsureAsync(Guid assetId, ClassPackConfig cfg, string? onDemandCode, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var wanted = cfg.Meters.Where(m => onDemandCode is null ? m.AutoCreate : m.Code == onDemandCode).ToList();
        if (onDemandCode is not null && wanted.Count == 0) throw new ValidationException("code", "This class has no meter with this code.");
        var created = 0;
        foreach (var m in wanted)
        {
            if (await db.Set<Meter>().AsNoTracking().AnyAsync(x => x.AssetId == assetId && x.Code == m.Code, ct)) continue;
            var unitId = await UnitAsync(m.Unit, ct) ?? throw new ValidationException("unit", $"No unit of measure {m.Unit} is set up for meter {m.Name}.");
            var meter = new Meter
            {
                OrgId = orgId, Id = Ids.New(), AssetId = assetId, Name = m.Name, Kind = MeterKinds.Cumulative, UnitValueId = unitId, Source = MeterSources.Manual,
                PlausibleMin = m.PlausibleMin, PlausibleMax = m.PlausibleMax, Status = MeterStatuses.Active, CurrentEpochNo = 1, Code = m.Code,
            };
            db.Add(meter);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
            {
                // Run 13 fix round 1 (PLAUSIBLE ClassMeters): a save at the same moment passed the same existence check and provisioned this
                // meter first (uq_meter_name or ux_meter_code refuses the second row); when the meter of this code now exists, this save reads
                // it as already provisioned; any other duplicate (a meter of the same name without the code) is still refused
                db.Entry(meter).State = EntityState.Detached;
                if (await db.Set<Meter>().AsNoTracking().AnyAsync(x => x.AssetId == assetId && x.Code == m.Code, ct)) continue;
                throw;
            }

            db.Add(new MeterEpoch { OrgId = orgId, Id = Ids.New(), MeterId = meter.Id, EpochNo = 1, StartingOffset = 0m, StartedAt = clock.UtcNow, Reason = "initial" });
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(AssetPackClassEvents.MeterClassProvisioned, MeterService.RecordType, meter.Id, null,
                new { asset_id = assetId, code = m.Code, name = m.Name, unit_value_id = unitId, plausible_min = m.PlausibleMin, plausible_max = m.PlausibleMax, on_demand = onDemandCode is not null }), ct);
            created++;
        }

        return created;
    }

    private async Task<Guid?> UnitAsync(string? unit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(unit)) return null;
        var u = unit.Trim().ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>().AsNoTracking()
                      join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                      where l.OwningArea == MeterService.UnitListArea && l.Kind == MeterService.UnitListKind && v.Active && (v.Code.ToLower() == u || v.Label.ToLower() == u)
                      select (Guid?)v.Id).FirstOrDefaultAsync(ct);
    }
}

/// <summary>
/// Run 13 R1 (FL2, FLT-15 AC4): a reading written from a pack record field that names a class meter (layout meter_code). The record's own
/// permission authorizes it (no meters.create check); the reading goes through <see cref="MeterReadingService.SubmitAsync"/> with source_ref =
/// the record id and the record's occurred-at as the reading time; outside the meter's plausible range is 422 and nothing is created.
/// </summary>
public sealed class RecordMeterReadings(AppDbContext db, MeterAccess access, MeterReadingService readings, IAuditWriter audit) : IRecordMeterReadings
{
    public async Task RecordAsync(Guid assetId, string meterCode, decimal value, DateTimeOffset observedAt, Guid recordId, CancellationToken ct = default)
    {
        var meterId = await db.Set<Meter>().AsNoTracking().Where(m => m.AssetId == assetId && m.Code == meterCode && m.Status != MeterStatuses.Retired).Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct)
                      ?? throw new ValidationException(meterCode, "The vehicle has no meter for this reading.");
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM app.meter WHERE id = {0} FOR UPDATE", [meterId], ct);
        var meter = await db.Set<Meter>().SingleAsync(m => m.Id == meterId, ct);
        if ((meter.PlausibleMin is { } min && value < min) || (meter.PlausibleMax is { } max && value > max))
            throw new ValidationException(meterCode, $"Reading is outside the plausible range {Fmt(meter.PlausibleMin)} to {Fmt(meter.PlausibleMax)}");
        var sourceRef = recordId.ToString("D");
        if (await db.Set<MeterReading>().AnyAsync(r => r.MeterId == meterId && r.SourceRef == sourceRef, ct)) return;
        var asset = await access.FindAssetAsync(assetId, ct) ?? throw new NotFoundException("Asset");
        await readings.SubmitAsync(meter, asset, value, observedAt, sourceRef, null, null, null, MeterSources.Manual, null, ct);
        await audit.WriteAsync(new AuditEntry(MeterRecordEvents.ReadingRecordedFromRecord, MeterService.RecordType, meter.Id, null,
            new { asset_id = assetId, code = meterCode, value, observed_at = observedAt, source_ref = sourceRef, record_id = recordId }, SiteId: asset.SiteId), ct);
    }

    private static string Fmt(decimal? d) => d is { } v ? v.ToString("#,0.##", System.Globalization.CultureInfo.InvariantCulture) : "any";
}
