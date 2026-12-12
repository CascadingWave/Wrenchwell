using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Labour rate administration (Run 3 R6b: WOM-18 AC2; Closeout spec 9.1 "a later rate change never changes a closed order"; contract
/// F111). Rates are per role in USD per hour from an effective date, append-only versions: a change is always a NEW row (M039: role, rate
/// and date never change). Reading needs work_orders.view_costs, adding work_orders.administer on all sites (the endpoint markers). A
/// second rate for the same role and date replaces the first by deactivating it (one active rate per role and date, ux_labor_rate_role_from;
/// the M039 "deactivate and enter again" path) - both audited. A time entry snapshots the rate in force on its occurred-at date when it
/// is recorded (R5a), so a Closed order's frozen cost never changes. Audited workorders.laborrate.changed with the rate it replaces.
/// </summary>
public sealed class LaborRateService(AppDbContext db, IAuditWriter audit, IClock clock, ILogger<LaborRateService> log)
{
    private const decimal RateMax = 999_999_999_999.99m; // numeric(14,2)
    private const int NoteMax = 500;

    public async Task<IReadOnlyList<LaborRateView>> ListAsync(CancellationToken ct = default)
    {
        var rows = await (from r in db.Set<LaborRate>().AsNoTracking()
                          join role in db.Set<Role>().AsNoTracking() on r.RoleId equals role.Id
                          orderby role.Name, r.EffectiveFrom descending, r.CreatedAt descending
                          select new { r, RoleName = role.Name }).ToListAsync(ct);
        var userIds = rows.Select(x => x.r.CreatedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. rows.Select(x => View(x.r, x.RoleName, names.GetValueOrDefault(x.r.CreatedBy)))];
    }

    public async Task<LaborRateView> AddAsync(AddLaborRateRequest req, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        if (req.RoleId is null) errors["roleId"] = ["Choose the role."];
        if (req.RatePerHourUsd is not { } rate || rate <= 0) errors["ratePerHourUsd"] = ["Enter the rate per hour in USD, more than zero."];
        else if (rate > RateMax || decimal.Round(rate, 2) != rate) errors["ratePerHourUsd"] = ["Enter the rate in USD with at most two decimals."];
        if (req.EffectiveFrom is null) errors["effectiveFrom"] = ["Choose the date the rate applies from."];
        var note = WorkOrderService.Clean(req.Note);
        if (note is { Length: > NoteMax }) errors["note"] = [$"Keep the note to {NoteMax} characters."];
        Role? role = null;
        if (req.RoleId is { } roleId && (role = await db.Set<Role>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == roleId, ct)) is null)
        {
            errors["roleId"] = ["Choose a role of this organization."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var from = req.EffectiveFrom!.Value;

        // the rate in force for the role on that date before this change (the audit's old value)
        var before = await db.Set<LaborRate>().AsNoTracking().Where(r => r.RoleId == role!.Id && r.Active && r.EffectiveFrom <= from)
            .OrderByDescending(r => r.EffectiveFrom).FirstOrDefaultAsync(ct);
        var sameDate = await db.Set<LaborRate>().SingleOrDefaultAsync(r => r.RoleId == role!.Id && r.Active && r.EffectiveFrom == from, ct);
        if (sameDate is not null)
        {
            sameDate.Active = false; // replaced, never rewritten (role, rate and date stay)
            await db.SaveChangesAsync(ct);
        }

        var row = new LaborRate { Id = Ids.New(), RoleId = role!.Id, RatePerHourUsd = req.RatePerHourUsd!.Value, EffectiveFrom = from, Active = true, Note = note };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AddendumEvents.LaborRateChanged, AddendumEntityTypes.LaborRate, row.Id,
            before is null ? null : new { rate_id = before.Id, rate_per_hour_usd = before.RatePerHourUsd, effective_from = before.EffectiveFrom },
            new
            {
                role_id = row.RoleId, role_name = role.Name, rate_per_hour_usd = row.RatePerHourUsd, effective_from = row.EffectiveFrom, currency = "USD",
                replaced_rate_id = sameDate?.Id, recorded_at = clock.UtcNow,
            }, note), ct);
        log.LogInformation("Labour rate {RateId} added for role {RoleId} from {EffectiveFrom}", row.Id, row.RoleId, row.EffectiveFrom);
        var created = await db.Set<LaborRate>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct);
        var name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == created.CreatedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        return View(created, role.Name, name);
    }

    private static LaborRateView View(LaborRate r, string roleName, string? createdByName) =>
        new(r.Id, r.RoleId, roleName, r.RatePerHourUsd, r.EffectiveFrom, r.Active, r.Note, r.CreatedBy, createdByName, r.CreatedAt);
}
