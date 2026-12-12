using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using PS = Wrenchwell.Modules.Scheduling.Contracts.PmStates;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R4 additions to the PM schedule service: meter and event trigger params (K57, K59, K63), parent and exclusion roll (K52), part lines
/// (K60), the change notice (K55), the resume gap rows (K54), the retire "convert" and cancel causes (K48) and the parts port calls (K51).
/// </summary>
public sealed partial class PmScheduleService
{
    private const int PartLinesMax = 200;
    private const int PartDescriptionMax = 200;
    private const int PartUnitMax = 20;
    private const int PartCodeMax = 64;
    private const decimal PartQuantityMax = 99_999_999_999.999m; // numeric(14,3)
    private const string ChangeNoticeType = "pm_change_notice";

    // ------------------------------------------------------------------------------------------------ validation (R4 fields)

    /// <summary>K59 / K63: an event trigger names one allow-listed event code (params.eventCode); unknown keys are refused.</summary>
    private static (JsonObject? Normalized, Dictionary<string, string> Errors) ValidateEventParams(JsonObject? raw)
    {
        var e = new Dictionary<string, string>();
        var o = raw ?? [];
        foreach (var key in o.Select(kv => kv.Key).Where(k => !PmEventParams.Keys.Contains(k))) e[$"params.{key}"] = "This is not an event trigger setting.";
        var code = o[PmEventParams.EventCode] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (!PmEventCodes.IsAllowed(code))
        {
            // Run 9 R1b (PEN-11-AC3): the wording the clock templates use for the same allow-list ("Choose a registered event"), with the codes
            e[$"params.{PmEventParams.EventCode}"] = "Choose a registered event: " + string.Join(", ", PmEventCodes.AuditEventOf.Keys) + ".";
        }

        // Run 9 R1b (AM-03): a calculation event trigger may name the event it listens to (absent = every calculation event)
        string? eventName = null;
        if (o[PmEventParams.EventName] is { } nameNode)
        {
            eventName = nameNode is JsonValue nv && nv.TryGetValue<string>(out var ns) ? ns.Trim() : null;
            if (code != PmEventCodes.CalculationEvent) e[$"params.{PmEventParams.EventName}"] = "Only a calculation event trigger names an event.";
            else if (eventName is null || !System.Text.RegularExpressions.Regex.IsMatch(eventName, "^[a-z][a-z0-9_]{1,59}$"))
                e[$"params.{PmEventParams.EventName}"] = "Name the calculation event in lower case letters, digits and underscores.";
        }

        if (e.Count > 0) return (null, e);
        var normalized = new JsonObject { [PmEventParams.EventCode] = code };
        if (eventName is not null) normalized[PmEventParams.EventName] = eventName;
        return (normalized, e);
    }

    /// <summary>K52 / K60: parent, exclusion roll and part lines; returns the normalized values (null roll keeps the PM's, null lines keep its lines).</summary>
    private async Task<(Guid? Parent, string Roll, IReadOnlyList<PmPartLineInput> Lines)> ValidateR4Async(PmScheduleInput i, PmSchedule? existing, bool regulated,
        IReadOnlySet<Guid> childAssets, Dictionary<string, string[]> e, CancellationToken ct)
    {
        var roll = i.ExclusionRoll is { } r ? r.Trim() : existing?.ExclusionRoll ?? PmExclusionRolls.Forward;
        if (!PmExclusionRolls.All.Contains(roll)) e["exclusionRoll"] = ["Choose forward, back or none."];

        if (i.ParentPmScheduleId is { } pid)
        {
            if (existing?.Id == pid)
            {
                e["parentPmScheduleId"] = ["A PM cannot be its own parent."];
            }
            else
            {
                var parent = await db.Set<PmSchedule>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == pid, ct);
                if (parent is null || parent.State == PS.Retired) e["parentPmScheduleId"] = ["Choose a PM of this organization that is not retired."];
                else if (parent.Regulated || regulated) e["parentPmScheduleId"] = ["A regulated PM is never nested (PMS-08): parent and child must both be non-regulated."];
                else if (await CreatesCycleAsync(parent, existing?.Id, ct)) e["parentPmScheduleId"] = ["This parent would nest the PM under itself."];
                else
                {
                    var parentAssets = (await TargetAssetsAsync(pid, ct)).Select(a => a.AssetId).ToHashSet();
                    if (!childAssets.IsSubsetOf(parentAssets)) e["parentPmScheduleId"] = ["A child PM covers the parent's assets or some of them."];
                }
            }
        }

