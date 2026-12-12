using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R4 meter triggers (PMS-04, PMS-20; Functional Spec PM v1 5.2, 7.11; Addendum D7; forks K57, K58, K63, K64). The Meters module is read
/// only: a reading COUNTS when it is not superseded and not flagged decrease or conflict (the Meters module's own "counted" rule; K64: a
/// flagged reading is not consumed until a reason supersedes it). Interval arithmetic runs on the meter's total life (epoch starting offset +
/// register value), so a rollover continues the math across the wrap and a replacement never triggers from 0 (the new epoch's offset keeps the
/// total life flat at the swap: the remaining interval carries). The state row (pm_instance_meter) keeps baseline and next due in the register
/// units of its epoch; when a newer epoch starts, both are carried into it. The forecast is a label only and never the due test (K58).
/// </summary>
internal static class PmMeters
{
    internal sealed record Params(Guid MeterId, decimal Interval, string CountFrom, decimal? Lead, bool SuppressWhileOpen);

    /// <summary>A counted reading with its epoch and total life.</summary>
    internal sealed record Reading(Guid Id, decimal Value, DateTimeOffset ObservedAt, DateTimeOffset ReceivedAt, int EpochNo, decimal Offset)
    {
        public decimal Life => Offset + Value;
    }

    internal static Params Parse(string json)
    {
        var o = JsonNode.Parse(json) as JsonObject ?? [];
        return new Params(Guid.Parse((string)o[PmMeterParams.MeterId]!), Dec(o[PmMeterParams.IntervalValue]) ?? decimal.Zero,
            (string?)o[PmMeterParams.CountFrom] ?? PmMeterParams.CountFromActualReading, Dec(o[PmMeterParams.LeadValue]), (bool?)o[PmMeterParams.SuppressWhileOpen] ?? true);
    }

