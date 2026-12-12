using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Mobile;

/// <summary>
/// Run 8 R2 (MOB-09-R8; OfflineSync spec v1 section 9; D11, D12, D14): the app raises a conflict with BOTH values
/// (own ops only); a planner with work_orders.edit at the record's site resolves it with a reason. Rows are RETAINED
/// (resolved, never deleted); the device value stays in the row whatever the choice - nothing is discarded.
/// </summary>
public sealed class MobileConflictService(AppDbContext db, ActorContext actor, IAccessEvaluator access, IAuditWriter audit, IClock clock)
{
    private static readonly string[] RecordTypes = ["work_order", "work_order_step", "time_entry", "reading", "comment"];

    /// <summary>
    /// AC3: raise. The record must exist INSIDE the caller's organization and (W6-F, K8-109 B3) at a site where the caller can view
    /// work orders; a foreign id or another site's record answers not found alike.
    /// </summary>
    public async Task<Guid> RaiseAsync(Guid deviceId, RaiseConflictRequest req, CancellationToken ct = default)
    {
        var type = req.RecordType?.Trim().ToLowerInvariant();
        if (type is null || !RecordTypes.Contains(type, StringComparer.Ordinal))
        {
            throw new ValidationException("recordType", "Choose one of: " + string.Join(", ", RecordTypes) + ".");
        }

        if (req.RecordId is not { } recordId || recordId == Guid.Empty) throw new ValidationException("recordId", "Name the record.");
        var field = req.Field?.Trim();
        if (field is not { Length: >= 1 and <= 100 }) throw new ValidationException("field", "Name the field (1 to 100 characters).");
        // W4a (K8-96 (4)): the technician's Keep mine reason, trimmed, at most 500 (the planner's cap); blank = none
        var reason = req.Reason?.Trim();
        if (reason is { Length: > 500 }) throw new ValidationException("reason", "Keep the reason to 500 characters or fewer.");
        if (string.IsNullOrEmpty(reason)) reason = null;
        // W4a (K8-96 (2)/(4)): keep_mine (default) leaves it open for the planner; keep_theirs records it resolved_server
        var decision = string.IsNullOrWhiteSpace(req.Decision) ? KeepMine : req.Decision.Trim().ToLowerInvariant();
        if (decision is not (KeepMine or KeepTheirs)) throw new ValidationException("decision", "Choose keep_mine or keep_theirs.");
        var site = (await WorkOrderOfAsync(type, recordId, ct))?.SiteId ?? throw new NotFoundException("Record");
        // W6-F (K8-109 B3): the record must sit at a site the caller can view work orders at (the download feed's own check,
        // MobileSyncService); otherwise the same 404 as a missing record - no cross-site existence oracle, no row written
        var my = await access.ForUserAsync(actor.ActorId, null, ct);
        if (!my.HasForSite(Areas.WorkOrders, Actions.View, site)) throw new NotFoundException("Record");

        var conflict = new SyncConflict
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(),
            RecordType = type, RecordId = recordId, Field = field,
            DeviceValue = Json(req.DeviceValue), ServerValue = Json(req.ServerValue),
            RaisedByUserId = actor.ActorId, DeviceId = deviceId, Status = "open", DeviceReason = reason,
        };
        if (decision == KeepTheirs)
        {
            // the technician accepted the office value on the phone: recorded as decided, the device value kept in the row
            conflict.Status = "resolved_server";
            conflict.ResolvedBy = actor.ActorId;
            conflict.ResolvedAt = clock.UtcNow;
            conflict.ResolutionReason = KeepTheirsReason;
        }

