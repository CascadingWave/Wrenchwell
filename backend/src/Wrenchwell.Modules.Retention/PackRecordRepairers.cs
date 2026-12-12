using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13b R2 (HR12, RC6, HCF-24): the repairer set of a pack record: a doer of a work order linked to the record (open link of kind
/// work_order; the doers are the Work module's own rule, IDefectWorkOrders.DoersAsync) or the author of an entry of a kind the record's layout
/// names in repairer_entry_kinds. Generic over layout data; read under the caller's organization (RLS).
/// </summary>
public sealed class PackRecordRepairers(AppDbContext db, IDefectWorkOrders orders) : IPackRecordRepairers
{
    public const string LayoutKey = "repairer_entry_kinds";

    public async Task<bool> IsRepairerAsync(Guid packRecordId, Guid userId, CancellationToken ct = default)
    {
        var orderIds = await db.Set<PackRecordLink>().AsNoTracking()
            .Where(l => l.PackRecordId == packRecordId && l.LinkKind == Run12SafetyValues.LinkWorkOrder && l.EndedAt == null).Select(l => l.TargetId).ToListAsync(ct);
        if (orderIds.Count > 0 && (await orders.DoersAsync(orderIds, ct)).Contains(userId)) return true;
        var row = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == packRecordId).Select(r => new { r.RecordTypeId, r.LayoutVersion }).SingleOrDefaultAsync(ct);
        if (row is null) return false;
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        var kinds = (PackRecordFields.Layout(type, row.LayoutVersion ?? 0)?[LayoutKey] as JsonArray ?? []).Select(k => (string?)k).OfType<string>().ToList();
        return kinds.Count > 0 && await db.Set<PackRecordEntry>().AsNoTracking()
            .AnyAsync(e => e.PackRecordId == packRecordId && kinds.Contains(e.EntryKind) && e.ActorUserId == userId, ct);
    }
}
