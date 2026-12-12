using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using RV = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantValues;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R2 (REF-11; spec R2 3.3, 4): the daily contractor-documentation reminder: a contractor entry at a site where the pack is on, whose
/// linked work order closed at least N site-local days ago (setting refrigerant.contractor_documentation_days; 0 switches it off) and which
/// has no documentation yet, is notified once to the site's refrigerant administrators (dedupe key per transaction) and audited once. A job
/// (never a rule or AI); it never changes a record.
/// </summary>
public sealed class ContractorDocumentationReminders(AppDbContext db, RefrigerantAccess refrigerant, IAccessEvaluator access, INotifier notifier, IAuditWriter audit, IClock clock,
    Microsoft.Extensions.Logging.ILogger<ContractorDocumentationReminders> log)
{
    public const string DaysSetting = "refrigerant.contractor_documentation_days";
    public const string NotificationType = "refrigerant_contractor_documentation_overdue";
    private const int PageSize = 500; // Run 13b R4 (FX13b-6): keyset pages of 500
    private const int PageBound = 100; // and an absolute bound of 100 pages (50,000 rows), warned when hit
    public const string DedupePrefix = "refrigerant.contractor_doc:";

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var sent = 0;
        var administrators = new Dictionary<Guid, List<Guid>>(); // R2-3: the site's refrigerant administrators, resolved once per site
        DateTimeOffset? afterAt = null;
        Guid afterId = Guid.Empty;
        for (var page = 0; ; page++)
        {
            if (page >= PageBound)
            {
                log.LogWarning("Contractor documentation sweep stopped at its bound of {Pages} pages; the rest is read by the next run", PageBound);
                break;
            }

            var q = from t in db.Set<RefrigerantTransaction>().AsNoTracking()
                    join w in db.Set<WorkOrder>().AsNoTracking() on t.WorkOrderId equals w.Id
                    where t.Source == RV.SourceContractor && t.ReversesId == null && w.LastClosedAt != null
                          && !db.Set<RefrigerantTransactionAddendum>().Any(a => a.TransactionId == t.Id && a.Kind == ContractorDocumentationService.KindDocumentation)
                          // Run 14 review fix R2-3: a row already reminded is left out of the page (its notification carries the dedupe key)
                          && !db.Set<Notification>().Any(n => n.DedupeKey != null && n.DedupeKey.StartsWith(DedupePrefix + t.Id.ToString().Replace("-", "")))
                    select new { t.Id, t.SiteId, t.ApplianceAssetId, t.SiteTimeZone, t.CreatedAt, Closed = w.LastClosedAt!.Value };
            if (afterAt is { } at) q = q.Where(r => r.CreatedAt > at || (r.CreatedAt == at && r.Id.CompareTo(afterId) > 0));
            var rows = await q.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Take(PageSize).ToListAsync(ct);
            if (rows.Count == 0) break;
            afterAt = rows[^1].CreatedAt;
            afterId = rows[^1].Id;
            sent += await PageAsync(rows.Select(r => (r.Id, r.SiteId, r.SiteTimeZone, r.Closed)).ToList(), administrators, now, ct);
            if (rows.Count < PageSize) break;
        }

        return sent;
    }

    private async Task<int> PageAsync(List<(Guid Id, Guid SiteId, string SiteTimeZone, DateTimeOffset Closed)> rows, Dictionary<Guid, List<Guid>> administrators, DateTimeOffset now,
        CancellationToken ct)
    {
        var sent = 0;
        foreach (var r in rows)
        {
            if (!await refrigerant.PackActiveAsync(r.SiteId, ct)) continue;
            var days = (await PackSettingReads.NowAsync(db, refrigerant.Pack.PackCode, r.SiteId, DaysSetting, now, ct)).Int ?? 0;
            if (days <= 0) continue;
            var closedLocal = SiteDateMath.ToSiteLocalDate(r.Closed, r.SiteTimeZone);
            if (SiteDateMath.ToSiteLocalDate(now, r.SiteTimeZone).DayNumber - closedLocal.DayNumber < days) continue;
            var dedupe = $"{DedupePrefix}{r.Id:N}";
            if (await db.Set<Notification>().AsNoTracking().AnyAsync(n => n.DedupeKey != null && n.DedupeKey.StartsWith(dedupe), ct)) continue;
            if (!administrators.TryGetValue(r.SiteId, out var recipients))
            {
                recipients = [];
                // FX13b-6: the active people are paged by keyset too (no single window)
                Guid? afterUser = null;
                for (var page = 0; page < PageBound; page++)
                {
                    var users = await db.Set<AppUser>().AsNoTracking().Where(x => x.Status == "active" && (afterUser == null || x.Id.CompareTo(afterUser.Value) > 0))
                        .OrderBy(x => x.Id).Select(x => x.Id).Take(PageSize).ToListAsync(ct);
                    foreach (var u in users)
                        if ((await access.ForUserAsync(u, null, ct)).HasForSite(Areas.Refrigerant, Actions.Administer, r.SiteId)) recipients.Add(u);
                    if (users.Count < PageSize) break;
                    afterUser = users[^1];
                }

                administrators[r.SiteId] = recipients;
            }

            if (recipients.Count == 0) continue;
            await notifier.NotifyAsync(new NotifyRequest(NotificationType, recipients, new Dictionary<string, string> { ["closed_on"] = closedLocal.ToString("yyyy-MM-dd") },
                RefrigerantEntityTypes.Transaction, r.Id, dedupe), ct);
            await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.ContractorReminded, RefrigerantEntityTypes.Transaction, r.Id, null,
                new { transaction_id = r.Id, closed_on = closedLocal, days, recipients = recipients.Count }, null, SiteId: r.SiteId), ct);
            sent++;
        }

        return sent;
    }
}
