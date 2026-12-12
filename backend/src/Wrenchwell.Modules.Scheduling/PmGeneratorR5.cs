using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R5 in the PM sweep (Inspections spec 5.1, 6.2, 6.3; forks K79, K81, K82, K84, K88):
/// <list type="bullet">
/// <item>Routes (K82): ONE order per cycle with one asset line per live asset stop in stop order, each stop's checklist on its own line; a
/// retired or disposed asset stop is auto-skipped at generation and named in the order description; a location stop (work_order_asset.asset_id
/// is NOT NULL, K89) is listed in the order description as a note.</item>
/// <item>Pre-use checks (K81, K88): a PM of kind inspection_preuse makes one cycle per WORKING day of the site calendar (weekly pattern and
/// exceptions, SiteDateMath.IsWorkingDay), keyed by the site-local date, trigger_kind calendar, with NO order; the daily calendar trigger is
/// only the carrier. A cycle whose day passed without a submission is recorded missed (pminstance cycles stay; nothing is back-filled).</item>
/// <item>Certificate expiry (IS9): a passed or sealed certificate whose expiry date passed in the site zone gets expired_at once and
/// scheduling.inspection.expired; the record stays sealed.</item>
/// </list>
/// </summary>
public sealed partial class PmGenerator
{
    // ================================================================================================ routes (K82)

    private sealed record RoutePlan(IReadOnlyList<GeneratedStopLine> Stops, IReadOnlyList<string> Notes, int StopCount);

    private async Task<RoutePlan> RoutePlanAsync(PmSchedule p, CancellationToken ct)
    {
        var stops = await db.Set<PmTarget>().AsNoTracking().Where(t => t.PmScheduleId == p.Id && t.RemovedAt == null && t.TargetType == PmStopValues.TargetType)
            .OrderBy(t => t.Sequence).ToListAsync(ct);
        var assetIds = stops.Where(t => t.AssetId != null).Select(t => t.AssetId!.Value).ToList();
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var locationIds = stops.Where(t => t.StopLocationId != null).Select(t => t.StopLocationId!.Value).ToList();
        var locations = await db.Set<LocationNode>().AsNoTracking().Where(n => locationIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var templateIds = stops.Where(t => t.StopChecklistTemplateId != null).Select(t => t.StopChecklistTemplateId!.Value).ToList();
        var templates = await db.Set<ChecklistTemplate>().AsNoTracking().Where(c => templateIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var lines = new List<GeneratedStopLine>();
        var notes = new List<string>();
        foreach (var t in stops)
        {
            var checklist = t.StopChecklistTemplateId is { } c ? templates.GetValueOrDefault(c) : null;
            if (t.AssetId is { } aid && assets.TryGetValue(aid, out var a))
            {
                if (a.Status is "retired" or "disposed") notes.Add($"Stop {t.Sequence} ({a.Tag} {a.Name}) skipped at generation: the asset is {a.Status}.");
                else lines.Add(new GeneratedStopLine(aid, t.StopChecklistTemplateId));
            }
            else if (t.StopLocationId is { } lid)
            {
                notes.Add($"Stop {t.Sequence}: location {locations.GetValueOrDefault(lid)}{(checklist is null ? string.Empty : $" (checklist {checklist})")}.");
            }
        }

        return new RoutePlan(lines, notes, stops.Count);
    }

    private static string RouteDescription(PmSchedule p, RoutePlan route)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(p.Description)) parts.Add(p.Description.Trim());
        parts.Add($"Route of {route.StopCount} stops; the order of the stops is guidance.");
        parts.AddRange(route.Notes);
        return string.Join("\n", parts);
    }

    // ================================================================================================ pre-use checks (K81, K88)

