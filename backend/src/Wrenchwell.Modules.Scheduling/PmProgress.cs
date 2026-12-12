using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Scheduling.Contracts;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// How an instance moves on (spec 6.2 IN5, IN6, IN8; 7.5; D11). The instance's next due is the due of its oldest cycle not yet done; it moves
/// past a cycle only when that cycle is completed, skipped, cancelled (non-regulated) or recorded missed. Fixed: the next anchor strictly
/// after the previous due (early or late completion never moves the calendar); floating: completion + interval; a regulated PM with
/// from_previous_due counts an EARLY completion from the previous due for the target, while its latest allowed date counts from the actual
/// completion (early completion never extends compliance, RS).
/// </summary>
internal static class PmProgress
{
    internal sealed record Snapshot(DateOnly? NextDue, DateOnly? LatestAllowed, DateOnly? EffectiveDue, DateOnly? LastDue, string State);

    internal static Snapshot Of(PmInstance i) => new(i.NextDueLocalDate, i.HardMaxDueLocalDate, i.EffectiveDueLocalDate, i.LastDueLocalDate, i.State);

    /// <summary>Moves the instance past the cycle keyed on <paramref name="anchor"/>; false when it is already past it (idempotent).</summary>
    internal static bool Advance(PmInstance i, PmSchedule p, PmRuleSet rule, DateOnly anchor, DateOnly? completion)
    {
        if (i.LastDueLocalDate is { } last && last >= anchor) return false;
        if (rule.Rule.Triggers.Count == 0 && rule.Rule.HardMax is null)
        {
            i.LastDueLocalDate = anchor; // a meter or event PM without a hard maximum has no calendar due to move
            return true;
        }

        Recompute(i, p, rule, anchor, completion);
        return true;
    }

    /// <summary>
    /// The next due and latest allowed date after the cycle keyed on <paramref name="anchor"/> completed on <paramref name="completion"/>
    /// (null: not completed, e.g. skipped). Used by <see cref="Advance"/> and by a corrected completion (K50), which recomputes from the
    /// corrected date without the idempotency check.
    /// </summary>
    internal static void Recompute(PmInstance i, PmSchedule p, PmRuleSet rule, DateOnly anchor, DateOnly? completion)
    {
        var lastCompletion = completion ?? i.LastCompletionLocalDate;
        var early = completion is { } c && c < anchor && p.EarlyCompletionRule == PmEarlyCompletionRules.FromPreviousDue;
        var targetBase = completion is null || early ? anchor : completion.Value;
        var due = PmShared.Dates(rule.Rule, new PmAnchorState(i.ActivatedLocalDate, anchor, targetBase));
        var latest = PmCalendar.LatestAllowed(rule.Rule.HardMax, new PmAnchorState(i.ActivatedLocalDate, anchor, lastCompletion));
        i.LastDueLocalDate = anchor;
        i.NextDueLocalDate = due.Next;
        i.HardMaxDueLocalDate = latest;
        i.EffectiveDueLocalDate = latest is { } l && (due.Next is not { } n || l < n) ? l : due.Next;
    }

    /// <summary>K47: the instance progress before a completion advanced it (pm_cycle.advance_snapshot), restored when a non-regulated order is reopened.</summary>
    internal sealed record AdvanceSnapshot(DateOnly? LastDue, DateOnly? NextDue, DateOnly? HardMax, DateOnly? EffectiveDue, DateOnly? LastCompletionLocalDate,
        DateTimeOffset? LastCompletionAt, decimal? LastCompletionReading, decimal? NextDueMeterValue, int CycleCounter, IReadOnlyList<MeterSnapshot>? Meters,
        IReadOnlyList<ChildSnapshot>? Children = null); // R5 (K85a): the progress of each nested child instance completed with this order

    /// <summary>R5 (K85a): a consolidated (nested) child's instance progress before the parent order's completion advanced it.</summary>
    internal sealed record ChildSnapshot(Guid InstanceId, AdvanceSnapshot Snapshot);

    internal sealed record MeterSnapshot(Guid Id, int EpochNo, decimal BaselineValue, decimal NextDueValue);

    private static readonly JsonSerializerOptions SnakeCase = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    internal static string SnapshotJson(PmInstance i, IEnumerable<PmInstanceMeter> meters, IReadOnlyList<ChildSnapshot>? children = null) =>
        JsonSerializer.Serialize(AdvanceOf(i, meters) with { Children = children is { Count: > 0 } ? children : null }, SnakeCase);

    internal static AdvanceSnapshot AdvanceOf(PmInstance i, IEnumerable<PmInstanceMeter> meters) =>
        new(i.LastDueLocalDate, i.NextDueLocalDate, i.HardMaxDueLocalDate, i.EffectiveDueLocalDate, i.LastCompletionLocalDate, i.LastCompletionAt,
            i.LastCompletionReading, i.NextDueMeterValue, i.CycleCounter, [.. meters.Select(m => new MeterSnapshot(m.Id, m.EpochNo, m.BaselineValue, m.NextDueValue))]);

    internal static AdvanceSnapshot? ParseSnapshot(string? json) => string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<AdvanceSnapshot>(json, SnakeCase);

    internal static void Restore(PmInstance i, AdvanceSnapshot s)
    {
        i.LastDueLocalDate = s.LastDue;
        i.NextDueLocalDate = s.NextDue;
        i.HardMaxDueLocalDate = s.HardMax;
        i.EffectiveDueLocalDate = s.EffectiveDue;
        i.LastCompletionLocalDate = s.LastCompletionLocalDate;
        i.LastCompletionAt = s.LastCompletionAt;
        i.LastCompletionReading = s.LastCompletionReading;
        i.NextDueMeterValue = s.NextDueMeterValue;
        i.CycleCounter = s.CycleCounter;
    }

    /// <summary>The derived state (6.2): overdue past due + grace in the site zone, generated while an order is open, due soon inside the lead window, else waiting.</summary>
    internal static string StateOf(PmInstance i, PmSchedule p, DateOnly today, int grace, int openOrders)
    {
        if (i.State is PmInstanceStates.Suspended or PmInstanceStates.Retired) return i.State;
        if (i.EffectiveDueLocalDate is { } due && today > due.AddDays(grace)) return PmInstanceStates.Overdue;
        if (openOrders > 0) return PmInstanceStates.Generated;
        if (i.EffectiveDueLocalDate is { } d && d.AddDays(-p.LeadTimeDays) <= today) return PmInstanceStates.DueSoon;
        return PmInstanceStates.Waiting;
    }

    internal static Task<int> OpenOrdersAsync(AppDbContext db, Guid instanceId, CancellationToken ct) =>
        db.Set<PmCycle>().CountAsync(c => c.InstanceId == instanceId && c.Outcome == PmCycleOutcomes.Open && c.WorkOrderId != null, ct);
}