        db.Add(conflict);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.ConflictRaised, "sync_conflict", conflict.Id, null,
            new { record_type = type, record_id = recordId, field, device_id = deviceId, decision, has_reason = reason is not null }), ct);
        if (decision == KeepTheirs)
        {
            await audit.WriteAsync(new AuditEntry(MobileEvents.ConflictResolved, "sync_conflict", conflict.Id, null,
                new { choice = "server", record_type = type, record_id = recordId, decided_on = "device", device_id = deviceId }, KeepTheirsReason), ct);
        }

        return conflict.Id;
    }

    private const string KeepMine = "keep_mine";
    private const string KeepTheirs = "keep_theirs";
    private const string KeepTheirsReason = "Kept the office value on the device (Keep theirs).";

    /// <summary>
    /// W4a (K8-96 (3)): GET /mobile/sync/conflicts - ONLY the calling device's own conflicts (the tenant query filter keeps
    /// them inside the caller's organization), newest first, with the status, the decision and the planner's reason.
    /// W6-F (K8-108 #6): EVERY open conflict of the device (an open one is never cut off by newer resolved ones) plus the ones
    /// resolved in the last <see cref="RecentlyResolvedDays"/> days (at most <see cref="RecentlyResolvedMax"/>); the work-order
    /// numbers are read in one query.
    /// </summary>
    public async Task<IReadOnlyList<DeviceConflictRow>> DeviceListAsync(Guid deviceId, CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var mine = db.Set<SyncConflict>().AsNoTracking().Where(c => c.OrgId == org && c.DeviceId == deviceId);
        var open = await mine.Where(c => c.Status == "open").ToListAsync(ct);
        var since = clock.UtcNow.AddDays(-RecentlyResolvedDays);
        var resolved = await mine.Where(c => c.Status != "open" && c.ResolvedAt != null && c.ResolvedAt >= since)
            .OrderByDescending(c => c.ResolvedAt).Take(RecentlyResolvedMax).ToListAsync(ct);
        var rows = open.Concat(resolved).OrderByDescending(c => c.CreatedAt).ToList();
        var numbers = await NumbersAsync(rows, ct);
        return [.. rows.Select(c => new DeviceConflictRow(c.Id, c.RecordType, c.RecordId, c.Field, Parse(c.DeviceValue), Parse(c.ServerValue),
            c.Status, c.Status.StartsWith("resolved_", StringComparison.Ordinal) ? c.Status["resolved_".Length..] : null,
            c.DeviceReason, c.CreatedAt, c.ResolvedAt, c.ResolutionReason, numbers.GetValueOrDefault(c.RecordId)))];
    }

    private const int RecentlyResolvedDays = 30;
    private const int RecentlyResolvedMax = 200;

    /// <summary>W6-F (K8-108 #6): the governing work order's number for each conflict's record, in ONE query (no per-row read).</summary>
    private async Task<Dictionary<Guid, string>> NumbersAsync(IReadOnlyList<SyncConflict> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        List<Guid> Of(string type) => [.. rows.Where(r => r.RecordType == type).Select(r => r.RecordId).Distinct()];
        var orders = Of("work_order");
        var steps = Of("work_order_step");
        var times = Of("time_entry");
        var found = await db.Set<WorkOrder>().AsNoTracking().Where(w => orders.Contains(w.Id)).Select(w => new { RecordId = w.Id, w.Number })
            .Concat(from st in db.Set<WorkOrderStep>().AsNoTracking()
                    join w in db.Set<WorkOrder>().AsNoTracking() on st.WorkOrderId equals w.Id
                    where steps.Contains(st.Id)
                    select new { RecordId = st.Id, w.Number })
            .Concat(from t in db.Set<TimeEntry>().AsNoTracking()
                    join w in db.Set<WorkOrder>().AsNoTracking() on t.WorkOrderId equals w.Id
                    where times.Contains(t.Id)
                    select new { RecordId = t.Id, w.Number })
            .ToListAsync(ct);
        var map = new Dictionary<Guid, string>();
        foreach (var f in found) map.TryAdd(f.RecordId, f.Number);
        return map;
    }

    /// <summary>GET /sync-conflicts: only conflicts whose record sits at a site the caller holds work_orders.edit for.</summary>
    public async Task<IReadOnlyList<SyncConflictRow>> ListAsync(CancellationToken ct = default)
    {
        var my = await access.ForUserAsync(actor.ActorId, null, ct);
        var rows = await (from c in db.Set<SyncConflict>().AsNoTracking()
                          join u in db.Set<AppUser>().AsNoTracking() on c.RaisedByUserId equals u.Id
                          orderby c.CreatedAt descending
                          select new { c, u.FullName }).Take(500).ToListAsync(ct);
        var result = new List<SyncConflictRow>();
        foreach (var r in rows)
        {
            var wo = await WorkOrderOfAsync(r.c.RecordType, r.c.RecordId, ct);
            if (wo is not { } w || !my.HasForSite(Areas.WorkOrders, Actions.Edit, w.SiteId)) continue;
            result.Add(new SyncConflictRow(r.c.Id, r.c.RecordType, r.c.RecordId, r.c.Field, Parse(r.c.DeviceValue),
                Parse(r.c.ServerValue), r.c.Status, r.c.RaisedByUserId, r.FullName, r.c.CreatedAt,
                r.c.ResolvedBy, r.c.ResolvedAt, r.c.ResolutionReason, w.Number, r.c.DeviceReason));
        }

        return result;
    }

    /// <summary>AC2/AC5: resolve with a choice and a reason; a planner without the record's site answers not found.</summary>
    public async Task ResolveAsync(Guid conflictId, ResolveConflictRequest req, CancellationToken ct = default)
    {
        var choice = req.Choice?.Trim().ToLowerInvariant();
        if (choice is not ("server" or "device" or "merged")) throw new ValidationException("choice", "Choose server, device or merged.");
        var reason = req.Reason?.Trim();
        if (reason is not { Length: >= 3 and <= 500 }) throw new ValidationException("reason", "Give a reason (3 to 500 characters).");
        var conflict = await db.Set<SyncConflict>().SingleOrDefaultAsync(c => c.Id == conflictId, ct) ?? throw new NotFoundException("Conflict");
        var my = await access.ForUserAsync(actor.ActorId, null, ct);
        var site = (await WorkOrderOfAsync(conflict.RecordType, conflict.RecordId, ct))?.SiteId;
        if (site is not { } s || !my.HasForSite(Areas.WorkOrders, Actions.Edit, s)) throw new NotFoundException("Conflict"); // AC5: no oracle
        if (conflict.Status != "open") throw new ConflictException("This conflict was already resolved.");

        conflict.Status = "resolved_" + choice;
        conflict.ResolvedBy = actor.ActorId;
        conflict.ResolvedAt = clock.UtcNow;
        conflict.ResolutionReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.ConflictResolved, "sync_conflict", conflict.Id, null,
            new { choice, record_type = conflict.RecordType, record_id = conflict.RecordId }, reason), ct);
    }

    private sealed record WorkOrderRef(Guid SiteId, string Number);

    /// <summary>
    /// The work order that governs the conflict's record: its site (resolution right = work_orders.edit AT that site) and,
    /// Run 8 R4b (K8-62(7)), its number for the conflicts screen.
    /// </summary>
    private async Task<WorkOrderRef?> WorkOrderOfAsync(string recordType, Guid recordId, CancellationToken ct)
    {
        switch (recordType)
        {
            case "work_order":
                return await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == recordId).Select(w => new WorkOrderRef(w.SiteId, w.Number)).SingleOrDefaultAsync(ct);
            case "work_order_step":
                return await (from st in db.Set<WorkOrderStep>().AsNoTracking()
                              join w in db.Set<WorkOrder>().AsNoTracking() on st.WorkOrderId equals w.Id
                              where st.Id == recordId
                              select new WorkOrderRef(w.SiteId, w.Number)).SingleOrDefaultAsync(ct);
            case "time_entry":
                return await (from t in db.Set<TimeEntry>().AsNoTracking()
                              join w in db.Set<WorkOrder>().AsNoTracking() on t.WorkOrderId equals w.Id
                              where t.Id == recordId
                              select new WorkOrderRef(w.SiteId, w.Number)).SingleOrDefaultAsync(ct);
            default:
                // reading/comment records arrive with their rounds; an unknown id stays "not found", never a guess
                return null;
        }
    }

    private static string? Json(JsonElement? value) =>
        value is { ValueKind: not JsonValueKind.Undefined } v ? v.GetRawText() : null;

    private static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
