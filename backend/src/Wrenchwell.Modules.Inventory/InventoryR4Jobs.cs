using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

public sealed record CountPlanResult(bool LockTaken, int Planned);

/// <summary>
/// K232: plans the tier count sheets of every active storeroom at the start of each period (tier cadence from rule inventory.count
/// tier_cadence: monthly "A:2026-11", quarterly "B:2026-Q4", yearly "C:2026"), by the site's calendar day, as the system actor. Idempotent by
/// (storeroom, tier, period key) and serialized by a per-organization try-lock (a second worker plans nothing). A tier is planned only when
/// the storeroom stocks a part of that tier. Each new sheet sends inventory.count_due to the count holders of the site.
/// </summary>
public sealed class InventoryCountPlanner(AppDbContext db, CountService counts, InventoryR4Support support)
{
    public const string Monthly = "monthly";
    public const string Quarterly = "quarterly";
    public const string Yearly = "yearly";
    private const int MonthsPerQuarter = 3;

    public async Task<CountPlanResult> PlanAsync(CancellationToken ct)
    {
        if (!await support.TryLockAsync("inventory.count_plan", ct)) return new CountPlanResult(false, 0);
        var cadence = await support.TextMapAsync(InventoryR4Rules.CountSet, InventoryR4Rules.TierCadence, ct);
        var rooms = await db.Set<StockLocation>().Where(l => l.Kind == LocationStates.Storeroom && l.Status == LocationStates.Active).OrderBy(l => l.CodeKey).ToListAsync(ct);
        var sites = await support.SitesAsync(rooms.Select(r => r.SiteId).Distinct().ToList(), ct);
        var planned = 0;
        foreach (var room in rooms)
        {
            if (!sites.TryGetValue(room.SiteId, out var site)) continue;
            var today = support.TodayAt(site);
            var bins = db.Set<StockLocation>().Where(b => b.ParentId == room.Id && b.Kind == LocationStates.Bin && b.Status == LocationStates.Active).Select(b => b.Id);
            var stocked = db.Set<StockBalance>().Where(b => bins.Contains(b.BinId)).Select(b => b.PartId);
            var tiers = await db.Set<Part>().Where(p => p.Status == PartStates.Active && stocked.Contains(p.Id))
                .Select(p => p.CountTier ?? p.CriticalityOverride ?? p.CriticalityDerived ?? CriticalityBands.C).Distinct().ToListAsync(ct);
            foreach (var tier in new[] { CriticalityBands.A, CriticalityBands.B, CriticalityBands.C }.Where(tiers.Contains))
            {
                if (!cadence.TryGetValue(tier, out var c) || PeriodKey(tier, c, today) is not { } key) continue;
                if (await db.Set<CountSheet>().AnyAsync(s => s.StoreroomId == room.Id && s.Tier == tier && s.PeriodKey == key, ct)) continue;
                var sheet = await counts.PlanForPeriodAsync(room, tier, key, today, ct);
                if (sheet is null) continue;
                await counts.NotifyDueAsync(sheet, room, ct);
                planned++;
            }
        }

        return new CountPlanResult(true, planned);
    }

    /// <summary>The period key of a tier on a site day; null for an unknown cadence.</summary>
    public static string? PeriodKey(string tier, string cadence, DateOnly day) => cadence.Trim().ToLowerInvariant() switch
    {
        Monthly => $"{tier}:{day.Year.ToString("D4", CultureInfo.InvariantCulture)}-{day.Month.ToString("D2", CultureInfo.InvariantCulture)}",
        Quarterly => $"{tier}:{day.Year.ToString("D4", CultureInfo.InvariantCulture)}-Q{((day.Month - 1) / MonthsPerQuarter + 1).ToString(CultureInfo.InvariantCulture)}",
        Yearly => $"{tier}:{day.Year.ToString("D4", CultureInfo.InvariantCulture)}",
        _ => null,
    };
}

public sealed record BalanceMismatch(Guid PartId, string PartNumber, Guid LocationId, string LocationCode, Guid SiteId, decimal Balance, decimal LedgerSum);

public sealed record ConsistencyReport(int Checked, IReadOnlyList<BalanceMismatch> Mismatches, DateTimeOffset CheckedAt);

