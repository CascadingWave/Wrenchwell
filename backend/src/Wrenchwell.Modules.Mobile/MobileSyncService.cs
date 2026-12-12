using System.Text;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Mobile;

/// <summary>
/// Run 8 R2 (MR8-12, MR8-13; OfflineSync spec v1 sections 5, 6; D8, D28, D34, R8-15, R8-16): the download scope, the
/// change feed, fetch, the parts catalogue, the run report and reconcile. The SERVER computes scope from the caller's
/// assignments and site permissions; client parameters only narrow it (D28). Out-of-scope ids answer exactly like
/// unknown ones (R8-16: no existence oracle).
/// </summary>
public sealed partial class MobileSyncService(AppDbContext db, ActorContext actor, IAccessEvaluator access, RuleLookup rules,
    IAuditWriter audit, IClock clock, Wrenchwell.Modules.Assets.Contracts.IRestrictedDocumentTypes restricted) // Run 15 G4 (CR1-2)
{
    private const int MaxReconcileIds = 500; // R8-15
    private const int PageSize = 500;
    private const int HorizonMax = 30; // the mobile.sync horizon_days rule maximum (K8-100 Download more never asks beyond it)
    private static readonly TimeSpan CursorOverlap = TimeSpan.FromMinutes(2); // MR8-13-AC4

    private static readonly string[] OpenStatuses =
        [WorkOrderStatuses.Approved, WorkOrderStatuses.Planned, WorkOrderStatuses.Scheduled, WorkOrderStatuses.InProgress, WorkOrderStatuses.OnHold];

    private Guid Me => actor.ActorId;

    // ============================================================================ MR8-12 reconcile and runs

    /// <summary>A9: applied / quarantined / unknown for the CALLER's own ops only; a foreign op is unknown (AC2).</summary>
    public async Task<IReadOnlyList<ReconcileItem>> ReconcileAsync(ReconcileRequest req, CancellationToken ct = default)
    {
        if (req.OpIds is not { Count: > 0 } ids) throw new ValidationException("opIds", "Send the op ids to reconcile.");
        if (ids.Count > MaxReconcileIds) throw new ValidationException("opIds", $"Reconcile at most {MaxReconcileIds} ids per call (R8-15).");
        var keys = ids.Select(i => i.ToString()).ToList();
        // applied = this principal's completed idempotency key (a failed attempt keeps nothing, so existence = applied)
        var applied = (await db.Set<IdempotencyKey>().AsNoTracking()
            .Where(k => k.PrincipalId == Me && keys.Contains(k.IdempotencyKeyValue) && k.CompletedAt != null)
            .Select(k => k.IdempotencyKeyValue).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var quarantined = (await db.Set<SyncQuarantineItem>().AsNoTracking()
            .Where(q => q.UserId == Me && keys.Contains(q.ClientOperationId))
            .Select(q => q.ClientOperationId).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. ids.Select(id => id.ToString()).Select(id => new ReconcileItem(id,
            applied.Contains(id) ? "applied" : quarantined.Contains(id) ? "quarantined" : "unknown"))];
    }

    /// <summary>A10 (MR8-12-AC3): one APPEND-ONLY run row, the device registry row updated, counts-only audit (D34).</summary>
    public async Task ReportRunAsync(Guid deviceId, ReportSyncRunRequest req, CancellationToken ct = default)
    {
        int Count(int? v, string field) => v is >= 0 and <= 1_000_000 ? v.Value
            : throw new ValidationException(field, "Counts are whole numbers from 0.");
        var applied = Count(req.Applied, "applied");
        var conflicts = Count(req.Conflicts, "conflicts");
        var rejected = Count(req.Rejected, "rejected");
        var quarantined = Count(req.Quarantined, "quarantined");
        var withdrawn = Count(req.Withdrawn, "withdrawn");
        var unsynced = Count(req.UnsyncedAfter, "unsyncedAfter");
        var result = req.Result is "completed" or "partial" or "failed" ? req.Result
            : throw new ValidationException("result", "The result is completed, partial or failed.");
        var now = clock.UtcNow;
        var started = req.StartedAt is { } s && s <= now ? s : now;
        var run = new MobileSyncRun
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), DeviceId = deviceId, UserId = Me,
            StartedAt = started, FinishedAt = now, AppliedCount = applied, ConflictCount = conflicts, RejectedCount = rejected,
            QuarantinedCount = quarantined, WithdrawnCount = withdrawn, UnsyncedAfter = unsynced,
            AppVersion = Bound(req.AppVersion, 40), Result = result,
        };
        db.Add(run);
        var device = await db.Set<MobileDevice>().SingleOrDefaultAsync(d => d.Id == deviceId, ct) ?? throw new NotFoundException("Device");
        device.LastSyncAt = now;
        device.LastSeenAt = now;
        device.LastUnsyncedCount = unsynced;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.SyncCompleted, "mobile_sync_run", run.Id, null, new
        {
            applied, conflicts, rejected, quarantined, withdrawn, unsynced_after = unsynced,
            device_id = deviceId, app_version = run.AppVersion, result,
        }), ct);
    }

    // ============================================================================ MR8-13 download scope

    /// <summary>
    /// AC1: the caller's in-scope orders, marked documents and job SDS refs. siteId only narrows (D28); horizonDays narrows below the org
    /// rule or WIDENS it up to 30 (Run 8 W5a, MOB-06-AC3 Download more, K8-101 (4)); the effective horizon is reported.
    /// </summary>
    public async Task<SyncManifestView> ManifestAsync(Guid? siteId, int? horizonDays, CancellationToken ct = default)
    {
        var (orders, horizon) = await ScopedOrdersAsync(siteId, horizonDays, ct);
        var woIds = orders.Select(o => o.Id).ToList();

        // documents: every LIVE offline mark (MR8-14; retire drops it from the next manifest, AC2) at a site the caller may view work at
        // (Run 8 W5a, MR8-14-AC1, K8-101 (1): the D28 site test, one batched read)
        var allMarks = await (from m in db.Set<OfflineDocumentMark>().AsNoTracking()
                              where m.RetiredAt == null && m.DocumentId != null
                              join d in db.Set<Document>().AsNoTracking() on m.DocumentId!.Value equals d.Id
                              select new { d.Id, d.Title, d.AssetId, Revision = d.CurrentRevisionNo ?? 0 }).ToListAsync(ct); // K8-82: 0 = no revision yet
        // Run 15 G4 (CR1-2; REC-46): a restricted register document type is never offered to a caller without the protected role
        var visible = await OfflineMarkScope.VisibleDocumentsAsync(db, await access.ForUserAsync(Me, null, ct), [.. allMarks.Select(m => (m.Id, m.AssetId))],
            await restricted.HiddenTypeValueIdsAsync(ct), ct);
        var marks = allMarks.Where(m => visible.Contains(m.Id)).Select(m => new MarkedDocumentRow(m.Id, m.Title, m.Revision)).ToList();

        // SDS refs: the sds attachments of parts on the downloaded jobs (MR8-14-AC4), plus marked part attachments
        var partIds = await db.Set<WorkOrderPartLine>().AsNoTracking()
            .Where(l => woIds.Contains(l.WorkOrderId) && l.PartId != null)
            .Select(l => l.PartId!.Value).Distinct().ToListAsync(ct);
        var sds = await db.Set<PartAttachment>().AsNoTracking()
            .Where(a => a.Kind == "sds" && a.RemovedAt == null && a.SupersededAt == null && partIds.Contains(a.PartId))
            .Select(a => new SdsRefRow(a.Id, a.PartId)).ToListAsync(ct);
        var markedAttachments = await (from m in db.Set<OfflineDocumentMark>().AsNoTracking()
                                       where m.RetiredAt == null && m.PartAttachmentId != null
                                       join a in db.Set<PartAttachment>().AsNoTracking() on m.PartAttachmentId!.Value equals a.Id
                                       select new SdsRefRow(a.Id, a.PartId)).ToListAsync(ct);

        // K8-82 a2/a3: the ids the asset and count collections serve (their FULL scope, as /sync/changes serves them), so the device
        // fetches what entered scope without its own row changing and removes what left it
        var collectionOrders = siteId is null && horizonDays is null ? orders : (await ScopedOrdersAsync(null, null, ct)).Orders;
        var assets = (await AssetsInScopeAsync([.. collectionOrders.Select(o => o.Id)], null, ct)).Select(a => Guid.Parse(a.Id)).ToList();
        var counts = (await CountSheetsAsync(null, ct)).Select(c => Guid.Parse(c.Id)).ToList();

        return new SyncManifestView(clock.UtcNow, horizon, Rows(orders),
            marks, [.. sds.UnionBy(markedAttachments, r => r.PartAttachmentId)], assets, counts);
    }

    /// <summary>
    /// AC4 as fixed in review round 3 (verify_48f3a92 #8): TRUE keyset pages (UpdatedAt, Id) that always advance -
    /// 600 rows updated in one second still arrive across distinct pages - with the 2-minute overlap served exactly
    /// ONCE after the drain finishes (the cursor carries a phase flag): a row committed just behind the last page
    /// reappears once with the same rowVersion (idempotent apply), and an idle device never re-downloads forever.
    /// An empty page keeps the incoming cursor. The page size is rule data (mobile.sync page_size, 2..500).
    /// </summary>
    /// <param name="horizonDays">Run 8 W5a (MOB-06-AC3, K8-101 (4)): the work_order scope's horizon as the manifest takes it (up to 30).</param>
    public async Task<SyncChangesView> ChangesAsync(Guid deviceId, string? collection, string? cursor, IMobileFeedExtras extras, CancellationToken ct = default, int? horizonDays = null)
    {
        var name = ValidCollection(collection);
        var size = Math.Clamp(await Rule("page_size", PageSize, ct), 2, PageSize);
        var parsed = ParseCursor(cursor);
        // R5a (K8-67 (2)): every collection pages by the SAME keyset over (updatedAt, key); the candidates are the caller's scope
        var candidates = await CandidatesAsync(name, deviceId, extras, ct, horizonDays: horizonDays);
        IEnumerable<FeedItem> window = candidates;
        if (parsed is { } c)
        {
            window = c.Overlap
                // the one overlap pass: everything inside the window BEHIND the cursor, plus everything after it
                ? candidates.Where(o => o.UpdatedAt > c.Since - CursorOverlap)
                : candidates.Where(o => o.UpdatedAt > c.Since || (o.UpdatedAt == c.Since && o.Key.CompareTo(c.AfterId) > 0));
        }

        List<FeedItem> rows = [.. window.OrderBy(o => o.UpdatedAt).ThenBy(o => o.Key).Take(size)];

        string next;
        if (rows.Count == 0)
        {
            // nothing new: the cursor stays usable exactly where it was. R5a fix: an EMPTY page that ends a drain (the last page
            // was exactly full) arms the single overlap pass just like a short page does; an overlap ask is consumed; an idle
            // cursor stays idle - so every collection re-delivers the window exactly once, never forever
            next = parsed is { } keep
                ? MakeCursor(keep.Since, keep.AfterId, keep.Phase == PhaseDraining ? PhaseOverlap : PhaseIdle)
                : MakeCursor(clock.UtcNow, Guid.Empty, PhaseIdle);
        }
        else
        {
            // the keyset POSITION never moves backwards: an overlap page keeps the incoming position when the
            // re-delivered rows sort behind it
            var lastTs = rows[^1].UpdatedAt;
            var lastId = rows[^1].Key;
            if (parsed is { } pos && (lastTs < pos.Since || (lastTs == pos.Since && lastId.CompareTo(pos.AfterId) <= 0)))
            {
                (lastTs, lastId) = (pos.Since, pos.AfterId);
            }

            // a FULL page advances strictly (more waits right behind it); the SHORT page that ends the drain arms
            // the single overlap pass for the next pull - and an overlap page CONSUMES the flag, so an idle device
            // re-downloads the window exactly once, never forever
            next = MakeCursor(lastTs, lastId, parsed is { Overlap: true } ? PhaseIdle : rows.Count < size ? PhaseOverlap : PhaseDraining);
        }

        await UpsertStateAsync(deviceId, name, next, rows.Count, ct);
        return new SyncChangesView(await MaterializeAsync(name, rows, extras, ct), next);
    }

    /// <summary>
    /// AC2 / R8-16: a single out-of-scope or unknown id answers the SAME not-found; a bulk ask omits it. R5a (K8-67 (1)): the
    /// answer holds ONLY records of the collection asked for (an order id asked as an asset is unknown there).
    /// </summary>
    public async Task<SyncFetchView> FetchAsync(Guid deviceId, SyncFetchRequest req, IMobileFeedExtras extras, CancellationToken ct = default)
    {
        var name = ValidCollection(req.Collection);
        if (req.Ids is not { Count: > 0 and <= 200 } ids) throw new ValidationException("ids", "Send 1 to 200 ids.");
        var wanted = ids.ToHashSet();
        // lookup records are keyed by NAME, never by a Guid, so no Guid id is ever one of them. K8-82 a10: the candidates are
        // filtered to the asked ids BEFORE their stamps and payloads are read
        List<FeedItem> found = name == "lookup" ? [] : (await CandidatesAsync(name, deviceId, extras, ct, wanted)).Where(i => wanted.Contains(i.Key)).ToList();
        if (ids.Count == 1 && found.Count == 0) throw new NotFoundException("Record");
        return new SyncFetchView(await MaterializeAsync(name, found, extras, ct));
    }

    /// <summary>AC3: parts of ONE storeroom of the caller's own sites; unit cost only with work_orders.view_costs.</summary>
    public async Task<CatalogueView> CatalogueAsync(Guid storeroomId, string? cursor, CancellationToken ct = default)
    {
        var room = await db.Set<StockLocation>().AsNoTracking()
            .SingleOrDefaultAsync(l => l.Id == storeroomId && l.Kind == "storeroom", ct) ?? throw new NotFoundException("Storeroom");
        var my = await access.ForUserAsync(Me, null, ct);
        if (!my.HasForSite(Areas.Inventory, Actions.View, room.SiteId)) throw new NotFoundException("Storeroom"); // same as unknown (R8-16)
        var costs = my.HasForSite(Areas.WorkOrders, Actions.ViewCosts, room.SiteId);

        var afterId = cursor is { Length: > 0 } c && Guid.TryParse(c, out var parsedAfter) ? parsedAfter : Guid.Empty;
        var stocked = await (from b in db.Set<StockBalance>().AsNoTracking()
                             join bin in db.Set<StockLocation>().AsNoTracking() on b.BinId equals bin.Id
                             where bin.ParentId == storeroomId
                             group b by b.PartId into g
                             select new { PartId = g.Key, OnHand = g.Sum(x => x.OnHand) }).ToListAsync(ct);
        var ids = stocked.Select(s => s.PartId).Where(id => id.CompareTo(afterId) > 0).OrderBy(id => id).Take(PageSize).ToList();
        var parts = await db.Set<Part>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        var sds = (await db.Set<PartAttachment>().AsNoTracking()
            .Where(a => a.Kind == "sds" && a.RemovedAt == null && a.SupersededAt == null && ids.Contains(a.PartId))
            .Select(a => new { a.PartId, a.Id }).ToListAsync(ct)).ToLookup(a => a.PartId, a => a.Id);
        Dictionary<Guid, decimal?> cost = costs
            ? await db.Set<PartCost>().AsNoTracking().Where(pc => ids.Contains(pc.PartId))
                .ToDictionaryAsync(pc => pc.PartId, pc => pc.AverageUnitCostUsd ?? pc.LastReceiptUnitCostUsd, ct)
            : [];
        var onHand = stocked.ToDictionary(s => s.PartId, s => s.OnHand);
        var items = parts.OrderBy(p => p.Id).Select(p => new CataloguePartRow(p.Id, p.PartNumber, p.Description,
                p.Hazardous, onHand.GetValueOrDefault(p.Id), [.. sds[p.Id]])
            { UnitCostUsd = costs ? cost.GetValueOrDefault(p.Id) : null }).ToList();
        return new CatalogueView(storeroomId, items, items.Count == PageSize ? items[^1].PartId.ToString() : null);
    }

    // ============================================================================ helpers

    /// <summary>
    /// The caller's download scope (D28; spec 5): orders ASSIGNED to the person or a crew the person is on today, in
    /// an open status, at a site the caller may view, due inside the horizon (undated open work is in scope). A siteId only NARROWS
    /// this; an out-of-scope site yields nothing, never an error that discloses. horizonDays replaces the org rule's horizon, clamped
    /// to 1..30 (Run 8 W5a, K8-101 (4): Download more widens up to the rule maximum, never beyond).
    /// </summary>
    private async Task<(List<WorkOrder> Orders, int Horizon)> ScopedOrdersAsync(Guid? siteId, int? horizonDays, CancellationToken ct)
    {
        var orgHorizon = Math.Clamp(await Rule("horizon_days", 7, ct), 1, HorizonMax);
        var horizon = horizonDays is { } asked ? Math.Clamp(asked, 1, HorizonMax) : orgHorizon;
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var teams = await db.Set<TeamMember>().AsNoTracking()
            .Where(m => m.UserId == Me && (m.LeftOn == null || m.LeftOn > today)).Select(m => m.TeamId).Distinct().ToListAsync(ct);
        var mine = await (from w in db.Set<WorkOrder>().AsNoTracking()
                          where OpenStatuses.Contains(w.Status)
                                && db.Set<WorkOrderAssignment>().Any(a => a.WorkOrderId == w.Id && a.State == WorkOrderAssignmentStates.Active
                                                                           && (a.AssigneeUserId == Me || (a.AssigneeTeamId != null && teams.Contains(a.AssigneeTeamId.Value))))
                          select w).ToListAsync(ct);
        var my = await access.ForUserAsync(Me, null, ct);
        var inScope = mine.Where(w => my.HasForSite(Areas.WorkOrders, Actions.View, w.SiteId)
                                      && (siteId is not { } s || w.SiteId == s && my.HasForSite(Areas.WorkOrders, Actions.View, s))
                                      && (w.DueDate is not { } due || due <= today.AddDays(horizon))).ToList();
        return (inScope, horizon);
    }

    private static List<SyncRecordRow> Rows(IEnumerable<WorkOrder> orders) =>
        [.. orders.Select(w => new SyncRecordRow(w.Id, w.RowVersion, w.UpdatedAt, w.Number, w.Title, w.Status, w.SiteId, w.DueDate) { ScheduledStart = w.ScheduledStart })];

    private static readonly string[] Collections = ["work_order", "asset", "checklist", "document", "part", "location", "lookup", "permit", "count"];

    private static string ValidCollection(string? collection)
    {
        var name = collection?.Trim().ToLowerInvariant();
        if (name is null || !Collections.Contains(name, StringComparer.Ordinal))
        {
            throw new ValidationException("collection", "Choose one of: " + string.Join(", ", Collections) + ".");
        }

        return name;
    }

    // the cursor phase: "s" draining (more may wait), "o" the one overlap pass is armed, "d" idle (the overlap was served)
    private const string PhaseDraining = "s", PhaseOverlap = "o", PhaseIdle = "d";

    private sealed record CursorPosition(DateTimeOffset Since, Guid AfterId, string Phase)
    {
        public bool Overlap => Phase == PhaseOverlap;
    }

    /// <summary>v2 (fix 3 #8; R5a adds the idle phase "d"): position + the one-shot overlap phase ("o" = serve the 2-minute window once).</summary>
    private static string MakeCursor(DateTimeOffset at, Guid id, string phase) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"v2|{at.UtcTicks}|{id}|{phase}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static CursorPosition? ParseCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return null;
        try
        {
            var b64 = cursor.Replace('-', '+').Replace('_', '/');
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(b64 + new string('=', (4 - b64.Length % 4) % 4))).Split('|');
            if (parts.Length == 4 && parts[0] == "v2" && long.TryParse(parts[1], out var ticks) && Guid.TryParse(parts[2], out var id)
                && parts[3] is PhaseOverlap or PhaseDraining or PhaseIdle)
            {
                return new CursorPosition(new DateTimeOffset(ticks, TimeSpan.Zero), id, parts[3]);
            }
        }
        catch (FormatException)
        {
            // falls through to the refusal below
        }

        // a v1 or foreign cursor is refused; the client drops its stored cursor on a 422 and restarts idempotently
        throw new ValidationException("cursor", "This cursor is not one this server issued. Start again without one.");
    }

    /// <summary>D8: one row per device and collection holding the opaque cursor (app.mobile_sync_state).</summary>
    private async Task UpsertStateAsync(Guid deviceId, string collection, string cursor, int rowCount, CancellationToken ct)
    {
        var state = await db.Set<MobileSyncState>().SingleOrDefaultAsync(s => s.DeviceId == deviceId && s.Collection == collection, ct);
        if (state is null)
        {
            state = new MobileSyncState
            {
                OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(),
                DeviceId = deviceId, Collection = collection,
            };
            db.Add(state);
        }

        state.Cursor = cursor;
        state.LastSuccessAt = clock.UtcNow;
        state.LastRowCount = rowCount;
        await db.SaveChangesAsync(ct);
    }

    private async Task<int> Rule(string key, int fallback, CancellationToken ct) =>
        // K8-82 b5: clamped in decimal before the cast (a value outside the int range never throws)
        (await rules.TryGetAsync(RuleSets.MobileSync, key, null, ct))?.Number is { } n ? (int)Math.Clamp(n, int.MinValue, int.MaxValue) : fallback;

    private static string? Bound(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var t && t.Length <= max ? t : t[..max];
}
