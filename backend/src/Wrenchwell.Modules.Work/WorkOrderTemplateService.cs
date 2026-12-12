using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Work order templates (Run 3 R4a, F60; Functional Spec Checklists v1 section 4.1, WorkOrders spec 7.1 "Start from template")
/// and permit templates (definitions only; spec 4.1 and 8; F54). Organization-wide configuration: the route markers decide
/// (work order templates: view to read, checklists.edit to change; permit templates: checklists.administer to change).
/// Retired, never deleted; every change is audited in the request's transaction.
/// </summary>
public sealed class WorkOrderTemplateService(AppDbContext db, IAuditWriter audit, IActorContext actor, IClock clock, WorkAccess access, IRefusalAudit refusals)
{
    private const string Entity = "Work order template";
    private const string PermitEntity = "Permit template";
    private const int NameMax = 200;
    private const int TitleMin = 3;
    private const int TitleMax = 200;
    private const int DescriptionMax = 4000;
    private const int QualificationsMax = 50;
    private const int ReasonMax = 1000;
    private const decimal HoursMax = 9_999_999.99m; // numeric(9,2)
    private const int ValidityHoursMax = 8784; // permit_template.validity_hours CHECK (one leap year)
    private const int Conflict = 409;
    private const int Unprocessable = 422;

    // ------------------------------------------------------------------------------------------------ work order templates

