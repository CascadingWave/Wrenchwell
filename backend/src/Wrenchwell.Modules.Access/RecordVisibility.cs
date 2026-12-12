using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Access;

/// <summary>
/// Run 9 R4 (PEN-32, D14): the <see cref="IRecordVisibility"/> seam over app.visibility_rule, read from the database on every request (a rule
/// saved one second earlier already applies). The roles are the actor's own live role assignments (conservative: a role reached only through a
/// team or a delegation does not make a hidden record visible). An Administrator not named by a visible_only rule does not see the record type;
/// the rules themselves stay editable by roles.administer. System jobs are not evaluated (they see everything); a service account holds no role
/// and so never sees a restricted type.
/// </summary>
/// <remarks>
/// Run 12 R6 (F907, F538, SAF-65b): a visible_only rule may name a role template (role_template_code) instead of one role: the person passes
/// it while holding a live assignment of an active role instantiated from that template (app.role.template_code), at any site (the site
/// itself is the record's view-site rule). owner_visible rules are reported by <see cref="OwnerVisibleTypesAsync"/>; the type stays hidden.
/// </remarks>
public sealed class RecordVisibility(AppDbContext db, IActorContext actor, IClock clock) : IRecordVisibility
{
    private HashSet<Guid>? _roles;
    private HashSet<string>? _templates;
    private List<VisibilityRule>? _rules;

    public async Task<IReadOnlySet<string>> HiddenTypesAsync(CancellationToken ct = default)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return new HashSet<string>();
        return HiddenTypes(await RulesAsync(ct), await RolesAsync(ct), await TemplatesAsync(ct));
    }

    public async Task<IReadOnlySet<string>> OwnerVisibleTypesAsync(CancellationToken ct = default)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return new HashSet<string>();
        var rules = await RulesAsync(ct);
        var hidden = HiddenTypes(rules, await RolesAsync(ct), await TemplatesAsync(ct));
        return rules.Where(r => r.SubjectKind == VisibilityValues.RecordType && r.Effect == VisibilityValues.VisibleOnly && r.OwnerVisible && hidden.Contains(r.SubjectCode))
            .Select(r => r.SubjectCode).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<IReadOnlySet<string>> HiddenFieldsAsync(string recordTypeCode, CancellationToken ct = default)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return new HashSet<string>();
        return HiddenFields(await RulesAsync(ct), await RolesAsync(ct), recordTypeCode);
    }

    /// <summary>Run 9 Gate 4 V3, V4: the record types hidden from a named person (a packet's requester, a reminder's recipient), by the same rules.</summary>
    public async Task<IReadOnlySet<string>> HiddenTypesForAsync(Guid userId, CancellationToken ct = default)
    {
        var roles = await RolesOfAsync(userId, ct);
        return HiddenTypes(await RulesAsync(ct), roles, await TemplatesOfAsync(roles, ct));
    }

    /// <summary>Run 9 Gate 4 V3: the fields of a record type hidden from a named person, by the same rules.</summary>
    public async Task<IReadOnlySet<string>> HiddenFieldsForAsync(Guid userId, string recordTypeCode, CancellationToken ct = default) =>
        HiddenFields(await RulesAsync(ct), await RolesOfAsync(userId, ct), recordTypeCode);

    private static HashSet<string> HiddenTypes(List<VisibilityRule> rules, HashSet<Guid> roles, HashSet<string> templates)
    {
        var hidden = rules.Where(r => r.SubjectKind == VisibilityValues.RecordType && r.Effect == VisibilityValues.VisibleOnly).GroupBy(r => r.SubjectCode, StringComparer.Ordinal)
            .Where(g => !g.Any(r => (r.RoleId is { } role && roles.Contains(role)) || (r.RoleTemplateCode is { } t && templates.Contains(t))))
            .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        // Run 9 R7 (K717, PEN-53-AC5): a record type hidden from roles (the core type hold only): hidden when every role of the person hides it
        foreach (var g in rules.Where(r => r.SubjectKind == VisibilityValues.RecordType && r.Effect == VisibilityValues.Hide).GroupBy(r => r.SubjectCode, StringComparer.Ordinal))
        {
            var hiders = g.Where(r => r.RoleId is not null).Select(r => r.RoleId!.Value).ToHashSet();
            if (roles.Count == 0 || roles.All(hiders.Contains)) hidden.Add(g.Key);
        }

        return hidden;
    }

    private static HashSet<string> HiddenFields(List<VisibilityRule> rules, HashSet<Guid> roles, string recordTypeCode)
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in rules.Where(r => r.SubjectKind == VisibilityValues.Field && r.Effect == VisibilityValues.Hide && r.SubjectCode == recordTypeCode && r.FieldCode != null)
                     .GroupBy(r => r.FieldCode!, StringComparer.Ordinal))
        {
            // a field is hidden only when every role of the person hides it (a rule naming no role hides it from everyone)
            var hiders = g.Where(r => r.RoleId is not null).Select(r => r.RoleId!.Value).ToHashSet();
            if (g.Any(r => r.RoleId is null) || roles.Count == 0 || roles.All(hiders.Contains)) hidden.Add(g.Key);
        }

        return hidden;
    }

    private async Task<List<VisibilityRule>> RulesAsync(CancellationToken ct) =>
        _rules ??= await db.Set<VisibilityRule>().AsNoTracking().Where(r => r.RetiredAt == null).ToListAsync(ct);

    private async Task<HashSet<Guid>> RolesAsync(CancellationToken ct) => _roles ??= await RolesOfAsync(actor.ActorId, ct);

    private async Task<HashSet<string>> TemplatesAsync(CancellationToken ct) => _templates ??= await TemplatesOfAsync(await RolesAsync(ct), ct);

    /// <summary>Run 12 R6 (F907): the role templates of the person's live roles (active roles instantiated from a template).</summary>
    private async Task<HashSet<string>> TemplatesOfAsync(HashSet<Guid> roles, CancellationToken ct)
    {
        if (roles.Count == 0) return new HashSet<string>(StringComparer.Ordinal);
        var ids = roles.ToList();
        return (await db.Set<Role>().AsNoTracking().Where(r => ids.Contains(r.Id) && r.TemplateCode != null && r.Status == "active").Select(r => r.TemplateCode!)
            .Distinct().ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
    }

    private async Task<HashSet<Guid>> RolesOfAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        return (await db.Set<RoleAssignment>().AsNoTracking()
            .Where(a => a.UserId == userId && a.RevokedBy == null && a.EffectiveFrom <= now && (a.EffectiveTo == null || a.EffectiveTo > now))
            .Select(a => a.RoleId).Distinct().ToListAsync(ct)).ToHashSet();
    }
}