    /// <summary>Today's pre-use cycle of the instance when today is a working day at its site (no order); null when none was made now.</summary>
    private async Task<Guid?> PreuseDayAsync(PmSchedule p, PmInstance i, PmEngineRules r, CancellationToken ct)
    {
        var today = SiteDateMath.Today(clock, i.SiteTzId);
        Guid? made = null;
        var calendar = await calendars.ForSiteAsync(i.SiteId, ct);
        var working = SiteDateMath.IsWorkingDay(today, calendar);
        if (working && (p.ActiveFrom is not { } from || from <= today) && (p.ActiveTo is not { } to || today <= to))
        {
            made = await InsertPreuseCycleAsync(p, i, today, PmSources.Sweep, ct);
        }

        // the instance shows the day of the next check: today while today's check is open, else the next working day
        var openToday = await db.Set<PmCycle>().AsNoTracking().AnyAsync(x => x.InstanceId == i.Id && x.CycleKey == PmShared.Key(today) && x.Outcome == PmCycleOutcomes.Open, ct);
        var next = openToday ? today : SiteDateMath.NextWorkingDay(today, calendar);
        if (working || openToday) i.LastDueLocalDate = today;
        i.NextDueLocalDate = next;
        i.EffectiveDueLocalDate = next;
        i.OpenOrderCount = await PmProgress.OpenOrdersAsync(db, i.Id, ct); // a pre-use cycle never has an order
        i.State = PmProgress.StateOf(i, p, today, r.GraceFor(p.Regulated), i.OpenOrderCount);
        await db.SaveChangesAsync(ct);
        return made;
    }

    /// <summary>The pre-use cycle of a day: INSERT ... ON CONFLICT ON CONSTRAINT uq_pm_cycle_instance_key DO NOTHING (key = the site-local date), no order; audited generated.</summary>
    private async Task<Guid?> InsertPreuseCycleAsync(PmSchedule p, PmInstance i, DateOnly day, string source, CancellationToken ct)
    {
        var id = Ids.New();
        if (!await InsertCycleAsync(id, p, i, day, day, null, false, false, PmCycleOutcomes.Open, source, null, [], PmTriggerKinds.Calendar, null, day, ct, generated: true))
        {
            return null;
        }

        await audit.WriteAsync(new AuditEntry(SchedulingEvents.CycleGenerated, SchedulingEntityTypes.PmCycle, id, null,
            new
            {
                pm_schedule_id = p.Id, pm_number = p.Number, instance_id = i.Id, asset_id = i.AssetId, cycle_key = PmShared.Key(day), due = day, trigger_kind = PmTriggerKinds.Calendar,
                kind = p.Kind, work_order_id = (Guid?)null, source, site_tz_id = i.SiteTzId, generated_local_date = day, preuse = true,
            }, null, SiteId: i.SiteId), ct);
        return id;
    }

    /// <summary>K88: Generate now on a pre-use instance makes today's cycle (no order) when today is a working day at the site, else 409.</summary>
    private async Task<GenerateNowResult> GeneratePreuseNowAsync(PmSchedule p, PmInstance i, CancellationToken ct)
    {
        var today = SiteDateMath.Today(clock, i.SiteTzId);
        if (!SiteDateMath.IsWorkingDay(today, await calendars.ForSiteAsync(i.SiteId, ct)))
        {
            throw new CodedException(409, SchedulingCodes.InvalidTransition, "Today is not a working day at this site, so no pre-use check is due.");
        }

        var made = await InsertPreuseCycleAsync(p, i, today, PmSources.Manual, ct);
        var cycle = made ?? await db.Set<PmCycle>().AsNoTracking().Where(x => x.InstanceId == i.Id && x.CycleKey == PmShared.Key(today)).Select(x => x.Id).SingleAsync(ct);
        return new GenerateNowResult(cycle, null, null, made is null, today);
    }

    // ================================================================================================ inspection sweep (IS9, K81)

