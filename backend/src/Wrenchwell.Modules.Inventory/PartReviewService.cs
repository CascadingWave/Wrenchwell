using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

public sealed record ReviewRow(Guid LineId, Guid WorkOrderId, string Number, string OrderStatus, string? AssetLabel, bool Critical, string Description, decimal Quantity,
    string? Unit, Guid EnteredBy, string? EnteredByName, int AgeDays, string ReviewState, Guid? PartId);

public sealed record ReviewLinkRequest(Guid? PartId, string? Reason);

public sealed record ReviewDismissRequest(string? Reason);

public sealed record ReviewCreateRequest(PartBody Part, string? Reason);

/// <summary>
/// Parts to review (INV-17, WOM-22; spec 5.7; Addendum D12, A1): non-catalogue work order lines wait here until a storeroom user links
/// them to a part, creates a part from them or dismisses them with a reason. Linking posts no issue. On an open order the line itself is
/// updated; on a sealed order (closed, cancelled, declined) the line is NEVER edited - the decision is a part_line_review correction
/// record (A1). Each decision writes its own event and inventory.review.decided. A line on a safety-critical asset is decided by a person
/// other than the one who entered it (409 approval_by_requester). Domain rule 5: nothing here blocks closing the order.
/// </summary>
public sealed class PartReviewService(AppDbContext db, InventoryAccess access, IAuditWriter audit, PartService parts, IPartRules rules, IClock clock)
{
    private static readonly string[] Sealed = ["closed", "cancelled", "declined"];

    public async Task<IReadOnlyList<ReviewRow>> ListAsync(string? state, CancellationToken ct)
    {
        var sites = await access.SitesAsync(Areas.Inventory, Actions.Edit, ct);
        var decided = await db.Set<PartLineReview>().Select(r => r.WorkOrderPartLineId).Distinct().ToListAsync(ct);
        var q = from l in db.Set<WorkOrderPartLine>().Where(l => l.ReviewFlag)
                join w in db.Set<WorkOrder>() on l.WorkOrderId equals w.Id
                select new { l, w };
        if (sites is not null) q = q.Where(x => sites.Contains(x.w.SiteId));
        var open = state != "decided";
        q = open ? q.Where(x => (x.l.ReviewState == "none" || x.l.ReviewState == "open") && !decided.Contains(x.l.Id))
                 : q.Where(x => (x.l.ReviewState != "none" && x.l.ReviewState != "open") || decided.Contains(x.l.Id));
        var rows = await q.OrderBy(x => x.l.CreatedAt).Take(500).ToListAsync(ct);
        var now = clock.UtcNow;
        var names = await db.Set<AppUser>().Where(u => rows.Select(r => r.l.EnteredBy).Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var result = new List<ReviewRow>();
        foreach (var x in rows)
        {
            var (label, critical) = await AssetAsync(x.l, ct);
            var outcome = x.l.ReviewState is "none" or "open"
                ? await db.Set<PartLineReview>().Where(r => r.WorkOrderPartLineId == x.l.Id).OrderByDescending(r => r.DecidedAt).Select(r => r.Outcome).FirstOrDefaultAsync(ct) ?? "open"
                : x.l.ReviewState;
            result.Add(new ReviewRow(x.l.Id, x.w.Id, x.w.Number, x.w.Status, label, critical, x.l.Description, x.l.Quantity, x.l.Unit, x.l.EnteredBy,
                names.GetValueOrDefault(x.l.EnteredBy), (int)(now - x.l.CreatedAt).TotalDays, outcome, x.l.PartId));
        }

        return result;
    }

    public async Task<ReviewRow> LinkAsync(Guid lineId, ReviewLinkRequest req, CancellationToken ct)
    {
        if (req.PartId is not { } partId) throw new ValidationException("partId", "Choose the catalogue part.");
        var (line, w) = await OpenLineAsync(lineId, ct);
        var part = await db.Set<Part>().SingleOrDefaultAsync(p => p.Id == partId, ct) ?? throw new NotFoundException("Part");
        if (part.Status != PartStates.Active) throw new CodedException(409, InventoryErrors.PartRetired, $"Part {part.PartNumber} is retired.");
        var assets = await AssetsAsync(line, ct);
        if (await rules.SuitabilityRefusalAsync(partId, assets, ct) is { } refusal) throw new CodedException(422, InventoryErrors.PartNotSuitable, refusal);
        await DecideAsync(line, w, "linked", part.Id, req.Reason, InventoryEvents.ReviewLinked, ct);
        return (await ListOneAsync(line.Id, ct))!;
    }

    public async Task<ReviewRow> CreatePartAsync(Guid lineId, ReviewCreateRequest req, CancellationToken ct)
    {
        var (line, w) = await OpenLineAsync(lineId, ct);
        // Gate 4 CSE-R5-15: a catalogue part is organization-wide, so creating one needs inventory.create on ALL sites (as POST /parts, OnAllSites)
        if (!access.IsSystem && await access.SitesAsync(Areas.Inventory, Actions.Create, ct) is not null)
            throw new ForbiddenException("Creating a catalogue part needs the inventory create permission on all sites; yours is limited to named sites.");
        var (view, _) = await parts.CreateAsync(req.Part, ct);
        await DecideAsync(line, w, "created", view.Id, req.Reason, InventoryEvents.ReviewCreated, ct);
        return (await ListOneAsync(line.Id, ct))!;
    }

    public async Task<ReviewRow> DismissAsync(Guid lineId, ReviewDismissRequest req, CancellationToken ct)
    {
        var reason = req.Reason?.Trim();
        if (reason is null || reason.Length is < 3 or > 500) throw new CodedException(422, InventoryErrors.ReasonRequired, "Give the reason for dismissing the line (3 to 500 characters).");
        var (line, w) = await OpenLineAsync(lineId, ct);
        await DecideAsync(line, w, "dismissed", null, reason, InventoryEvents.ReviewDismissed, ct);
        return (await ListOneAsync(line.Id, ct))!;
    }

    private async Task DecideAsync(WorkOrderPartLine line, WorkOrder w, string outcome, Guid? partId, string? reason, string eventName, CancellationToken ct)
    {
        var (_, critical) = await AssetAsync(line, ct);
        if (critical && line.EnteredBy == access.ActorId)
            throw new CodedException(409, InventoryErrors.ApprovalByRequester, "This line is on a safety-critical asset: a person other than the one who entered it must decide it.");
        var now = clock.UtcNow;
        var sealedOrder = Sealed.Contains(w.Status);
        var review = new PartLineReview
        {
            OrgId = line.OrgId, Id = Ids.New(), WorkOrderPartLineId = line.Id, Outcome = outcome, PartId = partId, Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            DecidedBy = access.ActorId, DecidedAt = now, CreatedAt = now, CreatedBy = access.ActorId,
        };
        db.Add(review);
        if (!sealedOrder)
        {
            line.ReviewState = outcome;
            line.ReviewDecidedBy = access.ActorId;
            line.ReviewDecidedAt = now;
            line.ReviewReason = review.Reason;
            if (partId is { } pid && outcome != "dismissed")
            {
                var part = await db.Set<Part>().SingleAsync(p => p.Id == pid, ct);
                line.PartId = pid;
                line.UnitId = part.BaseUnitId;
                line.NonCatalogue = false;
            }
        }

        await db.SaveChangesAsync(ct);
        var payload = new { lineId = line.Id, workOrderId = w.Id, number = w.Number, outcome, partId, critical, sealedOrder, correctionRecord = sealedOrder ? review.Id : (Guid?)null };
        await audit.WriteAsync(new AuditEntry(eventName, "work_order_part_line", line.Id, new { reviewState = "open" }, payload, review.Reason, w.SiteId), ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.ReviewDecided, "work_order_part_line", line.Id, null, payload, review.Reason, w.SiteId), ct);
    }

