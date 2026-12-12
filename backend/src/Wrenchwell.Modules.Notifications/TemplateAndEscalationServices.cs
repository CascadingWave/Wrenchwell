using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>
/// Notification types and templates (ref-ntf-templates, PLT-27 AC7). The platform defaults are read-only; an
/// organization override is a new version (one text for both channels), checked for remote content and secrets,
/// previewable with sample data, revertible, and written to the configuration change log.
/// </summary>
public sealed class TemplateService(AppDbContext db, IAuditWriter audit)
{
    public async Task<IReadOnlyList<TemplateView>> ListAsync(CancellationToken ct = default)
    {
        var types = await db.Set<NotificationType>().AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct);
        var templates = await db.Set<NotificationTemplate>().AsNoTracking().Where(t => t.Active && t.Channel == Channels.InApp).ToListAsync(ct);
        return types.Select(t =>
        {
            var own = templates.Where(x => x.NotificationTypeId == t.Id && x.OrgId != null).MaxBy(x => x.Version);
            var def = templates.Where(x => x.NotificationTypeId == t.Id && x.OrgId == null).MaxBy(x => x.Version);
            var use = own ?? def;
            return new TemplateView(t.Code, t.Name, t.Emergency, t.DefaultChannels, Channels.InApp, use?.SubjectTemplate ?? string.Empty, use?.BodyTemplate ?? string.Empty,
                own is not null, use?.Version ?? 0, Allowed(def));
        }).ToList();
    }

    public async Task<TemplatePreview> PreviewAsync(string typeCode, SaveTemplateRequest req, CancellationToken ct = default)
    {
        var (_, def) = await TypeAndDefaultAsync(typeCode, ct);
        var allowed = Allowed(def);
        Validate(req, allowed);
        var sample = allowed.ToDictionary(p => p, p => $"[{p}]", StringComparer.Ordinal);
        return new TemplatePreview(TemplateSafety.Render(req.Subject, sample), TemplateSafety.Render(req.Body, sample));
    }

    public async Task<TemplateView> SaveAsync(string typeCode, SaveTemplateRequest req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var (type, def) = await TypeAndDefaultAsync(typeCode, ct);
        Validate(req, Allowed(def));
        var own = await db.Set<NotificationTemplate>().Where(x => x.NotificationTypeId == type.Id && x.OrgId != null).ToListAsync(ct);
        var version = own.Count == 0 ? (def?.Version ?? 0) + 1 : own.Max(x => x.Version) + 1;
        var before = own.Where(x => x.Active).Select(x => new { x.Channel, x.SubjectTemplate, x.BodyTemplate, x.Version }).FirstOrDefault();
        foreach (var x in own.Where(x => x.Active)) x.Active = false;
        foreach (var channel in Channels.Text) // Run 8 K8-55: overrides stay text-only; a push carries the fixed generic line (D17)
        {
            db.Add(new NotificationTemplate
            {
                OrgId = orgId, Id = Ids.New(), NotificationTypeId = type.Id, Channel = channel, Language = "en", SubjectTemplate = req.Subject.Trim(), BodyTemplate = req.Body.Trim(),
                Version = version, Active = true,
            });
        }

        await db.SaveChangesAsync(ct);
        await LogAsync(type, "notification.template_overridden", before, new { subject = req.Subject.Trim(), body = req.Body.Trim(), version }, $"Template override v{version} for {type.Name}", req.Note, ct);
        return (await ListAsync(ct)).Single(v => v.TypeCode == typeCode);
    }

    public async Task<TemplateView> RevertAsync(string typeCode, CancellationToken ct = default)
    {
        var (type, _) = await TypeAndDefaultAsync(typeCode, ct);
        var own = await db.Set<NotificationTemplate>().Where(x => x.NotificationTypeId == type.Id && x.OrgId != null && x.Active).ToListAsync(ct);
        if (own.Count == 0) throw new ConflictException("This type already uses the default template.");
        foreach (var x in own) x.Active = false;
        await db.SaveChangesAsync(ct);
        await LogAsync(type, "notification.template_reverted", new { version = own.Max(x => x.Version) }, new { version = "default" }, $"Template of {type.Name} reverted to default", null, ct);
        return (await ListAsync(ct)).Single(v => v.TypeCode == typeCode);
    }

    private async Task LogAsync(NotificationType type, string action, object? before, object after, string summary, string? note, CancellationToken ct)
    {
        var ev = await audit.WriteAsync(new AuditEntry(action, "notification_type", type.Id, before, after, note), ct);
        db.Add(new ConfigurationChange
        {
            OrgId = db.ScopeOrgId!.Value, Id = Ids.New(), ItemType = "notification_template", ItemId = type.Id, Summary = NotificationData.Trim(summary, 300),
            Note = string.IsNullOrWhiteSpace(note) ? null : NotificationData.Trim(note.Trim(), 500), AuditEventId = ev.Id, AuditOccurredAt = ev.OccurredAt,
        });
        await db.SaveChangesAsync(ct);
    }

    private async Task<(NotificationType Type, NotificationTemplate? Default)> TypeAndDefaultAsync(string code, CancellationToken ct)
    {
        var type = await db.Set<NotificationType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == code, ct) ?? throw new NotFoundException("Notification type");
        var def = await db.Set<NotificationTemplate>().AsNoTracking().Where(x => x.NotificationTypeId == type.Id && x.OrgId == null && x.Channel == Channels.InApp)
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        return (type, def);
    }

    private static IReadOnlyList<string> Allowed(NotificationTemplate? def) =>
        def is null ? [] : TemplateSafety.PlaceholdersOf(def.SubjectTemplate + " " + def.BodyTemplate);

    private static void Validate(SaveTemplateRequest req, IReadOnlyList<string> allowed)
    {
        var errors = TemplateSafety.Check(req.Subject, req.Body, allowed);
        if (errors.Count > 0) throw new ValidationException(errors, "The template was not saved.");
    }
}

