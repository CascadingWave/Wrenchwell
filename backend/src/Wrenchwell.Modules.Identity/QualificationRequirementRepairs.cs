using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 14 R7 (FX14-5-AC3, AC4; K12, F505, D6): the repair of stored pack requirements that break F505. A row the pack provisioner inserted
/// (pack_provisioned, M252) blocks only when it is checked at signing alone; a live row stored on block with any other check point (an older
/// pack run, before the validator refused it) is set to the pack's value, warn, with one qualification.requirement.repaired audit row. The
/// update is conditional (WHERE still block), so two runs at once repair a row once and a second run changes nothing. Customer-created rows
/// (pack_provisioned false) and retired rows are never touched. Run per organization by the QualificationRequirementRepairJob (system actor).
/// </summary>
public sealed class QualificationRequirementRepairService(AppDbContext db, IAuditWriter audit)
{
    private const string Why = "F505 repair: a requirement of a pack blocks only at signing; at assignment it warns (the pack's value)";

    public async Task<int> RepairAsync(CancellationToken ct = default)
    {
        var candidates = await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(r => r.PackProvisioned && r.RetiredAt == null && r.Enforcement == QualificationScopes.Block)
            .Select(r => new { r.Id, r.CheckAt, r.EnforcementReason }).ToListAsync(ct);
        var repaired = 0;
        foreach (var r in candidates.Where(r => r.CheckAt.Any(c => c != QualificationScopes.AtSigning)))
        {
            var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE app.qualification_requirement SET enforcement = {QualificationScopes.Warn}, enforcement_reason = NULL, updated_at = now(), updated_by = {SystemActor.Id}, row_version = row_version + 1
                WHERE id = {r.Id} AND pack_provisioned AND retired_at IS NULL AND enforcement = {QualificationScopes.Block}
                """, ct);
            if (changed == 0) continue;
            await audit.WriteAsync(new AuditEntry(QualificationRequirementPackEvents.Repaired, IdentityR4EntityTypes.Requirement, r.Id,
                new { enforcement = QualificationScopes.Block, enforcement_reason = r.EnforcementReason, check_at = r.CheckAt },
                new { enforcement = QualificationScopes.Warn, check_at = r.CheckAt, pack_provisioned = true }, Why), ct);
            repaired++;
        }

        return repaired;
    }
}
