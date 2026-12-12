using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R6 (SAF-11, SAF-65; S33, S42; F907, F538, F543): the layout-driven privacy and list rules of pack records, used by
/// <see cref="PackRecordService"/>. Every rule is layout or catalog data (detail_only, kind list, max_length, notify_on_create,
/// notify_on_assign, rules.record_type.audit_reads, the type's visibility rules); nothing here names a record type.
/// <list type="bullet">
/// <item>detail_only text fields: the cap answers "{field} allows up to {max} characters" (checked before the generic merge); list rows of every
/// viewer omit them (only the detail read carries them).</item>
/// <item>list fields: a value must be an ACTIVE value of the organization's config list with the field's list code; a deactivated code stays
/// valid on the record that already holds it (422 fields_invalid "{field} must be one of the active values").</item>
/// <item>audit_reads: a detail read (ui) or a single-record export (export) of a record by anyone but its creator writes one
/// records.packrecord.viewed in the read's transaction; when it cannot be written the read fails (500 audit_write_failed, no record body).</item>
/// <item>notify_on_create: the people who pass the type's visibility rule and hold pack_records.view at the record's site (never the creator
/// and never a general audience) get the layout's notification type; subject and body name the record title and the site only.</item>
/// </list>
/// </summary>
public sealed class PackRecordPrivacy(AppDbContext db, IAuditWriter audit, IActorContext actor, IAccessEvaluator access, INotifier notifier, IClock clock)
{
    public const string AuditWriteFailed = "audit_write_failed";
    public const string ViaUi = "ui";
    public const string ViaExport = "export";
    public const string ViaPacket = "packet";

    // ------------------------------------------------------------------------------------------------ layout facts

    /// <summary>The detail_only fields of a layout (empty for a record without a layout).</summary>
    public static IReadOnlySet<string> DetailOnlyFields(RecordType type, int? layoutVersion) =>
        layoutVersion is { } v && PackRecordFields.Layout(type, v)?["fields"] is JsonArray fa
            ? fa.OfType<JsonObject>().Where(f => f[PackR6Values.DetailOnly] is JsonValue d && d.TryGetValue<bool>(out var b) && b && f["code"] is JsonValue)
                .Select(f => (string)f["code"]!).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Run 12 review fix I3 (fixitems_r6b 3): the detail_only fields of every layout of the type (the list filter refuses them).</summary>
    public static IReadOnlySet<string> DetailOnlyFieldsOfAnyLayout(RecordType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.Layouts is not { } l || JsonNode.Parse(l) is not JsonArray layouts) return new HashSet<string>(StringComparer.Ordinal);
        return layouts.OfType<JsonObject>().Select(x => (int?)x["layout_version"]).OfType<int>().SelectMany(v => DetailOnlyFields(type, v))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The fields of a list row: every stored field except the layout's detail_only ones (SAF-65 K-PRV2: for every viewer).</summary>
    public static PackRecordView ListRow(PackRecordView view, RecordType type, int? layoutVersion)
    {
        ArgumentNullException.ThrowIfNull(view);
        var detail = DetailOnlyFields(type, layoutVersion);
        return detail.Count == 0 ? view : view with { Fields = view.Fields.Where(f => !detail.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal) };
    }

    /// <summary>The detail_only text caps of a layout checked on the sent values, before the generic merge (422 fields_invalid, the R6 wording).</summary>
    public static void CheckDetailOnlyCaps(RecordType type, int? layoutVersion, IReadOnlyDictionary<string, JsonElement>? incoming)
    {
        if (incoming is null || layoutVersion is not { } v || PackRecordFields.Layout(type, v)?["fields"] is not JsonArray fa) return;
        foreach (var f in fa.OfType<JsonObject>())
        {
            if (f[PackR6Values.DetailOnly] is not JsonValue d || !d.TryGetValue<bool>(out var only) || !only) continue;
            if ((string?)f["kind"] != "text" || (int?)f["max_length"] is not { } max || (string?)f["code"] is not { } code) continue;
            if (incoming.TryGetValue(code, out var e) && e.ValueKind == JsonValueKind.String && PackFieldRules.MaxLengthProblem(code, e.GetString(), max) is { } problem)
                throw PackRecordFields.Invalid(problem);
        }
    }

    /// <summary>The list fields of a layout: a value must be an active value of the organization's list (a held value is kept), 422 otherwise.</summary>
    public async Task CheckListValuesAsync(RecordType type, int? layoutVersion, IReadOnlyDictionary<string, string?> values, IReadOnlyDictionary<string, string?>? held,
        CancellationToken ct)
    {
        if (layoutVersion is not { } v || PackRecordFields.Layout(type, v)?["fields"] is not JsonArray fa) return;
        foreach (var f in fa.OfType<JsonObject>().Where(f => (string?)f["kind"] == PackR6Values.ListKind))
        {
            if ((string?)f["code"] is not { } code || values.GetValueOrDefault(code) is not { Length: > 0 } value) continue;
            if (held is not null && string.Equals(held.GetValueOrDefault(code), value, StringComparison.Ordinal)) continue; // unchanged: kept as held
            var listCode = (string?)f["list"] ?? (string?)f["list_code"];
            var list = listCode is null ? [] : await ListValuesAsync(listCode, ct);
            if (PackFieldRules.ListValueProblem(code, value, list, held?.GetValueOrDefault(code)) is { } problem) throw PackRecordFields.Invalid(problem);
        }
    }