/// <summary>
/// Escalation rules and the escalation runner (ref-ntf-escalation-rules, fn-ntf-escalation-runner, PLT-27 AC3). A
/// notification of a type with an active rule that is not acknowledged within the wait escalates to the named role,
/// team or user once per wait period, up to the repeat limit; each escalation is an audit event. The escalated copy
/// shows the subject record only to a person allowed to see it. Acknowledging the notification or any copy stops it.
/// </summary>
public sealed class EscalationService(AppDbContext db, Notifier notifier, IAccessEvaluator access, IAuditWriter audit, IClock clock, IRecordVisibility visibility)
{
    /// <summary>Run 13 R5 FLT-59-AC3: the shortest wait of a role-audience (pack) notice type, in minutes (a configuration bound, not a regulatory value).</summary>
    public const int AudienceWaitMin = 5;

    /// <summary>Run 13 R5 FLT-59-AC3: the longest escalation wait, one week in minutes (a configuration bound).</summary>
    public const int WaitMax = 10080;

    private static bool IsTemplateAudience(string? audience) =>
        audience is { Length: > 0 } && audience.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(n => System.Text.RegularExpressions.Regex.IsMatch(n, "^[a-z][a-z0-9_]*$"));

    private static readonly string[] TargetKinds = ["role", "team", "user"];

    /// <summary>The permission area that guards a subject record type (no mapping means the record is never revealed).</summary>
    private static readonly Dictionary<string, string> RecordAreas = new(StringComparer.Ordinal)
    {
        ["app_user"] = Areas.Users, ["role"] = Areas.Roles, ["team"] = Areas.Teams, ["site"] = Areas.Sites, ["asset"] = Areas.Assets, ["location_node"] = Areas.Locations,
        ["asset_transfer"] = Areas.Transfers, ["import_batch"] = Areas.Imports, ["qualification"] = Areas.Qualifications, ["export_manifest"] = Areas.Records,
        ["legal_hold"] = Areas.Records, ["background_job"] = Areas.Organization, ["outbox_message"] = Areas.Notifications, ["audit_chain"] = Areas.Audit,
        ["custody_record"] = Areas.Custody, // Run 2 AST-30
        ["work_order"] = Areas.WorkOrders, // Run 3 R1a
        ["pack_record"] = Areas.PackRecords, // Run 12 R5 (S39, F532): revealed only at the record's site and when its type is not hidden from the target
    };