        IReadOnlyList<PmPartLineInput> lines;
        if (i.PartLines is null)
        {
            lines = existing is null ? [] : await CurrentPartLinesAsync(existing.Id, ct);
        }
        else
        {
            var current = existing is null ? [] : await CurrentPartLinesAsync(existing.Id, ct);
            var live = current.Select(l => l.Id!.Value).ToHashSet();
            // Gate 4 review R8: the catalogue part a saved line already names is kept as is (an unchanged line to a part retired since is not
            // refused on every save); only a new line or a changed part must name an active part
            var savedPart = current.ToDictionary(l => l.Id!.Value, l => l.PartId);
            if (i.PartLines.Count > PartLinesMax) e["partLines"] = [$"Add at most {PartLinesMax} part lines."];
            var clean = new List<PmPartLineInput>();
            for (var k = 0; k < i.PartLines.Count && k < PartLinesMax; k++)
            {
                var l = i.PartLines[k];
                var description = Clean(l.Description);
                var unit = Clean(l.Unit);
                var code = Clean(l.ItemCode);
                if (description is null || description.Length > PartDescriptionMax) e[$"partLines[{k}].description"] = [$"Describe the part in 1 to {PartDescriptionMax} characters."];
                if (l.Quantity is not { } q || q <= decimal.Zero || q > PartQuantityMax) e[$"partLines[{k}].quantity"] = ["The quantity is a number above 0."];
                if (unit is null || unit.Length > PartUnitMax) e[$"partLines[{k}].unit"] = [$"Give the unit in 1 to {PartUnitMax} characters."];
                if (code is { Length: > PartCodeMax }) e[$"partLines[{k}].itemCode"] = [$"Keep the item code to {PartCodeMax} characters."];
                if (l.Id is { } lid && !live.Contains(lid)) e[$"partLines[{k}].id"] = ["This part line is not a live line of this PM."];
                // Run 5 R2 (PMS-17, D18): a line picked from the catalogue names an active part; its number and description default the text
                if (l.PartId is { } pickedPart)
                {
                    var part = await (from x in db.Set<Part>().AsNoTracking().Where(x => x.Id == pickedPart)
                                      join u in db.Set<UnitOfMeasure>() on x.BaseUnitId equals u.Id
                                      select new { x.PartNumber, x.Description, x.Status, UnitCode = u.Code }).SingleOrDefaultAsync(ct);
                    var unchanged = l.Id is { } savedId && savedPart.TryGetValue(savedId, out var was) && was == pickedPart;
                    if (part is null || (part.Status != "active" && !unchanged)) e[$"partLines[{k}].partId"] = ["Choose an active part from the catalogue."];
                    else
                    {
                        code ??= part.PartNumber.Length > PartCodeMax ? part.PartNumber[..PartCodeMax] : part.PartNumber;
                        if (description is null) { description = part.Description; e.Remove($"partLines[{k}].description"); }
                        // Run 6 CO-R6-3 C10: the unit of a catalogue line is derivable (the part's base unit); a supplied unit still wins
                        if (unit is null) { unit = part.UnitCode.Length > PartUnitMax ? part.UnitCode[..PartUnitMax] : part.UnitCode; e.Remove($"partLines[{k}].unit"); }
                    }
                }

                clean.Add(new PmPartLineInput(l.Id, code, description, l.Quantity, unit, l.PartId));
            }

            lines = clean;
        }

