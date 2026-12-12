using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using V = Wrenchwell.Modules.Work.Contracts.ChecklistVersionStates;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Checklist templates and their versions (Run 3 R4a: WOM-13; Functional Spec Checklists v1 sections 4, 4.1, 4.2 TV1-TV5,
/// 12; contract F54, F59). Every write and its audit event share the request's transaction. The pure decisions are
/// <see cref="ChecklistTemplateRules"/>; the database freezes a published version and its steps (WW001) and keeps one open
/// draft and one published version per template. Templates are organization-wide configuration: the permission markers on
/// the routes decide (view, create, edit, approve = publish, administer = withdraw); abandon is the author's or an
/// administrator's. Nothing is deleted: a template is withdrawn, a draft abandoned, a removed draft step carries removed_at.
/// </summary>
public sealed class ChecklistTemplateService(AppDbContext db, IAuditWriter audit, WorkAccess access, IActorContext actor, IClock clock, ILogger<ChecklistTemplateService> log,
    ICalculationRegistry calculations)
{
    private const string Entity = "Checklist template";
    private const string VersionEntity = "Checklist version";
    private const int NameMax = 200;
    private const int DescriptionMax = 2000;
    private const int ChangeNoteMax = 1000;
    private const int LabelMax = 200;
    private const int HelpMax = 500;
    private const int SafetyTextMax = 500;
    private const int ChoiceValueMax = 100;
    private const int ChoiceLabelMax = 200;
    private const int ChoicesMax = 50;
    private const int NotifyMax = 50;
    private const int ParameterSetCodeMax = 120; // Run 9 R1 (M087 parameter_set_code length)
    private const int TextLengthMax = 4000;
    private const int PhotoCountMax = 20;
    private const int ReasonMax = 1000;
    private const int PageSizeMax = 200;
    private const int Conflict = 409;
    private const int Unprocessable = 422;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ------------------------------------------------------------------------------------------------ reads

    public async Task<ChecklistTemplatePage> ListAsync(string? kind, string? status, string? q, int? page, int? pageSize, CancellationToken ct = default)
    {
        var rows = db.Set<ChecklistTemplate>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(kind)) rows = rows.Where(t => t.Kind == kind);
        if (!string.IsNullOrWhiteSpace(status)) rows = rows.Where(t => t.Status == status);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = $"%{q.Trim().Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal)}%";
            rows = rows.Where(t => EF.Functions.ILike(t.Name, term, "\\"));
        }

        var total = await rows.CountAsync(ct);
        var size = Math.Clamp(pageSize ?? Paging.DefaultPageSize, 1, PageSizeMax);
        var number = Math.Max(page ?? 1, 1);
        var list = await rows.OrderBy(t => t.Name).ThenBy(t => t.Id).Skip((number - 1) * size).Take(size).ToListAsync(ct);
        var ids = list.Select(t => t.Id).ToList();
        var versions = await db.Set<ChecklistTemplateVersion>().AsNoTracking().Where(v => ids.Contains(v.TemplateId)).ToListAsync(ct);
        var attachments = await AttachmentViewsAsync(ids, ct);
        var items = list.Select(t =>
        {
            var mine = versions.Where(v => v.TemplateId == t.Id).ToList();
            var current = mine.FirstOrDefault(v => v.Id == t.CurrentVersionId);
            return new ChecklistTemplateListItem(t.Id, t.Name, t.Kind, t.Status, t.ProducesInspectionRecord, t.CurrentVersionId, current?.VersionNo,
                mine.Max(v => v.PublishedAt), mine.Any(v => v.State == V.Draft), attachments.GetValueOrDefault(t.Id) ?? [], t.RowVersion);
        }).ToList();
        return new ChecklistTemplatePage(items, total);
    }

    public async Task<ChecklistTemplateView> GetAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await TemplateAsync(id, ct), ct);

    public async Task<ChecklistVersionView> GetVersionAsync(Guid id, Guid versionId, CancellationToken ct = default)
    {
        var (_, v) = await VersionAsync(id, versionId, ct);
        return await VersionViewAsync(v, ct);
    }

    // ------------------------------------------------------------------------------------------------ template (TV1 create, PUT, TV5)

    /// <summary>POST /checklists/templates: the template and its version 1 draft (TV1 from none).</summary>
    public async Task<ChecklistTemplateView> CreateAsync(CreateChecklistTemplate req, CancellationToken ct = default)
    {
        if (req.Id is { } clientId && !Ids.IsVersion7(clientId)) throw new ValidationException("id", "The id must be a version 7 UUID.");
        var errors = new Dictionary<string, string[]>();
        var name = WorkOrderService.Clean(req.Name);
        if (name is null) errors["name"] = ["Enter a name."];
        else if (name.Length > NameMax) errors["name"] = [$"Keep the name to {NameMax} characters."];
        var kind = req.Kind?.Trim() ?? ChecklistKinds.Checklist;
        if (!ChecklistKinds.All.Contains(kind)) errors["kind"] = ["Choose checklist or inspection."];
        var description = WorkOrderService.Clean(req.Description);
        if (description is { Length: > DescriptionMax }) errors["description"] = [$"Keep the description to {DescriptionMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var rules = await AttachmentInputsAsync(req.Attachments, ct);
        await EnsureUniqueNameAsync(name!, null, ct);

        var t = new ChecklistTemplate
        {
            Id = req.Id ?? Ids.New(), Name = name!, Kind = kind, Description = description, Status = ChecklistValues.Active,
            ProducesInspectionRecord = kind == ChecklistKinds.Inspection || req.ProducesInspectionRecord == true,
            Regulated = req.Regulated ?? kind == ChecklistKinds.Inspection,
        };
        db.Add(t);
        var v = new ChecklistTemplateVersion { Id = Ids.New(), TemplateId = t.Id, VersionNo = 1, State = V.Draft };
        db.Add(v);
        await db.SaveChangesAsync(ct);
        foreach (var r in rules) db.Add(NewAttachment(t.Id, r));
        await db.SaveChangesAsync(ct);
        // Run 3 R7b (F137, Checklists spec events): the template itself is created once; TV1's drafted event for version 1 follows as before
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.TemplateCreated, ChecklistEntityTypes.Template, t.Id, null,
            new { name = t.Name, kind = t.Kind, produces_inspection_record = t.ProducesInspectionRecord, regulated = t.Regulated, version_id = v.Id }), ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.TemplateDrafted, ChecklistEntityTypes.Version, v.Id, null,
            new { template_id = t.Id, name = t.Name, kind = t.Kind, version_no = v.VersionNo, produces_inspection_record = t.ProducesInspectionRecord, attachments = rules.Count }), ct);
        log.LogInformation("Checklist template {TemplateId} created ({Kind})", t.Id, t.Kind);
        return await ViewAsync(t, ct);
    }

    /// <summary>PUT /checklists/templates/{id}: name, description and the attachment rules (a full list; rules not listed are switched off).</summary>
    public async Task<ChecklistTemplateView> UpdateAsync(Guid id, EditChecklistTemplate req, CancellationToken ct = default)
    {
        var t = await TemplateAsync(id, ct, track: true);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != t.RowVersion) throw new ConcurrencyException(await ViewAsync(t, ct));
        var errors = new Dictionary<string, string[]>();
        var name = req.Name is null ? t.Name : WorkOrderService.Clean(req.Name);
        if (name is null) errors["name"] = ["Enter a name."];
        else if (name.Length > NameMax) errors["name"] = [$"Keep the name to {NameMax} characters."];
        var description = req.Description is null ? t.Description : WorkOrderService.Clean(req.Description);
        if (description is { Length: > DescriptionMax }) errors["description"] = [$"Keep the description to {DescriptionMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (t.Status == ChecklistValues.Active && !string.Equals(name, t.Name, StringComparison.OrdinalIgnoreCase)) await EnsureUniqueNameAsync(name!, t.Id, ct);
        var old = new { name = t.Name, description = t.Description, produces_inspection_record = t.ProducesInspectionRecord };
        t.Name = name!;
        t.Description = description;
        if (t.Kind != ChecklistKinds.Inspection && req.ProducesInspectionRecord is { } produces) t.ProducesInspectionRecord = produces;
        if (req.Regulated is { } regulated) t.Regulated = regulated;
        db.Entry(t).Property(x => x.UpdatedBy).IsModified = true;
        if (req.Attachments is not null) await ReplaceAttachmentsAsync(t.Id, await AttachmentInputsAsync(req.Attachments, ct), ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.TemplateEdited, ChecklistEntityTypes.Template, t.Id, old,
            new { name = t.Name, description = t.Description, produces_inspection_record = t.ProducesInspectionRecord, attachments = req.Attachments?.Count }), ct);
        return await ViewAsync(t, ct);
    }

    /// <summary>TV5: the template is no longer offered for new orders; open orders keep their copied version.</summary>
    public async Task<ChecklistTemplateView> WithdrawAsync(Guid id, ChecklistVersionAction req, CancellationToken ct = default)
    {
        var t = await TemplateAsync(id, ct, track: true);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != t.RowVersion) throw new ConcurrencyException(await ViewAsync(t, ct));
        if (t.Status != ChecklistValues.Active) throw new CodedException(Conflict, ChecklistCodes.TemplateWithdrawn, "This template is already withdrawn.");
        var reason = Reason(req.Reason, "Say why the template is withdrawn.");
        t.Status = ChecklistValues.Withdrawn;
        t.WithdrawnAt = clock.UtcNow;
        t.WithdrawnBy = Me;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.TemplateWithdrawn, ChecklistEntityTypes.Template, t.Id, new { status = ChecklistValues.Active },
            new { status = t.Status, name = t.Name }, reason), ct);
        return await ViewAsync(t, ct);
    }

    // ------------------------------------------------------------------------------------------------ versions (TV1-TV4)

    /// <summary>TV2: replaces the steps and safety items of a draft (row version checked; a published or abandoned version answers 409).</summary>
    public async Task<ChecklistVersionView> SaveVersionAsync(Guid id, Guid versionId, SaveChecklistVersion req, CancellationToken ct = default)
    {
        var (t, v) = await VersionAsync(id, versionId, ct, track: true);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != v.RowVersion) throw new ConcurrencyException(await VersionViewAsync(v, ct));
        if (!ChecklistTemplateRules.Editable(v.State))
        {
            throw new CodedException(Conflict, ChecklistCodes.VersionNotDraft, "This version is " + v.State + " and cannot change. Make a new version from the published one.");
        }

        var changeNote = WorkOrderService.Clean(req.ChangeNote);
        if (changeNote is { Length: > ChangeNoteMax }) throw new ValidationException("changeNote", $"Keep the change note to {ChangeNoteMax} characters.");
        var steps = await StepInputsAsync(t, req.Steps ?? [], ct);
        var safety = await SafetyInputsAsync(req.SafetyItems ?? [], ct);

        var now = clock.UtcNow;
        var existingSteps = await db.Set<ChecklistTemplateStep>().Where(s => s.VersionId == v.Id && s.RemovedAt == null).ToListAsync(ct);
        var keptSteps = new HashSet<Guid>();
        foreach (var s in steps)
        {
            var row = s.Id is { } sid ? existingSteps.FirstOrDefault(e => e.Id == sid) : null;
            if (row is null)
            {
                row = new ChecklistTemplateStep { Id = Ids.New(), VersionId = v.Id };
                db.Add(row);
            }
            else
            {
                keptSteps.Add(row.Id);
            }

            s.Apply(row);
        }

        foreach (var gone in existingSteps.Where(e => !keptSteps.Contains(e.Id)))
        {
            gone.RemovedAt = now;
            gone.RemovedBy = Me;
        }

        var existingItems = await db.Set<ChecklistTemplateSafetyItem>().Where(s => s.VersionId == v.Id && s.RemovedAt == null).ToListAsync(ct);
        var keptItems = new HashSet<Guid>();
        foreach (var (input, sequence) in safety.Select((x, i) => (x, i + 1)))
        {
            var row = input.Id is { } iid ? existingItems.FirstOrDefault(e => e.Id == iid) : null;
            if (row is null)
            {
                row = new ChecklistTemplateSafetyItem { Id = Ids.New(), VersionId = v.Id };
                db.Add(row);
            }
            else
            {
                keptItems.Add(row.Id);
            }

            row.Sequence = sequence;
            row.Kind = input.Kind;
            row.Text = input.Text;
            row.PpeValueId = input.PpeValueId;
            row.PermitTemplateId = input.PermitTemplateId;
            row.DocumentRevisionId = input.DocumentRevisionId;
            row.Required = input.Required;
        }

        foreach (var gone in existingItems.Where(e => !keptItems.Contains(e.Id)))
        {
            gone.RemovedAt = now;
            gone.RemovedBy = Me;
        }

        v.ChangeNote = changeNote ?? v.ChangeNote;
        db.Entry(v).Property(x => x.UpdatedBy).IsModified = true; // TV2: every save advances the version's row version
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.TemplateEdited, ChecklistEntityTypes.Version, v.Id, null,
            new { template_id = t.Id, version_no = v.VersionNo, steps = steps.Count, safety_items = safety.Count, removed_steps = existingSteps.Count - keptSteps.Count }, changeNote), ct);
        return await VersionViewAsync(v, ct);
    }

    /// <summary>TV1: a new draft from the published version (copies every step and safety item); one open draft per template.</summary>
    public async Task<ChecklistVersionView> NewDraftAsync(Guid id, Guid fromVersionId, ChecklistVersionAction req, CancellationToken ct = default)
    {
        var (t, from) = await VersionAsync(id, fromVersionId, ct);
        if (t.Status != ChecklistValues.Active) throw new CodedException(Conflict, ChecklistCodes.TemplateWithdrawn, "This template is withdrawn. It takes no new versions.");
        var openDraft = await db.Set<ChecklistTemplateVersion>().AnyAsync(x => x.TemplateId == t.Id && x.State == V.Draft, ct);
        if (ChecklistTemplateRules.DraftRefusal(from.State, openDraft) is { } code)
        {
            throw new CodedException(Conflict, code, code == ChecklistCodes.DraftOpen
                ? "This template already has an open draft. Finish or abandon it first."
                : "A new version is made from the published version.");
        }

        var changeNote = WorkOrderService.Clean(req.ChangeNote);
        if (changeNote is { Length: > ChangeNoteMax }) throw new ValidationException("changeNote", $"Keep the change note to {ChangeNoteMax} characters.");
        var next = await db.Set<ChecklistTemplateVersion>().Where(x => x.TemplateId == t.Id).MaxAsync(x => x.VersionNo, ct) + 1;
        var v = new ChecklistTemplateVersion { Id = Ids.New(), TemplateId = t.Id, VersionNo = next, State = V.Draft, ChangeNote = changeNote };
        db.Add(v);
        await db.SaveChangesAsync(ct);
        var steps = await db.Set<ChecklistTemplateStep>().AsNoTracking().Where(s => s.VersionId == from.Id && s.RemovedAt == null).OrderBy(s => s.Sequence).ToListAsync(ct);
        foreach (var s in steps) db.Add(CopyStep(s, v.Id));
        var items = await db.Set<ChecklistTemplateSafetyItem>().AsNoTracking().Where(s => s.VersionId == from.Id && s.RemovedAt == null).OrderBy(s => s.Sequence).ToListAsync(ct);
        foreach (var i in items)
        {
            db.Add(new ChecklistTemplateSafetyItem
            {
                Id = Ids.New(), VersionId = v.Id, Sequence = i.Sequence, Kind = i.Kind, Text = i.Text, PpeValueId = i.PpeValueId, PermitTemplateId = i.PermitTemplateId,
                DocumentRevisionId = i.DocumentRevisionId, Required = i.Required,
            });
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.TemplateDrafted, ChecklistEntityTypes.Version, v.Id, null,
            new { template_id = t.Id, version_no = v.VersionNo, from_version_id = from.Id, from_version_no = from.VersionNo, steps = steps.Count, safety_items = items.Count }, changeNote), ct);
        return await VersionViewAsync(v, ct);
    }

    /// <summary>TV3: publishes a valid draft; the previous published version is superseded first (one published version per template).</summary>
    public async Task<ChecklistVersionView> PublishAsync(Guid id, Guid versionId, ChecklistVersionAction req, CancellationToken ct = default)
    {
        var (t, v) = await VersionAsync(id, versionId, ct, track: true);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != v.RowVersion) throw new ConcurrencyException(await VersionViewAsync(v, ct));
        if (ChecklistTemplateRules.PublishRefusal(v.State) is { } code) throw new CodedException(Conflict, code, "Only a draft can be published.");
        if (t.Status != ChecklistValues.Active) throw new CodedException(Conflict, ChecklistCodes.TemplateWithdrawn, "This template is withdrawn. It cannot be published.");
        var problems = await ProblemsAsync(v.Id, ct);
        if (problems.Count > 0)
        {
            throw new CodedException(Unprocessable, ChecklistCodes.PublishInvalid,
                $"Fix {problems.Count} thing(s) before publishing: " + string.Join(" ", problems.Select(p => p.Message)),
                new Dictionary<string, object?> { ["problems"] = problems });
        }

        var now = clock.UtcNow;
        var previous = await db.Set<ChecklistTemplateVersion>().SingleOrDefaultAsync(x => x.TemplateId == t.Id && x.State == V.Published, ct);
        if (previous is not null)
        {
            previous.State = ChecklistTemplateRules.StateWhenAnotherPublished(previous.State);
            previous.SupersededAt = now;
            await db.SaveChangesAsync(ct); // before the new one is published (ux_checklist_template_version_published)
        }

        v.State = V.Published;
        v.PublishedAt = now;
        v.PublishedBy = Me;
        if (WorkOrderService.Clean(req.ChangeNote) is { } note && note.Length <= ChangeNoteMax) v.ChangeNote = note;
        await db.SaveChangesAsync(ct);
        t.CurrentVersionId = v.Id;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.TemplatePublished, ChecklistEntityTypes.Version, v.Id, new { state = V.Draft },
            new { template_id = t.Id, name = t.Name, version_no = v.VersionNo, state = v.State, superseded_version_id = previous?.Id }, v.ChangeNote), ct);
        if (previous is not null)
        {
            await audit.WriteAsync(new AuditEntry(ChecklistEvents.TemplateSuperseded, ChecklistEntityTypes.Version, previous.Id, new { state = V.Published },
                new { template_id = t.Id, version_no = previous.VersionNo, state = previous.State, superseded_by_version_id = v.Id }), ct);
        }

        log.LogInformation("Checklist template {TemplateId} version {VersionNo} published", t.Id, v.VersionNo);
        return await VersionViewAsync(v, ct);
    }

    /// <summary>TV4: a draft is abandoned (kept, never deleted) by its author or an administrator.</summary>
    public async Task<ChecklistVersionView> AbandonAsync(Guid id, Guid versionId, ChecklistVersionAction req, CancellationToken ct = default)
    {
        var (t, v) = await VersionAsync(id, versionId, ct, track: true);
        if (!access.IsSystem && v.CreatedBy != access.ActorId && !await HasAsync(Actions.Administer, ct))
        {
            throw new ForbiddenException("Only the author of the draft or an administrator can abandon it.");
        }

        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != v.RowVersion) throw new ConcurrencyException(await VersionViewAsync(v, ct));
        if (ChecklistTemplateRules.AbandonRefusal(v.State) is { } code) throw new CodedException(Conflict, code, "Only a draft can be abandoned.");
        var reason = Reason(req.Reason, "Say why the draft is abandoned.");
        v.State = V.Abandoned;
        v.AbandonedAt = clock.UtcNow;
        v.AbandonedBy = Me;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.TemplateAbandoned, ChecklistEntityTypes.Version, v.Id, new { state = V.Draft },
            new { template_id = t.Id, version_no = v.VersionNo, state = v.State }, reason), ct);
        return await VersionViewAsync(v, ct);
    }

    // ------------------------------------------------------------------------------------------------ views

    private async Task<ChecklistTemplateView> ViewAsync(ChecklistTemplate t, CancellationToken ct)
    {
        var versions = await db.Set<ChecklistTemplateVersion>().AsNoTracking().Where(v => v.TemplateId == t.Id).OrderByDescending(v => v.VersionNo).ToListAsync(ct);
        var names = await NamesAsync(versions.Where(v => v.PublishedBy != null).Select(v => v.PublishedBy!.Value), ct);
        var attachments = await AttachmentViewsAsync([t.Id], ct);
        return new ChecklistTemplateView(t.Id, t.Name, t.Kind, t.Description, t.ProducesInspectionRecord, t.Regulated, t.Status, t.CurrentVersionId, t.WithdrawnAt,
            attachments.GetValueOrDefault(t.Id) ?? [],
            versions.Select(v => new ChecklistVersionSummary(v.Id, v.VersionNo, v.State, v.ChangeNote, v.PublishedAt, v.PublishedBy is { } p ? names.GetValueOrDefault(p) : null, v.CreatedAt)).ToList(),
            t.RowVersion,
            t.CurrentVersionId is { } current
                ? await db.Set<ChecklistTemplateStep>().AsNoTracking().Where(s => s.VersionId == current && s.RemovedAt == null).OrderBy(s => s.Sequence).Select(s => s.Label).ToListAsync(ct)
                : null);
    }

    internal async Task<ChecklistVersionView> VersionViewAsync(ChecklistTemplateVersion v, CancellationToken ct)
    {
        var steps = await db.Set<ChecklistTemplateStep>().AsNoTracking().Where(s => s.VersionId == v.Id && s.RemovedAt == null).OrderBy(s => s.Sequence).ToListAsync(ct);
        var items = await db.Set<ChecklistTemplateSafetyItem>().AsNoTracking().Where(s => s.VersionId == v.Id && s.RemovedAt == null).OrderBy(s => s.Sequence).ToListAsync(ct);
        var valueIds = steps.SelectMany(s => new[] { s.UnitId, s.MeaningId }).Concat(items.Select(i => i.PpeValueId)).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var values = await db.Set<ConfigListValue>().AsNoTracking().Where(x => valueIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var permitIds = items.Where(i => i.PermitTemplateId != null).Select(i => i.PermitTemplateId!.Value).ToList();
        var permits = await db.Set<PermitTemplate>().AsNoTracking().Where(p => permitIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var revisionIds = items.Where(i => i.DocumentRevisionId != null).Select(i => i.DocumentRevisionId!.Value).ToList();
        var revisions = await (from r in db.Set<DocumentRevision>().AsNoTracking()
                               join d in db.Set<Document>().AsNoTracking() on r.DocumentId equals d.Id
                               where revisionIds.Contains(r.Id)
                               select new { r.Id, d.Title, r.RevisionNo }).ToDictionaryAsync(x => x.Id, x => $"{x.Title} (revision {x.RevisionNo})", ct);
        var publishedBy = v.PublishedBy is { } pb ? (await NamesAsync([pb], ct)).GetValueOrDefault(pb) : null;
        var problems = v.State == V.Draft ? ChecklistTemplateRules.PublishProblems(Definitions(steps, values), SafetyDefinitions(items), await EmptyAllowedAsync(v.TemplateId, ct)) : [];
        return new ChecklistVersionView(v.Id, v.TemplateId, v.VersionNo, v.State, v.ChangeNote, v.PublishedAt, publishedBy, v.SupersededAt, v.AbandonedAt,
            steps.Select(s => new StepDefinitionView(s.Id, s.Sequence, s.StepType, s.Label, s.HelpText, s.Required, s.BeforeStart, s.BlockMode, s.RepeatPerAsset, s.UnitId,
                s.UnitId is { } u ? values.GetValueOrDefault(u)?.Label : null, s.MinValue, s.MaxValue, s.MeterId, s.MaxLength, s.MinCount, s.AllowBeforeAfter,
                s.MeaningId is { } m ? values.GetValueOrDefault(m)?.Code : null, s.SignerRoleId, Choices(s.Choices), s.OnFail, s.NotifyRoleIds, s.NotifyUserIds, s.FollowUpTypeId,
                s.OfferOutOfService, s.CalculationName, s.CalculationVersion, s.ParameterSetCode, InputMapOf(s.InputMap), s.ResultName, s.PassResultName, s.LimitKey, s.OnOutOfRange)).ToList(),
            items.Select(i => new SafetyItemView(i.Id, i.Sequence, i.Kind, i.Text, i.PpeValueId, i.PpeValueId is { } p ? values.GetValueOrDefault(p)?.Label : null, i.PermitTemplateId,
                i.PermitTemplateId is { } pt ? permits.GetValueOrDefault(pt)?.Name : null, i.PermitTemplateId is { } pl ? permits.GetValueOrDefault(pl)?.LegallyRequired : null,
                i.DocumentRevisionId, i.DocumentRevisionId is { } r ? revisions.GetValueOrDefault(r) : null, i.Required)).ToList(),
            problems, v.RowVersion);
    }

    /// <summary>Run 13 R1 (FL14): the template was shipped empty by a pack (empty_allowed) and publishes with no steps.</summary>
    private Task<bool> EmptyAllowedAsync(Guid templateId, CancellationToken ct) =>
        db.Set<ChecklistTemplate>().AsNoTracking().Where(t => t.Id == templateId).Select(t => t.EmptyAllowed).SingleOrDefaultAsync(ct);

    private async Task<IReadOnlyList<PublishProblem>> ProblemsAsync(Guid versionId, CancellationToken ct)
    {
        var steps = await db.Set<ChecklistTemplateStep>().AsNoTracking().Where(s => s.VersionId == versionId && s.RemovedAt == null).OrderBy(s => s.Sequence).ToListAsync(ct);
        var items = await db.Set<ChecklistTemplateSafetyItem>().AsNoTracking().Where(s => s.VersionId == versionId && s.RemovedAt == null).ToListAsync(ct);
        var meaningIds = steps.Where(s => s.MeaningId != null).Select(s => s.MeaningId!.Value).ToList();
        var values = await db.Set<ConfigListValue>().AsNoTracking().Where(x => meaningIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var templateId = await db.Set<ChecklistTemplateVersion>().AsNoTracking().Where(x => x.Id == versionId).Select(x => x.TemplateId).SingleAsync(ct);
        var problems = ChecklistTemplateRules.PublishProblems(Definitions(steps, values), SafetyDefinitions(items), await EmptyAllowedAsync(templateId, ct)).ToList();

        // F59: a pinned lockout/tagout revision is a document revision of this organization (row-level security answers only its own)
        var revisionIds = items.Where(i => i.DocumentRevisionId != null).Select(i => i.DocumentRevisionId!.Value).Distinct().ToList();
        var found = await db.Set<DocumentRevision>().AsNoTracking().Where(r => revisionIds.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
        if (revisionIds.Except(found).Any()) problems.Add(new PublishProblem(null, null, "A lockout/tagout item names a procedure revision that was not found. Pick the revision again."));
        return problems;
    }

    private static List<StepDefinition> Definitions(IEnumerable<ChecklistTemplateStep> steps, IReadOnlyDictionary<Guid, ConfigListValue> values) =>
        [.. steps.Select(s => new StepDefinition(s.Sequence, s.StepType, s.Label, s.Required, s.BeforeStart, s.BlockMode, s.UnitId, s.MinValue, s.MaxValue, s.MaxLength, s.MinCount,
            s.MeaningId is { } m ? values.GetValueOrDefault(m)?.Code ?? m.ToString() : null, Choices(s.Choices), s.LimitKey))];

    private static List<SafetyItemDefinition> SafetyDefinitions(IEnumerable<ChecklistTemplateSafetyItem> items) =>
        [.. items.Select(i => new SafetyItemDefinition(i.Kind, i.Text ?? i.Kind, i.DocumentRevisionId, i.PermitTemplateId))];

    internal static IReadOnlyList<ChoiceDefinition> Choices(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<ChoiceDefinition>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // ------------------------------------------------------------------------------------------------ inputs

    /// <summary>A validated step definition ready to apply to a row (type fields only on their type, CHECKs of M037).</summary>
    private sealed record StepRow(Guid? Id, int Sequence, string StepType, string Label, string? HelpText, bool Required, bool BeforeStart, string? BlockMode, bool RepeatPerAsset,
        Guid? UnitId, decimal? MinValue, decimal? MaxValue, Guid? MeterId, int? MaxLength, int? MinCount, bool AllowBeforeAfter, Guid? MeaningId, Guid? SignerRoleId, string Choices,
        string OnFail, Guid[] NotifyRoleIds, Guid[] NotifyUserIds, Guid? FollowUpTypeId, bool OfferOutOfService, CalculatedFields? Calc = null, string? LimitKey = null,
        string OnOutOfRange = "none", bool NoteRequiredOnRange = false)
    {
        public void Apply(ChecklistTemplateStep r)
        {
            r.Sequence = Sequence; r.StepType = StepType; r.Label = Label; r.HelpText = HelpText; r.Required = Required; r.BeforeStart = BeforeStart; r.BlockMode = BlockMode;
            r.RepeatPerAsset = RepeatPerAsset; r.UnitId = UnitId; r.MinValue = MinValue; r.MaxValue = MaxValue; r.MeterId = MeterId; r.MaxLength = MaxLength; r.MinCount = MinCount;
            r.AllowBeforeAfter = AllowBeforeAfter; r.MeaningId = MeaningId; r.SignerRoleId = SignerRoleId; r.Choices = Choices; r.OnFail = OnFail; r.NotifyRoleIds = NotifyRoleIds;
            r.NotifyUserIds = NotifyUserIds; r.FollowUpTypeId = FollowUpTypeId; r.OfferOutOfService = OfferOutOfService; r.LimitKey = LimitKey; r.OnOutOfRange = OnOutOfRange;
            r.NoteRequiredOnRange = NoteRequiredOnRange; // Run 13b R3 (M261)
            r.CalculationName = Calc?.Name; r.CalculationVersion = Calc?.Version; r.ParameterSetCode = Calc?.ParameterSetCode;
            r.InputMap = Calc is null ? null : JsonSerializer.Serialize(Calc.InputMap, Json); r.ResultName = Calc?.ResultName; r.PassResultName = Calc?.PassResultName;
        }
    }

    /// <summary>Run 9 R1b (PEN-07-AC4): the validated calculation of a calculated step.</summary>
    private sealed record CalculatedFields(string Name, int Version, string ParameterSetCode, IReadOnlyDictionary<string, string> InputMap, string ResultName, string? PassResultName);

    internal static IReadOnlyDictionary<string, string>? InputMapOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static readonly System.Text.RegularExpressions.Regex SetCodePattern = new("^[a-z][a-z0-9_]*(\\.[a-z0-9_]+)*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Run 9 R1b (PEN-07-AC4): a calculated step names a registered calculation (and version), a parameter set code (the limits are the set's,
    /// never the template's, D2), an input map covering the calculation's required inputs with "step:&lt;sequence&gt;" of a number step of the same
    /// version or a constant, a number result and an optional true/false pass result.
    /// </summary>
    private CalculatedFields? CalculatedInput(StepDefinitionInput s, int sequence, IReadOnlyList<StepDefinitionInput> ordered, Action<string, string> err)
    {
        var name = s.CalculationName?.Trim();
        var calc = string.IsNullOrEmpty(name) ? null : calculations.Find(name, s.CalculationVersion);
        if (calc is null)
        {
            err("calculationName", "Choose a registered calculation (calculationName and calculationVersion).");
            return null;
        }

        var ok = true;
        var set = s.ParameterSetCode?.Trim();
        if (string.IsNullOrEmpty(set) || set.Length > ParameterSetCodeMax || !SetCodePattern.IsMatch(set))
        {
            err("parameterSetCode", "Name the parameter set code that carries the limits.");
            ok = false;
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (input, value) in s.InputMap ?? new Dictionary<string, string>())
        {
            if (calc.Descriptor.Inputs.All(f => f.Name != input))
            {
                err("inputMap", $"{calc.Name} has no input {input}.");
                ok = false;
                continue;
            }

            var v = value?.Trim() ?? string.Empty;
            if (v.StartsWith(CalculatedStepInputs.StepPrefix, StringComparison.Ordinal))
            {
                var refers = int.TryParse(v[CalculatedStepInputs.StepPrefix.Length..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seq)
                    && seq >= 1 && seq <= ordered.Count && seq != sequence && ordered[seq - 1].StepType?.Trim() == ChecklistStepTypes.Number;
                if (!refers)
                {
                    err("inputMap", $"Input {input}: name a number step of this version as step:<sequence>.");
                    ok = false;
                }
            }
            else if (v.Length == 0)
            {
                err("inputMap", $"Input {input}: give a step or a constant.");
                ok = false;
            }

            map[input] = v;
        }

        foreach (var missing in calc.Descriptor.Inputs.Where(f => f.Required && !map.ContainsKey(f.Name)))
        {
            err("inputMap", $"Map the input {missing.Name}.");
            ok = false;
        }

        var result = s.ResultName?.Trim();
        if (string.IsNullOrEmpty(result) || !calc.Descriptor.Results.Any(f => f.Name == result && f.Type == CalcValueTypes.Decimal))
        {
            err("resultName", $"Choose a number result of {calc.Name}.");
            ok = false;
        }

        var pass = string.IsNullOrWhiteSpace(s.PassResultName) ? null : s.PassResultName.Trim();
        if (pass is not null && !calc.Descriptor.Results.Any(f => f.Name == pass && f.Type == CalcValueTypes.Bool))
        {
            err("passResultName", $"Choose a true or false result of {calc.Name}.");
            ok = false;
        }

        return ok ? new CalculatedFields(calc.Name, calc.Version, set!, map, result!, pass) : null;
    }

    private async Task<List<StepRow>> StepInputsAsync(ChecklistTemplate t, IReadOnlyList<StepDefinitionInput> inputs, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var rows = new List<StepRow>();
        var ordered = inputs.Select((s, i) => (s, i)).OrderBy(x => x.s.Sequence ?? x.i + 1).ThenBy(x => x.i).Select(x => x.s).ToList();
        var units = await ListValueIdsAsync(ConfigListNames.MeterUnit, ct);
        var meanings = await db.Set<ConfigListValue>().AsNoTracking()
            .Join(db.Set<ConfigList>(), v => v.ListId, l => l.Id, (v, l) => new { v, l })
            .Where(x => x.l.NameNormalized == ConfigListNames.SignatureMeaning).Select(x => x.v).ToListAsync(ct);
        var types = await ListValueIdsAsync(ConfigListNames.WorkOrderType, ct);
        for (var i = 0; i < ordered.Count; i++)
        {
            var s = ordered[i];
            var at = $"steps[{i}]";
            void Err(string field, string message) => errors[$"{at}.{field}"] = [message];
            var type = s.StepType?.Trim() ?? string.Empty;
            if (!ChecklistStepTypes.Accepted.Contains(type)) Err("stepType", "Choose check, number, text, photo, signature, pick list or calculated.");
            var label = WorkOrderService.Clean(s.Label);
            if (label is null) Err("label", "Enter the step text.");
            else if (label.Length > LabelMax) Err("label", $"Keep the step text to {LabelMax} characters.");
            var help = WorkOrderService.Clean(s.HelpText);
            if (help is { Length: > HelpMax }) Err("helpText", $"Keep the help text to {HelpMax} characters.");
            var beforeStart = s.BeforeStart ?? false;
            var blockMode = WorkOrderService.Clean(s.BlockMode);
            if (blockMode is not null && !ChecklistBlockModes.All.Contains(blockMode)) Err("blockMode", "Choose hard stop or warn with a reason.");
            if (blockMode is not null && !beforeStart) Err("blockMode", "Only a before-start step has a block mode.");
            var onFail = WorkOrderService.Clean(s.OnFail) ?? ChecklistOnFail.None;
            if (!ChecklistOnFail.All.Contains(onFail)) Err("onFail", "Choose none, follow-up, notify, or both.");

            // Run 9 R6 (PEN-44): a number step may name a stored-limit key and what an out-of-range reading does (default none)
            var limitKey = WorkOrderService.Clean(s.LimitKey);
            var onRange = WorkOrderService.Clean(s.OnOutOfRange) ?? R6Values.RangeNone;
            if (!R6Values.RangeActions.Contains(onRange)) Err("onOutOfRange", "Choose none, notify, follow-up, or both.");
            if (limitKey is not null && !System.Text.RegularExpressions.Regex.IsMatch(limitKey, "^[a-z][a-z0-9_]{0,79}$")) Err("limitKey", "Use lower-case letters, digits and underscores.");
            if (type != ChecklistStepTypes.Number && (limitKey is not null || onRange != R6Values.RangeNone)) Err("limitKey", "Only a number step has a limit key or an out-of-range action.");
            // Run 13b R3 (HCF-44, M261 ck_checklist_template_step_note_required): only a number step asks for a note on an out-of-range reading
            var noteOnRange = s.NoteRequiredOnRange ?? false;
            if (noteOnRange && type != ChecklistStepTypes.Number) Err("noteRequiredOnRange", "Only a number step can ask for a note on an out-of-range reading.");
            Guid? unit = null, meter = null, meaning = null, signerRole = null;
            decimal? min = null, max = null;
            int? maxLength = null, minCount = null;
            var allowBeforeAfter = false;
            var choicesJson = "[]";
            CalculatedFields? calculated = null;
            switch (type)
            {
                case ChecklistStepTypes.Calculated:
                    unit = s.UnitValueId; // the unit of the result, shown with it (no range, no meter: the limits are the parameter set's)
                    if (unit is { } cu && !units.Contains(cu)) Err("unitValueId", "Choose a unit from the Meter unit list.");
                    calculated = CalculatedInput(s, i + 1, ordered, Err);
                    break;
                case ChecklistStepTypes.Number:
                    unit = s.UnitValueId;
                    if (unit is { } u && !units.Contains(u)) Err("unitValueId", "Choose a unit from the Meter unit list.");
                    min = s.MinValue;
                    max = s.MaxValue;
                    if (min is { } lo && max is { } hi && lo > hi) Err("minValue", "The minimum cannot be above the maximum.");
                    meter = s.MeterId;
                    if (meter is { } m && !await db.Set<Meter>().AnyAsync(x => x.Id == m, ct)) Err("meterId", "Choose a meter of this organization.");
                    break;
                case ChecklistStepTypes.Text:
                    maxLength = s.MaxLength;
                    if (maxLength is < 1 or > TextLengthMax) Err("maxLength", $"Allow 1 to {TextLengthMax} characters.");
                    break;
                case ChecklistStepTypes.Photo:
                    minCount = s.MinCount;
                    if (minCount is < 0 or > PhotoCountMax) Err("minCount", $"Ask for 1 to {PhotoCountMax} photos.");
                    allowBeforeAfter = s.AllowBeforeAfter ?? false;
                    break;
                case ChecklistStepTypes.Signature:
                    if (WorkOrderService.Clean(s.Meaning) is { } text)
                    {
                        var hit = meanings.FirstOrDefault(x => string.Equals(x.Code, text, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Label, text, StringComparison.OrdinalIgnoreCase)
                                                               || x.Id.ToString() == text);
                        if (hit is null) Err("meaning", "Choose a meaning from the Signature meaning list.");
                        else meaning = hit.Id;
                    }

                    signerRole = s.SignerRoleId;
                    if (signerRole is { } r && !await db.Set<Role>().AnyAsync(x => x.Id == r, ct)) Err("signerRoleId", "Choose a role of this organization.");
                    break;
                case ChecklistStepTypes.PickList:
                    var choices = new List<ChoiceDefinition>();
                    foreach (var c in s.Choices ?? [])
                    {
                        var value = WorkOrderService.Clean(c.Value);
                        var choiceLabel = WorkOrderService.Clean(c.Label) ?? value;
                        if (value is null || value.Length > ChoiceValueMax || choiceLabel!.Length > ChoiceLabelMax)
                        {
                            Err("choices", $"Each choice needs a value of 1 to {ChoiceValueMax} characters and a label of up to {ChoiceLabelMax}.");
                            continue;
                        }

                        choices.Add(new ChoiceDefinition(value, choiceLabel, c.Fails ?? false));
                    }

                    if (choices.Count > ChoicesMax) Err("choices", $"Give at most {ChoicesMax} choices.");
                    choicesJson = JsonSerializer.Serialize(choices, Json);
                    break;
            }

            var notifyRoles = (s.NotifyRoleIds ?? []).Distinct().ToArray();
            var notifyUsers = (s.NotifyUserIds ?? []).Distinct().ToArray();
            if (notifyRoles.Length > NotifyMax || notifyUsers.Length > NotifyMax) Err("notifyRoleIds", $"Name at most {NotifyMax} roles and {NotifyMax} people.");
            if (notifyRoles.Length > 0 && await db.Set<Role>().CountAsync(x => notifyRoles.Contains(x.Id), ct) != notifyRoles.Length) Err("notifyRoleIds", "Choose roles of this organization.");
            if (notifyUsers.Length > 0 && await db.Set<AppUser>().CountAsync(x => notifyUsers.Contains(x.Id), ct) != notifyUsers.Length) Err("notifyUserIds", "Choose people of this organization.");
            if (s.FollowUpTypeId is { } ft && !types.Contains(ft)) Err("followUpTypeId", "Choose a work order type from the list.");

            rows.Add(new StepRow(s.Id, i + 1, type, label ?? string.Empty, help, s.Required ?? true, beforeStart, beforeStart ? blockMode : null,
                s.RepeatPerAsset ?? t.Kind == ChecklistKinds.Inspection, unit, min, max, meter, maxLength, minCount, allowBeforeAfter, meaning, signerRole, choicesJson, onFail,
                notifyRoles, notifyUsers, s.FollowUpTypeId, s.OfferOutOfService ?? false, calculated, type == ChecklistStepTypes.Number ? limitKey : null,
                type == ChecklistStepTypes.Number ? onRange : R6Values.RangeNone, type == ChecklistStepTypes.Number && noteOnRange));
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        return rows;
    }

    private sealed record SafetyRow(Guid? Id, string Kind, string? Text, Guid? PpeValueId, Guid? PermitTemplateId, Guid? DocumentRevisionId, bool Required);

    private async Task<List<SafetyRow>> SafetyInputsAsync(IReadOnlyList<SafetyItemInput> inputs, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var rows = new List<SafetyRow>();
        var ppe = await ListValueIdsAsync(ConfigListNames.PpeItem, ct);
        for (var i = 0; i < inputs.Count; i++)
        {
            var s = inputs[i];
            var at = $"safetyItems[{i}]";
            var kind = s.Kind?.Trim() ?? string.Empty;
            if (!ChecklistSafetyKinds.All.Contains(kind)) errors[$"{at}.kind"] = ["Choose hazard, PPE, permit or lockout/tagout."];
            var text = WorkOrderService.Clean(s.Text);
            if (text is { Length: > SafetyTextMax }) errors[$"{at}.text"] = [$"Keep the text to {SafetyTextMax} characters."];
            if (kind == ChecklistSafetyKinds.Hazard && text is null) errors[$"{at}.text"] = ["Describe the hazard."];
            Guid? ppeId = null, permit = null, revision = null;
            if (kind == ChecklistSafetyKinds.Ppe)
            {
                ppeId = s.PpeValueId;
                if (ppeId is { } p && !ppe.Contains(p)) errors[$"{at}.ppeValueId"] = ["Choose an item from the PPE item list."];
            }

            if (kind == ChecklistSafetyKinds.Permit)
            {
                permit = s.PermitTemplateId;
                if (permit is { } pt && !await db.Set<PermitTemplate>().AnyAsync(x => x.Id == pt, ct)) errors[$"{at}.permitTemplateId"] = ["Choose a permit template of this organization."];
            }

            if (kind == ChecklistSafetyKinds.Loto && s.DocumentRevisionId is { } r)
            {
                // F59: only a revision of this organization is pinned; another one is not kept, so publishing lists the item as unpinned
                revision = await db.Set<DocumentRevision>().AnyAsync(x => x.Id == r, ct) ? r : null;
            }

            rows.Add(new SafetyRow(s.Id, kind, text, ppeId, permit, revision, s.Required ?? true));
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        return rows;
    }

    private sealed record RuleInput(string Kind, Guid TargetId, bool AutoAttach);

    private async Task<List<RuleInput>> AttachmentInputsAsync(IReadOnlyList<AttachmentInput>? inputs, CancellationToken ct)
    {
        var rules = new List<RuleInput>();
        var types = await ListValueIdsAsync(ConfigListNames.WorkOrderType, ct);
        foreach (var a in inputs ?? [])
        {
            var kind = a.TargetKind?.Trim() ?? string.Empty;
            if (!ChecklistTargetKinds.All.Contains(kind)) throw new ValidationException("attachments", "Attach to a work order type, an asset class, an asset or an asset flag.");
            if (a.TargetId is not { } target) throw new ValidationException("attachments", "Choose what the template is attached to.");
            // Run 9 R6 (PEN-43-AC3): a flag rule names a pack flag definition that exists (platform content, read only); otherwise 422, nothing stored
            if (kind == ChecklistTargetKinds.PackFlag && !await db.Set<PackFlagDefinition>().AsNoTracking().AnyAsync(x => x.Id == target, ct))
                throw new CodedException(Unprocessable, WorkR6Codes.FlagDefinitionNotFound, WorkR6Codes.FlagDefinitionNotFoundText);
            var exists = kind switch
            {
                ChecklistTargetKinds.WorkOrderType => types.Contains(target),
                ChecklistTargetKinds.AssetClass => await db.Set<AssetClass>().AnyAsync(x => x.Id == target, ct),
                ChecklistTargetKinds.PackFlag => true,
                _ => await db.Set<Asset>().AnyAsync(x => x.Id == target, ct),
            };
            if (!exists) throw new ValidationException("attachments", "The type, asset class or asset was not found.");
            if (rules.Any(r => r.Kind == kind && r.TargetId == target)) continue;
            rules.Add(new RuleInput(kind, target, a.AutoAttach ?? false));
        }

        return rules;
    }

    private static ChecklistTemplateAttachment NewAttachment(Guid templateId, RuleInput r) => new()
    {
        Id = Ids.New(), TemplateId = templateId, TargetKind = r.Kind, AutoAttach = r.AutoAttach, Active = true,
        TypeValueId = r.Kind == ChecklistTargetKinds.WorkOrderType ? r.TargetId : null,
        AssetClassId = r.Kind == ChecklistTargetKinds.AssetClass ? r.TargetId : null,
        AssetId = r.Kind == ChecklistTargetKinds.Asset ? r.TargetId : null,
        PackFlagDefinitionId = r.Kind == ChecklistTargetKinds.PackFlag ? r.TargetId : null,
    };

    private async Task ReplaceAttachmentsAsync(Guid templateId, List<RuleInput> rules, CancellationToken ct)
    {
        var existing = await db.Set<ChecklistTemplateAttachment>().Where(a => a.TemplateId == templateId && a.Active).ToListAsync(ct);
        foreach (var e in existing)
        {
            var target = e.TypeValueId ?? e.AssetClassId ?? e.AssetId ?? e.PackFlagDefinitionId;
            var keep = rules.FirstOrDefault(r => r.Kind == e.TargetKind && r.TargetId == target);
            if (keep is null) e.Active = false;
            else if (keep.AutoAttach != e.AutoAttach) e.AutoAttach = keep.AutoAttach;
        }

        await db.SaveChangesAsync(ct);
        foreach (var r in rules.Where(r => !existing.Any(e => e.TargetKind == r.Kind && (e.TypeValueId ?? e.AssetClassId ?? e.AssetId ?? e.PackFlagDefinitionId) == r.TargetId)))
        {
            db.Add(NewAttachment(templateId, r));
        }
    }

    private async Task<Dictionary<Guid, List<AttachmentView>>> AttachmentViewsAsync(IReadOnlyCollection<Guid> templateIds, CancellationToken ct)
    {
        var rows = await db.Set<ChecklistTemplateAttachment>().AsNoTracking().Where(a => templateIds.Contains(a.TemplateId) && a.Active).ToListAsync(ct);
        var valueIds = rows.Where(r => r.TypeValueId != null).Select(r => r.TypeValueId!.Value).ToList();
        var classIds = rows.Where(r => r.AssetClassId != null).Select(r => r.AssetClassId!.Value).ToList();
        var assetIds = rows.Where(r => r.AssetId != null).Select(r => r.AssetId!.Value).ToList();
        var values = await db.Set<ConfigListValue>().AsNoTracking().Where(v => valueIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var classes = await db.Set<AssetClass>().AsNoTracking().Where(c => classIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.Tag} {a.Name}", ct);
        var flagIds = rows.Where(r => r.PackFlagDefinitionId != null).Select(r => r.PackFlagDefinitionId!.Value).ToList();
        var flags = await db.Set<PackFlagDefinition>().AsNoTracking().Where(f => flagIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Name, ct);
        return rows.GroupBy(r => r.TemplateId).ToDictionary(g => g.Key, g => g.Select(r =>
        {
            var target = r.TypeValueId ?? r.AssetClassId ?? r.AssetId ?? r.PackFlagDefinitionId ?? Guid.Empty;
            var label = r.TargetKind switch
            {
                ChecklistTargetKinds.WorkOrderType => values.GetValueOrDefault(target),
                ChecklistTargetKinds.AssetClass => classes.GetValueOrDefault(target),
                ChecklistTargetKinds.PackFlag => flags.GetValueOrDefault(target),
                _ => assets.GetValueOrDefault(target),
            };
            return new AttachmentView(r.Id, r.TargetKind, target, label ?? string.Empty, r.AutoAttach);
        }).ToList());
    }

    // ------------------------------------------------------------------------------------------------ helpers

    internal static ChecklistTemplateStep CopyStep(ChecklistTemplateStep s, Guid versionId) => new()
    {
        Id = Ids.New(), VersionId = versionId, Sequence = s.Sequence, StepType = s.StepType, Label = s.Label, HelpText = s.HelpText, Required = s.Required,
        BeforeStart = s.BeforeStart, BlockMode = s.BlockMode, RepeatPerAsset = s.RepeatPerAsset, UnitId = s.UnitId, MinValue = s.MinValue, MaxValue = s.MaxValue,
        MeterId = s.MeterId, MaxLength = s.MaxLength, MinCount = s.MinCount, AllowBeforeAfter = s.AllowBeforeAfter, MeaningId = s.MeaningId, SignerRoleId = s.SignerRoleId,
        Choices = s.Choices, OnFail = s.OnFail, NotifyRoleIds = s.NotifyRoleIds, NotifyUserIds = s.NotifyUserIds, FollowUpTypeId = s.FollowUpTypeId,
        OfferOutOfService = s.OfferOutOfService,
        CalculationName = s.CalculationName, CalculationVersion = s.CalculationVersion, ParameterSetCode = s.ParameterSetCode, InputMap = s.InputMap, ResultName = s.ResultName,
        PassResultName = s.PassResultName, // Run 9 R1b (PEN-07-AC4)
        LimitKey = s.LimitKey, OnOutOfRange = s.OnOutOfRange, // Run 9 R6 (PEN-44)
        NoteRequiredOnRange = s.NoteRequiredOnRange, // Run 13b R3 (M261)
        PackStepCode = s.PackStepCode, // Run 12 R6 cluster H (M128, F888): the pack step keeps its stable code in every later draft
        NotifyOnSkip = s.NotifyOnSkip, // Run 15 R5 (M272): the skip notice flag is kept in every later draft
    };

    private Guid Me => actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;

    private async Task<bool> HasAsync(string action, CancellationToken ct) => (await access.AccessAsync(ct))?.Has(Areas.Checklists, action) ?? true;

    private static string Reason(string? reason, string message)
    {
        var r = WorkOrderService.Clean(reason) ?? throw new ValidationException("reason", message);
        return r.Length <= ReasonMax ? r : throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
    }

    private async Task EnsureUniqueNameAsync(string name, Guid? self, CancellationToken ct)
    {
        var lower = name.ToLowerInvariant();
        if (await db.Set<ChecklistTemplate>().AnyAsync(t => t.Status == ChecklistValues.Active && t.Name.ToLower() == lower && t.Id != self, ct))
        {
            throw new ValidationException("name", "An active template already has this name.");
        }
    }

    private async Task<ChecklistTemplate> TemplateAsync(Guid id, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<ChecklistTemplate>() : db.Set<ChecklistTemplate>().AsNoTracking();
        return await q.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException(Entity);
    }

    private async Task<(ChecklistTemplate T, ChecklistTemplateVersion V)> VersionAsync(Guid id, Guid versionId, CancellationToken ct, bool track = false)
    {
        var t = await TemplateAsync(id, ct, track);
        var q = track ? db.Set<ChecklistTemplateVersion>() : db.Set<ChecklistTemplateVersion>().AsNoTracking();
        var v = await q.SingleOrDefaultAsync(x => x.Id == versionId && x.TemplateId == t.Id, ct) ?? throw new NotFoundException(VersionEntity);
        return (t, v);
    }

    private async Task<HashSet<Guid>> ListValueIdsAsync(string normalizedListName, CancellationToken ct) =>
        (await (from v in db.Set<ConfigListValue>().AsNoTracking()
                join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                where l.NameNormalized == normalizedListName && v.Active
                select v.Id).ToListAsync(ct)).ToHashSet();

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.Distinct().ToList();
        return await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }
}

/// <summary>The normalized names of the configuration lists the checklists read (config_list.name_normalized).</summary>
internal static class ConfigListNames
{
    public const string MeterUnit = "meter unit";
    public const string SignatureMeaning = "signature meaning";
    public const string PpeItem = "ppe item";
    public const string WorkOrderType = "work order type";
}
