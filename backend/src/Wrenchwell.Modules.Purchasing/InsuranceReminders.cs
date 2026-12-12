using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// Vendor insurance reminders (INV-22, VN5; spec 4.3 and 18.4) on the claim-send-record pattern of the one PMS-22 reminder service:
/// for the deciding (newest live) certificate of each ACTIVE vendor, the most urgent crossed lead day of purchasing.vendor
/// insurance_reminder_days ("ins-cert-N") and, once expired, "ins-cert-expired" are claimed in app.reminder_log (item type
/// vendor_insurance_certificate, dedupe certificate + threshold + expiry date + recipient) BEFORE the notice is sent. Recipients are
/// active holders of purchasing.administer or purchasing.edit at ALL sites. A certificate is organization-wide but reminder_log.site_id
/// is NOT NULL: the row names the organization's first site (lowest id), whose time zone also decides "today" (the recipients hold
/// the verb at every site, so any site is one they may act at). The first expiry writes purchasing.vendor.insurance_expired once per
/// certificate. Addresses and message text never reach a log or an audit payload. Called once per organization by the reminder job.
/// </summary>
public sealed class InsuranceReminders(AppDbContext db, PurchasingNotices notices, PurchasingRuleValues rules, INotifier notifier, IAuditWriter audit, IClock clock,
    ILogger<InsuranceReminders> log)
{
    public const string ItemType = "vendor_insurance_certificate";
    private const string ThresholdPrefix = "ins-cert-";
    private const string ThresholdExpired = "ins-cert-expired";

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var anchor = await db.Set<Site>().AsNoTracking().OrderBy(s => s.Id).Select(s => new { s.Id, s.TimeZone }).FirstOrDefaultAsync(ct);
        if (anchor is null) return 0;
        var today = SiteDateMath.Today(clock, anchor.TimeZone);
        var leadDays = await rules.IntListAsync(PurchasingRules.VendorSet, PurchasingRules.InsuranceReminderDays, ct);
        var certs = await (from c in db.Set<VendorInsuranceCertificate>().AsNoTracking()
                           join v in db.Set<Vendor>() on c.VendorId equals v.Id
                           where c.SupersededAt == null && v.Status == VendorStates.Active
                           select new { c.Id, c.VendorId, c.ExpiresOn, VendorName = v.Name }).ToListAsync(ct);
        var deciding = certs.GroupBy(c => c.VendorId).Select(g => g.OrderByDescending(c => c.ExpiresOn).ThenByDescending(c => c.Id).First()).ToList();
        if (deciding.Count == 0) return 0;
        var recipients = await notices.AllSiteHoldersAsync([Actions.Administer, Actions.Edit], ct);
        var sent = 0;
        foreach (var c in deciding)
        {
            var left = SiteDateMath.DaysBetween(today, c.ExpiresOn);
            var threshold = Threshold(left, leadDays);
            if (threshold is null) continue;
            if (left < 0) await ExpiredOnceAsync(c.Id, c.VendorId, c.ExpiresOn, ct);
            foreach (var u in recipients)
            {
                if (await ClaimAsync(org, c.Id, threshold, c.ExpiresOn, u, anchor.Id, today, ct) is not { } rowId) continue;
                await SendAsync(rowId, u, c.Id, c.VendorId, c.VendorName, c.ExpiresOn, threshold, left, ct);
                sent++;
            }
        }

        log.LogInformation("Insurance reminder run for organization {OrgId}: {Certificates} certificates, {Sent} notices", org, deciding.Count, sent);
        return sent;
    }

    /// <summary>The most urgent crossed lead day ("ins-cert-N"), "ins-cert-expired" after the expiry date, or null when none is crossed.</summary>
    [RuleGoverned]
    private static string? Threshold(int daysLeft, IReadOnlyList<int> leadDays)
    {
        if (daysLeft < 0) return ThresholdExpired;
        var crossed = leadDays.Where(d => daysLeft <= d).ToList();
        return crossed.Count == 0 ? null : ThresholdPrefix + crossed.Min().ToString(CultureInfo.InvariantCulture);
    }

    private async Task ExpiredOnceAsync(Guid certificateId, Guid vendorId, DateOnly expiresOn, CancellationToken ct)
    {
        if (await db.Set<AuditEvent>().AsNoTracking().AnyAsync(e => e.Action == PurchasingEvents.VendorInsuranceExpired && e.EntityId == certificateId, ct)) return;
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.VendorInsuranceExpired, PurchasingEntityTypes.InsuranceCertificate, certificateId, null,
            new { vendorId, certificateId, expiresOn }), ct);
    }

    private async Task<Guid?> ClaimAsync(Guid org, Guid certificateId, string threshold, DateOnly due, Guid recipient, Guid siteId, DateOnly localDay, CancellationToken ct)
    {
        var id = Ids.New();
        var now = clock.UtcNow;
        var me = SystemActor.Id;
        var inserted = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
            VALUES ({org}, {id}, {ItemType}, {certificateId}, {threshold}, {due}, {recipient}, {siteId}, {localDay}, 'immediate', {now}, {me}, {me})
            ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        return inserted.Count > 0 ? inserted[0] : null;
    }

    private async Task SendAsync(Guid rowId, Guid recipient, Guid certificateId, Guid vendorId, string vendorName, DateOnly expiresOn, string threshold, int daysLeft,
        CancellationToken ct)
    {
        var day = expiresOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var data = new Dictionary<string, string>
        {
            ["vendor"] = vendorName, ["date"] = day, ["status"] = daysLeft < 0 ? "expired" : $"expires in {daysLeft.ToString(CultureInfo.InvariantCulture)} day(s)",
            ["link"] = $"/purchasing/vendors/{vendorId}",
        };
        var result = await notifier.NotifyAsync(new NotifyRequest(PurchasingNotificationTypes.InsuranceExpiring, [recipient], data, PurchasingEntityTypes.Vendor, vendorId,
            $"{PurchasingNotificationTypes.InsuranceExpiring}:{certificateId:N}:{threshold}:{day}"), ct);
        await db.SaveChangesAsync(ct);
        var row = await db.Set<ReminderLog>().SingleAsync(x => x.Id == rowId, ct);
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
