using System.Globalization;
using System.Text.Json.Nodes;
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
/// Run 12 R6 (SAF-07 AC3, design 3; Addendum S20; QA K-PPE3): an interval follow-up of a record layout (layout key follow_ups, an item with
/// interval_rule): when the record locks, ONE review task of <see cref="TargetCode"/> is opened on the record, due on the first date field of
/// <see cref="DueFromFields"/> that holds a date plus the organization's rule value <see cref="RuleSet"/>/<see cref="RuleKey"/> (calendar
/// months, site-local); no value set means no task and the record view says <see cref="NotSetText"/>. The value is never shipped (customer
/// policy). Data only: no record type, template or rule key in code.
/// </summary>
internal sealed record PackIntervalFollowUp(string Code, string TargetCode, IReadOnlyList<string> DueFromFields, string RuleSet, string RuleKey, string? ResultField,
    string? TriggerCode, string? ReasonTemplate, string? NotSetText)
{
    public const string SourcePrefix = "pack_follow_up:";

    /// <summary>The source reference of the task this follow-up opens on <paramref name="recordId"/> (idempotency key, F544 key format).</summary>
    public string SourceRef(Guid recordId) => SourcePrefix + PackFollowUpRules.Key(Code, recordId, null);

    public static IReadOnlyList<PackIntervalFollowUp> Of(JsonObject? layout)
    {
        if (layout?["follow_ups"] is not JsonArray items) return [];
        var list = new List<PackIntervalFollowUp>();
        foreach (var f in items.OfType<JsonObject>())
        {
            if (f["interval_rule"] is not JsonObject rule || (string?)f["code"] is not { } code || (string?)f["target_code"] is not { } target) continue;
            if ((string?)rule["rule_set"] is not { } set || (string?)rule["key"] is not { } key) continue;
            var from = f["due_from_fields"] is JsonArray a ? a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList() : [];
            list.Add(new PackIntervalFollowUp(code, target, from, set, key, (string?)f["result_field"], (string?)f["trigger_code"], (string?)f["reason_template"],
                (string?)f["not_set_text"]));
        }

        return list;
    }
}

