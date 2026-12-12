using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using G = Wrenchwell.Modules.Work.Contracts.RequestTransitionGuards;
using S = Wrenchwell.Modules.Work.Contracts.RequestStatuses;
using T = Wrenchwell.Modules.Work.Contracts.RequestTransitions;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The staff actions on a request (Run 3 R3a: WRQ-06, WRQ-07, WRQ-09, WRQ-15; Functional Spec Requests v1 section 4.4 T5 to
/// T24, 8.2 to 8.4; contract F39, F42 to F44). Order of checks: 404 (scope), 422 (no row version), 412
/// row_version_conflict (with the current request), 403 (the guards' permissions at the request's site, or the requester's
/// own transition), 409 (the state table and the safety guards), then the inputs (422). Every change writes one status
/// history row (status transitions only), one audit event of the catalog and its notices in the request's transaction.
/// </summary>
public sealed class RequestTriageService(
    AppDbContext db,
    IAuditWriter audit,
    RequestGate gate,
    RequestService requests,
    RequestComments comments,
    RequestNotices notices,
    WorkOrderNotices orderNotices,
    IRetentionStamper stamper,
    IClock clock,
    ILogger<RequestTriageService> log)
{
    private const int ReasonMax = 1000;

    /// <summary>The record type whose spam policy purges a request (F44: a policy of work_request with trigger spam_marked).</summary>
    public const string RecordType = "work_request";

    public async Task<RequestView> ActAsync(Guid id, string action, RequestActionBody? body, CancellationToken ct = default)
    {
        if (!RequestActions.Transitions.TryGetValue(action, out var transition) || transition == T.Convert) throw new NotFoundException("Action");
        body ??= new RequestActionBody(null);
        var r = await gate.VisibleAsync(id, track: true, ct);
        if (body.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != r.RowVersion) throw await StaleAsync(r.Id, ct);

        if (transition == T.Withdraw)
        {
            if (!gate.IsOwner(r)) throw new ForbiddenException("Only the person who reported this can withdraw it.");
        }
        else if (!await gate.HasAllAsync(G.PermissionsFor(transition), r.SiteId, ct))
        {
            throw new ForbiddenException("You cannot take this step on this request.");
        }

        if (G.Refusal(transition, r.Status, r.SafetyFlag) is { } refusal) throw Refused(refusal, r);

        var me = gate.Me;
        var now = clock.UtcNow;
        var from = r.Status;
        string? reasonText = null;
        object extra = new { };
        switch (transition)
        {
            case T.StartReview:
                r.Status = S.InReview;
                break;

            case T.AskInformation:
            {
                var question = Clean(body.Question) ?? throw new ValidationException("question", "Write the question for the requester.");
                if (question.Length > RequestComments.BodyMax) throw new ValidationException("question", $"Keep the question to {RequestComments.BodyMax} characters.");
                var comment = await comments.AddAsync(r, question, CommentValues.RequesterVisible, CommentValues.KindInfoRequest, contactId: null, ct);
                r.Status = S.NeedsInformation;
                r.NeedsInfoSince = now;
                extra = new { comment_id = comment.Id };
                await FinishAsync(r, from, transition, null, extra, now, ct);
                await notices.RequesterAsync(r, RequestNotices.InfoNeeded, ContactMailKinds.InfoRequested, "info_requested",
                    new Dictionary<string, object?> { ["comment_id"] = comment.Id }, ct);
                return await requests.GetAsync(r.Id, ct);
            }

            case T.Decline:
            case T.ProposeDeclineSafety:
            {
                var (reason, text) = await DeclineReasonAsync(body, ct);
                if (transition == T.ProposeDeclineSafety)
                {
                    var eligible = await SecondReviewersAsync(r, me, ct);
                    if (eligible.Count == 0)
                    {
                        throw new CodedException(409, RequestCodes.SecondReviewerRequired,
                            "No second reviewer can confirm this decline. The request stays open and escalates.");
                    }

                    r.Status = S.PendingSecondReview;
                    r.DeclineProposedBy = me;
                    r.DeclinedReasonId = reason.Id;
                    r.DeclinedReasonText = text;
                    extra = new { reason_id = reason.Id, reason_code = reason.Code, reason_text = text, proposed_by = me };
                    await FinishAsync(r, from, transition, text ?? reason.Label, extra, now, ct);
                    await notices.NotifyAsync(RequestNotices.SafetyDeclineReview, eligible, r, ct);
                    return await requests.GetAsync(r.Id, ct);
                }

                r.Status = S.Declined;
                r.DeclinedReasonId = reason.Id;
                r.DeclinedReasonText = text;
                extra = new { reason_id = reason.Id, reason_code = reason.Code, reason_text = text };
                await FinishAsync(r, from, transition, text ?? reason.Label, extra, now, ct);
                await notices.RequesterAsync(r, RequestNotices.Declined, ContactMailKinds.Notice, "declined", null, ct);
                return await requests.GetAsync(r.Id, ct);
            }

            case T.ConfirmDeclineSafety:
            {
                if (!(await SecondReviewersAsync(r, r.DeclineProposedBy ?? Guid.Empty, ct, candidates: [me])).Contains(me))
                {
                    throw new CodedException(403, RequestCodes.SecondReviewerNotEligible, "A different reviewer, not the proposer or the requester, must confirm this decline.");
                }

                r.Status = S.Declined;
                extra = new { reason_id = r.DeclinedReasonId, reason_text = r.DeclinedReasonText, proposed_by = r.DeclineProposedBy };
                await FinishAsync(r, from, transition, r.DeclinedReasonText, extra, now, ct);
                await notices.RequesterAsync(r, RequestNotices.Declined, ContactMailKinds.Notice, "declined", null, ct);
                return await requests.GetAsync(r.Id, ct);
            }

            case T.RejectDeclineSafety:
                reasonText = Reason(body);
                if (!(await SecondReviewersAsync(r, r.DeclineProposedBy ?? Guid.Empty, ct, candidates: [me])).Contains(me))
                {
                    throw new CodedException(403, RequestCodes.SecondReviewerNotEligible, "A different reviewer, not the proposer or the requester, must decide on this decline.");
                }

                r.Status = S.InReview;
                extra = new { proposed_by = r.DeclineProposedBy, reason_id = r.DeclinedReasonId };
                r.DeclineProposedBy = null;
                r.DeclinedReasonId = null;
                r.DeclinedReasonText = null;
                break;

            case T.MarkDuplicate:
            {
                reasonText = Reason(body);
                var kind = Clean(body.TargetKind);
                if (kind is not ("request" or "work_order")) throw new ValidationException("targetKind", "Choose a request or a work order.");
                if (body.TargetId is not { } target) throw new ValidationException("targetId", "Choose the request or work order this duplicates.");
                if (kind == "request")
                {
                    if (target == r.Id) throw new CodedException(422, RequestCodes.DuplicateTargetInvalid, "A request cannot duplicate itself.");
                    var t = await db.Set<WorkRequest>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == target, ct);
                    if (t is null || !await gate.HasAsync("requests.view", t.SiteId, ct)) throw new CodedException(422, RequestCodes.DuplicateTargetInvalid, "Choose an open request you can see.");
                    if (S.Terminal.Contains(t.Status)) throw new CodedException(409, RequestCodes.DuplicateTargetInvalid, "The chosen request is closed. Choose an open request or work order.");
                    r.DuplicateOfRequestId = target;
                }
                else
                {
                    var w = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == target, ct);
                    if (w is null || !await gate.HasAsync("work_orders.view", w.SiteId, ct)) throw new CodedException(422, RequestCodes.DuplicateTargetInvalid, "Choose an open work order you can see.");
                    if (WorkOrderStatuses.IsSealed(w.Status)) throw new CodedException(409, RequestCodes.DuplicateTargetInvalid, "The chosen work order is closed. Choose an open one.");
                    r.DuplicateOfWorkOrderId = target;
                }

                r.Status = S.Duplicate;
                extra = new { target_kind = kind, target_id = target, reason = reasonText };
                await FinishAsync(r, from, transition, reasonText, extra, now, ct);
                await notices.RequesterAsync(r, RequestNotices.DuplicateNotice, ContactMailKinds.Notice, "duplicate", null, ct);
                return await requests.GetAsync(r.Id, ct);
            }

            case T.Unmerge:
                reasonText = Reason(body);
                extra = new { target_request_id = r.DuplicateOfRequestId, target_work_order_id = r.DuplicateOfWorkOrderId, reason = reasonText };
                r.DuplicateOfRequestId = null;
                r.DuplicateOfWorkOrderId = null;
                r.Status = S.New;
                break;

            case T.MarkSpam:
            case T.DiscardHeld:
                reasonText = Reason(body);
                r.Status = S.Spam;
                r.HeldReason = null;
                extra = new { reason = reasonText };
                await FinishAsync(r, from, transition, reasonText, extra, now, ct);
                // F44 / R-10: counted from the spam marking by the seeded spam policy; no notice to the submitter (T6, T17)
                await stamper.StampAsync(RecordType, r.Id, now, ct);
                return await requests.GetAsync(r.Id, ct);

            case T.RestoreSpam:
            {
                reasonText = Reason(body);
                r.Status = S.New;
                extra = new { reason = reasonText };
                await FinishAsync(r, from, transition, reasonText, extra, now, ct);
                // the spam stamp no longer applies: kept until a later marking (retain-until is never shortened, so it is never eligible)
                var stamps = await db.Set<RetentionStamp>().Where(s => s.RecordId == r.Id && s.Status != "purged").ToListAsync(ct);
                foreach (var s in stamps)
                {
                    s.RetainUntil = DateOnly.MaxValue;
                    if (s.Status == "eligible_kept") s.Status = "running";
                }

                await db.SaveChangesAsync(ct);
                // Run 6 CO-R6-4 CSE-27 #4: the retention change is audited in the same unit of work (retention and audit touching)
                if (stamps.Count > 0)
                    await audit.WriteAsync(new AuditEntry(RequestEvents.RetentionReleased, RequestEntityTypes.Request, r.Id, null,
                        new { stamps = stamps.Count, retain_until = DateOnly.MaxValue.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), cause = "spam_restored" },
                        null, SiteId: r.SiteId), ct); // CSE-R6-15 (K279): ids and counts only; the transition event keeps the reason
                return await requests.GetAsync(r.Id, ct);
            }

            case T.Withdraw:
            {
                // Run 7 CO-R7-15 CSE-24: an unacknowledged safety concern tells its reviewers; the audit states what was done
                r.Status = S.Withdrawn;
                await SaveAsync(r, from, transition, null, now, ct);
                var notified = await notices.SafetyWithdrawnAsync(r, ct);
                await audit.WriteAsync(new AuditEntry(RequestEvents.Withdrawn, RequestEntityTypes.Request, r.Id, new { status = from },
                    new
                    {
                        request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, status_from = from, status_to = r.Status, actor_kind = "user", details = extra,
                        safety_flag = r.SafetyFlag, safety_acknowledged = r.SafetyAckAt is not null, reviewers_notified = notified,
                    }, null, SiteId: r.SiteId), ct);
                log.LogInformation("Request {RequestId} {Transition}: {From} -> {To}", r.Id, transition, from, r.Status);
                return await requests.GetAsync(r.Id, ct);
            }

            case T.Reopen:
                reasonText = Reason(body);
                r.Status = S.InReview;
                extra = new { reason = reasonText, reason_id = r.DeclinedReasonId };
                r.DeclinedReasonId = null;
                r.DeclinedReasonText = null;
                r.DeclineProposedBy = null;
                await FinishAsync(r, from, transition, reasonText, extra, now, ct);
                await notices.RequesterAsync(r, RequestNotices.Progress, ContactMailKinds.Notice, "reopened", null, ct);
                return await requests.GetAsync(r.Id, ct);

            case T.AcknowledgeSafety:
                if (r.SafetyAckAt is not null) throw new CodedException(409, RequestCodes.SafetyAlreadyAcknowledged, "This safety concern is already acknowledged.");
                r.SafetyAckAt = now;
                r.SafetyAckBy = me;
                extra = new { escalated_level = r.SafetyEscalatedLevel };
                break;

            case T.UnflagSafety:
                reasonText = Reason(body);
                r.SafetyFlag = false;
                extra = new { reason = reasonText, safety_flag = false };
                break;

            case T.ReleaseHeld:
                r.Status = S.New;
                r.HeldReason = null;
                break;

            default:
                throw new NotFoundException("Action");
        }

        await FinishAsync(r, from, transition, reasonText, extra, now, ct);
        return await requests.GetAsync(r.Id, ct);
    }

    /// <summary>Saves the change, its history row (when the status moved) and the audit event of the transition.</summary>
    private async Task FinishAsync(WorkRequest r, string from, string transition, string? reason, object extra, DateTimeOffset now, CancellationToken ct)
    {
        await SaveAsync(r, from, transition, reason, now, ct);
        var ev = RequestStateTable.Rows.First(x => x.Transition == transition).Event;
        await audit.WriteAsync(new AuditEntry(ev, RequestEntityTypes.Request, r.Id, new { status = from },
            new { request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, status_from = from, status_to = r.Status, actor_kind = "user", details = extra },
            reason, SiteId: r.SiteId), ct);
        log.LogInformation("Request {RequestId} {Transition}: {From} -> {To}", r.Id, transition, from, r.Status);
    }

    /// <summary>Saves the change and its history row (when the status moved); a lost race answers 412 with the current request.</summary>
    private async Task SaveAsync(WorkRequest r, string from, string transition, string? reason, DateTimeOffset now, CancellationToken ct)
    {
        if (r.Status != from) db.Add(RequestRules.History(r.Id, from, r.Status, transition, "user", gate.Me, reason, now));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw await StaleAsync(r.Id, ct);
        }
    }

    /// <summary>412 row_version_conflict with the current request (its status in the message too).</summary>
    internal async Task<Exception> StaleAsync(Guid id, CancellationToken ct)
    {
        var current = await requests.GetAsync(id, ct);
        return new CodedException(412, RequestCodes.RowVersionConflict, $"Someone else changed this request; it is now {current.StatusLabel} ({current.Status}). Reload and try again.",
            new Dictionary<string, object?> { ["current"] = current });
    }

    private static CodedException Refused(string code, WorkRequest r) => code switch
    {
        RequestCodes.SpamNotAllowedSafety => new CodedException(409, code, "A safety concern cannot be marked as spam. A reviewer must remove the safety flag first, with a reason."),
        RequestCodes.SafetyNeedsSecondReview => new CodedException(409, code, "A safety concern is declined only by two reviewers: propose the decline instead."),
        RequestCodes.NotSafetyFlagged => new CodedException(409, code, "This request is not marked as a safety concern."),
        _ => new CodedException(409, code, $"This step is not possible while the request is {RequestStatusLabels.Staff(r.Status)}."),
    };

    private static string Reason(RequestActionBody body)
    {
        var reason = Clean(body.Reason) ?? throw new CodedException(422, RequestCodes.ReasonRequired, "Give the reason.",
            new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["reason"] = ["Give the reason."] } });
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        return reason;
    }

    /// <summary>A value of the "Request decline reason" list (not the work order list); other needs text.</summary>
    private async Task<(ConfigListValue Value, string? Text)> DeclineReasonAsync(RequestActionBody body, CancellationToken ct)
    {
        if (body.ReasonId is not { } reasonId) throw new CodedException(422, RequestCodes.DeclineReasonRequired, "Choose the reason for declining.");
        var normalized = RequestLists.DeclineReason.ToLowerInvariant();
        var value = await (from v in db.Set<ConfigListValue>()
                           join l in db.Set<ConfigList>() on v.ListId equals l.Id
                           where v.Id == reasonId && l.NameNormalized == normalized
                           select v).AsNoTracking().SingleOrDefaultAsync(ct);
        if (value is not { Active: true }) throw new CodedException(422, RequestCodes.DeclineReasonInvalid, "Choose a reason from the request decline reasons.");
        var text = Clean(body.Text);
        if (text is { Length: > ReasonMax }) throw new ValidationException("text", $"Keep the text to {ReasonMax} characters.");
        if (value.Code == RequestLists.OtherCode && text is null) throw new ValidationException("text", "Describe the reason.");
        return (value, text);
    }

    /// <summary>
    /// R-17: reviewers who may confirm or reject a proposed safety decline: users with requests.triage at the site and the
    /// fallback reviewers, without the proposer, the requester and the assignees of a linked work order (R3b carry-in: the
    /// order the request was converted to or marked a duplicate of, or any order created from it; live person assignees and the
    /// current members of assigned teams). <paramref name="candidates"/> limits the check to given users.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> SecondReviewersAsync(WorkRequest r, Guid proposer, CancellationToken ct, IReadOnlyList<Guid>? candidates = null)
    {
        var pool = candidates is not null
            ? candidates.ToList()
            : (await notices.UsersWithAsync("requests", "triage", r.SiteId, ct)).Concat(await notices.ReviewersAsync(r, "fallback", ct)).ToList();
        return G.EligibleSecondReviewers(pool, proposer, r.RequesterUserId, await LinkedOrderAssigneesAsync(r, ct));
    }

    private async Task<List<Guid>> LinkedOrderAssigneesAsync(WorkRequest r, CancellationToken ct)
    {
        var orders = await db.Set<WorkOrder>().AsNoTracking()
            .Where(w => w.Id == r.ConvertedWorkOrderId || w.Id == r.DuplicateOfWorkOrderId || w.RequestId == r.Id).Select(w => w.Id).ToListAsync(ct);
        if (orders.Count == 0) return [];
        var result = new List<Guid>();
        foreach (var order in orders) result.AddRange(await orderNotices.HoldersAsync(order, ct));
        return result;
    }

    internal static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
