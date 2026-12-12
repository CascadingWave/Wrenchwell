using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The retention banner of a work order (Run 3 R6b: WOM-49 AC1-AC5, PEN-13 AC2; WorkOrders spec 7.12; Closeout spec 9.2 rule 6; contract
/// F110). GET /work-orders/{id}/retention for records.view holders who may see the order: the record type (work_order, registered in the
/// retention catalog), its retention period (the longest approved policy in force today; none = kept), the retain-until date when the
/// order is stamped, and whether a legal hold covers it ("Retention: held") or not ("Retention: kept"). No delete action exists for any
/// work order record (no DELETE route; the database refuses deletes), so DeleteAvailable is always false. Holds are placed through the
/// existing retention module (/api/v1/records/holds); this reads only.
/// </summary>
public sealed class RetentionBannerService(AppDbContext db, WorkOrderService orders, IRetentionStamper stamper, IRetentionSlots slots)
{
    private const string RecordTypeCode = "work_order";

    public async Task<RetentionBannerView> BannerAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Code == RecordTypeCode, ct);
        var held = await stamper.IsHeldAsync(RecordTypeCode, w.Id, ct);
        var today = await BusinessDate.TodayAsync(db, ct);
        var policies = await db.Set<RetentionPolicy>().AsNoTracking()
            .Where(p => p.RecordTypeId == type.Id && p.EffectiveFrom <= today && (p.EffectiveTo == null || p.EffectiveTo > today)).ToListAsync(ct);
        // the latest version per scope applies; across scopes the longest period wins (the retention engine's rule)
        var policy = policies.GroupBy(p => (p.Scope, p.OrgId)).Select(g => g.OrderByDescending(p => p.Version).First())
            .OrderByDescending(p => Until(today, p.PeriodValue, p.PeriodUnit)).FirstOrDefault();
        var stamp = await db.Set<RetentionStamp>().AsNoTracking().Where(s => s.RecordTypeId == type.Id && s.RecordId == w.Id).Select(s => (DateOnly?)s.RetainUntil)
            .SingleOrDefaultAsync(ct);
        // Run 13 R3 (FLT-21, seam P6): the clock slots of the order (a vehicle's orders: slot 1 closed, slot 2 the disposal); no end date while one is missing
        var slotted = await slots.SlotsAsync(RecordTypeCode, w.Id, ct);
        // Run 16 R5 (FX16-36, R3 note): an order not stamped yet whose slots all have an anchor shows the computed end (the longest slot end) with
        // the "computed" text; a read never writes a stamp; a missing anchor keeps "no end date"
        var computed = slotted.ComputedRetainUntil; // the stamping pass's own rule (null while any applicable slot has no end)
        var shown = stamp ?? (slotted.SlotPoliciesApply ? computed : null);
        return new RetentionBannerView(w.Id, type.Code, type.Name, type.Regulated, policy is null ? null : Period(policy.PeriodValue, policy.PeriodUnit), shown,
            held ? RetentionBanner.Held : RetentionBanner.Kept, held, held ? RetentionBanner.HeldLabel : RetentionBanner.KeptLabel, false,
            slotted.SlotPoliciesApply ? [.. slotted.Slots.Select(s => new WorkOrderRetentionSlot(s.ClockSlot, s.AnchorEvent, s.AnchorDate, s.EndDate))] : null,
            slotted.SlotPoliciesApply && stamp is null ? (computed is not null ? PackRetentionTexts.Computed : PackRetentionTexts.NoEndDate) : null);
    }

    private static DateOnly Until(DateOnly from, int value, string unit) => unit switch
    {
        "day" => from.AddDays(value),
        "month" => from.AddMonths(value),
        "year" => from.AddYears(value),
        _ => DateOnly.MaxValue, // an unknown unit keeps the record (fail keep)
    };

    private static string Period(int value, string unit) => $"{value} {unit}{(value == 1 ? string.Empty : "s")}";
}
