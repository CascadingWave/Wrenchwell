using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 9 R4 (PEN-30, AM-04; Addendum D13, K527, PK2): which qualification types a subject needs. A row names an asset class, a work order
/// template, a checklist template or a permit template by id, or a record type by code; the check points (assignment, signing; default both);
/// enforcement warn (default) or block (with a reason, audited as identity.qualificationrequirement.enforcement_changed). Rows are retired,
/// never deleted. A row, a subject or a type of another organization answers the same 404 as an unknown id; a stale row version 409.
/// </summary>
public sealed class QualificationRequirementService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock)
{
    public const string Entity = "Qualification requirement";
    public const string SubjectEntity = "Requirement subject";
    private const int ReasonMin = 3;
    private const int ReasonMax = 1000;

    public async Task<IReadOnlyList<RequirementView>> ListAsync(string? subjectKind, Guid? subjectId, string? subjectCode, CancellationToken ct = default)
    {
        var q = db.Set<QualificationRequirement>().AsNoTracking();
        if (Clean(subjectKind) is { } kind) q = q.Where(r => r.SubjectKind == kind);
        if (subjectId is { } sid) q = q.Where(r => r.SubjectId == sid);
        if (Clean(subjectCode) is { } code) q = q.Where(r => r.SubjectCode == code);
        var rows = await q.OrderBy(r => r.RetiredAt != null).ThenByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Take(500).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<RequirementView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var row = await db.Set<QualificationRequirement>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<RequirementView> CreateAsync(SaveRequirement req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can change qualification requirements.");
        var (kind, subjectId, subjectCode) = SubjectShape(req);
        var type = await TypeAsync(req.QualificationTypeId, ct);
        await EnsureSubjectAsync(kind, subjectId, subjectCode, ct);
        var enforcement = Enforcement(req.Enforcement) ?? QualificationScopes.Warn;
        var reason = Clean(req.Reason);
        if (enforcement == QualificationScopes.Block && (reason is null || reason.Length < ReasonMin))
            throw new CodedException(422, IdentityR4Codes.ReasonRequired, "Say why this requirement blocks.");
        if (reason is { Length: > ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        var row = new QualificationRequirement
        {
            Id = Ids.New(), SubjectKind = kind, SubjectId = subjectId, SubjectCode = subjectCode, QualificationTypeId = type.Id, CheckAt = CheckAt(req.CheckAt),
            Enforcement = enforcement, EnforcementReason = enforcement == QualificationScopes.Block ? reason : null,
        };
        ApplyScope(row, req);
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(IdentityR4Events.RequirementCreated, IdentityR4EntityTypes.Requirement, row.Id, null, Snapshot(row, type.Name), reason), ct);
        return await GetAsync(row.Id, ct);
    }

    public async Task<RequirementView> UpdateAsync(Guid id, SaveRequirement req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can change qualification requirements.");
        var row = await db.Set<QualificationRequirement>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (row.RetiredAt is not null) throw new ConflictException("This requirement is retired.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "Send the row version you edited.");
        if (rv != row.RowVersion) throw Concurrent();
        // the subject and the type are fixed (tg_immutable_keys): a different one is a new row
        if ((Clean(req.SubjectKind) is { } k && k != row.SubjectKind) || (req.SubjectId is { } s && s != row.SubjectId)
            || (Clean(req.SubjectCode) is { } c && c != row.SubjectCode) || (req.QualificationTypeId is { } t && t != row.QualificationTypeId))
            throw new CodedException(422, IdentityR4Codes.RequirementInvalid, "The subject and the qualification type of a requirement cannot change: retire it and add a new one.");
        var enforcement = Enforcement(req.Enforcement) ?? row.Enforcement;
        var reason = Clean(req.Reason);
        if (reason is { Length: > ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        var flip = enforcement != row.Enforcement;
        if (flip && enforcement == QualificationScopes.Block && (reason is null || reason.Length < ReasonMin))
            throw new CodedException(422, IdentityR4Codes.ReasonRequired, "Say why this requirement blocks.");
        // Run 13 R4 (FLT-46-AC3, F505): a requirement a pack provisioned blocks only when it is checked at signing alone (the pack rule F505);
        // block at assignment, start or checkout stays warn (D6: assignment never blocks)
        var checkAtAfter = req.CheckAt is null ? row.CheckAt : CheckAt(req.CheckAt);
        // Gate 5 in-flight fix (orchestrator final-head review, RS roles): also when only checkAt changes on a row already on block (flip false),
        // or the row would be saved as block at assignment; legacy (non-pack) rows stay editable
        // Run 14 R7 (FX14-5, K12; M252): the durable pack_provisioned flag decides (the provisioned audit row is no longer read here, so an archived
        // audit row cannot reopen the door). Conservative (RS roles): any save that would leave a pack row on block with a check point other than
        // signing is refused, whatever was resent; an edit of a warn row that resends its unchanged checkAt is not affected (FX14-5-AC2)
        if (row.PackProvisioned && enforcement == QualificationScopes.Block && checkAtAfter.Any(c => c != QualificationScopes.AtSigning))
            throw new CodedException(422, IdentityR4Codes.RequirementInvalid, "A requirement of a pack blocks only at signing; at assignment it warns.");
        var typeName = await db.Set<QualificationType>().AsNoTracking().Where(x => x.Id == row.QualificationTypeId).Select(x => x.Name).SingleAsync(ct);
        var before = Snapshot(row, typeName);
        var oldEnforcement = row.Enforcement;
        var oldFields = Fields(row);
        ApplyScope(row, req);
        row.CheckAt = req.CheckAt is null ? row.CheckAt : CheckAt(req.CheckAt);
        row.Enforcement = enforcement;
        if (flip) row.EnforcementReason = enforcement == QualificationScopes.Block ? reason : (reason is { Length: >= ReasonMin } ? reason : null);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Concurrent();
        }

        if (flip)
        {
            await audit.WriteAsync(new AuditEntry(IdentityR4Events.RequirementEnforcementChanged, IdentityR4EntityTypes.Requirement, row.Id, new { enforcement = oldEnforcement },
                new { enforcement, qualification_type = typeName, subject_kind = row.SubjectKind, subject_id = row.SubjectId, subject_code = row.SubjectCode }, reason), ct);
        }

        if (!flip || oldFields != Fields(row))
            await audit.WriteAsync(new AuditEntry(IdentityR4Events.RequirementUpdated, IdentityR4EntityTypes.Requirement, row.Id, before, Snapshot(row, typeName), reason), ct);
        return await GetAsync(row.Id, ct);
    }

    public async Task<RequirementView> RetireAsync(Guid id, RetireRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can change qualification requirements.");
        var row = await db.Set<QualificationRequirement>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (row.RetiredAt is not null) throw new ConflictException("This requirement is already retired.");
        var reason = Clean(req.Reason);
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax) throw new ValidationException("reason", $"Say why, in {ReasonMin} to {ReasonMax} characters.");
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

        await audit.WriteAsync(new AuditEntry(IdentityR4Events.RequirementRetired, IdentityR4EntityTypes.Requirement, row.Id, new { retired = false },
            new { retired = true, subject_kind = row.SubjectKind, subject_id = row.SubjectId, subject_code = row.SubjectCode, qualification_type_id = row.QualificationTypeId }, reason), ct);
        return await GetAsync(row.Id, ct);
    }

    // ------------------------------------------------------------------------------------------------ support

    internal static CodedException Concurrent() => new(409, IdentityR4Codes.ConcurrentUpdate, IdentityR4Codes.ConcurrentUpdateText);

    private static (string Kind, Guid? Id, string? Code) SubjectShape(SaveRequirement req)
    {
        var kind = Clean(req.SubjectKind);
        var code = Clean(req.SubjectCode);
        var id = req.SubjectId is { } g && g != Guid.Empty ? g : (Guid?)null;
        if (kind is null || !QualificationScopes.SubjectKinds.Contains(kind, StringComparer.Ordinal))
            throw new CodedException(422, IdentityR4Codes.RequirementSubjectInvalid, "The subject is an asset class, a work order template, a checklist template, a permit template or a record type.");
        if (kind == QualificationScopes.SubjectRecordType ? code is null || id is not null : id is null || code is not null)
            throw new CodedException(422, IdentityR4Codes.RequirementSubjectInvalid, kind == QualificationScopes.SubjectRecordType
                ? "A record type is named by its code (subjectCode), not an id."
                : "This subject is named by its id (subjectId), not a code.");
        if (code is { Length: > 100 }) throw new CodedException(422, IdentityR4Codes.RequirementSubjectInvalid, "The record type code has at most 100 characters.");
        return (kind, id, code);
    }

    private async Task<QualificationType> TypeAsync(Guid? typeId, CancellationToken ct) =>
        typeId is { } t ? await db.Set<QualificationType>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == t && x.Status == "active", ct) ?? throw new NotFoundException("Qualification type")
            : throw new ValidationException("qualificationTypeId", "Choose the qualification type.");

    private async Task EnsureSubjectAsync(string kind, Guid? id, string? code, CancellationToken ct)
    {
        var found = kind switch
        {
            QualificationScopes.SubjectAssetClass => await db.Set<AssetClass>().AsNoTracking().AnyAsync(x => x.Id == id, ct),
            QualificationScopes.SubjectWorkOrderTemplate => await db.Set<WorkOrderTemplate>().AsNoTracking().AnyAsync(x => x.Id == id, ct),
            QualificationScopes.SubjectChecklistTemplate => await db.Set<ChecklistTemplate>().AsNoTracking().AnyAsync(x => x.Id == id, ct),
            QualificationScopes.SubjectPermitTemplate => await db.Set<PermitTemplate>().AsNoTracking().AnyAsync(x => x.Id == id, ct),
            _ => await db.Set<RecordType>().AsNoTracking().AnyAsync(x => x.Code == code, ct),
        };
        if (!found)
        {
            if (kind == QualificationScopes.SubjectRecordType) throw new CodedException(422, IdentityR4Codes.RequirementSubjectInvalid, "No record type has this code.");
            throw new NotFoundException(SubjectEntity);
        }
    }

    private static string? Enforcement(string? value)
    {
        var e = Clean(value);
        if (e is null) return null;
        if (e is not (QualificationScopes.Warn or QualificationScopes.Block)) throw new CodedException(422, IdentityR4Codes.RequirementInvalid, "The enforcement is warn or block.");
        return e;
    }

    private static string[] CheckAt(IReadOnlyList<string>? values)
    {
        if (values is null) return [QualificationScopes.AtAssignment, QualificationScopes.AtSigning];
        var list = values.Select(v => v?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).ToArray();
        if (list.Length == 0 || list.Any(v => v is not (QualificationScopes.AtAssignment or QualificationScopes.AtSigning)))
            throw new CodedException(422, IdentityR4Codes.RequirementInvalid, "Check at assignment, at signing, or both.");
        return list;
    }

    private static void ApplyScope(QualificationRequirement row, SaveRequirement req)
    {
        var kind = Clean(req.ScopeKind);
        var role = Clean(req.RoleCode);
        if (kind is not null && !QualificationScopes.Kinds.Contains(kind, StringComparer.Ordinal))
            throw new CodedException(422, IdentityR4Codes.RequirementInvalid, "The scope is a document, a procedure (pack record) or an asset class.");
        if (kind is null && (req.ScopeRefId is not null || req.ScopeRevision is not null))
            throw new CodedException(422, IdentityR4Codes.RequirementInvalid, "Choose what the scope is before naming it.");
        if (role is not null && !QualificationScopes.Roles.Contains(role, StringComparer.Ordinal))
            throw new CodedException(422, IdentityR4Codes.RequirementInvalid, "The role is authorized, affected or other.");
        if (req.ScopeRevision is < 1) throw new CodedException(422, IdentityR4Codes.RequirementInvalid, "The revision is a whole number from 1.");
        var slot = Clean(req.SlotCode);
        if (slot is { Length: > 60 }) throw new CodedException(422, IdentityR4Codes.RequirementInvalid, "The slot code has at most 60 characters.");
        row.ScopeKind = kind;
        row.ScopeRefId = kind is null ? null : req.ScopeRefId;
        row.ScopeRevision = kind is null ? null : req.ScopeRevision;
        row.RoleCode = role;
        row.SlotCode = slot;
    }

    private static string Fields(QualificationRequirement r) =>
        $"{r.ScopeKind}|{r.ScopeRefId}|{r.ScopeRevision}|{r.RoleCode}|{r.SlotCode}|{string.Join(',', r.CheckAt)}";

    private static object Snapshot(QualificationRequirement r, string typeName) => new
    {
        subject_kind = r.SubjectKind, subject_id = r.SubjectId, subject_code = r.SubjectCode, qualification_type_id = r.QualificationTypeId, qualification_type = typeName,
        scope_kind = r.ScopeKind, scope_ref_id = r.ScopeRefId, scope_revision = r.ScopeRevision, role_code = r.RoleCode, slot_code = r.SlotCode, check_at = r.CheckAt,
        enforcement = r.Enforcement,
    };

    private async Task<List<RequirementView>> ViewsAsync(IReadOnlyList<QualificationRequirement> rows, CancellationToken ct)
    {
        var typeIds = rows.Select(r => r.QualificationTypeId).Distinct().ToList();
        var names = await db.Set<QualificationType>().AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        return [.. rows.Select(r => new RequirementView(r.Id, r.SubjectKind, r.SubjectId, r.SubjectCode, r.QualificationTypeId, names.GetValueOrDefault(r.QualificationTypeId) ?? string.Empty,
            r.ScopeKind, r.ScopeRefId, r.ScopeRevision, r.RoleCode, r.SlotCode, r.CheckAt, r.Enforcement, r.EnforcementReason, r.RetiredAt, r.RetireReason, r.CreatedAt, r.RowVersion))];
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// Run 9 R4 (PEN-30-AC1 to AC7, K527): the requirement gate of <see cref="IQualificationGate"/>. The required set of a work order merges the
/// template's required_qualification_type_ids (the grounded gap: stored and now read, warn) with the live rows of its template, its asset lines'
/// classes, its checklists (step sources) and its permits; a record type's set is its rows (all slots, or the named slot). The signing check
/// reads the signer's qualifications inside a savepoint, so a failed lookup never aborts the signing transaction: it answers 409
/// qualification_unconfirmed on a block row (fail closed) and the warning on a warn row. Expiring is still current; expired, ended and
/// missing are gaps.
/// </summary>
public sealed class QualificationGate(AppDbContext db, IQualificationCheck check, IAuditWriter audit, IRefusalAudit refusals,
    Wrenchwell.Modules.Notifications.Contracts.IAudienceNotifier audience) : IQualificationGate
{
    private const string Savepoint = "ww_qualification_gate";
    private const string TemplateArray = "work_order_template";

    public async Task<IReadOnlyList<RequiredQualification>> ForWorkOrderAsync(Guid workOrderId, string? checkAt, CancellationToken ct = default)
    {
        var w = await db.Set<WorkOrder>().AsNoTracking().Where(x => x.Id == workOrderId).Select(x => new { x.Id, x.WorkOrderTemplateId }).SingleOrDefaultAsync(ct);
        if (w is null) return [];
        var found = new List<(Guid Type, string Enforcement, string Source, Guid? Row, string? Group)>();
        if (w.WorkOrderTemplateId is { } templateId)
        {
            var array = await db.Set<WorkOrderTemplate>().AsNoTracking().Where(t => t.Id == templateId).Select(t => t.RequiredQualificationTypeIds).SingleOrDefaultAsync(ct) ?? [];
            found.AddRange(array.Select(t => (t, QualificationScopes.Warn, TemplateArray, (Guid?)null, (string?)null)));
        }

        var classes = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                             join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                             where l.WorkOrderId == w.Id && l.RemovedAt == null
                             select a.AssetClassId).Distinct().ToListAsync(ct);
        var checklists = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => s.WorkOrderId == w.Id).Select(s => s.SourceTemplateId).Distinct().ToListAsync(ct);
        var permits = await db.Set<WorkOrderPermit>().AsNoTracking().Where(p => p.WorkOrderId == w.Id).Select(p => p.PermitTemplateId)
            .Union(db.Set<WorkOrderSafetyItem>().AsNoTracking().Where(i => i.WorkOrderId == w.Id && i.RemovedAt == null && i.PermitTemplateId != null).Select(i => i.PermitTemplateId!.Value))
            .Distinct().ToListAsync(ct);
        var template = w.WorkOrderTemplateId;
        var rows = await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(r => r.RetiredAt == null && r.SubjectId != null
                        && ((r.SubjectKind == QualificationScopes.SubjectWorkOrderTemplate && r.SubjectId == template)
                            || (r.SubjectKind == QualificationScopes.SubjectAssetClass && classes.Contains(r.SubjectId!.Value))
                            || (r.SubjectKind == QualificationScopes.SubjectChecklistTemplate && checklists.Contains(r.SubjectId!.Value))
                            || (r.SubjectKind == QualificationScopes.SubjectPermitTemplate && permits.Contains(r.SubjectId!.Value))))
            .ToListAsync(ct);
        found.AddRange(rows.Where(r => checkAt is null || r.CheckAt.Contains(checkAt)).Select(r => (r.QualificationTypeId, r.Enforcement, r.SubjectKind, (Guid?)r.Id, r.AnyOfGroup)));
        // Run 12 R4 (S9, SAF-09; QA17 finding): an asset_flag requirement on a flag an asset of the order carries. A row naming a procedure role
        // (role_code, the authorized-employee warning) is the scope-aware procedure check's (ProcedureQualificationCheck), never counted twice here.
        var assetIds = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w.Id && l.RemovedAt == null).Select(l => l.AssetId).ToListAsync(ct);
        var flags = await db.Set<AssetPackFlag>().AsNoTracking().Where(f => assetIds.Contains(f.AssetId) && f.ClearedAt == null).Select(f => f.PackFlagDefinitionId).Distinct().ToListAsync(ct);
        if (flags.Count > 0)
        {
            var flagRows = await db.Set<QualificationRequirement>().AsNoTracking()
                .Where(r => r.RetiredAt == null && r.SubjectKind == AssetFlagSubject && r.SubjectId != null && flags.Contains(r.SubjectId!.Value)).ToListAsync(ct);
            found.AddRange(flagRows.Where(r => (checkAt is null || r.CheckAt.Contains(checkAt)) && r.RoleCode == null)
                .Select(r => (r.QualificationTypeId, r.Enforcement, r.SubjectKind, (Guid?)r.Id, r.AnyOfGroup)));
        }

        return await MergeAsync(found, ct);
    }

    private const string AssetFlagSubject = "asset_flag";

    public async Task<IReadOnlyList<RequiredQualification>> ForRecordTypeAsync(string recordTypeCode, int? slotNo, string? checkAt, CancellationToken ct = default)
    {
        var slot = slotNo?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var rows = await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(r => r.RetiredAt == null && r.SubjectKind == QualificationScopes.SubjectRecordType && r.SubjectCode == recordTypeCode && (r.SlotCode == null || r.SlotCode == slot))
            .ToListAsync(ct);
        return await MergeAsync([.. rows.Where(r => checkAt is null || r.CheckAt.Contains(checkAt)).Select(r => (r.QualificationTypeId, r.Enforcement, r.SubjectKind, (Guid?)r.Id, r.AnyOfGroup))], ct);
    }

    public async Task<IReadOnlyList<RequiredQualification>> ForPermitTemplateAsync(Guid permitTemplateId, string? checkAt, CancellationToken ct = default)
    {
        var rows = await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(r => r.RetiredAt == null && r.SubjectKind == QualificationScopes.SubjectPermitTemplate && r.SubjectId == permitTemplateId)
            .ToListAsync(ct);
        return await MergeAsync([.. rows.Where(r => checkAt is null || r.CheckAt.Contains(checkAt)).Select(r => (r.QualificationTypeId, r.Enforcement, r.SubjectKind, (Guid?)r.Id, r.AnyOfGroup))], ct);
    }

    /// <summary>
    /// One entry per type; block wins over warn (PK2: per row, nothing global). Run 14 R6 (REF-61, REF-62; spec 5, M250): rows of an any-of
    /// group stay apart from the ungrouped ones: one entry per (group, type), carrying the group code, so the readers collapse each group to one
    /// OR requirement (<see cref="Groups"/>). A type required both alone and in a group is required alone (the stricter reading).
    /// </summary>
    private async Task<IReadOnlyList<RequiredQualification>> MergeAsync(List<(Guid Type, string Enforcement, string Source, Guid? Row, string? Group)> found, CancellationToken ct)
    {
        if (found.Count == 0) return [];
        var ids = found.Select(f => f.Type).Distinct().ToList();
        var names = await db.Set<QualificationType>().AsNoTracking().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        return [.. found.GroupBy(f => (f.Group, f.Type)).Select(g =>
        {
            var block = g.FirstOrDefault(x => x.Enforcement == QualificationScopes.Block);
            var pick = block.Source is null ? g.First() : block;
            return new RequiredQualification(g.Key.Type, names.GetValueOrDefault(g.Key.Type) ?? "Qualification", pick.Enforcement, pick.Source, pick.Row, g.Key.Group);
        }).OrderBy(r => r.AnyOfGroup ?? string.Empty, StringComparer.Ordinal).ThenBy(r => r.TypeName, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Run 14 R6: the any-of groups of a merged set (members in name order); a group blocks only when one of its rows blocks.</summary>
    public static IReadOnlyList<RequirementGroup> Groups(IReadOnlyList<RequiredQualification> required) =>
        [.. required.Where(r => r.AnyOfGroup is not null).GroupBy(r => r.AnyOfGroup!, StringComparer.Ordinal).Select(g => new RequirementGroup(g.Key,
            [.. g.Select(r => r.QualificationTypeId).Distinct()], [.. g.Select(r => r.TypeName).Distinct()],
            g.Any(r => r.Enforcement == QualificationScopes.Block) ? QualificationScopes.Block : QualificationScopes.Warn))];

    /// <summary>Run 14 R6: the ungrouped types of a merged set (a type also required alone stays here).</summary>
    public static IReadOnlyList<Guid> Ungrouped(IReadOnlyList<RequiredQualification> required) =>
        [.. required.Where(r => r.AnyOfGroup is null).Select(r => r.QualificationTypeId).Distinct()];

    public async Task CheckSigningAsync(Guid signerUserId, IReadOnlyList<RequiredQualification> required, string? acknowledgeReason, string subjectType, Guid subjectId, Guid? siteId,
        CancellationToken ct = default)
    {
        if (await CheckSigningDeferredAsync(signerUserId, required, acknowledgeReason, subjectType, subjectId, siteId, ct) is { } pending) await RecordOverrideAsync(pending, ct);
    }

    /// <inheritdoc/>
    public async Task RecordOverrideAsync(PendingQualificationOverride pending, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pending);
        await OverriddenAsync(pending.SignerUserId, [.. pending.Gaps.Select(g => (g.Required, g.Status))], pending.Reason, pending.SubjectType, pending.SubjectId, pending.SiteId, ct);
    }

    /// <inheritdoc/>
    public async Task<PendingQualificationOverride?> CheckSigningDeferredAsync(Guid signerUserId, IReadOnlyList<RequiredQualification> required, string? acknowledgeReason,
        string subjectType, Guid subjectId, Guid? siteId, CancellationToken ct = default)
    {
        if (required.Count == 0) return null;
        var reason = string.IsNullOrWhiteSpace(acknowledgeReason) ? null : acknowledgeReason.Trim();
        if (reason is { Length: > 1000 }) throw new ValidationException("qualificationAckReason", "Keep the reason to 1000 characters.");
        var (gaps, failed) = await LookupAsync(signerUserId, required, ct);
        var blocking = required.Where(r => r.Enforcement == QualificationScopes.Block).ToList();
        if (failed)
        {
            if (blocking.Count > 0) throw new CodedException(409, IdentityR4Codes.QualificationUnconfirmed, IdentityR4Codes.UnconfirmedText);
            if (reason is null)
            {
                throw new CodedException(409, IdentityR4Codes.QualificationWarning, $"{IdentityR4Codes.UnconfirmedText} Give a reason to sign anyway.",
                    new Dictionary<string, object?> { ["warnings"] = required.Select(r => new { typeName = r.TypeName, status = "unconfirmed" }).ToList() });
            }

            return new PendingQualificationOverride(signerUserId, [.. required.Select(r => new OverriddenQualificationGap(r, "unconfirmed"))], reason, subjectType, subjectId, siteId);
        }

        if (gaps.Count == 0) return null;
        var blocked = gaps.Where(g => g.Required.Enforcement == QualificationScopes.Block).ToList();
        if (blocked.Count > 0)
        {
            var listed = blocked.Select(b => $"{b.Required.TypeName} ({b.Status})").ToList();
            await refusals.WriteAsync(new AuditEntry(IdentityR4Events.SigningBlocked, subjectType, subjectId, null,
                new { signer_user_id = signerUserId, subject_type = subjectType, subject_id = subjectId, gaps = blocked.Select(b => new { type = b.Required.TypeName, b.Status }).ToList() },
                null, SiteId: siteId), ct);
            throw new CodedException(409, IdentityR4Codes.QualificationRequired, IdentityR4Codes.RequiredText(listed),
                new Dictionary<string, object?> { ["warnings"] = blocked.Select(b => new { typeName = b.Required.TypeName, status = b.Status }).ToList() });
        }

        if (reason is null)
        {
            throw new CodedException(409, IdentityR4Codes.QualificationWarning,
                "Qualification warning: " + string.Join(" ", gaps.Select(g => g.Message)) + " Give a reason to sign anyway.",
                new Dictionary<string, object?> { ["warnings"] = gaps.Select(g => new { typeName = g.Required.TypeName, status = g.Status, expiresOn = g.ExpiresOn }).ToList() });
        }

        return new PendingQualificationOverride(signerUserId, [.. gaps.Select(g => new OverriddenQualificationGap(g.Required, g.Status))], reason, subjectType, subjectId, siteId);
    }

    private sealed record Gap(RequiredQualification Required, string Status, DateOnly? ExpiresOn, string Message);

    /// <summary>The gaps of the signer (expired, ended or missing), read in a savepoint: a database error rolls back to it and reports failed.</summary>
    private async Task<(List<Gap> Gaps, bool Failed)> LookupAsync(Guid signer, IReadOnlyList<RequiredQualification> required, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
        try
        {
            var plain = required.Where(r => r.AnyOfGroup is null).ToList();
            var groups = Groups(required);
            var warnings = plain.Count == 0 ? [] : await check.CheckAssignmentAsync(signer, [.. plain.Select(r => r.QualificationTypeId)], ct);
            // Run 14 R6 (spec 5): a group is one OR requirement: one gap for the group (named by its first member's requirement), none when any member is held
            var groupWarnings = groups.Count == 0 ? [] : await check.CheckGroupsAsync(signer, groups, ct);
            if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            var byName = plain.GroupBy(r => r.TypeName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var gaps = warnings.Where(w => w.Status != "expiring" && byName.ContainsKey(w.TypeName))
                .Select(w => new Gap(byName[w.TypeName], w.Status, w.ExpiresOn, w.Message)).GroupBy(g => g.Required.QualificationTypeId).Select(g => g.First()).ToList();
            foreach (var gw in groupWarnings)
            {
                var g = groups.FirstOrDefault(x => string.Equals(QualificationService.GroupName(x), gw.TypeName, StringComparison.Ordinal));
                if (g is null) continue;
                var member = required.Where(r => r.AnyOfGroup == g.Code).OrderByDescending(r => r.Enforcement == QualificationScopes.Block).First();
                gaps.Add(new Gap(member with { TypeName = gw.TypeName }, gw.Status, null, gw.Message));
            }

            return (gaps, false);
        }
        catch (Exception e) when (IsDatabase(e))
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
            return ([], true);
        }
    }

    private static bool IsDatabase(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is PostgresException or NpgsqlException) return true;
        }

        return false;
    }

    private async Task OverriddenAsync(Guid signer, List<(RequiredQualification Required, string Status)> gaps, string reason, string subjectType, Guid subjectId, Guid? siteId,
        CancellationToken ct)
    {
        var written = await audit.WriteAsync(new AuditEntry(IdentityR4Events.SigningWarningOverridden, subjectType, subjectId, null,
            new { signer_user_id = signer, subject_type = subjectType, subject_id = subjectId, gaps = gaps.Select(g => new { type = g.Required.TypeName, status = g.Status }).ToList() },
            reason, SiteId: siteId), ct);
        await OverrideNoticeAsync(written.Id, signer, gaps, reason, subjectType, subjectId, siteId, ct);
    }

    /// <summary>
    /// Run 13 R4 (FLT-46-AC2, AC5; FL20; spec 4): the supervisor notice of a signing override. The requirement item of the pack content pinned
    /// at the record's site (found by its row's subject and type) names it: notify_on_override {type, record_fields}. The notice goes to the
    /// type's audience at the record's site (role holders, never the signer), once per override and requirement (dedupe key: the override audit id
    /// and the requirement row id; Run 13 fix round 2 A5: two requirements naming one notice type no longer collapse into one notice), with
    /// identity.qualification.override_notice_sent naming that id; both in the signing's transaction. The text names the signer, the record's
    /// title, the record fields the item lists and the reason (no hidden field: the item names only identification fields).
    /// </summary>
    private async Task OverrideNoticeAsync(Guid overrideAuditId, Guid signer, List<(RequiredQualification Required, string Status)> gaps, string reason, string subjectType,
        Guid subjectId, Guid? siteId, CancellationToken ct)
    {
        if (siteId is not { } site) return;
        var rows = gaps.Select(g => g.Required.RequirementId).OfType<Guid>().ToList();
        if (rows.Count == 0) return;
        var reqs = await db.Set<QualificationRequirement>().AsNoTracking().Where(r => rows.Contains(r.Id) && r.SubjectKind == QualificationScopes.SubjectRecordType).ToListAsync(ct);
        foreach (var req in reqs)
        {
            var packCode = await db.Set<RecordType>().AsNoTracking().Where(t => t.Code == req.SubjectCode).Select(t => t.PackCode).FirstOrDefaultAsync(ct);
            var packId = packCode is null ? null : await db.Set<Pack>().AsNoTracking().Where(p => p.Code == packCode).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
            if (packId is not { } pid) continue;
            var content = await PackContentPins.SwitchedOn(db, pid, site).Select(v => v.Content).FirstOrDefaultAsync(ct)
                          ?? await PackContentPins.SwitchedOn(db, pid, null).Select(v => v.Content).FirstOrDefaultAsync(ct);
            var typeName = await db.Set<QualificationType>().AsNoTracking().Where(t => t.Id == req.QualificationTypeId).Select(t => t.Name).SingleAsync(ct);
            var item = content is null ? null : (JsonNode.Parse(content)?["qualification_requirements"] as JsonArray ?? []).OfType<JsonObject>()
                .FirstOrDefault(i => (string?)i["subject_kind"] == req.SubjectKind && (string?)i["subject_ref"] == req.SubjectCode
                                     && string.Equals(((string?)i["qualification_type"]?["name"])?.Trim(), typeName, StringComparison.OrdinalIgnoreCase));
            if (item?["notify_on_override"] is not JsonObject notify || (string?)notify["type"] is not { Length: > 0 } noticeType) continue;
            var signerName = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == signer).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? string.Empty;
            var record = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == subjectId).Select(r => new { r.Title, r.Fields }).SingleOrDefaultAsync(ct);
            var values = record is null ? null : JsonNode.Parse(record.Fields) as JsonObject;
            var facts = (notify["record_fields"] as JsonArray ?? []).Select(f => (string?)f).OfType<string>()
                .Select(f => values?[f] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList();
            var subject = $"Signed without the {typeName} qualification: {record?.Title}";
            var body = $"{signerName} signed {record?.Title}{(facts.Count > 0 ? " (" + string.Join(", ", facts) + ")" : string.Empty)} without a current {typeName} qualification. Reason given: {reason}";
            var sent = await audience.NotifyAudienceAsync(noticeType, site, new Dictionary<string, string> { ["subject"] = subject, ["body"] = body }, subjectType, subjectId,
                $"{noticeType}:{overrideAuditId:N}:{req.Id:N}", [signer], ct); // fix round 2 (A5): one notice per requirement of the override
            await audit.WriteAsync(new AuditEntry(IdentityFleetR4Events.OverrideNoticeSent, subjectType, subjectId, null,
                new { override_audit_id = overrideAuditId, notification_type = noticeType, recipients = sent, signer_user_id = signer, qualification_type = typeName }, null, SiteId: site), ct);
        }
    }
}

