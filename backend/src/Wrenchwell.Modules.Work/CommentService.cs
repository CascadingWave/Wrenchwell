using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// One comment service for requests and work orders (Run 3 R5b: WOM-57, WOM-58, WOM-59, WOM-60, WOM-64, E4-COMMENTS, PEN-31 AC3;
/// Functional Spec Comments v1 sections 2-15; contract F76-F81; QA H1-H12 ruled at Gate 3). The state table C1-C7 is guarded by
/// <see cref="CommentRules"/>; every transition writes one comments.comment.* audit event in the same unit of work; every UPDATE
/// bumps row_version (the save interceptor) and a stale rowVersion answers 412 row_version_conflict. Site scope: a subject the
/// caller cannot see answers 404 like another organization's. Posting is idempotent by the client comment id (MOB-08). The edit
/// window, digest window, mention rate, mention cap, role expansion cap and body cap are rule data (rule set comments.thread).
/// No delete path exists: hide is the only removal (C4). A comment on a Closed order is posted after_seal and never touches the
/// order row, its row version, its signatures or the audit chain (C7, F80). Comment bodies are never logged.
/// </summary>
public sealed class CommentService(
    AppDbContext db,
    IAuditWriter audit,
    CommentViews views,
    CommentMentions mentions,
    CommentNotices notices,
    RequestComments requestComments,
    RuleLookup rules,
    IClock clock,
    IActorContext actor,
    IFileService files,
    IImageCleaner images,
    ILogger<CommentService> log)
{
    private const string Jpeg = "image/jpeg";
    private const string Png = "image/png";
    private const string StagedPrefix = "comment:";
    private static readonly string[] PhotoExtensions = [".jpg", ".jpeg", ".png"];
    private static readonly string[] RefusedExtensions = [".heic", ".heif", ".webp"];
    private static readonly string[] RefusedTypes = ["image/heic", "image/heif", "image/heic-sequence", "image/heif-sequence", "image/webp"];

    // ------------------------------------------------------------------------------------------------ reads

    /// <summary>GET /requests/{id}/comments and /work-orders/{id}/comments (H1).</summary>
    public async Task<CommentThreadView> ThreadAsync(string subjectType, Guid subjectId, CancellationToken ct = default)
    {
        var s = await views.SubjectAsync(subjectType, subjectId, track: false, ct);
        if (!await views.HasAsync(Actions.View, s, ct)) throw new ForbiddenException("You cannot read the comments of this record.");
        return await views.ThreadAsync(s, ct);
    }

    /// <summary>GET /comments/{id}/revisions (H7): comments.administer at the site or an auditor (audit.view).</summary>
    public async Task<IReadOnlyList<CommentRevisionView>> RevisionsAsync(Guid commentId, CancellationToken ct = default)
    {
        var (c, s) = await views.CommentAsync(commentId, track: false, ct);
        var administer = !s.RequesterView && await views.HasAsync(Actions.Administer, s, ct);
        if (s.RequesterView || !(administer || await views.AuditorAsync(s, ct)))
        {
            throw new ForbiddenException("Earlier versions are shown to comment administrators and auditors.");
        }

        // CSE-3 (F145): the earlier text of a hidden comment is shown to comments.administer only; auditors get the editor and time
        var textVisible = administer || c.Status != CommentValues.Hidden;
        var rows = await db.Set<CommentRevision>().AsNoTracking().Where(r => r.CommentId == c.Id).OrderBy(r => r.Version).ToListAsync(ct);
        var ids = rows.Select(r => r.EditedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. rows.Select(r => new CommentRevisionView(r.Version, textVisible ? r.PriorBody : null, r.EditedBy, names.GetValueOrDefault(r.EditedBy), r.EditedAt, textVisible))];
    }

    /// <summary>GET /comments/mention-candidates (H8, FN-CMT-001).</summary>
    public async Task<IReadOnlyList<MentionCandidate>> CandidatesAsync(string? subjectType, Guid? subjectId, string? q, CancellationToken ct = default)
    {
        if (!CommentSubjects.Supported(subjectType)) throw new CodedException(422, CommentRules.SubjectNotSupported, "Comments are not available on this kind of record.");
        var s = await views.SubjectAsync(subjectType, subjectId ?? Guid.Empty, track: false, ct);
        if (s.RequesterView || !await views.HasAsync(Actions.Create, s, ct)) throw new ForbiddenException("Requesters cannot mention people.");
        return await mentions.CandidatesAsync(s, q, ct);
    }

    // ------------------------------------------------------------------------------------------------ C1 / C7 post

    /// <summary>POST /requests/{id}/comments and /work-orders/{id}/comments (H2). Replayed = the same client id answered again.</summary>
    public async Task<(CommentView View, bool Replayed)> PostAsync(string subjectType, Guid subjectId, PostCommentRequest? req, CancellationToken ct = default)
    {
        var s = await views.SubjectAsync(subjectType, subjectId, track: subjectType == CommentValues.SubjectRequest, ct);
        if (!await views.CanPostAsync(s, ct)) throw new ForbiddenException("You cannot comment on this record.");
        var requesterPath = s.RequesterView;
        if (requesterPath && (req?.Mentions?.Count ?? 0) > 0) throw new ForbiddenException("Requesters cannot mention people.");

        var visibility = Visibility(req?.Visibility) ?? (requesterPath ? CommentValues.RequesterVisible : CommentValues.Internal);
        if (requesterPath && visibility == CommentValues.Internal) throw new ForbiddenException("Only staff add internal notes.");

        if (req?.Id is { } clientId && await db.Set<Comment>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == clientId, ct) is { } existing)
        {
            // MOB-08: the same id answers the original; the same id for something else is refused
            if (existing.SubjectType != s.Type || existing.SubjectId != s.Id || existing.AuthorUserId != actor.ActorId) throw new ConflictException("This comment id is already used.");
            // Run 8 K8-80b (spec 2.5, MOB-07 "no entry is lost"): the same client id with a DIFFERENT text is a different comment,
            // refused 422 so the app holds it for the person instead of the server answering the first text and dropping the second.
            // K8-82 b4: an edited comment keeps its POSTED text as revision 1 (EditAsync), so a retry compares with that text - the
            // original post replays; any other text (the edited one included) is refused.
            var posted = existing.EditCount == 0 ? existing.Body
                : await db.Set<CommentRevision>().AsNoTracking().Where(r => r.CommentId == existing.Id && r.Version == 1).Select(r => r.PriorBody).SingleOrDefaultAsync(ct);
            if (!string.Equals(posted, req.Body?.Trim(), StringComparison.Ordinal))
                throw new CodedException(422, "client_id_conflict", "This id was already used for a different comment.");
            log.LogInformation("Comment {CommentId} post replayed", existing.Id);
            return ((await views.ViewsAsync(s, [existing], ct))[0], true);
        }

        var id = req?.Id ?? Ids.New();
        if (id.Version != 7) throw new ValidationException("id", "The comment id must be a UUID version 7.");
        var body = await BodyAsync(req?.Body, ct);
        // the second confirm guards staff showing text to a requester; the requester's own words on their request need none
        if (!requesterPath && CommentRules.PostVisibilityRefusal(visibility, s.HasRequester, s.SafetyFlagged, req?.ConfirmSafety ?? false) is { } refusal) throw VisibilityRefused(refusal);
        var resolved = requesterPath ? [] : await mentions.ResolveAsync(s, req?.Mentions, ct);
        var fileIds = (req?.AttachmentIds ?? []).Distinct().ToList();
        if (fileIds.Count > 0) await EnsureStagedAsync(s, fileIds, ct);

        var now = clock.UtcNow;
        var reply = requesterPath && s.Request?.Status == RequestStatuses.NeedsInformation;
        var c = new Comment
        {
            Id = id, SubjectType = s.Type, SubjectId = s.Id, SiteId = s.SiteId, AuthorKind = CommentValues.AuthorUser, AuthorUserId = actor.ActorId, Body = body,
            Visibility = visibility, Kind = reply ? CommentValues.KindRequesterReply : CommentValues.KindComment, AfterSeal = s.Sealed, OccurredAt = now, RecordedAt = now,
            VisibilityChangedAt = null,
        };
        db.Add(c);
        var mentionRows = resolved.Select(m => new CommentMention
        {
            Id = Ids.New(), CommentId = c.Id, Kind = m.Kind, UserId = m.UserId, SourceRoleId = m.RoleId, ResolvedAt = now, AddedInEdit = 0,
        }).ToList();
        foreach (var m in mentionRows) db.Add(m);
        foreach (var f in fileIds) db.Add(new CommentAttachment { Id = Ids.New(), CommentId = c.Id, FileId = f });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CommentEvents.Posted, RequestEntityTypes.Comment, c.Id, null,
            new
            {
                comment_id = c.Id, subject_type = c.SubjectType, subject_id = c.SubjectId, visibility, kind = c.Kind, author_kind = c.AuthorKind, after_seal = c.AfterSeal,
                mentions = mentionRows.Count, attachments = fileIds, record_untouched = c.AfterSeal,
            }, SiteId: s.SiteId), ct);
        log.LogInformation("Comment {CommentId} posted on {SubjectType} {SubjectId} ({Visibility}, after seal {AfterSeal})", c.Id, c.SubjectType, c.SubjectId, visibility, c.AfterSeal);

        if (reply && s.Request is { } r) await requestComments.ProvidedAsync(r, "user", actor.ActorId, c.Id, ct);
        await notices.PostedAsync(s, c, mentionRows, ct);
        return ((await views.ViewsAsync(s, [c], ct))[0], false);
    }

    // ------------------------------------------------------------------------------------------------ C2 edit

    /// <summary>PUT /comments/{id} (H4): the author only, inside the edit window, not after seal, not hidden; the prior text is kept.</summary>
    public async Task<CommentView> EditAsync(Guid commentId, EditCommentRequest? req, CancellationToken ct = default)
    {
        var (c, s) = await views.CommentAsync(commentId, track: true, ct);
        var now = clock.UtcNow;
        var window = await views.EditWindowAsync(ct);
        switch (CommentRules.EditRefusal(actor.ActorId, c.AuthorUserId, c.Status, c.AfterSeal, c.OccurredAt, now, window))
        {
            case CommentRules.NotAuthor: throw new CodedException(403, CommentRules.NotAuthor, "Only the author can edit a comment. Moderators can hide it.");
            case CommentRules.Hidden: throw new CodedException(409, CommentRules.Hidden, "A hidden comment cannot be edited.");
            case CommentRules.SealedEdit: throw new CodedException(409, CommentRules.SealedEdit, "A comment on a closed record cannot be edited. Post a follow-up comment or add an addendum.");
            case CommentRules.EditWindowClosed: throw new CodedException(409, CommentRules.EditWindowClosed, $"Comments can be edited for {window} minutes after posting. Post a follow-up comment instead.");
        }

        if (!await views.HasAsync(Actions.Edit, s, ct)) throw new ForbiddenException("You cannot edit comments on this record.");
        var body = await BodyAsync(req?.Body, ct);
        if (req?.RowVersion is not { } rv) throw new ValidationException("rowVersion", "Send the comment's row version.");
        if (rv != c.RowVersion) throw Stale();
        if (s.RequesterView && (req.Mentions?.Count ?? 0) > 0) throw new ForbiddenException("Requesters cannot mention people.");
        var resolved = s.RequesterView ? [] : await mentions.ResolveAsync(s, req.Mentions, ct);

        var prior = c.Body;
        var version = c.EditCount + 1;
        db.Add(new CommentRevision { Id = Ids.New(), CommentId = c.Id, Version = version, PriorBody = prior, EditedBy = actor.ActorId, EditedAt = now });
        c.Body = body;
        c.EditCount = version;
        c.EditedAt = now;

        // mentions re-resolved when the edit sends its list: new people are added and told; people taken out are marked, never
        // un-notified (C2). An edit without a mentions list leaves the mentions as they are.
        var added = new List<CommentMention>();
        var removed = 0;
        if (req.Mentions is not null)
        {
            var current = await db.Set<CommentMention>().Where(m => m.CommentId == c.Id).ToListAsync(ct);
            var wanted = resolved.ToDictionary(m => m.UserId);
            foreach (var m in resolved.Where(m => current.All(x => x.UserId != m.UserId)))
            {
                var row = new CommentMention { Id = Ids.New(), CommentId = c.Id, Kind = m.Kind, UserId = m.UserId, SourceRoleId = m.RoleId, ResolvedAt = now, AddedInEdit = version };
                db.Add(row);
                added.Add(row);
            }

            foreach (var m in current.Where(m => m.RemovedAt == null && !wanted.ContainsKey(m.UserId)))
            {
                m.RemovedAt = now;
                m.RemovedInEdit = version;
                removed++;
            }
        }

        await db.SaveChangesAsync(ct);
        // CSE-3 (F145): the edit event carries the length and SHA-256 of each text, never the text (comment_revision keeps it under the hide rules)
        await audit.WriteAsync(new AuditEntry(CommentEvents.Edited, RequestEntityTypes.Comment, c.Id,
            new { body_length = prior.Length, body_sha256 = Sha256Hex(prior), edit_count = version - 1 },
            new
            {
                comment_id = c.Id, subject_type = c.SubjectType, subject_id = c.SubjectId, body_length = body.Length, body_sha256 = Sha256Hex(body), edit_count = version,
                mentions_added = added.Count, mentions_removed = removed,
            },
            SiteId: s.SiteId), ct);
        log.LogInformation("Comment {CommentId} edited (edit {EditCount})", c.Id, version);
        await notices.EditedAsync(s, c, added, ct);
        return (await views.ViewsAsync(s, [c], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ C3 visibility

    /// <summary>POST /comments/{id}/visibility (H5): internal -> requester only, by the author or comments.administer.</summary>
    public async Task<CommentView> VisibilityAsync(Guid commentId, CommentVisibilityRequest? req, CancellationToken ct = default)
    {
        var (c, s) = await views.CommentAsync(commentId, track: true, ct);
        var author = c.AuthorUserId is { } a && a == actor.ActorId;
        if (s.RequesterView || !(author || await views.HasAsync(Actions.Administer, s, ct)))
        {
            throw new CodedException(403, CommentRules.NotPermitted, "Only the author or a comment administrator can change who sees a comment.");
        }

        if (c.Status == CommentValues.Hidden) throw new CodedException(409, CommentRules.Hidden, "A hidden comment cannot change who sees it.");
        var requested = Visibility(req?.Visibility) ?? CommentValues.RequesterVisible;
        if (CommentRules.VisibilityRefusal(c.Visibility, requested, s.HasRequester, s.SafetyFlagged, req?.ConfirmSafety ?? false) is { } refusal) throw VisibilityRefused(refusal);
        if (req?.RowVersion is not { } rv) throw new ValidationException("rowVersion", "Send the comment's row version.");
        if (rv != c.RowVersion) throw Stale();

        var now = clock.UtcNow;
        c.Visibility = CommentValues.RequesterVisible;
        c.VisibilityChangedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CommentEvents.VisibilityChanged, RequestEntityTypes.Comment, c.Id, new { visibility = CommentValues.Internal },
            new { comment_id = c.Id, subject_type = c.SubjectType, subject_id = c.SubjectId, visibility = c.Visibility, safety_confirmed = s.SafetyFlagged }, SiteId: s.SiteId), ct);
        log.LogInformation("Comment {CommentId} made visible to the requester", c.Id);
        await notices.MadeVisibleAsync(s, c, ct);
        return (await views.ViewsAsync(s, [c], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ C4 / C5 hide and unhide

    /// <summary>POST /comments/{id}/hide (H6): comments.administer, or the author inside the window; a reason; the row and text stay.</summary>
    public async Task<CommentView> HideAsync(Guid commentId, CommentReasonRequest? req, CancellationToken ct = default)
    {
        var (c, s) = await views.CommentAsync(commentId, track: true, ct);
        var administer = !s.RequesterView && await views.HasAsync(Actions.Administer, s, ct);
        var author = !s.RequesterView && c.AuthorUserId is { } a && a == actor.ActorId;
        var inside = CommentRules.WithinWindow(c.OccurredAt, clock.UtcNow, await views.EditWindowAsync(ct));
        Guard(CommentRules.HideRefusal(administer, author, inside, c.Status, req?.Reason), "Only a comment administrator, or the author shortly after posting, can hide a comment.");
        if (req?.RowVersion is not { } rv) throw new ValidationException("rowVersion", "Send the comment's row version.");
        if (rv != c.RowVersion) throw Stale();

        var reason = req.Reason!.Trim();
        c.Status = CommentValues.Hidden;
        c.HiddenAt = clock.UtcNow;
        c.HiddenBy = actor.ActorId;
        c.HideReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CommentEvents.Hidden, RequestEntityTypes.Comment, c.Id, new { status = CommentValues.Posted },
            new { comment_id = c.Id, subject_type = c.SubjectType, subject_id = c.SubjectId, status = c.Status, visibility = c.Visibility, by_author = author && !administer }, reason,
            SiteId: s.SiteId), ct);
        log.LogInformation("Comment {CommentId} hidden", c.Id);
        return (await views.ViewsAsync(s, [c], ct))[0];
    }

    /// <summary>POST /comments/{id}/unhide (H6): comments.administer with a reason; the prior visibility comes back.</summary>
    public async Task<CommentView> UnhideAsync(Guid commentId, CommentReasonRequest? req, CancellationToken ct = default)
    {
        var (c, s) = await views.CommentAsync(commentId, track: true, ct);
        var administer = !s.RequesterView && await views.HasAsync(Actions.Administer, s, ct);
        Guard(CommentRules.UnhideRefusal(administer, c.Status, req?.Reason), "Only a comment administrator can unhide a comment.");
        if (req?.RowVersion is not { } rv) throw new ValidationException("rowVersion", "Send the comment's row version.");
        if (rv != c.RowVersion) throw Stale();

        var reason = req.Reason!.Trim();
        var prior = new { status = c.Status, hidden_at = c.HiddenAt, hidden_by = c.HiddenBy, hide_reason = c.HideReason };
        c.Status = CommentValues.Posted;
        c.HiddenAt = null;
        c.HiddenBy = null;
        c.HideReason = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CommentEvents.Unhidden, RequestEntityTypes.Comment, c.Id, prior,
            new { comment_id = c.Id, subject_type = c.SubjectType, subject_id = c.SubjectId, status = c.Status, visibility = c.Visibility }, reason, SiteId: s.SiteId), ct);
        log.LogInformation("Comment {CommentId} unhidden", c.Id);
        return (await views.ViewsAsync(s, [c], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ F81 staged files

    /// <summary>
    /// POST /comments/attachments (H3): a staged file of a comment about to be posted, through the file service. Photos are JPEG or
    /// PNG by content (metadata stripped, the sender's name not kept); HEIC and WebP are refused with the D6 message; other files take
    /// the file service's upload rules. The file is bound to the subject and the uploader until a post links it.
    /// </summary>
    public async Task<StagedCommentFile> StageAsync(string? subjectType, Guid? subjectId, FileUpload upload, CancellationToken ct = default)
    {
        if (!CommentSubjects.Supported(subjectType)) throw new CodedException(422, CommentRules.SubjectNotSupported, "Comments are not available on this kind of record.");
        var s = await views.SubjectAsync(subjectType, subjectId ?? Guid.Empty, track: false, ct);
        if (!await views.CanPostAsync(s, ct)) throw new ForbiddenException("You cannot comment on this record.");

        var limits = await files.UploadRulesAsync(ct);
        var bytes = await WorkOrderFileService.ReadAtMostAsync(upload.Content, limits.MaxBytes, ct) ?? throw new ValidationException("file", "This file is too large.");
        if (bytes.Length == 0) throw new ValidationException("file", "Choose a file.");
        var name = upload.FileName ?? string.Empty;
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var declared = (upload.ContentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (RefusedExtensions.Contains(extension) || RefusedTypes.Contains(declared) || WorkOrderFileService.IsHeicOrWebP(bytes))
        {
            throw new CodedException(422, ChecklistCodes.PhotoTypeRefused, ChecklistCodes.PhotoTypeMessage);
        }

        var bound = StagedPrefix + s.Type;
        StoredFile stored;
        var photo = declared.StartsWith("image/", StringComparison.Ordinal) || PhotoExtensions.Contains(extension);
        if (photo)
        {
            if (declared is not ("" or Jpeg or Png or "image/jpg" or "image/pjpeg") && !PhotoExtensions.Contains(extension))
            {
                throw new CodedException(422, ChecklistCodes.PhotoTypeRefused, ChecklistCodes.PhotoTypeMessage);
            }

            var cleaned = images.Clean(bytes) ?? throw new ValidationException("file", "This file is not a JPEG or PNG image: its content does not match its name or type.");
            stored = await files.StoreAsync(cleaned.ContentType == Png ? "photo.png" : "photo.jpg", cleaned.ContentType, cleaned.Content, bound, s.Id, ct);
        }
        else
        {
            stored = await files.StoreUploadAsync(new FileUpload(upload.FileName, upload.ContentType, new MemoryStream(bytes, false)), bound, s.Id, "file", ct);
        }

        log.LogInformation("Comment file {FileId} staged on {SubjectType} {SubjectId}", stored.Id, s.Type, s.Id);
        return new StagedCommentFile(stored.Id, stored.OriginalName, stored.ContentType, stored.SizeBytes, photo);
    }

    /// <summary>GET /comments/{id}/attachments/{attachmentId}/content: a file of a comment the caller may read; each download is audited.</summary>
    public async Task<CommentFileContent> DownloadAsync(Guid commentId, Guid attachmentId, CancellationToken ct = default)
    {
        var (c, s) = await views.CommentAsync(commentId, track: false, ct);
        if (!await views.HasAsync(Actions.View, s, ct)) throw new ForbiddenException("You cannot read the comments of this record.");
        if (!s.RequesterView && c.Visibility == CommentValues.Internal && !await views.HasAsync(Actions.ViewInternal, s, ct)) throw new NotFoundException("Attachment");
        // CSE-3 (F145): files of a hidden comment are for comments.administer only (the requester path never reaches a hidden comment)
        if (c.Status == CommentValues.Hidden && (s.RequesterView || !await views.HasAsync(Actions.Administer, s, ct))) throw new NotFoundException("Attachment");
        var link = await db.Set<CommentAttachment>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == attachmentId && a.CommentId == c.Id, ct) ?? throw new NotFoundException("Attachment");
        var file = await files.ReadAsync(link.FileId, ct) ?? throw new NotFoundException("Attachment");
        await audit.WriteAsync(new AuditEntry(CommentEvents.AttachmentDownloaded, RequestEntityTypes.Comment, c.Id, null,
            new { comment_id = c.Id, attachment_id = link.Id, file_id = link.FileId, size_bytes = file.File.SizeBytes }, SiteId: s.SiteId), ct);
        return new CommentFileContent(file.File.OriginalName, file.File.ContentType, file.Content);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>Staged files of this subject by this person, not yet linked to a comment; anything else is refused (422).</summary>
    private async Task EnsureStagedAsync(CommentSubject s, IReadOnlyList<Guid> fileIds, CancellationToken ct)
    {
        var bound = StagedPrefix + s.Type;
        var ok = await db.Set<FileObject>().AsNoTracking()
            .CountAsync(f => fileIds.Contains(f.Id) && f.AttachedToType == bound && f.AttachedToId == s.Id && f.CreatedBy == actor.ActorId, ct);
        var linked = await db.Set<CommentAttachment>().AsNoTracking().AnyAsync(a => fileIds.Contains(a.FileId), ct);
        if (ok != fileIds.Count || linked) throw new ValidationException("attachmentIds", "One or more files cannot be attached. Upload them again.");
    }

    private async Task<string> BodyAsync(string? text, CancellationToken ct)
    {
        var body = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (body is null) throw new ValidationException("body", "Write the comment."); // SF-30: the text is required
        var max = Math.Min(await rules.IntAsync(CommentThreadValues.RuleSet, "comments.body_max_chars", ct), CommentRules.BodyMax);
        if (body.Length > max) throw new ValidationException("body", $"Keep the comment to {max} characters.");
        return body;
    }

    private static string? Visibility(string? value)
    {
        var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
        return v switch
        {
            null => null,
            CommentValues.Internal => CommentValues.Internal,
            CommentValues.RequesterVisible or "requester_visible" => CommentValues.RequesterVisible,
            _ => throw new ValidationException("visibility", "Choose internal or requester."),
        };
    }

    private static CodedException VisibilityRefused(string code) => code switch
    {
        CommentRules.VisibilityRequiresRequester => new CodedException(422, code, "This record has no requester to show the comment to."),
        CommentRules.SafetyConfirmRequired => new CodedException(422, code, "This is a safety concern. Confirm that the requester may see this comment."),
        _ => new CodedException(409, code, "A comment visible to the requester cannot return to internal. Hide it instead."),
    };

    private static void Guard(string? refusal, string forbidden)
    {
        switch (refusal)
        {
            case null: return;
            case CommentRules.NotPermitted: throw new CodedException(403, refusal, forbidden);
            case CommentRules.ReasonRequired: throw new ValidationException("reason", "Give a reason.");
            case CommentRules.Hidden: throw new CodedException(409, refusal, "The comment is already hidden.");
            default: throw new CodedException(409, refusal, "The comment is not hidden.");
        }
    }

    private static CodedException Stale() =>
        new(412, RequestCodes.RowVersionConflict, "Someone else changed this comment. Reload and try again.");

    /// <summary>CSE-3 (F145): SHA-256 of the UTF-8 text, lower-case hex (the edit audit event's fingerprint of a body).</summary>
    internal static string Sha256Hex(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
}
