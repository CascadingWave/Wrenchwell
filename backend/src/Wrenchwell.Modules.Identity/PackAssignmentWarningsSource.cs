using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 14 R6 (REF-61; Functional Spec Refrigerant R6 section 6.1): the report source pack_assignment_warnings. One row per live work order
/// assignment saved with a qualification warning, on an open work order whose asset is of a pack class whose pack is on at the order's site,
/// at the caller's sites: the order, the appliance, the person, the warning codes, the override reason, the assignment instant, its age in
/// days and the person's CURRENT certification state (a live read, labelled "now"). Every row carries warned = true (the tile counts rows).
/// Generic: no pack, class or type code here; the report definition and the tile are pack content.
/// </summary>
public sealed class PackAssignmentWarningsSource(AppDbContext db, IClock clock, IPersonCertificationReader certifications) : IPackRowSource
{
    public const string Code = "pack_assignment_warnings";
    private const string WarningPrefix = "qualification_";

    /// <summary>Review nit: the terminal work order statuses of the readiness port (completed, closed, cancelled, declined): such an order is not open.</summary>
    private static readonly string[] Terminal =
    [
        Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses.Completed, Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses.Closed,
        Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses.Cancelled, Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses.Declined,
    ];

    public string Source => Code;

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("work_order", "Work order", "text"), new("work_order_id", "Work order id", "text"), new("appliance", "Appliance", "text"), new("asset_id", "Asset id", "text"),
        new("person", "Person", "text"), new("user_id", "Person id", "text"), new("warning_codes", "Warnings", "text"), new("override_reason", "Reason given", "text"),
        new("assigned_at", "Assigned", "date"), new("age_days", "Age (days)", "number"), new("certification_now", "Certification now", "text"), new("warned", "Warned", "bool"),
    ];

    public (string Area, string Action) Permission => (Wrenchwell.Modules.Access.Contracts.Areas.Reports, Wrenchwell.Modules.Access.Contracts.Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var siteList = sites?.ToList();
        var rows = await (from a in db.Set<WorkOrderAssignment>().AsNoTracking()
                          join w in db.Set<WorkOrder>().AsNoTracking() on a.WorkOrderId equals w.Id
                          join u in db.Set<AppUser>().AsNoTracking() on a.AssigneeUserId equals u.Id
                          where a.State == WorkOrderAssignmentValues.Active && a.AssigneeUserId != null && a.WarningCodes.Length > 0
                                && !Terminal.Contains(w.Status) && (siteList == null || siteList.Contains(w.SiteId))
                          select new { a.WorkOrderId, w.Number, w.SiteId, UserId = a.AssigneeUserId!.Value, u.FullName, a.WarningCodes, a.WarningOverrideReason, a.AssignedAt })
            .ToListAsync(ct);
        rows = [.. rows.Where(r => r.WarningCodes.Any(c => c.StartsWith(WarningPrefix, StringComparison.Ordinal)))];
        if (rows.Count == 0) return [];
        var orders = rows.Select(r => r.WorkOrderId).Distinct().ToList();
        var assets = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                            join s in db.Set<Asset>().AsNoTracking() on l.AssetId equals s.Id
                            join c in db.Set<AssetClass>().AsNoTracking() on s.AssetClassId equals c.Id
                            where orders.Contains(l.WorkOrderId) && l.RemovedAt == null && c.PackItemCode != null
                            select new { l.WorkOrderId, s.Id, s.Tag, s.ShortCode, c.PackId }).ToListAsync(ct);
        var packs = assets.Select(a => a.PackId).OfType<Guid>().Distinct().ToList();
        var on = await db.Set<PackSwitch>().AsNoTracking().Where(s => packs.Contains(s.PackId) && s.State == "on" && s.EffectiveTo == null)
            .Select(s => new { s.PackId, s.SiteId }).ToListAsync(ct);
        var now = await certifications.ForUsersAsync([.. rows.Select(r => r.UserId).Distinct()], null, ct);
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var result = new List<JsonObject>();
        foreach (var r in rows.OrderBy(r => r.AssignedAt).ThenBy(r => r.WorkOrderId))
        {
            var asset = assets.FirstOrDefault(a => a.WorkOrderId == r.WorkOrderId && a.PackId is { } p && on.Any(o => o.PackId == p && (o.SiteId == null || o.SiteId == r.SiteId)));
            if (asset is null) continue;
            var assigned = await BusinessDate.DateOfAsync(db, r.AssignedAt, ct);
            result.Add(new JsonObject
            {
                ["work_order"] = r.Number, ["work_order_id"] = r.WorkOrderId.ToString(), ["appliance"] = asset.Tag ?? asset.ShortCode, ["asset_id"] = asset.Id.ToString(),
                ["person"] = r.FullName, ["user_id"] = r.UserId.ToString(), ["warning_codes"] = string.Join(", ", r.WarningCodes), ["override_reason"] = r.WarningOverrideReason,
                ["assigned_at"] = assigned.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ["age_days"] = today.DayNumber - assigned.DayNumber,
                ["certification_now"] = now.TryGetValue(r.UserId, out var c) ? c.State : PersonCertificationStates.None, ["warned"] = true,
            });
        }

        return result;
    }
}