/// <summary>
/// Run 9 R4 (PEN-32-AC4 to AC7): visibility rules, saved and retired by roles.administer with an audit row in the same transaction (never
/// deleted; the role a rule names is fixed). A record type rule is visible_only and names a role (422 visibility_rule_needs_role); a field rule
/// hides one field of the type; the record type is a registered pack record type.
/// </summary>
public sealed class VisibilityRuleService(AppDbContext db, IActorContext actor, IAuditWriter audit, IClock clock)
{
    public const string Entity = "Visibility rule";

    /// <summary>Run 9 R7 (K717): the one core record type a rule may hide from a role.</summary>
    public const string HiddenCoreType = "hold";
    private const int ReasonMin = 3;
    private const int ReasonMax = 1000;
    private const int NoteMax = 500;

    public async Task<IReadOnlyList<VisibilityRuleView>> ListAsync(CancellationToken ct = default)
    {
        var rows = await db.Set<VisibilityRule>().AsNoTracking().OrderBy(r => r.RetiredAt != null).ThenByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Take(500).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<VisibilityRuleView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var row = await db.Set<VisibilityRule>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<VisibilityRuleView> CreateAsync(SaveVisibilityRule req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can change visibility rules.");
        var (kind, code, field, effect, note) = await ShapeAsync(req, ct);
        if (req.RoleId is { } role && role != Guid.Empty && !await db.Set<Role>().AsNoTracking().AnyAsync(r => r.Id == role && r.Status == "active", ct)) throw new NotFoundException("Role");
        var row = new VisibilityRule
        {
            Id = Ids.New(), SubjectKind = kind, SubjectCode = code, FieldCode = field, RoleId = req.RoleId is { } r0 && r0 != Guid.Empty ? r0 : null, Effect = effect, Note = note,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AccessR4Events.VisibilityRuleCreated, VisibilityValues.EntityType, row.Id, null, Snapshot(row)), ct);
        return await GetAsync(row.Id, ct);
    }

