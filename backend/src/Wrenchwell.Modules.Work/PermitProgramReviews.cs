using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 12 R2c PermitProgramReviewJobs work (SAF-49 AC4, spec R2 section 3.4; Addendum S18; forks F544, F684): one organization per call, as
/// the system job, on the database clock. A permit of a template with program_review_months whose review is due by its site's date (the first
/// review link of a problem permit plus the months, else its issue plus the months) and that no CLOSED permit_program_review record links is
/// claimed once in app.reminder_log (item permit_program_review, the permit). Per site and day, when any permit was newly claimed, ONE notice
/// permit_program_review_due goes to the site's Safety Coordinator role-template holders and one workorders.permit.review_reminder_sent is
/// written; a second sweep the same day claims nothing and sends nothing. The system creates no record (F684, S27).
/// </summary>
public sealed class PermitProgramReviews(AppDbContext db, IAuditWriter audit, WorkOrderNotices notices, PermitBoardService board, ILogger<PermitProgramReviews> log)
{
    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var now = await DbClock.NowAsync(db, ct);
        var facts = (await board.ReviewFactsAsync(null, null, ct)).Where(f => f.Closed is null && f.Permit.EnteredBy != SystemActor.Id).ToList();
        if (facts.Count == 0) return 0;
        var todays = await R5Reads.LocalDatesAsync(db, [.. facts.Select(f => f.Site).Distinct()], now, ct);
        var sent = 0;
        foreach (var group in facts.Where(f => f.Due <= todays[f.Site]).GroupBy(f => f.Site))
        {
            var site = group.Key;
            var today = todays[site];
            var me = SystemActor.Id;
            // Run 12 RF (r2 item 3): nobody holds the Safety Coordinator role at the site: claim nothing, so a later sweep (the same day too)
            // reminds the coordinator assigned meanwhile (a claim made now would be suppressed for good)
            var coordinators = await CoordinatorsAsync(site, ct);
            if (coordinators.Count == 0) continue;
            var claimedPermits = new List<Guid>();
            var claimRows = new List<Guid>();
            foreach (var f in group.OrderBy(f => f.Due).ThenBy(f => f.Permit.Id))
            {
                var id = Ids.New();
                var claimed = await db.Database.SqlQuery<Guid>($"""
                    INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
                    VALUES ({org}, {id}, {PermitR2cValues.ReviewItemType}, {f.Permit.Id}, {PermitR2cValues.ReviewThreshold}, {f.Due}, {f.Permit.EnteredBy}, {site}, {today}, 'immediate', {now}, {me}, {me})
                    ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
                    RETURNING id AS "Value"
                    """).ToListAsync(ct);
                if (claimed.Count == 0) continue;
                claimedPermits.Add(f.Permit.Id);
                claimRows.Add(claimed[0]);
            }

            if (claimedPermits.Count == 0) continue;
            var dedupe = $"{PermitR12NoticeTypes.ProgramReviewDue}:{site:N}:{today.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}";
            var result = await notices.RegisteredNoticeAsync(PermitR12NoticeTypes.ProgramReviewDue, coordinators,
                new Dictionary<string, string> { ["count"] = claimedPermits.Count.ToString(CultureInfo.InvariantCulture), ["link"] = "/permits/review" }, "site", site, dedupe, ct);
            var fresh = result?.Recipients.Where(r => r.EmailOutcome != "duplicate").ToList() ?? [];
            var rows = await db.Set<ReminderLog>().Where(x => claimRows.Contains(x.Id)).ToListAsync(ct);
            foreach (var row in rows)
            {
                row.State = fresh.Count > 0 ? "sent" : "suppressed";
                row.SentAt = fresh.Count > 0 ? now : null;
                row.NotificationId = fresh.FirstOrDefault()?.NotificationId;
            }

            await db.SaveChangesAsync(ct);
            if (fresh.Count == 0) continue; // the site's notice of the day was already sent: one notice per site per day
            await audit.WriteAsync(new AuditEntry(PermitR12Events.ReviewReminderSent, SignatureEntityTypes.Permit, claimedPermits[0], null,
                new { site_id = site, local_day = today, permit_ids = claimedPermits, permits = claimedPermits.Count, recipients = fresh.Count }, null, SiteId: site), ct);
            sent++;
        }

        if (sent > 0) log.LogInformation("Permit program review reminders: {Count} site notice(s) sent", sent);
        return sent;
    }

    /// <summary>The active users holding a role made from the Safety Coordinator role template, assigned at the site (F669 pattern).</summary>
    private async Task<List<Guid>> CoordinatorsAsync(Guid site, CancellationToken ct) =>
        await (from r in db.Set<Role>().AsNoTracking()
               join a in db.Set<RoleAssignment>().AsNoTracking() on r.Id equals a.RoleId
               join u in db.Set<AppUser>().AsNoTracking() on a.UserId equals u.Id
               join sc in db.Set<SiteScope>().AsNoTracking() on a.SiteScopeId equals sc.Id
               where r.TemplateCode == PermitR2cValues.ReviewAudienceRoleTemplate && r.Status == "active" && u.Status == "active" && a.EffectiveTo == null
                     && (sc.AppliesToAll || db.Set<SiteScopeSite>().Any(x => x.SiteScopeId == sc.Id && x.SiteId == site))
               select u.Id).Distinct().ToListAsync(ct);
}