        return (i.ParentPmScheduleId, roll, lines);
    }

    private async Task<bool> CreatesCycleAsync(PmSchedule parent, Guid? self, CancellationToken ct)
    {
        if (self is null) return false;
        var seen = new HashSet<Guid> { parent.Id };
        var up = parent.ParentPmScheduleId;
        while (up is { } next)
        {
            if (next == self) return true;
            if (!seen.Add(next)) return false;
            up = await db.Set<PmSchedule>().AsNoTracking().Where(x => x.Id == next).Select(x => x.ParentPmScheduleId).SingleOrDefaultAsync(ct);
        }

        return false;
    }

    private async Task<List<PmPartLineInput>> CurrentPartLinesAsync(Guid pmId, CancellationToken ct) =>
        await db.Set<PmPartLine>().AsNoTracking().Where(l => l.PmScheduleId == pmId && l.RetiredAt == null).OrderBy(l => l.LineNo)
            .Select(l => new PmPartLineInput(l.Id, l.ItemCode, l.Description, l.Quantity, l.Unit, l.PartId)).ToListAsync(ct);

    // ------------------------------------------------------------------------------------------------ part lines (K60)

    /// <summary>The live lines become the input lines: matched by id and edited, new ones added after the highest line number, omitted ones retired (never deleted).</summary>
    private async Task WritePartLinesAsync(PmSchedule p, IReadOnlyList<PmPartLineInput> lines, CancellationToken ct)
    {
        var live = await db.Set<PmPartLine>().Where(l => l.PmScheduleId == p.Id && l.RetiredAt == null).ToListAsync(ct);
        var keep = lines.Where(l => l.Id is not null).Select(l => l.Id!.Value).ToHashSet();
        var now = clock.UtcNow;
        foreach (var gone in live.Where(l => !keep.Contains(l.Id)))
        {
            gone.RetiredAt = now;
            gone.RetiredBy = Me;
        }

        await db.SaveChangesAsync(ct); // retire first: a retired line frees its number (ux_pm_part_line_no_live)
        var next = live.Where(l => keep.Contains(l.Id)).Select(l => l.LineNo).DefaultIfEmpty(0).Max();
        foreach (var l in lines)
        {
            if (l.Id is { } id && live.SingleOrDefault(x => x.Id == id) is { } row)
            {
                row.ItemCode = l.ItemCode;
                row.Description = l.Description!;
                row.Quantity = l.Quantity!.Value;
                row.Unit = l.Unit!;
                if (row.PartId != l.PartId)
                {
                    row.PartId = l.PartId;
                    row.UnitId = l.PartId is { } p0 ? await db.Set<Part>().Where(x => x.Id == p0).Select(x => (Guid?)x.BaseUnitId).SingleAsync(ct) : null;
                }

                continue;
            }

            var unitId = l.PartId is { } p1 ? await db.Set<Part>().Where(x => x.Id == p1).Select(x => (Guid?)x.BaseUnitId).SingleAsync(ct) : null;
            db.Add(new PmPartLine { Id = Ids.New(), PmScheduleId = p.Id, LineNo = ++next, ItemCode = l.ItemCode, Description = l.Description!, Quantity = l.Quantity!.Value, Unit = l.Unit!,
                PartId = l.PartId, UnitId = unitId });
        }

        await db.SaveChangesAsync(ct);
    }

    private static string PartLinesText(IReadOnlyList<PmPartLineInput>? lines) =>
        lines is null ? string.Empty : string.Join(";", lines.Select(l => $"{l.ItemCode?.Trim()}|{l.Description?.Trim()}|{l.Quantity?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}|{l.Unit?.Trim()}" + (l.PartId is { } pp ? $"|{pp}" : string.Empty)));

    // ------------------------------------------------------------------------------------------------ change notice (K55, PMS-13 AC6)

    /// <summary>
    /// One in-app pm_change_notice per assignee (user, or member of the assigned team) of the PM's open generated orders who holds
    /// work_orders.view at the order's site; dedupe key = the change (proposal id, or the edit) + user. No address is logged.
    /// </summary>
    private async Task ChangeNoticeAsync(PmSchedule p, string change, CancellationToken ct)
    {
        var open = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.PmScheduleId == p.Id && w.Generated && !PmShared.SealedOrderStatuses.Contains(w.Status)
                && w.Status != "completed")
            .Select(w => new { w.Id, w.SiteId, w.Number }).ToListAsync(ct);
        if (open.Count == 0) return;
        var ids = open.Select(o => o.Id).ToList();
        var assignments = await db.Set<WorkOrderAssignment>().AsNoTracking().Where(a => ids.Contains(a.WorkOrderId) && a.State == WorkOrderAssignmentValues.Active)
            .Select(a => new { a.WorkOrderId, a.AssigneeUserId, a.AssigneeTeamId }).ToListAsync(ct);
        var teams = assignments.Where(a => a.AssigneeTeamId != null).Select(a => a.AssigneeTeamId!.Value).Distinct().ToList();
        var members = await db.Set<TeamMember>().AsNoTracking().Where(m => teams.Contains(m.TeamId) && m.LeftOn == null).Select(m => new { m.TeamId, m.UserId }).ToListAsync(ct);
        var recipients = new HashSet<Guid>();
        foreach (var o in open)
        {
            var users = assignments.Where(a => a.WorkOrderId == o.Id && a.AssigneeUserId != null).Select(a => a.AssigneeUserId!.Value)
                .Concat(assignments.Where(a => a.WorkOrderId == o.Id && a.AssigneeTeamId != null).SelectMany(a => members.Where(m => m.TeamId == a.AssigneeTeamId).Select(m => m.UserId)))
                .Distinct();
            foreach (var u in users.Where(u => !recipients.Contains(u)))
            {
                if ((await access.ForUserAsync(u, null, ct)).HasForSite(Areas.WorkOrders, Actions.View, o.SiteId)) recipients.Add(u);
            }
        }

        if (recipients.Count == 0) return;
        // G4-A12: each recipient's body lists only the open orders they can view (work_orders.view at the order's site); one notice per distinct list
        var lists = new Dictionary<string, List<Guid>>(StringComparer.Ordinal);
        foreach (var u in recipients)
        {
            var a = await access.ForUserAsync(u, null, ct);
            var mine = string.Join(", ", open.Where(o => a.HasForSite(Areas.WorkOrders, Actions.View, o.SiteId)).Select(o => o.Number));
            if (!lists.TryGetValue(mine, out var users)) lists[mine] = users = [];
            users.Add(u);
        }

        foreach (var (numbers, users) in lists)
        {
            var data = new Dictionary<string, string>
            {
                ["subject"] = $"Preventive maintenance {p.Number} changed",
                ["body"] = $"{p.Number} {p.Name} changed. Open orders: {numbers}. Future cycles follow the new definition.",
                ["link"] = $"/scheduling/pm/{p.Id}",
            };
            await notifier.NotifyAsync(new NotifyRequest(ChangeNoticeType, [.. users], data, SchedulingEntityTypes.PmSchedule, p.Id, $"pm_change:{change}"), ct);
        }

        log.LogInformation("PM {PmScheduleId} change notice to {Count} assignees", p.Id, recipients.Count);
    }

    // ------------------------------------------------------------------------------------------------ resume gap rows (K54, PMS-14 AC3)

    /// <summary>
    /// K54 / K66: every calendar due inside the suspension (from pm_instance.suspended_at to the resume date) that was never generated is recorded
    /// as a pm_cycle with outcome suspended_excluded, source resume, no order; capped by generation_cap_per_cycle (the rest is counted in the audit).
    /// </summary>
    private async Task<(int Recorded, int NotRecorded, List<string> Keys)> RecordGapAsync(PmSchedule p, PmInstance i, PmDueRule rule, DateOnly today, int cap, CancellationToken ct)
    {
        var keys = new List<string>();
        var notRecorded = 0;
        if (i.SuspendedAt is not { } suspendedAt || rule.Triggers.Count == 0 || i.EffectiveDueLocalDate is not { } first) return (0, 0, keys);
        var from = SiteDateMath.ToSiteLocalDate(suspendedAt, i.SiteTzId);
        var have = (await db.Set<PmCycle>().AsNoTracking().Where(c => c.InstanceId == i.Id).Select(c => c.CycleKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var due = first;
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        for (var guard = 0; due < today && guard < cap * 4 + 1; guard++)
        {
            var key = PmShared.Key(due);
            if (due >= from && !have.Contains(key))
            {
                if (keys.Count >= cap)
                {
                    notRecorded++;
                }
                else
                {
                    var rows = await db.Database.ExecuteSqlAsync($"""
                        INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, fired_by, due_local_date, hard_max_local_date, outcome,
                                                  regulated, planned_flag, break_in_flag, site_tz_id, source, created_by, updated_by)
                        VALUES ({org}, {Ids.New()}, {i.Id}, {p.Id}, {key}, {PmTriggerKinds.Calendar}, {Array.Empty<Guid>()}, {due}, {i.HardMaxDueLocalDate},
                                {PmCycleOutcomes.SuspendedExcluded}, {p.Regulated}, true, false, {i.SiteTzId}, {Data.Entities.Run4PmR4Values.CycleSourceResume}, {Me}, {Me})
                        ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key DO NOTHING
                        """, ct);
                    if (rows == 1) keys.Add(key);
                }
            }

            var next = PmShared.Dates(rule, new PmAnchorState(i.ActivatedLocalDate, due, i.LastCompletionLocalDate)).Effective;
            if (next is not { } n || n <= due) break;
            due = n;
        }

        return (keys.Count, notRecorded, keys);
    }

    // ------------------------------------------------------------------------------------------------ retire (K48, K51)

    /// <summary>K48: a converted order stays live (its pm_cycle_id is history); its open cycle becomes cancelled with cancel_cause retired_converted.</summary>
    private async Task ConvertCyclesAsync(PmSchedule p, Guid workOrderId, string reason, CancellationToken ct)
    {
        var cycles = await db.Set<PmCycle>().Where(c => c.WorkOrderId == workOrderId && c.PmScheduleId == p.Id && c.Outcome == PmCycleOutcomes.Open).ToListAsync(ct);
        foreach (var c in cycles)
        {
            c.Outcome = PmCycleOutcomes.Cancelled;
            c.CancelCause = PmCancelCauses.RetiredConverted;
            await db.SaveChangesAsync(ct);
            // Run 7 CO-R7-16 (RC, Run 4 ruling B4): its own name (was pminstance.rebased with this cause); the payload is unchanged
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceRetireConverted, SchedulingEntityTypes.PmInstance, c.InstanceId, new { cycle_outcome = PmCycleOutcomes.Open },
                new { pm_schedule_id = p.Id, cycle_id = c.Id, outcome = c.Outcome, cancel_cause = c.CancelCause, work_order_id = workOrderId, advanced = false, cause = "retired_converted" },
                reason), ct);
        }
    }

    private Guid OrgId => db.ScopeOrgId ?? throw new TenantContextRequiredException();
}
