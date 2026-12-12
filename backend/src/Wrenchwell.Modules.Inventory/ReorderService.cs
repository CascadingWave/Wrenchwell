using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

public sealed record ReorderDraftRequest(IReadOnlyList<ReorderDraftRow>? Rows);

public sealed record ReorderDraftRow(Guid PartId, Guid StoreroomId);

public sealed record ReorderDraftResult(Guid RequisitionId, string Number, bool Created, Guid SiteId, Guid? VendorId, int Lines);

public sealed record ReorderSweepResult(bool LockTaken, int Suggestions, int Drafts, int Notices);

/// <summary>
/// Reorder (INV-20; Functional Spec Inventory v1 section 13, Purchasing v1 section 8; Addendum D15, A7; Gate 3 F-06): suggestions are
/// COMPUTED, never stored. Per part and storeroom: reorder point = max(min, ceiling(demand rate x lead time + safety stock)), demand rate =
/// net issues over the window (rule inventory.reorder demand_window_days) per day; position = available + on order + in transit + open
/// requisition lines (so an open draft never causes a second one); suggested = max - position, raised to the preferred vendor's minimum
/// order and order multiple. The hourly sweep (Hosting InventoryReorderJobs) holds a per-organization advisory lock, creates or grows ONE
/// open auto draft requisition per (site, preferred vendor) through IRequisitionDrafts and sends an in-app/email low-stock notice to users;
/// it never submits, approves or orders and makes no outside call.
/// </summary>
public sealed class ReorderService(AppDbContext db, InventoryAccess access, IAuditWriter audit, RuleLookup rules, IClock clock,
    IOnOrderSource onOrder, IOpenRequisitionLines openLines, IPreferredVendor preferred, IRequisitionDrafts drafts,
    INotifier notifier, IAccessEvaluator evaluator) : IReorderSuggestions
{
    public const string RuleSet = "inventory.reorder";
    public const string LowStockNotice = "inventory.low_stock";

    public async Task<IReadOnlyList<ReorderSuggestion>> SuggestAsync(Guid? siteId, Guid? storeroomId, Guid? vendorId, bool triggeredOnly, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
        if (storeroomId is { } named)
        {
            var roomSite = await db.Set<StockLocation>().Where(l => l.Id == named && l.Kind == LocationStates.Storeroom).Select(l => (Guid?)l.SiteId).SingleOrDefaultAsync(ct);
            if (roomSite is null || (sites is not null && !sites.Contains(roomSite.Value))) throw new NotFoundException("Storeroom"); // same 404 for another org or site
        }

        var q = from s in db.Set<PartStoreroomSetting>()
                join p in db.Set<Part>() on s.PartId equals p.Id
                join r in db.Set<StockLocation>() on s.StoreroomId equals r.Id
                where p.Status == PartStates.Active && r.Status == LocationStates.Active
                select new { s, p.PartNumber, p.Description, RoomCode = r.Code, r.SiteId };
        if (sites is not null) q = q.Where(x => sites.Contains(x.SiteId));
        if (siteId is { } site) q = q.Where(x => x.SiteId == site);
        if (storeroomId is { } room) q = q.Where(x => x.s.StoreroomId == room);
        var rows = await q.OrderBy(x => x.PartNumber).Take(2000).ToListAsync(ct);
        if (rows.Count == 0) return [];

        var partIds = rows.Select(x => x.s.PartId).Distinct().ToList();
        var roomIds = rows.Select(x => x.s.StoreroomId).Distinct().ToList();
        var ordered = await onOrder.OnOrderAsync(partIds, ct);
        var open = await openLines.OpenAsync(partIds, ct);
        var vendors = await preferred.ForPartsAsync(partIds, ct);
        // Run 6 CO-R6-2 C9 / RF-D2: one grouped query each for in transit, on hand (ACTIVE bins only, C8: the AvailableAsync rule) and
        // reservations, keyed by (part, storeroom), instead of one query per storeroom and two per row
        var transit = await InTransit.ByPartAndRoomAsync(db, partIds, roomIds, ct);
        var onHandBy = (await (from b in db.Set<StockBalance>().Where(b => partIds.Contains(b.PartId))
                               join l in db.Set<StockLocation>() on b.BinId equals l.Id
                               where l.ParentId != null && roomIds.Contains(l.ParentId.Value) && l.Status == LocationStates.Active
                               group b by new { b.PartId, Room = l.ParentId!.Value } into g
                               select new { g.Key.PartId, g.Key.Room, OnHand = g.Sum(x => x.OnHand) }).ToListAsync(ct))
            .ToDictionary(x => (x.PartId, x.Room), x => x.OnHand);
        var reservedBy = (await db.Set<StockReservation>()
                .Where(r => partIds.Contains(r.PartId) && roomIds.Contains(r.StoreroomId) && (r.State == ReservationStates.Active || r.State == ReservationStates.FlaggedAged))
                .GroupBy(r => new { r.PartId, r.StoreroomId })
                .Select(g => new { g.Key.PartId, g.Key.StoreroomId, Held = g.Sum(r => r.Quantity - r.FulfilledQuantity) }).ToListAsync(ct))
            .ToDictionary(x => (x.PartId, x.StoreroomId), x => x.Held);
        var window = await NumberAsync("demand_window_days", ct);
        var defaultLead = await NumberAsync("default_lead_time_days", ct);
        var defaultSafety = await NumberAsync("safety_stock", ct);
        var since = clock.UtcNow.AddTicks(-(long)(window * TimeSpan.TicksPerDay));
        var demand = await (from t in db.Set<StockTransaction>().Where(t => partIds.Contains(t.PartId) && t.RecordedAt >= since && (t.Kind == LedgerKinds.Issue || t.Kind == LedgerKinds.Return))
                            join b in db.Set<StockLocation>() on t.BinId equals b.Id
                            group t by new { t.PartId, Room = b.ParentId!.Value } into g
                            select new { g.Key.PartId, g.Key.Room, Net = -g.Sum(x => x.QuantityBase) }).ToListAsync(ct);

        var result = new List<ReorderSuggestion>();
        foreach (var x in rows)
        {
            var s = x.s;
            var key = (s.PartId, s.StoreroomId);
            var onHand = onHandBy.GetValueOrDefault(key);
            var reserved = reservedBy.GetValueOrDefault(key);
            var available = onHand - reserved;
            var onOrd = ordered.GetValueOrDefault(key);
            var inTr = transit.GetValueOrDefault(key);
            var req = open.GetValueOrDefault(key);
            vendors.TryGetValue(s.PartId, out var v);
            if (vendorId is { } vf && v?.VendorId != vf) continue;
            var reasons = new List<string>();
            if (!s.ReorderEnabled) reasons.Add("Reorder off");
            if (s.MaxQuantity is null) reasons.Add("No max set");
            if (s.MaxQuantity is { } mx0 && s.MinQuantity is { } mn0 && mx0 < mn0) reasons.Add("Max below min");
            var rate = Math.Max(0m, demand.Where(d => d.PartId == s.PartId && d.Room == s.StoreroomId).Sum(d => d.Net)) / Math.Max(1m, window);
            var lead = (decimal)(s.LeadTimeDays ?? v?.LeadTimeDays ?? (int)defaultLead);
            var safety = s.SafetyStock ?? defaultSafety;
            decimal? point = s.MaxQuantity is null ? null : Math.Max(s.MinQuantity ?? 0m, Math.Ceiling(rate * lead + safety));
            var position = available + onOrd + inTr + req;
            var triggered = reasons.Count == 0 && point is { } pt && position <= pt;
            decimal? suggestedBase = null, suggestedPurchase = null;
            if (triggered && s.MaxQuantity is { } max && max - position > 0)
            {
                var factor = v?.Factor is > 0 ? v.Factor : 1m;
                var purchase = Math.Ceiling((max - position) / factor);
                if (v?.MinOrderQty is { } moq && purchase < moq) purchase = moq;
                if (v?.OrderMultiple is { } om && om > 0) purchase = Math.Ceiling(purchase / om) * om;
                suggestedPurchase = purchase;
                suggestedBase = StockMath.RoundHalfAway(purchase * factor, StockMath.QuantityScale);
            }
            else if (triggered) triggered = false;

            if (triggeredOnly && !triggered) continue;
            result.Add(new ReorderSuggestion(s.PartId, x.PartNumber, x.Description, s.StoreroomId, x.RoomCode, x.SiteId, onHand, reserved, available, onOrd, inTr, req,
                s.MinQuantity, s.MaxQuantity, point, suggestedBase, suggestedPurchase, v?.VendorId, v?.VendorName, triggered, reasons));
        }

        return result;
    }

    /// <summary>"Create requisition draft" for the selected rows (purchasing.create at each row's site): grouped by (site, preferred vendor).</summary>
    public async Task<IReadOnlyList<ReorderDraftResult>> CreateDraftsAsync(ReorderDraftRequest req, CancellationToken ct)
    {
        var rows = req.Rows ?? [];
        if (rows.Count == 0) throw new CodedException(422, "no_selection", "Choose at least one row.");
        var all = await SuggestAsync(null, null, null, false, ct);
        var picked = all.Where(s => rows.Any(r => r.PartId == s.PartId && r.StoreroomId == s.StoreroomId)).ToList();
        if (picked.Count != rows.Count) throw new NotFoundException("Reorder row");
        foreach (var site in picked.Select(p => p.SiteId).Distinct())
        {
            if (!await access.HasForSiteAsync(Areas.Purchasing, Actions.Create, site, ct))
                throw new ForbiddenException("Creating a requisition needs the purchasing create permission at this site.");
        }

        var ready = picked.Where(p => p.SuggestedBase is > 0).ToList();
        if (ready.Count == 0) throw new CodedException(422, "no_selection", "None of the selected rows needs reordering now.");
        return await DraftAsync(ready, system: false, ct);
    }

    /// <summary>The sweep of one organization (Worker, system actor): lock, suggestions, drafts, notices. Idempotent.</summary>
    public async Task<ReorderSweepResult> SweepAsync(CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var key = "inventory.reorder:" + org;
        var locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({key}, 0)) AS \"Value\"").SingleAsync(ct);
        if (!locked) return new ReorderSweepResult(false, 0, 0, 0);
        var suggestions = (await SuggestAsync(null, null, null, true, ct)).Where(s => s.SuggestedBase is > 0).ToList();
        var made = suggestions.Count == 0 ? [] : await DraftAsync(suggestions, system: true, ct);
        var notices = 0;
        foreach (var s in suggestions)
        {
            var recipients = await HoldersAsync(s.SiteId, ct);
            if (recipients.Count == 0) continue;
            var day = clock.UtcNow.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            await notifier.NotifyAsync(new NotifyRequest(LowStockNotice, recipients,
                new Dictionary<string, string> { ["part"] = s.PartNumber, ["storeroom"] = s.StoreroomCode, ["available"] = s.Available.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) },
                InventoryEntityTypes.Part, s.PartId, $"low_stock:{s.PartId}:{s.StoreroomId}:{day}"), ct);
            notices++;
        }

        return new ReorderSweepResult(true, suggestions.Count, made.Count(m => m.Created), notices);
    }

    private async Task<List<ReorderDraftResult>> DraftAsync(IReadOnlyList<ReorderSuggestion> rows, bool system, CancellationToken ct)
    {
        var result = new List<ReorderDraftResult>();
        foreach (var g in rows.GroupBy(r => (r.SiteId, r.VendorId)))
        {
            var lines = g.Select(r => new ReorderDraftLine(r.PartId, r.StoreroomId, r.SuggestedBase!.Value,
                new { available = r.Available, onOrder = r.OnOrder, inTransit = r.InTransit, requested = r.OpenRequisition, min = r.Min, max = r.Max, reorderPoint = r.ReorderPoint })).ToList();
            var (id, number, created) = await drafts.UpsertReorderDraftAsync(g.Key.SiteId, g.Key.VendorId, lines, system, ct);
            await audit.WriteAsync(new AuditEntry(InventoryEvents.ReorderDrafted, "requisition", id, null,
                new { number, created, siteId = g.Key.SiteId, vendorId = g.Key.VendorId, parts = lines.Select(l => l.PartId).ToList(), actorKind = system ? LedgerActorKinds.System : LedgerActorKinds.Human },
                null, g.Key.SiteId), ct);
            result.Add(new ReorderDraftResult(id, number, created, g.Key.SiteId, g.Key.VendorId, lines.Count));
        }

        return result;
    }

    /// <summary>Users (never vendors) who see stock at the site and may raise requisitions there.</summary>
    private async Task<IReadOnlyList<Guid>> HoldersAsync(Guid site, CancellationToken ct)
    {
        // CSE-R5-46: one evaluation per user per sweep (this scoped service lives for one sweep) and one recipient list per site
        if (_holdersBySite.TryGetValue(site, out var cached)) return cached;
        _activeUsers ??= await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id).Select(u => u.Id).ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var u in _activeUsers)
        {
            if (!_accessByUser.TryGetValue(u, out var a)) _accessByUser[u] = a = await evaluator.ForUserAsync(u, null, ct);
            if (a.HasForSite(Areas.Inventory, Actions.View, site) && a.HasForSite(Areas.Purchasing, Actions.Create, site)) result.Add(u);
        }

        _holdersBySite[site] = result;
        return result;
    }

    private readonly Dictionary<Guid, IReadOnlyList<Guid>> _holdersBySite = [];
    private readonly Dictionary<Guid, EffectiveAccess> _accessByUser = [];
    private List<Guid>? _activeUsers;

    /// <summary>Rule data only (no threshold literals in code): inventory.reorder, orchestrator defaults to confirm.</summary>
    private async Task<decimal> NumberAsync(string key, CancellationToken ct) =>
        (await rules.GetAsync(RuleSet, key, null, ct)).Number ?? throw new InvalidOperationException($"Rule {RuleSet}/{key} has no number.");
}
