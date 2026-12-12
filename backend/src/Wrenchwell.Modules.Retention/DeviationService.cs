using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R3 (SAF-31; Functional Spec Safety R3 sections 3.4, 4 DeviationService, 5; Addendum S5c, S27; forks F504, F739): the deviations and
/// inadequacies of a lockout inspection are entries of kind deviation (post_lock: they stay writable after the certification) on the generic
/// entry service, so the events are the generic records.packentry.added / status_changed and records.packlink.added (F504).
/// <list type="bullet">
/// <item>Record: pack_records.edit; Deviations found must be yes (422); an employee is named for the employee category (422).</item>
/// <item>Follow-up: work_order makes a corrective work order on the record's first linked asset (the one creation routine) linked with role
/// corrective; retraining makes a per-person review task of safety.deviation_retraining on the record for the assignee (triggered_by the
/// entry), linked review_task. Its completion writes the employee's training record (IReviewTaskCompletedHook, Identity).</item>
/// <item>Resolve: closed (pack_records.edit) or accepted (pack_records.approve, 403 otherwise), a reason of 3 to 500 characters (422
/// reason_required), once (409 deviation_already_resolved).</item>
/// </list>
/// A non-person is refused first (regulated_action_person_only, one refusal row, S27); a record outside the caller's organization or sites
/// answers the unknown-id 404. Everything is written in the request's unit of work.
/// </summary>
public sealed class DeviationService(AppDbContext db, PackRecordService records, PackRecordEntryService entries, PackRecordLinkService links, PackRecordAccess access,
    IClock clock, IServiceProvider services)
{
    public const string Category = "category";
    public const string Description = "description";
    public const string Employee = "employee";
    public const string EmployeeCategory = "employee_knowledge_or_use";
    public const string KindWorkOrder = "work_order";
    public const string KindRetraining = "retraining";
    public const string OutcomeClosed = "closed";
    public const string OutcomeAccepted = "accepted";
    public const string CorrectiveRole = "corrective";
    public const string TriggeredBy = "deviation";
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;

    public async Task<PackRecordEntryView> RecordAsync(Guid recordId, RecordDeviation req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionEntry, ct); // S27: a person only, before anything else
        var (row, _) = await InspectionAsync(recordId, ct);
        // SAF-31 design guard: before the certification a deviation needs Deviations found yes; after the lock the locked answer stays and a
        // deviation found later is still recorded (post_lock entries, S5c)
        if (row.LockedAt is null && PackRecordFields.Read(row.Fields).GetValueOrDefault(InspectionR12Values.FieldDeviationsFound) != InspectionR12Values.Yes)
            throw new CodedException(422, PackRecordCodes.FieldsInvalid, SafetyInspectionCodes.DeviationsNotFound,
                new Dictionary<string, object?> { ["field"] = InspectionR12Values.FieldDeviationsFound });
        if (req.Category?.Trim() == EmployeeCategory && req.Employee is null)
            throw new CodedException(422, PackRecordCodes.FieldsInvalid, SafetyInspectionCodes.EmployeeRequired, new Dictionary<string, object?> { ["field"] = Employee });
        var fields = new Dictionary<string, JsonElement>
        {
            [Description] = JsonSerializer.SerializeToElement(req.Description), [Category] = JsonSerializer.SerializeToElement(req.Category?.Trim()),
        };
        if (req.Employee is { } employee) fields[Employee] = JsonSerializer.SerializeToElement(employee.ToString());
        return await entries.AddOwnedAsync(recordId, new AddPackRecordEntry(InspectionR12Values.DeviationKind, fields, null, null), ct); // Gate 4 (CSE-10): the owner
    }

    public async Task<DeviationFollowUpView> FollowUpAsync(Guid recordId, Guid entryId, DeviationFollowUp req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionLink, ct); // S27
        var (row, _) = await InspectionAsync(recordId, ct);
        var entry = await DeviationAsync(row.Id, entryId, ct);
        if (entry.Status != "open") throw new CodedException(409, SafetyInspectionCodes.DeviationAlreadyResolved, SafetyInspectionCodes.DeviationAlreadyResolvedText);
        var kind = req.Kind?.Trim();
        var text = PackRecordFields.Read(entry.Fields).GetValueOrDefault(Description) ?? "Inspection deviation";
        if (kind is KindWorkOrder or KindRetraining) await EnsureNoFollowUpAsync(entry.Id, kind, ct);
        switch (kind)
        {
            case KindWorkOrder:
            {
                var asset = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == row.Id && l.LinkKind == Run12SafetyValues.LinkAsset && l.EndedAt == null)
                    .OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).Select(l => (Guid?)l.TargetId).FirstOrDefaultAsync(ct);
                Guid location;
                if (asset is { } a) location = await db.Set<Asset>().AsNoTracking().Where(x => x.Id == a).Select(x => x.LocationId).SingleAsync(ct);
                else location = row.LocationNodeId ?? row.SiteId;
                // Run 12 RF D (r3 item 3): the corrective order's client id is the deviation entry's id, so one deviation has at most one
                // corrective order by the work order key itself (EnsureNoFollowUpAsync reads it)
                var order = await services.GetRequiredService<IInspectionOrderPort>().CreateCorrectiveAsync(new InspectionOrderRequest(entry.Id,
                    $"Inspection deviation: {Shorten(text, 150)}", $"Deviation recorded on the lockout inspection {row.Title}: {text}", location, asset is { } aa ? [aa] : [],
                    await DefaultPriorityAsync(ct), WorkOrderSources.FollowUp, null), ct);
                var link = await links.AddFollowUpAsync(row.Id, new AddPackRecordLink(Run12SafetyValues.LinkWorkOrder, order.Id, null, CorrectiveRole), ct); // Gate 4 (F1056): a post_lock follow-up
                return new DeviationFollowUpView(entry.Id, KindWorkOrder, order.Id, null, link.Id);
            }

            case KindRetraining:
            {
                if (req.AssigneeUserId is not { } assignee)
                    throw new CodedException(422, PackRecordCodes.FieldsInvalid, SafetyInspectionCodes.AssigneeRequired, new Dictionary<string, object?> { ["field"] = "assigneeUserId" });
                if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == assignee && u.Status == "active" && u.Id != SystemActor.Id, ct)) throw new NotFoundException("User");
                var today = SiteDateMath.ToSiteLocalDate(clock.UtcNow, await db.Set<Site>().AsNoTracking().Where(s => s.Id == row.SiteId).Select(s => s.TimeZone).SingleAsync(ct));
                var dueDays = await DueDaysAsync(InspectionR12Values.RetrainingTemplate, ct);
                var task = await services.GetRequiredService<IReviewTaskEngine>().CreatePersonTaskAsync(InspectionR12Values.RetrainingTemplate, ReviewSubjectKinds.PackRecord, row.Id,
                    row.SiteId, assignee, dueDays is { } d ? today.AddDays(d) : null, TriggeredBy, entry.Id, ct);
                var link = await links.AddFollowUpAsync(row.Id, new AddPackRecordLink(Run12SafetyValues.LinkReviewTask, task, null, null), ct); // Gate 4 (F1056)
                return new DeviationFollowUpView(entry.Id, KindRetraining, null, task, link.Id);
            }

            default:
                throw new ValidationException("kind", "Choose the follow-up: work_order or retraining.");
        }
    }

    public async Task<PackRecordEntryView> ResolveAsync(Guid recordId, Guid entryId, ResolveDeviation req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await records.RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionEntryStatus, ct); // S27
        var (row, _) = await InspectionAsync(recordId, ct);
        var entry = await DeviationAsync(row.Id, entryId, ct);
        var outcome = req.Outcome?.Trim();
        if (outcome is not (OutcomeClosed or OutcomeAccepted)) throw new ValidationException("outcome", "Choose the outcome: closed or accepted.");
        if (outcome == OutcomeAccepted && !await access.HasAsync(Actions.Approve, row.SiteId, ct)) throw new ForbiddenException(SafetyInspectionCodes.AcceptNeedsApprove);
        var reason = req.Reason?.Trim();
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax)
            throw new CodedException(422, SafetyInspectionCodes.ReasonRequired, SafetyInspectionCodes.ReasonRequiredText, new Dictionary<string, object?> { ["field"] = "reason" });
        if (entry.Status != "open") throw new CodedException(409, SafetyInspectionCodes.DeviationAlreadyResolved, SafetyInspectionCodes.DeviationAlreadyResolvedText);
        return await entries.ChangeOwnedStatusAsync(row.Id, entryId, new ChangePackRecordEntryStatus(outcome, reason, null), ct); // Gate 4 (CSE-10)
    }

    /// <summary>
    /// Run 12 RF D (fixitems_r3 item 3): one follow-up of a kind per deviation. The deviation entry row is locked FOR UPDATE (two clicks are
    /// serialized in the request's unit of work), then a corrective order made from it (its id is the entry id) or a retraining task triggered
    /// by it (review_task.triggered_by_ref, write-once) refuses a second one: 409 deviation_followup_exists, nothing created. A retry with the
    /// same X-Client-Operation-Id is answered by the pipeline with the first answer before this runs.
    /// </summary>
    private async Task EnsureNoFollowUpAsync(Guid entryId, string kind, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record_entry WHERE id = {entryId} FOR UPDATE", ct);
        var exists = kind == KindWorkOrder
            ? await db.Set<WorkOrder>().AsNoTracking().AnyAsync(w => w.Id == entryId, ct)
            : await (from t in db.Set<ReviewTask>().AsNoTracking()
                     join tt in db.Set<ReviewTaskTemplate>().AsNoTracking() on t.TemplateId equals tt.Id
                     where t.TriggeredByRef == entryId && t.TriggeredByEvent == TriggeredBy && tt.Code == InspectionR12Values.RetrainingTemplate
                     select t.Id).AnyAsync(ct);
        if (exists) throw new CodedException(409, SafetyInspectionCodes.FollowUpExists, SafetyInspectionCodes.FollowUpExistsText);
    }

    /// <summary>A lockout inspection the caller may edit at its site (the unknown-id 404 otherwise, also for another record type).</summary>
    private async Task<(PackRecord Row, RecordType Type)> InspectionAsync(Guid recordId, CancellationToken ct)
    {
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct);
        if (type.Code != InspectionR12Values.InspectionType) throw new NotFoundException(PackRecordService.Entity);
        access.EnsurePerson();
        await records.EnsureAsync(Actions.Edit, row.SiteId, ct);
        return (row, type);
    }

    private async Task<PackRecordEntry> DeviationAsync(Guid recordId, Guid entryId, CancellationToken ct) =>
        await db.Set<PackRecordEntry>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == entryId && e.PackRecordId == recordId && e.EntryKind == InspectionR12Values.DeviationKind, ct)
        ?? throw new NotFoundException(PackRecordEntryService.Entity);

    private async Task<Guid> DefaultPriorityAsync(CancellationToken ct) =>
        await (from v in db.Set<ConfigListValue>().AsNoTracking()
               join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
               where l.NameNormalized == WorkOrderLists.Priority.ToLowerInvariant() && v.Active
               orderby v.SortOrder
               select v.Id).FirstAsync(ct);

    /// <summary>The due days of a pack review template (review_task_templates item due_days of the latest content naming it), or null.</summary>
    private async Task<int?> DueDaysAsync(string templateCode, CancellationToken ct)
    {
        var contents = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.Content != null).OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt)
            .Select(v => v.Content!).ToListAsync(ct);
        foreach (var c in contents)
        {
            if (JsonNode.Parse(c) is JsonObject o && o["review_task_templates"] is JsonArray items
                && items.OfType<JsonObject>().FirstOrDefault(i => (string?)i["code"] == templateCode) is { } item)
                return item["due_days"] is JsonValue v && v.TryGetValue<int>(out var days) && days > 0 ? days : null;
        }

        return null;
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max];
}