    public async Task<IReadOnlyList<EscalationRuleView>> ListAsync(CancellationToken ct = default)
    {
        var rules = await db.Set<EscalationRule>().AsNoTracking().OrderBy(r => r.CreatedAt).ToListAsync(ct);
        var types = await db.Set<NotificationType>().AsNoTracking().ToDictionaryAsync(t => t.Id, ct);
        var views = new List<EscalationRuleView>();
        foreach (var r in rules)
        {
            var (id, name) = await TargetAsync(r, ct);
            views.Add(new EscalationRuleView(r.Id, types[r.NotificationTypeId].Code, types[r.NotificationTypeId].Name, r.WaitMinutes, r.TargetKind, id, name, r.RepeatLimit, r.Active, r.RowVersion));
        }

        return views;
    }

    public async Task<Guid> AddAsync(SaveEscalationRuleRequest req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var errors = new Dictionary<string, string[]>();
        var type = await db.Set<NotificationType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == req.TypeCode, ct);
        if (type is null) errors["typeCode"] = ["Choose a notification type."];
        // R6j C2 (D90): a notification carrying a single-use link (password reset, invitation) is for its recipient only
        else if (NotificationTypes.CarriesSecret.Contains(type.Code)) errors["typeCode"] = [$"{type.Name} notifications carry a single-use link and cannot be escalated."];
        // Run 13 R5 FLT-59-AC3 (contract 6): the notice types a pack addresses to role templates (audience_role a list of template codes, M214:
        // the Fleet notices) take a wait of 5 to 10080 minutes (a week); every other type (the Run 12 Safety audiences are role names) keeps
        // its at-least-one-minute rule, with the same one-week ceiling
        if (IsTemplateAudience(type?.AudienceRole) && req.WaitMinutes is < AudienceWaitMin or > WaitMax) errors["waitMinutes"] = [$"The wait must be {AudienceWaitMin} to {WaitMax} minutes."];
        else if (req.WaitMinutes < 1) errors["waitMinutes"] = ["Enter a wait of at least one minute."];
        else if (req.WaitMinutes > WaitMax) errors["waitMinutes"] = [$"The wait must be 1 to {WaitMax} minutes."];
        if (req.RepeatLimit < 0 || req.RepeatLimit > short.MaxValue) errors["repeatLimit"] = ["Enter a repeat limit of zero or more."];
        if (!TargetKinds.Contains(req.TargetKind)) errors["targetKind"] = ["Choose a role, a team or a user."];
        else if (!await TargetExistsAsync(req.TargetKind, req.TargetId, ct)) errors["targetId"] = ["Choose who to escalate to."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var rule = new EscalationRule
        {
            OrgId = orgId, Id = Ids.New(), NotificationTypeId = type!.Id, WaitMinutes = req.WaitMinutes, TargetKind = req.TargetKind, RepeatLimit = (short)req.RepeatLimit,
            TargetRoleId = req.TargetKind == "role" ? req.TargetId : null, TargetTeamId = req.TargetKind == "team" ? req.TargetId : null,
            TargetUserId = req.TargetKind == "user" ? req.TargetId : null,
        };
        db.Add(rule);
        await db.SaveChangesAsync(ct);
        var ev = await audit.WriteAsync(new AuditEntry("notification.escalation_rule_added", "escalation_rule", rule.Id, null,
            new { type = type.Code, rule.WaitMinutes, rule.TargetKind, target_id = req.TargetId, rule.RepeatLimit }), ct);
        db.Add(new ConfigurationChange
        {
            OrgId = orgId, Id = Ids.New(), ItemType = "escalation_rule", ItemId = rule.Id, Summary = NotificationData.Trim($"Escalation rule added for {type.Name}", 300),
            AuditEventId = ev.Id, AuditOccurredAt = ev.OccurredAt,
        });
        await db.SaveChangesAsync(ct);
        return rule.Id;
    }