/// <summary>
/// Run 12 R6 (SAF-07 AC3): the interval follow-ups of a record, run in the lock's transaction (<see cref="IPackRecordLifecycle.ClosedAsync"/>,
/// told by PackRecordService.LockAsync and by a status close). Each due follow-up opens one review task through <see cref="IReviewTaskEngine"/>
/// (idempotent by the source reference: a second close creates nothing) and writes one records.packfollowup.created (entity the record). An
/// unset rule value creates nothing (the record view carries the not-set text).
/// </summary>
public sealed class PackFollowUpService(AppDbContext db, IAuditWriter audit, IClock clock, RuleLookup rules, IReviewTaskEngine reviews, ILogger<PackFollowUpService> log)
    : IPackRecordLifecycle
{
    public async Task ClosedAsync(Guid packRecordId, CancellationToken ct = default)
    {
        var row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == packRecordId, ct);
        if (row?.LayoutVersion is not { } version) return;
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        var rulesOf = PackIntervalFollowUp.Of(PackRecordFields.Layout(type, version));
        if (rulesOf.Count == 0) return;
        var fields = PackRecordFields.Read(row.Fields);
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == row.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
        var today = SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone);
        foreach (var f in rulesOf)
        {
            var anchor = f.DueFromFields.Select(code => fields.GetValueOrDefault(code)).Select(Date).FirstOrDefault(d => d is not null);
            if (anchor is not { } from) continue;
            var value = await rules.TryGetAsync(f.RuleSet, f.RuleKey, today, ct);
            if (value?.Number is not { } number || number <= 0 || number != decimal.Truncate(number)) continue; // not set: no task (customer policy)
            var months = (int)number;
            var due = SiteDateMath.AddMonths(from, months);
            var reason = Reason(f.ReasonTemplate, months, value.Citation);
            var task = await reviews.CreateFollowUpTaskAsync(f.TargetCode, ReviewSubjectKinds.PackRecord, row.Id, row.SiteId, due, f.SourceRef(row.Id), f.TriggerCode, reason, ct);
            if (task is null) continue;
            await audit.WriteAsync(new AuditEntry(PackR6Events.PackFollowUpCreated, PackRecordEntityTypes.Record, row.Id, null,
                new
                {
                    pack_record_id = row.Id, record_type = type.Code, follow_up = f.Code, target_kind = "review_task", target_code = f.TargetCode, review_task_id = task,
                    due_local_date = due, rule_set = f.RuleSet, rule_key = f.RuleKey, rule_version = value.SetVersion, value = months, citation = value.Citation,
                }, null, SiteId: row.SiteId), ct);
            log.LogInformation("Pack record {RecordId} follow-up {FollowUp} opened review task {TaskId}", row.Id, f.Code, task);
        }
    }

    public Task FieldAmendedAsync(Guid packRecordId, string fieldCode, CancellationToken ct = default) => Task.CompletedTask;

    private static DateOnly? Date(string? s) =>
        DateOnly.TryParseExact(s?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static string? Reason(string? template, int months, string? citation)
    {
        if (template is null) return null;
        var text = template.Replace("{value}", months.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{citation}", citation ?? "none stated", StringComparison.Ordinal).Trim();
        return text.Length > 500 ? text[..500] : text;
    }
}

/// <summary>
/// Run 12 R6 (SAF-07 AC3): the lead reminders of the pack record follow-up tasks (a review task whose source reference is a pack follow-up and
/// that is due on a date, without a due clock). One organization per call, as the system job, on the site's calendar: at the most urgent warn
/// lead crossed (the template's clock template version warn_lead_days) the holders of the task's role template at the site are told once per
/// lead (the reminder_log claim, item pack_follow_up), the notice's subject being the pack record. Nothing is claimed when nobody holds the role.
/// Run 12 review fix J5 (fixitems_r6a 5): a task assigned to a role by id (a template naming AssigneeRoleId) reminds that role's holders at the site.
/// </summary>
public sealed class PackFollowUpReminders(AppDbContext db, IClock clock, INotifier notifier)
{
    private const string ItemType = "pack_follow_up";
    private const string NoticeType = "clock_warning";

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var prefix = PackIntervalFollowUp.SourcePrefix;
        var tasks = await (from t in db.Set<ReviewTask>().AsNoTracking()
                           join tt in db.Set<ReviewTaskTemplate>().AsNoTracking() on t.TemplateId equals tt.Id
                           where t.State == "open" && t.ClockId == null && t.DueOn != null && t.SubjectId != null && t.SourceEventRef != null
                                 && t.SourceEventRef.StartsWith(prefix)
                           select new { t.Id, t.SiteId, t.SubjectId, Due = t.DueOn!.Value, tt.Name, tt.ClockTemplateCode, t.AssigneeRoleTemplate, t.AssigneeRoleId }).ToListAsync(ct);
        var sent = 0;
        foreach (var t in tasks)
        {
            var leads = await (from c in db.Set<ClockTemplate>().AsNoTracking()
                               join v in db.Set<ClockTemplateVersion>().AsNoTracking() on c.Id equals v.TemplateId
                               where c.Code == t.ClockTemplateCode
                               orderby v.Version descending
                               select v.WarnLeadDays).FirstOrDefaultAsync(ct) ?? [];
            var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == t.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
            var today = SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone);
            if (today > t.Due) continue;
            var left = t.Due.DayNumber - today.DayNumber;
            var crossed = leads.Where(w => left <= w).ToList();
            if (crossed.Count == 0 || (t.AssigneeRoleTemplate is null && t.AssigneeRoleId is null)) continue;
            var lead = crossed.Min();
            var holders = await HoldersAsync(t.AssigneeRoleTemplate, t.AssigneeRoleId, t.SiteId, ct);
            var claimed = await ClaimAsync(org, t.Id, "lead-" + lead.ToString(CultureInfo.InvariantCulture), t.Due, holders, t.SiteId, today, ct);
            if (claimed.Count == 0) continue;
            var data = new Dictionary<string, string>
            {
                ["subject"] = "Review due soon", ["body"] = $"{t.Name}: due {t.Due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} ({zone})",
                ["link"] = $"/reviews/{t.Id}", ["count"] = "1",
            };
            await notifier.NotifyAsync(new NotifyRequest(NoticeType, claimed, data, PackRecordEntityTypes.Record, t.SubjectId, $"{ItemType}:{t.Id:N}:{lead}"), ct);
            sent++;
        }

        return sent;
    }

    /// <summary>The live holders at <paramref name="site"/> of the role template <paramref name="template"/> or of the role <paramref name="roleId"/>.</summary>
    private async Task<List<Guid>> HoldersAsync(string? template, Guid? roleId, Guid site, CancellationToken ct)
    {
        var now = clock.UtcNow;
        return await (from r in db.Set<Role>().AsNoTracking()
                      join a in db.Set<RoleAssignment>().AsNoTracking() on r.Id equals a.RoleId
                      join u in db.Set<AppUser>().AsNoTracking() on a.UserId equals u.Id
                      join sc in db.Set<SiteScope>().AsNoTracking() on a.SiteScopeId equals sc.Id
                      where ((template != null && r.TemplateCode == template) || (roleId != null && r.Id == roleId))
                            && r.Status == "active" && u.Status == "active" && a.EffectiveFrom <= now && (a.EffectiveTo == null || a.EffectiveTo > now)
                            && (sc.AppliesToAll || db.Set<SiteScopeSite>().Any(x => x.SiteScopeId == sc.Id && x.SiteId == site))
                      select u.Id).Distinct().OrderBy(u => u).ToListAsync(ct);
    }

    private async Task<List<Guid>> ClaimAsync(Guid org, Guid itemId, string threshold, DateOnly due, IReadOnlyList<Guid> recipients, Guid site, DateOnly today, CancellationToken ct)
    {
        var claimed = new List<Guid>();
        var me = SystemActor.Id;
        var now = await DbClock.NowAsync(db, ct);
        foreach (var r in recipients)
        {
            var rows = await db.Database.SqlQuery<Guid>($"""
                INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
                VALUES ({org}, {Ids.New()}, {ItemType}, {itemId}, {threshold}, {due}, {r}, {site}, {today}, 'immediate', {now}, {me}, {me})
                ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
                RETURNING id AS "Value"
                """).ToListAsync(ct);
            if (rows.Count > 0) claimed.Add(r);
        }

        return claimed;
    }
}

