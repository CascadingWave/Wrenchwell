using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using RV = Wrenchwell.Modules.Scheduling.Contracts.ReadinessValues;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R6b readiness (PLN-06; Functional Spec Planning v1 section 7.8, D17; forks K119, K121): the ONE evaluator used by the readiness route,
/// the backlog, the board cards, the schedule preview, the move audit payload and the planner digest. Components (rule data
/// scheduling.readiness components): asset available (no asset of the order retired, disposed or out of service), qualification (the order
/// type's required qualifications for the person assigned: a warning, never a block, WOM-11 through the Work port), permit (every required
/// permit item of the order's safety panel has a current permit valid at the scheduled start: "permit expires &lt;date&gt;" when it lapses
/// before), checklist attached (the order carries checklist steps), access (no closed site calendar exception on the scheduled local date)
/// and parts (Run 5 R2, PLN-06: from IPartsAvailability - ok when reserved or available, not_ok when short, unknown for a part not in the
/// catalogue, not applicable without parts; unknown is never Ready). Ready = every component ok or not applicable; forced ready (M054 columns)
/// makes the order ready EXCEPT over a not_ok permit (K121 ruling). Batch-loaded: a handful of queries for any number of orders.
/// </summary>
public sealed partial class PlanningService
{
    private const int ForceReasonMax = Run4PlanningR6bValues.ReadinessForcedReasonMax;

    private static readonly string[] AssetUnavailable = ["retired", "disposed", "out_of_service"];

    private IReadOnlyList<string>? _readinessComponents;
    private readonly Dictionary<Guid, string> _zones = [];

    // ================================================================================================ routes

