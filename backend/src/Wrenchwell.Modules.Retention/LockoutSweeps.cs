using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R5 (SAF-40, SAF-42, SAF-44; QA22 assumption 7): the lockout notices. The recipients are the record site's baseline Supervisors who
/// view pack records there and the active holders of a Safety Coordinator role template assigned at the site; the subject is the pack record.
/// A notice is sent under an advisory lock of its dedupe key (two sweeps at once: one sends, the other finds the duplicates), so a key is
/// sent once per recipient; the answer is the number of recipients newly notified.
/// </summary>
internal static class LockoutNotices
{
    private const string SubjectType = "pack_record";

    public static async Task<IReadOnlyList<Guid>> RecipientsAsync(AppDbContext db, IServiceProvider services, Guid siteId, DateTimeOffset now, CancellationToken ct)
    {
        var evaluator = services.GetRequiredService<IAccessEvaluator>();
        var supervisors = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                                 join r in db.Set<Role>().AsNoTracking() on ra.RoleId equals r.Id
                                 join u in db.Set<AppUser>().AsNoTracking() on ra.UserId equals u.Id
                                 where r.Baseline && r.Name == BaselineRoles.Supervisor && r.Status == "active" && u.Status == "active" && u.Id != SystemActor.Id
                                       && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                 select u.Id).Distinct().ToListAsync(ct);
        var result = new HashSet<Guid>();
        foreach (var user in supervisors)
        {
            if ((await evaluator.ForUserAsync(user, null, ct)).HasForSite(Areas.PackRecords, Actions.View, siteId)) result.Add(user);
        }

        var coordinators = await (from r in db.Set<Role>().AsNoTracking()
                                  join a in db.Set<RoleAssignment>().AsNoTracking() on r.Id equals a.RoleId
                                  join u in db.Set<AppUser>().AsNoTracking() on a.UserId equals u.Id
                                  join sc in db.Set<SiteScope>().AsNoTracking() on a.SiteScopeId equals sc.Id
                                  where r.TemplateCode == InspectionR12Values.CoordinatorTemplate && r.Status == "active" && u.Status == "active" && u.Id != SystemActor.Id
                                        && a.EffectiveFrom <= now && (a.EffectiveTo == null || a.EffectiveTo > now)
                                        && (sc.AppliesToAll || db.Set<SiteScopeSite>().Any(x => x.SiteScopeId == sc.Id && x.SiteId == siteId))
                                  select u.Id).Distinct().ToListAsync(ct);
        foreach (var user in coordinators) result.Add(user);
        return [.. result.Order()];
    }

    public static async Task<int> SendAsync(AppDbContext db, IServiceProvider services, string type, IReadOnlyList<Guid> to, Dictionary<string, string> data, Guid recordId,
        string key, CancellationToken ct)
    {
        if (to.Count == 0) return 0;
        if (!await db.Set<NotificationType>().AsNoTracking().AnyAsync(t => t.Code == type, ct)) return 0;
        var lockKey = $"ww.lockout.notice:{db.ScopeOrgId}:{key}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        var result = await services.GetRequiredService<INotifier>().NotifyAsync(new NotifyRequest(type, to, data, SubjectType, recordId, key), ct);
        return result.Recipients.Count(r => r.EmailOutcome != "duplicate");
    }
}

/// <summary>
/// Run 12 R5 Worker work of OpenLockoutJobs (SAF-44) and LockoutShiftJobs (SAF-42); spec R5 section 4; D4. One organization per call, as the
/// system job (the R3bJob unit of work): the sweeps read records and work orders and only notify (S27, F502: the system never writes a record).
/// Each record is processed in its own savepoint, so a failure (its audit row refused) undoes only that record's notices and the next cycle
/// retries it. One audit row per dedupe key, written when the key newly notified someone, in the notices' unit.
/// </summary>
public sealed class LockoutSweeps(AppDbContext db, IAuditWriter audit, IClock clock, ISiteCalendarReader calendars, IServiceProvider services, ILogger<LockoutSweeps> log)
{
    private const string Savepoint = "lockout_sweep";
    private static readonly string[] DoneOrders = ["completed", "closed"];

    public sealed record Result(int Alerted, int Failed);

