using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

public sealed record CountPlanBody(Guid StoreroomId, string? Tier, IReadOnlyList<Guid>? PartIds, bool? Blind, DateOnly? ScheduledDate, string? Note);

public sealed record CountLineBody(decimal? CountedQuantity);

public sealed record CountApproveBody(string? WaiveNote);

public sealed record CountRejectBody(string? Reason, IReadOnlyList<Guid>? RecountLineIds);

public sealed record CountCancelBody(string? Reason);

/// <summary>A line as the counter sees it: NEVER a system quantity (K230).</summary>
public sealed record CountLineView(Guid Id, Guid PartId, string PartNumber, string Description, string UnitCode, Guid BinId, string BinCode, int Round, Guid? RecountsLineId,
    bool Current, decimal? CountedQuantity, string? CountedByName, DateTimeOffset? CountedAt, bool RecountRequested, bool Posted);

/// <summary>The sheet as the counter sees it (GET /inventory/counts/{id}): no snapshot, expected or variance figure anywhere (K230).</summary>
public sealed record CountSheetView(Guid Id, string Number, string State, string Tier, string? PeriodKey, bool Blind, Guid StoreroomId, string StoreroomCode, Guid SiteId,
    DateOnly ScheduledDate, string? Note, string PlannedActorKind, string? PlannedByName, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, string? StartedByName,
    DateTimeOffset? SubmittedAt, string? SubmittedByName, DateTimeOffset? ApprovedAt, string? ApprovedByName, string? WaiveNote, DateTimeOffset? RejectedAt,
    string? RejectedByName, string? RejectedReason, DateTimeOffset? PostedAt, string? PostedByName, DateTimeOffset? CancelledAt, string? CancelledByName,
    string? CancelledReason, bool CallerCounted, IReadOnlyList<CountLineView> Lines, IReadOnlyList<string> AllowedActions, int RowVersion);

/// <summary>A line of the variance review (approver only, K230): the system figures; the value only with work_orders.view_costs.</summary>
public sealed record CountReviewLine(Guid Id, Guid PartId, string PartNumber, string Description, string UnitCode, Guid BinId, string BinCode, int Round, bool Current,
    decimal SnapshotQuantity, decimal? CountedQuantity, string? CountedByName, decimal? ExpectedQuantity, decimal? VarianceQuantity,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? VarianceValueUsd, bool OverThreshold, bool RecountRequested, Guid? AdjustTransactionId);

/// <summary>The review answer for a person who counted no line on a Submitted or later sheet.</summary>
public sealed record CountReviewView(CountSheetView Sheet, IReadOnlyList<CountReviewLine> ReviewLines, decimal VariancePercentRule, decimal VarianceValueUsdRule,
    bool RecountOverThreshold);

public sealed record CountListRow(Guid Id, string Number, string State, string Tier, string? PeriodKey, bool Blind, Guid StoreroomId, string StoreroomCode, Guid SiteId,
    DateOnly ScheduledDate, int LineCount, int CountedLines, string PlannedActorKind, DateTimeOffset CreatedAt);

/// <summary>Count sheet lifecycle (Functional Spec Inventory v1 section 11, CN1-CN8; M064 enforces the same table).</summary>
public static class CountStates
{
    public const string Start = "start";
    public const string Count = "count";
    public const string Submit = "submit";
    public const string Approve = "approve";
    public const string Reject = "reject";
    public const string Recount = "recount";
    public const string Post = "post";
    public const string Cancel = "cancel";

    public static readonly IReadOnlyList<PartTransitionRow> Rows =
    [
        new("CN1", "plan", [], Run5R4Values.CountPlanned, "inventory.count at the site, or the plan job; storeroom active; period key unique", InventoryEvents.CountPlanned),
        new("CN2", Start, [Run5R4Values.CountPlanned], Run5R4Values.CountInProgress, "inventory.count; lines from the snapshot", InventoryEvents.CountStarted),
        new("CN3", Submit, [Run5R4Values.CountInProgress], Run5R4Values.CountSubmitted, "inventory.count; every line counted", InventoryEvents.CountSubmitted),
        new("CN4", Approve, [Run5R4Values.CountSubmitted], Run5R4Values.CountApproved, "inventory.count by a person who counted no line", InventoryEvents.CountApproved),
        new("CN5", Reject, [Run5R4Values.CountSubmitted], Run5R4Values.CountRejected, "inventory.count by a person who counted no line; reason", InventoryEvents.CountRejected),
        new("CN6", Recount, [Run5R4Values.CountRejected], Run5R4Values.CountInProgress, "inventory.count; round-2 lines for the flagged lines", InventoryEvents.CountStarted),
        new("CN7", Post, [Run5R4Values.CountApproved], Run5R4Values.CountPosted, "inventory.count, not a counter; one adjust per non-zero variance", InventoryEvents.CountPosted),
        new("CN8", Cancel, [Run5R4Values.CountPlanned, Run5R4Values.CountInProgress, Run5R4Values.CountSubmitted, Run5R4Values.CountRejected], Run5R4Values.CountCancelled,
            "inventory.count; reason", InventoryEvents.CountCancelled),
    ];
}

