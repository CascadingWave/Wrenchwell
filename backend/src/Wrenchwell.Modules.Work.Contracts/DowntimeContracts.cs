namespace Wrenchwell.Modules.Work.Contracts;

// ---------- downtime from the work order (Run 3 R5a: WOM-19, WOM-12 AC3; spec 7.5; D14; contract F69) ----------

/// <summary>One raw downtime interval of an asset from one source; <see cref="End"/> null = still down.</summary>
public sealed record DowntimeSpan(DateTimeOffset Start, DateTimeOffset? End, string Source);

/// <summary>A merged interval: the union of overlapping or touching spans, its sources distinct.</summary>
public sealed record DowntimeInterval(DateTimeOffset Start, DateTimeOffset? End, IReadOnlyList<string> Sources);

/// <summary>
/// The order's downtime view merges asset status intervals (D14: no second downtime table): overlapping or touching spans merge
/// into one interval covering the union, ordered by start; an open span keeps the merged interval open; an hour never counts
/// twice. Deterministic code (DI4).
/// </summary>
public static class DowntimeMerge
{
    public static IReadOnlyList<DowntimeInterval> Merge(IEnumerable<DowntimeSpan> spans)
    {
        var result = new List<DowntimeInterval>();
        DateTimeOffset? start = null;
        DateTimeOffset? end = null;
        var open = false;
        var sources = new List<string>();
        foreach (var s in spans.OrderBy(x => x.Start).ThenBy(x => x.End ?? DateTimeOffset.MaxValue))
        {
            if (start is not null && (open || s.Start <= end))
            {
                if (s.End is null) open = true;
                else if (!open && s.End > end) end = s.End;
                if (!sources.Contains(s.Source, StringComparer.Ordinal)) sources.Add(s.Source);
                continue;
            }

            if (start is { } st) result.Add(new DowntimeInterval(st, open ? null : end, [.. sources]));
            start = s.Start;
            end = s.End;
            open = s.End is null;
            sources = [s.Source];
        }

        if (start is { } last) result.Add(new DowntimeInterval(last, open ? null : end, [.. sources]));
        return result;
    }

    /// <summary>Counted hours of merged intervals (an open interval counts up to <paramref name="now"/>).</summary>
    public static decimal Hours(IReadOnlyList<DowntimeInterval> merged, DateTimeOffset now) =>
        merged.Sum(i => Math.Max(0m, (decimal)((i.End ?? now) - i.Start).Ticks / TimeSpan.TicksPerHour));
}

/// <summary>POST /work-orders/{id}/downtime: "Asset down" (true, needs a reason from the Out-of-service reason list) or back up (false).</summary>
public sealed record RecordDowntimeRequest(Guid? AssetId, bool? Down, DateTimeOffset? OccurredAt, Guid? ReasonId, string? LateReason,
    Guid? Id = null, // Run 8 MR8-10 (D10): optional client UUIDv7 id of the status event, idempotent
    string? OverdueRegulatedReason = null); // Run 13 Gate 4 (CS13-2): the FLT-42 warn-mode reason of a back up, as on the status route

/// <summary>One merged interval as the order shows it (sources: manual, work_order, out_of_service, import).</summary>
public sealed record DowntimeIntervalView(DateTimeOffset StartedAt, DateTimeOffset? EndedAt, IReadOnlyList<string> Sources, decimal Hours);

public sealed record DowntimeAssetView(Guid AssetId, Guid LineId, string AssetName, string AssetStatus, IReadOnlyList<DowntimeIntervalView> Intervals);

/// <summary>GET /work-orders/{id}/downtime: the merged intervals per asset line (no combined total on the order).</summary>
public sealed record WorkOrderDowntimeView(Guid WorkOrderId, IReadOnlyList<DowntimeAssetView> Assets);

/// <summary>The answer of a recorded downtime change: the status event written and the asset's merged intervals.</summary>
public sealed record DowntimeRecordedView(Guid EventId, Guid AssetId, string AssetStatus, IReadOnlyList<DowntimeIntervalView> Intervals);
