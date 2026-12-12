using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;
using T = Wrenchwell.Modules.Work.Contracts.WorkOrderTransitions;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Where a new work order comes from (fork F37). The source is decided by the calling path, never by the client, and the
/// database keeps it immutable (tg_immutable_keys, M034). <see cref="RequestId"/>, <see cref="PmScheduleId"/> and
/// <see cref="ParentWorkOrderId"/> link the origin record; <see cref="Generated"/> marks a system-made order (PM).
/// R3a (F41): a conversion also names the request's requester (user or contact) and carries its safety flag (WOM-08).
/// </summary>
public sealed record WorkOrderOrigin(string Source, Guid? RequestId = null, Guid? PmScheduleId = null, Guid? ParentWorkOrderId = null, bool Generated = false,
    Guid? RequesterUserId = null, Guid? RequesterContactId = null, bool SafetyFlag = false, Guid? ParentStepId = null, Guid? PmCycleId = null,
    Guid? CreatedByRuleRunId = null, // Run 4 R7 (K132, K135): the automation run of a rule-made order (source rule exactly when set, ck_work_order_rule_provenance)
    string? FailureOriginKind = null, Guid? FailureOriginId = null) // Run 15 F1701: the failure event the order was made from (an inspection), for the observers' dedupe
{
    /// <summary>POST /work-orders: a person starts from a blank order (WOM-01-AC2).</summary>
    public static readonly WorkOrderOrigin Manual = new(WorkOrderSources.Manual);
}

public sealed partial class WorkOrderService
{
    /// <summary>
    /// POST /work-orders (WOM-02, WOM-01-AC2): a Draft order from scratch, source manual. Everything goes through the one
    /// creation routine <see cref="CreateFromAsync"/>, which conversion (R3), follow-ups and PM use later with their own origin.
    /// </summary>
    public Task<(WorkOrderView View, bool Replayed)> CreateAsync(CreateWorkOrder req, CancellationToken ct = default) => CreateFromAsync(req, WorkOrderOrigin.Manual, ct);