    /// <summary>SAF-44: an open lockout record whose linked work order is Completed or Closed alerts once per site-local day (never blocks, D4).</summary>
    public async Task<Result> OpenAtCompletionAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var rows = await (from p in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                          join l in db.Set<PackRecordLink>().AsNoTracking() on p.Id equals l.PackRecordId
                          join w in db.Set<WorkOrder>().AsNoTracking() on l.TargetId equals w.Id
                          where t.Code == LockoutValues.RecordType && p.ClosedAt == null && l.LinkKind == Run12SafetyValues.LinkWorkOrder && l.EndedAt == null
                                && DoneOrders.Contains(w.Status)
                          orderby p.CreatedAt, p.Id
                          select new { p.Id, p.SiteId, WorkOrderId = w.Id, w.Number, w.Status }).ToListAsync(ct);
        int alerted = 0, failed = 0;
        foreach (var r in rows)
        {
            var ok = await InSavepointAsync(r.Id, async () =>
            {
                var day = await R5Reads.LocalDateAsync(db, r.SiteId, now, ct);
                var key = LockoutDedupeKeys.OpenAtCompletion(r.Id, day);
                var to = await LockoutNotices.RecipientsAsync(db, services, r.SiteId, now, ct);
                var data = new Dictionary<string, string>
                {
                    ["subject"] = "A lockout record is open on a finished work order",
                    ["body"] = $"The lockout record on {r.Number} is still open while the work order is {r.Status}. Close it once every device is removed and the release is recorded.",
                    ["link"] = $"/safety/lockout/{r.Id}",
                };
                var fresh = await LockoutNotices.SendAsync(db, services, LockoutValues.OpenAtCompletionType, to, data, r.Id, key, ct);
                if (fresh == 0) return false;
                await audit.WriteAsync(new AuditEntry(LockoutEvents.OpenAtCompletion, PackRecordEntityTypes.Record, r.Id, null,
                    new { pack_record_id = r.Id, work_order_id = r.WorkOrderId, work_order_status = r.Status, site_local_date = day, dedupe_key = key, recipients = fresh }, null,
                    SiteId: r.SiteId), ct);
                return true;
            }, ct);
            if (ok is true) alerted++;
            else if (ok is null) failed++;
        }

        if (alerted + failed > 0) log.LogInformation("Open lockout alerts: {Alerted} sent, {Failed} failed", alerted, failed);
        return new Result(alerted, failed);
    }

    /// <summary>
    /// SAF-42 / S16: per site, the shift end of the site-local day from the site calendar (none: no alert); an open record opened before it with no
    /// current responsible alerts once per shift end.
    /// </summary>
    public async Task<Result> ShiftEndAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var rows = await (from p in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                          where t.Code == LockoutValues.RecordType && p.ClosedAt == null
                          orderby p.CreatedAt, p.Id
                          select new { p.Id, p.SiteId, p.CreatedAt }).ToListAsync(ct);
        int alerted = 0, failed = 0;
        foreach (var site in rows.GroupBy(r => r.SiteId))
        {
            var calendar = await calendars.ForSiteAsync(site.Key, ct);
            if (calendar is null) continue;
            var day = Wrenchwell.Packs.Contracts.LayoutVersionResolver.LocalDate(now, calendar.TimeZone);
            if (LockoutShiftRules.ShiftEndUtc(day, LockoutCalendar.PeriodsOf(calendar, day), calendar.TimeZone) is not { } end) continue;
            var ids = site.Select(r => r.Id).ToList();
            var current = (await db.Set<PackRecordEntry>().AsNoTracking()
                    .Where(e => ids.Contains(e.PackRecordId) && e.EntryKind == LockoutValues.Responsible && e.Status == LockoutValues.Current).Select(e => new { e.PackRecordId, e.Fields })
                    .ToListAsync(ct))
                .Where(e => PackRecordFields.Read(e.Fields).GetValueOrDefault("code") == LockoutRoles.Responsible).Select(e => e.PackRecordId).ToHashSet();
            foreach (var r in site)
            {
                if (!LockoutShiftRules.AlertDue(now, end, r.CreatedAt, current.Contains(r.Id))) continue;
                var ok = await InSavepointAsync(r.Id, async () =>
                {
                    var key = LockoutDedupeKeys.NoResponsible(r.Id, end);
                    var to = await LockoutNotices.RecipientsAsync(db, services, r.SiteId, now, ct);
                    var data = new Dictionary<string, string>
                    {
                        ["subject"] = "A lockout record has no responsible person at the shift end",
                        ["body"] = "A lockout record is open past the shift end with no responsible authorized employee named. Name one or record the handover.",
                        ["link"] = $"/safety/lockout/{r.Id}",
                    };
                    var fresh = await LockoutNotices.SendAsync(db, services, LockoutValues.NoResponsibleType, to, data, r.Id, key, ct);
                    if (fresh == 0) return false;
                    await audit.WriteAsync(new AuditEntry(LockoutEvents.ShiftEndAlerted, PackRecordEntityTypes.Record, r.Id, null,
                        new { pack_record_id = r.Id, shift_end_at = end, site_local_date = day, dedupe_key = key, recipients = fresh }, null, SiteId: r.SiteId), ct);
                    return true;
                }, ct);
                if (ok is true) alerted++;
                else if (ok is null) failed++;
            }
        }

        if (alerted + failed > 0) log.LogInformation("Lockout shift-end alerts: {Alerted} sent, {Failed} failed", alerted, failed);
        return new Result(alerted, failed);
    }

    /// <summary>One record's work in its own savepoint: true sent, false nothing new, null failed (rolled back; retried next cycle).</summary>
    private async Task<bool?> InSavepointAsync(Guid recordId, Func<Task<bool>> work, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
        try
        {
            var sent = await work();
            if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            return sent;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
            db.ChangeTracker.Clear();
            // Run 12 review fix K3 (fixitems_r5c 3, ruling F1035, supersedes the logging half of F882): the record id, the exception type name and
            // the SqlState only - never the exception object or its message (a PostgresException Detail can carry record values)
            log.LogError("Lockout sweep failed for record {RecordId}: {ErrorType} {SqlState}", recordId, ex.GetType().Name,
                (ex as Npgsql.PostgresException)?.SqlState ?? (ex.InnerException as Npgsql.PostgresException)?.SqlState ?? string.Empty);
            return null;
        }
    }
}