/// <summary>
/// K235 / INV-10: compares every stock balance (part, bin) with the sum of its ledger rows. READ ONLY: a mismatch is reported (and the
/// nightly job tells the administrators); no balance is ever written here. The ledger is the truth (D5); a repair is a runbook step.
/// </summary>
public sealed class InventoryConsistency(AppDbContext db, InventoryAccess access, INotifier notifier, InventoryR4Support support, IClock clock)
{
    public async Task<ConsistencyReport> CheckAsync(CancellationToken ct)
    {
        var balances = await db.Set<StockBalance>().AsNoTracking().Select(b => new { b.PartId, b.BinId, b.OnHand }).ToListAsync(ct);
        var ledger = await db.Set<StockTransaction>().AsNoTracking().GroupBy(t => new { t.PartId, t.BinId })
            .Select(g => new { g.Key.PartId, g.Key.BinId, Sum = g.Sum(t => t.QuantityBase) }).ToListAsync(ct);
        var keys = balances.Select(b => (b.PartId, b.BinId)).Union(ledger.Select(l => (l.PartId, l.BinId))).ToList();
        var bal = balances.ToDictionary(b => (b.PartId, b.BinId), b => b.OnHand);
        var sums = ledger.ToDictionary(l => (l.PartId, l.BinId), l => l.Sum);
        var bad = keys.Where(k => bal.GetValueOrDefault(k) != sums.GetValueOrDefault(k)).ToList();
        var partIds = bad.Select(k => k.PartId).Distinct().ToList();
        var binIds = bad.Select(k => k.BinId).Distinct().ToList();
        var parts = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PartNumber, ct);
        var bins = await db.Set<StockLocation>().AsNoTracking().Where(l => binIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var sites = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
        var rows = bad.Where(k => bins.ContainsKey(k.BinId) && (sites is null || sites.Contains(bins[k.BinId].SiteId)))
            .Select(k => new BalanceMismatch(k.PartId, parts.GetValueOrDefault(k.PartId) ?? string.Empty, k.BinId, bins[k.BinId].Code, bins[k.BinId].SiteId,
                bal.GetValueOrDefault(k), sums.GetValueOrDefault(k)))
            .OrderBy(r => r.PartNumber).ThenBy(r => r.LocationCode).ToList();
        // Gate 4 CSE-R5-37: the checked count covers the caller's sites only (never an organization-wide figure to a site-limited caller)
        var checkedCount = keys.Count;
        if (sites is not null)
        {
            var scopedBins = (await db.Set<StockLocation>().AsNoTracking().Where(l => sites.Contains(l.SiteId)).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
            checkedCount = keys.Count(k => scopedBins.Contains(k.BinId));
        }
        return new ConsistencyReport(checkedCount, rows, clock.UtcNow);
    }

    /// <summary>The nightly run: the check, then inventory.balance_mismatch to the administrators when anything differs (once per day).</summary>
    public async Task<ConsistencyReport?> RunNightlyAsync(CancellationToken ct)
    {
        // Gate 4 CSE-R5-43: one worker at a time per organization (threat model section 10); null = another worker holds it
        if (!await support.TryLockAsync("inventory.balance_check", ct)) return null;
        var report = await CheckAsync(ct);
        if (report.Mismatches.Count > 0)
        {
            var day = clock.UtcNow.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            await notifier.NotifyAdministratorsAsync(InventoryNotices.BalanceMismatch,
                new Dictionary<string, string> { ["count"] = report.Mismatches.Count.ToString(CultureInfo.InvariantCulture), ["link"] = "/parts/consistency" },
                null, null, $"balance_mismatch:{day}", ct);
        }

        return report;
    }
}

public sealed record DailySweepResult(bool LockTaken, int ReservationsFlagged, int TransfersAged, int Notices);

/// <summary>
/// K236 daily sweeps of one organization (system actor, per-organization try-lock): reservations older than inventory.stock
/// reservation_aging_days are flagged aged (never released; inventory.reservation.flagged_aged once each; inventory.reservation_aged digest
/// to the storeroom users of the site), in-transit transfers older than in_transit_aging_days give the inventory.transfer_aged digest to the
/// storeroom users at both ends, and the derived criticality of every active part is recomputed (D7).
/// </summary>
public sealed class InventoryDailySweeps(AppDbContext db, InventoryAccess access, IAuditWriter audit, RuleLookup rules, InventoryR4Support support, INotifier notifier,
    IPartCatalog catalog, IClock clock)
{
    public async Task<DailySweepResult> RunAsync(CancellationToken ct)
    {
        if (!await support.TryLockAsync("inventory.daily_sweep", ct)) return new DailySweepResult(false, 0, 0, 0);
        var day = clock.UtcNow.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var notices = 0;

        // reservation aging (spec 8.3): flag, never release
        var ageDays = await rules.IntAsync(InventoryRules.StockSet, InventoryRules.ReservationAgingDays, ct);
        var cutoff = clock.UtcNow.AddDays(-ageDays);
        var aged = await db.Set<StockReservation>().Where(r => r.State == ReservationStates.Active && r.StateChangedAt < cutoff).ToListAsync(ct);
        var rooms = await db.Set<StockLocation>().AsNoTracking().Where(l => l.Kind == LocationStates.Storeroom).ToDictionaryAsync(l => l.Id, ct);
        foreach (var r in aged)
        {
            var now = clock.UtcNow;
            r.State = ReservationStates.FlaggedAged;
            r.FlaggedAgedAt = now;
            r.StateChangedAt = now;
            r.UpdatedAt = now;
            r.UpdatedBy = access.ActorId;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(InventoryEvents.ReservationFlaggedAged, InventoryEntityTypes.Reservation, r.Id, new { state = ReservationStates.Active },
                new { state = r.State, partId = r.PartId, storeroomId = r.StoreroomId, lineId = r.WorkOrderPartLineId, agingDays = ageDays, actorKind = LedgerActorKinds.System },
                null, rooms.TryGetValue(r.StoreroomId, out var room) ? room.SiteId : null), ct);
        }

        var siteIds = aged.Where(r => rooms.ContainsKey(r.StoreroomId)).Select(r => rooms[r.StoreroomId].SiteId).Distinct().ToList();
        var facts = await support.SitesAsync(siteIds, ct);
        foreach (var g in aged.Where(r => rooms.ContainsKey(r.StoreroomId)).GroupBy(r => rooms[r.StoreroomId].SiteId))
        {
            var to = await support.StoreroomUsersAsync(g.Key, ct);
            if (to.Count == 0) continue;
            await notifier.NotifyAsync(new NotifyRequest(InventoryNotices.ReservationAged, to, new Dictionary<string, string>
            {
                ["count"] = g.Count().ToString(CultureInfo.InvariantCulture), ["site"] = facts.GetValueOrDefault(g.Key)?.Name ?? string.Empty, ["link"] = "/parts/reservations",
            }, null, null, $"reservation_aged:{g.Key:N}:{day}"), ct);
            notices++;
        }

        // transfers in transit too long (spec 10.2): a daily digest to both ends
        var transitDays = await rules.IntAsync(InventoryRules.StockSet, InventoryRules.InTransitAgingDays, ct);
        var transitCutoff = clock.UtcNow.AddDays(-transitDays);
        var transfers = await db.Set<StockTransfer>().AsNoTracking().Where(t => t.State == "in_transit" && t.ShippedAt < transitCutoff)
            .Select(t => new { t.Id, t.FromSiteId, t.ToSiteId }).ToListAsync(ct);
        var tFacts = await support.SitesAsync(transfers.Select(t => t.ToSiteId).Distinct().ToList(), ct);
        foreach (var g in transfers.GroupBy(t => t.ToSiteId))
        {
            var to = new HashSet<Guid>(await support.StoreroomUsersAsync(g.Key, ct));
            foreach (var from in g.Select(t => t.FromSiteId).Distinct()) to.UnionWith(await support.StoreroomUsersAsync(from, ct));
            if (to.Count == 0) continue;
            await notifier.NotifyAsync(new NotifyRequest(InventoryNotices.TransferAged, to.ToList(), new Dictionary<string, string>
            {
                ["count"] = g.Count().ToString(CultureInfo.InvariantCulture), ["site"] = tFacts.GetValueOrDefault(g.Key)?.Name ?? string.Empty,
                ["link"] = "/parts/transfers?state=in_transit",
            }, null, null, $"transfer_aged:{g.Key:N}:{day}"), ct);
            notices++;
        }

        // criticality recompute (D7, A4): the derived band of every active part
        var parts = await db.Set<Part>().AsNoTracking().Where(p => p.Status == PartStates.Active).Select(p => p.Id).ToListAsync(ct);
        if (parts.Count > 0) await catalog.RecomputeCriticalityAsync(parts, ct);
        return new DailySweepResult(true, aged.Count, transfers.Count, notices);
    }
}

