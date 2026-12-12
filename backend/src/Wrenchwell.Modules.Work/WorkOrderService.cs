using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;
using T = Wrenchwell.Modules.Work.Contracts.WorkOrderTransitions;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The work order core (Run 3 R1a: WOM-02, WOM-03 snapshot, WOM-04, WOM-05, WOM-08, WOM-41, WOM-42; Functional Spec Work
/// Orders v1 sections 2, 4, 6.1 and 8). The service shape follows TransferService and CustodyService: the request's one
/// transaction holds every write and its audit event (a failing audit write rolls the change back, decision D14), the
/// pure <see cref="WorkOrderStateTable"/> decides which pairs exist, and the guards, permissions and configuration are
/// applied here. Site scope (fork F15): an order outside the caller's work_orders.view sites answers 404 like another
/// organization's. The late-entry margin is rule data (rule set workorders.timestamps, key workorders.late_margin_minutes).
/// </summary>
public sealed partial class WorkOrderService(
    AppDbContext db,
    IAuditWriter audit,
    WorkAccess access,
    IActorContext actor,
    INumberingService numbering,
    RuleLookup rules,
    IClock clock,
    WorkOrderClocks clocks,
    WorkOrderCustomFields customFields,
    RequestNotices requestNotices,
    WorkOrderNotices notices,
    IQualificationCheck qualifications,
    WorkSideEffects side,
    WorkOrderPartRelease partRelease,
    IEnumerable<IWorkOrderTransitionListener> listeners,
    ILogger<WorkOrderService> log,
    IQualificationGate qualificationGate,
    Wrenchwell.Modules.Config.Contracts.IPackSwitches packs, // Run 9 R6 (PEN-43, PEN-44): pack flags and pack limit sets follow the site's pack switch
    Wrenchwell.Modules.Config.Contracts.IPackActivityGuard packGuard, // Run 9 R7 (PEN-52-AC7): permits of a pack template need the pack in force
    IProcedureQualificationCheck procedureChecks, // Run 12 R1d (SAF-35, S15, F540): the scope-aware authorized-employee warning
    IServiceProvider services) // Run 12 R2 (F525): resolves the one permit core lazily (its signature port's graph reaches back to this service)
{
    /// <summary>Run 12 R2 (F525): the one permit core (create and cancel of the work-order permit routes), resolved from the request scope on first use.</summary>
    private PermitService permitCore => services.GetService(typeof(PermitService)) as PermitService ?? throw new InvalidOperationException("PermitService is not registered.");

    private const string Entity = "Work order";

    /// <summary>R7a F123: the audit payload key that carries a bulk run's id on every event the run writes.</summary>
    internal const string BulkPayloadKey = "bulk_operation_id";

    /// <summary>R7a F123: set by the bulk evaluator while it runs one order's single action (scoped service: one request).</summary>
    internal Guid? BulkOperationId { get; set; }

    /// <summary>Clock skew accepted on a user-entered occurred-at in the future (the AssetService precedent).</summary>
    private static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(2);

    private const int TitleMin = 3;
    private const int TitleMax = 200;
    private const int DescriptionMax = 4000;
    private const int ReasonTextMax = 200;
    private const int LongTextMax = 1000;
    private const decimal HoursMax = 9_999_999.99m; // numeric(9,2)
    private const decimal CostMax = 999_999_999_999.99m; // numeric(14,2)

    // ------------------------------------------------------------------------------------------------ reads

    public async Task<WorkOrderView> GetAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await VisibleAsync(id, ct), ct);

    // the list (R7a: search, filters, sort, custom field columns) is in WorkOrderListQuery.cs

    /// <summary>The status timeline, newest first, with both times (WOM-42-AC4).</summary>
    public async Task<IReadOnlyList<WorkOrderHistoryEntry>> HistoryAsync(Guid id, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        var events = await db.Set<WorkOrderStatusEvent>().AsNoTracking().Where(e => e.WorkOrderId == w.Id)
            .OrderByDescending(e => e.RecordedAt).ThenByDescending(e => e.Id).ToListAsync(ct);
        var userIds = events.Where(e => e.ActorUserId != null).Select(e => e.ActorUserId!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var reasonIds = events.Where(e => e.ReasonId != null).Select(e => e.ReasonId!.Value).Distinct().ToList();
        var reasons = await db.Set<ConfigListValue>().AsNoTracking().Where(v => reasonIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        return events.Select(e =>
        {
            var reason = e.ReasonId is { } r ? reasons.GetValueOrDefault(r) : null;
            return new WorkOrderHistoryEntry(e.Id, e.Transition, e.FromStatus, e.ToStatus, e.OccurredAt, e.RecordedAt, e.LateEntry, e.LateReason, e.ActorUserId,
                e.ActorUserId is { } u ? names.GetValueOrDefault(u) : null, e.ReasonId, reason?.Code, reason?.Label, e.ReasonText);
        }).ToList();
    }

    // WO1 create: the creation routine (F37) is in WorkOrderCreation.cs

    // ------------------------------------------------------------------------------------------------ office fields (PATCH)

    /// <summary>
    /// Changes office fields (contract PATCH): only the fields present in the body; one field_changed audit event per
    /// changed field with its old and new value; a stale row version answers 412 with the current order; sealed orders 409.
    /// </summary>
    public async Task<WorkOrderView> PatchAsync(Guid id, JsonObject body, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, "You cannot edit work orders at this site.", ct);
        var rv = Read<int>(body, "rowVersion") ?? throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != w.RowVersion) throw new ConcurrencyException(await ViewAsync(w, ct));
        if (S.IsSealed(w.Status)) throw SealedRefusal(w, "This work order is closed, cancelled or declined and cannot be edited.");

        var changes = new List<(string Field, object? Old, object? New)>();
        var errors = new Dictionary<string, string[]>();
        if (body.ContainsKey("title"))
        {
            var title = Clean(ReadText(body, "title"));
            if (title is null) errors["title"] = ["Enter a title."];
            else if (title.Length is < TitleMin or > TitleMax) errors["title"] = [$"Use {TitleMin} to {TitleMax} characters."];
            else if (title != w.Title) changes.Add(("title", w.Title, title));
        }

        if (body.ContainsKey("description"))
        {
            var d = Clean(ReadText(body, "description"));
            if (d is { Length: > DescriptionMax }) errors["description"] = [$"Keep the description to {DescriptionMax} characters."];
            else if (d != w.Description) changes.Add(("description", w.Description, d));
        }

        if (body.ContainsKey("priorityId"))
        {
            var p = Read<Guid>(body, "priorityId");
            if (p is null || await ListValueAsync(p.Value, WorkOrderLists.Priority, ct) is not { Active: true }) errors["priorityId"] = ["Choose a priority from the list."];
            else if (p != w.PriorityId) changes.Add(("priorityId", w.PriorityId, p.Value));
        }

        if (body.ContainsKey("dueDate"))
        {
            var d = ReadDate(body, "dueDate");
            if (d != w.DueDate)
            {
                // Gate 4 G4-C2 (K22): the due date of an order whose PM is regulated or whose cycle carries a hard maximum is a
                // protected date: changing it needs work_orders.override at the site (single PATCH 403; the bulk row is refused)
                if (await ProtectedDueDateAsync(w, ct))
                {
                    await access.EnsureAsync(Areas.WorkOrders, Actions.Override, w.SiteId,
                        "Changing the due date of a regulated or hard-maximum PM order needs the override permission at this site.", ct);
                }

                changes.Add(("dueDate", w.DueDate, d));
            }
        }

        if (body.ContainsKey("estimatedHours"))
        {
            var h = Read<decimal>(body, "estimatedHours");
            CheckHours(h, errors);
            if (h != w.EstimatedHours) changes.Add(("estimatedHours", w.EstimatedHours, h));
        }

        if (body.ContainsKey("estimatedCost"))
        {
            var c = Read<decimal>(body, "estimatedCost");
            CheckCost(c, errors);
            if (c != w.EstimatedCost)
            {
                // spec 8: cost fields belong to holders of work_orders.view_costs
                await access.EnsureAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, "You cannot change cost fields at this site.", ct);
                changes.Add(("estimatedCost", w.EstimatedCost, c));
            }
        }

        if (body.ContainsKey("contactUserId"))
        {
            var u = Read<Guid>(body, "contactUserId");
            if (u is { } uid && !await ActiveUserAsync(uid, ct)) errors["contactUserId"] = ["Choose an active person."];
            else if (u != w.ContactUserId) changes.Add(("contactUserId", w.ContactUserId, u));
        }

        if (body.ContainsKey("plannedWork") && Read<bool>(body, "plannedWork") is { } pw && pw != w.PlannedWork)
        {
            // R7a F128 (WOM-07 AC2, WOM-45 AC4): a generated or PM-linked order is planned work and cannot be set to No
            if (PlanningSeams.PlannedChange(pw, w.Generated, w.PmScheduleId) is not null) errors["plannedWork"] = ["An order generated from a PM schedule is always planned work."];
            else changes.Add(("plannedWork", w.PlannedWork, pw));
        }

        // R6a WOM-03 AC3 (spec 5, F102): a type change; lowering the closeout level needs work_orders.override and a reason
        LevelChange? level = null;
        if (body.ContainsKey("typeId")) level = await TypeChangeAsync(w, Read<Guid>(body, "typeId"), ReadText(body, "overrideReason") ?? ReadText(body, "reason"), errors, changes, ct);
        if (errors.Count > 0) throw new ValidationException(errors);

        // R2b WOM-40: custom field values (keyed by definition id); a choice no longer offered cannot be set, a stored one stays
        var customChanges = new List<(Guid DefinitionId, string Label, object? Old, object? New)>();
        List<ResponsibleChange> responsible = [];
        var responsibleReason = Clean(ReadText(body, "reason"));
        if (body.ContainsKey("customValues"))
        {
            if (body["customValues"] is not (null or JsonObject)) throw Unreadable("customValues");
            var parsed = await customFields.ParseAsync(body["customValues"] as JsonObject, ct);
            // Run 13 R4 (FLT-45-AC6): a responsible inspector field naming a person without the qualification warns first (D6)
            responsible = await ResponsibleChangesAsync(w, parsed, Read<bool>(body, "acknowledgeWarnings") == true, responsibleReason, ct);
            customChanges = await customFields.SetAsync(w.Id, parsed, ct);
        }

        if (changes.Count == 0 && customChanges.Count == 0) return await ViewAsync(w, ct);

        foreach (var (field, _, value) in changes)
        {
            switch (field)
            {
                case "title": w.Title = (string)value!; break;
                case "description": w.Description = (string?)value; break;
                case "priorityId": w.PriorityId = (Guid)value!; break;
                case "dueDate": w.DueDate = (DateOnly?)value; break;
                case "estimatedHours": w.EstimatedHours = (decimal?)value; break;
                case "estimatedCost": w.EstimatedCost = (decimal?)value; break;
                case "contactUserId": w.ContactUserId = (Guid?)value; break;
                case "plannedWork": w.PlannedWork = (bool)value!; break;
                case "typeId": w.TypeId = (Guid)value!; break;
                case "closeoutLevel": w.CloseoutLevel = (string)value!; break;
            }
        }

        await db.SaveChangesAsync(ct);
        // Run 4 R1b CO-5: the bulk "change due date" passes its reason (changeReason) so each order's field_changed event carries it
        var changeReason = Clean(ReadText(body, "changeReason"));
        foreach (var (field, old, value) in changes)
        {
            var changed = new Dictionary<string, object?> { [field] = value, ["number"] = w.Number };
            if (BulkOperationId is { } op) changed[BulkPayloadKey] = op; // R7a F123: one event per order per change, with the shared bulk id
            await audit.WriteAsync(new AuditEntry(WorkOrderEvents.FieldChanged, WorkEntityTypes.WorkOrder, w.Id,
                new Dictionary<string, object?> { [field] = old }, changed, changeReason, w.SiteId, field), ct);
        }

        foreach (var (definition, label, old, value) in customChanges)
        {
            var field = $"customValues.{definition}";
            await audit.WriteAsync(new AuditEntry(WorkOrderEvents.FieldChanged, WorkEntityTypes.WorkOrder, w.Id,
                new Dictionary<string, object?> { [field] = old }, new Dictionary<string, object?> { [field] = value, ["label"] = label, ["number"] = w.Number }, null, w.SiteId, field), ct);
        }

        // Run 13 R3 (FL7, FLT-19 AC1; spec 3.5): a person setting a pack-provisioned field (the nature) is audited as its assignment
        if (customChanges.Count > 0)
        {
            var ids = customChanges.Select(c => c.DefinitionId).ToList();
            var packFields = await db.Set<CustomFieldDefinition>().AsNoTracking().Where(d => ids.Contains(d.Id) && d.PackItemCode != null).Select(d => d.Id).ToListAsync(ct);
            foreach (var (definition, label, _, value) in customChanges.Where(c => packFields.Contains(c.DefinitionId)))
            {
                await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Work.Contracts.FleetMaintenanceEvents.NatureAssigned, WorkEntityTypes.WorkOrder, w.Id, null,
                    new { work_order_id = w.Id, definition_id = definition, label, value, source = PackFieldValueSources.Person }, null, w.SiteId), ct);
            }
        }

        if (responsible.Count > 0) await ResponsibleSetAsync(w, responsible, responsibleReason, "person", ct); // Run 13 R4 (FLT-45-AC6)
        if (level is { Lowered: true }) await LevelOverriddenAsync(w, level, ct);

        // R7a F126a (spec 6.5): a priority change recalculates a running or paused response target from the elapsed counted time
        if (changes.Any(c => c.Field == "priorityId")) await clocks.RetargetAsync(w, ct);

        // R3b AP7: an estimate raised to or above the threshold after approval opens a re-approval round (status stays Approved)
        if (changes.Any(c => c.Field == "estimatedCost")) await ReapprovalIfNeededAsync(w, ct);
        return await ViewAsync(w, ct);
    }

    // ------------------------------------------------------------------------------------------------ transitions (spec 6.1)

    /// <summary>
    /// Takes one transition. Order of checks: 404 (scope), 412 (stale row version, with the current order), 409
    /// wo_invalid_transition (not in the matrix, deferred to a later round, or landing on a hidden status) with the
    /// caller's "allowed" list, 403 (the caller may not take this legal step), the approval guards (409), then the inputs
    /// (422). One status event row and one audit event of the catalog name, in the request's transaction.
    /// </summary>
    public async Task<WorkOrderView> TransitionAsync(Guid id, TransitionRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct, track: true);
        var code = req.Transition?.Trim();
        // R6a F103: completion goes only through POST /closeout (the closeout level guards always apply); other pairs keep wo_invalid_transition
        if (code == T.Complete && w.Status == S.InProgress) throw UseCloseout();
        if (string.IsNullOrEmpty(code)) throw new ValidationException("transition", "Choose the step to take.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != w.RowVersion) throw new ConcurrencyException(await ViewAsync(w, ct));

        var rulesNow = await RulesOfAsync(w, ct);
        if (!WorkOrderStateTable.TryGet(w.Status, code, out var target) || !T.ExecutedInR1a.Contains(code)
            || (code != T.Release && target is not null && rulesNow.Hidden.Contains(target)))
        {
            throw new CodedException(409, WorkOrderCodes.InvalidTransition, "This step is not possible from the work order's current status.",
                new Dictionary<string, object?> { ["allowed"] = await AllowedAsync(w, rulesNow, ct) });
        }

        if (!await MayAsync(w, code, ct)) throw new ForbiddenException("You cannot take this step on this work order.");
        if (code == T.Cancel) await EnsureNoOpenEpisodeAsync(w, ct); // R6a F101 (WO16): an open out-of-service episode blocks the cancel
        if (code == T.Submit && !rulesNow.ApprovalApplies)
        {
            throw new CodedException(409, WorkOrderCodes.ApprovalNotRequired, "No approval needed; approve instead.");
        }

        if (code == T.Approve && w.Status == S.Draft && rulesNow.ApprovalApplies)
        {
            throw new CodedException(409, WorkOrderCodes.ApprovalRequired, "This work order needs approval: submit it for approval first.");
        }

        // R3b (spec 6.3, F49): WO4 and WO5 decide the open approval round; the approver may not approve their own order
        WorkOrderApproval? round = null;
        if (code is T.Approve or T.Decline && w.Status == S.PendingApproval)
        {
            round = await OpenRoundAsync(w.Id, true, ct);
            if (round is not null && !IsPerson) throw new ForbiddenException("Only a person can decide an approval.");
            if (code == T.Approve) EnsureSeparation(w);
        }

        // R3b WO9: no re-approval pending, and an assignee starts (an unassigned order is taken by its starter)
        var takeOnStart = false;
        if (code == T.Start)
        {
            await EnsureNoReapprovalPendingAsync(w.Id, ct);
            var (mayStart, take) = await StartAssigneeAsync(w, ct);
            if (!mayStart) throw new CodedException(403, WorkOrderCodes.StartNeedsAssignee, "This work order is assigned to someone else. Ask a supervisor to reassign it.");
            takeOnStart = take;
        }

        ConfigListValue? reason = null;
        string? reasonText = null;
        if (ReasonListOf(code) is { } list)
        {
            if (req.ReasonId is not { } reasonId) throw new CodedException(422, WorkOrderCodes.ReasonRequired, "Choose a reason.");
            reason = await ListValueAsync(reasonId, list, ct);
            if (reason is not { Active: true }) throw new CodedException(422, WorkOrderCodes.ReasonInvalid, "Choose a reason from the list.");
            reasonText = Clean(req.ReasonText);
            if (reason.Code == WorkOrderLists.OtherCode && reasonText is null) throw new CodedException(422, WorkOrderCodes.ReasonTextRequired, "Describe the reason.");
            if (reasonText is { Length: > ReasonTextMax }) throw new ValidationException("reasonText", $"Keep the reason to {ReasonTextMax} characters.");
        }

        if (code == T.Start)
        {
            // R2b WOM-40-AC1: the custom fields the type requires at start (and at create, if added since) must be filled first
            var missing = await customFields.MissingAsync(w.TypeId, w.Id, [], [CustomFieldRequiredAt.Create, CustomFieldRequiredAt.Start], ct);
            if (missing.Count > 0)
            {
                throw new CodedException(409, WorkOrderCodes.CustomFieldRequiredAtStart, "Fill in " + string.Join(", ", missing.Select(m => m.Label)) + " before starting the work.",
                    new Dictionary<string, object?> { ["missing"] = missing.Select(m => m.Id).ToArray(), ["missingLabels"] = missing.Select(m => m.Label).ToArray() });
            }
        }

        // R4b (spec 8, F65; D8): the start gate - panel acknowledged, required permits current, before_start steps passed;
        // a hard item refuses with no override, a soft one needs a reason; fail closed. Never on complete or close (domain rule 5).
        GateResult? overridden = null;
        var gateReason = Clean(req.GateReason);
        if (StartGate.AppliesTo(code))
        {
            if (gateReason is { Length: > LongTextMax }) throw new ValidationException("gateReason", $"Keep the reason to {LongTextMax} characters.");
            overridden = await EnsureStartGateAsync(w, gateReason, req.OccurredAt, ct); // Run 9 Gate 4 H5: judged at the start's occurred time
        }

        // Gate 4 G4-C1 (K22, HIGH): a PM order (its cycle carries the hard maximum) and any order at a site with an enabled freeze rule
        // are scheduled only through the planning command (guards, schedule_change history, freeze snapshot); the Run 3 path keeps
        // working for plain orders at sites without a freeze rule (ruling, listed: no schedule_change row there).
        if (code == T.Schedule) await EnsureRun3ScheduleAllowedAsync(w, ct);

        if (code == T.Schedule && req.ScheduledStart is null)
        {
            throw new CodedException(422, WorkOrderCodes.ScheduledStartRequired, "Set the scheduled start.");
        }

        // R4a (C10, F58): every required checklist step has a result before the work is completed
        if (code == T.Complete) await EnsureStepsCompleteAsync(w, ct);

        var lateReason = Clean(req.LateReason);
        if (lateReason is { Length: > LongTextMax }) throw new ValidationException("lateReason", $"Keep the reason to {LongTextMax} characters.");
        var now = clock.UtcNow;
        var timing = await TimingAsync(req.OccurredAt, lateReason, now, ct);
        // Run 12 RF (r2 item 5; r2b item 1, F757): the device's permit list time is checked before anything is written (occurredAt skew tolerance)
        if (code == T.Start && req.PermitCachedAt is { } cacheTime) await PermitOfflineStart.EnsureCachedAtValidAsync(db, cacheTime, timing.Occurred, FutureTolerance, ct);

        // WO11: release returns to the stored prior status (a hidden status still resolves: hiding never deletes)
        var to = code == T.Release ? w.PriorStatus ?? S.Approved : target!;
        IReadOnlyDictionary<string, object?>? gatePayload = overridden is null ? null
            : new Dictionary<string, object?> { ["gate_override"] = true, ["gate_reason"] = gateReason, ["gate_missing"] = overridden.Missing.Select(m => m.Name).ToArray() };
        // R7a F129 (WOM-21 AC2): a cancel releases the planned part lines first, in the same transaction
        if (code == T.Cancel) await partRelease.ReleaseForCancelAsync(w, BulkOperationId, ct);
        await CommitTransitionAsync(w, code, to, timing, now, reason, reasonText, rulesNow.ApprovalApplies, false, ct, req.ScheduledStart, gatePayload);
        if (overridden is not null) await GateOverriddenAsync(w, overridden, gateReason!, ct);

        // R4a (IN1, IN2; F58): the inspection records of the order's inspection checklists, in the same transaction
        if (code == T.Complete) await RecordInspectionsAsync(w, timing, now, ct);

        // R3b: the approval side of the step (AP1 on submit; AP2 / AP3 decide the open round), the starter taking the order (WO9)
        if (code == T.Submit) await RequestRoundAsync(w, rulesNow, null, ct);
        if (round is not null && code == T.Approve) await DecideRoundAsync(w, round, WorkOrderApprovalStates.Approved, null, null, ct);
        if (round is not null && code == T.Decline) await DecideRoundAsync(w, round, WorkOrderApprovalStates.Declined, reason?.Id, reasonText, ct);
        if (takeOnStart) await TakeOnStartAsync(w, ct);
        // Run 12 R2c (SAF-52, F534): a start the device judged on its cached permit list: started_on_cache per permit of the order's closure, the
        // offline_start_flagged rows and the supervisors' notices, in this transaction (the start stands; nothing is discarded)
        if (code == T.Start && req.PermitCachedAt is { } cachedAt)
            await PermitOfflineStart.ApplyAsync(db, audit, notices, w, cachedAt, timing.Occurred, req.OfflineReason, ct);
        // Run 12 R1d (SAF-35-AC2, S15, F540): the start answers the authorized-employee warnings of the starter (never a block)
        if (code == T.Start)
        {
            var startWarnings = await StartWarningsAsync(w, ct);
            var prompts = await ShutdownPromptsAsync(w, ct); // Run 13b R2 (HR13, HCF-26): never blocks the start
            if (startWarnings.Count > 0 || prompts.Count > 0)
                return await ViewAsync(w, ct) with { Warnings = startWarnings.Count > 0 ? startWarnings : null, Prompts = prompts.Count > 0 ? prompts : null };
        }

        return await ViewAsync(w, ct);
    }

    /// <summary>Run 13b R2 (HR13, HCF-26): the shutdown prompts of the order's asset at its start (pack data; a failure is logged and swallowed, D4).</summary>
    private async Task<List<ShutdownPromptView>> ShutdownPromptsAsync(WorkOrder w, CancellationToken ct)
    {
        // Run 16 R5 (FX16-33, F1725): the read runs under a savepoint (as the asset out-of-service path, FX15-6): a database error in it aborts a
        // PostgreSQL transaction even when caught, so it is rolled back to the savepoint and the start, its event and audit row still commit
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(ShutdownPromptSavepoint, ct);
        try
        {
            var assets = await db.Set<WorkOrderAsset>().AsNoTracking().Where(a => a.WorkOrderId == w.Id).OrderBy(a => a.Sequence).Select(a => a.AssetId).ToListAsync(ct);
            var list = new List<ShutdownPromptView>();
            foreach (var assetId in assets)
                foreach (var p in await ShutdownPromptReads.ForAssetAsync(db, assetId, w.SiteId, ShutdownPromptReads.WorkOrderStart, ct))
                    list.Add(new ShutdownPromptView(p.Code, p.RecordType, p.PackCode, p.AssetId, p.Event, "This work shuts down a life-safety system. Open an impairment record?"));
            if (tx is not null) await tx.ReleaseSavepointAsync(ShutdownPromptSavepoint, ct);
            return list;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(ShutdownPromptSavepoint, CancellationToken.None);
            log.LogWarning(ex, "Shutdown prompt read failed for work order {WorkOrderId}", w.Id);
            return [];
        }
    }

    private const string ShutdownPromptSavepoint = "work_order_start_shutdown_prompts";

    /// <summary>
    /// The common part of a status step (R1a; R3b factored it out for the approval routes): the status, the status event and
    /// one audit event of the catalog name, the clock side (CL1-CL4), the requester's notice of a converted request and the
    /// status notice to the creator and requester (F50). <paramref name="exemption"/> marks WO18 (payload exemption true).
    /// Returns the status the order left.
    /// </summary>
    private async Task<string> CommitTransitionAsync(WorkOrder w, string code, string to, Timing timing, DateTimeOffset now, ConfigListValue? reason, string? reasonText,
        bool approvalApplies, bool exemption, CancellationToken ct, DateTimeOffset? scheduledStart = null, IReadOnlyDictionary<string, object?>? extra = null,
        bool implicitStart = false, string? pmFinding = null, string? pmFindingNote = null)
    {
        var from = w.Status;
        var prior = w.PriorStatus;
        switch (code)
        {
            case T.Hold: w.PriorStatus = from; break;
            case T.Release: w.PriorStatus = null; break;
            case T.Schedule: w.ScheduledStart = scheduledStart; break;
            case T.Unschedule: w.ScheduledStart = null; w.ScheduledEnd = null; break;
            case T.Complete:
                w.FirstCompletedAt ??= timing.Occurred;
                w.LastCompletedAt = w.FirstCompletedAt > timing.Occurred ? w.FirstCompletedAt : timing.Occurred;
                break;
        }

        w.Status = to;
        var statusEvent = StatusEvent(w.Id, from, to, code, timing, now, reason?.Id, reasonText);
        statusEvent.ImplicitStart = implicitStart; // R6a F99: the start performed by the first result or Mark complete
        db.Add(statusEvent);
        await db.SaveChangesAsync(ct);
        var payload = new Dictionary<string, object?>
        {
            ["number"] = w.Number, ["status"] = to, ["transition"] = code, ["occurred_at"] = timing.Occurred, ["late_entry"] = timing.Late,
            ["late_reason"] = timing.LateReason, ["reason_id"] = reason?.Id, ["reason_code"] = reason?.Code, ["reason_text"] = reasonText,
            ["prior_status"] = w.PriorStatus, ["scheduled_start"] = code == T.Schedule ? w.ScheduledStart : null,
        };
        if (implicitStart) payload["implicit_start"] = true;
        if (BulkOperationId is { } bulkOp) payload[BulkPayloadKey] = bulkOp; // R7a F123
        if (exemption) payload["exemption"] = true; // WO18: approved with exemption (after-the-fact approval due)
        foreach (var (key, value) in extra ?? new Dictionary<string, object?>()) payload[key] = value; // R4b: a start past a soft safety check
        await audit.WriteAsync(new AuditEntry(WorkOrderStateTable.EventOf(code)!, WorkEntityTypes.WorkOrder, w.Id,
            new { status = from, prior_status = code == T.Release ? prior : null }, payload,
            reasonText ?? reason?.Label ?? timing.LateReason ?? (exemption ? "Emergency exemption: approval after the fact" : null), SiteId: w.SiteId), ct);
        // WOM-06 CL1 to CL4: the clock side of the step, in the same transaction
        await clocks.OnTransitionAsync(w, code, approvalApplies, reason, reasonText, timing.Occurred, ct);
        // Run 4 R3 (PMS-12, PMS-16): the modules following an order (PM completion, cancel, reopen) write in this transaction, after the audit
        var transitionEvent = new WorkOrderTransitionEvent(w.Id, w.Number, w.SiteId, w.PmScheduleId, w.PmCycleId, code, from, to, timing.Occurred, reason?.Code, reasonText,
            pmFinding, pmFindingNote);
        foreach (var listener in listeners) await listener.OnTransitionAsync(transitionEvent, ct);
        // R3a (spec 10 request_progress, 11): the requester of a converted request is told when their status label changes
        if (w.RequestId is { } requestId) await requestNotices.OrderProgressedAsync(requestId, from, to, ct);
        // R3b F50 (spec 7.7): the creator and the requester are told, in status words only
        await notices.StatusChangedAsync(w, from, to, statusEvent.Id, ct);
        log.LogInformation("Work order {WorkOrderId} moved {From} -> {To} by {Transition}", w.Id, from, to, code);
        return from;
    }

    /// <summary>Gate 4 G4-C2: the order's PM is regulated (cycle copy, else the schedule) or its cycle has a hard maximum.</summary>
    private async Task<bool> ProtectedDueDateAsync(WorkOrder w, CancellationToken ct)
    {
        if (w.PmCycleId is { } cycleId)
        {
            var cycle = await db.Set<PmCycle>().AsNoTracking().Where(c => c.Id == cycleId).Select(c => new { c.Regulated, c.HardMaxLocalDate }).SingleOrDefaultAsync(ct);
            if (cycle is { Regulated: true } or { HardMaxLocalDate: not null }) return true;
        }

        return w.PmScheduleId is { } pmId && await db.Set<PmSchedule>().AsNoTracking().AnyAsync(p => p.Id == pmId && p.Regulated, ct);
    }

    private async Task EnsureRun3ScheduleAllowedAsync(WorkOrder w, CancellationToken ct)
    {
        var pmOrder = w.PmCycleId is not null;
        var freezeSite = !pmOrder && await db.Set<SiteFreezeRule>().AsNoTracking().AnyAsync(r => r.SiteId == w.SiteId && r.Enabled, ct);
        if (!pmOrder && !freezeSite) return;
        throw new CodedException(409, WorkOrderCodes.ScheduleUsePlanning,
            (pmOrder ? "This work order comes from a PM schedule" : "This site has a frozen week")
            + $": schedule it through planning (POST /scheduling/work-orders/{w.Id}/schedule).",
            new Dictionary<string, object?> { ["route"] = $"/scheduling/work-orders/{w.Id}/schedule", ["reason"] = pmOrder ? "pm_order" : "freeze_rule" });
    }

    private static CodedException UseCloseout() =>
        new(409, CloseoutCodes.UseCloseout, "Complete the work through the closeout (POST /work-orders/{id}/closeout).");

    /// <summary>
    /// R6a F103 (endpoint filter of POST /transitions, ahead of the permission filter): "complete" on an In progress order answers 409
    /// use_closeout before any permission check. Reads only the status inside the tenant scope (another organization's id is never
    /// found); every other pair goes on to the ordinary checks.
    /// </summary>
    public async Task RefuseCompleteOutsideCloseoutAsync(Guid id, string? transition, CancellationToken ct = default)
    {
        if (transition?.Trim() != T.Complete) return;
        var status = await db.Set<WorkOrder>().AsNoTracking().Where(x => x.Id == id).Select(x => x.Status).SingleOrDefaultAsync(ct);
        if (status == S.InProgress) throw UseCloseout();
    }

    private static string? ReasonListOf(string transition) => transition switch
    {
        T.Hold => WorkOrderLists.HoldReason,
        T.Cancel => WorkOrderLists.CancelReason,
        T.Decline => WorkOrderLists.DeclineReason,
        _ => null,
    };

    /// <summary>
    /// Whether the caller may take a legal transition now (spec 6.1 "Who may do it", spec 8): submit by the creator or
    /// work_orders.edit; approve from Draft by edit, from Pending approval by approve; decline by approve; plan, schedule
    /// and unschedule by edit; start and complete by execute; hold and release by execute or edit; cancel by edit, or the
    /// creator while Draft. Every grant is checked at the order's site.
    /// </summary>
    private async Task<bool> MayAsync(WorkOrder w, string transition, CancellationToken ct)
    {
        Task<bool> Has(string action) => access.HasForSiteAsync(Areas.WorkOrders, action, w.SiteId, ct);
        var creator = !access.IsSystem && w.CreatedBy == access.ActorId;
        return transition switch
        {
            T.Submit => creator || await Has(Actions.Edit),
            T.Approve => w.Status == S.Draft ? await Has(Actions.Edit) : await Has(Actions.Approve),
            T.Decline => await Has(Actions.Approve),
            T.Plan or T.Schedule or T.Unschedule => await Has(Actions.Edit),
            T.Start or T.Complete => await Has(Actions.Execute),
            T.Hold or T.Release => await Has(Actions.Execute) || await Has(Actions.Edit),
            T.Cancel => await Has(Actions.Edit) || (creator && w.Status == S.Draft),
            _ => false,
        };
    }

    private sealed record OrderRules(bool ApprovalApplies, IReadOnlySet<string> Hidden, bool TypeRequired = false, decimal? ThresholdUsd = null);

    /// <summary>
    /// The configuration a transition depends on: whether approval applies (spec 6.3: the type's approval_required, or the
    /// estimated cost at or above the threshold of rule set workorders.approval, none until an organization sets one) and the
    /// hidden statuses.
    /// </summary>
    private async Task<OrderRules> RulesOfAsync(WorkOrder w, CancellationToken ct)
    {
        var typeRequired = await db.Set<WorkOrderTypeSetting>().AsNoTracking().Where(s => s.TypeValueId == w.TypeId).Select(s => s.ApprovalRequired).SingleOrDefaultAsync(ct);
        var threshold = await ThresholdAsync(ct);
        var hidden = await db.Set<WorkOrderStatusSetting>().AsNoTracking().Where(s => s.Hidden).Select(s => s.Status).ToListAsync(ct);
        return new OrderRules(WorkOrderApprovalRules.Applies(typeRequired, w.EstimatedCost, threshold), hidden.ToHashSet(StringComparer.Ordinal), typeRequired, threshold);
    }

    /// <summary>The transition codes the caller may take now (contract: allowedTransitions are the caller's own).</summary>
    private async Task<IReadOnlyList<string>> AllowedAsync(WorkOrder w, OrderRules r, CancellationToken ct)
    {
        var result = new List<string>();
        foreach (var t in WorkOrderStateTable.AllowedFrom(w.Status))
        {
            if (!T.ExecutedInR1a.Contains(t)) continue;
            if (t == T.Submit && !r.ApprovalApplies) continue;
            if (t == T.Approve && w.Status == S.Draft && r.ApprovalApplies) continue;
            if (t != T.Release && WorkOrderStateTable.TryGet(w.Status, t, out var to) && to is not null && r.Hidden.Contains(to)) continue;
            if (!await MayAsync(w, t, ct)) continue;
            // R3b: the creator does not see approve on their own order (F49); start only for those who may start it now (WO9, AP7)
            if (t == T.Approve && w.Status == S.PendingApproval && SeparationRefused(w)) continue;
            if (t == T.Start && (await StartBlockedAsync(w.Id, ct) || !(await StartAssigneeAsync(w, ct)).Allowed)) continue;
            result.Add(t);
        }

        return result;
    }

    // ------------------------------------------------------------------------------------------------ safety flag override (WOM-08)

    /// <summary>
    /// Sets or clears the safety flag by override (spec 7.2): work_orders.override at the site, a reason, never by the
    /// order's requester (the subject of the report: 403 safety_override_self); audited with who, why and the old value.
    /// </summary>
    public async Task<WorkOrderView> OverrideSafetyFlagAsync(Guid id, SafetyFlagRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Override, w.SiteId, "You cannot override the safety flag at this site.", ct);
        if (!access.IsSystem && w.RequesterUserId == access.ActorId)
        {
            throw new CodedException(403, WorkOrderCodes.SafetyOverrideSelf, "You requested this work order, so someone else must change its safety flag.");
        }

        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != w.RowVersion) throw new ConcurrencyException(await ViewAsync(w, ct));
        if (S.IsSealed(w.Status)) throw SealedRefusal(w, "This work order is closed, cancelled or declined and cannot be changed.");
        var reason = Clean(req.Reason) ?? throw new CodedException(422, WorkOrderCodes.ReasonRequired, "Give the reason for the override.");
        if (reason.Length > LongTextMax) throw new ValidationException("reason", $"Keep the reason to {LongTextMax} characters.");
        if (req.Flag is not { } flag) throw new ValidationException("flag", "Say whether the order is safety-flagged.");
        if (!flag && w.SafetyFlag && ModeSetAtStart(w.Status))
        {
            // Run 4 R1b CO-2 AC4 (I-6): the lower mode is refused once work started; the refusal is audited in its own unit of work
            var me = access.ActorId;
            await side.RunAsync(sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(WorkOrderEvents.ModeChangeRefused, WorkEntityTypes.WorkOrder, w.Id, null,
                new { number = w.Number, code = WorkOrderCodes.ModeSetAtStart, safety_flag = w.SafetyFlag, requested = flag, actor_id = me }, reason, SiteId: w.SiteId), ct), ct);
            throw new CodedException(409, WorkOrderCodes.ModeSetAtStart, "The verification mode was set when work started and cannot be lowered now.");
        }

        var old = w.SafetyFlag;
        w.SafetyFlag = flag;
        w.SafetyFlagOverriddenBy = actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;
        w.SafetyFlagOverrideReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.SafetyOverride, WorkEntityTypes.WorkOrder, w.Id, new { safety_flag = old },
            new { number = w.Number, safety_flag = flag, overridden_by = w.SafetyFlagOverriddenBy, reason }, reason, SiteId: w.SiteId), ct);
        log.LogInformation("Work order {WorkOrderId} safety flag overridden ({Old} -> {New})", w.Id, old, flag);
        return await ViewAsync(w, ct);
    }

    // ------------------------------------------------------------------------------------------------ timestamps (WOM-42)

    private sealed record Timing(DateTimeOffset Occurred, bool Late, string? LateReason);

    /// <summary>
    /// Occurred-at against the server clock (spec 2.4): a time in the future beyond the clock-skew tolerance is refused; a
    /// time earlier than now by more than the margin (rule data: set workorders.timestamps, key
    /// workorders.late_margin_minutes, read through <see cref="RuleSets.WorkOrderLateMarginMinutes"/>) is a late entry and
    /// needs a reason. No time given means now.
    /// </summary>
    [RuleGoverned]
    private async Task<Timing> TimingAsync(DateTimeOffset? occurredAt, string? lateReason, DateTimeOffset now, CancellationToken ct)
    {
        if (occurredAt is not { } at) return new Timing(now, false, null);
        if (at > now + FutureTolerance) throw Unprocessable(WorkOrderCodes.OccurredInFuture, "The time cannot be in the future.");
        var margin = await rules.IntAsync(RuleSets.WorkOrderTimestamps, RuleSets.WorkOrderLateMarginMinutes, ct);
        var late = at < now.AddMinutes(-margin);
        if (late && lateReason is null)
        {
            throw Unprocessable(WorkOrderCodes.LateReasonRequired, $"This time is more than {margin} minutes ago. Say why it is entered late.");
        }

        return new Timing(at, late, late ? lateReason : null);
    }

    private static CodedException Unprocessable(string code, string message) => new(422, code, message);

    private WorkOrderStatusEvent StatusEvent(Guid workOrderId, string? from, string to, string transition, Timing timing, DateTimeOffset now, Guid? reasonId, string? reasonText)
    {
        var human = actor.ActorKind == ActorKind.User;
        return new WorkOrderStatusEvent
        {
            Id = Ids.New(), WorkOrderId = workOrderId, FromStatus = from, ToStatus = to, Transition = transition, OccurredAt = timing.Occurred, RecordedAt = now,
            LateEntry = timing.Late, LateReason = timing.LateReason, ReasonId = reasonId, ReasonText = reasonText,
            ActorUserId = human ? actor.ActorId : null, ActorKind = human ? "human" : "system", Source = actor.Source,
        };
    }

    // ------------------------------------------------------------------------------------------------ view

    private async Task<WorkOrder> VisibleAsync(Guid id, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<WorkOrder>() : db.Set<WorkOrder>().AsNoTracking();
        var w = await q.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        await access.EnsureVisibleAsync(Areas.WorkOrders, w.SiteId, Entity, ct);
        return w;
    }

    private async Task<WorkOrderView> ViewAsync(WorkOrder w, CancellationToken ct)
    {
        var lines = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                           join a in db.Set<Asset>() on l.AssetId equals a.Id
                           where l.WorkOrderId == w.Id && l.RemovedAt == null // R5a F72: a removed line leaves the view
                           orderby l.Sequence
                           select new WorkOrderAssetLine(l.Id, a.Id, a.Name, a.Tag, a.ShortCode, l.AssetSafetySnapshot, l.Outcome, l.FailureOccurredAt,
                               l.FailureTimeUnknown, l.Notes, l.RowVersion, l.SkipReason)).ToListAsync(ct);
        // Run 15 R5 (FDA-05, spec 4.2): each line shows its asset's live pack flags in words (read-only)
        var packFlags = await Wrenchwell.Data.PackFlagReads.LiveAsync(db, [.. lines.Select(l => l.AssetId).Distinct()], ct);
        lines = [.. lines.Select(l => l with { PackFlags = [.. (packFlags.GetValueOrDefault(l.AssetId) ?? []).Select(f => new WorkOrderAssetPackFlag(f.Code, f.Label))] })];
        var labels = await LabelsAsync([w.TypeId, w.PriorityId], ct);
        var location = await LocationAsync(w.LocationId, ct);
        var siteName = await db.Set<LocationNode>().Where(n => n.Id == w.SiteId).Select(n => n.Name).SingleOrDefaultAsync(ct) ?? string.Empty;
        var zone = await db.Set<Site>().Where(s => s.Id == w.SiteId).Select(s => s.TimeZone).SingleOrDefaultAsync(ct) ?? "UTC";
        var userIds = new[] { w.CreatedBy, w.ContactUserId ?? Guid.Empty, w.BrokeInOverriddenBy ?? Guid.Empty };
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var statusLabels = await StatusLabelsAsync(ct);
        var costs = await access.HasForSiteAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, ct);
        var allowed = await AllowedAsync(w, await RulesOfAsync(w, ct), ct);
        var responseClock = await clocks.ViewAsync(w, ct);
        var pm = w.PmScheduleId is { } pmId ? await db.Set<PmSchedule>().AsNoTracking().Where(p => p.Id == pmId).Select(p => new { p.Number, p.Name, p.Kind }).SingleOrDefaultAsync(ct) : null;
        var cycleDue = w.PmCycleId is { } cyc ? await db.Set<PmCycle>().AsNoTracking().Where(c => c.Id == cyc).Select(c => (DateOnly?)c.DueLocalDate).SingleOrDefaultAsync(ct) : null;
        var custom = await customFields.ValuesAsync(w.Id, ct);
        var assignees = await AssigneesAsync(w.Id, ct);
        var approval = await ApprovalViewAsync(w.Id, costs, ct);
        var safety = await SafetyViewAsync(w, ct); // R4b F65 (D6)
        // Run 4 R7 (PLT-60 AC3, spec 6.6): a rule-made order resolves to its rule by code ("Created by rule R-0007 <name>"; the current name after a rename)
        var byRule = w.CreatedByRuleRunId is { } runId
            ? await (from r in db.Set<AutomationRun>().AsNoTracking()
                     join rule in db.Set<AutomationRule>().AsNoTracking() on r.RuleId equals rule.Id
                     where r.Id == runId
                     select new { rule.Id, rule.Code, rule.Name }).SingleOrDefaultAsync(ct)
            : null;
        var createdByName = byRule is not null ? $"Rule {byRule.Code} {byRule.Name}" : names.GetValueOrDefault(w.CreatedBy, string.Empty);
        // Run 4 R8 (spec 7.1, R-J5): the project of the order (code and name; the screen links it only with projects.view)
        var project = w.ProjectId is { } projectId
            ? await db.Set<Project>().AsNoTracking().Where(p => p.Id == projectId).Select(p => new { p.Code, p.Name }).SingleOrDefaultAsync(ct)
            : null;
        return new WorkOrderView(w.Id, w.Number, w.Title, w.Description, w.Status, statusLabels.GetValueOrDefault(w.Status, w.Status), w.PriorStatus,
            w.TypeId, labels.GetValueOrDefault(w.TypeId, string.Empty), w.CloseoutLevel, w.PriorityId, labels.GetValueOrDefault(w.PriorityId, string.Empty),
            w.SiteId, siteName, zone, w.LocationId, location?.Name ?? string.Empty, location?.Path ?? string.Empty, lines,
            w.SafetyFlag, w.SafetyFlagOverriddenBy is not null, w.SafetyFlagOverrideReason, w.PlannedWork, w.Source, w.RequestId, w.PmScheduleId, w.Generated,
            w.Imported, w.KpiExcluded, w.DueDate, w.ScheduledStart, w.ScheduledEnd, w.EstimatedHours, costs ? w.EstimatedCost : null, w.ContactUserId,
            w.ContactUserId is { } cu ? names.GetValueOrDefault(cu) : null, w.RequesterUserId, w.QrCode, w.CreatedAt, w.CreatedBy,
            createdByName, w.RowVersion, allowed, responseClock, custom,
            w.RequestId is { } rid ? await db.Set<WorkRequest>().AsNoTracking().Where(r => r.Id == rid).Select(r => r.ReferenceCode).SingleOrDefaultAsync(ct) is { } rc
                ? RequestReferenceCodes.Display(rc) : null : null, // R3a (F41): the originating request reference
            assignees, approval, safety, // R3b F51 / F49; R4b F65
            w.ParentWorkOrderId, w.ReopenCount, w.FirstClosedAt, w.LastClosedAt, w.SealedRegulated, await ReopenStateAsync(w, ct), // R6b F108, F109
            w.BrokeIntoSchedule, w.ProvisionalAlias, w.BrokeInOverrideReason, w.BrokeInOverriddenBy, // R7a F128, WOM-02 AC4
            w.BrokeInOverriddenBy is { } bo ? names.GetValueOrDefault(bo) : null, w.BrokeInOverriddenAt, w.LegacyNumber, // R7a F130
            pm?.Number, pm?.Name, cycleDue, // Run 4 R2: PM origin chip (PmScheduleId is already in the view)
            pm?.Kind, lines.Count(l => l.SkipReason is not null), // Run 4 R5 (K88): PM kind and "n stops skipped"
            w.CreatedByRuleRunId, byRule?.Id, byRule?.Code, byRule?.Name, // Run 4 R7 (PLT-60 AC3)
            w.ProjectId, project?.Code, project?.Name, // Run 4 R8 (WOM-61-AC1): the project chip
            w.PmCycleId) // G4 self-review (CR-6)
        {
            CalibrationJob = await CalibrationJobAsync(w, lines, ct), // Run 16 R5 (FX16-45)
        };
    }

    /// <summary>
    /// Run 16 R5 (FX16-45, spec R5 4.14): the order's calibration job from its PM schedule (completes_calibration_kind, procedure_revision) and its
    /// measuring-instrument lines; null without a PM kind, without an instrument, or without inventory.view at the order's site.
    /// </summary>
    private async Task<WorkOrderCalibrationJob?> CalibrationJobAsync(WorkOrder w, IReadOnlyList<WorkOrderAssetLine> lines, CancellationToken ct)
    {
        if (w.PmScheduleId is not { } pmId || lines.Count == 0) return null;
        var pm = await db.Set<PmSchedule>().AsNoTracking().Where(p => p.Id == pmId).Select(p => new { p.CompletesCalibrationKind, p.ProcedureRevision }).SingleOrDefaultAsync(ct);
        if (pm?.CompletesCalibrationKind is not { Length: > 0 } kind) return null;
        var assetIds = lines.Select(l => l.AssetId).Distinct().ToList();
        var instruments = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id) && a.MeasuringInstrument).Select(a => a.Id).ToListAsync(ct);
        if (instruments.Count == 0) return null;
        if (!await access.HasForSiteAsync(Areas.Inventory, Actions.View, w.SiteId, ct)) return null;
        var list = lines.Where(l => instruments.Contains(l.AssetId)).DistinctBy(l => l.AssetId).Select(l => new WorkOrderCalibrationInstrument(l.AssetId, l.Tag)).ToList();
        return new WorkOrderCalibrationJob(kind, pm.ProcedureRevision, list);
    }

    // ------------------------------------------------------------------------------------------------ lookups

    private sealed record LocationInfo(Guid Id, string Name, Guid SiteId, string Path, bool Open);

    /// <summary>The location's site (the root of its tree, fork F15: site derived from the location), path and whether it is open.</summary>
    private async Task<LocationInfo?> LocationAsync(Guid locationId, CancellationToken ct)
    {
        var chain = await (from c in db.Set<LocationClosure>()
                           join n in db.Set<LocationNode>() on c.AncestorId equals n.Id
                           where c.DescendantId == locationId
                           orderby c.Depth descending
                           select new { n.Id, n.Name, n.Status }).ToListAsync(ct);
        if (chain.Count == 0) return null;
        return new LocationInfo(locationId, chain[^1].Name, chain[0].Id, string.Join(" / ", chain.Select(x => x.Name)), chain.All(x => x.Status == "active"));
    }

    /// <summary>Location id to site id (the root ancestor) for each location.</summary>
    private async Task<Dictionary<Guid, Guid>> SitesOfLocationsAsync(IEnumerable<Guid> locationIds, CancellationToken ct)
    {
        var ids = locationIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, Guid>();
        var rows = await (from c in db.Set<LocationClosure>()
                          join n in db.Set<LocationNode>() on c.AncestorId equals n.Id
                          where ids.Contains(c.DescendantId) && n.IsRoot
                          select new { c.DescendantId, n.Id }).ToListAsync(ct);
        return rows.GroupBy(r => r.DescendantId).ToDictionary(g => g.Key, g => g.First().Id);
    }

    /// <summary>A value of one of the work order lists (owning area work_orders), active or not; null when it is not in that list.</summary>
    internal async Task<ConfigListValue?> ListValueAsync(Guid valueId, string listName, CancellationToken ct)
    {
        var normalized = listName.Trim().ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>()
                      join l in db.Set<ConfigList>() on v.ListId equals l.Id
                      where v.Id == valueId && l.OwningArea == WorkOrderLists.Area && l.NameNormalized == normalized
                      select v).AsNoTracking().SingleOrDefaultAsync(ct);
    }

    private async Task<Dictionary<Guid, string>> LabelsAsync(IEnumerable<Guid> valueIds, CancellationToken ct)
    {
        var ids = valueIds.Distinct().ToList();
        return await db.Set<ConfigListValue>().AsNoTracking().Where(v => ids.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
    }

    private async Task<Dictionary<string, string>> StatusLabelsAsync(CancellationToken ct) =>
        await db.Set<WorkOrderStatusSetting>().AsNoTracking().ToDictionaryAsync(s => s.Status, s => s.Label, ct);

    private async Task<bool> ActiveUserAsync(Guid userId, CancellationToken ct) =>
        userId != SystemActor.Id && await db.Set<AppUser>().AnyAsync(u => u.Id == userId && u.Status == "active", ct);

    // ------------------------------------------------------------------------------------------------ helpers

    private static void CheckHours(decimal? hours, Dictionary<string, string[]> errors)
    {
        if (hours is < 0 or > HoursMax) errors["estimatedHours"] = ["Estimated hours cannot be negative or that large."];
    }

    private static void CheckCost(decimal? cost, Dictionary<string, string[]> errors)
    {
        if (cost is < 0 or > CostMax) errors["estimatedCost"] = ["Estimated cost cannot be negative or that large."];
    }

    /// <summary>An opaque, unguessable 12-character code for the QR deep link (never the number; R7a F127: <see cref="WorkOrderLinks"/>).</summary>
    internal static string NewQrCode() => WorkOrderLinks.NewQrCode();

    internal static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string EscapeLike(string s) => s.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);

    /// <summary>A typed value of a PATCH body member (null when absent or null); a value of the wrong type is a field error.</summary>
    private static TValue? Read<TValue>(JsonObject body, string field) where TValue : struct
    {
        try
        {
            var node = body[field];
            return node is null ? null : node.GetValue<TValue>();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException)
        {
            throw Unreadable(field);
        }
    }

    private static string? ReadText(JsonObject body, string field)
    {
        try
        {
            return body[field]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            throw Unreadable(field);
        }
    }

    private static DateOnly? ReadDate(JsonObject body, string field)
    {
        var text = ReadText(body, field);
        if (text is null) return null;
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : throw Unreadable(field);
    }

    private static ValidationException Unreadable(string field) =>
        new(field, string.Format(CultureInfo.InvariantCulture, "The value of {0} could not be read.", field));
}
