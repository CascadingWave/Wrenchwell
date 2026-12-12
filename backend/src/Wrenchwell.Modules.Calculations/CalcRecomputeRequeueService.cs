using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// Run 15 K (FX15-25, PD10, D4): POST /calculations/recompute-requests/{id}/requeue. A person holding calculations.administer puts a failed
/// recompute request back to pending (attempts 0, last error cleared) in one unit with calculations.recompute.requeued; the recompute job
/// takes it on its next pass as it takes any pending request. The request is found under the tenant filter and row-level security, then (for
/// a person) in the caller's calculation view sites (the listing's scope): an unknown, foreign or out-of-view id answers the same 404. A non-person actor
/// (rule, import, sync, AI, job, API key, service account) is refused 403 regulated_action_person_only with one
/// calculations.recompute.action_refused row written in its own unit (a refusal whose row cannot be written fails the call, PD10). A request
/// that is not failed answers 409 not_failed; the row lock serializes two requeues, so the second finds pending and is refused. No date or
/// clock decides anything here (the audit time is the database's).
/// </summary>
public sealed class CalcRecomputeRequeueService(
    AppDbContext db, IAuditWriter audit, IRefusalAudit refusals, CalcAccess access, IActorContext actor, IEnumerable<ICalcRecomputeSource>? recomputeSources = null)
{
    private const string Entity = "Recompute request";

    public async Task<CalcRecomputeRequestView> RequeueAsync(Guid id, CancellationToken ct = default)
    {
        var found = await db.Set<CalcRecomputeRequest>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        var site = await SiteOfAsync(found, ct);
        if (found.TriggerRunId is null && site is null) throw new NotFoundException(Entity); // a source the caller cannot see (the listing's rule)

        // the person-only refusal comes before the site scope: a key or service account holds no person's site grants, and its refusal is what
        // is recorded (the request exists in the caller's own organization; another organization's id never reaches here, RLS)
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteRequiredAsync(new AuditEntry(CalculationEvents.RecomputeActionRefused, CalculationEntityTypes.RecomputeRequest, id, null,
                new
                {
                    actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "requeue", subject_kind = CalculationEntityTypes.RecomputeRequest,
                    reason = "human_only", code = RegulatedActorGuard.Code,
                }, null, SiteId: site), ct);
            RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        }

        var sites = await access.ViewSitesAsync(ct);
        if (sites is not null && (site is null || !sites.Contains(site.Value))) throw new NotFoundException(Entity);

        // one requeue of a request at a time: a second waits here and then reads the state the first left (pending: 409 not_failed)
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.calc_recompute_request WHERE id = {id} FOR UPDATE", ct);
        var request = await db.Set<CalcRecomputeRequest>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity); // first tracked read: after the lock
        if (request.State != CalcRecomputeStates.Failed)
        {
            throw new CodedException(409, CalculationCodes.NotFailed, "Only a failed recompute request can be put back in the queue; this one is " + request.State + ".");
        }

        var attemptsBefore = request.Attempts;
        var lastErrorBefore = request.LastError;
        request.State = CalcRecomputeStates.Pending;
        request.Attempts = 0;
        request.LastError = null;
        request.DoneAt = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CalculationEvents.RecomputeRequeued, CalculationEntityTypes.RecomputeRequest, request.Id,
            new { state = CalcRecomputeStates.Failed, attempts = attemptsBefore, last_error = lastErrorBefore },
            new
            {
                state = CalcRecomputeStates.Pending, attempts = 0, attempts_before = attemptsBefore, request_id = request.Id, series_key = request.SeriesKey,
                trigger_run_id = request.TriggerRunId, actor_id = actor.ActorId,
            },
            null, SiteId: site), ct);
        return new CalcRecomputeRequestView(request.Id, request.TriggerRunId, request.SeriesKey, request.State, request.Attempts, request.CreatedAt, request.DoneAt)
        {
            SourceKind = request.SourceKind, SourceId = request.SourceId,
        };
    }

    /// <summary>The site of a request: its trigger run's, or (a request of a source, M256) the source's; the listing's rule.</summary>
    private async Task<Guid?> SiteOfAsync(CalcRecomputeRequest request, CancellationToken ct)
    {
        if (request.TriggerRunId is { } run) return await db.Set<CalcRun>().AsNoTracking().Where(r => r.Id == run).Select(r => r.SiteId).SingleOrDefaultAsync(ct);
        if (request.SourceId is { } sid && recomputeSources?.FirstOrDefault(s => s.SourceKind == request.SourceKind) is { } src) return await src.SiteOfAsync(sid, ct);
        return null;
    }
}
