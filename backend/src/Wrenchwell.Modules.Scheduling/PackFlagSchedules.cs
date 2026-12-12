using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>Run 14 R5 (spec 7, RR18): the scheduling events of the round's record effects.</summary>
public static class PmR5Events
{
    /// <summary>A PM instance ended by a record effect or a retire decision (reason restarted, released, closed_with_reason; history kept).</summary>
    public const string InstanceRetired = "scheduling.pminstance.retired";

    public static readonly string[] All = [InstanceRetired];
}

/// <summary>
/// Run 14 R5 (G1, G10; RR18; spec 3.1, 4): the instances of the active PMs whose pack_flag target is a flag, for one asset, written inline in the
/// signing transaction of the record whose effect set or cleared the flag. Activation is AT the date the effect names (the follow-up test date),
/// so a late start never starts the clock late; the hard maximum counts from it. Because one instance exists per PM and asset
/// (uq_pm_instance_asset, M047), a restart re-activates the same row from the later date: its end (reason restarted) and the new activation are
/// audited, the cycles it completed stay. Generic: no pack, flag or record type is named here.
/// </summary>
public sealed class PackFlagSchedules(AppDbContext db, IAuditWriter audit) : IPackFlagSchedules
{
    public const string Restarted = "restarted";

    private async Task<(Guid SiteId, string Zone, List<PmSchedule> Pms)?> ScopeAsync(Guid assetId, string flagCode, CancellationToken ct)
    {
        var loc = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => (Guid?)a.LocationId).SingleOrDefaultAsync(ct);
        if (loc is not { } l || await PmShared.SiteOfLocationAsync(db, l, ct) is not { } site) return null;
        var pms = await (from p in db.Set<PmSchedule>()
                         where p.State == PmStates.Active && db.Set<PmTarget>().Any(t => t.PmScheduleId == p.Id && t.RemovedAt == null && t.TargetType == PmTargetTypes.PackFlag
                                                                                          && t.PackFlagCode == flagCode && t.SiteId == site)
                         orderby p.Name
                         select p).AsNoTracking().ToListAsync(ct);
        return (site, await PmShared.ZoneAsync(db, site, ct), pms);
    }

    public async Task<IReadOnlyList<PackFlagInstanceChange>> ActivateAsync(Guid assetId, string flagCode, DateOnly activatedOn, Guid recordId, CancellationToken ct = default)
    {
        if (await ScopeAsync(assetId, flagCode, ct) is not { } scope) return [];
        var changes = new List<PackFlagInstanceChange>();
        foreach (var p in scope.Pms)
        {
            var rule = (await PmShared.RuleOfAsync(db, p, ct)).Rule;
            var due = PmShared.Dates(rule, new PmAnchorState(activatedOn, null, null));
            var i = await db.Set<PmInstance>().SingleOrDefaultAsync(x => x.PmScheduleId == p.Id && x.AssetId == assetId, ct);
            string change;
            if (i is null)
            {
                i = new PmInstance
                {
                    Id = Ids.New(), PmScheduleId = p.Id, AssetId = assetId, SiteId = scope.SiteId, SiteTzId = scope.Zone, State = PmInstanceStates.Waiting,
                    ActivatedLocalDate = activatedOn, NextDueLocalDate = due.Next, HardMaxDueLocalDate = due.Latest, EffectiveDueLocalDate = due.Effective,
                };
                db.Add(i);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceCreated, SchedulingEntityTypes.PmInstance, i.Id, null,
                    new
                    {
                        pm_schedule_id = p.Id, asset_id = assetId, site_id = scope.SiteId, site_tz_id = scope.Zone, next_due = due.Next, latest_allowed = due.Latest,
                        effective_due = due.Effective, activated_on = activatedOn, source_record_id = recordId,
                    }, SiteId: scope.SiteId), ct);
                change = "created";
            }
            else
            {
                var before = new
                {
                    state = i.State, activated_on = i.ActivatedLocalDate, next_due = i.NextDueLocalDate, latest_allowed = i.HardMaxDueLocalDate,
                    last_completion = i.LastCompletionLocalDate,
                };
                change = i.State == PmInstanceStates.Retired ? "reactivated" : Restarted;
                if (change == Restarted)
                {
                    // the live schedule ends (history kept: its cycles and this row's audit) before it starts again from the later date
                    await audit.WriteAsync(new AuditEntry(PmR5Events.InstanceRetired, SchedulingEntityTypes.PmInstance, i.Id, before,
                        new { state = PmInstanceStates.Retired, reason = Restarted, pm_schedule_id = p.Id, asset_id = assetId, source_record_id = recordId }, Restarted,
                        SiteId: i.SiteId), ct);
                }

                i.State = PmInstanceStates.Waiting;
                i.ActivatedLocalDate = activatedOn;
                i.LastCompletionLocalDate = null;
                i.LastCompletionAt = null;
                i.LastCompletionReading = null;
                i.LastDueLocalDate = null;
                i.NextDueLocalDate = due.Next;
                i.HardMaxDueLocalDate = due.Latest;
                i.EffectiveDueLocalDate = due.Effective;
                i.SuspendedAt = null;
                i.SiteId = scope.SiteId;
                i.SiteTzId = scope.Zone;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(SchedulingEvents.InstanceRebased, SchedulingEntityTypes.PmInstance, i.Id, before,
                    new
                    {
                        state = i.State, activated_on = activatedOn, next_due = due.Next, latest_allowed = due.Latest, effective_due = due.Effective, reason = change,
                        source_record_id = recordId,
                    }, change, SiteId: scope.SiteId), ct);
            }

            await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Scheduling.Contracts.FleetMaintenanceEvents.FlagTargetApplied, SchedulingEntityTypes.PmInstance, i.Id, null,
                new
                {
                    pm_schedule_id = p.Id, asset_id = assetId, site_id = scope.SiteId, pack_flag_code = flagCode, activated = activatedOn, activated_on = activatedOn,
                    latest_allowed = due.Latest, source_record_id = recordId, change,
                }, SiteId: scope.SiteId), ct);
            changes.Add(new PackFlagInstanceChange(i.Id, p.Id, change, activatedOn, due.Latest));
        }

        return changes;
    }

    public async Task<IReadOnlyList<PackFlagInstanceChange>> EndAsync(Guid assetId, string flagCode, string reason, Guid recordId, CancellationToken ct = default)
    {
        if (await ScopeAsync(assetId, flagCode, ct) is not { } scope) return [];
        var ids = scope.Pms.Select(p => p.Id).ToList();
        var changes = new List<PackFlagInstanceChange>();
        foreach (var i in await db.Set<PmInstance>().Where(x => ids.Contains(x.PmScheduleId) && x.AssetId == assetId && x.State != PmInstanceStates.Retired).ToListAsync(ct))
        {
            var before = new { state = i.State, next_due = i.NextDueLocalDate, latest_allowed = i.HardMaxDueLocalDate };
            i.State = PmInstanceStates.Retired;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(PmR5Events.InstanceRetired, SchedulingEntityTypes.PmInstance, i.Id, before,
                new { state = i.State, reason, pm_schedule_id = i.PmScheduleId, asset_id = assetId, source_record_id = recordId }, reason, SiteId: i.SiteId), ct);
            changes.Add(new PackFlagInstanceChange(i.Id, i.PmScheduleId, reason, null, null));
        }

        return changes;
    }

    public async Task<IReadOnlyList<PackFlagInstanceView>> LiveAsync(Guid assetId, string flagCode, CancellationToken ct = default)
    {
        if (await ScopeAsync(assetId, flagCode, ct) is not { } scope) return [];
        var names = scope.Pms.ToDictionary(p => p.Id, p => p.Name);
        var ids = names.Keys.ToList();
        return [.. (await db.Set<PmInstance>().AsNoTracking().Where(x => ids.Contains(x.PmScheduleId) && x.AssetId == assetId && x.State != PmInstanceStates.Retired)
                .OrderBy(x => x.CreatedAt).ToListAsync(ct))
            .Select(i => new PackFlagInstanceView(i.Id, i.PmScheduleId, names[i.PmScheduleId], i.State, i.ActivatedLocalDate, i.NextDueLocalDate, i.HardMaxDueLocalDate,
                i.LastCompletionLocalDate, i.SiteTzId))];
    }
}

