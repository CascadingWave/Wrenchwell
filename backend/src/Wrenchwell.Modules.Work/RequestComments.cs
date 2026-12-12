using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.RequestStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Comments on requests, the R3a subset of the Comments spec (contract F39, R-11, R-18), kept for the paths that add a comment
/// as part of another request change: the "Ask for information" question (info_request, requester-visible) and the anonymous
/// contact's reply on the status page (requester_reply, T9: back to In review, info_provided, the reviewer who asked is told).
/// Run 3 R5b: staff and signed-in requester posts go through <see cref="CommentService"/> (one comment service for requests and
/// work orders, F76); the request view lists the thread through <see cref="CommentViews"/> (the requester filter is in the query,
/// F78); first_shown_to_requester_at is stamped on first delivery, not at posting (spec 10); every comment here notifies through
/// <see cref="CommentNotices"/>. Every post is audited comments.comment.posted (no body in the payload).
/// </summary>
public sealed class RequestComments(AppDbContext db, IAuditWriter audit, RequestNotices notices, CommentViews views, CommentNotices commentNotices, IClock clock, IActorContext actor)
{
    public const int BodyMax = CommentRules.BodyMax;

    internal static string Body(string? text)
    {
        var body = RequestTriageService.Clean(text) ?? throw new ValidationException("body", "Write the comment.");
        if (body.Length > BodyMax) throw new ValidationException("body", $"Keep the comment to {BodyMax} characters.");
        return body;
    }

    /// <summary>Stores a comment on the request and audits it (the author is the acting person, or the contact when <paramref name="contactId"/> is given).</summary>
    internal async Task<Comment> AddAsync(WorkRequest r, string body, string visibility, string kind, Guid? contactId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var c = new Comment
        {
            Id = Ids.New(), SubjectType = CommentValues.SubjectRequest, SubjectId = r.Id, SiteId = r.SiteId,
            AuthorKind = contactId is null ? CommentValues.AuthorUser : CommentValues.AuthorContact, AuthorUserId = contactId is null ? actor.ActorId : null,
            AuthorContactId = contactId, Body = body, Visibility = visibility, Kind = kind, OccurredAt = now, RecordedAt = now,
        };
        db.Add(c);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CommentEvents.Posted, RequestEntityTypes.Comment, c.Id, null,
            new { comment_id = c.Id, subject_type = c.SubjectType, subject_id = r.Id, reference_code = r.ReferenceCode, visibility, kind, author_kind = c.AuthorKind },
            SiteId: r.SiteId), ct);
        await commentNotices.PostedAsync(await views.OfRequestAsync(r, ct), c, [], ct);
        return c;
    }

    /// <summary>T9: Needs information -> In review, info_provided (actor user or contact), the reviewer who asked is told.</summary>
    internal async Task ProvidedAsync(WorkRequest r, string actorKind, Guid? actorUser, Guid commentId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var from = r.Status;
        r.Status = S.InReview;
        r.NeedsInfoSince = null;
        db.Add(RequestRules.History(r.Id, from, r.Status, RequestTransitions.ProvideInformation, actorKind, actorUser, null, now));
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.InfoProvided, RequestEntityTypes.Request, r.Id, new { status = from },
            new { request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, status_from = from, status_to = r.Status, actor_kind = actorKind, comment_id = commentId },
            SiteId: r.SiteId), ct);
        var asker = await db.Set<Comment>().AsNoTracking()
            .Where(c => c.SubjectType == CommentValues.SubjectRequest && c.SubjectId == r.Id && c.Kind == CommentValues.KindInfoRequest && c.AuthorUserId != null)
            .OrderByDescending(c => c.OccurredAt).Select(c => c.AuthorUserId).FirstOrDefaultAsync(ct);
        if (asker is { } a) await notices.NotifyAsync(RequestNotices.InfoReply, [a], r, ct);
    }

    /// <summary>The comments of a request the caller may see: all (hidden ones as placeholders) for a reviewer; requester-visible posted ones for the requester.</summary>
    internal async Task<IReadOnlyList<CommentView>> ListAsync(WorkRequest r, bool staff, CancellationToken ct) =>
        await views.ListAsync(await views.OfRequestAsync(r, ct) with { Staff = staff }, ct);
}