    public async Task<ReadinessView> ReadinessAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await OrderAsync(workOrderId, ct);
        return (await EvaluateReadinessAsync([w], null, ct))[w.Id];
    }

    public async Task<ReadinessView> ForceReadyAsync(Guid workOrderId, ForceReadyRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var w = await OrderAsync(workOrderId, ct);
        await EnsureAtSiteAsync(Actions.Edit, w.SiteId, "You cannot force the readiness of work orders at this site.", ct);
        var reason = Clean(request.Reason);
        if (reason is null) throw new ValidationException("reason", "Give the reason for forcing this work order ready.");
        if (reason.Length > ForceReasonMax) throw new ValidationException("reason", $"Keep the reason to {ForceReasonMax} characters.");
        var before = (await EvaluateReadinessAsync([w], null, ct))[w.Id];
        // K121 ruling: the force is recorded, but it never overrides a not_ok permit (the order stays not ready until the permit is valid)
        var permitBlocks = before.Components.Any(c => c.Key == RV.Permit && c.State == RV.NotOk);
        var forcedView = before with { Forced = true, Overall = permitBlocks ? RV.NotReady : RV.Ready };
        await readinessPort.ForceReadyAsync(w.Id, reason, new Dictionary<string, object?>
        {
            ["before"] = before.Overall, ["after"] = forcedView.Overall, ["forced"] = true, ["permit_not_ok"] = permitBlocks,
            ["components"] = before.Components.Where(c => c.State is RV.NotOk or RV.Unknown).Select(c => new { c.Key, c.State, c.Reason }).ToArray(),
            ["evaluated_for"] = before.EvaluatedFor,
        }, ct);
        log.LogInformation("Work order {WorkOrderId} forced ready (permit not ok: {PermitBlocks})", w.Id, permitBlocks);
        var fresh = await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == w.Id, ct);
        return (await EvaluateReadinessAsync([fresh], null, ct))[w.Id];
    }

    // ================================================================================================ the evaluator

    /// <summary>
    /// Evaluates the readiness of <paramref name="orders"/> at their scheduled start, or at the instant of <paramref name="at"/> for an order
    /// listed there (the preview's proposed start), for the assignee of <paramref name="assignee"/> when given (else the live person).
    /// </summary>
    private async Task<Dictionary<Guid, ReadinessView>> EvaluateReadinessAsync(IReadOnlyList<WorkOrder> orders, IReadOnlyDictionary<Guid, (DateTimeOffset? Start, Guid? User)>? at,
        CancellationToken ct)
    {
        var result = new Dictionary<Guid, ReadinessView>();
        if (orders.Count == 0) return result;
        var keys = await ReadinessComponentsAsync(ct);
        var ids = orders.Select(o => o.Id).Distinct().ToList();

        var assets = await (from wa in db.Set<WorkOrderAsset>().AsNoTracking()
                            join a in db.Set<Asset>().AsNoTracking() on wa.AssetId equals a.Id
                            where ids.Contains(wa.WorkOrderId)
                            select new { wa.WorkOrderId, a.Tag, a.Name, a.Status }).ToListAsync(ct);
        var withSteps = (await db.Set<WorkOrderStep>().AsNoTracking().Where(s => ids.Contains(s.WorkOrderId)).Select(s => s.WorkOrderId).Distinct().ToListAsync(ct)).ToHashSet();
        var partsReady = await partsAvailability.ReadinessAsync([.. ids], ct); // Run 5 R2 (PLN-06)
        var permitItems = await db.Set<WorkOrderSafetyItem>().AsNoTracking()
            .Where(i => ids.Contains(i.WorkOrderId) && i.RemovedAt == null && i.Required && i.Kind == ChecklistValues.SafetyPermit && i.PermitTemplateId != null)
            .Select(i => new { i.WorkOrderId, TemplateId = i.PermitTemplateId!.Value, i.Text }).ToListAsync(ct);
        // Run 9 R5 (K533): the order's own permits and the permits linked to it (an open permit link)
        var permits = (await db.Set<WorkOrderPermit>().AsNoTracking().Where(p => p.WorkOrderId != null && ids.Contains(p.WorkOrderId.Value))
                .Select(p => new { WorkOrderId = p.WorkOrderId!.Value, p.PermitTemplateId, p.Status, p.ExpiresAt }).ToListAsync(ct))
            .Concat(await (from l in db.Set<PermitLink>().AsNoTracking()
                           join p in db.Set<WorkOrderPermit>().AsNoTracking() on l.PermitId equals p.Id
                           where l.EndedAt == null && l.TargetWorkOrderId != null && ids.Contains(l.TargetWorkOrderId.Value)
                           select new { WorkOrderId = l.TargetWorkOrderId!.Value, p.PermitTemplateId, p.Status, p.ExpiresAt }).ToListAsync(ct)).ToList();
        var templateIds = permitItems.Select(p => p.TemplateId).Distinct().ToList();
        var templateNames = await db.Set<PermitTemplate>().AsNoTracking().Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);

        // the person each order is evaluated for (the preview's proposed person, else the live person assignee)
        var live = (await db.Set<WorkOrderAssignment>().AsNoTracking()
                .Where(a => ids.Contains(a.WorkOrderId) && a.State == WorkOrderAssignmentStates.Active && a.AssigneeInactiveAt == null && a.AssigneeUserId != null)
                .OrderBy(a => a.AssignedAt).ThenBy(a => a.Id).Select(a => new { a.WorkOrderId, a.AssigneeUserId }).ToListAsync(ct))
            .GroupBy(a => a.WorkOrderId).ToDictionary(g => g.Key, g => g.First().AssigneeUserId);
        var typeIds = orders.Select(o => o.TypeId).Distinct().ToList();
        var required = (await db.Set<WorkOrderTypeSetting>().AsNoTracking().Where(s => typeIds.Contains(s.TypeValueId)).Select(s => new { s.TypeValueId, s.RequiredQualificationTypeIds })
            .ToListAsync(ct)).GroupBy(s => s.TypeValueId).ToDictionary(g => g.Key, g => g.First().RequiredQualificationTypeIds);
        // Run 9 R4 (K527, PEN-30-AC1, disclosed behaviour change): the work order template's required types join the order type's
        var woTemplateIds = orders.Where(o => o.WorkOrderTemplateId != null).Select(o => o.WorkOrderTemplateId!.Value).Distinct().ToList();
        var templateTypes = await db.Set<WorkOrderTemplate>().AsNoTracking().Where(t => woTemplateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.RequiredQualificationTypeIds, ct);
        var notices = new Dictionary<(Guid User, string Key), IReadOnlyList<QualificationNotice>>();

        var sites = orders.Select(o => o.SiteId).Distinct().ToList();
        var closed = (await (from e in db.Set<BusinessCalendarException>().AsNoTracking()
                             join cal in db.Set<BusinessCalendar>().AsNoTracking() on e.CalendarId equals cal.Id
                             where sites.Contains(cal.SiteId) && e.Kind == "closed" && e.RetiredAt == null && e.SupersededById == null
                             select new { cal.SiteId, e.ExceptionDate, e.RepeatsYearly, e.Note }).ToListAsync(ct))
            .GroupBy(c => c.SiteId).ToDictionary(g => g.Key, g => g.ToList());
        var forcers = orders.Where(o => o.ReadinessForcedBy != null).Select(o => o.ReadinessForcedBy!.Value).Distinct().ToList();
        var forcerNames = await db.Set<AppUser>().AsNoTracking().Where(u => forcers.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        foreach (var w in orders)
        {
            if (result.ContainsKey(w.Id)) continue;
            var zone = await ZoneOfAsync(w.SiteId, ct);
            (DateTimeOffset? Start, Guid? User) point = at is not null && at.TryGetValue(w.Id, out var p) ? p : (w.ScheduledStart, null);
            var start = point.Start ?? w.ScheduledStart;
            DateOnly? day = start is { } s ? SiteDateMath.ToSiteLocalDate(s, zone) : null;
            var reference = start ?? clock.UtcNow;
            var components = new List<ReadinessComponent>();
            foreach (var key in keys)
            {
                switch (key)
                {
                    case RV.Asset:
                        var mine = assets.Where(a => a.WorkOrderId == w.Id).ToList();
                        var down = mine.FirstOrDefault(a => AssetUnavailable.Contains(a.Status));
                        components.Add(mine.Count == 0 ? new(RV.Asset, RV.NotApplicable, "No asset on the order")
                            : down is not null ? new(RV.Asset, RV.NotOk, $"Asset {down.Tag} is {down.Status.Replace('_', ' ')}")
                            : new(RV.Asset, RV.Ok, mine.Count == 1 ? $"Asset {mine[0].Tag} available" : $"{mine.Count} assets available"));
                        break;
                    case RV.Qualification:
                        var types = (required.GetValueOrDefault(w.TypeId) ?? []).Union(w.WorkOrderTemplateId is { } wt ? templateTypes.GetValueOrDefault(wt) ?? [] : []).ToArray();
                        var person = point.User ?? live.GetValueOrDefault(w.Id);
                        if (types.Length == 0) components.Add(new(RV.Qualification, RV.NotApplicable, "No qualification required"));
                        else if (person is not { } u) components.Add(new(RV.Qualification, RV.Unknown, "No person assigned to check the required qualifications"));
                        else
                        {
                            var list = await NoticesAsync(notices, u, $"{w.TypeId:N}:{w.WorkOrderTemplateId:N}", types, ct);
                            components.Add(list.Count == 0 ? new(RV.Qualification, RV.Ok, "Required qualifications held")
                                : new(RV.Qualification, RV.NotOk, "Qualification warning: " + string.Join(" ", list.Select(n => n.Message))));
                        }

                        break;
                    case RV.Permit:
                        var items = permitItems.Where(i => i.WorkOrderId == w.Id).ToList();
                        if (items.Count == 0)
                        {
                            components.Add(new(RV.Permit, RV.NotApplicable, "No permit required"));
                            break;
                        }

                        string? problem = null;
                        foreach (var item in items)
                        {
                            var name = templateNames.GetValueOrDefault(item.TemplateId) ?? item.Text ?? "Permit";
                            var current = permits.Where(x => x.WorkOrderId == w.Id && x.PermitTemplateId == item.TemplateId && x.Status == SignatureValues.PermitCurrent)
                                .OrderByDescending(x => x.ExpiresAt).FirstOrDefault();
                            if (current is null) problem ??= $"{name}: no current permit";
                            else if (current.ExpiresAt <= reference) problem ??= $"{name}: permit expires {Day(SiteDateMath.ToSiteLocalDate(current.ExpiresAt!.Value, zone))}";
                        }

                        components.Add(problem is null ? new(RV.Permit, RV.Ok, items.Count == 1 ? "Permit valid for the date" : "Permits valid for the date")
                            : new(RV.Permit, RV.NotOk, problem));
                        break;
                    case RV.Checklist:
                        components.Add(withSteps.Contains(w.Id) ? new(RV.Checklist, RV.Ok, "Checklist attached") : new(RV.Checklist, RV.NotOk, "No checklist attached"));
                        break;
                    case RV.Access:
                        if (day is not { } d) components.Add(new(RV.Access, RV.NotApplicable, "Not scheduled yet"));
                        else
                        {
                            var shut = (closed.GetValueOrDefault(w.SiteId) ?? []).FirstOrDefault(c => c.ExceptionDate == d
                                || (c.RepeatsYearly && c.ExceptionDate.Month == d.Month && c.ExceptionDate.Day == d.Day));
                            components.Add(shut is null ? new(RV.Access, RV.Ok, "Site open on the date") : new(RV.Access, RV.NotOk, $"Site closed on {Day(d)}"));
                        }

                        break;
                    case RV.Parts:
                        var pr = partsReady.TryGetValue(w.Id, out var got) ? got : new Wrenchwell.Modules.Inventory.Contracts.PartsReadiness(RV.Unknown, RV.PartsNotChecked);
                        components.Add(new(RV.Parts, pr.State, pr.Reason)); // Run 5 R2 (PLN-06): ok | not_ok | unknown | not_applicable
                        break;
                }
            }

            var forced = w.ReadinessForcedAt is not null;
            var permitNotOk = components.Any(c => c.Key == RV.Permit && c.State == RV.NotOk);
            var allOk = components.All(c => c.State is RV.Ok or RV.NotApplicable);
            var overall = allOk || (forced && !permitNotOk) ? RV.Ready : RV.NotReady;
            var reasons = components.Where(c => c.State is RV.NotOk or RV.Unknown).Select(c => c.Reason).ToList();
            if (forced) reasons.Insert(0, $"Forced ready: {w.ReadinessForcedReason}");
            result[w.Id] = new ReadinessView(w.Id, overall, forced, w.ReadinessForcedReason, w.ReadinessForcedAt,
                w.ReadinessForcedBy is { } by ? forcerNames.GetValueOrDefault(by) : null, components, reasons, day, zone, w.RowVersion);
        }

        return result;
    }

    private async Task<IReadOnlyList<QualificationNotice>> NoticesAsync(Dictionary<(Guid, string), IReadOnlyList<QualificationNotice>> cache, Guid user, string key, Guid[] required,
        CancellationToken ct)
    {
        if (!cache.TryGetValue((user, key), out var list)) cache[(user, key)] = list = await readinessPort.QualificationNoticesAsync(user, required, ct);
        return list;
    }

    /// <summary>The component keys of rule data scheduling.readiness components (read once per request).</summary>
    private async Task<IReadOnlyList<string>> ReadinessComponentsAsync(CancellationToken ct)
    {
        if (_readinessComponents is not null) return _readinessComponents;
        var v = await rules.GetAsync(PlanningRuleKeys.Readiness, PlanningRuleKeys.ReadinessComponents, null, ct);
        var list = v.Json is { } json ? JsonSerializer.Deserialize<string[]>(json) ?? [] : [];
        return _readinessComponents = [.. list.Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct()];
    }

    private async Task<string> ZoneOfAsync(Guid site, CancellationToken ct)
    {
        if (!_zones.TryGetValue(site, out var zone)) _zones[site] = zone = await PmShared.ZoneAsync(db, site, ct);
        return zone;
    }

    /// <summary>The readiness transition of a move for its audit payload (spec 10 gap G-2: inside the move event, no new name).</summary>
    private static Dictionary<string, object?> ReadinessPayload(ReadinessView before, ReadinessView after, bool forceCleared) => new()
    {
        ["before"] = before.Overall, ["after"] = after.Overall, ["changed"] = before.Overall != after.Overall, ["forced"] = after.Forced, ["force_cleared"] = forceCleared,
        ["reasons"] = after.Reasons,
    };

    private static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);
}