    public async Task<VisibilityRuleView> UpdateAsync(Guid id, SaveVisibilityRule req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can change visibility rules.");
        var row = await db.Set<VisibilityRule>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (row.RetiredAt is not null) throw new ConflictException("This rule is retired.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "Send the row version you edited.");
        if (rv != row.RowVersion) throw Concurrent();
        if ((req.RoleId ?? Guid.Empty) != (row.RoleId ?? Guid.Empty))
            throw new CodedException(422, VisibilityCodes.RuleInvalid, "The role of a rule cannot change: retire it and add a rule for the other role.");
        var (kind, code, field, effect, note) = await ShapeAsync(req, ct);
        if (kind != row.SubjectKind) throw new CodedException(422, VisibilityCodes.RuleInvalid, "The kind of a rule cannot change: retire it and add a new one.");
        var before = Snapshot(row);
        row.SubjectCode = code;
        row.FieldCode = field;
        row.Effect = effect;
        row.Note = note;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Concurrent();
        }

        await audit.WriteAsync(new AuditEntry(AccessR4Events.VisibilityRuleUpdated, VisibilityValues.EntityType, row.Id, before, Snapshot(row)), ct);
        return await GetAsync(row.Id, ct);
    }

    public async Task<VisibilityRuleView> RetireAsync(Guid id, RetireVisibilityRule req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can change visibility rules.");
        var row = await db.Set<VisibilityRule>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (row.RetiredAt is not null) throw new ConflictException("This rule is already retired.");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < ReasonMin || reason.Length > ReasonMax) throw new ValidationException("reason", $"Say why, in {ReasonMin} to {ReasonMax} characters.");
        row.RetiredAt = clock.UtcNow;
        row.RetiredBy = actor.ActorId;
        row.RetireReason = reason;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Concurrent();
        }

        await audit.WriteAsync(new AuditEntry(AccessR4Events.VisibilityRuleRetired, VisibilityValues.EntityType, row.Id, new { retired = false }, new { retired = true, rule = Snapshot(row) }, reason), ct);
        return await GetAsync(row.Id, ct);
    }

    private static CodedException Concurrent() => new(409, VisibilityCodes.ConcurrentUpdate, "Someone else changed this rule at the same time. Reload and try again.");

    private async Task<(string Kind, string Code, string? Field, string Effect, string? Note)> ShapeAsync(SaveVisibilityRule req, CancellationToken ct)
    {
        var kind = Clean(req.SubjectKind);
        var effect = Clean(req.Effect);
        var code = Clean(req.SubjectCode);
        var field = Clean(req.FieldCode);
        if (kind is not (VisibilityValues.RecordType or VisibilityValues.Field)) throw new CodedException(422, VisibilityCodes.RuleInvalid, "A rule is about a record type or a field.");
        if (effect is not (VisibilityValues.VisibleOnly or VisibilityValues.Hide)) throw new CodedException(422, VisibilityCodes.RuleInvalid, "The effect is visible_only or hide.");
        if (code is null) throw new CodedException(422, VisibilityCodes.RuleInvalid, "Choose the record type.");
        // Run 9 R7 (ruling K717, PEN-53-AC5): the core record type hold can be hidden from a role (hide, naming the role); every other core type stays refused
        if (kind == VisibilityValues.RecordType && code == HiddenCoreType)
        {
            if (!await db.Set<RecordType>().AsNoTracking().AnyAsync(t => t.Code == code && t.PackCode == null, ct)) throw new CodedException(422, VisibilityCodes.RuleInvalid, "No record type has this code.");
            if (effect != VisibilityValues.Hide) throw new CodedException(422, VisibilityCodes.RuleInvalid, "Holds are hidden from a role (hide).");
            if (field is not null) throw new CodedException(422, VisibilityCodes.RuleInvalid, "A record type rule names no field.");
            if (req.RoleId is not { } holdRole || holdRole == Guid.Empty) throw new CodedException(422, VisibilityCodes.NeedsRole, "A hide rule for holds names the role it hides them from.");
            var holdNote = Clean(req.Note);
            if (holdNote is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
            return (kind, code, null, effect, holdNote);
        }

        var type = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == code && t.PackCode != null, ct)
                   ?? throw new CodedException(422, VisibilityCodes.RuleInvalid, "No pack record type has this code.");
        if (kind == VisibilityValues.RecordType)
        {
            if (effect != VisibilityValues.VisibleOnly) throw new CodedException(422, VisibilityCodes.RuleInvalid, "A record type rule makes the type visible only to a role (visible_only).");
            if (field is not null) throw new CodedException(422, VisibilityCodes.RuleInvalid, "A record type rule names no field.");
            if (req.RoleId is not { } role || role == Guid.Empty)
                throw new CodedException(422, VisibilityCodes.NeedsRole, "A visible_only rule names the role that may see the record type.");
        }
        else
        {
            if (effect != VisibilityValues.Hide) throw new CodedException(422, VisibilityCodes.RuleInvalid, "A field rule hides the field from a role (hide).");
            if (field is null) throw new CodedException(422, VisibilityCodes.RuleInvalid, "Choose the field.");
            if (!FieldsOf(type).Contains(field)) throw new CodedException(422, VisibilityCodes.RuleInvalid, $"{field} is not a field of this record type.");
        }

        var note = Clean(req.Note);
        if (note is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        return (kind, code, field, effect, note);
    }

    private static HashSet<string> FieldsOf(RecordType t)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (t.FieldsSchema is { } fs && JsonNode.Parse(fs) is JsonArray fa)
        {
            foreach (var f in fa.OfType<JsonObject>())
            {
                if ((string?)f["code"] is { } c) set.Add(c);
            }
        }

        // Run 12 R1f (F629, SAF-R12-55): the fields of every layout of the type (any version) are fields of the type too (layouts-only types, F571)
        if (t.Layouts is { } ls && JsonNode.Parse(ls) is JsonArray la)
        {
            foreach (var f in la.OfType<JsonObject>().SelectMany(l => (l["fields"] as JsonArray ?? []).OfType<JsonObject>()))
            {
                if ((string?)f["code"] is { } c) set.Add(c);
            }

            // Run 12 RF (r1b item (a), F736, RS privacy): the fields of the layouts' entry kinds are fields of the type too (masked by the same hidden set)
            foreach (var f in la.OfType<JsonObject>().SelectMany(l => (l["entry_kinds"] as JsonArray ?? []).OfType<JsonObject>())
                         .SelectMany(k => (k["fields"] as JsonArray ?? []).OfType<JsonObject>()))
            {
                if ((string?)f["code"] is { } c) set.Add(c);
            }
        }

        return set;
    }

    private static object Snapshot(VisibilityRule r) => new
    {
        subject_kind = r.SubjectKind, subject_code = r.SubjectCode, field_code = r.FieldCode, role_id = r.RoleId, effect = r.Effect, note = r.Note,
    };

    private async Task<List<VisibilityRuleView>> ViewsAsync(IReadOnlyList<VisibilityRule> rows, CancellationToken ct)
    {
        var roleIds = rows.Where(r => r.RoleId != null).Select(r => r.RoleId!.Value).Distinct().ToList();
        var names = await db.Set<Role>().AsNoTracking().Where(r => roleIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        return [.. rows.Select(r => new VisibilityRuleView(r.Id, r.SubjectKind, r.SubjectCode, r.FieldCode, r.RoleId, r.RoleId is { } id ? names.GetValueOrDefault(id) : null, r.Effect,
            r.Note, r.RetiredAt, r.RetireReason, r.CreatedAt, r.RowVersion))];
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