    /// <summary>One list field value of an addendum (a field_change on a list field): the same active-value rule, the old value kept.</summary>
    public async Task CheckListValueAsync(RecordType type, int? layoutVersion, string fieldCode, string? value, string? oldValue, CancellationToken ct) =>
        await CheckListValuesAsync(type, layoutVersion, new Dictionary<string, string?> { [fieldCode] = value }, new Dictionary<string, string?> { [fieldCode] = oldValue }, ct);

    /// <summary>
    /// Run 12 R6 screens (Developer fork F1006): the answered layout with each field of kind list carrying <c>values</c>, the organization's values
    /// of the list it names ({code, label, active}, in the list's order), so the form offers them as a choice and a record shows a held code by
    /// its label. A person who writes a pack record does not need configuration.view to read them. The same layout object when it has no list
    /// field; a copy otherwise (the stored layout is never changed). Labels only: no record content.
    /// </summary>
    public async Task<JsonObject?> WithListValuesAsync(JsonObject? layout, CancellationToken ct)
    {
        if (layout?["fields"] is not JsonArray fa || !fa.OfType<JsonObject>().Any(f => (string?)f["kind"] == PackR6Values.ListKind)) return layout;
        var copy = (JsonObject)layout.DeepClone();
        foreach (var f in ((JsonArray)copy["fields"]!).OfType<JsonObject>().Where(f => (string?)f["kind"] == PackR6Values.ListKind))
        {
            var listCode = (string?)f["list"] ?? (string?)f["listCode"];
            var values = listCode is null ? [] : await (from v in db.Set<ConfigListValue>().AsNoTracking()
                                                        join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                                                        where l.Code == listCode
                                                        orderby v.SortOrder, v.Label
                                                        select new { v.Code, v.Label, v.Active }).ToListAsync(ct);
            f["values"] = new JsonArray([.. values.Select(v => (JsonNode)new JsonObject { ["code"] = v.Code, ["label"] = v.Label, ["active"] = v.Active })]);
        }

        return copy;
    }

    private async Task<IReadOnlyList<ListValue>> ListValuesAsync(string listCode, CancellationToken ct) =>
        await (from v in db.Set<ConfigListValue>().AsNoTracking()
               join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
               where l.Code == listCode
               select new ListValue(v.Code, v.Active)).ToListAsync(ct);

    // ------------------------------------------------------------------------------------------------ read audit

    /// <summary>
    /// SAF-65 AC3, AC5: one records.packrecord.viewed for a read of a record of an audit_reads type by anyone but its creator (actor the
    /// reader, entity the record, the record's site; new_value via and record_type), in the read's unit of work. A system job is not a reader.
    /// A write failure fails the read (500 audit_write_failed), so no record body leaves without its row.
    /// </summary>
    public async Task ViewedAsync(PackRecord row, RecordType type, string via, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(type);
        if (!type.AuditReads || actor.ActorKind == ActorKind.SystemJob || row.CreatedBy == actor.ActorId) return;
        try
        {
            await audit.WriteAsync(new AuditEntry(PackR6Events.PackRecordViewed, PackRecordEntityTypes.Record, row.Id, null, new { via, record_type = type.Code }, null,
                SiteId: row.SiteId), ct);
        }
        catch (Exception ex) when (ex is not DomainException and not OperationCanceledException)
        {
            throw new CodedException(500, AuditWriteFailed, "This read could not be recorded, so the record is not shown. Try again.");
        }
    }

    // ------------------------------------------------------------------------------------------------ notifications

    /// <summary>
    /// SAF-11 / SAF-65 AC2 (K-PRV4), S26: the layout's notify_on_create notice to the people who pass the type's visibility rules (a role or
    /// role template a visible_only rule names) and hold pack_records.view at the record's site, never the creator. A type without such rules
    /// or a notification type that is not registered sends nothing. No free text: the record title and the site name only.
    /// </summary>
    public async Task CreatedNoticeAsync(PackRecord row, RecordType type, CancellationToken ct)
    {
        if (row.LayoutVersion is not { } v || PackRecordFields.Layout(type, v) is not { } layout || (string?)layout["notify_on_create"] is not { Length: > 0 } code) return;
        var to = (await RuleAudienceAsync(type.Code, row.SiteId, ct)).Where(u => u != row.CreatedBy).ToList();
        await SendAsync(code, to, row, type, $"{code}:{row.Id:N}", ct);
    }