    private async Task<(WorkOrderPartLine Line, WorkOrder W)> OpenLineAsync(Guid lineId, CancellationToken ct)
    {
        var line = await db.Set<WorkOrderPartLine>().SingleOrDefaultAsync(l => l.Id == lineId && l.ReviewFlag, ct) ?? throw new NotFoundException("Part line");
        var w = await db.Set<WorkOrder>().SingleAsync(x => x.Id == line.WorkOrderId, ct);
        if (!await access.HasForSiteAsync(Areas.Inventory, Actions.Edit, w.SiteId, ct)) throw new NotFoundException("Part line");
        if (line.ReviewState is not ("none" or "open") || await db.Set<PartLineReview>().AnyAsync(r => r.WorkOrderPartLineId == line.Id, ct))
            throw new CodedException(409, InventoryErrors.PartlineInvalidTransition, "This line has already been reviewed.");
        return (line, w);
    }

    private async Task<ReviewRow?> ListOneAsync(Guid lineId, CancellationToken ct) =>
        (await ListAsync("decided", ct)).FirstOrDefault(r => r.LineId == lineId) ?? (await ListAsync("open", ct)).FirstOrDefault(r => r.LineId == lineId);

    private async Task<List<(Guid AssetClassId, string AssetLabel)>> AssetsAsync(WorkOrderPartLine line, CancellationToken ct) =>
        (await (from oa in db.Set<WorkOrderAsset>().Where(a => a.WorkOrderId == line.WorkOrderId && a.RemovedAt == null && (line.WorkOrderAssetId == null || a.Id == line.WorkOrderAssetId))
                join a in db.Set<Asset>() on oa.AssetId equals a.Id
                select new { a.AssetClassId, a.Name }).ToListAsync(ct)).Select(x => (x.AssetClassId, x.Name)).ToList();

    private async Task<(string? Label, bool Critical)> AssetAsync(WorkOrderPartLine line, CancellationToken ct)
    {
        var assets = await (from oa in db.Set<WorkOrderAsset>().Where(a => a.WorkOrderId == line.WorkOrderId && a.RemovedAt == null && (line.WorkOrderAssetId == null || a.Id == line.WorkOrderAssetId))
                            join a in db.Set<Asset>() on oa.AssetId equals a.Id
                            select new { a.Name, a.SafetyCritical }).ToListAsync(ct);
        return (assets.Count == 0 ? null : string.Join(", ", assets.Select(a => a.Name)), assets.Any(a => a.SafetyCritical));
    }
}