/// <summary>
/// Run 12 R6 (SAF-62 AC3; K-PPE5): the completion gate of a pack review template (pack item key complete_requires, kind newer_record): the task
/// on a record is completed only when a newer locked record of the named type names the same person in the match field (created after the
/// task); otherwise 409 with the item's code and message, and the completion rolls back (the task stays open). Data only.
/// </summary>
public sealed class PackReviewCompletionRules(AppDbContext db) : IReviewTaskCompletedHook
{
    private const string Key = "review_task_templates";

    public async Task CompletedAsync(CompletedReviewTask task, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.SubjectId is not { } subject) return;
        var item = await PackItems.ByCodeAsync(db, Key, task.TemplateCode, ct);
        if (item?["complete_requires"] is not JsonObject rule || (string?)rule["kind"] != "newer_record") return;
        if ((string?)rule["record_type"] is not { } recordType || (string?)rule["match_field"] is not { } field) return;
        var record = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == subject, ct);
        var person = record is null ? null : PackRecordFields.Read(record.Fields).GetValueOrDefault(field);
        var created = await db.Set<ReviewTask>().AsNoTracking().Where(t => t.Id == task.TaskId).Select(t => t.CreatedAt).SingleAsync(ct);
        var newer = person is null ? [] : await (from p in db.Set<PackRecord>().AsNoTracking()
                                                 join rt in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals rt.Id
                                                 where rt.Code == recordType && p.Id != subject && p.LockedAt != null && p.CreatedAt > created
                                                 select p.Fields).ToListAsync(ct);
        if (person is not null && newer.Any(f => string.Equals(PackRecordFields.Read(f).GetValueOrDefault(field), person, StringComparison.OrdinalIgnoreCase))) return;
        throw new CodedException(409, (string?)rule["code"] ?? ReviewCodes.InvalidTransition, (string?)rule["message"] ?? "The record this review needs is not there yet.");
    }
}