/// <summary>
/// K236: the two inventory sources of the one PMS-22 reminder service, on the claim-send-record pattern of InsuranceReminders: (1) stock
/// lots (ledger rows with an expiry date whose bin still holds the part) crossing a lead day of inventory.expiry warn_days_list, item type
/// stock_lot, notice inventory.stock_expiring to the storeroom users of the site; (2) the latest approved calibration of each instrument
/// crossing a lead day of inventory.calibration warn_days_list or past its next due, item type calibration_record, notice
/// inventory.calibration_due to the storeroom users of the instrument's site (the product has no asset owner role, so none is added). The
/// claim row in app.reminder_log is written BEFORE the notice, so a repeat run sends nothing twice. Addresses never reach a log.
/// </summary>
public sealed class InventoryReminders(AppDbContext db, InventoryR4Support support, INotifier notifier, IClock clock, ILogger<InventoryReminders> log)
{
    private const string LotPrefix = "lot-exp-";
    private const string LotExpired = "lot-expired";
    private const string CalPrefix = "cal-due-";
    private const string CalOverdue = "cal-overdue";

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var sent = await StockLotsAsync(org, ct) + await CalibrationsAsync(org, ct);
        log.LogInformation("Inventory reminder run for organization {OrgId}: {Sent} notices", org, sent);
        return sent;
    }

    private async Task<int> StockLotsAsync(Guid org, CancellationToken ct)
    {
        var lead = await support.DayListAsync(InventoryR4Rules.ExpirySet, InventoryR4Rules.WarnDaysList, ct);
        var lots = await (from t in db.Set<StockTransaction>().AsNoTracking()
                          join b in db.Set<StockBalance>() on new { t.PartId, t.BinId } equals new { b.PartId, b.BinId }
                          join p in db.Set<Part>() on t.PartId equals p.Id
                          join bin in db.Set<StockLocation>() on t.BinId equals bin.Id
                          join room in db.Set<StockLocation>() on bin.ParentId equals room.Id
                          where t.ExpiresOn != null && t.QuantityBase > 0 && t.ReversesTransactionId == null && b.OnHand > 0
                          select new { t.Id, t.SiteId, ExpiresOn = t.ExpiresOn!.Value, p.PartNumber, RoomCode = room.Code, t.PartId }).ToListAsync(ct);
        if (lots.Count == 0) return 0;
        var sites = await support.SitesAsync(lots.Select(l => l.SiteId).Distinct().ToList(), ct);
        var sent = 0;
        foreach (var lot in lots)
        {
            if (!sites.TryGetValue(lot.SiteId, out var site)) continue;
            var today = support.TodayAt(site);
            var left = SiteDateMath.DaysBetween(today, lot.ExpiresOn);
            if (Threshold(left, lead, LotPrefix, LotExpired) is not { } threshold) continue;
            var day = lot.ExpiresOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach (var u in await support.StoreroomUsersAsync(lot.SiteId, ct))
            {
                if (await ClaimAsync(org, Run5R4Values.ReminderItemStockLot, lot.Id, threshold, lot.ExpiresOn, u, lot.SiteId, today, ct) is not { } rowId) continue;
                await SendAsync(rowId, u, InventoryNotices.StockExpiring, new Dictionary<string, string>
                {
                    ["part"] = lot.PartNumber, ["storeroom"] = lot.RoomCode, ["site"] = site.Name, ["date"] = day, ["link"] = $"/parts/{lot.PartId}",
                }, InventoryEntityTypes.Transaction, lot.Id, $"{InventoryNotices.StockExpiring}:{lot.Id:N}:{threshold}:{day}", ct);
                sent++;
            }
        }

        return sent;
    }

    private const string ActivePm = "active"; // PmStates.Active (Scheduling.Contracts)
    private const string RetiredInstance = "retired"; // PmInstanceStates.Retired

    private async Task<int> CalibrationsAsync(Guid org, CancellationToken ct)
    {
        var lead = await support.DayListAsync(InventoryR4Rules.CalibrationSet, InventoryR4Rules.WarnDaysList, ct);
        var records = (await (from r in db.Set<CalibrationRecord>().AsNoTracking()
                              join a in db.Set<Asset>() on r.AssetId equals a.Id
                              where r.State == Run5R4Values.CalibrationApproved && a.MeasuringInstrument && a.Status != "retired" && a.Status != "disposed"
                              select new { r.Id, r.AssetId, r.PerformedOn, r.ApprovedAt, r.NextDue, r.Result, r.RecordKind, a.Tag, a.Name, a.LocationId }).ToListAsync(ct))
            // Run 15 R6 (FDA-25; spec Pack D R6 4.7 item 5; RC6): the latest approved record PER KIND, and an instrument whose active PM completes from a
            // record of that kind is reminded by the PM (its due notice), never twice
            .GroupBy(r => (r.AssetId, r.RecordKind)).Select(g => g.OrderByDescending(r => r.PerformedOn).ThenByDescending(r => r.ApprovedAt).First())
            // review fix C7: a latest FAILED record (no next due) is past due at once; a pass or adjusted one is reminded by its next due
            .Where(r => r.NextDue is not null || r.Result == Run5R4Values.ResultFail).ToList();
        var covered = (await (from i in db.Set<PmInstance>().AsNoTracking()
                              join p in db.Set<PmSchedule>().AsNoTracking() on i.PmScheduleId equals p.Id
                              where p.State == ActivePm && p.CompletesCalibrationKind != null && i.State != RetiredInstance
                              select new { i.AssetId, Kind = p.CompletesCalibrationKind! }).ToListAsync(ct)).Select(x => (x.AssetId, x.Kind)).ToHashSet();
        records = [.. records.Where(r => !covered.Contains((r.AssetId, r.RecordKind)))];
        if (records.Count == 0) return 0;
        var siteOf = await support.SitesOfLocationsAsync(records.Select(r => r.LocationId).Distinct().ToList(), ct);
        var sites = await support.SitesAsync(siteOf.Values.Distinct().ToList(), ct);
        var sent = 0;
        foreach (var r in records)
        {
            if (!siteOf.TryGetValue(r.LocationId, out var siteId) || !sites.TryGetValue(siteId, out var site)) continue;
            var today = support.TodayAt(site);
            var failed = r.Result == Run5R4Values.ResultFail;
            var due = failed ? r.PerformedOn : r.NextDue!.Value; // a failed record is due since it was performed (the dedupe key names that date)
            var left = failed ? -1 : SiteDateMath.DaysBetween(today, due);
            if (Threshold(left, lead, CalPrefix, CalOverdue) is not { } threshold) continue; // Run 6 CO-R6-3 RF-D9: left < 0 already yields the overdue threshold
            var day = due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach (var u in await support.StoreroomUsersAsync(siteId, ct))
            {
                if (await ClaimAsync(org, Run5R4Values.ReminderItemCalibrationRecord, r.Id, threshold, due, u, siteId, today, ct) is not { } rowId) continue;
                await SendAsync(rowId, u, InventoryNotices.CalibrationDue, new Dictionary<string, string>
                {
                    ["asset"] = $"{r.Tag} {r.Name}", ["site"] = site.Name, ["date"] = day,
                    ["status"] = left < 0 ? "overdue" : $"due in {left.ToString(CultureInfo.InvariantCulture)} day(s)", ["link"] = $"/parts/calibration/{r.Id}",
                }, InventoryEntityTypes.CalibrationRecord, r.Id, $"{InventoryNotices.CalibrationDue}:{r.Id:N}:{threshold}:{day}", ct);
                sent++;
            }
        }

        return sent;
    }

    /// <summary>The most urgent crossed lead day (prefix + N), the past-due threshold once the date has passed, or null when none is crossed.</summary>
    [RuleGoverned]
    internal static string? Threshold(int daysLeft, IReadOnlyList<int> leadDays, string prefix, string pastDue)
    {
        if (daysLeft < 0) return pastDue;
        var crossed = leadDays.Where(d => daysLeft <= d).ToList();
        return crossed.Count == 0 ? null : prefix + crossed.Min().ToString(CultureInfo.InvariantCulture);
    }

    private async Task<Guid?> ClaimAsync(Guid org, string itemType, Guid itemId, string threshold, DateOnly due, Guid recipient, Guid siteId, DateOnly localDay, CancellationToken ct)
    {
        var id = Ids.New();
        var now = clock.UtcNow;
        var me = SystemActor.Id;
        var inserted = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
            VALUES ({org}, {id}, {itemType}, {itemId}, {threshold}, {due}, {recipient}, {siteId}, {localDay}, 'immediate', {now}, {me}, {me})
            ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        return inserted.Count > 0 ? inserted[0] : null;
    }

    private async Task SendAsync(Guid rowId, Guid recipient, string type, Dictionary<string, string> data, string subjectType, Guid subjectId, string dedupe, CancellationToken ct)
    {
        var result = await notifier.NotifyAsync(new NotifyRequest(type, [recipient], data, subjectType, subjectId, dedupe), ct);
        await db.SaveChangesAsync(ct);
        var row = await db.Set<ReminderLog>().FirstAsync(x => x.Id == rowId, ct);
        var notice = result.Recipients.FirstOrDefault(x => x.UserId == recipient);
        if (notice is null)
        {
            row.State = "suppressed";
        }
        else
        {
            row.State = "sent";
            row.SentAt = clock.UtcNow;
            row.NotificationId = notice.NotificationId;
        }

        await db.SaveChangesAsync(ct);
    }
}
