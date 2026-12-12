using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Transfers with approval (AST-17, scr-ast-transfer-*): a request never moves the asset; a different person with
/// transfers.approve on both sites approves or rejects; completion moves the asset (and its active descendants when
/// children follow) in one transaction, recording a followed transfer per descendant so every asset's location history
/// is complete; a completed transfer is frozen (DB trigger tg_transfer_completed_freeze) and a correction is a further
/// transfer. Requester and approvers are notified (transfer_requested, transfer_decided).
/// </summary>
public sealed class TransferService(
    AppDbContext db,
    IAuditWriter audit,
    AssetAccess access,
    IAccessEvaluator evaluator,
    IAssetStructureReader structure,
    AssetService assets,
    EquipmentTree tree,
    INotifier notifier,
    IClock clock)
{
    public const string EntityType = "asset_transfer";
    internal const string TransferReasons = "transfer reason";
    private const string FollowedPrefix = "Followed parent transfer ";

    public static string Reference(Guid id) => "TR-" + id.ToString("N")[^6..].ToUpperInvariant();

    public async Task<CreatedTransfer> RequestAsync(RequestTransfer req, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        if (req.AssetId is null) errors["assetId"] = ["Choose the asset."];
        if (req.ToLocationId is null) errors["toLocationId"] = ["To location is required."];
        if (req.ReasonValueId is null && AssetService.Clean(req.ReasonText) is null) errors["reasonValueId"] = ["Reason is required."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var (asset, from) = await assets.LoadAsync(req.AssetId!.Value, ct);
        if (!AssetStatuses.IsLive(asset.Status)) throw new ConflictException("A retired or disposed asset cannot be transferred.");
        var to = await structure.LocationAsync(req.ToLocationId!.Value, ct);
        if (to is null || !await access.HasForSiteAsync(Areas.Assets, Actions.View, to.SiteId, ct)) throw new ValidationException("toLocationId", "Choose a location in your sites.");
        if (!to.Open) throw new ValidationException("toLocationId", "This location or its site is closed and takes no new assets.");
        if (to.Id == asset.LocationId) throw new ValidationException("toLocationId", "The asset is already in this location.");

        // AST-17 S4: a cross-site transfer needs the requester's permission on both sites
        var fromOk = await access.HasForSiteAsync(Areas.Transfers, Actions.Create, from.SiteId, ct);
        var toOk = await access.HasForSiteAsync(Areas.Transfers, Actions.Create, to.SiteId, ct);
        if (!fromOk || !toOk)
        {
            var missing = !fromOk ? from.SiteName : to.SiteName;
            throw new ForbiddenException(from.SiteId == to.SiteId
                ? $"You do not have permission to request transfers at {missing}."
                : $"A transfer from {from.SiteName} to {to.SiteName} needs your permission on both sites; you have none at {missing}.");
        }

        var (reasonId, reasonLabel) = await assets.ReasonAsync(TransferReasons, req.ReasonValueId, req.ReasonText, "reasonValueId", errors, ct);
        if (errors.Count > 0) throw new ValidationException(errors);
        var open = await db.Set<AssetTransfer>().Where(t => t.AssetId == asset.Id && (t.Status == "requested" || t.Status == "approved")).FirstOrDefaultAsync(ct);
        if (open is not null) throw new ConflictException($"A transfer is already open for this asset ({Reference(open.Id)}). Cancel it first or open it.");
        // R3 (D13): when children follow, the requester learns now if any child sits where they cannot change it
        var following = req.ChildrenFollow ? await FollowingChildrenAsync(asset.Id, to.Id, ct) : [];
        if (req.ChildrenFollow) await assets.EnsureChildrenEditableAsync(following, ct);
        // custody (D12, spec 4.6): a checked-out asset, or a following child that is out, cannot be transferred
        await CustodyGuard.EnsureNotCheckedOutAsync(db, access, following.Select(c => c.Id).Append(asset.Id), ct);

        var t = new AssetTransfer
        {
            OrgId = asset.OrgId, Id = Ids.New(), AssetId = asset.Id, FromLocationId = asset.LocationId, ToLocationId = to.Id, ReasonValueId = reasonId,
            ReasonText = reasonLabel!, RequestedBy = access.ActorId, RequestedAt = clock.UtcNow, Status = "requested", ChildrenFollow = req.ChildrenFollow,
        };
        db.Add(t);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("transfer.requested", EntityType, t.Id, null,
            new { asset_id = asset.Id, from_location_id = t.FromLocationId, to_location_id = t.ToLocationId, reason = reasonLabel, children_follow = t.ChildrenFollow },
            reasonLabel, SiteId: from.SiteId), ct);

        var approvers = await ApproversAsync(from.SiteId, to.SiteId, t.RequestedBy, ct);
        if (approvers.Count > 0)
        {
            await notifier.NotifyAsync(new NotifyRequest("transfer_requested", approvers,
                new Dictionary<string, string> { ["asset"] = $"{asset.ShortCode} {asset.Name}", ["from"] = from.Path, ["to"] = to.Path },
                EntityType, t.Id, $"transfer_requested:{t.Id}"), ct);
        }

        return new CreatedTransfer(t.Id, Reference(t.Id));
    }

    public Task<TransferDetail> ApproveAsync(Guid id, TransferDecision req, CancellationToken ct = default) => DecideAsync(id, "approved", req, ct);

    public Task<TransferDetail> RejectAsync(Guid id, TransferDecision req, CancellationToken ct = default) => DecideAsync(id, "rejected", req, ct);

    private async Task<TransferDetail> DecideAsync(Guid id, string decision, TransferDecision req, CancellationToken ct)
    {
        var (t, from, to) = await LoadAsync(id, ct);
        if (t.Status == "completed") throw new ConflictException("A completed transfer cannot change; record a further transfer.");
        await EnsureApproverAsync(t, from, to, ct);
        if (t.Status != "requested") throw new ConflictException($"This transfer is {t.Status}; only a requested transfer can be decided.");
        if (req.RowVersion != t.RowVersion) throw new ConcurrencyException();
        var reason = AssetService.Clean(req.Reason);
        if (decision == "rejected" && reason is null) throw new ValidationException("reason", "Give a reason for rejecting.");
        if (reason is { Length: > 500 }) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        t.Status = decision;
        t.Decision = decision;
        t.DecidedAt = clock.UtcNow;
        t.ApproverId = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry($"transfer.{decision}", EntityType, t.Id, new { status = "requested" }, new { status = decision }, reason, SiteId: from.SiteId), ct);
        var asset = await db.Set<Asset>().SingleAsync(a => a.Id == t.AssetId, ct);
        await notifier.NotifyAsync(new NotifyRequest("transfer_decided", [t.RequestedBy],
            new Dictionary<string, string> { ["asset"] = $"{asset.ShortCode} {asset.Name}", ["decision"] = decision },
            EntityType, t.Id, $"transfer_decided:{t.Id}:{decision}"), ct);
        return await DetailAsync(id, ct);
    }

    /// <summary>AST-17 S3: the location changes on completion and not before; children follow when chosen; history keeps the location at the time.</summary>
    public async Task<TransferDetail> CompleteAsync(Guid id, TransferDecision req, CancellationToken ct = default)
    {
        var (t, from, to) = await LoadAsync(id, ct);
        if (t.Status == "completed") throw new ConflictException("This transfer is already completed; a correction is a further transfer.");
        await EnsureSiteRightsAsync(from, to, Actions.Approve, "complete", ct);
        if (t.Status != "approved") throw new ConflictException("Only an approved transfer can be completed.");
        if (req.RowVersion != t.RowVersion) throw new ConcurrencyException();
        var asset = await db.Set<Asset>().SingleAsync(a => a.Id == t.AssetId, ct);
        if (asset.LocationId != t.FromLocationId) throw new ConflictException("The asset has moved since this transfer was requested. Cancel it and request a new one.");
        if (!AssetStatuses.IsLive(asset.Status)) throw new ConflictException("A retired or disposed asset cannot be moved.");
        var dest = await structure.LocationAsync(t.ToLocationId, ct);
        if (dest is null || !dest.Open) throw new ConflictException("The destination location or its site is now closed. Cancel this transfer.");

        await tree.LockAsync(ct);
        var now = clock.UtcNow;
        var moved = new List<Guid>();
        var followingNow = t.ChildrenFollow ? await FollowingChildrenAsync(asset.Id, t.ToLocationId, ct) : [];
        if (t.ChildrenFollow) await assets.EnsureChildrenEditableAsync(followingNow, ct);
        // custody (D12, spec 4.6): checked before any row is written, after the R3 child checks
        await CustodyGuard.EnsureNotCheckedOutAsync(db, access, followingNow.Select(c => c.Id).Append(asset.Id), ct);
        if (t.ChildrenFollow)
        {
            var children = followingNow;
            // R3 (D13): Assets.Edit at each child's site and its edit restriction were checked above, before any row is written
            foreach (var child in children)
            {
                db.Add(new AssetTransfer
                {
                    OrgId = t.OrgId, Id = Ids.New(), AssetId = child.Id, FromLocationId = child.LocationId, ToLocationId = t.ToLocationId, ReasonValueId = t.ReasonValueId,
                    ReasonText = FollowedPrefix + Reference(t.Id), RequestedBy = t.RequestedBy, RequestedAt = t.RequestedAt, ApproverId = t.ApproverId,
                    Decision = t.Decision, DecidedAt = t.DecidedAt, EffectiveAt = now, Status = "completed", ChildrenFollow = false,
                });
                child.LocationId = t.ToLocationId;
                moved.Add(child.Id);
            }
        }

        asset.LocationId = t.ToLocationId;
        t.Status = "completed";
        t.EffectiveAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("transfer.completed", EntityType, t.Id, new { status = "approved" }, new { status = "completed", effective_at = now }, SiteId: from.SiteId), ct);
        // one audit event on the moved asset itself, naming the children that followed (AST-02 S5)
        await audit.WriteAsync(new AuditEntry("asset.moved", AssetService.RecordType, asset.Id, new { location_id = t.FromLocationId },
            new { location_id = t.ToLocationId, transfer_id = t.Id, children_moved = moved }, t.ReasonText, SiteId: dest.SiteId, FieldName: "location_id"), ct);
        return await DetailAsync(id, ct);
    }

    /// <summary>The live descendants that move with the parent (those not already at the destination).</summary>
    private async Task<List<Asset>> FollowingChildrenAsync(Guid assetId, Guid toLocationId, CancellationToken ct)
    {
        var descendants = await tree.DescendantsAsync(assetId, ct);
        return await db.Set<Asset>()
            .Where(a => descendants.Contains(a.Id) && a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed && a.LocationId != toLocationId)
            .ToListAsync(ct);
    }

    public async Task<TransferDetail> CancelAsync(Guid id, TransferDecision req, CancellationToken ct = default)
    {
        var (t, from, to) = await LoadAsync(id, ct);
        if (t.Status == "completed") throw new ConflictException("A completed transfer cannot change; record a further transfer.");
        var isRequester = t.RequestedBy == access.ActorId;
        if (!isRequester) await EnsureSiteRightsAsync(from, to, Actions.Approve, "cancel", ct);
        if (t.Status is not ("requested" or "approved")) throw new ConflictException($"This transfer is {t.Status} and cannot be cancelled.");
        if (req.RowVersion != t.RowVersion) throw new ConcurrencyException();
        var reason = AssetService.Clean(req.Reason);
        if (reason is { Length: > 500 }) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        var old = t.Status;
        t.Status = "cancelled";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("transfer.cancelled", EntityType, t.Id, new { status = old }, new { status = "cancelled" }, reason, SiteId: from.SiteId), ct);
        return await DetailAsync(id, ct);
    }

    /// <summary>Server sort (UX1 contract E): status and the two dates; default newest request first.</summary>
    private static readonly SortMap<AssetTransfer> ListSorts = SortMap<AssetTransfer>.By(t => t.Id)
        .Key("status", t => t.Status).Key("requestedAt", t => t.RequestedAt).Key("effectiveAt", t => t.EffectiveAt);

    public async Task<TransferPage> ListAsync(TransferQuery q, CancellationToken ct = default)
    {
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, 200);
        var visible = await VisibleAsync(ct);
        var any = await visible.AnyAsync(ct);
        var query = visible;
        if (!string.IsNullOrWhiteSpace(q.Status)) query = query.Where(t => t.Status == q.Status);
        if (q.AssetId is { } assetId) query = query.Where(t => t.AssetId == assetId);
        if (q.SiteId is { } site)
        {
            var nodes = structure.LocationSubtree(site);
            query = query.Where(t => nodes.Contains(t.FromLocationId) || nodes.Contains(t.ToLocationId));
        }

        var awaiting = await AwaitingMeAsync(visible, ct);
        if (q.AwaitingMe) query = query.Where(t => awaiting.Contains(t.Id));
        var total = await query.CountAsync(ct);
        var ordered = ListSorts.Apply(query, q.Sort) ?? query.OrderByDescending(t => t.RequestedAt).ThenByDescending(t => t.Id);
        var rows = await ordered.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        var assetIds = rows.Select(r => r.AssetId).Distinct().ToList();
        var assetLabels = await db.Set<Asset>().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.ShortCode} {a.Name}", ct);
        var paths = await structure.PathsAsync(rows.SelectMany(r => new[] { r.FromLocationId, r.ToLocationId }), ct);
        var userIds = rows.Select(r => r.RequestedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return new TransferPage(rows.Select(r => new TransferListItem(r.Id, Reference(r.Id), r.AssetId, assetLabels.GetValueOrDefault(r.AssetId, "Asset"),
            paths.TryGetValue(r.FromLocationId, out var f) ? f.Path : "Unknown", paths.TryGetValue(r.ToLocationId, out var to) ? to.Path : "Unknown",
            names.GetValueOrDefault(r.RequestedBy, "Unknown"), r.Status, r.RequestedAt, r.EffectiveAt, r.ReasonText.StartsWith(FollowedPrefix, StringComparison.Ordinal))).ToList(),
            total, page, size, awaiting.Count, any);
    }

    public async Task<TransferDetail> DetailAsync(Guid id, CancellationToken ct = default)
    {
        var (t, from, to) = await LoadAsync(id, ct);
        var asset = await db.Set<Asset>().SingleAsync(a => a.Id == t.AssetId, ct);
        var assetPath = (await structure.PathsAsync([asset.LocationId], ct)).TryGetValue(asset.LocationId, out var ap) ? ap.Path : "Unknown";
        var children = new List<AssetRef>();
        if (t.ChildrenFollow && t.Status != "completed")
        {
            var descendants = await tree.DescendantsAsync(asset.Id, ct);
            var kids = await db.Set<Asset>().Where(a => descendants.Contains(a.Id) && a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed).OrderBy(a => a.TagNormalized).ToListAsync(ct);
            var kidPaths = await structure.PathsAsync(kids.Select(k => k.LocationId), ct);
            children = kids.Select(k => AssetService.Ref(k, kidPaths.TryGetValue(k.LocationId, out var p) ? p.Path : "Unknown")).ToList();
        }
        else if (t.Status == "completed")
        {
            var followed = FollowedPrefix + Reference(t.Id);
            var kidIds = await db.Set<AssetTransfer>().Where(x => x.ReasonText == followed && x.Status == "completed").Select(x => x.AssetId).ToListAsync(ct);
            var kids = await db.Set<Asset>().Where(a => kidIds.Contains(a.Id)).OrderBy(a => a.TagNormalized).ToListAsync(ct);
            var kidPaths = await structure.PathsAsync(kids.Select(k => k.LocationId), ct);
            children = kids.Select(k => AssetService.Ref(k, kidPaths.TryGetValue(k.LocationId, out var p) ? p.Path : "Unknown")).ToList();
        }

        var history = await db.Set<AuditEvent>().Where(e => e.EntityType == EntityType && e.EntityId == id).OrderBy(e => e.Seq)
            .Select(e => new TransferHistoryRow(e.OccurredAt, e.Action, e.ActorName, e.Reason)).ToListAsync(ct);
        var names = await db.Set<AppUser>().Where(u => u.Id == t.RequestedBy || u.Id == t.ApproverId).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var approveRights = await HasSiteRightsAsync(from, to, Actions.Approve, ct);
        string? why = null;
        if (t.Status != "requested") why = $"This transfer is {t.Status}.";
        else if (t.RequestedBy == access.ActorId) why = "You requested this transfer; a different person approves it.";
        else if (!approveRights) why = from.SiteId == to.SiteId ? "You do not have permission to approve transfers at this site." : "Approving needs your permission on both sites.";
        var canApprove = why is null;
        return new TransferDetail(t.Id, Reference(t.Id), AssetService.Ref(asset, assetPath), t.FromLocationId, from.Path, t.ToLocationId, to.Path, from.SiteId != to.SiteId,
            t.ReasonText, t.ChildrenFollow, children, t.RequestedBy, names.GetValueOrDefault(t.RequestedBy, "Unknown"), t.RequestedAt, t.Status, t.Decision,
            t.ApproverId is { } ap2 ? names.GetValueOrDefault(ap2, "Unknown") : null, t.DecidedAt, t.EffectiveAt, t.RowVersion,
            canApprove, t.Status == "approved" && approveRights,
            t.Status is "requested" or "approved" && (t.RequestedBy == access.ActorId || approveRights),
            why, history);
    }

    /// <summary>The transfer and both locations, or not found when absent, in another organization, or outside the viewer's transfer scope on both ends.</summary>
    private async Task<(AssetTransfer T, LocationFacts From, LocationFacts To)> LoadAsync(Guid id, CancellationToken ct)
    {
        var t = await db.Set<AssetTransfer>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Transfer");
        var from = await structure.LocationAsync(t.FromLocationId, ct) ?? throw new NotFoundException("Transfer");
        var to = await structure.LocationAsync(t.ToLocationId, ct) ?? throw new NotFoundException("Transfer");
        if (!await access.HasForSiteAsync(Areas.Transfers, Actions.View, from.SiteId, ct) && !await access.HasForSiteAsync(Areas.Transfers, Actions.View, to.SiteId, ct))
        {
            throw new NotFoundException("Transfer");
        }

        return (t, from, to);
    }

    private async Task EnsureApproverAsync(AssetTransfer t, LocationFacts from, LocationFacts to, CancellationToken ct)
    {
        await EnsureSiteRightsAsync(from, to, Actions.Approve, "approve", ct);
        if (t.RequestedBy == access.ActorId) throw new ForbiddenException("You requested this transfer; a different person must approve or reject it.");
        // PLT-17 separation of duties: a delegate cannot approve, on the requester's behalf, the requester's own transfer
        if (access.OnBehalfOfId is { } principal && principal == t.RequestedBy)
        {
            throw new ForbiddenException("This transfer was requested by the person you act for; a different approver must decide it.");
        }
    }

    private async Task<bool> HasSiteRightsAsync(LocationFacts from, LocationFacts to, string action, CancellationToken ct) =>
        await access.HasForSiteAsync(Areas.Transfers, action, from.SiteId, ct) && await access.HasForSiteAsync(Areas.Transfers, action, to.SiteId, ct);

    private async Task EnsureSiteRightsAsync(LocationFacts from, LocationFacts to, string action, string verb, CancellationToken ct)
    {
        if (!await HasSiteRightsAsync(from, to, action, ct))
        {
            throw new ForbiddenException(from.SiteId == to.SiteId
                ? $"You do not have permission to {verb} transfers at {from.SiteName}."
                : $"To {verb} a transfer from {from.SiteName} to {to.SiteName} you need permission on both sites.");
        }
    }

    /// <summary>Transfers whose from or to site is in the viewer's transfers.view scope.</summary>
    private async Task<IQueryable<AssetTransfer>> VisibleAsync(CancellationToken ct)
    {
        var sites = await access.SitesAsync(Areas.Transfers, Actions.View, ct);
        if (sites is null) return db.Set<AssetTransfer>();
        var nodes = structure.LocationsUnderSites(sites);
        return db.Set<AssetTransfer>().Where(t => nodes.Contains(t.FromLocationId) || nodes.Contains(t.ToLocationId));
    }

    /// <summary>Requested transfers the viewer may decide: not their own, with approve rights on both sites.</summary>
    private async Task<List<Guid>> AwaitingMeAsync(IQueryable<AssetTransfer> visible, CancellationToken ct)
    {
        if (!await access.HasAsync(Areas.Transfers, Actions.Approve, ct)) return [];
        var me = access.ActorId;
        var open = await visible.Where(t => t.Status == "requested" && t.RequestedBy != me).Select(t => new { t.Id, t.FromLocationId, t.ToLocationId }).ToListAsync(ct);
        if (open.Count == 0) return [];
        var paths = await structure.PathsAsync(open.SelectMany(o => new[] { o.FromLocationId, o.ToLocationId }), ct);
        var result = new List<Guid>();
        foreach (var o in open)
        {
            if (paths.TryGetValue(o.FromLocationId, out var f) && paths.TryGetValue(o.ToLocationId, out var to2)
                && await access.HasForSiteAsync(Areas.Transfers, Actions.Approve, f.SiteId, ct) && await access.HasForSiteAsync(Areas.Transfers, Actions.Approve, to2.SiteId, ct))
            {
                result.Add(o.Id);
            }
        }

        return result;
    }

    /// <summary>Active users other than the requester who hold transfers.approve on both sites (notification recipients).</summary>
    private async Task<IReadOnlyList<Guid>> ApproversAsync(Guid fromSite, Guid toSite, Guid requester, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var candidates = await (from ra in db.Set<RoleAssignment>()
                                join rp in db.Set<RolePermission>() on ra.RoleId equals rp.RoleId
                                join p in db.Set<Permission>() on rp.PermissionId equals p.Id
                                join u in db.Set<AppUser>() on ra.UserId equals u.Id
                                where p.Area == Areas.Transfers && p.Action == Actions.Approve && u.Status == "active" && u.Id != requester
                                      && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                      && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                                select u.Id).Distinct().ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var userId in candidates)
        {
            var a = await evaluator.ForUserAsync(userId, null, ct);
            if (a.HasForSite(Areas.Transfers, Actions.Approve, fromSite) && a.HasForSite(Areas.Transfers, Actions.Approve, toSite)) result.Add(userId);
        }

        return result;
    }
}
