using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The subject of a thread as the caller may reach it (Comments spec 2.1, 10, 11): a request (staff who see every request at its
/// site, or the requester on their own) or a work order (work_orders.view at its site). A subject the caller cannot see answers
/// not found exactly like another organization's.
/// </summary>
internal sealed record CommentSubject(
    string Type,
    Guid Id,
    Guid SiteId,
    bool HasRequester,
    bool SafetyFlagged,
    bool Sealed,
    bool Staff,
    bool Owner,
    WorkRequest? Request,
    WorkOrder? Order)
{
    public string EntityType => Type == CommentValues.SubjectRequest ? RequestEntityTypes.Request : "work_order";

    /// <summary>The signed-in requester's path (F78): only requester-visible, posted comments, filtered in the query.</summary>
    public bool RequesterView => !Staff;

    public string Link => Type == CommentValues.SubjectRequest ? $"/requests/{Id}" : $"/work-orders/{Id}";
}

/// <summary>
/// Reads of the comment thread (Run 3 R5b; F76, F78; Comments spec 4 "Order", 10, 13): subject resolution, the thread rows the
/// caller may see (the requester filter is part of the query, never a client-side hide), the first-delivery stamp on requester
/// paths, and the view of each comment with the actions the caller may take. Shared by <see cref="CommentService"/> and the
/// R3a request view (<see cref="RequestComments.ListAsync"/>).
/// </summary>
public sealed class CommentViews(AppDbContext db, WorkAccess access, RequestGate gate, RuleLookup rules, IClock clock, IAuditWriter audit)
{
    private const string WorkOrderEntity = "Work order";

    // ------------------------------------------------------------------------------------------------ subjects

    internal async Task<CommentSubject> SubjectAsync(string? type, Guid id, bool track, CancellationToken ct)
    {
        if (!CommentSubjects.Supported(type))
        {
            throw new CodedException(422, CommentRules.SubjectNotSupported, "Comments are not available on this kind of record.");
        }

        if (type == CommentValues.SubjectRequest)
        {
            var r = await gate.VisibleAsync(id, track, ct);
            return await OfRequestAsync(r, ct);
        }

        var q = track ? db.Set<WorkOrder>() : db.Set<WorkOrder>().AsNoTracking();
        var w = await q.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(WorkOrderEntity);
        await access.EnsureVisibleAsync(Areas.WorkOrders, w.SiteId, WorkOrderEntity, ct);
        // spec 3.2 item 2: an order has a requester through its request link or a requester contact (requester_user_id of a plain
        // order is the person who created it, not a requester to show comments to)
        return new CommentSubject(CommentValues.SubjectWorkOrder, w.Id, w.SiteId, w.RequestId is not null || w.RequesterContactId is not null, w.SafetyFlag, w.Status == WorkOrderStatuses.Closed, Staff: true, Owner: false, null, w);
    }

    /// <summary>A request the caller already reached through <see cref="RequestGate.VisibleAsync"/>.</summary>
    internal async Task<CommentSubject> OfRequestAsync(WorkRequest r, CancellationToken ct) =>
        new(CommentValues.SubjectRequest, r.Id, r.SiteId, HasRequester: true, r.SafetyFlag, Sealed: false, await gate.SeesAllAsync(r.SiteId, ct), gate.IsOwner(r), r, null);

    internal Task<bool> HasAsync(string action, CommentSubject s, CancellationToken ct) => access.HasForSiteAsync(Areas.Comments, action, s.SiteId, ct);

    /// <summary>Auditors read revisions (spec 7): audit.view at the subject's site.</summary>
    internal Task<bool> AuditorAsync(CommentSubject s, CancellationToken ct) => access.HasForSiteAsync(Areas.Audit, Actions.View, s.SiteId, ct);

    internal Task<int> EditWindowAsync(CancellationToken ct) => rules.IntAsync(CommentThreadValues.RuleSet, "comments.edit_window_minutes", ct);

    /// <summary>The comment (tracked when asked) and its subject as the caller may reach it; 404 for either.</summary>
    internal async Task<(Comment Comment, CommentSubject Subject)> CommentAsync(Guid commentId, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<Comment>() : db.Set<Comment>().AsNoTracking();
        var c = await q.SingleOrDefaultAsync(x => x.Id == commentId, ct) ?? throw new NotFoundException(RequestEntityTypes.Comment);
        var s = await SubjectAsync(c.SubjectType, c.SubjectId, track: false, ct);
        // the requester path never reaches an internal or hidden comment (no existence leak)
        if (s.RequesterView && (c.Visibility != CommentValues.RequesterVisible || c.Status != CommentValues.Posted)) throw new NotFoundException(RequestEntityTypes.Comment);
        return (c, s);
    }

    // ------------------------------------------------------------------------------------------------ thread

    /// <summary>GET thread: the rows the caller may see, oldest first, as views; requester paths are stamped on first delivery.</summary>
    internal async Task<CommentThreadView> ThreadAsync(CommentSubject s, CancellationToken ct)
    {
        var views = await ListAsync(s, ct);
        var canPost = await CanPostAsync(s, ct);
        var administer = !s.RequesterView && await HasAsync(Actions.Administer, s, ct);
        return new CommentThreadView(s.Type, s.Id, views, canPost, administer, s.HasRequester, s.SafetyFlagged, s.Sealed, s.RequesterView, await EditWindowAsync(ct));
    }

    internal async Task<bool> CanPostAsync(CommentSubject s, CancellationToken ct)
    {
        if (!await HasAsync(Actions.Create, s, ct)) return false;
        return s.Type == CommentValues.SubjectWorkOrder || s.Staff || s.Owner;
    }

    internal async Task<IReadOnlyList<CommentView>> ListAsync(CommentSubject s, CancellationToken ct)
    {
        List<Comment> rows;
        if (s.RequesterView)
        {
            // F78 / spec 10 path 1: visible and posted only, on the request and (converted) on its work order through the request link;
            // the conversion copies (origin_comment_id) are the request's own comments and are not listed twice
            var orderId = s.Request?.ConvertedWorkOrderId;
            rows = await db.Set<Comment>().AsNoTracking()
                .Where(c => c.Visibility == CommentValues.RequesterVisible && c.Status == CommentValues.Posted
                            && ((c.SubjectType == CommentValues.SubjectRequest && c.SubjectId == s.Id)
                                || (orderId != null && c.SubjectType == CommentValues.SubjectWorkOrder && c.SubjectId == orderId && c.OriginCommentId == null)))
                .OrderBy(c => c.OccurredAt).ThenBy(c => c.Id).ToListAsync(ct);
            await StampShownAsync(rows.Select(c => c.Id).ToList(), ct);
        }
        else
        {
            var q = db.Set<Comment>().AsNoTracking().Where(c => c.SubjectType == s.Type && c.SubjectId == s.Id);
            if (!await HasAsync(Actions.ViewInternal, s, ct)) q = q.Where(c => c.Visibility == CommentValues.RequesterVisible);
            rows = await q.OrderBy(c => c.OccurredAt).ThenBy(c => c.Id).ToListAsync(ct);
        }

        return await ViewsAsync(s, rows, ct);
    }

    /// <summary>Spec 10: first_shown_to_requester_at is stamped when a requester path first delivers the comment (never changes after).</summary>
    internal async Task StampShownAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return;
        var unseen = await db.Set<Comment>().Where(c => ids.Contains(c.Id) && c.FirstShownToRequesterAt == null && c.Visibility == CommentValues.RequesterVisible).ToListAsync(ct);
        if (unseen.Count == 0) return;
        var now = clock.UtcNow;
        foreach (var c in unseen) c.FirstShownToRequesterAt = now;
        await db.SaveChangesAsync(ct);
        // Run 6 CO-R6-4 CSE-27 #2: the stamp is evidence for the edit window; one audit row per comment, ids only (never the text)
        foreach (var c in unseen)
            await audit.WriteAsync(new AuditEntry(CommentEvents.FirstShown, RequestEntityTypes.Comment, c.Id, new { first_shown_to_requester_at = (DateTimeOffset?)null },
                new { subject_type = c.SubjectType, subject_id = c.SubjectId, first_shown_to_requester_at = now }, null, SiteId: c.SiteId), ct);
    }

    /// <summary>The views of comments of one subject (the caller's names, hidden placeholders and actions).</summary>
    internal async Task<IReadOnlyList<CommentView>> ViewsAsync(CommentSubject s, IReadOnlyList<Comment> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var me = gate.Me;
        var now = clock.UtcNow;
        var window = await EditWindowAsync(ct);
        var staff = !s.RequesterView;
        var administer = staff && await HasAsync(Actions.Administer, s, ct);
        var edit = await HasAsync(Actions.Edit, s, ct);
        var revisions = staff && (administer || await AuditorAsync(s, ct));
        var userIds = rows.SelectMany(c => new[] { c.AuthorUserId, c.HiddenBy }).Where(u => u is not null).Select(u => u!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var contactName = staff && s.Request?.ContactId is { } cid
            ? await db.Set<RequestContact>().AsNoTracking().Where(c => c.Id == cid).Select(c => c.ContactName).SingleOrDefaultAsync(ct)
            : null;
        var commentIds = rows.Select(c => c.Id).ToList();
        var files = await (from a in db.Set<CommentAttachment>().AsNoTracking()
                           join f in db.Set<FileObject>().AsNoTracking() on a.FileId equals f.Id
                           where commentIds.Contains(a.CommentId)
                           orderby a.CreatedAt, a.Id
                           select new { a.CommentId, a.Id, FileId = f.Id, f.OriginalName, f.ContentType, f.SizeBytes, a.Label, f.ScanStatus })
            .ToListAsync(ct);
        var byComment = files.GroupBy(x => x.CommentId).ToDictionary(g => g.Key, g => (IReadOnlyList<CommentAttachmentView>)[.. g.Select(x =>
        {
            // CSE-1 (F143): a held file has no preview and no download link; the server decides, the client renders from it
            var held = FileScan.IsHeld(x.ScanStatus);
            var photo = x.ContentType is "image/jpeg" or "image/png";
            return new CommentAttachmentView(x.Id, x.FileId, x.OriginalName, x.ContentType, x.SizeBytes, x.Label, photo,
                held ? null : "/api/v1/comments/" + x.CommentId + "/attachments/" + x.Id + "/content", held, photo && !held);
        })]);

        return [.. rows.Select(c =>
        {
            var hidden = c.Status == CommentValues.Hidden;
            var mine = c.AuthorUserId is { } a && a == me;
            var inside = CommentRules.WithinWindow(c.OccurredAt, now, window);
            string? name;
            if (staff) name = c.AuthorUserId is { } u ? names.GetValueOrDefault(u) : contactName ?? "Requester";
            else name = mine ? "You" : c.AuthorKind == CommentValues.AuthorContact ? "Requester" : "Maintenance team";
            var actions = new CommentActions(
                Edit: edit && mine && !hidden && !c.AfterSeal && inside,
                Hide: staff && !hidden && (administer || (mine && inside)),
                Unhide: staff && hidden && administer,
                MakeVisible: staff && !hidden && s.HasRequester && c.Visibility == CommentValues.Internal && (mine || administer) && c.SubjectId == s.Id,
                Revisions: revisions && c.EditCount > 0);
            // CSE-3 (F145): the text and the files of a hidden comment are for comments.administer only
            var visible = !hidden || administer;
            return new CommentView(c.Id, visible ? c.Body : null, c.Visibility, c.Kind, c.AuthorKind, name, c.OccurredAt, c.Status, c.EditCount, c.EditedAt,
                c.AfterSeal, hidden && staff && c.HiddenBy is { } hb ? names.GetValueOrDefault(hb) : null, staff ? c.HiddenAt : null, staff ? c.HideReason : null, c.RowVersion,
                visible ? byComment.GetValueOrDefault(c.Id) ?? [] : [], c.AfterSeal ? null : c.OccurredAt.AddMinutes(window), actions, c.SubjectType, c.SubjectId,
                TextVisible: visible, FilesVisible: visible);
        })];
    }
}
