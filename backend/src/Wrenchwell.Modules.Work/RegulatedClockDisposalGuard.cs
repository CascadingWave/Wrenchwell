using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 13 R1 (FL5, FLT-17 AC3, RS-15): an open regulated deadline clock of an asset (a subject clock on the asset, or a clock of one of its work
/// orders; template regulated; running, extended, breached or paused) blocks its disposal until a person records a decision; at disposal the
/// clock is closed with the decision's reason in the same transaction (DC8 core: closed with a reason, audited).
/// </summary>
public sealed class RegulatedClockDisposalGuard(AppDbContext db, DeadlineClocks clocks) : IDisposalGuard
{
    public string Code => "open_regulated_clock";

    /// <summary>
    /// Run 14 R5 (spec 4, RR22; REF-58-AC1, AC7): the guard also reads the clocks of review tasks whose subject is a pack record of the asset (the
    /// refrigerant chain's repair and plan clocks, a fleet roadside record's copy-delivery clock): those now block a disposal and a retire too
    /// (spec risk 8, disclosed: the Fleet roadside copy-delivery clock blocks a vehicle's disposal until decided).
    /// </summary>
    private const string PackRecordSubject = "pack_record";

    private sealed record Row(Guid Id, Guid? WorkOrderId, string Label);

    public async Task<IReadOnlyList<DisposalBlocker>> BlockersAsync(Guid assetId, CancellationToken ct = default)
    {
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT c.id AS "Id", c.work_order_id AS "WorkOrderId",
                   t.name || coalesce(' on ' || w.number, '') || coalesce(' on ' || (SELECT p.title FROM app.review_task rt
                       JOIN app.pack_record p ON p.org_id = rt.org_id AND p.id = rt.subject_id
                       WHERE rt.org_id = c.org_id AND rt.clock_id = c.id AND rt.subject_kind = {PackRecordSubject} LIMIT 1), '') AS "Label"
            FROM app.work_order_clock c
            JOIN app.clock_template t ON t.org_id = c.org_id AND t.id = c.clock_template_id
            LEFT JOIN app.work_order w ON w.org_id = c.org_id AND w.id = c.work_order_id
            WHERE c.rule_type = 'deadline' AND c.deadline_status IN ('running', 'extended', 'breached', 'paused') AND t.regulated
              AND ((c.subject_kind = 'asset' AND c.subject_id = {assetId})
                   OR EXISTS (SELECT 1 FROM app.work_order_asset wa WHERE wa.org_id = c.org_id AND wa.work_order_id = c.work_order_id AND wa.asset_id = {assetId})
                   OR EXISTS (SELECT 1 FROM app.review_task rt JOIN app.pack_record p ON p.org_id = rt.org_id AND p.id = rt.subject_id
                              WHERE rt.org_id = c.org_id AND rt.clock_id = c.id AND rt.subject_kind = {PackRecordSubject} AND p.asset_id = {assetId}))
            ORDER BY c.started_at
            """).ToListAsync(ct);
        return [.. rows.Select(r => new DisposalBlocker("clock", r.Id, r.Label, true))];
    }

    public async Task OnDisposedAsync(Guid assetId, IReadOnlyList<DisposalDecisionView> decisions, CancellationToken ct = default)
    {
        foreach (var d in decisions.Where(d => d.BlockerKind == "clock"))
        {
            var workOrderId = await db.Set<WorkOrderClock>().AsNoTracking().Where(c => c.Id == d.BlockerId).Select(c => c.WorkOrderId).SingleOrDefaultAsync(ct);
            await clocks.CloseForDecisionAsync(d.BlockerId, workOrderId, d.Reason, ct);
        }
    }
}
