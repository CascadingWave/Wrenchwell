using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using RS = Wrenchwell.Modules.Work.Contracts.ReviewTaskStates;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 9 R1b review tasks with a due clock (PEN-10; Functional Spec Pack enablement R1 sections 2.1, 3, 5; K509). Area reviews, existing verbs:
/// view (queue and reads), create (a task), approve (claim, complete, ask for an extension), administer (templates, cancel, extension decisions).
/// <para>
/// Queue visibility (RS roles, SME lens: filtered in the query, never on the screen): a task is listed and readable only by a holder of its
/// assignee role at the task's site (direct or through a live team), a holder of reviews.administer at the site, or an auditor (reviews.view
/// with audit.view at the site); anyone else gets the unknown-id 404. Only a person holding the role completes (D9, D30: no AI, rule or service
/// account). The due clock is an ordinary deadline clock with subject_kind review_task, started and stopped through
/// <see cref="DeadlineClocks"/> (K505 subject path; no clock logic here). Every transition writes its reviews.* event through
/// <see cref="IAuditWriter"/> in the request's transaction. A template with signature_required is refused until the record signature
/// service exists (R2, PEN-13).
/// </para>
/// </summary>
public sealed class ReviewTaskService(
    AppDbContext db, IAuditWriter audit, WorkAccess access, IActorContext actor, IClock clock, DeadlineClocks clocks, INotifier notifier, ILogger<ReviewTaskService> log,
    Wrenchwell.Modules.Access.Contracts.IRecordVisibility visibility, Wrenchwell.Modules.Access.Contracts.IPackRecordSubjectGate packRecords,
    IEnumerable<IReviewTaskCompletedHook> completedHooks) : IReviewTaskEngine, IReviewTaskRecordPort
{
    private const string TaskEntity = "Review task";
    private const string TemplateEntity = "Review template";
    private const string ReasonRequired = "A reason is required";
    private const string SignatureDeferred = "Signed review tasks need the record signature service";
    private const string NoticeType = "clock_warning";
    private const string ClockReferencePrefix = "review_task:";
    private const int NameMin = 3;
    private const int NameMax = 200;
    private const int CodeMax = 120;
    private const int ReasonMax = 1000;
    private const int RetireReasonMax = 500;
    private const int OutcomeMax = 4000;
    private const int BatchRefMax = 200;
    private const int BatchItemMax = 200;
    private const int BatchItemsMax = 1000;
    private const int JustificationMax = 1000;
    private const int ListMax = 500;

    private static readonly Regex CodePattern = new("^[a-z][a-z0-9_]*(\\.[a-z0-9_]+)*$", RegexOptions.CultureInvariant);
    private static readonly Regex PackPattern = new("^[a-z][a-z0-9_]{1,59}$", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ------------------------------------------------------------------------------------------------ templates

    public async Task<IReadOnlyList<ReviewTemplateView>> TemplatesAsync(CancellationToken ct = default)
    {
        var rows = await db.Set<ReviewTaskTemplate>().AsNoTracking().OrderBy(t => t.Code).Take(ListMax).ToListAsync(ct);
        return await TemplateViewsAsync(rows, ct);
    }

    public async Task<ReviewTemplateView> CreateTemplateAsync(SaveReviewTemplate req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var e = new Dictionary<string, string[]>();
        var code = req.Code?.Trim();
        if (string.IsNullOrEmpty(code) || code.Length > CodeMax || !CodePattern.IsMatch(code)) e["code"] = ["Use lower case letters, digits, underscores and dots (up to 120)."];
        var name = req.Name?.Trim();
        if (name is null || name.Length is < NameMin or > NameMax) e["name"] = [$"Use {NameMin} to {NameMax} characters."];
        if (req.AssigneeRoleId is not { } roleId || !await db.Set<Role>().AnyAsync(r => r.Id == roleId && r.Status == "active", ct)) e["assigneeRoleId"] = ["Choose an active role of this organization."];
        var clockCode = req.ClockTemplateCode?.Trim();
        if (string.IsNullOrEmpty(clockCode) || !await db.Set<ClockTemplate>().AnyAsync(t => t.Code == clockCode && t.State == ClockTemplateStates.Active, ct))
            e["clockTemplateCode"] = ["Choose an active clock template."];
        var kinds = (req.SubjectKinds ?? []).Select(k => k?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).ToArray();
        if (kinds.Any(k => !ReviewSubjectKinds.All.Contains(k))) e["subjectKinds"] = ["Choose subject kinds from: " + string.Join(", ", ReviewSubjectKinds.All) + "."];
        var batch = req.BatchAllowed ?? false;
        if (kinds.Length == 0 && !batch) e["subjectKinds"] = ["Choose at least one subject kind, or allow batches."];
        if (req.SignatureRequired == true) e["signatureRequired"] = [SignatureDeferred]; // PEN-10 Deferred: until R2's record signature
        var minLength = req.JustificationMinLength ?? 0;
        if (minLength is < 0 or > JustificationMax) e["justificationMinLength"] = [$"Use 0 to {JustificationMax} characters."];
        var eventCode = string.IsNullOrWhiteSpace(req.CreateOnEventCode) ? null : req.CreateOnEventCode.Trim();
        if (eventCode is not null && !ClockEventCodes.AuditEventOf.ContainsKey(eventCode) && !ClockEventCodes.IsCalc(eventCode))
            e["createOnEventCode"] = ["Choose a registered event: " + string.Join(", ", ClockEventCodes.AuditEventOf.Keys) + ", or calc.<event name>."];
        var pack = string.IsNullOrWhiteSpace(req.PackCode) ? null : req.PackCode.Trim();
        if (pack is not null && !PackPattern.IsMatch(pack)) e["packCode"] = ["Use the pack code (lower case letters, digits and underscores)."];
        if (e.Count == 0 && await db.Set<ReviewTaskTemplate>().AnyAsync(t => t.Code == code, ct)) e["code"] = ["A review template with this code exists."];
        if (e.Count > 0) throw new ValidationException(e);

        var t = new ReviewTaskTemplate
        {
            Id = Ids.New(), Code = code!, Name = name!, Version = 1, AssigneeRoleId = req.AssigneeRoleId!.Value, ClockTemplateCode = clockCode!, SubjectKinds = kinds,
            BatchAllowed = batch, SignatureRequired = false, JustificationMinLength = minLength, CreateOnEventCode = eventCode, PackCode = pack, Status = ReviewTemplateStates.Active,
        }; // created_at: the database time (the event starter compares it with the event rows)
        db.Add(t);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TemplateCreated, ReviewEntityTypes.Template, t.Id, null,
            new
            {
                code = t.Code, name = t.Name, version = t.Version, assignee_role_id = t.AssigneeRoleId, clock_template_code = t.ClockTemplateCode, subject_kinds = t.SubjectKinds,
                batch_allowed = t.BatchAllowed, signature_required = t.SignatureRequired, justification_min_length = t.JustificationMinLength, create_on_event_code = t.CreateOnEventCode,
                pack_code = t.PackCode,
            }), ct);
        return (await TemplateViewsAsync([t], ct))[0];
    }

    /// <summary>K509: retire a template (reason); a retired template creates no task and never changes again.</summary>
    public async Task<ReviewTemplateView> RetireTemplateAsync(Guid id, RetireReviewTemplate req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var t = await db.Set<ReviewTaskTemplate>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(TemplateEntity);
        if (t.Status != ReviewTemplateStates.Active) throw Invalid("This review template is already retired.");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason)) throw new ValidationException("reason", ReasonRequired);
        if (reason.Length > RetireReasonMax) throw new ValidationException("reason", $"Keep the reason to {RetireReasonMax} characters.");
        t.Status = ReviewTemplateStates.Retired;
        t.RetiredAt = clock.UtcNow;
        t.RetiredBy = Me;
        t.RetireReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TemplateRetired, ReviewEntityTypes.Template, t.Id, new { status = ReviewTemplateStates.Active },
            new { status = t.Status, code = t.Code, retired_at = t.RetiredAt }, reason), ct);
        return (await TemplateViewsAsync([t], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ tasks: create

    public async Task<ReviewTaskView> CreateAsync(CreateReviewTask req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 12 R6 (SAF-62 AC3, F914): the template by id or by code (both given: the same template)
        var templateCode = string.IsNullOrWhiteSpace(req.TemplateCode) ? null : req.TemplateCode.Trim();
        if (req.TemplateId is null && templateCode is null) throw new ValidationException("templateId", "Choose the review template.");
        var t = (req.TemplateId is { } templateId
                    ? await db.Set<ReviewTaskTemplate>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == templateId, ct)
                    : await db.Set<ReviewTaskTemplate>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == templateCode, ct))
                ?? throw new ValidationException("templateId", "Choose a review template of this organization.");
        if (templateCode is not null && !string.Equals(t.Code, templateCode, StringComparison.Ordinal))
            throw new ValidationException("templateCode", "The template code and the template id name different review templates.");
        if (t.Status != ReviewTemplateStates.Active) throw new ValidationException("templateId", "This review template is retired; it creates no tasks.");
        if (req.SiteId is not { } siteId || !await db.Set<Site>().AnyAsync(s => s.Id == siteId, ct)) throw new ValidationException("siteId", "Choose the site of the review.");
        // Run 12 R6 (F914, RS isolation): a site outside every reviews right of the caller answers like an unknown site (no oracle); at a site in
        // view without the create verb the answer stays 403
        if (!await access.HasForSiteAsync(Areas.Reviews, Actions.View, siteId, ct) && !await access.HasForSiteAsync(Areas.Reviews, Actions.Create, siteId, ct))
            throw new ValidationException("siteId", "Choose the site of the review.");
        await access.EnsureAsync(Areas.Reviews, Actions.Create, siteId, "You cannot create review tasks at this site.", ct);

        var batchRef = string.IsNullOrWhiteSpace(req.BatchRef) ? null : req.BatchRef.Trim();
        var items = req.BatchItems?.Select(i => i?.Trim() ?? string.Empty).ToList();
        var hasBatch = batchRef is not null || items is { Count: > 0 };
        if (req.SubjectId is not null && hasBatch) throw new ValidationException("batchRef", "Give a record or a batch, not both");
        if (req.SubjectId is null && !hasBatch) throw new ValidationException("subjectId", "Give a record or a batch");

        string kind;
        Guid? subjectId = null;
        string? batchJson = null;
        if (hasBatch)
        {
            if (!t.BatchAllowed) throw new ValidationException("batchRef", "This review template does not allow batches; give one record.");
            if (batchRef is null) throw new ValidationException("batchRef", "Give the batch reference.");
            if (batchRef.Length > BatchRefMax) throw new ValidationException("batchRef", $"Keep the batch reference to {BatchRefMax} characters.");
            if (items is not { Count: > 0 } || items.Count > BatchItemsMax || items.Any(i => i.Length is 0 or > BatchItemMax))
                throw new ValidationException("batchItems", $"List 1 to {BatchItemsMax} records of the batch, each 1 to {BatchItemMax} characters.");
            kind = ReviewSubjectKinds.Batch;
            batchJson = JsonSerializer.Serialize(items, Json);
        }
        else
        {
            kind = req.SubjectKind?.Trim() ?? string.Empty;
            if (!t.SubjectKinds.Contains(kind)) throw new ValidationException("subjectKind", "Choose a subject kind of this review template: " + string.Join(", ", t.SubjectKinds) + ".");
            subjectId = req.SubjectId!.Value;
            // R1X_C (RS roles/site): the subject must be at the requested site; one elsewhere gets the unknown-subject answer (no oracle, no slot taken)
            // R5-FIX L4: a pack record of a type hidden from the caller gets the same answer as an unknown one (no existence oracle)
            if (!await SubjectExistsAsync(kind, subjectId.Value, siteId, ct) || await HiddenSubjectAsync(kind, subjectId.Value, ct))
                throw new ValidationException("subjectId", "The record was not found.");
        }

        // Run 12 R6 (SAF-62 AC3, F914): the pack item of the template decides the record type of its subject and the trigger codes (data)
        var (triggerCode, triggerReason) = await TriggerAsync(t, kind, subjectId, req, ct);
        if (subjectId is { } sid && await OpenOnSubjectAsync(t.Id, kind, sid, ct))
            throw new CodedException(409, ReviewCodes.InvalidTransition, "An open review task of this template already exists for this record.");

        var task = await NewTaskAsync(t, siteId, kind, subjectId, batchRef, batchJson, null, ct, triggerCode: triggerCode, triggerReason: triggerReason);
        return (await ViewsAsync([task], ct))[0];
    }

    private const string ReviewItemsKey = "review_task_templates";
    private const int TriggerReasonMin = 10;
    private const int TriggerReasonMax = 500;

    /// <summary>
    /// Run 12 R6 (SAF-62 AC3, F914): the trigger of a person-created task. A template whose pack item lists trigger_codes needs one of them and
    /// a reason of 10 to 500 characters; its subject_record_type (when named) is the record type its pack record subject must have (another
    /// type answers the unknown-subject 422, no oracle). A template without trigger codes takes none. Never a pack or template code in code.
    /// </summary>
    private async Task<(string? Code, string? Reason)> TriggerAsync(ReviewTaskTemplate t, string kind, Guid? subjectId, CreateReviewTask req, CancellationToken ct)
    {
        var item = t.PackCode is null ? null : await PackItems.ByCodeAsync(db, ReviewItemsKey, t.Code, ct);
        var code = string.IsNullOrWhiteSpace(req.TriggerCode) ? null : req.TriggerCode.Trim();
        var reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        if ((string?)item?["subject_record_type"] is { } recordType && kind == ReviewSubjectKinds.PackRecord && subjectId is { } id)
        {
            var typeOf = await (from p in db.Set<PackRecord>().AsNoTracking()
                                join rt in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals rt.Id
                                where p.Id == id
                                select rt.Code).SingleOrDefaultAsync(ct);
            if (!string.Equals(typeOf, recordType, StringComparison.Ordinal)) throw new ValidationException("subjectId", "The record was not found.");
        }

        var codes = item?["trigger_codes"] is JsonArray a ? a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var x) ? x : null).OfType<string>().ToList() : [];
        if (codes.Count == 0)
        {
            if (code is not null) throw new ValidationException("triggerCode", "This review template takes no trigger.");
            return (null, null);
        }

        if (code is null || !codes.Contains(code, StringComparer.Ordinal)) throw new ValidationException("triggerCode", "Choose the trigger: " + string.Join(", ", codes) + ".");
        if (reason is null || reason.Length is < TriggerReasonMin or > TriggerReasonMax)
            throw new ValidationException("reason", $"Say what changed, in {TriggerReasonMin} to {TriggerReasonMax} characters.");
        return (code, reason);
    }

    /// <summary>
    /// Run 12 R6 (SAF-07 AC3): the follow-up task of a pack record, due on a date the record service computed (no due clock: the due date is the
    /// task's due_on), idempotent by the source reference (the check before the insert and ux_review_task_source_event).
    /// </summary>
    public async Task<Guid?> CreateFollowUpTaskAsync(string templateCode, string subjectKind, Guid subjectId, Guid siteId, DateOnly dueOn, string sourceEventRef, string? triggerCode,
        string? triggerReason, CancellationToken ct = default)
    {
        var t = await db.Set<ReviewTaskTemplate>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == templateCode && x.Status == ReviewTemplateStates.Active, ct);
        if (t is null || !t.SubjectKinds.Contains(subjectKind)) return null;
        if (await db.Set<ReviewTask>().AsNoTracking().AnyAsync(x => x.TemplateId == t.Id && x.SourceEventRef == sourceEventRef, ct)) return null;
        var task = new ReviewTask
        {
            Id = Ids.New(), SiteId = siteId, TemplateId = t.Id, SubjectKind = subjectKind, SubjectId = subjectId, AssigneeRoleId = t.AssigneeRoleId,
            AssigneeRoleTemplate = t.AssigneeRoleId is null ? t.AssigneeRoleTemplate : null, State = RS.Open, DueOn = dueOn, SourceEventRef = sourceEventRef,
            TriggerCode = triggerCode, TriggerReason = triggerReason,
        };
        db.Add(task);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TaskCreated, ReviewEntityTypes.Task, task.Id, null,
            new
            {
                template_id = t.Id, template_code = t.Code, site_id = siteId, subject_kind = subjectKind, subject_id = subjectId, assignee_role_id = t.AssigneeRoleId,
                assignee_role_template = task.AssigneeRoleTemplate, due_on = dueOn, source_event_ref = sourceEventRef, trigger_code = triggerCode, trigger_reason = triggerReason,
            }, null, SiteId: siteId), ct);
        await NotifyHoldersAsync(task, t, dueOn, ct);
        return task.Id;
    }

    /// <summary>
    /// PEN-10-AC5 (the event starter, system job): a template with create_on_event_code makes one task per matching event; idempotent by the
    /// event reference (ux_review_task_source_event) and by the one open task per subject. False when nothing was created.
    /// </summary>
    /// <remarks>
    /// Run 12 R3 (S11, F739): <paramref name="startAt"/> is the instant the due clock starts from when a hook decided it (the event's business
    /// time, or the start of the clock a use task shares its maximum with); otherwise now, as before. The use that created the task is stamped
    /// once (triggered_by_event, triggered_by_ref). The id of the new task, or null when nothing was created.
    /// </remarks>
    internal async Task<Guid?> CreateFromEventAsync(ReviewTaskTemplate t, string kind, Guid subjectId, Guid siteId, string sourceEventRef, CancellationToken ct,
        DateTimeOffset? startAt = null, string? triggeredByEvent = null, Guid? triggeredByRef = null, SubjectClockStart? clockStart = null)
    {
        if (t.Status != ReviewTemplateStates.Active || !t.SubjectKinds.Contains(kind)) return null;
        if (await db.Set<ReviewTask>().AsNoTracking().AnyAsync(x => x.TemplateId == t.Id && x.SourceEventRef == sourceEventRef, ct)) return null;
        if (await OpenOnSubjectAsync(t.Id, kind, subjectId, ct)) return null;
        return (await NewTaskAsync(t, siteId, kind, subjectId, null, null, sourceEventRef, ct, startAt, triggeredByEvent, triggeredByRef, clockStart: clockStart)).Id;
    }

    private async Task<ReviewTask> NewTaskAsync(ReviewTaskTemplate t, Guid siteId, string kind, Guid? subjectId, string? batchRef, string? batchJson, string? sourceEventRef,
        CancellationToken ct, DateTimeOffset? startAt = null, string? triggeredByEvent = null, Guid? triggeredByRef = null, string? triggerCode = null, string? triggerReason = null,
        SubjectClockStart? clockStart = null)
    {
        var id = Ids.New();
        var now = clock.UtcNow;
        var clockId = await clocks.StartSubjectClockAsync(ClockSubjectKinds.ReviewTask, id, siteId, t.ClockTemplateCode, startAt ?? now, ClockReferencePrefix + id.ToString("D"), ct,
            clockStart); // Run 14 R3 (RR12): the event starter's hosted start (start key, source run, local date and zone)
        var task = new ReviewTask
        {
            Id = id, SiteId = siteId, TemplateId = t.Id, SubjectKind = kind, SubjectId = subjectId, BatchRef = batchRef, BatchItems = batchJson, SourceEventRef = sourceEventRef,
            AssigneeRoleId = t.AssigneeRoleId, AssigneeRoleTemplate = t.AssigneeRoleId is null ? t.AssigneeRoleTemplate : null, State = RS.Open, ClockId = clockId,
            TriggeredByEvent = triggeredByEvent, TriggeredByRef = triggeredByEvent is null ? null : triggeredByRef, TriggerCode = triggerCode, TriggerReason = triggerReason,
        };
        db.Add(task);
        await db.SaveChangesAsync(ct);
        var due = (await clocks.SubjectClockStatesAsync([clockId], ct)).GetValueOrDefault(clockId);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TaskCreated, ReviewEntityTypes.Task, task.Id, null,
            new
            {
                template_id = t.Id, template_code = t.Code, site_id = siteId, subject_kind = kind, subject_id = subjectId, batch_ref = batchRef,
                batch_item_count = batchJson is null ? (int?)null : JsonSerializer.Deserialize<List<string>>(batchJson, Json)!.Count, assignee_role_id = t.AssigneeRoleId,
                clock_id = clockId, due_local_date = due.DueLocalDate, due_at = due.DueAt, source_event_ref = sourceEventRef, assignee_role_template = task.AssigneeRoleTemplate,
                triggered_by_event = task.TriggeredByEvent, triggered_by_ref = task.TriggeredByRef, started_at = startAt ?? now, trigger_code = triggerCode,
                trigger_reason = triggerReason,
            }, null, SiteId: siteId), ct);
        await NotifyHoldersAsync(task, t, due.DueLocalDate, ct);
        log.LogInformation("Review task {TaskId} created at site {SiteId} with clock {ClockId}", task.Id, siteId, clockId);
        return task;
    }

    /// <summary>
    /// Whether the subject exists in the organization AND belongs to <paramref name="siteId"/> (R1X_C): a record of another site answers like an
    /// unknown id. K576: pack records are subjects now that app.pack_record exists (site-checked like the others).
    /// </summary>
    private async Task<bool> SubjectExistsAsync(string kind, Guid id, Guid siteId, CancellationToken ct) => kind switch
    {
        ReviewSubjectKinds.WorkOrder => await db.Set<WorkOrder>().AnyAsync(x => x.Id == id && x.SiteId == siteId, ct),
        ReviewSubjectKinds.Asset => await db.Set<Asset>().Where(x => x.Id == id).Select(x => (Guid?)x.LocationId).FirstOrDefaultAsync(ct) is { } loc
                                    && await SiteOfLocationAsync(loc, ct) == siteId,
        ReviewSubjectKinds.Location => await db.Set<LocationNode>().AnyAsync(x => x.Id == id, ct) && await SiteOfLocationAsync(id, ct) == siteId,
        ReviewSubjectKinds.CalcRun => await db.Set<CalcRun>().AnyAsync(x => x.Id == id && x.SiteId == siteId, ct),
        ReviewSubjectKinds.PackRecord => await db.Set<PackRecord>().AnyAsync(x => x.Id == id && x.SiteId == siteId, ct),
        // Run 15 R7 (FDA-36, M280): an approved calibration record is at its instrument's site
        ReviewSubjectKinds.CalibrationRecord => await db.Set<CalibrationRecord>().Where(x => x.Id == id).Select(x => (Guid?)x.AssetId).FirstOrDefaultAsync(ct) is { } calAsset
                                               && await db.Set<Asset>().Where(x => x.Id == calAsset).Select(x => (Guid?)x.LocationId).FirstOrDefaultAsync(ct) is { } calLoc
                                               && await SiteOfLocationAsync(calLoc, ct) == siteId,
        _ => false,
    };

    private async Task<Guid?> SiteOfLocationAsync(Guid locationId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM app.location_closure c JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
            WHERE c.descendant_id = {locationId}
            """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct);

    private Task<bool> OpenOnSubjectAsync(Guid templateId, string kind, Guid subjectId, CancellationToken ct) =>
        db.Set<ReviewTask>().AsNoTracking().AnyAsync(x => x.TemplateId == templateId && x.SubjectKind == kind && x.SubjectId == subjectId && x.State == RS.Open, ct);

    // ------------------------------------------------------------------------------------------------ tasks: read

    public async Task<IReadOnlyList<ReviewTaskView>> ListAsync(string? state, CancellationToken ct = default)
    {
        var filter = string.IsNullOrWhiteSpace(state) ? ReviewTaskFilters.Open : state.Trim();
        if (!ReviewTaskFilters.All.Contains(filter)) throw new ValidationException("state", "Choose open, late, done or cancelled.");
        var dbState = filter == ReviewTaskFilters.Late ? RS.Open : filter;
        var viewer = await ViewerAsync(ct);
        var q = await WithoutHiddenSubjectsAsync(db.Set<ReviewTask>().AsNoTracking().Where(x => x.State == dbState), ct);
        if (!viewer.AllSites)
        {
            var sites = viewer.WholeSites.ToList();
            var roles = viewer.Roles.Keys.ToList();
            var templates = viewer.Templates.Keys.ToList();
            var me = Me;
            // Run 12 R1d (F511): a per-person task has no role; Run 12 R3 (S22, M123): a role-template task, and the person's own task
            q = q.Where(x => sites.Contains(x.SiteId) || (x.AssigneeRoleId != null && roles.Contains(x.AssigneeRoleId.Value))
                             || (x.AssigneeRoleTemplate != null && templates.Contains(x.AssigneeRoleTemplate)) || x.AssigneeUserId == me);
        }

        var rows = (await q.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(ListMax).ToListAsync(ct)).Where(viewer.Sees).ToList();
        rows = await WithoutExternalOutOfScopeAsync(rows, ct);
        var views = await ViewsAsync(rows, ct);
        return filter == ReviewTaskFilters.Late ? [.. views.Where(v => v.Late)] : views;
    }

    public async Task<ReviewTaskView> GetAsync(Guid id, CancellationToken ct = default) => (await ViewsAsync([await VisibleAsync(id, false, ct)], ct))[0];

    // ------------------------------------------------------------------------------------------------ tasks: transitions

    /// <summary>A holder of the role at the task's site claims an open task (once; the same holder again is a no-op).</summary>
    public async Task<ReviewTaskView> ClaimAsync(Guid id, CancellationToken ct = default)
    {
        var task = await VisibleAsync(id, true, ct);
        await EnsureHolderAsync(task, "Only holders of the review role at this site can claim it.", ct);
        if (task.State != RS.Open) throw Invalid("This review task is no longer open.");
        if (task.ClaimedBy is { } by && by != Me) throw Invalid("Someone else has claimed this review task.");
        if (task.ClaimedBy is null)
        {
            task.ClaimedBy = Me;
            task.ClaimedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(ReviewEvents.TaskClaimed, ReviewEntityTypes.Task, task.Id, new { claimed_by = (Guid?)null },
                new { claimed_by = task.ClaimedBy, claimed_at = task.ClaimedAt }, null, SiteId: task.SiteId), ct);
        }

        return (await ViewsAsync([task], ct))[0];
    }

    /// <summary>PEN-10-AC7: a person holding the role completes with an outcome; the due clock is satisfied in the same transaction.</summary>
    public async Task<ReviewTaskView> CompleteAsync(Guid id, CompleteReviewTask req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // D9, D30; Run 15 R7 (FDA-36-AC2): a non-person is refused before the task is looked up (a caller with no grant learns nothing either way)
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person completes a review task.");
        var task = await VisibleAsync(id, true, ct);
        await EnsureHolderAsync(task, "Only holders of the review role at this site can complete it.", ct);
        if (task.State != RS.Open) throw Invalid("This review task is no longer open.");
        if (task.ClaimedBy is { } by && by != Me) throw Invalid("Someone else has claimed this review task.");
        var t = await db.Set<ReviewTaskTemplate>().AsNoTracking().SingleAsync(x => x.Id == task.TemplateId, ct);
        // Run 15 R7 (FDA-36, PD27, RC13; M281): a template whose tasks complete by their signed review record is never completed by hand
        if (t.CompleteByRecord) throw new CodedException(409, ReviewCodes.CompletedByRecord, ReviewCodes.CompletedByRecordText);
        if (t.SignatureRequired) throw new ValidationException("signature", SignatureDeferred);
        // Run 12 R3 (SAF-32, F739): a renewing review (the procedure inspection) is completed by its certified record, never by hand
        if (t.RenewsOnComplete) throw Invalid("This review is completed by the certified inspection record, not by hand.");
        var outcome = req.Outcome?.Trim();
        if (string.IsNullOrEmpty(outcome)) throw new ValidationException("outcome", "Give the outcome of the review.");
        if (outcome.Length > OutcomeMax) throw new ValidationException("outcome", $"Keep the outcome to {OutcomeMax} characters.");
        var now = clock.UtcNow;
        task.ClaimedBy ??= Me;
        task.ClaimedAt ??= now;
        task.State = RS.Done;
        task.Outcome = outcome;
        task.CompletedBy = Me;
        task.CompletedAt = now;
        await db.SaveChangesAsync(ct);
        if (task.ClockId is { } clockId) await clocks.SatisfySubjectClockAsync(clockId, now, ct);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TaskCompleted, ReviewEntityTypes.Task, task.Id, new { state = RS.Open },
            new { state = task.State, outcome, completed_by = task.CompletedBy, completed_at = now, clock_id = task.ClockId }, null, SiteId: task.SiteId), ct);
        // Run 12 R3 (SAF-31-AC2, A18): the completion's hooks (the retraining record of a deviation) in this transaction
        var done = new CompletedReviewTask(task.Id, t.Id, t.Code, task.SiteId, task.SubjectKind, task.SubjectId, task.AssigneeUserId, task.TriggeredByEvent, task.TriggeredByRef,
            Me, now);
        foreach (var hook in completedHooks) await hook.CompletedAsync(done, ct);
        return (await ViewsAsync([task], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ Run 12 R3: the record services (IReviewTaskEngine)

    /// <summary>
    /// SAF-32 (InspectionCertificationService): the open task is completed by the person whose signature certified the record (the due clock is
    /// satisfied), and a renews_on_complete template opens its successor on the same subject with the due clock started from
    /// <paramref name="renewFrom"/> (the inspection's time: its site-local date plus the template's clock). Audited in the caller's unit of work.
    /// </summary>
    public async Task<RenewedReviewTask> CompleteFromRecordAsync(Guid taskId, string outcome, DateTimeOffset renewFrom, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person completes a review task."); // D9, D30, S27
        var task = await db.Set<ReviewTask>().SingleOrDefaultAsync(x => x.Id == taskId, ct) ?? throw new NotFoundException(TaskEntity);
        if (task.State != RS.Open) throw Invalid("This review task is no longer open.");
        var t = await db.Set<ReviewTaskTemplate>().AsNoTracking().SingleAsync(x => x.Id == task.TemplateId, ct);
        var text = outcome.Length > OutcomeMax ? outcome[..OutcomeMax] : outcome;
        var now = clock.UtcNow;
        task.ClaimedBy ??= Me;
        task.ClaimedAt ??= now;
        task.State = RS.Done;
        task.Outcome = text;
        task.CompletedBy = Me;
        task.CompletedAt = now;
        await db.SaveChangesAsync(ct);
        if (task.ClockId is { } clockId) await clocks.SatisfySubjectClockAsync(clockId, now, ct);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TaskCompleted, ReviewEntityTypes.Task, task.Id, new { state = RS.Open },
            new { state = task.State, outcome = text, completed_by = task.CompletedBy, completed_at = now, clock_id = task.ClockId }, null, SiteId: task.SiteId), ct);
        if (!t.RenewsOnComplete || t.Status != ReviewTemplateStates.Active || task.SubjectId is not { } subject) return new RenewedReviewTask(task.Id, null, null);
        var next = await NewTaskAsync(t, task.SiteId, task.SubjectKind, subject, null, null, null, ct, renewFrom);
        var due = next.ClockId is { } nc ? (await clocks.SubjectClockStatesAsync([nc], ct)).GetValueOrDefault(nc).DueLocalDate : null;
        return new RenewedReviewTask(task.Id, next.Id, due);
    }

    /// <summary>
    /// SAF-31-AC2 (DeviationService): a per-person task of a template (no due clock; the due date when given), on a subject of the site, with
    /// the use that created it stamped once. Audited reviews.task.created in the caller's unit of work; the assignee is told.
    /// </summary>
    public async Task<Guid> CreatePersonTaskAsync(string templateCode, string subjectKind, Guid subjectId, Guid siteId, Guid assigneeUserId, DateOnly? dueOn, string triggeredByEvent,
        Guid triggeredByRef, CancellationToken ct = default)
    {
        var t = await db.Set<ReviewTaskTemplate>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == templateCode && x.Status == ReviewTemplateStates.Active, ct)
                ?? throw new CodedException(409, ReviewCodes.InvalidTransition, "The review template of this follow-up is not set up for this organization.");
        if (!t.SubjectKinds.Contains(subjectKind)) throw new ValidationException("subjectKind", "Choose a subject kind of this review template: " + string.Join(", ", t.SubjectKinds) + ".");
        var task = new ReviewTask
        {
            Id = Ids.New(), SiteId = siteId, TemplateId = t.Id, SubjectKind = subjectKind, SubjectId = subjectId, AssigneeUserId = assigneeUserId, State = RS.Open, DueOn = dueOn,
            TriggeredByEvent = triggeredByEvent, TriggeredByRef = triggeredByRef,
        };
        db.Add(task);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TaskCreated, ReviewEntityTypes.Task, task.Id, null,
            new
            {
                template_id = t.Id, template_code = t.Code, site_id = siteId, subject_kind = subjectKind, subject_id = subjectId, assignee_user_id = assigneeUserId, due_on = dueOn,
                triggered_by_event = triggeredByEvent, triggered_by_ref = triggeredByRef,
            }, null, SiteId: siteId), ct);
        var data = new Dictionary<string, string>
        {
            ["subject"] = "Review task waiting", ["body"] = $"{t.Name}: due {dueOn?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "-"}",
            ["link"] = $"/reviews/{task.Id}", ["count"] = "1",
        };
        if (assigneeUserId != SystemActor.Id)
            await notifier.NotifyAsync(new NotifyRequest(NoticeType, [assigneeUserId], data, ReviewEntityTypes.Task, task.Id, $"review_task_created:{task.Id:N}"), ct);
        return task.Id;
    }

    public async Task<Guid?> CreateRoleTaskAsync(string templateCode, string subjectKind, Guid subjectId, Guid siteId, string triggeredByEvent, Guid triggeredByRef,
        CancellationToken ct = default)
    {
        var t = await db.Set<ReviewTaskTemplate>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == templateCode && x.Status == ReviewTemplateStates.Active, ct)
                ?? throw new CodedException(409, ReviewCodes.InvalidTransition, "The review template of this follow-up is not set up for this organization.");
        if (!t.SubjectKinds.Contains(subjectKind)) throw new ValidationException("subjectKind", "Choose a subject kind of this review template: " + string.Join(", ", t.SubjectKinds) + ".");
        if (await OpenOnSubjectAsync(t.Id, subjectKind, subjectId, ct)) return null;
        var task = new ReviewTask
        {
            Id = Ids.New(), SiteId = siteId, TemplateId = t.Id, SubjectKind = subjectKind, SubjectId = subjectId, AssigneeRoleId = t.AssigneeRoleId,
            AssigneeRoleTemplate = t.AssigneeRoleId is null ? t.AssigneeRoleTemplate : null, State = RS.Open, TriggeredByEvent = triggeredByEvent, TriggeredByRef = triggeredByRef,
        };
        db.Add(task);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TaskCreated, ReviewEntityTypes.Task, task.Id, null,
            new
            {
                template_id = t.Id, template_code = t.Code, site_id = siteId, subject_kind = subjectKind, subject_id = subjectId, assignee_role_id = t.AssigneeRoleId,
                assignee_role_template = task.AssigneeRoleTemplate, triggered_by_event = triggeredByEvent, triggered_by_ref = triggeredByRef,
            }, null, SiteId: siteId), ct);
        await NotifyHoldersAsync(task, t, null, ct);
        return task.Id;
    }

    public async Task<bool> RoleTemplateUsableAsync(string templateCode, string subjectKind, CancellationToken ct = default) =>
        await db.Set<ReviewTaskTemplate>().AsNoTracking().Where(x => x.Code == templateCode && x.Status == ReviewTemplateStates.Active).Select(x => x.SubjectKinds)
            .SingleOrDefaultAsync(ct) is { } kinds && kinds.Contains(subjectKind);

    /// <summary>
    /// Run 14 R1 (RR14; REF-03): the review task of a provisional clock: one open task of the template on the subject (the existing open task is
    /// returned), its due clock marked provisional at insert. Called by ProvisionalClockPort in the caller's unit of work.
    /// </summary>
    internal async Task<(ReviewTask Task, bool Created)> CreateProvisionalAsync(ReviewTaskTemplate t, string kind, Guid subjectId, Guid siteId, string sourceEventRef,
        DateTimeOffset startAt, CancellationToken ct)
    {
        var existing = await db.Set<ReviewTask>().SingleOrDefaultAsync(x => x.TemplateId == t.Id && x.SourceEventRef == sourceEventRef, ct)
                       ?? await db.Set<ReviewTask>().FirstOrDefaultAsync(x => x.TemplateId == t.Id && x.SubjectKind == kind && x.SubjectId == subjectId && x.State == RS.Open, ct);
        if (existing is not null) return (existing, false);
        clocks.MarkNextClockProvisional();
        try
        {
            return (await NewTaskAsync(t, siteId, kind, subjectId, null, null, sourceEventRef, ct, startAt), true);
        }
        finally
        {
            clocks.ClearNextClockProvisional(); // R1-3: a refused start never marks the next clock of the scope
        }
    }

    /// <summary>Run 14 R1 (RR14): a voided provisional clock closes its open review task with the decision reason (cancelled; the clock is closed by the caller).</summary>
    internal async Task CloseForProvisionalVoidAsync(Guid taskId, string reason, CancellationToken ct)
    {
        var task = await db.Set<ReviewTask>().SingleOrDefaultAsync(x => x.Id == taskId, ct);
        if (task is null || task.State != RS.Open) return;
        task.State = RS.Cancelled;
        task.CancelReason = reason.Length > ReasonMax ? reason[..ReasonMax] : reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TaskCancelled, ReviewEntityTypes.Task, task.Id, new { state = RS.Open },
            new { state = task.State, clock_id = task.ClockId, provisional_void = true }, reason, SiteId: task.SiteId), ct);
    }

    /// <summary>PEN-10-AC8: an administrator cancels an open task with a reason; the due clock is closed with it.</summary>
    public async Task<ReviewTaskView> CancelAsync(Guid id, CancelReviewTask req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var task = await VisibleAsync(id, true, ct);
        await access.EnsureAsync(Areas.Reviews, Actions.Administer, task.SiteId, "You cannot cancel review tasks at this site.", ct);
        if (task.State != RS.Open) throw Invalid("Only an open review task can be cancelled.");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason)) throw new ValidationException("reason", ReasonRequired);
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        task.State = RS.Cancelled;
        task.CancelReason = reason;
        await db.SaveChangesAsync(ct);
        if (task.ClockId is { } clockId) await clocks.CloseSubjectClockAsync(clockId, reason, ct);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TaskCancelled, ReviewEntityTypes.Task, task.Id, new { state = RS.Open },
            new { state = task.State, clock_id = task.ClockId }, reason, SiteId: task.SiteId), ct);
        return (await ViewsAsync([task], ct))[0];
    }

    /// <summary>PEN-10-AC3: a role holder (or an administrator) asks to move the due date with a reason; the clock template's count and cap apply.</summary>
    public async Task<ReviewExtensionView> RequestExtensionAsync(Guid id, RequestReviewExtension req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 14 R4 (REF-37-AC2, REF-46-AC7; RR16): a due clock whose template allows no extensions refuses the core flow for a person who may view
        // the clock at the task's site, before the queue rules (the recorded submission is the only path that moves such a due)
        var raw = await db.Set<ReviewTask>().AsNoTracking().Where(x => x.Id == id).Select(x => new { x.SiteId, x.ClockId }).SingleOrDefaultAsync(ct);
        if (raw?.ClockId is { } rawClock && await access.HasForSiteAsync(Areas.Clocks, Actions.View, raw.SiteId, ct) && await clocks.AllowsNoExtensionsAsync(rawClock, ct))
            throw new ValidationException(req.NewDueAt is not null ? "newDueAt" : "newDueLocalDate", "This clock's template allows no extensions.");
        var task = await VisibleAsync(id, false, ct);
        if (!await HoldsRoleAsync(task, ct) && !await access.HasForSiteAsync(Areas.Reviews, Actions.Administer, task.SiteId, ct))
        {
            throw new ForbiddenException("Only holders of the review role at this site, or an administrator, can ask for an extension.");
        }

        if (task.State != RS.Open || task.ClockId is not { } clockId) throw Invalid("This review task is no longer open.");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason)) throw new ValidationException("reason", ReasonRequired);
        var min = await db.Set<ReviewTaskTemplate>().AsNoTracking().Where(x => x.Id == task.TemplateId).Select(x => x.JustificationMinLength).SingleAsync(ct);
        if (reason.Length < min) throw new ValidationException("reason", $"Give a reason of at least {min} characters.");
        var e = await clocks.RequestSubjectExtensionAsync(clockId, new RequestClockExtension(req.NewDueLocalDate, reason, req.NewDueAt), ct);
        return ExtensionView(task.Id, e);
    }

    /// <summary>PEN-10-AC3: another person with reviews.administer decides the request (self-approval 403); an approval is audited reviews.task.extended.</summary>
    public async Task<ReviewTaskView> DecideExtensionAsync(Guid id, Guid extensionId, DecideReviewExtension req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var task = await VisibleAsync(id, false, ct);
        await access.EnsureAsync(Areas.Reviews, Actions.Administer, task.SiteId, "You cannot decide review extensions at this site.", ct);
        if (task.ClockId is not { } clockId) throw new NotFoundException("Clock extension");
        var before = (await clocks.SubjectClockStatesAsync([clockId], ct)).GetValueOrDefault(clockId);
        var e = await clocks.DecideSubjectExtensionAsync(clockId, extensionId, new DecideClockExtension(req.Approve, req.Reason), ct);
        if (e.Status == ClockExtensionStatuses.Approved)
        {
            var after = (await clocks.SubjectClockStatesAsync([clockId], ct)).GetValueOrDefault(clockId);
            await audit.WriteAsync(new AuditEntry(ReviewEvents.TaskExtended, ReviewEntityTypes.Task, task.Id, new { due_local_date = before.DueLocalDate, due_at = before.DueAt },
                new { due_local_date = after.DueLocalDate, due_at = after.DueAt, extension_id = e.Id, requested_by = e.RequestedBy, decided_by = e.DecidedBy, clock_id = clockId },
                e.DecisionReason, SiteId: task.SiteId), ct);
        }

        return (await ViewsAsync([task], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ visibility (queue by role and site)

    /// <summary>The caller's queue reach: every site (system, or administer / auditor everywhere), whole sites (administer or auditor there) and role sites.</summary>
    private sealed record Viewer(bool AllSites, HashSet<Guid> WholeSites, Dictionary<Guid, (bool All, HashSet<Guid> Sites)> Roles)
    {
        /// <summary>Run 12 R3 (S22, M123): the role templates the caller holds (through any role made from them) with the sites of each.</summary>
        public Dictionary<string, (bool All, HashSet<Guid> Sites)> Templates { get; init; } = new(StringComparer.Ordinal);

        /// <summary>Run 12 R3: the caller (a per-person task is its assignee's).</summary>
        public Guid Me { get; init; }

        public bool Holds(ReviewTask t) =>
            (t.AssigneeRoleId is { } rid && Roles.TryGetValue(rid, out var r) && (r.All || r.Sites.Contains(t.SiteId)))
            || (t.AssigneeRoleTemplate is { } rt && Templates.TryGetValue(rt, out var x) && (x.All || x.Sites.Contains(t.SiteId)))
            || (t.AssigneeUserId is { } u && u == Me);

        public bool Sees(ReviewTask t) => AllSites || WholeSites.Contains(t.SiteId) || Holds(t);
    }

    private Viewer? _viewer;

    private async Task<Viewer> ViewerAsync(CancellationToken ct)
    {
        if (_viewer is not null) return _viewer;
        if (access.IsSystem) return _viewer = new Viewer(true, [], []);
        var admin = await access.SitesAsync(Areas.Reviews, Actions.Administer, ct);
        var reviewView = await access.SitesAsync(Areas.Reviews, Actions.View, ct);
        var auditView = await access.SitesAsync(Areas.Audit, Actions.View, ct);
        var roles = await RolesOfAsync(Me, ct);
        var templates = await TemplatesOfAsync(roles, ct);
        // null = every site; an auditor is a holder of reviews.view AND audit.view at the site
        if (admin is null || (reviewView is null && auditView is null)) return _viewer = new Viewer(true, [], roles) { Templates = templates, Me = Me };
        IEnumerable<Guid> auditor = reviewView is null ? auditView! : auditView is null ? reviewView : reviewView.Intersect(auditView);
        var whole = new HashSet<Guid>(admin);
        whole.UnionWith(auditor);
        return _viewer = new Viewer(false, whole, roles) { Templates = templates, Me = Me };
    }

    /// <summary>Run 12 R3 (S22): the role templates behind the roles the caller holds, with the union of those roles' sites.</summary>
    private async Task<Dictionary<string, (bool All, HashSet<Guid> Sites)>> TemplatesOfAsync(Dictionary<Guid, (bool All, HashSet<Guid> Sites)> roles, CancellationToken ct)
    {
        var result = new Dictionary<string, (bool All, HashSet<Guid> Sites)>(StringComparer.Ordinal);
        if (roles.Count == 0) return result;
        var ids = roles.Keys.ToList();
        var codes = await db.Set<Role>().AsNoTracking().Where(r => ids.Contains(r.Id) && r.TemplateCode != null && r.Status == "active")
            .Select(r => new { r.Id, r.TemplateCode }).ToListAsync(ct);
        foreach (var c in codes)
        {
            var held = roles[c.Id];
            var cur = result.TryGetValue(c.TemplateCode!, out var x) ? x : (false, new HashSet<Guid>());
            cur.Item1 |= held.All;
            cur.Item2.UnionWith(held.Sites);
            result[c.TemplateCode!] = cur;
        }

        return result;
    }

    /// <summary>The roles the user holds now (direct and through live teams) with the sites of each.</summary>
    private async Task<Dictionary<Guid, (bool All, HashSet<Guid> Sites)>> RolesOfAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var direct = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                            join sc in db.Set<SiteScope>().AsNoTracking() on ra.SiteScopeId equals sc.Id
                            where ra.UserId == userId && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                            select new { ra.RoleId, ScopeId = sc.Id, sc.AppliesToAll }).ToListAsync(ct);
        var teams = await (from tm in db.Set<TeamMember>().AsNoTracking()
                           join team in db.Set<Team>().AsNoTracking() on tm.TeamId equals team.Id
                           join tra in db.Set<TeamRoleAssignment>().AsNoTracking() on tm.TeamId equals tra.TeamId
                           join sc in db.Set<SiteScope>().AsNoTracking() on tra.SiteScopeId equals sc.Id
                           where tm.UserId == userId && tm.LeftOn == null && team.Status == "active" && tra.EffectiveFrom <= now && (tra.EffectiveTo == null || tra.EffectiveTo > now)
                           select new { tra.RoleId, ScopeId = sc.Id, sc.AppliesToAll }).ToListAsync(ct);
        var rows = direct.Concat(teams).ToList();
        var scopeIds = rows.Where(r => !r.AppliesToAll).Select(r => r.ScopeId).Distinct().ToList();
        var scopeSites = await db.Set<SiteScopeSite>().AsNoTracking().Where(s => scopeIds.Contains(s.SiteScopeId)).Select(s => new { s.SiteScopeId, s.SiteId }).ToListAsync(ct);
        var result = new Dictionary<Guid, (bool All, HashSet<Guid> Sites)>();
        foreach (var r in rows)
        {
            var cur = result.TryGetValue(r.RoleId, out var x) ? x : (false, new HashSet<Guid>());
            if (r.AppliesToAll) cur.Item1 = true;
            else cur.Item2.UnionWith(scopeSites.Where(s => s.SiteScopeId == r.ScopeId).Select(s => s.SiteId));
            result[r.RoleId] = cur;
        }

        return result;
    }

    /// <summary>A task by id the caller may see in the queue; otherwise the unknown-id 404 (no existence leak).</summary>
    private async Task<ReviewTask> VisibleAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<ReviewTask>() : db.Set<ReviewTask>().AsNoTracking();
        var task = await (await WithoutHiddenSubjectsAsync(q, ct)).SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(TaskEntity);
        if (!(await ViewerAsync(ct)).Sees(task) || (await WithoutExternalOutOfScopeAsync([task], ct)).Count == 0) throw new NotFoundException(TaskEntity);
        return task;
    }

    /// <summary>
    /// Run 9 Gate 4 V14: for an external account (sign-only or external read), a task whose subject is a pack record outside the account's scope
    /// (the pack record detail rule: its sites, record types and record dates) is left out; other subject kinds keep the queue rule above.
    /// </summary>
    private async Task<List<ReviewTask>> WithoutExternalOutOfScopeAsync(List<ReviewTask> rows, CancellationToken ct)
    {
        var subjects = rows.Where(x => x.SubjectKind == ReviewSubjectKinds.PackRecord && x.SubjectId is not null).Select(x => x.SubjectId!.Value).Distinct().ToList();
        if (subjects.Count == 0 || access.IsSystem || !await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct)) return rows;
        var visible = await packRecords.VisibleAsync(subjects, ct);
        return [.. rows.Where(x => x.SubjectKind != ReviewSubjectKinds.PackRecord || x.SubjectId is not { } s || visible.Contains(s))];
    }

    /// <summary>
    /// Run 9 R4-FIX3 (sweep d; PEN-32-AC1, D14): a review task whose subject is a pack record of a type hidden from the caller is not listed and
    /// answers the unknown-id 404 (it would name the hidden record); one subquery in the caller's query.
    /// </summary>
    private async Task<IQueryable<ReviewTask>> WithoutHiddenSubjectsAsync(IQueryable<ReviewTask> q, CancellationToken ct)
    {
        var hiddenTypes = (await visibility.HiddenTypesAsync(ct)).ToList();
        if (hiddenTypes.Count == 0) return q;
        var hidden = PackAuditVisibility.HiddenPackRecordIds(db, hiddenTypes);
        return q.Where(x => !(x.SubjectKind == ReviewSubjectKinds.PackRecord && x.SubjectId != null && hidden.Contains(x.SubjectId.Value)));
    }

    /// <summary>R5-FIX L4: whether the subject is a pack record of a type hidden from the caller (the filter of <see cref="WithoutHiddenSubjectsAsync"/>).</summary>
    private async Task<bool> HiddenSubjectAsync(string kind, Guid subjectId, CancellationToken ct)
    {
        if (kind != ReviewSubjectKinds.PackRecord) return false;
        var hiddenTypes = (await visibility.HiddenTypesAsync(ct)).ToList();
        return hiddenTypes.Count > 0 && await PackAuditVisibility.HiddenPackRecordIds(db, hiddenTypes).AnyAsync(id => id == subjectId, ct);
    }

    private async Task<bool> HoldsRoleAsync(ReviewTask task, CancellationToken ct)
    {
        if (access.IsSystem) return false;
        return (await ViewerAsync(ct)).Holds(task); // Run 12 R1d (F511); Run 12 R3 (S22): a role-template task, and a per-person task's assignee
    }

    private async Task EnsureHolderAsync(ReviewTask task, string message, CancellationToken ct)
    {
        if (!await HoldsRoleAsync(task, ct)) throw new ForbiddenException(message);
    }

    // ------------------------------------------------------------------------------------------------ Run 15 R7: IReviewTaskRecordPort

    /// <summary>Run 15 R7 (FDA-36, spec 4.6): the task and its template's completion rule, under RLS (null: unknown or another organization's).</summary>
    public async Task<ReviewTaskFacts?> FactsAsync(Guid taskId, CancellationToken ct = default) =>
        await (from k in db.Set<ReviewTask>().AsNoTracking()
               join t in db.Set<ReviewTaskTemplate>().AsNoTracking() on k.TemplateId equals t.Id
               where k.Id == taskId
               select new ReviewTaskFacts(k.Id, k.SiteId, t.Code, t.PackCode, k.SubjectKind, k.SubjectId, k.State, t.CompleteByRecord, k.AssigneeRoleTemplate ?? t.AssigneeRoleTemplate))
            .SingleOrDefaultAsync(ct);

    /// <summary>Run 15 R7 (FDA-36, spec 4.6): the holder check of claim and complete, for the record route (false for a task the caller cannot see).</summary>
    public async Task<bool> IsHolderAsync(Guid taskId, CancellationToken ct = default)
    {
        var task = await db.Set<ReviewTask>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == taskId, ct);
        return task is not null && await HoldsRoleAsync(task, ct);
    }

    /// <summary>Run 15 R7 (FDA-36, spec 4.6): the record route claims the task for the person who opens its review record (the claim rule of <see cref="ClaimAsync(Guid, CancellationToken)"/>).</summary>
    async Task IReviewTaskRecordPort.ClaimAsync(Guid taskId, CancellationToken ct) => await ClaimAsync(taskId, ct);

    /// <summary>The active people who hold the role at the site now (direct or through a live team).</summary>
    private async Task<List<Guid>> HoldersAsync(Guid roleId, Guid siteId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var direct = from ra in db.Set<RoleAssignment>().AsNoTracking()
                     join sc in db.Set<SiteScope>().AsNoTracking() on ra.SiteScopeId equals sc.Id
                     where ra.RoleId == roleId && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                           && (sc.AppliesToAll || db.Set<SiteScopeSite>().Any(s => s.SiteScopeId == sc.Id && s.SiteId == siteId))
                     select ra.UserId;
        var viaTeams = from tm in db.Set<TeamMember>().AsNoTracking()
                       join team in db.Set<Team>().AsNoTracking() on tm.TeamId equals team.Id
                       join tra in db.Set<TeamRoleAssignment>().AsNoTracking() on tm.TeamId equals tra.TeamId
                       join sc in db.Set<SiteScope>().AsNoTracking() on tra.SiteScopeId equals sc.Id
                       where tra.RoleId == roleId && tm.LeftOn == null && team.Status == "active" && tra.EffectiveFrom <= now && (tra.EffectiveTo == null || tra.EffectiveTo > now)
                             && (sc.AppliesToAll || db.Set<SiteScopeSite>().Any(s => s.SiteScopeId == sc.Id && s.SiteId == siteId))
                       select tm.UserId;
        var ids = (await direct.ToListAsync(ct)).Concat(await viaTeams.ToListAsync(ct)).Distinct().ToList();
        return await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id) && u.Status == "active").Select(u => u.Id).ToListAsync(ct);
    }

    /// <summary>Run 12 R3 (S22): the active people holding a role made from the role template, assigned at the site (direct, live).</summary>
    private async Task<List<Guid>> TemplateHoldersAsync(string template, Guid siteId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        return await (from r in db.Set<Role>().AsNoTracking()
                      join ra in db.Set<RoleAssignment>().AsNoTracking() on r.Id equals ra.RoleId
                      join u in db.Set<AppUser>().AsNoTracking() on ra.UserId equals u.Id
                      join sc in db.Set<SiteScope>().AsNoTracking() on ra.SiteScopeId equals sc.Id
                      where r.TemplateCode == template && r.Status == "active" && u.Status == "active" && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                            && (sc.AppliesToAll || db.Set<SiteScopeSite>().Any(s => s.SiteScopeId == sc.Id && s.SiteId == siteId))
                      select u.Id).Distinct().ToListAsync(ct);
    }

    private async Task NotifyHoldersAsync(ReviewTask task, ReviewTaskTemplate t, DateOnly? due, CancellationToken ct)
    {
        var holders = t.AssigneeRoleId is { } roleId ? await HoldersAsync(roleId, task.SiteId, ct)
            : t.AssigneeRoleTemplate is { } template ? await TemplateHoldersAsync(template, task.SiteId, ct) : [];
        var to = holders.Where(u => u != SystemActor.Id).ToList();
        // Run 12 Gate 4 (CSE-25): a task about a pack record notifies only the holders who may open that record (its type not hidden from them,
        // pack_records.view at its site); a holder who would get a link that 404s is not told the task (or the record) exists
        if (task.SubjectKind == ReviewSubjectKinds.PackRecord && task.SubjectId is { } recordId) to = await MayOpenRecordAsync(to, recordId, ct);
        if (to.Count == 0) return;
        var data = new Dictionary<string, string>
        {
            ["subject"] = "Review task waiting", ["body"] = $"{t.Name}: due {due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "-"}",
            ["link"] = $"/reviews/{task.Id}", ["count"] = "1",
        };
        await notifier.NotifyAsync(new NotifyRequest(NoticeType, to, data, ReviewEntityTypes.Task, task.Id, $"review_task_created:{task.Id:N}"), ct);
    }

    /// <summary>Run 12 Gate 4 (CSE-25): the people of <paramref name="users"/> who may open the pack record (type visibility and pack_records.view at its site).</summary>
    private async Task<List<Guid>> MayOpenRecordAsync(List<Guid> users, Guid recordId, CancellationToken ct)
    {
        var record = await (from p in db.Set<PackRecord>().AsNoTracking()
                            join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                            where p.Id == recordId
                            select new { p.SiteId, t.Code }).SingleOrDefaultAsync(ct);
        if (record is null) return [];
        var allowed = new List<Guid>();
        foreach (var u in users)
        {
            if (!(await access.OfUserAsync(u, ct)).HasForSite(Areas.PackRecords, Actions.View, record.SiteId)) continue;
            if ((await visibility.HiddenTypesForAsync(u, ct)).Contains(record.Code)) continue;
            allowed.Add(u);
        }

        return allowed;
    }

    // ------------------------------------------------------------------------------------------------ views

    private async Task<List<ReviewTaskView>> ViewsAsync(IReadOnlyList<ReviewTask> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var templateIds = rows.Select(r => r.TemplateId).Distinct().ToList();
        var templates = await db.Set<ReviewTaskTemplate>().AsNoTracking().Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var roleIds = rows.Select(r => r.AssigneeRoleId).Distinct().ToList();
        var roles = await db.Set<Role>().AsNoTracking().Where(r => roleIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var clockIds = rows.Where(r => r.ClockId != null).Select(r => r.ClockId!.Value).ToList();
        var states = await clocks.SubjectClockStatesAsync(clockIds, ct);
        // Run 12 R5b (O-1): a pack record subject is named by its title (the rows reaching here already passed the pack visibility filter).
        // Run 12 review fix L5 (fixitems_r5b 5): the title only for a record the caller may open (the pack record subject gate: type visibility
        // AND pack_records.view at the record's site); a queue reader who cannot read the record gets recordLabel null
        var packIds = rows.Where(r => r.SubjectKind == ReviewSubjectKinds.PackRecord && r.SubjectId is not null).Select(r => r.SubjectId!.Value).Distinct().ToList();
        var readable = packIds.Count == 0 ? new HashSet<Guid>() : await packRecords.VisibleAsync(packIds, ct);
        var labelled = packIds.Where(readable.Contains).ToList();
        var titles = labelled.Count == 0 ? []
            : await db.Set<PackRecord>().AsNoTracking().Where(p => labelled.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Title, ct);
        return [.. rows.Select(r =>
        {
            var t = templates[r.TemplateId];
            var c = r.ClockId is { } cid ? states.GetValueOrDefault(cid) : default;
            var label = r.SubjectKind == ReviewSubjectKinds.PackRecord && r.SubjectId is { } sid ? titles.GetValueOrDefault(sid) : null;
            return new ReviewTaskView(r.Id, r.TemplateId, t.Code, t.Name, r.SiteId, r.SubjectKind, r.SubjectId, r.BatchRef,
                r.BatchItems is null ? null : JsonSerializer.Deserialize<List<string>>(r.BatchItems, Json), r.AssigneeRoleId, r.AssigneeRoleId is { } rid ? roles.GetValueOrDefault(rid) : null, r.State,
                // Run 12 R6 (SAF-07 AC3): a task without a due clock shows its due_on date (a pack record follow-up, a per-person task)
                r.State == RS.Open && c.Late, r.ClockId, r.ClockId is null ? r.DueOn : c.DueLocalDate, c.DueAt, c.Status, r.ClaimedBy, r.ClaimedAt, r.Outcome, r.CompletedBy,
                r.CompletedAt, r.CancelReason, r.SourceEventRef, r.CreatedAt, r.CreatedBy, r.RowVersion, r.AssigneeRoleTemplate, r.AssigneeUserId, r.TriggeredByEvent,
                r.TriggeredByRef, label, r.TriggerCode, r.TriggerReason);
        })];
    }

    private async Task<List<ReviewTemplateView>> TemplateViewsAsync(IReadOnlyList<ReviewTaskTemplate> rows, CancellationToken ct)
    {
        var roleIds = rows.Where(r => r.AssigneeRoleId != null).Select(r => r.AssigneeRoleId!.Value).Distinct().ToList();
        var roles = await db.Set<Role>().AsNoTracking().Where(r => roleIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        return [.. rows.Select(t => new ReviewTemplateView(t.Id, t.Code, t.Name, t.Version, t.AssigneeRoleId, t.AssigneeRoleId is { } rid ? roles.GetValueOrDefault(rid) : null,
            t.ClockTemplateCode, t.SubjectKinds, t.BatchAllowed, t.SignatureRequired, t.JustificationMinLength, t.CreateOnEventCode, t.PackCode, t.Status, t.RetiredAt,
            t.RetireReason, t.CreatedAt, t.RowVersion, t.AssigneeRoleTemplate, t.RenewsOnComplete))];
    }

    private static ReviewExtensionView ExtensionView(Guid taskId, WorkOrderClockExtension e) =>
        new(e.Id, taskId, e.ClockId, e.Status, e.NewDueLocalDate, e.NewDueAt, e.Reason, e.RequestedBy, e.RequestedAt, e.DecidedBy, e.DecidedAt);

    private static CodedException Invalid(string message) => new(409, ReviewCodes.InvalidTransition, message);

    private Guid Me => actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;
}