    /// <summary>
    /// The work order creation routine (WOM-01; fork F37; Functional Spec Work Orders v1 section 7.1). Creates a Draft order
    /// with the source of <paramref name="origin"/> (never a client value; immutable in the database). A client UUIDv7 id makes
    /// the call idempotent (spec 2.5): the same id with the same payload answers the original (Replayed), a different payload
    /// 422 client_id_conflict. Field errors are checked before any lookup, custom field values (WOM-40) before the number is
    /// taken, and the number is taken last inside the request's transaction, so a refused create consumes no number. No path
    /// skips the approval guard: every order starts as Draft and leaves it only by a transition.
    /// </summary>
    public async Task<(WorkOrderView View, bool Replayed)> CreateFromAsync(CreateWorkOrder req, WorkOrderOrigin origin, CancellationToken ct = default)
    {
        if (!WorkOrderSources.All.Contains(origin.Source, StringComparer.Ordinal)) throw new ArgumentException($"Unknown work order source '{origin.Source}'.", nameof(origin));
        if (req.Id is { } clientId && !Ids.IsVersion7(clientId))
        {
            throw new CodedException(422, WorkOrderCodes.InvalidId, "The id must be a version 7 UUID.");
        }

        var errors = new Dictionary<string, string[]>();
        var title = Clean(req.Title);
        if (title is null) errors["title"] = ["Enter a title."];
        else if (title.Length is < TitleMin or > TitleMax) errors["title"] = [$"Use {TitleMin} to {TitleMax} characters."];
        var description = Clean(req.Description);
        if (description is { Length: > DescriptionMax }) errors["description"] = [$"Keep the description to {DescriptionMax} characters."];
        if (req.TypeId is null) errors["typeId"] = ["Choose the type."];
        if (req.PriorityId is null) errors["priorityId"] = ["Choose the priority."];
        if (req.LocationId is null) errors["locationId"] = ["Choose the location."];
        CheckHours(req.EstimatedHours, errors);
        CheckCost(req.EstimatedCost, errors);
        var lateReason = Clean(req.LateReason);
        if (lateReason is { Length: > LongTextMax }) errors["lateReason"] = [$"Keep the reason to {LongTextMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var assetIds = (req.AssetIds ?? []).Distinct().ToList();

        if (req.Id is { } existingId && await db.Set<WorkOrder>().SingleOrDefaultAsync(w => w.Id == existingId, ct) is { } existing)
        {
            return (await ReplayAsync(existing, req, title!, description, assetIds, ct), true);
        }

        var type = await ListValueAsync(req.TypeId!.Value, WorkOrderLists.Type, ct);
        if (type is not { Active: true }) throw new ValidationException("typeId", "Choose a type from the list.");
        var setting = await db.Set<WorkOrderTypeSetting>().AsNoTracking().SingleOrDefaultAsync(s => s.TypeValueId == type.Id, ct)
            ?? throw new ValidationException("typeId", "This type has no closeout level yet. An administrator sets it under work order types.");
        var priority = await ListValueAsync(req.PriorityId!.Value, WorkOrderLists.Priority, ct);
        if (priority is not { Active: true }) throw new ValidationException("priorityId", "Choose a priority from the list.");

        var location = await LocationAsync(req.LocationId!.Value, ct) ?? throw new NotFoundException("Location");
        if (!await access.HasForSiteAsync(Areas.WorkOrders, Actions.Create, location.SiteId, ct)) throw new NotFoundException("Location");
        if (!location.Open) throw new ValidationException("locationId", "This location is closed. Choose an open location.");

        var assets = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToListAsync(ct);
        if (assets.Count != assetIds.Count) throw new NotFoundException("Asset");
        var assetSites = await SitesOfLocationsAsync(assets.Select(a => a.LocationId), ct);
        foreach (var a in assets)
        {
            if (!assetSites.TryGetValue(a.LocationId, out var assetSite) || !await access.HasForSiteAsync(Areas.WorkOrders, Actions.Create, assetSite, ct))
            {
                throw new NotFoundException("Asset");
            }
        }

        if (assets.Any(a => assetSites[a.LocationId] != location.SiteId)) throw new ValidationException("assetIds", "Every asset must be at the work order's site.");
        if (assets.Any(a => !AssetStatuses.IsLive(a.Status))) throw new ValidationException("assetIds", "A retired or disposed asset cannot be put on a work order.");
        if (req.ContactUserId is { } contact && !await ActiveUserAsync(contact, ct)) throw new ValidationException("contactUserId", "Choose an active person.");

        // R2b WOM-40: the values given, then the fields the type requires at create
        var values = await customFields.ParseAsync(req.CustomValues, ct);
        // Run 13 R3 (FL7, FLT-19 AC1, AC3): the type mapping's default value is stamped at create (an order on an asset of the requirement's class)
        var stamped = await customFields.DefaultsAsync(type.Id, assetIds, [.. values.Select(v => v.DefinitionId)], ct);
        values.AddRange(stamped);
        var missing = await customFields.MissingAsync(type.Id, null, [.. values.Select(v => v.DefinitionId)], [CustomFieldRequiredAt.Create], ct, assetIds);
        if (missing.Count > 0)
        {
            throw new CodedException(422, WorkOrderCodes.CustomFieldRequired, "Fill in " + string.Join(", ", missing.Select(m => m.Label)) + " for this type.",
                new Dictionary<string, object?>
                {
                    ["missing"] = missing.Select(m => m.Id).ToArray(),
                    ["errors"] = missing.ToDictionary(m => $"customValues.{m.Id}", m => new[] { $"{m.Label} is required for this type." }),
                });
        }

        // R4a (spec 6, F60): the work order template and the checklists to copy, resolved before the number is taken
        var plan = await PlanChecklistsAsync(req, type.Id, [.. assetIds.Select(id => assets.Single(x => x.Id == id))], ct, location.SiteId);
        var source = origin.Source == WorkOrderSources.Manual && plan.Template is not null ? WorkOrderSources.Template : origin.Source;

        var now = clock.UtcNow;
        var timing = await TimingAsync(req.OccurredAt, lateReason, now, ct);
        var me = actor.ActorKind == ActorKind.User ? actor.ActorId : (Guid?)null;
        var flaggedAssets = assets.Where(a => a.SafetyCritical).Select(a => a.Id).ToList();
        var typeFlag = type.Code == CloseoutLevels.SafetyCritical || setting.CloseoutLevel == CloseoutLevels.SafetyCritical;
        var number = await numbering.NextAsync(WorkOrderLists.NumberingAppliesTo, null, ct);

        var w = new WorkOrder
        {
            Id = req.Id ?? Ids.New(), Number = number, Title = title!, Description = description, SiteId = location.SiteId, LocationId = location.Id, TypeId = type.Id,
            CloseoutLevel = setting.CloseoutLevel, PriorityId = priority.Id, Status = S.Draft, SafetyFlag = flaggedAssets.Count > 0 || typeFlag || origin.SafetyFlag,
            PlannedWork = PlanningSeams.EffectivePlanned(req.PlannedWork, setting.PlannedDefault, origin.Generated, origin.PmScheduleId), Source = source, Generated = origin.Generated, RequestId = origin.RequestId,
            PmScheduleId = origin.PmScheduleId, PmCycleId = origin.PmCycleId, ParentWorkOrderId = origin.ParentWorkOrderId, ParentStepId = origin.ParentStepId, WorkOrderTemplateId = plan.Template?.Id,
            RequesterUserId = origin.RequestId is not null ? origin.RequesterUserId : me, RequesterContactId = origin.RequesterContactId, ContactUserId = req.ContactUserId ?? me,
            DueDate = req.DueDate, EstimatedHours = req.EstimatedHours, EstimatedCost = req.EstimatedCost, QrCode = NewQrCode(),
            CreatedByRuleRunId = source == WorkOrderSources.Rule ? origin.CreatedByRuleRunId : null, // Run 4 R7 (K135)
        };
        db.Add(w);
        var seq = 0;
        var lineIds = new List<Guid>();
        foreach (var a in assetIds.Select(id => assets.Single(x => x.Id == id)))
        {
            var line = new WorkOrderAsset { Id = Ids.New(), WorkOrderId = w.Id, AssetId = a.Id, Sequence = ++seq, EquipmentIdentifier = a.Tag, AssetSafetySnapshot = a.SafetyCritical };
            db.Add(line);
            lineIds.Add(line.Id);
        }

        customFields.AddForNew(w.Id, values);
        db.Add(StatusEvent(w.Id, null, S.Draft, T.Create, timing, now, null, null));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && req.Id is not null)
        {
            // the same client id arrived twice at once: the first one won the primary key
            throw new CodedException(422, WorkOrderCodes.ClientIdConflict, "This id is already used by another work order.");
        }

        await CopyChecklistsAsync(w, plan.Copies, lineIds, ct); // R4a spec 5: copy at creation (D7)
        var procedureItems = await AddProcedureItemsAsync(w, assetIds, ct); // Run 12 R1d (S8, F519): the procedures linked to the order's assets, pinned at acknowledgment
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.Created, WorkEntityTypes.WorkOrder, w.Id, null,
            new
            {
                number = w.Number, title = w.Title, status = w.Status, type_id = w.TypeId, type_code = type.Code, priority_id = w.PriorityId, priority_code = priority.Code,
                site_id = w.SiteId, location_id = w.LocationId, asset_ids = assetIds, closeout_level = w.CloseoutLevel, safety_flag = w.SafetyFlag, source = w.Source,
                generated = w.Generated, request_id = w.RequestId, planned_work = w.PlannedWork, due_date = w.DueDate, occurred_at = timing.Occurred, late_entry = timing.Late,
                custom_field_ids = values.Select(v => v.DefinitionId).ToArray(),
                work_order_template_id = w.WorkOrderTemplateId, checklist_version_ids = plan.Copies.Select(c => c.VersionId).ToArray(), // R4a
                parent_work_order_id = w.ParentWorkOrderId, parent_step_id = w.ParentStepId,
                pm_schedule_id = w.PmScheduleId, pm_cycle_id = w.PmCycleId, // Run 4 R3: the PM origin of a generated order
                created_by_rule_run_id = w.CreatedByRuleRunId, // Run 4 R7 (K135, PLT-60): the run of a rule-made order
                procedure_document_ids = procedureItems, // Run 12 R1d: the lockout items made for the procedures of the order's assets
            }, timing.LateReason, SiteId: w.SiteId), ct);
        // Run 13 R3 (FL7, FLT-19 AC6): each stamped default is audited in the create's transaction (source type_mapping)
        foreach (var s in stamped)
        {
            await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Work.Contracts.FleetMaintenanceEvents.NatureAssigned, WorkEntityTypes.WorkOrder, w.Id, null,
                new { work_order_id = w.Id, definition_id = s.DefinitionId, label = s.Label, value = s.Text, source = PackFieldValueSources.TypeMapping, type_code = type.Code },
                SiteId: w.SiteId), ct);
        }

        // Run 3 R7b (F137, Checklists spec events): one event per template copied onto the new order (explicit, from the work order
        // template, or by an auto-attach rule), on the order and naming the template and the version copied
        foreach (var copy in plan.Copies)
        {
            await audit.WriteAsync(new AuditEntry(ChecklistEvents.TemplateAttached, WorkEntityTypes.WorkOrder, w.Id, null,
                new { template_id = copy.TemplateId, version_id = copy.VersionId, work_order_number = w.Number }, SiteId: w.SiteId), ct);
        }

        // Run 9 R6 (PEN-43-AC1, AC6): a template attached by an asset's pack flag names the template, the flag and the asset (same transaction)
        foreach (var f in plan.ByFlag ?? [])
        {
            await audit.WriteAsync(new AuditEntry(WorkR6Events.AttachedByFlag, WorkEntityTypes.WorkOrder, w.Id, null, new
            {
                template_id = f.TemplateId, version_id = f.VersionId, flag_definition_id = f.FlagDefinitionId, flag_code = f.FlagCode, pack_code = f.PackCode, asset_id = f.AssetId,
                work_order_number = w.Number,
            }, SiteId: w.SiteId), ct);
        }

        if (w.SafetyFlag)
        {
            await audit.WriteAsync(new AuditEntry(WorkOrderEvents.SafetyFlagged, WorkEntityTypes.WorkOrder, w.Id, new { safety_flag = false },
                new { safety_flag = true, source_asset_ids = flaggedAssets, source_type = typeFlag ? type.Code : null },
                flaggedAssets.Count > 0 ? "Derived from a safety-critical asset" : typeFlag ? "Derived from a safety-critical type" : "Carried from the safety-flagged request", SiteId: w.SiteId), ct);
        }

        // Run 15 R7 (FDA-35; spec 4.5 (a), O3, RC8; F1701): the one creation routine tells the failure observers of every FAILURE order (source
        // failed_step, follow_up or calibration, or a type whose closeout level is breakdown, including one a person creates by hand), once per
        // asset, each in a savepoint (never blocking the create). The event names its origin (the failed step, the failed inspection or the parent
        // order it was made from) so an observer dedupes it against that origin's own notice: one failure event, one notice
        if (WorkOrderFailures.IsFailureOrder(w.Source, w.CloseoutLevel) && assetIds.Count > 0
            && services.GetService(typeof(WorkFailureObservers)) is WorkFailureObservers failureObservers)
        {
            var (originKind, originId) = FailureOrigin(w, origin);
            foreach (var failedAsset in assetIds)
                await failureObservers.FailureAsync(new WorkOrderFailureEvent(failedAsset, w.SiteId, WorkOrderFailureSources.WorkOrder, w.Id, w.Title, originKind, originId), ct);
        }

        // WOM-06 CL1: the response clock starts with the create when no approval applies (same transaction, own audit event)
        await clocks.OnCreatedAsync(w, WorkOrderApprovalRules.Applies(setting.ApprovalRequired, w.EstimatedCost, await ThresholdAsync(ct)), timing.Occurred, ct);
        log.LogInformation("Work order {WorkOrderId} created at site {SiteId} from source {Source} (safety flag {SafetyFlag})", w.Id, w.SiteId, w.Source, w.SafetyFlag);
        return (await ViewAsync(w, ct), false);
    }

    /// <summary>
    /// Run 15 F1701: the failure event a failure order belongs to: the origin its maker named (a failed inspection), else the failed step it was
    /// made from, else the order it follows up, else none (the order is its own failure event: a hand-made breakdown order, a calibration order).
    /// </summary>
    private static (string? Kind, Guid? Id) FailureOrigin(WorkOrder w, WorkOrderOrigin origin)
    {
        if (origin.FailureOriginId is { } named && origin.FailureOriginKind is { } kind) return (kind, named);
        if (w.ParentStepId is { } step) return (WorkOrderFailureSources.Step, step);
        if (w.ParentWorkOrderId is { } parent) return (WorkOrderFailureSources.WorkOrder, parent);
        return (null, null);
    }

    private async Task<WorkOrderView> ReplayAsync(WorkOrder w, CreateWorkOrder req, string title, string? description, List<Guid> assetIds, CancellationToken ct)
    {
        // the id never authorizes: an order the caller cannot see is a conflict, with no detail about it
        if (!await access.HasForSiteAsync(Areas.WorkOrders, Actions.View, w.SiteId, ct))
        {
            throw new CodedException(422, WorkOrderCodes.ClientIdConflict, "This id is already used by another work order.");
        }

        var lines = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w.Id).OrderBy(l => l.Sequence).Select(l => l.AssetId).ToListAsync(ct);
        var same = w.Title == title && w.Description == description && w.TypeId == req.TypeId && w.PriorityId == req.PriorityId && w.LocationId == req.LocationId
                   && lines.SequenceEqual(assetIds) && w.DueDate == req.DueDate && w.EstimatedHours == req.EstimatedHours && w.EstimatedCost == req.EstimatedCost
                   && (req.ContactUserId is null || w.ContactUserId == req.ContactUserId) && (req.PlannedWork is null || w.PlannedWork == req.PlannedWork);
        if (!same) throw new CodedException(422, WorkOrderCodes.ClientIdConflict, "This id was already used for a different work order.");
        return await ViewAsync(w, ct);
    }
}
