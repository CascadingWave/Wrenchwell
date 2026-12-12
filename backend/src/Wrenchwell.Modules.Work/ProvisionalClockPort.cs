using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using DS = Wrenchwell.Modules.Work.Contracts.DeadlineStatuses;
using PV = Wrenchwell.Modules.Work.Contracts.ProvisionalClockValues;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 14 R1 (REF-03, RR14, RC6; spec R1 2.3, 3.3, 4.3): the provisional clock port. Pack-neutral: the review template code comes from the
/// caller (pack content) and the pack of the template gates the start (IPackActivityGuard, FOR SHARE on the switch rows). Person-only for both
/// the start and the decision (D9, D30): rules, imports, sync, API keys and AI cannot open or decide a provisional clock. The start is
/// idempotent (one open task per template and subject, and the source reference): five calls give one task and one clock.
/// </summary>
public sealed class ProvisionalClockPort(AppDbContext db, ReviewTaskService reviews, DeadlineClocks clocks, IAuditWriter audit, IActorContext actor,
    IPackActivityGuard packs) : IProvisionalClockPort
{
    private const string ClockEntity = "Clock";

    public async Task<ProvisionalClockStart> StartAsync(ProvisionalClockStartRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        if (string.IsNullOrWhiteSpace(req.SourceRef) || req.SourceRef.Length > 200) throw new ValidationException("sourceRef", "Give the source reference (1 to 200 characters).");
        if (string.IsNullOrWhiteSpace(req.LikelyRuleSet) || req.LikelyRuleSet.Length > 100) throw new ValidationException("likelyRuleSet", "Name the likely rule set.");
        var assetExists = await db.Set<Asset>().AsNoTracking().AnyAsync(a => a.Id == req.ApplianceId, ct);
        var assetSite = assetExists ? await R5Reads.SiteOfAssetAsync(db, req.ApplianceId, ct) : null;
        var asset = assetSite is { } site ? new { Id = req.ApplianceId, SiteId = site } : throw new NotFoundException("Asset");
        var t = await db.Set<ReviewTaskTemplate>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == req.ReviewTemplateCode && x.Status == ReviewTemplateStates.Active, ct)
                ?? throw new NotFoundException("Review template");
        if (t.PackCode is { } packCode)
        {
            var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == packCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Review template");
            await packs.EnsureActiveAsync(packId, asset.SiteId, ct);
        }

        var subjectId = req.SubjectId ?? asset.Id;
        if (!t.SubjectKinds.Contains(req.SubjectKind)) throw new ValidationException("subjectKind", "The review template does not take this subject.");
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == asset.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
        // the clock starts at the start of the site-local day of StartedOn (day counting is the template's data: start day, end inclusive, roll)
        var startAt = SiteDateMath.StartOfLocalDay(req.StartedOn, zone);
        var (task, created) = await reviews.CreateProvisionalAsync(t, req.SubjectKind, subjectId, asset.SiteId, req.SourceRef.Trim(), startAt, ct);
        var clockId = task.ClockId ?? throw new InvalidOperationException("A provisional review task has a clock.");
        if (created)
        {
            await audit.WriteAsync(new AuditEntry(ProvisionalClockEvents.Started, WorkEntityTypes.Clock, clockId, null,
                new
                {
                    clock_id = clockId, review_task_id = task.Id, appliance_id = asset.Id, review_template_code = t.Code, clock_template_code = t.ClockTemplateCode,
                    source_ref = req.SourceRef.Trim(), likely_rule_set = req.LikelyRuleSet.Trim(), started_on = req.StartedOn, subject_kind = req.SubjectKind, subject_id = subjectId,
                }, null, SiteId: asset.SiteId), ct);
        }

        return new ProvisionalClockStart(clockId, task.Id, created);
    }

    public async Task<ProvisionalClockView> DecideAsync(Guid clockId, ProvisionalDecisionRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        var c = await db.Set<WorkOrderClock>().SingleOrDefaultAsync(x => x.Id == clockId && x.Provisional, ct) ?? throw new NotFoundException(ClockEntity);
        var decision = req.Decision?.Trim();
        var reason = req.Reason?.Trim();
        var errors = new Dictionary<string, string[]>();
        if (decision is not (PV.Convert or PV.Void)) errors["decision"] = ["Choose convert (keep the clock) or void (close it with a reason)."];
        if (reason is null || reason.Length is < PV.ReasonMin or > PV.ReasonMax) errors["reason"] = [$"Give a reason of {PV.ReasonMin} to {PV.ReasonMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (c.ProvisionalState != PV.Provisional)
            throw new CodedException(409, PV.AlreadyDecided, "This provisional clock was already decided.");

        var at = await DbClock.NowAsync(db, ct); // the time of record of the decision: the DB clock, same transaction
        var dueAtDecision = c.DueLocalDate;
        c.ProvisionalState = decision == PV.Convert ? PV.Converted : PV.Voided;
        c.ProvisionalDecidedBy = actor.ActorId;
        c.ProvisionalDecidedAt = at;
        c.ProvisionalDecisionReason = reason;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: "WW003" })
        {
            throw new CodedException(409, PV.AlreadyDecided, "This provisional clock was already decided.");
        }

        var task = await db.Set<ReviewTask>().AsNoTracking().Where(x => x.ClockId == c.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        if (decision == PV.Void)
        {
            await clocks.CloseSubjectClockAsync(c.Id, reason!, ct);
            if (task is { } taskId) await reviews.CloseForProvisionalVoidAsync(taskId, reason!, ct);
        }

        await audit.WriteAsync(new AuditEntry(ProvisionalClockEvents.Decided, WorkEntityTypes.Clock, c.Id, new { provisional_state = PV.Provisional },
            new { provisional_state = c.ProvisionalState, decision, decided_by = actor.ActorId, decided_at = at, due_local_date_at_decision = dueAtDecision, review_task_id = task },
            reason, SiteId: c.SiteId), ct);
        return (await ViewsAsync(db.Set<WorkOrderClock>().AsNoTracking().Where(x => x.Id == c.Id), ct))[0];
    }

    public async Task<IReadOnlyList<ProvisionalClockView>> ListOpenAsync(IReadOnlyCollection<Guid>? siteIds, CancellationToken ct = default)
    {
        var q = db.Set<WorkOrderClock>().AsNoTracking().Where(x => x.ProvisionalState == PV.Provisional);
        if (siteIds is not null) q = q.Where(x => x.SiteId != null && siteIds.Contains(x.SiteId.Value));
        return await ViewsAsync(q.OrderBy(x => x.StartedAt).ThenBy(x => x.Id).Take(500), ct);
    }

    public async Task<ProvisionalClockView?> GetAsync(Guid clockId, CancellationToken ct = default) =>
        (await ViewsAsync(db.Set<WorkOrderClock>().AsNoTracking().Where(x => x.Id == clockId && x.Provisional), ct)).FirstOrDefault();

    private async Task<List<ProvisionalClockView>> ViewsAsync(IQueryable<WorkOrderClock> q, CancellationToken ct)
    {
        var rows = await (from c in q
                          join t in db.Set<ClockTemplate>().AsNoTracking() on c.ClockTemplateId equals t.Id
                          join r in db.Set<ReviewTask>().AsNoTracking() on c.Id equals r.ClockId into rt
                          from r in rt.DefaultIfEmpty()
                          select new { c, t.Code, Task = (Guid?)r.Id, TaskKind = r.SubjectKind, TaskSubject = r.SubjectId }).ToListAsync(ct);
        return [.. rows.Select(x => new ProvisionalClockView(x.c.Id, x.Task, x.c.SiteId ?? Guid.Empty, x.TaskKind ?? x.c.SubjectKind, x.TaskSubject ?? x.c.SubjectId,
            x.c.ProvisionalState ?? PV.Provisional, x.Code, x.c.StartLocalDate, x.c.DueLocalDate, x.c.DeadlineStatus ?? DS.Running, x.c.StartEventRef,
            x.c.ProvisionalDecidedBy, x.c.ProvisionalDecidedAt, x.c.ProvisionalDecisionReason))];
    }
}
