using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// Run 5 R1 (INV-01, spec 4.1, Addendum D3): the baseline units of measure of an organization (orchestrator default, to confirm),
/// seeded at provisioning and for existing organizations by the release upgrade; idempotent (a code the organization already has,
/// renamed or deactivated, is left as it is). Seeded units keep their code and may be deactivated, never renamed.
/// </summary>
public sealed class InventoryBaseline(AppDbContext db, IAuditWriter audit) : ITenantBaselineStep, ITenantUpgradeStep
{
    internal static readonly (string Code, string Name, string Kind, short Scale)[] Units =
    [
        ("each", "Each", "count", 0), ("box", "Box", "count", 0), ("case", "Case", "count", 0), ("pair", "Pair", "count", 0),
        ("lb", "Pound", "weight", 4), ("kg", "Kilogram", "weight", 3), ("oz", "Ounce", "weight", 3),
        ("gal", "Gallon", "volume", 3), ("L", "Litre", "volume", 3), ("ft", "Foot", "length", 3), ("m", "Metre", "length", 3), ("hr", "Hour", "time", 2),
    ];

    public async Task EnsureAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var existing = (await db.Set<UnitOfMeasure>().Select(u => u.Code).ToListAsync(ct)).Select(c => c.ToLowerInvariant()).ToHashSet();
        var added = new List<string>();
        foreach (var u in Units.Where(u => !existing.Contains(u.Code.ToLowerInvariant())))
        {
            db.Add(new UnitOfMeasure { OrgId = orgId, Id = Ids.New(), Code = u.Code, Name = u.Name, Kind = u.Kind, Scale = u.Scale, Active = true, Seeded = true });
            added.Add(u.Code);
        }

        // Run 14 R1 (G1 F5-REF-09-1, spec 2.7): a SEEDED unit whose baseline scale was raised (lb to 4, so one ounce, 0.0625 lb, is exact) is
        // raised in place, never lowered (InventoryAdmin keeps the never-lower rule); one audit row per unit, same unit of work
        var raised = new List<(Guid Id, string Code, short Old, short New)>();
        foreach (var u in await db.Set<UnitOfMeasure>().Where(x => x.Seeded).ToListAsync(ct))
        {
            var baseline = Units.FirstOrDefault(b => string.Equals(b.Code, u.Code, StringComparison.OrdinalIgnoreCase));
            if (baseline.Code is null || u.Scale >= baseline.Scale) continue;
            raised.Add((u.Id, u.Code, u.Scale, baseline.Scale));
            u.Scale = baseline.Scale;
        }

        if (added.Count == 0 && raised.Count == 0) return;
        await db.SaveChangesAsync(ct);
        if (added.Count > 0) await audit.WriteAsync(new AuditEntry(InventoryEvents.UnitCreated, InventoryEntityTypes.Unit, orgId, null, new { seeded = added }), ct);
        foreach (var r in raised)
            await audit.WriteAsync(new AuditEntry(InventoryEvents.UnitScaleRaised, InventoryEntityTypes.Unit, r.Id, null, new { code = r.Code, old_scale = r.Old, new_scale = r.New }), ct);
    }
}
