using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Comment notices (FN-CMT-002; Run 3 R5b WOM-58, E4-COMMENTS; Comments spec 9; contract F79; ruling R-8), REUSE
/// <see cref="INotifier"/> in the caller's transaction. Types: comment_mentioned, comment_on_assigned, comment_requester_visible,
/// comment_requester_reply, comment_safety. Rules: internal comment text never reaches an email or an in-app preview (record,
/// author and link only); requester-visible text is cut to its first <see cref="CommentRules.RequesterExcerptMax"/> characters; the
/// author is never told of their own comment; one comment notice per record per person per comments.digest_window_minutes (the
/// first wins; later ones in the window are covered by it); mention notices of an author beyond comments.mention_rate_per_hour are
/// held (the comment still saves, the mention row keeps notified_at empty). Each mention notice is audited
/// comments.comment.mention_notified. The anonymous contact is told through the request's email outbox (daily cap and digest).
/// </summary>
public sealed class CommentNotices(AppDbContext db, INotifier notifier, RequestNotices requestNotices, RuleLookup rules, IClock clock, IAuditWriter audit,
    IActorContext actor, ILogger<CommentNotices> log)
{
    public const string Mentioned = "comment_mentioned";
    public const string OnAssigned = "comment_on_assigned";
    public const string RequesterVisible = "comment_requester_visible";
    public const string RequesterReply = "comment_requester_reply";
    public const string Safety = "comment_safety";
    private const string TypePrefix = "comment_";
    private const string ContactEvent = "comment";

    /// <summary>C1 / C7: everyone a new comment concerns, in priority order (mention, assignee, requester, reviewers of a reply, safety).</summary>
    internal async Task PostedAsync(CommentSubject s, Comment c, IReadOnlyList<CommentMention> mentions, CancellationToken ct)
    {
        var told = new HashSet<Guid> { actor.ActorId };
        if (c.AuthorUserId is { } author) told.Add(author);
        var ctx = await ContextAsync(s, c, ct);
        await MentionsAsync(ctx, mentions, told, ct);

        if (s.Order is { } w)
        {
            var assignees = await db.Set<WorkOrderAssignment>().AsNoTracking()
                .Where(a => a.WorkOrderId == w.Id && a.State == WorkOrderAssignmentValues.Active && a.AssigneeUserId != null)
                .Select(a => a.AssigneeUserId!.Value).Distinct().ToListAsync(ct);
            await SendAsync(ctx, OnAssigned, assignees, told, ct);
        }

        if (c.Visibility == CommentValues.RequesterVisible && c.Kind == CommentValues.KindComment) await RequesterAsync(ctx, told, ct);

        if (c.Kind == CommentValues.KindRequesterReply && ctx.Request is { } replied)
        {
            await SendAsync(ctx, RequesterReply, await ReplyReviewersAsync(replied, ct), told, ct);
        }

        if (s.SafetyFlagged && ctx.Request is { } flagged)
        {
            // the designated reviewers of the request's intake link (or of the site's links), else the fallback ones, else the holders
            // of requests.triage at the site (the R3b request_new_for_triage order)
            var reviewers = await requestNotices.ReviewersAsync(flagged, "designated", ct);
            if (reviewers.Count == 0) reviewers = await requestNotices.ReviewersAsync(flagged, "fallback", ct);
            if (reviewers.Count == 0) reviewers = await requestNotices.UsersWithAsync(Areas.Requests, Actions.Triage, flagged.SiteId, ct);
            await SendAsync(ctx, Safety, reviewers, told, ct);
        }
    }

    /// <summary>C2: the people a saved edit newly mentions (none is told twice; nobody is un-notified).</summary>
    internal async Task EditedAsync(CommentSubject s, Comment c, IReadOnlyList<CommentMention> added, CancellationToken ct)
    {
        if (added.Count == 0) return;
        var told = new HashSet<Guid> { actor.ActorId };
        await MentionsAsync(await ContextAsync(s, c, ct), added, told, ct);
    }

    /// <summary>C3: a comment that became requester-visible is sent to the requester (the author excepted).</summary>
    internal async Task MadeVisibleAsync(CommentSubject s, Comment c, CancellationToken ct)
    {
        var told = new HashSet<Guid> { actor.ActorId };
        if (c.AuthorUserId is { } author) told.Add(author);
        await RequesterAsync(await ContextAsync(s, c, ct), told, ct);
    }

    // ------------------------------------------------------------------------------------------------ recipients

    private sealed record Ctx(CommentSubject Subject, Comment Comment, WorkRequest? Request, Dictionary<string, string> Data, string VisibleExcerpt, DateTimeOffset Since);

    private async Task<Ctx> ContextAsync(CommentSubject s, Comment c, CancellationToken ct)
    {
        var request = s.Request;
        if (request is null && s.Order?.RequestId is { } rid) request = await db.Set<WorkRequest>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == rid, ct);
        var site = await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == s.SiteId).Select(n => n.Name).SingleOrDefaultAsync(ct) ?? string.Empty;
        var record = s.Order is { } w ? $"work order {w.Number}" : $"request {RequestReferenceCodes.Display(s.Request!.ReferenceCode)}";
        var author = c.AuthorKind == CommentValues.AuthorContact ? "The requester"
            : c.AuthorUserId is { } a ? await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == a).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? string.Empty : string.Empty;
        var visible = c.Visibility == CommentValues.RequesterVisible && c.Status == CommentValues.Posted ? CommentRules.Excerpt(c.Body) : string.Empty;
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["record"] = record, ["site"] = site, ["author"] = author, ["link"] = s.Link, ["safety"] = s.SafetyFlagged ? "Safety concern." : string.Empty,
        };
        var window = await rules.IntAsync(CommentThreadValues.RuleSet, "comments.digest_window_minutes", ct);
        return new Ctx(s, c, request, data, visible, clock.UtcNow.AddMinutes(-window));
    }

    private async Task MentionsAsync(Ctx ctx, IReadOnlyList<CommentMention> mentions, HashSet<Guid> told, CancellationToken ct)
    {
        if (mentions.Count == 0) return;
        var author = ctx.Comment.AuthorUserId ?? actor.ActorId;
        var rate = await rules.IntAsync(CommentThreadValues.RuleSet, "comments.mention_rate_per_hour", ct);
        var hourAgo = clock.UtcNow.AddHours(-1);
        var used = await (from m in db.Set<CommentMention>().AsNoTracking()
                          join c in db.Set<Comment>().AsNoTracking() on m.CommentId equals c.Id
                          where c.AuthorUserId == author && m.NotifiedAt != null && m.NotifiedAt > hourAgo
                          select m.Id).CountAsync(ct);
        var now = clock.UtcNow;
        foreach (var m in mentions)
        {
            if (told.Contains(m.UserId)) continue;
            if (used >= rate)
            {
                // WOM-58-AC4: held, not dropped: the mention row keeps notified_at empty
                log.LogWarning("Mention notice held for comment {CommentId}: the author's hourly mention limit is reached", ctx.Comment.Id);
                continue;
            }

            told.Add(m.UserId);
            if (await RecentlyToldAsync(m.UserId, ctx.Subject.Id, ctx.Since, ct)) continue; // the window's notice covers it (digest)
            await NotifyAsync(ctx, Mentioned, m.UserId, ct);
            used++;
            var tracked = await db.Set<CommentMention>().SingleAsync(x => x.Id == m.Id, ct);
            tracked.NotifiedAt = now;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(CommentEvents.MentionNotified, RequestEntityTypes.Comment, ctx.Comment.Id, null,
                new
                {
                    comment_id = ctx.Comment.Id, subject_type = ctx.Subject.Type, subject_id = ctx.Subject.Id, user_id = m.UserId, mention_kind = m.Kind,
                    source_role_id = m.SourceRoleId, actor_kind = "system",
                }, SiteId: ctx.Subject.SiteId), ct);
        }
    }

    private async Task RequesterAsync(Ctx ctx, HashSet<Guid> told, CancellationToken ct)
    {
        var people = new List<Guid>();
        if (ctx.Request?.RequesterUserId is { } ru) people.Add(ru); // an order's requester is reached through its request (spec 10 path 1)
        await SendAsync(ctx, RequesterVisible, people, told, ct);
        if (ctx.Request is { } r)
        {
            await requestNotices.QueueContactAsync(r, ContactMailKinds.Notice,
                new Dictionary<string, object?> { ["event"] = ContactEvent, ["comment_id"] = ctx.Comment.Id }, ct);
        }
    }

    /// <summary>spec 9: the reviewer who asked for information, else the request's reviewers, else the holders of requests.triage at its site.</summary>
    private async Task<List<Guid>> ReplyReviewersAsync(WorkRequest r, CancellationToken ct)
    {
        var asker = await db.Set<Comment>().AsNoTracking()
            .Where(c => c.SubjectType == CommentValues.SubjectRequest && c.SubjectId == r.Id && c.Kind == CommentValues.KindInfoRequest && c.AuthorUserId != null)
            .OrderByDescending(c => c.OccurredAt).Select(c => c.AuthorUserId).FirstOrDefaultAsync(ct);
        if (asker is { } a) return [a];
        var to = (await requestNotices.ReviewersAsync(r, "designated", ct)).Concat(await requestNotices.ReviewersAsync(r, "fallback", ct)).Distinct().ToList();
        return to.Count > 0 ? to : await requestNotices.UsersWithAsync(Areas.Requests, Actions.Triage, r.SiteId, ct);
    }

    private async Task SendAsync(Ctx ctx, string type, IEnumerable<Guid> recipients, HashSet<Guid> told, CancellationToken ct)
    {
        foreach (var user in recipients.Distinct().ToList())
        {
            if (user == Guid.Empty || user == SystemActor.Id || !told.Add(user)) continue;
            if (await RecentlyToldAsync(user, ctx.Subject.Id, ctx.Since, ct)) continue;
            await NotifyAsync(ctx, type, user, ct);
        }
    }

    private async Task NotifyAsync(Ctx ctx, string type, Guid user, CancellationToken ct)
    {
        var data = new Dictionary<string, string>(ctx.Data, StringComparer.Ordinal);
        // R-8: only requester-visible text may travel, and only in the types whose template carries it
        if (type is RequesterVisible or OnAssigned) data["excerpt"] = ctx.VisibleExcerpt;
        var (recordType, recordId) = (ctx.Subject.EntityType, ctx.Subject.Id);
        if (type == RequesterVisible && ctx.Request is { } r)
        {
            // the requester reaches the thread through their request (spec 10 path 1), never the work order
            data["record"] = $"request {RequestReferenceCodes.Display(r.ReferenceCode)}";
            data["link"] = $"/requests/{r.Id}";
            (recordType, recordId) = (RequestEntityTypes.Request, r.Id);
        }

        await notifier.NotifyAsync(new NotifyRequest(type, [user], data, recordType, recordId, $"{type}:{ctx.Comment.Id}"), ct);
    }

    /// <summary>Spec 9 rule 4: a comment notice about this record already went to this person inside the digest window.</summary>
    private Task<bool> RecentlyToldAsync(Guid user, Guid subject, DateTimeOffset since, CancellationToken ct) =>
        (from n in db.Set<Notification>().AsNoTracking()
         join t in db.Set<NotificationType>().AsNoTracking() on n.NotificationTypeId equals t.Id
         where n.RecipientUserId == user && n.SubjectRecordId == subject && t.Code.StartsWith(TypePrefix) && n.CreatedAt > since
         select n.Id).AnyAsync(ct);
}
