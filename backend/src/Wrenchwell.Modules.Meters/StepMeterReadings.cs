using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Meters.Contracts;

namespace Wrenchwell.Modules.Meters;

/// <summary>
/// Run 3 R4a (F55): the reading a meter-linked checklist number step writes. The step's own permission (work_orders.execute)
/// authorizes it, so no meters.create check is made here; the meter row is locked and the reading goes through
/// <see cref="MeterReadingService.SubmitAsync"/> (source manual: a person typed it) with source_ref = the step id. An
/// existing reading under that source_ref (a retry or a revision of the step) is kept and nothing new is written.
/// </summary>
public sealed class StepMeterReadings(AppDbContext db, MeterAccess access, MeterReadingService readings) : IStepMeterReadings
{
    public async Task<bool> RecordFromStepAsync(Guid meterId, Guid assetId, decimal value, DateTimeOffset observedAt, string sourceRef, CancellationToken ct = default)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM app.meter WHERE id = {0} FOR UPDATE", [meterId], ct);
        var meter = await db.Set<Meter>().SingleOrDefaultAsync(m => m.Id == meterId, ct);
        if (meter is null || meter.AssetId != assetId || meter.Status == MeterStatuses.Retired) return false;
        if (await db.Set<MeterReading>().AnyAsync(r => r.MeterId == meterId && r.SourceRef == sourceRef, ct)) return false;
        var asset = await access.FindAssetAsync(assetId, ct);
        if (asset is null || !asset.Live) return false;
        await readings.SubmitAsync(meter, asset, value, observedAt, sourceRef, null, null, null, MeterSources.Manual, null, ct);
        return true;
    }
}