/// <summary>
/// Run 14 R5 (G10, REF-50-AC3, spec 4): the instances of a new asset under the active class-target PMs whose pack definition names
/// activation_date_source: the one instance rule (PmShared.SyncInstancesAsync, idempotent per PM and asset) run for those PMs at the create,
/// so an ALD registered after its install date is due from the install date at once. Every other PM keeps its sweep-time membership.
/// </summary>
public sealed class ClassPmInstances(AppDbContext db, IClock clock, IAuditWriter audit) : Wrenchwell.Modules.Assets.Contracts.IClassPmInstances
{
    public async Task<int> EnsureForAssetAsync(Guid assetId, CancellationToken ct = default)
    {
        var classId = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => (Guid?)a.AssetClassId).SingleOrDefaultAsync(ct);
        if (classId is null) return 0;
        var pms = await (from p in db.Set<PmSchedule>().AsNoTracking()
                         where p.State == PmStates.Active && db.Set<PmTarget>().Any(t => t.PmScheduleId == p.Id && t.RemovedAt == null && t.TargetType == PmTargetTypes.AssetClass)
                         select p).ToListAsync(ct);
        var created = 0;
        foreach (var p in pms)
        {
            if (await PmShared.ActivationAttributeAsync(db, p, ct) is null) continue;
            created += await PmShared.SyncInstancesAsync(db, clock, audit, p, ct);
        }

        return created;
    }
}
