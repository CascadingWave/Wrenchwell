using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R1 (REF-03, RR14; spec R1 4.1): the daily admin notice of open provisional clocks: one in-app notification per recipient (an active
/// person holding refrigerant.approve at the site) per site-local day while open provisional clocks exist at a site where the pack is on.
/// Idempotent by (site, local date, recipient) through the notification dedupe key; notifies only, never changes a clock; no audit row.
/// </summary>
public sealed class RefrigerantProvisionalDigest(AppDbContext db, IProvisionalClockPort port, RefrigerantAccess refrigerant, IAccessEvaluator access, INotifier notifier, IClock clock)
{
    public const string NotificationType = "refrigerant_provisional_daily";
    private const int RecipientScanMax = 2000;

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var open = await port.ListOpenAsync(await refrigerant.ActiveSitesAsync(null, ct), ct); // R1-nit: pack-on sites before the port's page
        var sent = 0;
        foreach (var site in open.GroupBy(c => c.SiteId))
        {
            if (!await refrigerant.PackActiveAsync(site.Key, ct)) continue;
            var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == site.Key).Select(s => s.TimeZone).SingleAsync(ct);
            var today = SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone);
            var users = await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active").OrderBy(u => u.Id).Select(u => u.Id).Take(RecipientScanMax).ToListAsync(ct);
            var recipients = new List<Guid>();
            foreach (var u in users)
                if ((await access.ForUserAsync(u, null, ct)).HasForSite(Areas.Refrigerant, Actions.Approve, site.Key)) recipients.Add(u);
            if (recipients.Count == 0) continue;
            var r = await notifier.NotifyAsync(new NotifyRequest(NotificationType, recipients,
                new Dictionary<string, string> { ["count"] = site.Count().ToString(System.Globalization.CultureInfo.InvariantCulture), ["date"] = today.ToString("yyyy-MM-dd") },
                null, null, $"refrigerant_provisional:{site.Key:N}:{today:yyyyMMdd}"), ct);
            sent += r.Recipients.Count(x => x.EmailOutcome != "duplicate");
        }

        return sent;
    }
}