/// <summary>
/// Cycle counts (INV-28; Functional Spec Inventory v1 section 11; Addendum D19, A2; r4_design.md K230, K231, K241). A sheet is planned for
/// a storeroom (a tier A | B | C sheet, always blind, or an ad hoc sheet of chosen parts), started (one line per part and bin with its
/// snapshot), counted (0 is a count, blank is not), submitted, approved or rejected by a person who counted NO line (409
/// approver_is_counter), recounted (round-2 lines, round 1 kept) and posted: one adjust row per non-zero variance through the ledger (source
/// count_line, reason "Count variance"; no inventory.adjust needed), variance = counted - expected, expected = on hand now minus the
/// movements of the part in the bin after the line was counted. Blind (K230): the counter-facing reads never carry a snapshot, expected or
/// variance figure; the review read carries them only on a Submitted or later sheet to a person who counted no line on it. Every
/// transition locks the sheet row and writes its audit event in the same transaction. Out of the caller's sites = 404.
/// </summary>
public sealed class CountService(AppDbContext db, InventoryAccess access, StockLedger ledger, IAuditWriter audit, INumberingService numbering, InventoryR4Support support,
    INotifier notifier, IClock clock)
{
    private const string Entity = "Count sheet";
    private const string VarianceReason = "Count variance";
    private const decimal PercentBase = 100m;

    // ------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<CountListRow>> ListAsync(Guid? storeroomId, string? state, CancellationToken ct, string action = Actions.View)
    {
        // G4 CSE-R5-40: an export reads the caller's USABLE export sites (inventory.view intersected with inventory.export), never the raw grant
        var sites = action == Actions.View ? await access.SitesAsync(Areas.Inventory, action, ct) : await ImportLookups.UsableSitesAsync(access, action, ct);
        var q = from s in db.Set<CountSheet>().AsNoTracking()
                join r in db.Set<StockLocation>() on s.StoreroomId equals r.Id
                select new { s, RoomCode = r.Code };
        if (sites is not null) q = q.Where(x => sites.Contains(x.s.SiteId));
        if (storeroomId is { } room) q = q.Where(x => x.s.StoreroomId == room);
        if (!string.IsNullOrWhiteSpace(state)) q = q.Where(x => x.s.State == state);
        var rows = await q.OrderByDescending(x => x.s.ScheduledDate).ThenByDescending(x => x.s.CreatedAt).Take(1000).ToListAsync(ct);
        var ids = rows.Select(r => r.s.Id).ToList();
        var counts = await db.Set<CountLine>().AsNoTracking().Where(l => ids.Contains(l.SheetId)).GroupBy(l => l.SheetId)
            .Select(g => new { g.Key, N = g.Count(), Counted = g.Count(l => l.CountedQuantity != null) }).ToDictionaryAsync(x => x.Key, ct);
        return rows.Select(r => new CountListRow(r.s.Id, r.s.Number, r.s.State, r.s.Tier, r.s.PeriodKey, r.s.Blind, r.s.StoreroomId, r.RoomCode, r.s.SiteId, r.s.ScheduledDate,
            counts.TryGetValue(r.s.Id, out var c) ? c.N : 0, c?.Counted ?? 0, r.s.PlannedActorKind, r.s.CreatedAt)).ToList();
    }

    public async Task<CountSheetView> GetAsync(Guid id, CancellationToken ct) => await ViewAsync(await VisibleAsync(id, track: false, ct), ct);

    /// <summary>K230 / K241: the system figures only on a Submitted or later sheet to a person who counted no line; otherwise the counter view.</summary>
    public async Task<object> ReviewAsync(Guid id, CancellationToken ct)
    {
        var s = await VisibleAsync(id, track: false, ct);
        var view = await ViewAsync(s, ct);
        // Gate 4 CSE-R5-13: a Rejected sheet is being recounted, so its figures are not shown to anyone until it is submitted again
        var reviewable = s.State is Run5R4Values.CountSubmitted or Run5R4Values.CountApproved or Run5R4Values.CountPosted;
        if (!reviewable || view.CallerCounted) return view;
        var lines = await LinesAsync(s.Id, ct);
        var current = CurrentIds(lines);
        var meta = await LineMetaAsync(lines, ct);
        var costs = await access.CanSeeCostsAsync(ct);
        // Run 17 R2 (FX17-12, OR53, RS cost visibility): under FIFO the variance value derives the organization-wide valuation cost, so it is shown
        // only to a work_orders.view_costs holder on ALL sites (as the part valuation, OR50); under the average method nothing changes
        if (costs && (await FifoCosting.LatestCutoverAsync(db, ct))?.Method == CostingMethods.Fifo && !await access.CanSeeCostsEverywhereAsync(ct)) costs = false;
        var review = lines.Select(l =>
        {
            var m = meta[l.Id];
            return new CountReviewLine(l.Id, l.PartId, m.PartNumber, m.Description, m.UnitCode, l.BinId, m.BinCode, l.Round, current.Contains(l.Id), l.SnapshotQuantity,
                l.CountedQuantity, m.CountedByName, l.ExpectedQuantity, l.VarianceQuantity, costs ? l.VarianceValueUsd : null, l.OverThreshold, l.RecountRequested,
                l.AdjustTransactionId);
        }).ToList();
        return new CountReviewView(view, review, await support.NumberAsync(InventoryR4Rules.CountSet, InventoryR4Rules.VariancePercent, ct),
            await support.NumberAsync(InventoryR4Rules.CountSet, InventoryR4Rules.VarianceValueUsd, ct),
            await support.BoolAsync(InventoryR4Rules.CountSet, InventoryR4Rules.RecountOverThreshold, ct));
    }

    // ------------------------------------------------------------------ CN1 plan

    public async Task<CountSheetView> PlanAsync(CountPlanBody body, CancellationToken ct)
    {
        var room = await db.Set<StockLocation>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == body.StoreroomId && l.Kind == LocationStates.Storeroom, ct)
                   ?? throw new NotFoundException("Storeroom");
        await access.EnsureAsync(Actions.Count, room.SiteId, "Storeroom", "You cannot plan counts at this site.", ct);
        var tier = (body.Tier ?? string.Empty).Trim();
        if (tier is not (Run5R4Values.TierA or Run5R4Values.TierB or Run5R4Values.TierC or Run5R4Values.TierAdhoc))
            throw new ValidationException("tier", "Choose the tier A, B or C, or an ad hoc count.");
        var partIds = (body.PartIds ?? []).Distinct().ToList();
        if (tier == Run5R4Values.TierAdhoc)
        {
            if (partIds.Count == 0) throw new ValidationException("partIds", "Choose at least one part for an ad hoc count.");
            var parts = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id)).ToListAsync(ct);
            if (parts.Count != partIds.Count) throw new ValidationException("partIds", "Choose parts from the catalogue.");
            if (parts.FirstOrDefault(p => p.Status != PartStates.Active) is { } retired)
                throw new CodedException(409, InventoryErrors.PartRetired, $"Part {retired.PartNumber} is retired; it is not counted.");
        }
        else if (partIds.Count > 0)
        {
            throw new ValidationException("partIds", "A tier count takes every part of its tier; choose parts only for an ad hoc count.");
        }

        var note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
        if (note is { Length: > 500 }) throw new ValidationException("note", "The note is at most 500 characters.");
        var site = (await support.SitesAsync([room.SiteId], ct))[room.SiteId];
        var blind = tier != Run5R4Values.TierAdhoc || (body.Blind ?? true);
        return await ViewAsync(await CreateAsync(room, tier, null, body.ScheduledDate ?? support.TodayAt(site), blind, note, partIds, system: false, ct), ct);
    }

    /// <summary>The plan job's tier sheet (K232): planned by the system actor, keyed by the period; null when the storeroom is closed.</summary>
    internal async Task<CountSheet?> PlanForPeriodAsync(StockLocation room, string tier, string periodKey, DateOnly scheduled, CancellationToken ct)
    {
        if (room.Status != LocationStates.Active) return null;
        return await CreateAsync(room, tier, periodKey, scheduled, true, null, [], system: true, ct);
    }

    private async Task<CountSheet> CreateAsync(StockLocation room, string tier, string? periodKey, DateOnly scheduled, bool blind, string? note, IReadOnlyList<Guid> partIds,
        bool system, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (room.Status != LocationStates.Active) throw new CodedException(409, InventoryErrors.LocationClosed, $"Storeroom {room.Code} is closed.");
        var now = clock.UtcNow;
        var s = new CountSheet
        {
            OrgId = org, Id = Ids.New(), Number = await numbering.NextAsync(InventoryNumbering.CountSheet, null, ct), StoreroomId = room.Id, SiteId = room.SiteId, Tier = tier,
            PeriodKey = periodKey, ScheduledDate = scheduled, Blind = blind, State = Run5R4Values.CountPlanned, PlannedBy = access.ActorId,
            PlannedActorKind = system ? LedgerActorKinds.System : LedgerActorKinds.Human, Note = note, CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now,
            UpdatedBy = access.ActorId,
        };
        db.Add(s);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CountPlanned, InventoryEntityTypes.CountSheet, s.Id, null,
            new { number = s.Number, storeroomId = room.Id, storeroom = room.Code, tier, periodKey, blind, scheduledDate = scheduled, partIds, actorKind = s.PlannedActorKind },
            null, room.SiteId), ct);
        return s;
    }

    // ------------------------------------------------------------------ CN2 start

    public async Task<CountSheetView> StartAsync(Guid id, CancellationToken ct)
    {
        var s = await LockedAsync(id, ct);
        if (s.State != Run5R4Values.CountPlanned) throw Invalid(s, CountStates.Start);
        var room = await db.Set<StockLocation>().AsNoTracking().FirstAsync(l => l.Id == s.StoreroomId, ct);
        if (room.Status != LocationStates.Active) throw new CodedException(409, InventoryErrors.LocationClosed, $"Storeroom {room.Code} is closed.");
        var bins = await db.Set<StockLocation>().AsNoTracking().Where(l => l.ParentId == room.Id && l.Kind == LocationStates.Bin && l.Status == LocationStates.Active)
            .OrderByDescending(l => l.IsDefault).ThenBy(l => l.CodeKey).ToListAsync(ct);
        var binIds = bins.Select(b => b.Id).ToList();
        List<Guid> partIds;
        if (s.Tier == Run5R4Values.TierAdhoc)
        {
            partIds = await PlannedPartsAsync(s, ct);
        }
        else
        {
            var stocked = db.Set<StockBalance>().Where(b => binIds.Contains(b.BinId)).Select(b => b.PartId);
            partIds = await db.Set<Part>().AsNoTracking()
                .Where(p => p.Status == PartStates.Active && stocked.Contains(p.Id)
                            && (p.CountTier ?? p.CriticalityOverride ?? p.CriticalityDerived ?? CriticalityBands.C) == s.Tier)
                .Select(p => p.Id).ToListAsync(ct);
        }

        var balances = await db.Set<StockBalance>().AsNoTracking().Where(b => partIds.Contains(b.PartId) && binIds.Contains(b.BinId)).ToListAsync(ct);
        var now = clock.UtcNow;
        var lines = new List<CountLine>();
        foreach (var p in partIds)
        {
            var rows = balances.Where(b => b.PartId == p).ToList();
            if (rows.Count == 0 && s.Tier == Run5R4Values.TierAdhoc && bins.Count > 0) lines.Add(NewLine(s, p, bins[0].Id, 0m, 1, null, now));
            foreach (var b in rows.OrderBy(b => binIds.IndexOf(b.BinId))) lines.Add(NewLine(s, p, b.BinId, b.OnHand, 1, null, now));
        }

        if (lines.Count == 0)
            throw new CodedException(422, InventoryErrors.NothingSelected, $"Nothing to count on {s.Number}: no part of this count has a bin in storeroom {room.Code}.");
        db.AddRange(lines);
        await db.SaveChangesAsync(ct); // lines are added while the sheet is planned (ck_count_line_insert)
        s.State = Run5R4Values.CountInProgress;
        s.StartedAt = now;
        s.StartedBy = access.ActorId;
        Touch(s);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CountStarted, InventoryEntityTypes.CountSheet, s.Id, new { state = Run5R4Values.CountPlanned },
            new { state = s.State, number = s.Number, recount = false, lines = lines.Count }, null, s.SiteId), ct);
        return await ViewAsync(s, ct);
    }

    /// <summary>The parts of an ad hoc sheet as planned (the count.planned audit row of the sheet holds them; the sheet has no part column).</summary>
    private async Task<List<Guid>> PlannedPartsAsync(CountSheet s, CancellationToken ct)
    {
        var json = await db.Set<AuditEvent>().AsNoTracking().Where(e => e.EntityId == s.Id && e.Action == InventoryEvents.CountPlanned).OrderBy(e => e.Seq)
            .Select(e => e.NewValue).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(json)) return [];
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("part_ids", out var ids) || ids.ValueKind != JsonValueKind.Array) return [];
        var list = ids.EnumerateArray().Select(x => x.GetGuid()).ToList();
        var live = await db.Set<Part>().AsNoTracking().Where(p => list.Contains(p.Id) && p.Status == PartStates.Active).Select(p => p.Id).ToListAsync(ct);
        return list.Where(live.Contains).ToList();
    }

    // ------------------------------------------------------------------ counting

    public async Task<CountSheetView> CountLineAsync(Guid id, Guid lineId, CountLineBody body, CancellationToken ct)
    {
        var s = await LockedAsync(id, ct);
        if (s.State != Run5R4Values.CountInProgress) throw Invalid(s, CountStates.Count);
        var lines = await LinesAsync(s.Id, ct, track: true);
        var line = lines.FirstOrDefault(l => l.Id == lineId) ?? throw new NotFoundException("Count line");
        if (!CurrentIds(lines).Contains(line.Id))
            throw new CodedException(409, InventoryR4Errors.CountInvalidTransition, "This line was recounted; enter the count on the recount line.");
        if (body.CountedQuantity is not { } qty) throw new CodedException(422, InventoryR4Errors.CountMissing, "Enter the counted quantity (enter 0 if the bin is empty).");
        if (qty < 0) throw new CodedException(422, InventoryErrors.QuantityNotPositive, "The counted quantity cannot be negative.");
        var scale = await (from p in db.Set<Part>() join u in db.Set<UnitOfMeasure>() on p.BaseUnitId equals u.Id where p.Id == line.PartId select (int)u.Scale).FirstAsync(ct);
        if (!StockMath.FitsScale(qty, scale)) throw new CodedException(422, InventoryErrors.ScaleExceeded, $"The unit of this part takes at most {scale} decimals.");
        var before = new { countedQuantity = line.CountedQuantity, countedBy = line.CountedBy };
        line.CountedQuantity = qty;
        line.CountedBy = access.ActorId;
        line.CountedAt = clock.UtcNow;
        line.UpdatedAt = clock.UtcNow;
        line.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        // Gate 4 CSE-R5-14: every count entry is audited (who entered which figure), so an earlier counter stays a counter after a re-entry
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CountLineCounted, InventoryEntityTypes.CountLine, line.Id, before,
            new { sheetId = s.Id, number = s.Number, partId = line.PartId, binId = line.BinId, round = line.Round, countedQuantity = qty }, null, s.SiteId), ct);
        return await ViewAsync(s, ct);
    }

    // ------------------------------------------------------------------ CN3 submit

    public async Task<CountSheetView> SubmitAsync(Guid id, CancellationToken ct)
    {
        var s = await LockedAsync(id, ct);
        if (s.State != Run5R4Values.CountInProgress) throw Invalid(s, CountStates.Submit);
        var lines = await LinesAsync(s.Id, ct, track: true);
        var blank = lines.Count(l => l.CountedQuantity is null);
        if (blank > 0)
            throw new CodedException(422, InventoryR4Errors.CountMissing, blank == 1 ? "One line is not counted yet (enter 0 if the bin is empty)." : $"{blank} lines are not counted yet (enter 0 if the bin is empty).",
                new Dictionary<string, object?> { ["missing"] = blank });
        var over = await ComputeAsync(lines, ct);
        s.State = Run5R4Values.CountSubmitted;
        s.SubmittedAt = clock.UtcNow;
        s.SubmittedBy = access.ActorId;
        Touch(s);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CountSubmitted, InventoryEntityTypes.CountSheet, s.Id, new { state = Run5R4Values.CountInProgress },
            new { state = s.State, number = s.Number, lines = lines.Count, overThreshold = over }, null, s.SiteId), ct);
        return await ViewAsync(s, ct);
    }

    // ------------------------------------------------------------------ CN4 approve, CN5 reject

    public async Task<CountSheetView> ApproveAsync(Guid id, CountApproveBody body, CancellationToken ct)
    {
        var s = await LockedAsync(id, ct);
        if (s.State != Run5R4Values.CountSubmitted) throw Invalid(s, CountStates.Approve);
        var lines = await LinesAsync(s.Id, ct, track: true);
        await EnsureNotCounterAsync(s, lines, "approve", ct);
        var waive = string.IsNullOrWhiteSpace(body.WaiveNote) ? null : body.WaiveNote.Trim();
        if (waive is { Length: < 3 or > 500 }) throw new ValidationException("waiveNote", "The note is 3 to 500 characters.");
        await ComputeAsync(lines, ct);
        var current = CurrentIds(lines);
        var overLines = lines.Where(l => current.Contains(l.Id) && l.OverThreshold).ToList();
        var unrecounted = overLines.Where(l => l.Round == 1).ToList();
        if (unrecounted.Count > 0 && waive is null && await support.BoolAsync(InventoryR4Rules.CountSet, InventoryR4Rules.RecountOverThreshold, ct))
            throw new CodedException(409, InventoryR4Errors.RecountRequired,
                $"{unrecounted.Count} line(s) are over the variance threshold. Reject the count for a recount, or approve with a note that waives the recount.",
                new Dictionary<string, object?> { ["lines"] = unrecounted.Select(l => l.Id).ToList() });
        s.State = Run5R4Values.CountApproved;
        s.ApprovedAt = clock.UtcNow;
        s.ApprovedBy = access.ActorId;
        s.WaiveNote = waive;
        Touch(s);
        await db.SaveChangesAsync(ct);
        foreach (var l in overLines)
            await audit.WriteAsync(new AuditEntry(InventoryEvents.CountVarianceApproved, InventoryEntityTypes.CountLine, l.Id, null,
                new { sheetId = s.Id, number = s.Number, partId = l.PartId, binId = l.BinId, round = l.Round, counted = l.CountedQuantity, expected = l.ExpectedQuantity,
                      variance = l.VarianceQuantity, waived = waive is not null && l.Round == 1 }, waive, s.SiteId), ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CountApproved, InventoryEntityTypes.CountSheet, s.Id, new { state = Run5R4Values.CountSubmitted },
            new { state = s.State, number = s.Number, overThreshold = overLines.Count, waived = waive is not null }, waive, s.SiteId), ct);
        return await ViewAsync(s, ct);
    }

    public async Task<CountSheetView> RejectAsync(Guid id, CountRejectBody body, CancellationToken ct)
    {
        var s = await LockedAsync(id, ct);
        if (s.State != Run5R4Values.CountSubmitted) throw Invalid(s, CountStates.Reject);
        var lines = await LinesAsync(s.Id, ct, track: true);
        await EnsureNotCounterAsync(s, lines, "reject", ct);
        var reason = Reason(body.Reason, "reason");
        var current = CurrentIds(lines);
        var flagged = (body.RecountLineIds ?? []).Distinct().ToList();
        if (flagged.Any(f => !current.Contains(f))) throw new ValidationException("recountLineIds", "Choose lines of this count for the recount.");
        foreach (var l in lines.Where(l => flagged.Contains(l.Id)))
        {
            l.RecountRequested = true;
            l.UpdatedAt = clock.UtcNow;
            l.UpdatedBy = access.ActorId;
        }

        s.State = Run5R4Values.CountRejected;
        s.RejectedAt = clock.UtcNow;
        s.RejectedBy = access.ActorId;
        s.RejectedReason = reason;
        Touch(s);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CountRejected, InventoryEntityTypes.CountSheet, s.Id, new { state = Run5R4Values.CountSubmitted },
            new { state = s.State, number = s.Number, recountLineIds = flagged }, reason, s.SiteId), ct);
        return await ViewAsync(s, ct);
    }

    // ------------------------------------------------------------------ CN6 recount

    public async Task<CountSheetView> RecountAsync(Guid id, CancellationToken ct)
    {
        var s = await LockedAsync(id, ct);
        if (s.State != Run5R4Values.CountRejected) throw Invalid(s, CountStates.Recount);
        var lines = await LinesAsync(s.Id, ct, track: true);
        var current = CurrentIds(lines);
        var now = clock.UtcNow;
        var added = new List<CountLine>();
        foreach (var l in lines.Where(l => current.Contains(l.Id) && l.RecountRequested))
        {
            var onHand = await db.Set<StockBalance>().Where(b => b.PartId == l.PartId && b.BinId == l.BinId).Select(b => (decimal?)b.OnHand).FirstOrDefaultAsync(ct) ?? 0m;
            var r = NewLine(s, l.PartId, l.BinId, onHand, (short)(l.Round + 1), l.Id, now);
            r.RecountRequested = true;
            added.Add(r);
        }

        db.AddRange(added);
        await db.SaveChangesAsync(ct); // round-2 lines are added while the sheet is rejected (ck_count_line_insert)
        s.State = Run5R4Values.CountInProgress;
        Touch(s);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CountStarted, InventoryEntityTypes.CountSheet, s.Id, new { state = Run5R4Values.CountRejected },
            new { state = s.State, number = s.Number, recount = true, lines = added.Count }, null, s.SiteId), ct);
        return await ViewAsync(s, ct);
    }

    // ------------------------------------------------------------------ CN7 post

    public async Task<CountSheetView> PostAsync(Guid id, CancellationToken ct)
    {
        var s = await LockedAsync(id, ct);
        if (s.State == Run5R4Values.CountPosted) return await ViewAsync(s, ct); // idempotent per sheet: a posted sheet posts nothing again
        if (s.State != Run5R4Values.CountApproved) throw Invalid(s, CountStates.Post);
        var lines = await LinesAsync(s.Id, ct, track: true);
        await EnsureNotCounterAsync(s, lines, "post", ct);
        var key = access.OperationKey
                  ?? throw new CodedException(400, InventoryErrors.OperationIdRequired, "This change needs a client operation id so that a retry never posts it twice.");
        await ComputeAsync(lines, ct);
        var current = CurrentIds(lines);
        var seq = 0;
        var adjusts = new List<object>();
        // CSE-R5-22: part order, so two multi-line posts take the part cost locks in the same order
        foreach (var l in lines.Where(l => current.Contains(l.Id) && l.AdjustTransactionId is null && l.VarianceQuantity is { } v && v != 0).OrderBy(l => l.PartId).ThenBy(l => l.BinId))
        {
            var posted = await ledger.PostAsync(new StockPost(LedgerKinds.Adjust, l.PartId, l.BinId, l.VarianceQuantity!.Value, null, LedgerSources.CountLine, SourceId: l.Id,
                ReasonText: VarianceReason), key, ++seq, ct);
            l.AdjustTransactionId = posted.Id;
            adjusts.Add(new { lineId = l.Id, partId = l.PartId, binId = l.BinId, transactionId = posted.Id, quantity = l.VarianceQuantity });
        }

        await db.SaveChangesAsync(ct); // CSE-R5-26: every line is final BEFORE the sheet is posted (M067: a posted sheet's lines never change)
        s.State = Run5R4Values.CountPosted;
        s.PostedAt = clock.UtcNow;
        s.PostedBy = access.ActorId;
        Touch(s);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CountPosted, InventoryEntityTypes.CountSheet, s.Id, new { state = Run5R4Values.CountApproved },
            new { state = s.State, number = s.Number, adjustments = adjusts }, null, s.SiteId), ct);
        return await ViewAsync(s, ct);
    }

    // ------------------------------------------------------------------ CN8 cancel

    public async Task<CountSheetView> CancelAsync(Guid id, CountCancelBody body, CancellationToken ct)
    {
        var s = await LockedAsync(id, ct);
        if (s.State is not (Run5R4Values.CountPlanned or Run5R4Values.CountInProgress or Run5R4Values.CountSubmitted or Run5R4Values.CountRejected))
            throw Invalid(s, CountStates.Cancel);
        var reason = Reason(body.Reason, "reason");
        var before = s.State;
        s.State = Run5R4Values.CountCancelled;
        s.CancelledAt = clock.UtcNow;
        s.CancelledBy = access.ActorId;
        s.CancelledReason = reason;
        Touch(s);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.CountCancelled, InventoryEntityTypes.CountSheet, s.Id, new { state = before },
            new { state = s.State, number = s.Number }, reason, s.SiteId), ct);
        return await ViewAsync(s, ct);
    }

    // ------------------------------------------------------------------ export

    /// <summary>The count sheet list as CSV (inventory.export; one inventory.export.created with the filter and the row count, never rows). No system figure.</summary>
    /// <remarks>
    /// Run 6 R3a (CO-R6-6, ExportPlan): the count-only query and the cap come BEFORE any row is read (the cap used to be checked after the
    /// whole list was in memory); the event is committed before streaming; the line counts are subqueries of the one streamed query.
    /// </remarks>
    public async Task<CsvStream> ExportCsvAsync(Guid? storeroomId, string? state, CancellationToken ct)
    {
        // G4 CSE-R5-40: an export reads the caller's USABLE export sites (inventory.view intersected with inventory.export)
        var sites = await ImportLookups.UsableSitesAsync(access, Actions.Export, ct);
        var q = from s in db.Set<CountSheet>().AsNoTracking()
                join r in db.Set<StockLocation>() on s.StoreroomId equals r.Id
                select new { s, RoomCode = r.Code };
        if (sites is not null) q = q.Where(x => sites.Contains(x.s.SiteId));
        if (storeroomId is { } room) q = q.Where(x => x.s.StoreroomId == room);
        if (!string.IsNullOrWhiteSpace(state)) q = q.Where(x => x.s.State == state);
        var count = await q.CountAsync(ct);
        var rules = new RuleLookup(db, clock);
        var max = await InventoryExportCap.EnsureAsync(rules, count, ct); // G4 CSE-R5-20 (K253), now before the first row
        var rows = q.OrderByDescending(x => x.s.ScheduledDate).ThenByDescending(x => x.s.CreatedAt).ThenBy(x => x.s.Id).Select(x => new
        {
            x.s.Number, x.RoomCode, x.s.Tier, x.s.PeriodKey, x.s.Blind, x.s.State, x.s.ScheduledDate,
            Lines = db.Set<CountLine>().Count(l => l.SheetId == x.s.Id), Counted = db.Set<CountLine>().Count(l => l.SheetId == x.s.Id && l.CountedQuantity != null),
            x.s.PlannedActorKind, x.s.CreatedAt,
        });
        await audit.WriteAsync(new AuditEntry(InventoryEvents.ExportCreated, "export", Ids.New(), null,
            new { report = "count_sheets", filter = new { storeroomId, state }, rowCount = count }), ct);
        return await ExportPlan.StreamAsync(db, "count-sheets.csv",
            ["Number", "Storeroom", "Tier", "Period", "Blind", "State", "Scheduled date", "Lines", "Counted lines", "Planned by", "Created at (UTC)"],
            ExportPlan.Rows(rows, r => [r.Number, r.RoomCode, r.Tier, r.PeriodKey, r.Blind ? "yes" : "no", r.State, r.ScheduledDate, r.Lines, r.Counted, r.PlannedActorKind,
                r.CreatedAt], ct, max), ct, rules: rules);
    }

    // ------------------------------------------------------------------ the plan job's notice (K232)

    /// <summary>inventory.count_due to the holders of inventory.count at the sheet's site (dedupe per sheet).</summary>
    internal async Task NotifyDueAsync(CountSheet s, StockLocation room, CancellationToken ct)
    {
        var to = await support.HoldersAsync(Areas.Inventory, Actions.Count, s.SiteId, ct);
        if (to.Count == 0) return;
        var site = (await support.SitesAsync([s.SiteId], ct)).GetValueOrDefault(s.SiteId);
        await notifier.NotifyAsync(new NotifyRequest(InventoryNotices.CountDue, to, new Dictionary<string, string>
        {
            ["sheet"] = s.Number, ["storeroom"] = room.Code, ["site"] = site?.Name ?? string.Empty,
            ["date"] = s.ScheduledDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ["link"] = $"/parts/counts/{s.Id}/review",
        }, InventoryEntityTypes.CountSheet, s.Id, $"count_due:{s.Id:N}"), ct);
    }

    // ------------------------------------------------------------------ helpers

    private CountLine NewLine(CountSheet s, Guid part, Guid bin, decimal snapshot, short round, Guid? recounts, DateTimeOffset now) => new()
    {
        OrgId = s.OrgId, Id = Ids.New(), SheetId = s.Id, PartId = part, BinId = bin, Round = round, RecountsLineId = recounts, SnapshotQuantity = snapshot,
        CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now, UpdatedBy = access.ActorId,
    };

    /// <summary>
    /// Expected (on hand now minus the bin's movements of the part after the line was counted), variance (counted - expected), its value at
    /// the moving average and the over-threshold flag, for the current (latest round) counted lines not yet posted. Returns the over count.
    /// </summary>
    private async Task<int> ComputeAsync(List<CountLine> lines, CancellationToken ct)
    {
        var pct = await support.NumberAsync(InventoryR4Rules.CountSet, InventoryR4Rules.VariancePercent, ct);
        var usd = await support.NumberAsync(InventoryR4Rules.CountSet, InventoryR4Rules.VarianceValueUsd, ct);
        var current = CurrentIds(lines);
        var partIds = lines.Select(l => l.PartId).Distinct().ToList();
        // Run 16 R1 (INV-14c, spec 4.8): the variance is valued at the valuation cost (the average under the average method)
        var costs = (await CostingReadService.FiguresAsync(db, partIds, ct)).ToDictionary(k => k.Key, v => v.Value.ValuationUnitCostUsd);
        // Run 17 R2 (FX17-10, OR63, RS calculation, conservative): under FIFO an unpriced open layer dilutes the valuation cost (priced value / whole
        // open quantity, M292) and an all-unpriced part has none, so the value rule was weakened or skipped. The stored variance value keeps the
        // valuation cost (the shown definition); the threshold test values the variance at the moving average instead whenever the valuation is
        // null or the part has an unpriced open layer, so the value rule is never skipped while an average exists.
        var averages = await db.Set<PartCost>().AsNoTracking().Where(c => partIds.Contains(c.PartId)).ToDictionaryAsync(c => c.PartId, c => c.AverageUnitCostUsd, ct);
        var unpriced = (await db.Set<PartCostLayer>().AsNoTracking().Where(x => partIds.Contains(x.PartId) && x.State == PartCostLayerStates.Open && x.UnitCostUsd == null)
            .Select(x => x.PartId).Distinct().ToListAsync(ct)).ToHashSet();
        var over = 0;
        foreach (var l in lines.Where(l => current.Contains(l.Id) && l.AdjustTransactionId is null && l.CountedAt is not null))
        {
            var onHand = await db.Set<StockBalance>().Where(b => b.PartId == l.PartId && b.BinId == l.BinId).Select(b => (decimal?)b.OnHand).FirstOrDefaultAsync(ct) ?? 0m;
            var after = await db.Set<StockTransaction>().Where(t => t.PartId == l.PartId && t.BinId == l.BinId && t.RecordedAt > l.CountedAt)
                .SumAsync(t => (decimal?)t.QuantityBase, ct) ?? 0m;
            var expected = onHand - after;
            var variance = l.CountedQuantity!.Value - expected;
            var value = costs.GetValueOrDefault(l.PartId) is { } avg ? StockMath.LineCostUsd(variance, avg) : (decimal?)null;
            l.ExpectedQuantity = expected;
            l.VarianceQuantity = variance;
            l.VarianceValueUsd = value;
            var thresholdValue = (value is null || unpriced.Contains(l.PartId)) && averages.GetValueOrDefault(l.PartId) is { } average
                ? StockMath.LineCostUsd(variance, average) : value;
            l.OverThreshold = OverThreshold(variance, expected, thresholdValue, pct, usd);
            l.UpdatedAt = clock.UtcNow;
            l.UpdatedBy = access.ActorId;
            if (l.OverThreshold) over++;
        }

        await db.SaveChangesAsync(ct);
        return over;
    }

    /// <summary>
    /// Spec 11.3: a line is over threshold when its variance exceeds inventory.count variance_percent of the expected quantity or
    /// variance_value_usd in value (the value is skipped when the cost is not known). Any variance on an expected quantity of zero is over.
    /// </summary>
    [RuleGoverned]
    internal static bool OverThreshold(decimal variance, decimal expected, decimal? valueUsd, decimal percentRule, decimal valueRule)
    {
        if (variance == 0) return false;
        if (expected == 0) return true;
        if (Math.Abs(variance) * PercentBase > percentRule * Math.Abs(expected)) return true;
        return valueUsd is { } v && Math.Abs(v) > valueRule;
    }

    /// <summary>The latest round per (part, bin): the lines that count.</summary>
    private static HashSet<Guid> CurrentIds(IEnumerable<CountLine> lines) =>
        lines.GroupBy(l => (l.PartId, l.BinId)).Select(g => g.OrderByDescending(l => l.Round).First().Id).ToHashSet();

    private async Task EnsureNotCounterAsync(CountSheet s, IReadOnlyCollection<CountLine> lines, string verb, CancellationToken ct)
    {
        if (!access.IsSystem && await CountedAsync(lines, access.ActorId, ct))
            throw new CodedException(409, InventoryR4Errors.ApproverIsCounter, $"You counted on {s.Number}; a person who counted no line must {verb} it.");
    }

    /// <summary>
    /// Gate 4 CSE-R5-14: true when the person entered a figure on any line of the sheet, now or earlier (the line's counted_by, or an
    /// inventory.count.line_counted audit row of one of the lines, which survives a re-entry by someone else).
    /// </summary>
    private async Task<bool> CountedAsync(IReadOnlyCollection<CountLine> lines, Guid who, CancellationToken ct)
    {
        if (lines.Any(l => l.CountedBy == who)) return true;
        var ids = lines.Select(l => l.Id).ToList();
        return ids.Count > 0 && await db.Set<AuditEvent>().AsNoTracking()
            .AnyAsync(e => e.Action == InventoryEvents.CountLineCounted && e.ActorId == who && ids.Contains(e.EntityId), ct);
    }

    private static string Reason(string? text, string field)
    {
        var reason = text?.Trim();
        if (reason is null || reason.Length is < 3 or > 500) throw new ValidationException(field, "Give the reason (3 to 500 characters).");
        return reason;
    }

    private void Touch(CountSheet s)
    {
        s.UpdatedAt = clock.UtcNow;
        s.UpdatedBy = access.ActorId;
    }

    private async Task<CountSheet> VisibleAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<CountSheet>() : db.Set<CountSheet>().AsNoTracking();
        var s = await q.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        await access.EnsureVisibleAsync(s.SiteId, Entity, ct);
        return s;
    }

    /// <summary>The sheet row FOR UPDATE (one transition at a time), visible (404) and with inventory.count at its site (403).</summary>
    private async Task<CountSheet> LockedAsync(Guid id, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var s = await db.Set<CountSheet>().FromSqlInterpolated($"SELECT * FROM app.count_sheet WHERE org_id = {org} AND id = {id} FOR UPDATE").FirstOrDefaultAsync(ct)
                ?? throw new NotFoundException(Entity);
        await access.EnsureAsync(Actions.Count, s.SiteId, Entity, "You cannot work on counts at this site.", ct);
        return s;
    }

    private async Task<List<CountLine>> LinesAsync(Guid sheetId, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<CountLine>() : db.Set<CountLine>().AsNoTracking();
        return await q.Where(l => l.SheetId == sheetId).OrderBy(l => l.CreatedAt).ThenBy(l => l.Round).ThenBy(l => l.Id).ToListAsync(ct);
    }

    private sealed record LineMeta(string PartNumber, string Description, string UnitCode, string BinCode, string? CountedByName);

    private async Task<Dictionary<Guid, LineMeta>> LineMetaAsync(List<CountLine> lines, CancellationToken ct)
    {
        var partIds = lines.Select(l => l.PartId).Distinct().ToList();
        var parts = await (from p in db.Set<Part>().AsNoTracking() join u in db.Set<UnitOfMeasure>() on p.BaseUnitId equals u.Id where partIds.Contains(p.Id)
                           select new { p.Id, p.PartNumber, p.Description, UnitCode = u.Code }).ToDictionaryAsync(p => p.Id, ct);
        var binIds = lines.Select(l => l.BinId).Distinct().ToList();
        var bins = await db.Set<StockLocation>().AsNoTracking().Where(l => binIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Code, ct);
        var people = lines.Where(l => l.CountedBy != null).Select(l => l.CountedBy!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return lines.ToDictionary(l => l.Id, l =>
        {
            var p = parts[l.PartId];
            return new LineMeta(p.PartNumber, p.Description, p.UnitCode, bins.GetValueOrDefault(l.BinId) ?? string.Empty,
                l.CountedBy is { } c ? names.GetValueOrDefault(c) : null);
        });
    }

    private CodedException Invalid(CountSheet s, string transition) =>
        new(409, InventoryR4Errors.CountInvalidTransition, $"Count {s.Number} is {s.State.Replace('_', ' ')}; it cannot {transition} now.",
            new Dictionary<string, object?> { ["state"] = s.State, ["allowed"] = AllowedByState(s.State) });

    private static IReadOnlyList<string> AllowedByState(string state) => state switch
    {
        Run5R4Values.CountPlanned => [CountStates.Start, CountStates.Cancel],
        Run5R4Values.CountInProgress => [CountStates.Count, CountStates.Submit, CountStates.Cancel],
        Run5R4Values.CountSubmitted => [CountStates.Approve, CountStates.Reject, CountStates.Cancel],
        Run5R4Values.CountRejected => [CountStates.Recount, CountStates.Cancel],
        Run5R4Values.CountApproved => [CountStates.Post],
        _ => [],
    };

    private async Task<CountSheetView> ViewAsync(CountSheet s, CancellationToken ct)
    {
        var room = await db.Set<StockLocation>().AsNoTracking().Where(l => l.Id == s.StoreroomId).Select(l => l.Code).FirstOrDefaultAsync(ct) ?? string.Empty;
        var lines = await LinesAsync(s.Id, ct);
        var meta = await LineMetaAsync(lines, ct);
        var current = CurrentIds(lines);
        var people = new[] { (Guid?)s.PlannedBy, s.StartedBy, s.SubmittedBy, s.ApprovedBy, s.RejectedBy, s.PostedBy, s.CancelledBy }.Where(x => x is not null)
            .Select(x => x!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        string? NameOf(Guid? id) => id is { } g ? names.GetValueOrDefault(g) : null;
        var counted = !access.IsSystem && await CountedAsync(lines, access.ActorId, ct);
        var mayCount = await access.HasForSiteAsync(Areas.Inventory, Actions.Count, s.SiteId, ct);
        IReadOnlyList<string> allowed = !mayCount ? [] : AllowedByState(s.State)
            .Where(a => !(counted && a is CountStates.Approve or CountStates.Reject or CountStates.Post)).ToList();
        return new CountSheetView(s.Id, s.Number, s.State, s.Tier, s.PeriodKey, s.Blind, s.StoreroomId, room, s.SiteId, s.ScheduledDate, s.Note, s.PlannedActorKind,
            s.PlannedActorKind == LedgerActorKinds.System ? null : NameOf(s.PlannedBy), s.CreatedAt, s.StartedAt, NameOf(s.StartedBy), s.SubmittedAt, NameOf(s.SubmittedBy),
            s.ApprovedAt, NameOf(s.ApprovedBy), s.WaiveNote, s.RejectedAt, NameOf(s.RejectedBy), s.RejectedReason, s.PostedAt, NameOf(s.PostedBy), s.CancelledAt,
            NameOf(s.CancelledBy), s.CancelledReason, counted,
            lines.Select(l =>
            {
                var m = meta[l.Id];
                return new CountLineView(l.Id, l.PartId, m.PartNumber, m.Description, m.UnitCode, l.BinId, m.BinCode, l.Round, l.RecountsLineId, current.Contains(l.Id),
                    l.CountedQuantity, m.CountedByName, l.CountedAt, l.RecountRequested, l.AdjustTransactionId is not null);
            }).ToList(),
            allowed, s.RowVersion);
    }
}