    public async Task DeactivateAsync(Guid id, CancellationToken ct = default)
    {
        var rule = await db.Set<EscalationRule>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Escalation rule");
        if (!rule.Active) return;
        rule.Active = false;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("notification.escalation_rule_deactivated", "escalation_rule", rule.Id, new { active = true }, new { active = false }), ct);
    }

    /// <summary>Runs every active rule once (Worker, inside the organization's unit of work). Returns the escalated copies created.</summary>
    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var created = 0;
        foreach (var rule in await db.Set<EscalationRule>().AsNoTracking().Where(r => r.Active).ToListAsync(ct))
        {
            if (rule.RepeatLimit < 1) continue;
            var waitStart = now.AddMinutes(-rule.WaitMinutes);
            var open = await db.Set<Notification>().AsNoTracking()
                .Where(n => n.NotificationTypeId == rule.NotificationTypeId && n.AcknowledgedAt == null && n.CreatedAt <= waitStart
                            && (n.DedupeKey == null || !n.DedupeKey.StartsWith("esc:")))
                .ToListAsync(ct);
            var type = await db.Set<NotificationType>().AsNoTracking().SingleAsync(t => t.Id == rule.NotificationTypeId, ct);
            foreach (var root in open)
            {
                var prefix = $"esc:{root.Id:N}:";
                var copies = await db.Set<Notification>().AsNoTracking().Where(n => n.DedupeKey != null && n.DedupeKey.StartsWith(prefix))
                    .Select(n => new { n.DedupeKey, n.AcknowledgedAt }).ToListAsync(ct);
                if (copies.Any(c => c.AcknowledgedAt is not null)) continue; // acknowledged on a copy: the escalation stopped
                var done = copies.Select(c => int.Parse(c.DedupeKey!.Split(':')[2], System.Globalization.CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
                var periods = (int)Math.Floor((now - root.CreatedAt).TotalMinutes / rule.WaitMinutes);
                var level = done + 1;
                if (level > rule.RepeatLimit || level > periods) continue;

                var targets = await TargetUsersAsync(rule, now, ct);
                var area = root.SubjectRecordType is { } rt && RecordAreas.TryGetValue(rt, out var a) ? a : null;
                var sent = 0;
                foreach (var userId in targets)
                {
                    var reveal = area is not null && await RevealsAsync(root, area, userId, ct);
                    // R6j C2 (D90): a protected body carries a secret for the original recipient only (email delivery would
                    // decrypt it for whoever receives the copy): the copy gets the inbox notice and a generic subject instead
                    var content = ProtectedBody.IsProtected(root.Body) || NotificationTypes.CarriesSecret.Contains(type.Code)
                        ? new Notifier.Content(Bound($"Escalation {level}: a {type.Name} notification was not acknowledged", 300), ProtectedBody.InboxNotice,
                            reveal ? root.SubjectRecordType : null, reveal ? root.SubjectRecordId : null)
                        : reveal
                        ? new Notifier.Content(Bound($"Escalation {level}: {root.Subject}", 300), root.Body, root.SubjectRecordType, root.SubjectRecordId)
                        // Run 12 Gate 4 (CSE-24, F532): a pack record the copy's recipient cannot see is never named, not even by its notification
                        // type (the type name of an incident notice says what happened): the fixed words "a record needs attention" only
                        : root.SubjectRecordType == PackRecordSubject
                        ? new Notifier.Content(Bound($"Escalation {level}: a record needs attention", 300),
                            $"A notification was not acknowledged within {rule.WaitMinutes} minute(s): a record needs attention. Its details are not shown because you do not have access to the record it concerns.",
                            null, null)
                        : new Notifier.Content(Bound($"Escalation {level}: a {type.Name} notification was not acknowledged", 300),
                            $"A {type.Name} notification was not acknowledged within {rule.WaitMinutes} minute(s). Its details are not shown because you do not have access to the record it concerns.",
                            null, null);
                    if (await notifier.DispatchAsync(type, userId, content, $"{prefix}{level}", ct) is not null) sent++;
                }

                await audit.WriteAsync(new AuditEntry("notification.escalated", "notification", root.Id, null,
                    new { level, rule_id = rule.Id, target_kind = rule.TargetKind, recipients = sent }), ct);
                created += sent;
            }
        }

        return created;
    }

    private static string Bound(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>Run 12 Gate 4 (CSE-24): the subject record type of a pack record notice (PackRecordEntityTypes.Record).</summary>
    private const string PackRecordSubject = "pack_record";

    /// <summary>
    /// Whether the escalated copy may show its subject record to <paramref name="userId"/>: view in the record's area; Run 12 R5 (F532, S39): a
    /// pack record also needs view at the record's own site and its type not hidden from the person (IRecordVisibility), so a hidden or
    /// out-of-site record escalates without its subject or content.
    /// </summary>
    private async Task<bool> RevealsAsync(Notification root, string area, Guid userId, CancellationToken ct)
    {
        var effective = await access.ForUserAsync(userId, null, ct);
        if (root.SubjectRecordType != "pack_record") return effective.Has(area, Actions.View);
        if (root.SubjectRecordId is not { } recordId) return false;
        var record = await (from p in db.Set<PackRecord>().AsNoTracking()
                            join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                            where p.Id == recordId
                            select new { p.SiteId, t.Code }).SingleOrDefaultAsync(ct);
        if (record is null || !effective.HasForSite(area, Actions.View, record.SiteId)) return false;
        return !(await visibility.HiddenTypesForAsync(userId, ct)).Contains(record.Code);
    }

    private async Task<List<Guid>> TargetUsersAsync(EscalationRule rule, DateTimeOffset now, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        IQueryable<Guid> ids = rule.TargetKind switch
        {
            "role" => db.Set<RoleAssignment>().Where(ra => ra.RoleId == rule.TargetRoleId && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)).Select(ra => ra.UserId),
            "team" => db.Set<TeamMember>().Where(m => m.TeamId == rule.TargetTeamId && m.JoinedOn <= today && (m.LeftOn == null || m.LeftOn > today)).Select(m => m.UserId),
            _ => db.Set<AppUser>().Where(u => u.Id == rule.TargetUserId).Select(u => u.Id),
        };
        return await db.Set<AppUser>().Where(u => ids.Contains(u.Id) && u.Status == "active").Select(u => u.Id).Distinct().ToListAsync(ct);
    }

    private async Task<bool> TargetExistsAsync(string kind, Guid id, CancellationToken ct) => kind switch
    {
        "role" => await db.Set<Role>().AnyAsync(r => r.Id == id && r.Status == "active", ct),
        "team" => await db.Set<Team>().AnyAsync(t => t.Id == id && t.Status == "active", ct),
        _ => await db.Set<AppUser>().AnyAsync(u => u.Id == id && u.Status == "active", ct),
    };

    private async Task<(Guid Id, string Name)> TargetAsync(EscalationRule r, CancellationToken ct) => r.TargetKind switch
    {
        "role" => (r.TargetRoleId!.Value, await db.Set<Role>().Where(x => x.Id == r.TargetRoleId).Select(x => x.Name).SingleAsync(ct)),
        "team" => (r.TargetTeamId!.Value, await db.Set<Team>().Where(x => x.Id == r.TargetTeamId).Select(x => x.Name).SingleAsync(ct)),
        _ => (r.TargetUserId!.Value, await db.Set<AppUser>().Where(x => x.Id == r.TargetUserId).Select(x => x.FullName).SingleAsync(ct)),
    };
}
