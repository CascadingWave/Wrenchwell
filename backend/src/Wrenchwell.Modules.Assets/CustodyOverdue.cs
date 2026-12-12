using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// fn-ast-custody-overdue (spec section 7), one organization per call, inside its tenant scope, with the injected clock.
/// T3: an open record past its due-back is flagged once (one audit event, custody_overdue to the holder and the person
/// who checked it out, custody_overdue_escalation to custody.administer holders at the site). Then: one more escalation
/// when the record has been overdue longer than custody.overdue_escalation_hours, and a reminder to the holder once per
/// calendar day of the site's time zone. Idempotent through the bookkeeping columns; one failing record does not stop
/// the others. A deactivated holder: notices go to the person who checked it out and to the managers.
/// </summary>
public sealed class CustodyOverdue(AppDbContext db, IAuditWriter audit, IAccessEvaluator evaluator, RuleLookup rules, INotifier notifier, IClock clock, ILogger<CustodyOverdue> log)
{
    public sealed record Result(int Flagged, int Escalated, int Reminded, int Failed);

    public async Task<Result> RunAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var escalationHours = await CustodyRules.EscalationHoursAsync(rules, ct);
        var reminders = await rules.BoolAsync(CustodyRules.Set, CustodyRules.ReminderEnabled, ct);
        var openIds = await db.Set<CustodyRecord>().Where(r => r.Status == CustodyStatuses.Out && r.DueBackAt < now).OrderBy(r => r.DueBackAt).Select(r => r.Id).ToListAsync(ct);
        int flagged = 0, escalated = 0, reminded = 0, failed = 0;
        foreach (var id in openIds)
        {
            // CSE-R2-07: one savepoint per record, so a failure (database or notifier) undoes only this record's flag, audit
            // and notices; the others in the same cycle still go through, and this one is retried next cycle
            var tx = db.Database.CurrentTransaction;
            if (tx is not null) await tx.CreateSavepointAsync("custody_overdue", ct);
            try
            {
                var r = await db.Set<CustodyRecord>().SingleAsync(x => x.Id == id, ct);
                var facts = await (from a in db.Set<Asset>()
                                   join s in db.Set<Site>() on r.SiteId equals s.Id
                                   where a.Id == r.AssetId
                                   select new { a.ShortCode, a.Name, s.TimeZone }).SingleAsync(ct);
                var holder = await db.Set<AppUser>().Where(u => u.Id == r.HolderUserId).Select(u => new { u.FullName, u.Status }).SingleAsync(ct);
                var today = SiteDate(now, facts.TimeZone);
                var days = Math.Max(0, (int)Math.Floor((now - r.DueBackAt).TotalDays));
                var data = new Dictionary<string, string>
                {
                    ["asset"] = facts.ShortCode, ["asset_name"] = facts.Name, ["due"] = CustodyService.Local(r.DueBackAt, facts.TimeZone), ["days"] = days.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["holder"] = holder.FullName, ["link"] = $"/assets/custody/{r.Id}/check-in",
                };
                var holderActive = holder.Status == "active";
                if (r.OverdueFlaggedAt is null)
                {
                    var to = new List<Guid> { r.CheckedOutBy };
                    if (holderActive) to.Add(r.HolderUserId);
                    await notifier.NotifyAsync(new NotifyRequest("custody_overdue", to.Distinct().ToList(), data, CustodyService.RecordType, r.Id, $"custody_overdue:{r.Id}:flag:{now.ToUnixTimeMilliseconds()}"), ct);
                    await EscalateAsync(r, data, $"flag:{now.ToUnixTimeMilliseconds()}", ct);
                    r.OverdueFlaggedAt = now;
                    r.EscalatedAt = now;
                    r.LastOverdueNoticeOn = today;
                    await db.SaveChangesAsync(ct);
                    await audit.WriteAsync(new AuditEntry("assets.custody.overdue_flagged", CustodyService.RecordType, r.Id, new { overdue = false },
                        new { record_id = r.Id, asset_id = r.AssetId, asset_short_code = facts.ShortCode, holder_id = r.HolderUserId, site_id = r.SiteId, due_back_at = r.DueBackAt, days_overdue = days },
                        SiteId: r.SiteId), ct);
                    flagged++;
                    if (tx is not null) await tx.ReleaseSavepointAsync("custody_overdue", ct);
                    continue;
                }

                if (r.EscalatedAt is { } e && e == r.OverdueFlaggedAt && now - r.OverdueFlaggedAt.Value >= TimeSpan.FromHours(escalationHours))
                {
                    r.EscalatedAt = now; // the one repeat escalation
                    await db.SaveChangesAsync(ct);
                    await EscalateAsync(r, data, $"repeat:{r.OverdueFlaggedAt!.Value.ToUnixTimeMilliseconds()}", ct);
                    escalated++;
                }

                if (reminders && r.LastOverdueNoticeOn != today)
                {
                    r.LastOverdueNoticeOn = today;
                    await db.SaveChangesAsync(ct);
                    var to = holderActive ? r.HolderUserId : r.CheckedOutBy;
                    await notifier.NotifyAsync(new NotifyRequest("custody_overdue", [to], data, CustodyService.RecordType, r.Id, $"custody_overdue:{r.Id}:{today:yyyy-MM-dd}"), ct);
                    reminded++;
                }

                if (tx is not null) await tx.ReleaseSavepointAsync("custody_overdue", ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                if (tx is not null) await tx.RollbackToSavepointAsync("custody_overdue", CancellationToken.None);
                db.ChangeTracker.Clear(); // the next record is loaded fresh
                log.LogError(ex, "Custody overdue processing failed for record {RecordId}", id);
            }
        }

        return new Result(flagged, escalated, reminded, failed);
    }

    private readonly Dictionary<Guid, IReadOnlyList<Guid>> _managers = [];

    private async Task EscalateAsync(CustodyRecord r, Dictionary<string, string> data, string round, CancellationToken ct)
    {
        // CR-10: the managers of a site are looked up once per run, not once per record
        if (!_managers.TryGetValue(r.SiteId, out var managers)) _managers[r.SiteId] = managers = await ManagersAsync(r.SiteId, ct);
        if (managers.Count == 0) return;
        await notifier.NotifyAsync(new NotifyRequest("custody_overdue_escalation", managers, data, CustodyService.RecordType, r.Id, $"custody_overdue_escalation:{r.Id}:{round}"), ct);
    }

    /// <summary>Supervisors are holders of custody.administer at the site (D12: no reports-to field exists).</summary>
    private async Task<IReadOnlyList<Guid>> ManagersAsync(Guid siteId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var candidates = await (from ra in db.Set<RoleAssignment>()
                                join rp in db.Set<RolePermission>() on ra.RoleId equals rp.RoleId
                                join p in db.Set<Permission>() on rp.PermissionId equals p.Id
                                join u in db.Set<AppUser>() on ra.UserId equals u.Id
                                where p.Area == Areas.Custody && p.Action == Actions.Administer && u.Status == "active" && u.Id != SystemActor.Id
                                      && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                      && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                                select u.Id).Distinct().ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var userId in candidates)
        {
            if ((await evaluator.ForUserAsync(userId, null, ct)).HasForSite(Areas.Custody, Actions.Administer, siteId)) result.Add(userId);
        }

        return result;
    }

    private static DateOnly SiteDate(DateTimeOffset at, string timeZone)
    {
        try
        {
            return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, TimeZoneInfo.FindSystemTimeZoneById(timeZone)).DateTime);
        }
        catch (TimeZoneNotFoundException)
        {
            return DateOnly.FromDateTime(at.UtcDateTime);
        }
    }
}