/// <summary>
/// Run 9 R4 (PEN-29-AC2, <see cref="IQualificationScopeRevisionPort"/>): a new revision of a scope flags the valid qualifications of earlier
/// revisions with retraining_for_revision (once per revision; they stay valid), audits identity.qualification.retraining_flagged and tells
/// the person and the Supervisor/Approver holders at the person's sites (qualification_retraining_needed). Runs in the revision's transaction.
/// </summary>
public sealed class QualificationScopeRevisions(AppDbContext db, IAuditWriter audit, INotifier notifier, IClock clock) : IQualificationScopeRevisionPort
{
    public const string Notice = "qualification_retraining_needed";

    public async Task RevisionRaisedAsync(string scopeKind, Guid scopeRefId, int newRevision, string scopeName, CancellationToken ct = default)
    {
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var endedFloor = Wrenchwell.SharedKernel.QualificationEndedRule.CurrentEndedFloor(today); // Run 16 R3 (FX16-2)
        var rows = await db.Set<Qualification>().Where(q => q.ScopeKind == scopeKind && q.ScopeRefId == scopeRefId && q.ScopeRevision != null && q.ScopeRevision < newRevision
                                                            && QualificationStatus.NotTerminal.Contains(q.Status) && (q.EndedOn == null || q.EndedOn >= endedFloor)
                                                            && (q.RetrainingForRevision == null || q.RetrainingForRevision < newRevision)).ToListAsync(ct);
        if (rows.Count == 0) return;
        var typeIds = rows.Select(r => r.QualificationTypeId).Distinct().ToList();
        var types = await db.Set<QualificationType>().AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var userIds = rows.Select(r => r.UserId).Distinct().ToList();
        var people = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        foreach (var q in rows)
        {
            var old = q.RetrainingForRevision;
            q.RetrainingForRevision = newRevision;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(IdentityR4Events.RetrainingFlagged, IdentityR4EntityTypes.Qualification, q.Id, new { retraining_for_revision = old },
                new { retraining_for_revision = newRevision, scope_kind = scopeKind, scope_ref_id = scopeRefId, scope_revision = q.ScopeRevision, user_id = q.UserId }), ct);
            var to = new List<Guid> { q.UserId };
            to.AddRange((await SupervisorsOfAsync(q.UserId, ct)).Where(s => s != q.UserId));
            var data = new Dictionary<string, string>
            {
                ["qualification"] = types.GetValueOrDefault(q.QualificationTypeId) ?? "Qualification", ["name"] = people.GetValueOrDefault(q.UserId) ?? string.Empty, ["scope"] = scopeName,
                ["revision"] = newRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["held_revision"] = q.ScopeRevision?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            };
            await notifier.NotifyAsync(new NotifyRequest(Notice, [.. to.Distinct()], data, IdentityR4EntityTypes.Qualification, q.Id, $"{Notice}:{q.Id:N}:{newRevision}"), ct);
        }
    }

    /// <summary>"Her supervisor" (PEN-29-AC2, S2): the active holders of the baseline Supervisor/Approver role at one of the person's sites.</summary>
    private async Task<List<Guid>> SupervisorsOfAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var supervisorRole = BaselineRoles.Supervisor.ToLowerInvariant();
        var roleIds = await db.Set<Role>().AsNoTracking().Where(r => r.NameNormalized == supervisorRole && r.Status == "active").Select(r => r.Id).ToListAsync(ct);
        if (roleIds.Count == 0) return [];
        var mine = await ScopesOfAsync(db.Set<RoleAssignment>().AsNoTracking().Where(a => a.UserId == userId), now, ct);
        var holders = await (from a in db.Set<RoleAssignment>().AsNoTracking()
                             join u in db.Set<AppUser>().AsNoTracking() on a.UserId equals u.Id
                             where roleIds.Contains(a.RoleId) && u.Status == "active" && a.RevokedBy == null && a.EffectiveFrom <= now && (a.EffectiveTo == null || a.EffectiveTo > now)
                             select new { a.UserId, a.SiteScopeId }).ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var h in holders)
        {
            var (all, sites) = await ScopeAsync(h.SiteScopeId, ct);
            if (all || mine.All || sites.Overlaps(mine.Sites)) result.Add(h.UserId);
        }

        return [.. result.Distinct()];
    }

    private async Task<(bool All, HashSet<Guid> Sites)> ScopesOfAsync(IQueryable<RoleAssignment> assignments, DateTimeOffset now, CancellationToken ct)
    {
        var scopeIds = await assignments.Where(a => a.RevokedBy == null && a.EffectiveFrom <= now && (a.EffectiveTo == null || a.EffectiveTo > now)).Select(a => a.SiteScopeId).Distinct()
            .ToListAsync(ct);
        var all = false;
        var sites = new HashSet<Guid>();
        foreach (var id in scopeIds)
        {
            var (a, s) = await ScopeAsync(id, ct);
            all |= a;
            sites.UnionWith(s);
        }

        return (all, sites);
    }

    private async Task<(bool All, HashSet<Guid> Sites)> ScopeAsync(Guid scopeId, CancellationToken ct)
    {
        var all = await db.Set<SiteScope>().AsNoTracking().Where(s => s.Id == scopeId).Select(s => s.AppliesToAll).SingleOrDefaultAsync(ct);
        if (all) return (true, []);
        return (false, (await db.Set<SiteScopeSite>().AsNoTracking().Where(s => s.SiteScopeId == scopeId).Select(s => s.SiteId).ToListAsync(ct)).ToHashSet());
    }
}
