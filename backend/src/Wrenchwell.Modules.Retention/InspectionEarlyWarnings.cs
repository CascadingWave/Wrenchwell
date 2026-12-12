using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R3 (SAF-25-AC2, SAF-27-AC4; Functional Spec Safety R3 sections 3.1, 4 InspectionEarlyWarningJob; Addendum S11, S12; fork F739, QA
/// A15, A23): the subject-aware reminders of the procedure inspection clocks (review tasks whose due clock is the clock template
/// safety.proc_inspection; the generic reminder source reads work-order clocks only). One organization per call, as the system job, on the
/// site's calendar. For each open inspection task: at the most urgent warn lead crossed (the clock version's warn_lead_days) the site's Safety
/// Coordinators get inspection_due once per lead; when nobody is eligible to inspect the procedure that day (S12 set and the inspector
/// qualification) the coordinators get no_eligible_inspector and records.inspection.no_eligible_inspector is written, once per task and lead;
/// from the first day after the due date they get inspection_overdue once per due date. The claim in app.reminder_log (ON CONFLICT DO
/// NOTHING) makes a second run, a restart or a second worker send nothing twice. Nobody holding the coordinator role at the site: nothing is
/// claimed, so a coordinator assigned later is still told (the R2 pattern).
/// </summary>
public sealed class InspectionEarlyWarnings(AppDbContext db, IAuditWriter audit, IClock clock, INotifier notifier, InspectionEligibilityService eligibility,
    ILogger<InspectionEarlyWarnings> log)
{
    public const string NoticeDue = "inspection_due";
    public const string NoticeOverdue = "inspection_overdue";
    public const string NoticeNoEligible = "no_eligible_inspector";
    private const string ItemClock = "clock";
    private const string ItemNoEligible = "no_eligible_inspector";

    public sealed record Result(int Tasks, int DueNotices, int OverdueNotices, int NoEligible);

    public async Task<Result> RunAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var tasks = await (from t in db.Set<ReviewTask>().AsNoTracking()
                           join tt in db.Set<ReviewTaskTemplate>().AsNoTracking() on t.TemplateId equals tt.Id
                           join k in db.Set<WorkOrderClock>().AsNoTracking() on t.ClockId equals (Guid?)k.Id
                           join v in db.Set<ClockTemplateVersion>().AsNoTracking() on k.ClockTemplateVersionId equals (Guid?)v.Id
                           where t.State == "open" && tt.ClockTemplateCode == InspectionR12Values.ClockTemplate && k.DueLocalDate != null && t.SubjectId != null
                           select new { t.Id, t.SiteId, t.SubjectId, Due = k.DueLocalDate!.Value, k.SiteTzId, ClockId = k.Id, v.WarnLeadDays, tt.AssigneeRoleTemplate })
            .ToListAsync(ct);
        int due = 0, overdue = 0, none = 0;
        foreach (var t in tasks)
        {
            var zone = t.SiteTzId ?? await eligibility.ZoneAsync(t.SiteId, ct);
            var today = SiteDateMath.Today(clock, zone);
            var coordinators = await CoordinatorsAsync(t.AssigneeRoleTemplate ?? InspectionR12Values.CoordinatorTemplate, t.SiteId, ct);
            if (coordinators.Count == 0) continue;
            var header = await db.Set<PackRecord>().AsNoTracking().Where(p => p.Id == t.SubjectId).Select(p => new { p.Id, p.Fields }).SingleOrDefaultAsync(ct);
            var link = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == t.SubjectId && l.LinkKind == Run12SafetyValues.LinkDocumentRevision)
                .Select(l => l.TargetId).FirstOrDefaultAsync(ct);
            var doc = await db.Set<DocumentRevision>().AsNoTracking().Where(r => r.Id == link).Select(r => (Guid?)r.DocumentId).SingleOrDefaultAsync(ct);
            var identifier = doc is { } d ? (await R12Procedures.IdentifiersAsync(db, [d], ct)).GetValueOrDefault(d) : null;
            identifier ??= header is null ? null : PackRecordFields.Read(header.Fields).GetValueOrDefault("identifier");
            var data = new Dictionary<string, string>
            {
                ["procedure"] = identifier ?? string.Empty, ["due"] = t.Due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["zone"] = zone, ["link"] = $"/reviews/{t.Id}",
                ["count"] = "1",
            };
            if (today > t.Due)
            {
                if (await ClaimAsync(org, ItemClock, t.ClockId, "inspection-overdue", t.Due, coordinators, t.SiteId, today, ct) is { Count: > 0 } claimed
                    && await NotifyAsync(NoticeOverdue, claimed, data, t.Id, $"{NoticeOverdue}:{t.Id:N}:{t.Due:yyyyMMdd}", ct))
                    overdue++;
                continue;
            }

            var left = t.Due.DayNumber - today.DayNumber;
            var crossed = t.WarnLeadDays.Where(w => left <= w).ToList();
            if (crossed.Count == 0) continue;
            var lead = crossed.Min();
            var threshold = "inspection-due-" + lead.ToString(CultureInfo.InvariantCulture);
            if (await ClaimAsync(org, ItemClock, t.ClockId, threshold, t.Due, coordinators, t.SiteId, today, ct) is { Count: > 0 } dueClaimed
                && await NotifyAsync(NoticeDue, dueClaimed, data, t.Id, $"{NoticeDue}:{t.Id:N}:{lead}", ct))
                due++;
            if (doc is not { } documentId) continue;
            var (eligible, _) = await eligibility.EligibleAsync(documentId, t.SiteId, today, ct);
            if (eligible.Count > 0) continue;
            var claimedNone = await ClaimAsync(org, ItemNoEligible, t.Id, "lead-" + lead.ToString(CultureInfo.InvariantCulture), t.Due, coordinators, t.SiteId, today, ct);
            if (claimedNone.Count == 0) continue; // this lead's warning was raised already
            await audit.WriteAsync(new AuditEntry(SafetyInspectionEvents.NoEligibleInspector, ReviewEntityTypes.Task, t.Id, null,
                new
                {
                    review_task_id = t.Id, document_id = documentId, procedure_identifier = identifier, due_local_date = t.Due, lead_days = lead, local_day = today,
                    recipients = claimedNone.Count,
                }, null, SiteId: t.SiteId), ct);
            await NotifyAsync(NoticeNoEligible, claimedNone, data, t.Id, $"{NoticeNoEligible}:{t.Id:N}:{lead}", ct);
            none++;
        }

        if (due + overdue + none > 0) log.LogInformation("Inspection warnings: {Due} due, {Overdue} overdue, {None} without an eligible inspector", due, overdue, none);
        return new Result(tasks.Count, due, overdue, none);
    }

    /// <summary>The recipients newly claimed for the item, threshold and due date (the reminder_log claim; a second run claims nothing).</summary>
    private async Task<List<Guid>> ClaimAsync(Guid org, string itemType, Guid itemId, string threshold, DateOnly due, IReadOnlyList<Guid> recipients, Guid site, DateOnly today,
        CancellationToken ct)
    {
        var claimed = new List<Guid>();
        var me = SystemActor.Id;
        var now = await DbClock.NowAsync(db, ct);
        foreach (var r in recipients)
        {
            var rows = await db.Database.SqlQuery<Guid>($"""
                INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
                VALUES ({org}, {Ids.New()}, {itemType}, {itemId}, {threshold}, {due}, {r}, {site}, {today}, 'immediate', {now}, {me}, {me})
                ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
                RETURNING id AS "Value"
                """).ToListAsync(ct);
            if (rows.Count > 0) claimed.Add(r);
        }

        return claimed;
    }

    private async Task<bool> NotifyAsync(string type, IReadOnlyCollection<Guid> to, Dictionary<string, string> data, Guid taskId, string dedupe, CancellationToken ct)
    {
        if (!await db.Set<NotificationType>().AsNoTracking().AnyAsync(t => t.Code == type, ct)) return false;
        await notifier.NotifyAsync(new NotifyRequest(type, [.. to], data, ReviewEntityTypes.Task, taskId, dedupe), ct);
        return true;
    }

    /// <summary>
    /// The active users holding a role made from the role template, assigned at the site, the assignment in force now (Run 12 RF D, fixitems_r3
    /// item 5: effective_from &lt;= now and effective_to null or after now, the ReviewTaskService predicate).
    /// </summary>
    private async Task<List<Guid>> CoordinatorsAsync(string template, Guid site, CancellationToken ct)
    {
        var now = clock.UtcNow;
        return await (from r in db.Set<Role>().AsNoTracking()
               join a in db.Set<RoleAssignment>().AsNoTracking() on r.Id equals a.RoleId
               join u in db.Set<AppUser>().AsNoTracking() on a.UserId equals u.Id
               join sc in db.Set<SiteScope>().AsNoTracking() on a.SiteScopeId equals sc.Id
               where r.TemplateCode == template && r.Status == "active" && u.Status == "active" && a.EffectiveFrom <= now && (a.EffectiveTo == null || a.EffectiveTo > now)
                     && (sc.AppliesToAll || db.Set<SiteScopeSite>().Any(x => x.SiteScopeId == sc.Id && x.SiteId == site))
               select u.Id).Distinct().OrderBy(u => u).ToListAsync(ct);
    }
}