    private static decimal? Dec(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<decimal>(out var d)) return d;
        return v.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var p) ? p : null;
    }

    private static bool? Bool(JsonNode? n, out bool bad)
    {
        bad = false;
        if (n is null) return null;
        if (n is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
        bad = true;
        return null;
    }

    /// <summary>
    /// K63: the meter trigger params (camelCase keys; unknown or missing ones are errors keyed params.&lt;field&gt;). The meter must be a live meter of
    /// the organization on one of the PM's target assets. Returns the normalized params (stored and compared in that form).
    /// </summary>
    internal static async Task<(JsonObject? Normalized, Dictionary<string, string> Errors)> ValidateAsync(AppDbContext db, JsonObject? raw, IReadOnlySet<Guid> targetAssets,
        CancellationToken ct)
    {
        var e = new Dictionary<string, string>();
        var o = raw ?? [];
        foreach (var key in o.Select(kv => kv.Key).Where(k => !PmMeterParams.Keys.Contains(k))) e[$"params.{key}"] = "This is not a meter trigger setting.";
        Guid? meterId = null;
        if (o[PmMeterParams.MeterId] is JsonValue mv && mv.TryGetValue<string>(out var ms) && Guid.TryParse(ms, out var mid)) meterId = mid;
        else e[$"params.{PmMeterParams.MeterId}"] = "Choose the meter of the asset.";
        var interval = Dec(o[PmMeterParams.IntervalValue]);
        if (interval is not > 0) e[$"params.{PmMeterParams.IntervalValue}"] = "The interval is a number above 0.";
        var countFrom = o[PmMeterParams.CountFrom] is JsonValue cv && cv.TryGetValue<string>(out var cs) ? cs : null;
        if (o[PmMeterParams.CountFrom] is not null && countFrom is null || countFrom is not null && !PmMeterParams.CountFromValues.Contains(countFrom))
        {
            e[$"params.{PmMeterParams.CountFrom}"] = "Count from the actual reading at completion or from the due value.";
        }

        var lead = Dec(o[PmMeterParams.LeadValue]);
        if (o[PmMeterParams.LeadValue] is not null && lead is null || lead is < 0) e[$"params.{PmMeterParams.LeadValue}"] = "The lead is a number of 0 or more.";
        if (lead is { } l && interval is { } iv && l >= iv) e[$"params.{PmMeterParams.LeadValue}"] = "The lead must be smaller than the interval.";
        var suppress = Bool(o[PmMeterParams.SuppressWhileOpen], out var badSuppress);
        if (badSuppress) e[$"params.{PmMeterParams.SuppressWhileOpen}"] = "Choose true or false.";
        if (meterId is { } m)
        {
            var meter = await db.Set<Meter>().AsNoTracking().Where(x => x.Id == m).Select(x => new { x.AssetId, x.Status }).SingleOrDefaultAsync(ct);
            if (meter is null || meter.Status == "retired") e[$"params.{PmMeterParams.MeterId}"] = "Choose a live meter of this organization.";
            else if (!targetAssets.Contains(meter.AssetId)) e[$"params.{PmMeterParams.MeterId}"] = "Choose a meter of one of this PM's target assets.";
        }

        if (e.Count > 0) return (null, e);
        var normalized = new JsonObject
        {
            [PmMeterParams.MeterId] = meterId!.Value.ToString(),
            [PmMeterParams.IntervalValue] = interval!.Value,
            [PmMeterParams.CountFrom] = countFrom ?? PmMeterParams.CountFromActualReading,
            [PmMeterParams.SuppressWhileOpen] = suppress ?? true,
        };
        if (lead is { } lv) normalized[PmMeterParams.LeadValue] = lv;
        return (normalized, e);
    }

    // ------------------------------------------------------------------------------------------------ readings (Meters module data, read only)

    private static IQueryable<MeterReading> Counted(AppDbContext db, Guid meterId) =>
        db.Set<MeterReading>().AsNoTracking().Where(r => r.MeterId == meterId
            && !r.Flags.Contains(ReadingFlags.Decrease) && !r.Flags.Contains(ReadingFlags.Conflict) && !r.Flags.Contains(ReadingFlags.Outlier)
            && !db.Set<MeterReading>().Any(s => s.SupersedesReadingId == r.Id));

    internal static async Task<Dictionary<int, decimal>> OffsetsAsync(AppDbContext db, Guid meterId, CancellationToken ct) =>
        await db.Set<MeterEpoch>().AsNoTracking().Where(e => e.MeterId == meterId).ToDictionaryAsync(e => e.EpochNo, e => e.StartingOffset, ct);

    /// <summary>The meter's current reading: the latest observed counted reading (the Meters module's CurrentAsync rule).</summary>
    internal static async Task<Reading?> LatestAsync(AppDbContext db, Guid meterId, CancellationToken ct) =>
        await (from r in Counted(db, meterId)
               join e in db.Set<MeterEpoch>().AsNoTracking() on r.MeterEpochId equals e.Id
               orderby r.ObservedAt descending, r.ReceivedAt descending
               select new Reading(r.Id, r.Value, r.ObservedAt, r.ReceivedAt, e.EpochNo, e.StartingOffset)).FirstOrDefaultAsync(ct);

    /// <summary>The newest <paramref name="take"/> counted readings of one epoch, newest first (the usage-rate window, K58).</summary>
    internal static async Task<List<Reading>> RecentAsync(AppDbContext db, Guid meterId, int epochNo, int take, CancellationToken ct) =>
        await (from r in Counted(db, meterId)
               join e in db.Set<MeterEpoch>().AsNoTracking() on r.MeterEpochId equals e.Id
               where e.EpochNo == epochNo
               orderby r.ObservedAt descending, r.ReceivedAt descending
               select new Reading(r.Id, r.Value, r.ObservedAt, r.ReceivedAt, e.EpochNo, e.StartingOffset)).Take(take).ToListAsync(ct);

    /// <summary>Flagged readings still waiting for a reason (not superseded): the PMS-20 panel count.</summary>
    internal static Task<int> FlaggedAsync(AppDbContext db, Guid meterId, CancellationToken ct) =>
        db.Set<MeterReading>().AsNoTracking().CountAsync(r => r.MeterId == meterId
            && (r.Flags.Contains(ReadingFlags.Decrease) || r.Flags.Contains(ReadingFlags.Conflict) || r.Flags.Contains(ReadingFlags.Outlier))
            && !db.Set<MeterReading>().Any(s => s.SupersedesReadingId == r.Id), ct);

    /// <summary>K58: the rolling average use per day over the window (null: fewer than two readings, no time between them, or no use).</summary>
    internal static decimal? Rate(IReadOnlyList<Reading> newestFirst)
    {
        if (newestFirst.Count < 2) return null;
        var (last, first) = (newestFirst[0], newestFirst[^1]);
        var days = (decimal)(last.ObservedAt - first.ObservedAt).TotalDays;
        if (days <= decimal.Zero) return null;
        var rate = (last.Value - first.Value) / days;
        return rate > decimal.Zero ? decimal.Round(rate, 6) : null;
    }

    // ------------------------------------------------------------------------------------------------ state rows

    /// <summary>
    /// One meter state per instance and active meter trigger whose meter is on the instance's asset (M1: the baseline is the meter's current
    /// reading when the state is created, next due = baseline + interval). Idempotent (INSERT ... ON CONFLICT DO NOTHING).
    /// </summary>
    internal static async Task EnsureStatesAsync(AppDbContext db, PmSchedule p, CancellationToken ct)
    {
        var triggers = await db.Set<PmTrigger>().AsNoTracking().Where(t => t.PmScheduleId == p.Id && t.Active && t.Kind == PmTriggerKinds.Meter).ToListAsync(ct);
        if (triggers.Count == 0) return;
        var instances = await db.Set<PmInstance>().AsNoTracking().Where(i => i.PmScheduleId == p.Id && i.State != PmInstanceStates.Retired).ToListAsync(ct);
        var have = (await db.Set<PmInstanceMeter>().AsNoTracking().Where(m => m.PmScheduleId == p.Id).Select(m => new { m.InstanceId, m.TriggerId }).ToListAsync(ct))
            .Select(x => (x.InstanceId, x.TriggerId)).ToHashSet();
        var actor = SystemActor.Id;
        foreach (var t in triggers)
        {
            var prm = Parse(t.Params);
            var meter = await db.Set<Meter>().AsNoTracking().Where(m => m.Id == prm.MeterId).Select(m => new { m.AssetId, m.CurrentEpochNo }).SingleOrDefaultAsync(ct);
            if (meter is null) continue;
            foreach (var i in instances.Where(i => i.AssetId == meter.AssetId && !have.Contains((i.Id, t.Id))))
            {
                var latest = await LatestAsync(db, prm.MeterId, ct);
                var offsets = await OffsetsAsync(db, prm.MeterId, ct);
                var epoch = Math.Max(latest?.EpochNo ?? meter.CurrentEpochNo, 1);
                var baseline = latest is null ? decimal.Zero : latest.Life - offsets.GetValueOrDefault(epoch);
                var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO app.pm_instance_meter (org_id, id, pm_schedule_id, instance_id, trigger_id, meter_id, epoch_no, baseline_value, next_due_value,
                                                       last_reading_value, last_reading_at, last_reading_id, created_by, updated_by)
                    VALUES ({org}, {Ids.New()}, {p.Id}, {i.Id}, {t.Id}, {prm.MeterId}, {epoch}, {baseline}, {baseline + prm.Interval}, {latest?.Value}, {latest?.ObservedAt},
                            {latest?.Id}, {actor}, {actor})
                    ON CONFLICT ON CONSTRAINT uq_pm_instance_meter_trigger DO NOTHING
                    """, ct);
            }
        }
    }

    /// <summary>Carries a state into the epoch of <paramref name="latest"/> when a newer one started (baseline and next due keep their total life).</summary>
    internal static void Carry(PmInstanceMeter s, Reading latest, IReadOnlyDictionary<int, decimal> offsets)
    {
        if (latest.EpochNo <= s.EpochNo) return;
        var shift = offsets.GetValueOrDefault(s.EpochNo) - offsets.GetValueOrDefault(latest.EpochNo);
        s.NextDueValue += shift;
        s.BaselineValue = Math.Max(s.BaselineValue + shift, decimal.Zero);
        s.EpochNo = latest.EpochNo;
    }

    /// <summary>The total life at which the state is due.</summary>
    internal static decimal DueLife(PmInstanceMeter s, IReadOnlyDictionary<int, decimal> offsets) => s.NextDueValue + offsets.GetValueOrDefault(s.EpochNo);

    /// <summary>
    /// K57 count_from on completion (and on a non-regulated cancel or skip, from the due value): actual_reading = the current reading becomes the
    /// baseline; due_value = the due value becomes the baseline. Next due = baseline + interval.
    /// </summary>
    internal static async Task RebaseAsync(AppDbContext db, PmInstance i, bool completed, CancellationToken ct)
    {
        var states = await db.Set<PmInstanceMeter>().Where(m => m.InstanceId == i.Id).ToListAsync(ct);
        if (states.Count == 0) return;
        var triggers = await db.Set<PmTrigger>().AsNoTracking().Where(t => t.PmScheduleId == i.PmScheduleId && t.Kind == PmTriggerKinds.Meter).ToDictionaryAsync(t => t.Id, ct);
        decimal? lastReading = null;
        foreach (var s in states)
        {
            if (!triggers.TryGetValue(s.TriggerId, out var t)) continue;
            var prm = Parse(t.Params);
            var latest = await LatestAsync(db, s.MeterId, ct);
            var offsets = await OffsetsAsync(db, s.MeterId, ct);
            if (latest is not null) Carry(s, latest, offsets);
            var fromReading = completed && prm.CountFrom == PmMeterParams.CountFromActualReading && latest is not null;
            s.BaselineValue = fromReading ? latest!.Life - offsets.GetValueOrDefault(s.EpochNo) : s.NextDueValue;
            s.NextDueValue = s.BaselineValue + prm.Interval;
            if (latest is not null)
            {
                s.LastReadingValue = latest.Value;
                s.LastReadingAt = latest.ObservedAt;
                s.LastReadingId = latest.Id;
                lastReading = latest.Value;
            }
        }

        if (completed && lastReading is { } r) i.LastCompletionReading = r;
        i.NextDueMeterValue = states.Min(s => s.NextDueValue);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The cycle key of a meter due (stable): m:&lt;meter id short&gt;:&lt;epoch&gt;:&lt;due value&gt;.</summary>
    internal static string Key(Guid meterId, int epochNo, decimal dueValue) =>
        $"m:{meterId.ToString("N")[..8]}:{epochNo.ToString(CultureInfo.InvariantCulture)}:{Text(dueValue)}";

    internal static string Text(decimal v) => v.ToString("0.######", CultureInfo.InvariantCulture);
}
