using System.Text;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The work order configuration surfaces of R1a (Functional Spec Work Orders v1 sections 5 and 9.4; WOM-03, WOM-04-AC4,
/// WOM-05): types with their closeout level and flags, the 11 statuses (label and visibility; hiding a status an enabled
/// feature needs is refused with the reason), and the hold, cancel and decline reason lists (add, retire; the system
/// "other" cannot be retired). Values are configuration list values of the owning area work_orders; nothing is deleted.
/// Reads need work_orders.view, changes work_orders.administer (endpoint markers). Every change writes one audit event in
/// the request's transaction.
/// </summary>
public sealed class WorkOrderSettingsService(AppDbContext db, IAuditWriter audit, RuleLookup rules)
{
    private const int LabelMax = 200;
    private const int StatusLabelMax = 60;
    private const int CodeMax = 60;
    private const int QualificationsMax = 50; // ck_work_order_type_setting_qualifications (M036)

    // ------------------------------------------------------------------------------------------------ types (WOM-03)

    public async Task<IReadOnlyList<WorkOrderTypeView>> TypesAsync(CancellationToken ct = default)
    {
        var list = await ListAsync(WorkOrderLists.Type, ct);
        if (list is null) return [];
        var values = await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.ListId == list.Id).OrderBy(v => v.SortOrder).ThenBy(v => v.Label).ToListAsync(ct);
        var ids = values.Select(v => v.Id).ToList();
        var settings = await db.Set<WorkOrderTypeSetting>().AsNoTracking().Where(s => ids.Contains(s.TypeValueId)).ToDictionaryAsync(s => s.TypeValueId, ct);
        var used = await db.Set<WorkOrder>().Where(w => ids.Contains(w.TypeId)).Select(w => w.TypeId).Distinct().ToListAsync(ct);
        return values.Select(v => TypeView(v, settings.GetValueOrDefault(v.Id), used.Contains(v.Id))).ToList();
    }

    public async Task<WorkOrderTypeView> AddTypeAsync(SaveWorkOrderType req, CancellationToken ct = default)
    {
        var (label, level) = ValidateType(req);
        var qualifications = await QualificationsAsync(req.RequiredQualificationTypeIds, ct) ?? [];
        var list = await ListAsync(WorkOrderLists.Type, ct) ?? throw new NotFoundException("Work order type list");
        var value = await AddValueAsync(list, label, ct);
        var s = new WorkOrderTypeSetting
        {
            Id = Ids.New(), TypeValueId = value.Id, CloseoutLevel = level, VerificationRequired = req.VerificationRequired ?? false,
            ApprovalRequired = req.ApprovalRequired ?? false, PlannedDefault = req.PlannedDefault ?? false, Regulated = req.Regulated ?? false,
            RequiredQualificationTypeIds = qualifications,
        };
        db.Add(s);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.TypeCreated, WorkEntityTypes.Type, value.Id, null, TypeAudit(value, s)), ct);
        return TypeView(value, s, false);
    }

    /// <summary>Changes a type's label, activity and settings. Existing orders keep their closeout level snapshot.</summary>
    public async Task<WorkOrderTypeView> UpdateTypeAsync(Guid valueId, SaveWorkOrderType req, CancellationToken ct = default)
    {
        var list = await ListAsync(WorkOrderLists.Type, ct) ?? throw new NotFoundException("Work order type");
        var value = await db.Set<ConfigListValue>().SingleOrDefaultAsync(v => v.Id == valueId && v.ListId == list.Id, ct) ?? throw new NotFoundException("Work order type");
        var s = await db.Set<WorkOrderTypeSetting>().SingleOrDefaultAsync(x => x.TypeValueId == valueId, ct);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != (s?.RowVersion ?? 0)) throw new ConcurrencyException(TypeView(value, s, await InUseAsync(valueId, ct)));
        var (label, level) = ValidateType(req);
        var qualifications = await QualificationsAsync(req.RequiredQualificationTypeIds, ct);

        var old = s is null ? (object)new { label = value.Label, active = value.Active } : TypeAudit(value, s);
        var valueChanged = value.Label != label || (req.Active is { } a1 && a1 != value.Active);
        value.Label = label;
        if (req.Active is { } active) value.Active = active;
        if (s is null)
        {
            s = new WorkOrderTypeSetting { Id = Ids.New(), TypeValueId = value.Id, CloseoutLevel = level };
            db.Add(s);
        }

        var settingChanged = s.CloseoutLevel != level || s.VerificationRequired != (req.VerificationRequired ?? s.VerificationRequired)
                             || s.ApprovalRequired != (req.ApprovalRequired ?? s.ApprovalRequired) || s.PlannedDefault != (req.PlannedDefault ?? s.PlannedDefault)
                             || s.Regulated != (req.Regulated ?? s.Regulated) || db.Entry(s).State == EntityState.Added
                             || (qualifications is not null && !qualifications.Order().SequenceEqual(s.RequiredQualificationTypeIds.Order()));
        if (!valueChanged && !settingChanged) return TypeView(value, s, await InUseAsync(valueId, ct));
        s.CloseoutLevel = level;
        s.VerificationRequired = req.VerificationRequired ?? s.VerificationRequired;
        s.ApprovalRequired = req.ApprovalRequired ?? s.ApprovalRequired;
        s.PlannedDefault = req.PlannedDefault ?? s.PlannedDefault;
        s.Regulated = req.Regulated ?? s.Regulated;
        if (qualifications is not null) s.RequiredQualificationTypeIds = qualifications;
        if (db.Entry(s).State == EntityState.Unchanged) db.Entry(s).State = EntityState.Modified; // one row version covers label and settings
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.TypeUpdated, WorkEntityTypes.Type, value.Id, old, TypeAudit(value, s)), ct);
        return TypeView(value, s, await InUseAsync(valueId, ct));
    }

    private static (string Label, string Level) ValidateType(SaveWorkOrderType req)
    {
        var errors = new Dictionary<string, string[]>();
        var label = WorkOrderService.Clean(req.Label);
        if (label is null) errors["label"] = ["Enter a label."];
        else if (label.Length > LabelMax) errors["label"] = [$"Keep the label to {LabelMax} characters."];
        var level = req.CloseoutLevel?.Trim();
        if (level is null || !CloseoutLevels.All.Contains(level)) errors["closeoutLevel"] = ["Choose one of the four closeout levels."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return (label!, level!);
    }

    /// <summary>
    /// R3b F48: the qualification types a type requires (null = not given, keep the stored list). Each id must be a
    /// qualification type of the organization (no foreign key on array elements, so the service checks); at most 50.
    /// </summary>
    private async Task<Guid[]?> QualificationsAsync(IReadOnlyList<Guid>? ids, CancellationToken ct)
    {
        if (ids is null) return null;
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length > QualificationsMax) throw new ValidationException("requiredQualificationTypeIds", $"Choose at most {QualificationsMax} qualifications.");
        var known = await db.Set<QualificationType>().AsNoTracking().Where(t => distinct.Contains(t.Id)).CountAsync(ct);
        if (known != distinct.Length) throw new ValidationException("requiredQualificationTypeIds", "Choose qualification types from the list.");
        return distinct;
    }

    private Task<bool> InUseAsync(Guid valueId, CancellationToken ct) => db.Set<WorkOrder>().AnyAsync(w => w.TypeId == valueId, ct);

    private static object TypeAudit(ConfigListValue v, WorkOrderTypeSetting s) => new
    {
        code = v.Code, label = v.Label, active = v.Active, closeout_level = s.CloseoutLevel, verification_required = s.VerificationRequired,
        approval_required = s.ApprovalRequired, planned_default = s.PlannedDefault, regulated = s.Regulated,
        required_qualification_type_ids = s.RequiredQualificationTypeIds,
    };

    private static WorkOrderTypeView TypeView(ConfigListValue v, WorkOrderTypeSetting? s, bool inUse) =>
        new(v.Id, v.Code, v.Label, v.Active, s?.CloseoutLevel, s?.VerificationRequired ?? false, s?.ApprovalRequired ?? false, s?.PlannedDefault ?? false,
            s?.Regulated ?? false, inUse, s?.RowVersion ?? 0, s?.RequiredQualificationTypeIds ?? []);

    // ------------------------------------------------------------------------------------------------ priorities (WOM-06, R1b)

    /// <summary>The priority levels with their response-clock settings, most urgent first (scr-wom-priority-list).</summary>
    public async Task<IReadOnlyList<WorkOrderPriorityView>> PrioritiesAsync(CancellationToken ct = default)
    {
        var list = await ListAsync(WorkOrderLists.Priority, ct);
        if (list is null) return [];
        var values = await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.ListId == list.Id).ToListAsync(ct);
        var ids = values.Select(v => v.Id).ToList();
        var settings = await db.Set<WorkOrderPrioritySetting>().AsNoTracking().Where(s => ids.Contains(s.PriorityValueId)).ToDictionaryAsync(s => s.PriorityValueId, ct);
        var used = await db.Set<WorkOrder>().Where(w => ids.Contains(w.PriorityId)).Select(w => w.PriorityId).Distinct().ToListAsync(ct);
        return values.Select(v => PriorityView(v, settings.GetValueOrDefault(v.Id), used.Contains(v.Id)))
            .OrderBy(p => p.Rank == 0 ? int.MaxValue : p.Rank).ThenBy(p => values.Single(v => v.Id == p.ValueId).SortOrder).ThenBy(p => p.Label).ToList();
    }

    /// <summary>
    /// Changes a priority's label, activity, rank, emergency flag, response target (null = no target), clock basis and breach
    /// action; one row version covers the value and its setting; workorders.priority.updated with old and new. A started
    /// clock keeps the target it captured at start (parameters.target_minutes), so a change here affects new clocks only.
    /// </summary>
    public async Task<WorkOrderPriorityView> UpdatePriorityAsync(Guid valueId, SaveWorkOrderPriority req, CancellationToken ct = default)
    {
        var list = await ListAsync(WorkOrderLists.Priority, ct) ?? throw new NotFoundException("Work order priority");
        var value = await db.Set<ConfigListValue>().SingleOrDefaultAsync(v => v.Id == valueId && v.ListId == list.Id, ct) ?? throw new NotFoundException("Work order priority");
        var s = await db.Set<WorkOrderPrioritySetting>().SingleOrDefaultAsync(x => x.PriorityValueId == valueId, ct);
        var errors = new Dictionary<string, string[]>();
        var label = WorkOrderService.Clean(req.Label);
        if (label is null) errors["label"] = ["Enter a label."];
        else if (label.Length > LabelMax) errors["label"] = [$"Keep the label to {LabelMax} characters."];
        if (req.ResponseTargetMinutes is < 1) errors["responseTargetMinutes"] = ["Enter a whole number of minutes of at least 1, or leave it empty for no target."];
        var basis = req.ClockBasis?.Trim();
        if (basis is null || !ClockBases.All.Contains(basis, StringComparer.Ordinal)) errors["clockBasis"] = ["Choose wall clock or business hours."];
        var action = req.BreachAction?.Trim();
        if (action is null || !BreachActions.All.Contains(action, StringComparer.Ordinal)) errors["breachAction"] = ["Choose notify supervisor or escalate."];
        if (req.Rank is { } r && (r < 1 || r > short.MaxValue)) errors["rank"] = ["Enter a rank of 1 or more."];
        if (req.RowVersion is null) errors["rowVersion"] = ["The row version is required."];
        if (errors.ContainsKey("rowVersion")) throw new ValidationException(errors);
        if (req.RowVersion != (s?.RowVersion ?? 0)) throw new ConcurrencyException(PriorityView(value, s, await PriorityInUseAsync(valueId, ct)));
        if (errors.Count > 0) throw new ValidationException(errors);

        var old = PriorityAudit(value, s);
        var valueChanged = value.Label != label || (req.Active is { } a1 && a1 != value.Active);
        value.Label = label!;
        if (req.Active is { } active) value.Active = active;
        if (s is null)
        {
            s = new WorkOrderPrioritySetting { Id = Ids.New(), PriorityValueId = value.Id, Rank = (short)(req.Rank ?? 1) };
            db.Add(s);
        }

        var rank = (short)(req.Rank ?? s.Rank);
        var emergency = req.Emergency ?? s.Emergency;
        var settingChanged = s.ResponseTargetMinutes != req.ResponseTargetMinutes || s.ClockBasis != basis || s.BreachAction != action || s.Rank != rank
                             || s.Emergency != emergency || db.Entry(s).State == EntityState.Added;
        if (!valueChanged && !settingChanged) return PriorityView(value, s, await PriorityInUseAsync(valueId, ct));
        s.ResponseTargetMinutes = req.ResponseTargetMinutes;
        s.ClockBasis = basis!;
        s.BreachAction = action!;
        s.Rank = rank;
        s.Emergency = emergency;
        if (db.Entry(s).State == EntityState.Unchanged) db.Entry(s).State = EntityState.Modified; // one row version covers label and settings
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.PriorityUpdated, WorkEntityTypes.Priority, value.Id, old, PriorityAudit(value, s)), ct);
        return PriorityView(value, s, await PriorityInUseAsync(valueId, ct));
    }

    private Task<bool> PriorityInUseAsync(Guid valueId, CancellationToken ct) => db.Set<WorkOrder>().AnyAsync(w => w.PriorityId == valueId, ct);

    private static object PriorityAudit(ConfigListValue v, WorkOrderPrioritySetting? s) => new
    {
        code = v.Code, label = v.Label, active = v.Active, rank = s?.Rank, emergency = s?.Emergency, response_target_minutes = s?.ResponseTargetMinutes,
        clock_basis = s?.ClockBasis, breach_action = s?.BreachAction,
    };

    private static WorkOrderPriorityView PriorityView(ConfigListValue v, WorkOrderPrioritySetting? s, bool inUse) =>
        new(v.Id, v.Code, v.Label, v.Active, s?.Rank ?? 0, s?.Emergency ?? false, s?.ResponseTargetMinutes, s?.ClockBasis ?? ClockBases.Wall,
            s?.BreachAction ?? BreachActions.NotifySupervisor, inUse, s?.RowVersion ?? 0);

    // ------------------------------------------------------------------------------------------------ statuses (WOM-04-AC4)

    public async Task<IReadOnlyList<WorkOrderStatusView>> StatusesAsync(CancellationToken ct = default)
    {
        var rows = await db.Set<WorkOrderStatusSetting>().AsNoTracking().ToListAsync(ct);
        var needed = await NeededAsync(rows, ct);
        return rows.OrderBy(r => Array.IndexOf(S.All, r.Status)).Select(r => new WorkOrderStatusView(r.Status, r.Label, r.Hidden, needed.GetValueOrDefault(r.Status), r.RowVersion)).ToList();
    }

    /// <summary>Relabels, hides or shows a status. Hiding a status an enabled feature needs answers 409 status_needed with the reason.</summary>
    public async Task<WorkOrderStatusView> UpdateStatusAsync(string status, SaveWorkOrderStatus req, CancellationToken ct = default)
    {
        var rows = await db.Set<WorkOrderStatusSetting>().ToListAsync(ct);
        var row = rows.SingleOrDefault(r => r.Status == status) ?? throw new NotFoundException("Status");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        var needed = await NeededAsync(rows, ct);
        if (rv != row.RowVersion) throw new ConcurrencyException(new WorkOrderStatusView(row.Status, row.Label, row.Hidden, needed.GetValueOrDefault(row.Status), row.RowVersion));
        string? label = null;
        if (req.Label is not null)
        {
            label = WorkOrderService.Clean(req.Label);
            if (label is null) throw new ValidationException("label", "Enter a label.");
            if (label.Length > StatusLabelMax) throw new ValidationException("label", $"Keep the label to {StatusLabelMax} characters.");
        }

        if (req.Hidden == true && !row.Hidden && needed.GetValueOrDefault(row.Status) is { } reason)
        {
            throw new CodedException(409, WorkOrderCodes.StatusNeeded, $"This status cannot be hidden: {reason}", new Dictionary<string, object?> { ["reason"] = reason });
        }

        var oldLabel = row.Label;
        var oldHidden = row.Hidden;
        if (label is not null) row.Label = label;
        if (req.Hidden is { } hidden) row.Hidden = hidden;
        if (row.Label == oldLabel && row.Hidden == oldHidden) return new WorkOrderStatusView(row.Status, row.Label, row.Hidden, needed.GetValueOrDefault(row.Status), row.RowVersion);
        await db.SaveChangesAsync(ct);
        if (row.Label != oldLabel)
        {
            await audit.WriteAsync(new AuditEntry(WorkOrderEvents.StatusRelabelled, WorkEntityTypes.StatusSetting, row.Id,
                new { status = row.Status, label = oldLabel }, new { status = row.Status, label = row.Label }), ct);
        }

        if (row.Hidden != oldHidden)
        {
            await audit.WriteAsync(new AuditEntry(row.Hidden ? WorkOrderEvents.StatusHidden : WorkOrderEvents.StatusShown, WorkEntityTypes.StatusSetting, row.Id,
                new { status = row.Status, hidden = oldHidden }, new { status = row.Status, hidden = row.Hidden }), ct);
        }

        var after = await NeededAsync(rows, ct);
        return new WorkOrderStatusView(row.Status, row.Label, row.Hidden, after.GetValueOrDefault(row.Status), row.RowVersion);
    }

    /// <summary>
    /// Why each status is needed now (spec 5): draft, in progress, closed and cancelled always; pending approval while any
    /// type requires approval; on hold while any hold reason is active; completed while any type requires verification;
    /// declined while pending approval is visible. A status missing here may be hidden.
    /// </summary>
    private async Task<Dictionary<string, string>> NeededAsync(IReadOnlyList<WorkOrderStatusSetting> rows, CancellationToken ct)
    {
        var needed = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [S.Draft] = "Every work order starts as a draft.",
            [S.InProgress] = "Work is recorded while a work order is in progress.",
            [S.Closed] = "Finished work orders are closed and locked.",
            [S.Cancelled] = "Work orders that are not done are cancelled, never deleted.",
        };
        var typeList = await ListAsync(WorkOrderLists.Type, ct);
        var activeTypes = typeList is null ? [] : await db.Set<ConfigListValue>().Where(v => v.ListId == typeList.Id && v.Active).Select(v => v.Id).ToListAsync(ct);
        var settings = await db.Set<WorkOrderTypeSetting>().AsNoTracking().Where(s => activeTypes.Contains(s.TypeValueId)).ToListAsync(ct);
        if (settings.Any(s => s.ApprovalRequired)) needed[S.PendingApproval] = "A work order type requires approval.";
        else if (await rules.TryGetAsync(RuleSets.WorkOrderApproval, RuleSets.WorkOrderApprovalThresholdUsd, null, ct) is not null)
        {
            needed[S.PendingApproval] = "An approval threshold for estimated cost is set."; // R3b F49
        }
        var holdList = await ListAsync(WorkOrderLists.HoldReason, ct);
        if (holdList is not null && await db.Set<ConfigListValue>().AnyAsync(v => v.ListId == holdList.Id && v.Active, ct)) needed[S.OnHold] = "Hold reasons are in use.";
        if (settings.Any(s => s.VerificationRequired)) needed[S.Completed] = "A work order type requires verification before closing.";
        if (rows.SingleOrDefault(r => r.Status == S.PendingApproval) is { Hidden: false }) needed[S.Declined] = "Pending approval is in use, and declined orders land here.";
        return needed;
    }

    // ------------------------------------------------------------------------------------------------ reasons (WOM-05)

    public async Task<IReadOnlyList<WorkOrderReasonView>> ReasonsAsync(string? kind, CancellationToken ct = default)
    {
        var (k, name) = Kind(kind);
        var list = await ListAsync(name, ct);
        if (list is null) return [];
        return await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.ListId == list.Id).OrderBy(v => v.SortOrder).ThenBy(v => v.Label)
            .Select(v => new WorkOrderReasonView(v.Id, k, v.Code, v.Label, v.Active, v.SystemDefined)).ToListAsync(ct);
    }

    public async Task<WorkOrderReasonView> AddReasonAsync(AddWorkOrderReason req, CancellationToken ct = default)
    {
        var (k, name) = Kind(req.Kind);
        var label = WorkOrderService.Clean(req.Label) ?? throw new ValidationException("label", "Enter a label.");
        if (label.Length > LabelMax) throw new ValidationException("label", $"Keep the label to {LabelMax} characters.");
        var list = await ListAsync(name, ct) ?? throw new NotFoundException("Reason list");
        var value = await AddValueAsync(list, label, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ReasonCreated, WorkEntityTypes.Reason, value.Id, null, new { kind = k, code = value.Code, label = value.Label }), ct);
        return new WorkOrderReasonView(value.Id, k, value.Code, value.Label, value.Active, value.SystemDefined);
    }

    /// <summary>Retires a reason: not offered for new holds, cancels or declines; history keeps showing it. The system "other" stays.</summary>
    public async Task<WorkOrderReasonView> RetireReasonAsync(Guid valueId, CancellationToken ct = default)
    {
        foreach (var kind in WorkOrderReasonKinds.All)
        {
            var list = await ListAsync(Kind(kind).Name, ct);
            if (list is null) continue;
            var value = await db.Set<ConfigListValue>().SingleOrDefaultAsync(v => v.Id == valueId && v.ListId == list.Id, ct);
            if (value is null) continue;
            if (value.SystemDefined || value.Code == WorkOrderLists.OtherCode)
            {
                throw new CodedException(409, WorkOrderCodes.ReasonSystem, "This reason is defined by the system and cannot be retired.");
            }

            if (value.Active)
            {
                value.Active = false;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ReasonRetired, WorkEntityTypes.Reason, value.Id, new { kind, code = value.Code, active = true },
                    new { kind, code = value.Code, label = value.Label, active = false }), ct);
            }

            return new WorkOrderReasonView(value.Id, kind, value.Code, value.Label, value.Active, value.SystemDefined);
        }

        throw new NotFoundException("Reason");
    }

    private static (string Kind, string Name) Kind(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        WorkOrderReasonKinds.Hold => (WorkOrderReasonKinds.Hold, WorkOrderLists.HoldReason),
        WorkOrderReasonKinds.Cancel => (WorkOrderReasonKinds.Cancel, WorkOrderLists.CancelReason),
        WorkOrderReasonKinds.Decline => (WorkOrderReasonKinds.Decline, WorkOrderLists.DeclineReason),
        _ => throw new ValidationException("kind", "Choose hold, cancel or decline."),
    };

    // ------------------------------------------------------------------------------------------------ list values

    private async Task<ConfigList?> ListAsync(string name, CancellationToken ct)
    {
        var normalized = name.Trim().ToLowerInvariant();
        return await db.Set<ConfigList>().AsNoTracking().SingleOrDefaultAsync(l => l.OwningArea == WorkOrderLists.Area && l.NameNormalized == normalized, ct);
    }

    /// <summary>Adds a value to a list with a code made from the label (unique in the list); the caller saves.</summary>
    private async Task<ConfigListValue> AddValueAsync(ConfigList list, string label, CancellationToken ct)
    {
        var existing = await db.Set<ConfigListValue>().Where(v => v.ListId == list.Id).Select(v => new { v.Code, v.Label, v.SortOrder }).ToListAsync(ct);
        if (existing.Any(v => string.Equals(v.Label, label, StringComparison.OrdinalIgnoreCase))) throw new ValidationException("label", "A value with this label already exists.");
        var stem = CodeOf(label);
        var code = stem;
        for (var n = 2; existing.Any(v => v.Code == code); n++) code = $"{stem[..Math.Min(stem.Length, CodeMax - 4)]}_{n}";
        var value = new ConfigListValue { Id = Ids.New(), ListId = list.Id, Code = code, Label = label, SortOrder = (existing.Count == 0 ? 0 : existing.Max(v => v.SortOrder)) + 10 };
        db.Add(value);
        await db.SaveChangesAsync(ct);
        return value;
    }

    /// <summary>A lower-case code of letters, digits and underscores from a label ("Waiting for crane" -> waiting_for_crane).</summary>
    internal static string CodeOf(string label)
    {
        var sb = new StringBuilder();
        foreach (var ch in label.ToLowerInvariant())
        {
            if (char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch)) sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
        }

        var code = sb.ToString().Trim('_');
        if (code.Length == 0) code = "value";
        return code.Length > CodeMax ? code[..CodeMax].TrimEnd('_') : code;
    }
}