    private async Task InspectionSweepAsync(IReadOnlyList<PmSchedule> active, Counters c, CancellationToken ct)
    {
        // IS9: the certificate expiry passed in the site zone (flag only, once; the record stays sealed). G4-A6: each item in its own savepoint
        // (an unresolvable site zone on one item is logged with its id and never stops the others)
        var certified = await db.Set<InspectionInstance>().AsNoTracking()
            .Where(x => InspectionValues.Certified.Contains(x.State) && x.CertificateExpiryLocalDate != null && x.ExpiredAt == null).Select(x => x.Id).ToListAsync(ct);
        foreach (var id in certified)
        {
            await InSavepointAsync(() => ExpireCertificateAsync(id, ct), $"inspection expiry of {id}", c, ct);
        }

        // K81: a pre-use day that passed without a submission is "Not done" (outcome missed); never back-filled, no order
        var preuse = active.Where(p => p.Kind == PmKinds.InspectionPreuse).Select(p => p.Id).ToList();
        if (preuse.Count == 0) return;
        var open = await (from cy in db.Set<PmCycle>().AsNoTracking()
                          where preuse.Contains(cy.PmScheduleId) && cy.Outcome == PmCycleOutcomes.Open && cy.WorkOrderId == null
                                && !db.Set<InspectionPreuseCheck>().Any(s => s.PmCycleId == cy.Id)
                          select cy.Id).ToListAsync(ct);
        var missed = 0;
        foreach (var id in open)
        {
            await InSavepointAsync(async () => { if (await MissPreuseDayAsync(id, ct)) missed++; }, $"pre-use day of cycle {id}", c, ct);
        }

        if (missed > 0) log.LogInformation("Inspection sweep: {Missed} pre-use day(s) recorded not done", missed);
    }

    private async Task ExpireCertificateAsync(Guid id, CancellationToken ct)
    {
        var x = await db.Set<InspectionInstance>().SingleAsync(r => r.Id == id, ct);
        if (x.ExpiredAt is not null || x.CertificateExpiryLocalDate!.Value >= SiteDateMath.Today(clock, x.SiteTzId)) return;
        x.ExpiredAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.InspectionExpired, InspectionValues.EntityType, x.Id, new { expired = false },
            new { number = x.Number, expired = true, certificate_expiry = x.CertificateExpiryLocalDate, asset_id = x.AssetId, location_id = x.LocationId, site_tz_id = x.SiteTzId },
            null, SiteId: x.SiteId), ct);
    }

    private async Task<bool> MissPreuseDayAsync(Guid id, CancellationToken ct)
    {
        var cy = await db.Set<PmCycle>().SingleAsync(r => r.Id == id, ct);
        if (cy.Outcome != PmCycleOutcomes.Open || cy.DueLocalDate >= SiteDateMath.Today(clock, cy.SiteTzId)) return false;
        cy.Outcome = PmCycleOutcomes.Missed;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.CycleMissed, SchedulingEntityTypes.PmCycle, cy.Id, null,
            new { pm_schedule_id = cy.PmScheduleId, instance_id = cy.InstanceId, cycle_key = cy.CycleKey, due = cy.DueLocalDate, outcome = PmCycleOutcomes.Missed, preuse = true },
            null), ct);
        return true;
    }

    // ================================================================================================ inspection events (K84)

    private sealed record InspectionEvent(List<Guid> Assets, Guid? PmScheduleId);

    /// <summary>The asset of an inspection audit row (an instance, or a pre-use submission) and the PM that made it (never re-triggered).</summary>
    private async Task<InspectionEvent?> InspectionEventAsync(Guid entityId, CancellationToken ct)
    {
        if (await db.Set<InspectionInstance>().AsNoTracking().Where(x => x.Id == entityId).Select(x => new { x.AssetId, x.PmScheduleId }).SingleOrDefaultAsync(ct) is { } x)
        {
            return new InspectionEvent(x.AssetId is { } a ? [a] : [], x.PmScheduleId);
        }

        if (await db.Set<InspectionPreuseCheck>().AsNoTracking().Where(s => s.Id == entityId).Select(s => new { s.AssetId, s.PmScheduleId }).SingleOrDefaultAsync(ct) is { } s)
        {
            return new InspectionEvent([s.AssetId], s.PmScheduleId);
        }

        return new InspectionEvent([], null);
    }
}