    /// <summary>
    /// SAF-66 (S26): the layout's notify_on_assign {field, type}: a change of the user_ref field to a person sends that person the notice (title
    /// and site only), once per record and person; nothing when the field is unchanged, emptied, or names the actor.
    /// </summary>
    public async Task AssignedNoticeAsync(PackRecord row, RecordType type, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> after,
        CancellationToken ct)
    {
        if (row.LayoutVersion is not { } v || PackRecordFields.Layout(type, v)?["notify_on_assign"] is not JsonObject rule) return;
        if ((string?)rule["field"] is not { } field || (string?)rule["type"] is not { Length: > 0 } code) return;
        var now = after.GetValueOrDefault(field)?.Trim();
        if (string.IsNullOrEmpty(now) || string.Equals(now, before.GetValueOrDefault(field)?.Trim(), StringComparison.OrdinalIgnoreCase) || !Guid.TryParse(now, out var user)) return;
        if (user == actor.ActorId) return;
        // Run 12 review fix I4 (fixitems_r6b 4, RS incident privacy): the named person gets the notice only when they could open the record - they
        // pass the type's visibility rules (as the created notice's audience) and hold pack_records.view at the record's site
        if (!await MayOpenAsync(user, type.Code, row.SiteId, ct)) return;
        await SendAsync(code, [user], row, type, $"{code}:{row.Id:N}:{user:N}", ct);
    }

    private async Task SendAsync(string code, IReadOnlyList<Guid> to, PackRecord row, RecordType type, string dedupe, CancellationToken ct)
    {
        var recipients = to.Where(u => u != Guid.Empty && u != SystemActor.Id).Distinct().ToList();
        if (recipients.Count == 0 || !await db.Set<NotificationType>().AsNoTracking().AnyAsync(t => t.Code == code, ct)) return;
        var site = await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == row.SiteId).Select(n => n.Name).SingleOrDefaultAsync(ct) ?? string.Empty; // a site is its root location node (same id)
        var label = await db.Set<NotificationType>().AsNoTracking().Where(t => t.Code == code).Select(t => t.Name).SingleAsync(ct);
        var data = new Dictionary<string, string>
        {
            ["subject"] = $"{label}: {row.Title}", ["body"] = $"{label}: {row.Title} at {site}. Open the record to see it.", ["title"] = row.Title, ["site"] = site,
            ["link"] = $"/pack-records/{row.Id}",
        };
        await notifier.NotifyAsync(new NotifyRequest(code, recipients, data, PackRecordEntityTypes.Record, row.Id, dedupe), ct);
    }

    /// <summary>
    /// Run 12 review fix I4: whether <paramref name="userId"/> may open a record of the type at the site: pack_records.view there and, when the
    /// type has visible_only rules, a live holder of a role or role template they name (the <see cref="RuleAudienceAsync"/> rule).
    /// </summary>
    private async Task<bool> MayOpenAsync(Guid userId, string typeCode, Guid siteId, CancellationToken ct)
    {
        if (!(await access.ForUserAsync(userId, null, ct)).HasForSite(Areas.PackRecords, Actions.View, siteId)) return false;
        var ruled = await db.Set<VisibilityRule>().AsNoTracking()
            .AnyAsync(r => r.SubjectKind == VisibilityValues.RecordType && r.SubjectCode == typeCode && r.Effect == VisibilityValues.VisibleOnly && r.RetiredAt == null, ct);
        return !ruled || (await RuleAudienceAsync(typeCode, siteId, ct)).Contains(userId);
    }

    /// <summary>The live holders of a role or role template named by a visible_only rule of the type, with pack_records.view at the site.</summary>
    private async Task<List<Guid>> RuleAudienceAsync(string typeCode, Guid siteId, CancellationToken ct)
    {
        var rules = await db.Set<VisibilityRule>().AsNoTracking()
            .Where(r => r.SubjectKind == VisibilityValues.RecordType && r.SubjectCode == typeCode && r.Effect == VisibilityValues.VisibleOnly && r.RetiredAt == null)
            .Select(r => new { r.RoleId, r.RoleTemplateCode }).ToListAsync(ct);
        if (rules.Count == 0) return [];
        var roleIds = rules.Where(r => r.RoleId != null).Select(r => r.RoleId!.Value).ToList();
        var templates = rules.Where(r => r.RoleTemplateCode != null).Select(r => r.RoleTemplateCode!).ToList();
        var now = clock.UtcNow;
        var users = await (from a in db.Set<RoleAssignment>().AsNoTracking()
                           join r in db.Set<Role>().AsNoTracking() on a.RoleId equals r.Id
                           join u in db.Set<AppUser>().AsNoTracking() on a.UserId equals u.Id
                           where r.Status == "active" && u.Status != "deactivated" && a.RevokedBy == null && a.EffectiveFrom <= now && (a.EffectiveTo == null || a.EffectiveTo > now)
                                 && (roleIds.Contains(r.Id) || (r.TemplateCode != null && templates.Contains(r.TemplateCode)))
                           select a.UserId).Distinct().ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var u in users.Order())
        {
            if ((await access.ForUserAsync(u, null, ct)).HasForSite(Areas.PackRecords, Actions.View, siteId)) result.Add(u);
        }

        return result;
    }
}
