using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Catalog;

/// <summary>
/// Downtime cost rate per class (AST-29; the asset-level rate is the asset module's, same table). USD only (P3); the rate
/// is the customer's own figure. Rows are never overwritten: a change ends the row in force (effective_to) and starts a
/// new one, so earlier valuations keep the rate that applied on their date (AC4). A change takes effect on the
/// organization's business date today; when the row in force started today, the change takes effect the next day
/// (one row per start date) and the response says so through the effective dates.
/// </summary>
public sealed class DowntimeRateService(AppDbContext db, IAuditWriter audit) : IDowntimeRates
{
    public const string Currency = "USD";
    public const string AppliesToClass = "asset_class";

    public async Task<DowntimeRateRef?> ClassRateAsync(Guid classId, DateOnly? asOf = null, CancellationToken ct = default)
    {
        var day = asOf ?? await BusinessDate.TodayAsync(db, ct);
        var row = await db.Set<DowntimeCostRate>()
            .Where(r => r.AppliesTo == AppliesToClass && r.AssetClassId == classId && r.EffectiveFrom <= day && (r.EffectiveTo == null || r.EffectiveTo > day))
            .OrderByDescending(r => r.EffectiveFrom).FirstOrDefaultAsync(ct);
        return row is null ? null : Ref(row);
    }

    public async Task<IReadOnlyList<DowntimeRateRef>> ClassRateHistoryAsync(Guid classId, CancellationToken ct = default) =>
        (await db.Set<DowntimeCostRate>().Where(r => r.AppliesTo == AppliesToClass && r.AssetClassId == classId).OrderByDescending(r => r.EffectiveFrom).ToListAsync(ct))
        .Select(Ref).ToList();

    /// <summary>
    /// Sets (or clears, with null) the class rate. Returns true when something changed. Writes one audit event with the
    /// old and new values (AST-29 AC4). The caller has already validated the amount (not negative).
    /// </summary>
    public async Task<bool> SetClassRateAsync(Guid classId, decimal? ratePerHour, string? note, CancellationToken ct = default)
    {
        var today = await BusinessDate.TodayAsync(db, ct);
        // the latest open row (in force now, or starting tomorrow after a same-day change)
        var open = await db.Set<DowntimeCostRate>().Where(r => r.AppliesTo == AppliesToClass && r.AssetClassId == classId && r.EffectiveTo == null)
            .OrderByDescending(r => r.EffectiveFrom).FirstOrDefaultAsync(ct);
        if (open?.RatePerHour == ratePerHour || (open is null && ratePerHour is null)) return false;

        var from = open is null || open.EffectiveFrom < today ? today : open.EffectiveFrom.AddDays(1);
        object? old = null;
        if (open is not null)
        {
            old = new { rate_per_hour = open.RatePerHour, currency = Currency, effective_from = open.EffectiveFrom };
            open.EffectiveTo = from;
        }

        DowntimeCostRate? row = null;
        if (ratePerHour is { } rate)
        {
            row = new DowntimeCostRate { Id = Ids.New(), AppliesTo = AppliesToClass, AssetClassId = classId, RatePerHour = rate, EffectiveFrom = from, Note = note };
            db.Add(row);
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(row is null ? "downtime_cost_rate.ended" : "downtime_cost_rate.set", "downtime_cost_rate", row?.Id ?? open!.Id, old,
            row is null ? new { effective_to = from } : new { rate_per_hour = row.RatePerHour, currency = Currency, effective_from = from, asset_class_id = classId },
            note), ct);
        return true;
    }

    private static DowntimeRateRef Ref(DowntimeCostRate r) =>
        new(r.Id, r.AppliesTo, (r.AssetClassId ?? r.AssetId)!.Value, r.RatePerHour, Currency, r.EffectiveFrom, r.EffectiveTo, r.Note);
}