    public async Task<IReadOnlyList<WorkOrderTemplateView>> ListAsync(string? status, CancellationToken ct = default)
    {
        var rows = db.Set<WorkOrderTemplate>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) rows = rows.Where(t => t.Status == status);
        return await ViewsAsync(await rows.OrderBy(t => t.Name).ToListAsync(ct), ct);
    }

    public async Task<WorkOrderTemplateView> GetAsync(Guid id, CancellationToken ct = default) =>
        (await ViewsAsync([await FindAsync(id, ct)], ct))[0];

    public async Task<WorkOrderTemplateView> CreateAsync(SaveWorkOrderTemplate req, CancellationToken ct = default)
    {
        if (req.Id is { } clientId && !Ids.IsVersion7(clientId)) throw new ValidationException("id", "The id must be a version 7 UUID.");
        var t = new WorkOrderTemplate { Id = req.Id ?? Ids.New(), Status = ChecklistValues.Active };
        await ApplyAsync(t, req, ct);
        db.Add(t);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.WorkOrderTemplateCreated, ChecklistEntityTypes.WorkOrderTemplate, t.Id, null, Snapshot(t)), ct);
        return await GetAsync(t.Id, ct);
    }

    public async Task<WorkOrderTemplateView> UpdateAsync(Guid id, SaveWorkOrderTemplate req, CancellationToken ct = default)
    {
        var t = await FindAsync(id, ct, track: true);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != t.RowVersion) throw new ConcurrencyException(await GetAsync(t.Id, ct));
        if (t.Status != ChecklistValues.Active) throw new ConflictException("This work order template is retired and cannot be changed.");
        var old = Snapshot(t);
        await ApplyAsync(t, req, ct);
        db.Entry(t).Property(x => x.UpdatedBy).IsModified = true;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.WorkOrderTemplateUpdated, ChecklistEntityTypes.WorkOrderTemplate, t.Id, old, Snapshot(t)), ct);
        return await GetAsync(t.Id, ct);
    }

    public async Task<WorkOrderTemplateView> RetireAsync(Guid id, RetireTemplateRequest req, CancellationToken ct = default)
    {
        var t = await FindAsync(id, ct, track: true);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != t.RowVersion) throw new ConcurrencyException(await GetAsync(t.Id, ct));
        if (t.Status != ChecklistValues.Active) throw new ConflictException("This work order template is already retired.");
        var reason = Reason(req.Reason);
        t.Status = ChecklistValues.Retired;
        t.RetiredAt = clock.UtcNow;
        t.RetiredBy = Me;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.WorkOrderTemplateRetired, ChecklistEntityTypes.WorkOrderTemplate, t.Id, new { status = ChecklistValues.Active },
            new { status = t.Status, name = t.Name }, reason), ct);
        return await GetAsync(t.Id, ct);
    }

    private async Task ApplyAsync(WorkOrderTemplate t, SaveWorkOrderTemplate req, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var name = WorkOrderService.Clean(req.Name);
        if (name is null) errors["name"] = ["Enter a name."];
        else if (name.Length > NameMax) errors["name"] = [$"Keep the name to {NameMax} characters."];
        var title = WorkOrderService.Clean(req.Title);
        if (title is null) errors["title"] = ["Enter the work order title."];
        else if (title.Length is < TitleMin or > TitleMax) errors["title"] = [$"Use {TitleMin} to {TitleMax} characters."];
        var description = WorkOrderService.Clean(req.Description);
        if (description is { Length: > DescriptionMax }) errors["description"] = [$"Keep the description to {DescriptionMax} characters."];
        if (req.EstimatedHours is < 0 or > HoursMax) errors["estimatedHours"] = ["Estimated hours cannot be negative or that large."];
        var qualifications = (req.RequiredQualificationTypeIds ?? []).Distinct().ToArray();
        if (qualifications.Length > QualificationsMax) errors["requiredQualificationTypeIds"] = [$"Name at most {QualificationsMax} qualification types."];
        if (errors.Count > 0) throw new ValidationException(errors);

        if (req.TypeId is { } type && !await InListAsync(type, ConfigListNames.WorkOrderType, ct)) errors["typeId"] = ["Choose a type from the list."];
        if (req.PriorityId is { } priority && !await InListAsync(priority, WorkOrderLists.Priority.ToLowerInvariant(), ct)) errors["priorityId"] = ["Choose a priority from the list."];
        if (req.AssetClassId is { } cls && !await db.Set<AssetClass>().AnyAsync(c => c.Id == cls, ct)) errors["assetClassId"] = ["Choose an asset class of this organization."];
        if (req.ChecklistTemplateId is { } checklist && !await db.Set<ChecklistTemplate>().AnyAsync(c => c.Id == checklist && c.Status == ChecklistValues.Active, ct))
        {
            errors["checklistTemplateId"] = ["Choose an active checklist template of this organization."];
        }

        if (qualifications.Length > 0 && await db.Set<QualificationType>().CountAsync(q => qualifications.Contains(q.Id), ct) != qualifications.Length)
        {
            errors["requiredQualificationTypeIds"] = ["Choose qualification types of this organization."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var lower = name!.ToLowerInvariant();
        if (await db.Set<WorkOrderTemplate>().AnyAsync(x => x.Status == ChecklistValues.Active && x.Name.ToLower() == lower && x.Id != t.Id, ct))
        {
            throw new ValidationException("name", "An active work order template already has this name.");
        }

        t.Name = name;
        t.Title = title!;
        t.Description = description;
        t.TypeId = req.TypeId;
        t.PriorityId = req.PriorityId;
        t.AssetClassId = req.AssetClassId;
        t.EstimatedHours = req.EstimatedHours;
        t.ChecklistTemplateId = req.ChecklistTemplateId;
        t.RequiredQualificationTypeIds = qualifications;
        t.PlannedWork = req.PlannedWork ?? false;
    }

    private static object Snapshot(WorkOrderTemplate t) => new
    {
        name = t.Name, title = t.Title, type_id = t.TypeId, priority_id = t.PriorityId, asset_class_id = t.AssetClassId, estimated_hours = t.EstimatedHours,
        checklist_template_id = t.ChecklistTemplateId, required_qualification_type_ids = t.RequiredQualificationTypeIds, planned_work = t.PlannedWork, status = t.Status,
    };

    internal async Task<List<WorkOrderTemplateView>> ViewsAsync(IReadOnlyList<WorkOrderTemplate> rows, CancellationToken ct)
    {
        var valueIds = rows.SelectMany(r => new[] { r.TypeId, r.PriorityId }).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var values = await db.Set<ConfigListValue>().AsNoTracking().Where(v => valueIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var classIds = rows.Where(r => r.AssetClassId != null).Select(r => r.AssetClassId!.Value).Distinct().ToList();
        var classes = await db.Set<AssetClass>().AsNoTracking().Where(c => classIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var checklistIds = rows.Where(r => r.ChecklistTemplateId != null).Select(r => r.ChecklistTemplateId!.Value).Distinct().ToList();
        var checklists = await db.Set<ChecklistTemplate>().AsNoTracking().Where(c => checklistIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return [.. rows.Select(t => new WorkOrderTemplateView(t.Id, t.Name, t.Title, t.Description, t.TypeId, t.TypeId is { } ty ? values.GetValueOrDefault(ty) : null, t.PriorityId,
            t.PriorityId is { } p ? values.GetValueOrDefault(p) : null, t.AssetClassId, t.AssetClassId is { } c ? classes.GetValueOrDefault(c) : null, t.EstimatedHours,
            t.ChecklistTemplateId, t.ChecklistTemplateId is { } ch ? checklists.GetValueOrDefault(ch) : null, t.RequiredQualificationTypeIds, t.PlannedWork, t.Status, t.RetiredAt,
            t.RowVersion))];
    }

    private async Task<WorkOrderTemplate> FindAsync(Guid id, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<WorkOrderTemplate>() : db.Set<WorkOrderTemplate>().AsNoTracking();
        return await q.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException(Entity);
    }

    // ------------------------------------------------------------------------------------------------ permit templates

    public async Task<IReadOnlyList<PermitTemplateView>> PermitsAsync(bool? active, CancellationToken ct = default)
    {
        var rows = db.Set<PermitTemplate>().AsNoTracking();
        if (active is { } a) rows = rows.Where(p => p.Active == a);
        return [.. (await rows.OrderBy(p => p.Name).ToListAsync(ct)).Select(PermitView)];
    }

    /// <summary>Run 9 R5 (T2): the permit template with its versions (newest first).</summary>
    public async Task<PermitTemplateDetailView> PermitAsync(Guid id, CancellationToken ct = default)
    {
        var p = await FindPermitAsync(id, ct);
        var versions = await db.Set<PermitTemplateVersion>().AsNoTracking().Where(v => v.PermitTemplateId == id).OrderByDescending(v => v.VersionNo).ToListAsync(ct);
        return new PermitTemplateDetailView(p.Id, p.Name, p.LegallyRequired, p.ValidityHours, p.RequiresNumber, p.Active, p.PackId, p.RetiredAt, p.RowVersion,
            [.. versions.Select(PermitRules.View)]);
    }

    public async Task<PermitTemplateView> CreatePermitAsync(SavePermitTemplate req, CancellationToken ct = default)
    {
        // Run 9 R5 (PEN-34-AC7, RS): the hard-stop flag (legally required) is a protected attribute; only a person sets it, refused before any lookup
        ProtectedAttributeGuard.EnsurePerson(actor.ActorKind);
        if (req.Id is { } clientId && !Ids.IsVersion7(clientId)) throw new ValidationException("id", "The id must be a version 7 UUID.");
        var p = new PermitTemplate { Id = req.Id ?? Ids.New(), Active = true };
        await ApplyPermitAsync(p, req, ct);
        db.Add(p);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.PermitTemplateCreated, ChecklistEntityTypes.PermitTemplate, p.Id, null, PermitSnapshot(p)), ct);
        return PermitView(p);
    }

    /// <summary>Run 13 R5 FX13-4 CSE-21 (RS-20): the refusal of a LegallyRequired change by the template's last editor.</summary>
    public const string LegalFlagSecondPerson = "legal_flag_second_person_required";

    public const string LegalFlagSecondPersonText = "A second person with approval rights must change this flag.";

    /// <summary>Run 13 R5 FX13-4 CSE-21 (spec 7): the legal flag changed by a second person (old, new, approver, author).</summary>
    public const string LegalFlagChanged = "workorders.legalflag.changed";

    /// <summary>Run 13 Gate 4 (CS13-12, relay item 6): a refused LegallyRequired change (no approve right, or the author of the flag's current value), in its own unit.</summary>
    public const string LegalFlagRefused = "workorders.legalflag.refused";

    /// <summary>Run 13 Gate 4 (CS13-12): the refusal text of a LegallyRequired change by a person without work_orders.approve on every site.</summary>
    public const string LegalFlagApproveText = "Changing whether a permit is legally required needs the right to approve work order templates on every site.";

    public async Task<PermitTemplateView> UpdatePermitAsync(Guid id, SavePermitTemplate req, CancellationToken ct = default)
    {
        // Run 9 R5 (PEN-34-AC7, RS): an AI, automation, import or service actor is refused 403 protected_attribute_person_only before any lookup;
        // Run 12 R2 (SAF-01 AC6, SAF-50 AC7, S27, F502): the hard stop and the selector of a permit template are a person's: the refusal writes ONE
        // records.regulatedaction.refused row in its own unit
        if (!ProtectedAttributeGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, ChecklistEntityTypes.PermitTemplate, id, null,
                new
                {
                    actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "template_update", subject_kind = RegulatedSubjects.Permit,
                    permit_template_id = id, reason = "human_only", code = ProtectedAttributeGuard.Code,
                }), ct);
            ProtectedAttributeGuard.EnsurePerson(actor.ActorKind, actor.Source);
        }

        var p = await FindPermitAsync(id, ct, track: true);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != p.RowVersion) throw new ConcurrencyException(PermitView(p));
        if (!p.Active) throw new ConflictException("This permit template is retired and cannot be changed.");
        var old = PermitSnapshot(p);
        var hardStopBefore = p.LegallyRequired;
        // Run 13 Gate 4 (relay item 6): the author is the person who set the flag's current value (the latest hard-stop change row of the template,
        // else its creator), not the template's last editor: a rename by someone else never lets that person flip it back alone. Code review round 2
        // (CR2-3): the creator only when the template was created LegallyRequired true; a default false flag has no author (null), read here
        // before the change is applied
        var author = await LegalFlagAuthorAsync(p, ct);
        if (req.LegallyRequired is { } legal && legal != hardStopBefore)
        {
            // Run 13 Gate 4 (CS13-12; Tier 1 candidate: the permit hard stop): the second person also holds the approve verb at the template's scope
            // (work_orders.approve on every site: templates are organization-wide), else 403; both refusals write one row in their own unit
            if (await access.SitesAsync(Wrenchwell.Modules.Access.Contracts.Areas.WorkOrders, Wrenchwell.Modules.Access.Contracts.Actions.Approve, ct) is not null)
            {
                await LegalFlagRefusedAsync(p, legal, author, "approve_right_missing", ct);
                throw new ForbiddenException(LegalFlagApproveText);
            }

            // Run 13 R5 FX13-4 CSE-21 (ruling RS-20): the LegallyRequired flag is changed by a second person, never by its author; nothing is written
            if (author == actor.ActorId)
            {
                await LegalFlagRefusedAsync(p, legal, author, LegalFlagSecondPerson, ct);
                throw new CodedException(Conflict, LegalFlagSecondPerson, LegalFlagSecondPersonText);
            }
        }
        var selectorBefore = new { selector_group = p.SelectorGroup, selector_flag_code = p.SelectorFlagCode, selector_when_flag = p.SelectorWhenFlag };
        await ApplyPermitAsync(p, req, ct);
        var selectorChanged = ApplySelector(p, req);
        db.Entry(p).Property(x => x.UpdatedBy).IsModified = true;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.PermitTemplateUpdated, ChecklistEntityTypes.PermitTemplate, p.Id, old, PermitSnapshot(p)), ct);
        if (selectorChanged)
        {
            // Run 12 R2 (S17j, F513): the mode selector is data a person changes (the person-only guard ran first); old and new in the row
            await audit.WriteAsync(new AuditEntry(PermitTemplateR12Events.SelectorChanged, ChecklistEntityTypes.PermitTemplate, p.Id, selectorBefore,
                new { selector_group = p.SelectorGroup, selector_flag_code = p.SelectorFlagCode, selector_when_flag = p.SelectorWhenFlag, name = p.Name }, null,
                FieldName: "selector"), ct);
        }
        if (hardStopBefore != p.LegallyRequired)
        {
            // Run 9 R5 (PEN-34-AC7): the hard-stop change by a person, old and new value in the row (published versions keep the value they copied)
            await audit.WriteAsync(new AuditEntry(PermitR5Events.HardStopChanged, ChecklistEntityTypes.PermitTemplate, p.Id, new { legally_required = hardStopBefore },
                new { legally_required = p.LegallyRequired, name = p.Name }, null, FieldName: "legally_required"), ct);
            // Run 13 R5 FX13-4 CSE-21 (RS-20): the second person's change, with the approver (this actor) and the author (the last editor before)
            await audit.WriteAsync(new AuditEntry(LegalFlagChanged, ChecklistEntityTypes.PermitTemplate, p.Id, new { legally_required = hardStopBefore },
                new { legally_required = p.LegallyRequired, approver_user_id = actor.ActorId, author_user_id = author, name = p.Name }, null, FieldName: "legally_required"), ct);
        }

        if (req.Active == false) return await RetirePermitAsync(p.Id, new RetireTemplateRequest("Set inactive", p.RowVersion), ct);
        return PermitView(p);
    }

    /// <summary>
    /// Run 13 Gate 4 (relay item 6): who set the LegallyRequired value in force: the actor of the template's latest hard-stop change. Run 13 Gate 4
    /// code review round 2 (CR2-3, Developer ruling): with no hard-stop change row the value in force is the value the template was created with
    /// (every later change writes that row); its creator is its author only when it was created LegallyRequired true. A template created with the
    /// default false has no author: turning it on needs the approve verb on every site but no prior-author check; turning it off is always a
    /// person other than the author of the true value.
    /// </summary>
    private async Task<Guid?> LegalFlagAuthorAsync(PermitTemplate p, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<Guid?>($"""
            SELECT actor_id AS "Value" FROM audit.audit_event
            WHERE action = {PermitR5Events.HardStopChanged} AND entity_type = {ChecklistEntityTypes.PermitTemplate} AND entity_id = {p.Id}
            ORDER BY seq DESC LIMIT 1
            """).ToListAsync(ct);
        if (rows.Count > 0 && rows[0] is { } a) return a;
        return p.LegallyRequired ? p.CreatedBy : null;
    }

    private Task LegalFlagRefusedAsync(PermitTemplate p, bool requested, Guid? author, string code, CancellationToken ct) =>
        refusals.WriteAsync(new AuditEntry(LegalFlagRefused, ChecklistEntityTypes.PermitTemplate, p.Id, new { legally_required = p.LegallyRequired },
            new { requested_legally_required = requested, actor_user_id = actor.ActorId, author_user_id = author, code, name = p.Name }, null, FieldName: "legally_required"), ct);

    public async Task<PermitTemplateView> RetirePermitAsync(Guid id, RetireTemplateRequest req, CancellationToken ct = default)
    {
        var p = await FindPermitAsync(id, ct, track: true);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != p.RowVersion) throw new ConcurrencyException(PermitView(p));
        if (!p.Active) throw new ConflictException("This permit template is already retired.");
        var reason = Reason(req.Reason);
        p.Active = false;
        p.RetiredAt = clock.UtcNow;
        p.RetiredBy = Me;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.PermitTemplateRetired, ChecklistEntityTypes.PermitTemplate, p.Id, new { active = true }, new { active = false, name = p.Name }, reason), ct);
        return PermitView(p);
    }

    private async Task ApplyPermitAsync(PermitTemplate p, SavePermitTemplate req, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var name = WorkOrderService.Clean(req.Name);
        if (name is null) errors["name"] = ["Enter a name."];
        else if (name.Length > NameMax) errors["name"] = [$"Keep the name to {NameMax} characters."];
        if (req.ValidityHours is < 1 or > ValidityHoursMax) errors["validityHours"] = [$"Use 1 to {ValidityHoursMax} hours, or leave it empty."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var lower = name!.ToLowerInvariant();
        if (await db.Set<PermitTemplate>().AnyAsync(x => x.Active && x.Name.ToLower() == lower && x.Id != p.Id, ct))
        {
            throw new ValidationException("name", "An active permit template already has this name.");
        }

        p.Name = name;
        p.LegallyRequired = req.LegallyRequired ?? p.LegallyRequired;
        p.ValidityHours = req.ValidityHours;
        p.RequiresNumber = req.RequiresNumber ?? p.RequiresNumber;
    }

    /// <summary>Run 12 R2 (S17j): the selector trio when the request names it (all three or none; 422 otherwise); true when it changed.</summary>
    private static bool ApplySelector(PermitTemplate p, SavePermitTemplate req)
    {
        var group = WorkOrderService.Clean(req.SelectorGroup);
        var flag = WorkOrderService.Clean(req.SelectorFlagCode);
        if (group is null && flag is null && req.SelectorWhenFlag is null) return false;
        if (group is null || flag is null || req.SelectorWhenFlag is null)
            throw new ValidationException("selectorGroup", "A selector names its group, the flag that decides and the flag value that picks this template.");
        if (group == p.SelectorGroup && flag == p.SelectorFlagCode && req.SelectorWhenFlag == p.SelectorWhenFlag) return false;
        p.SelectorGroup = group;
        p.SelectorFlagCode = flag;
        p.SelectorWhenFlag = req.SelectorWhenFlag;
        return true;
    }

    private static object PermitSnapshot(PermitTemplate p) => new
    {
        name = p.Name, legally_required = p.LegallyRequired, validity_hours = p.ValidityHours, requires_number = p.RequiresNumber, active = p.Active,
    };

    private static PermitTemplateView PermitView(PermitTemplate p) =>
        new(p.Id, p.Name, p.LegallyRequired, p.ValidityHours, p.RequiresNumber, p.Active, p.PackId, p.RetiredAt, p.RowVersion);

    private async Task<PermitTemplate> FindPermitAsync(Guid id, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<PermitTemplate>() : db.Set<PermitTemplate>().AsNoTracking();
        return await q.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException(PermitEntity);
    }

    // ------------------------------------------------------------------------------------------------ permit template versions (Run 9 R5, D15, T2)

    /// <summary>POST /checklists/permit-templates/{id}/versions: a draft version (the next number); audited checklists.permittemplateversion.drafted.</summary>
    public async Task<PermitTemplateVersionView> DraftVersionAsync(Guid templateId, SavePermitTemplateVersion req, CancellationToken ct = default)
    {
        ProtectedAttributeGuard.EnsurePerson(actor.ActorKind);
        var p = await FindPermitAsync(templateId, ct);
        if (!p.Active) throw new ConflictException("This permit template is retired; it takes no new versions.");
        var v = new PermitTemplateVersion { Id = Ids.New(), PermitTemplateId = p.Id, State = R5Values.VersionDraft };
        PermitRules.Apply(v, req);
        EnsureOfflineReason(v, p);
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"checklists:permittemplateversion:" + org + ":" + p.Id}, 0))", ct);
        v.VersionNo = (await db.Set<PermitTemplateVersion>().Where(x => x.PermitTemplateId == p.Id).Select(x => (int?)x.VersionNo).MaxAsync(ct) ?? 0) + 1;
        db.Add(v);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PermitR5Events.VersionDrafted, PermitR5EntityTypes.Version, v.Id, null, PermitRules.Snapshot(v, p.Name)), ct);
        return PermitRules.View(v);
    }

    /// <remarks>
    /// Run 12 R2 (SAF-01 AC5, QA item 11): a version of a PACK template is read by a caller who sees a site where that pack is on (the
    /// organization's switch, or a site switch at one of the caller's checklists.view sites); otherwise, like another organization's or an
    /// unknown id, the same 404. A template of the organization's own (no pack) keeps the route's rule.
    /// </remarks>
    public async Task<PermitTemplateVersionView> VersionAsync(Guid id, CancellationToken ct = default)
    {
        var v = await FindVersionAsync(id, ct);
        var packId = await db.Set<PermitTemplate>().AsNoTracking().Where(t => t.Id == v.PermitTemplateId).Select(t => t.PackId).SingleOrDefaultAsync(ct);
        if (packId is { } pack && !await PackVisibleAsync(pack, ct)) throw new NotFoundException("Permit template version");
        return PermitRules.View(v);
    }

    private async Task<bool> PackVisibleAsync(Guid packId, CancellationToken ct)
    {
        var on = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.PackId == packId && s.EffectiveTo == null && s.State == "on").Select(s => s.SiteId).ToListAsync(ct);
        if (on.Count == 0) return false;
        var sites = await access.SitesAsync(Wrenchwell.Modules.Access.Contracts.Areas.Checklists, Wrenchwell.Modules.Access.Contracts.Actions.View, ct);
        return sites is null || on.Any(s => s is null || sites.Contains(s.Value));
    }

    /// <summary>
    /// Run 12 R2c (SAF-52 AC2, S17m): an offline start on a legally required (hard-stop) template needs its recorded reason at every save, a
    /// draft included (the database CHECK decides only once the version carries hard_stop at publish): 422 offline_reason_required, nothing saved.
    /// </summary>
    private static void EnsureOfflineReason(PermitTemplateVersion v, PermitTemplate template)
    {
        if (v.OfflineStartAllowed && (v.HardStop ?? template.LegallyRequired) && v.OfflineReason is null)
        {
            throw new CodedException(Unprocessable, PermitR12Codes.OfflineReasonRequired, "An offline start on a legally required permit needs its reason.",
                new Dictionary<string, object?> { ["field"] = "offlineReason" });
        }
    }

    /// <summary>PUT /checklists/permit-template-versions/{id}: a draft only; a published or retired version is frozen (409 permit_template_version_frozen).</summary>
    public async Task<PermitTemplateVersionView> UpdateVersionAsync(Guid id, SavePermitTemplateVersion req, CancellationToken ct = default)
    {
        ProtectedAttributeGuard.EnsurePerson(actor.ActorKind);
        var v = await FindVersionAsync(id, ct, track: true);
        if (v.State != R5Values.VersionDraft)
            throw new CodedException(Conflict, PermitR5Codes.VersionFrozen, $"Version {v.VersionNo} is {v.State}; its content no longer changes. Draft a new version.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != v.RowVersion) throw new ConcurrencyException(PermitRules.View(v));
        var before = PermitRules.Snapshot(v, null);
        var offlineBefore = new { offline_start_allowed = v.OfflineStartAllowed, offline_staleness_minutes = v.OfflineStalenessMinutes, offline_reason = v.OfflineReason };
        PermitRules.Apply(v, req);
        EnsureOfflineReason(v, await FindPermitAsync(v.PermitTemplateId, ct));
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PermitR5Events.VersionUpdated, PermitR5EntityTypes.Version, v.Id, before, PermitRules.Snapshot(v, null)), ct);
        if (offlineBefore.offline_start_allowed != v.OfflineStartAllowed || offlineBefore.offline_staleness_minutes != v.OfflineStalenessMinutes
            || offlineBefore.offline_reason != v.OfflineReason)
        {
            // Run 12 R2 (SAF-01 AC7, S17m): the offline start data of the version, old and new, in the change's transaction
            await audit.WriteAsync(new AuditEntry(PermitTemplateR12Events.OfflineChanged, PermitR5EntityTypes.Version, v.Id, offlineBefore,
                new { offline_start_allowed = v.OfflineStartAllowed, offline_staleness_minutes = v.OfflineStalenessMinutes, offline_reason = v.OfflineReason, version_no = v.VersionNo },
                null, FieldName: "offline_start_allowed"), ct);
        }

        return PermitRules.View(v);
    }

    /// <summary>POST /checklists/permit-template-versions/{id}/publish: the draft becomes published and copies the template's hard stop; frozen from now on.</summary>
    /// <remarks>
    /// Run 12 R2 (SAF-01 AC2, SAF-47 AC2): the version takes effect from <c>effectiveFrom</c> (the publish day when absent: the organization's
    /// business date of IClock); a day before the publish day answers 422 effective_from_past and the version stays a draft. A later version keeps
    /// every locked field of the template's latest published version (same key, kind, still required): 422 permit_locked_field_missing naming
    /// each. Offline start on a hard-stop version needs its reason (ck_permit_template_version_offline_reason: 422 offline_reason_required).
    /// </remarks>
    public async Task<PermitTemplateVersionView> PublishVersionAsync(Guid id, PublishPermitTemplateVersion? req = null, CancellationToken ct = default)
    {
        ProtectedAttributeGuard.EnsurePerson(actor.ActorKind);
        var v = await FindVersionAsync(id, ct, track: true);
        if (v.State != R5Values.VersionDraft) throw new CodedException(Conflict, PermitR5Codes.VersionFrozen, $"Version {v.VersionNo} is already {v.State}.");
        var p = await FindPermitAsync(v.PermitTemplateId, ct);
        if (!p.Active) throw new ConflictException("This permit template is retired; its versions are no longer published.");
        var publishDay = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        if (!PermitR12Rules.EffectiveFromAllowed(req?.EffectiveFrom, publishDay))
        {
            throw new CodedException(Unprocessable, PermitR12Codes.EffectiveFromPast,
                $"The version cannot take effect before the day it is published ({publishDay.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}).",
                new Dictionary<string, object?> { ["field"] = "effectiveFrom" });
        }

        var prior = await db.Set<PermitTemplateVersion>().AsNoTracking()
            .Where(x => x.PermitTemplateId == p.Id && x.Id != v.Id && x.PublishedAt != null).OrderByDescending(x => x.VersionNo).FirstOrDefaultAsync(ct);
        if (prior is not null && PermitR12Rules.LockedKeysMissing(PermitRules.Fields(prior), PermitRules.Fields(v)) is { Count: > 0 } dropped)
        {
            throw new CodedException(Unprocessable, PermitR12Codes.LockedFieldMissing,
                string.Join(" ", dropped.Select(k => $"Field {k} is required by the template and cannot be removed.")),
                new Dictionary<string, object?> { ["fields"] = dropped });
        }

        v.State = R5Values.VersionPublished;
        v.HardStop = p.LegallyRequired;
        v.PublishedAt = clock.UtcNow;
        v.PublishedBy = Me;
        v.EffectiveFrom = req?.EffectiveFrom ?? publishDay;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.CheckViolation } pg
                                          && pg.ConstraintName == Run12PermitValues.VersionOfflineReason)
        {
            throw new CodedException(Unprocessable, PermitR12Codes.OfflineReasonRequired, "An offline start on a legally required permit needs its reason.",
                new Dictionary<string, object?> { ["field"] = "offlineReason" });
        }

        await audit.WriteAsync(new AuditEntry(PermitR5Events.VersionPublished, PermitR5EntityTypes.Version, v.Id, new { state = R5Values.VersionDraft },
            new
            {
                state = v.State, permit_template_id = p.Id, version_no = v.VersionNo, hard_stop = v.HardStop, max_duration_minutes = v.MaxDurationMinutes,
                effective_from = v.EffectiveFrom,
            }), ct);
        return PermitRules.View(v);
    }

    /// <summary>POST /checklists/permit-template-versions/{id}/retire {reason}: no new permit takes it; permits issued under it keep it.</summary>
    public async Task<PermitTemplateVersionView> RetireVersionAsync(Guid id, RetirePermitTemplateVersion req, CancellationToken ct = default)
    {
        ProtectedAttributeGuard.EnsurePerson(actor.ActorKind);
        var v = await FindVersionAsync(id, ct, track: true);
        if (v.State == R5Values.VersionRetired) throw new ConflictException($"Version {v.VersionNo} is already retired.");
        var reason = Reason(req.Reason);
        var from = v.State;
        v.State = R5Values.VersionRetired;
        v.RetiredAt = clock.UtcNow;
        v.RetiredBy = Me;
        v.RetireReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PermitR5Events.VersionRetired, PermitR5EntityTypes.Version, v.Id, new { state = from },
            new { state = v.State, version_no = v.VersionNo }, reason), ct);
        return PermitRules.View(v);
    }

    private async Task<PermitTemplateVersion> FindVersionAsync(Guid id, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<PermitTemplateVersion>() : db.Set<PermitTemplateVersion>().AsNoTracking();
        return await q.SingleOrDefaultAsync(v => v.Id == id, ct) ?? throw new NotFoundException("Permit template version");
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private Guid Me => actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;

    private static string Reason(string? reason)
    {
        var r = WorkOrderService.Clean(reason) ?? throw new ValidationException("reason", "Give the reason.");
        return r.Length <= ReasonMax ? r : throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
    }

    private Task<bool> InListAsync(Guid valueId, string normalizedListName, CancellationToken ct) =>
        (from v in db.Set<ConfigListValue>()
         join l in db.Set<ConfigList>() on v.ListId equals l.Id
         where v.Id == valueId && v.Active && l.NameNormalized == normalizedListName
         select v.Id).AnyAsync(ct);
}
