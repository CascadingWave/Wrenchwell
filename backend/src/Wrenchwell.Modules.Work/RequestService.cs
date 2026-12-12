using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.RequestStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Signed-in and staff requests (Run 3 R2a: WRQ-01, T2 and T3, PEN-31 AC1; Functional Spec Requests v1 sections 2, 4 and 13;
/// contract F28, F31). Every write and its audit event share the request's one transaction. Visibility (spec 13): a caller
/// with requests.triage (or audit.view, the read-only auditor) sees every request at the sites where they hold requests.view;
/// anyone else sees only their own requests. Outside that the request answers 404 exactly like another organization's.
/// </summary>
public sealed class RequestService(
    AppDbContext db,
    IAuditWriter audit,
    WorkAccess access,
    IActorContext actor,
    IFileService files,
    IImageCleaner images,
    RuleLookup rules,
    IClock clock,
    RequestCategoryService categories,
    RequestRouter router,
    RequestComments comments,
    RequestNotices notices,
    RequestRecordConversion recordConversion,
    RequestGate gate,
    ILogger<RequestService> log,
    Wrenchwell.Modules.Access.Contracts.IPackRecordSubjectGate packRecords)
{
    private const string Entity = "Request";
    private const int DefaultPageSize = Paging.DefaultPageSize;

    private readonly RequestLocations locations = new(db);

    // ------------------------------------------------------------------------------------------------ reads

    /// <summary>Review fix (FX3-4): a replay compares what the request would store (the urgency raised to the category floor, the flag or the category's).</summary>
    private static bool SameStoredEffects(WorkRequest existing, string? urgency, bool safetyBox, (bool SetsSafetyFlag, string? UrgencyFloor) category) =>
        existing.SuggestedUrgency == (RequestUrgencyFloor.Apply(urgency, category.UrgencyFloor) ?? urgency) && existing.SafetyFlag == (safetyBox || category.SetsSafetyFlag);

    private async Task<(bool SetsSafetyFlag, string? UrgencyFloor)> CategoryEffectsAsync(Guid? categoryId, CancellationToken ct) =>
        categoryId is { } id
            ? await db.Set<RequestCategory>().AsNoTracking().Where(c => c.Id == id).Select(c => new ValueTuple<bool, string?>(c.SetsSafetyFlag, c.UrgencyFloor)).SingleOrDefaultAsync(ct)
            : (false, null);

    private async Task<bool> IsTriageAsync(Guid siteId, CancellationToken ct) => await access.HasForSiteAsync(Areas.Requests, Actions.Triage, siteId, ct);

    /// <summary>
    /// The triage queue and My requests in one list (spec 8.1; contract F35). A caller who sees every request in scope
    /// (requests.triage, or audit.view read-only) gets the requests of the chosen tab at the sites where they hold
    /// requests.view, Awaiting confirmation only when safety-flagged; anyone else (and <see cref="RequestQuery.Mine"/>) gets
    /// only their own requests of any status, whatever the tab. The Spam tab needs requests.spam or administer (403); the
    /// spam count is omitted without it. Safety-flagged requests are pinned on top, then oldest first. Counts per tab carry
    /// the same filters.
    /// </summary>
    public async Task<RequestPage> ListAsync(RequestQuery q, CancellationToken ct = default)
    {
        var (rows, tab, own, all, spamAllowed) = await ScopedAsync(q, ct);
        var byStatus = await rows.GroupBy(r => r.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int CountOf(string t) => byStatus.Where(x => RequestTabs.StatusesOf(t).Contains(x.Key)).Sum(x => x.Count);
        var counts = new RequestQueueCounts(CountOf(RequestTabs.NeedsTriage), CountOf(RequestTabs.Held), CountOf(RequestTabs.NeedsInformation), CountOf(RequestTabs.Closed),
            spamAllowed && !own ? CountOf(RequestTabs.Spam) : null);
        if (!own)
        {
            var statuses = RequestTabs.StatusesOf(tab);
            rows = rows.Where(r => statuses.Contains(r.Status));
        }

        var total = own ? byStatus.Sum(x => x.Count) : CountOf(tab);
        var max = await rules.IntAsync(RuleSets.Operational, "page.max_size", ct);
        var size = Math.Clamp(q.PageSize ?? DefaultPageSize, 1, Math.Max(max, 1));
        var page = Math.Max(q.Page ?? 1, 1);
        var list = await Ordered(rows).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new RequestPage(await ItemsAsync(list, all && !own, ct), total, page, size, counts, own ? null : tab);
    }

    /// <summary>
    /// Run 6 R3a (CO-R6-6): the list export's plan. Exactly the rows of <see cref="ListAsync"/> (every page) at <paramref name="exportSites"/>
    /// (null = every site): the count-only query first, then the items read in the list's order in bounded batches while the response streams
    /// (each batch's lookups are bounded by the batch).
    /// </summary>
    internal async Task<(int Count, IAsyncEnumerable<RequestListItem> Items)> ExportAsync(RequestQuery q, IReadOnlyCollection<Guid>? exportSites, int maxRows,
        CancellationToken ct)
    {
        var (rows, tab, own, all, _) = await ScopedAsync(q, ct);
        if (!own)
        {
            var statuses = RequestTabs.StatusesOf(tab);
            rows = rows.Where(r => statuses.Contains(r.Status));
        }

        if (exportSites is not null) rows = rows.Where(r => exportSites.Contains(r.SiteId));
        var count = await rows.CountAsync(ct);
        return (count, Batches(Ordered(rows), all && !own, maxRows, ct));
    }

    /// <summary>Run 7 CO-R7-2 (R4-2): the queue read as ONE ordered statement with LIMIT (ExportPlan.OneStatement), the lookups per slice.</summary>
    private async IAsyncEnumerable<RequestListItem> Batches(IQueryable<WorkRequest> ordered, bool staffLabels, int maxRows,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var batch in ExportPlan.OneStatement(ordered, maxRows, ct))
        {
            foreach (var item in await ItemsAsync([.. batch], staffLabels, ct)) yield return item;
        }
    }

    /// <summary>The queue's order: safety-flagged first, then oldest first (the id breaks ties).</summary>
    private static IQueryable<WorkRequest> Ordered(IQueryable<WorkRequest> rows) => rows.OrderByDescending(r => r.SafetyFlag).ThenBy(r => r.SubmittedAt).ThenBy(r => r.Id);

    /// <summary>The visible, filtered rows of a list query before the tab (shared by the list and its export).</summary>
    private async Task<(IQueryable<WorkRequest> Rows, string Tab, bool Own, bool All, bool SpamAllowed)> ScopedAsync(RequestQuery q, CancellationToken ct)
    {
        var tab = RequestTabs.Clean(q.Tab) ?? RequestTabs.NeedsTriage;
        if (!RequestTabs.All.Contains(tab, StringComparer.Ordinal)) throw new ValidationException("tab", "Choose needs_triage, held, needs_information, closed or spam.");
        var a = await access.AccessAsync(ct);
        // CSE-4 (F146): the queue keeps the rows at the sites where the caller sees every request, and only their own elsewhere
        var allSites = await gate.SeesAllSitesAsync(ct); // Gate 4 CR-9 (F162): the one rule, RequestGate
        var all = allSites is not { Count: 0 };
        var spamAllowed = a is null || a.Has(Areas.Requests, Actions.Spam) || a.Has(Areas.Requests, Actions.Administer);
        if (tab == RequestTabs.Spam && !spamAllowed) throw new ForbiddenException("You cannot see requests marked as spam.");
        var own = !all || q.Mine == true;

        var sites = await access.SitesAsync(Areas.Requests, Actions.View, ct);
        var me = actor.ActorId;
        var rows = db.Set<WorkRequest>().AsNoTracking();
        if (sites is not null) rows = rows.Where(r => sites.Contains(r.SiteId));
        if (own) rows = rows.Where(r => r.RequesterUserId == me);
        else if (allSites is null) rows = rows.Where(r => r.Status != S.AwaitingConfirmation || r.SafetyFlag || r.RequesterUserId == me); // spec 8.1
        else rows = rows.Where(r => (allSites.Contains(r.SiteId) && (r.Status != S.AwaitingConfirmation || r.SafetyFlag)) || r.RequesterUserId == me);
        rows = await FilterAsync(rows, q, ct);
        return (rows, tab, own, all, spamAllowed);
    }

    /// <summary>The filters of spec 8.1: site, location (and below), category, status, safety, source, my teams, reference code or text.</summary>
    private async Task<IQueryable<WorkRequest>> FilterAsync(IQueryable<WorkRequest> rows, RequestQuery q, CancellationToken ct)
    {
        if (q.SiteId is { } site) rows = rows.Where(r => r.SiteId == site);
        if (q.LocationId is { } loc) rows = rows.Where(r => db.Set<LocationClosure>().Any(c => c.AncestorId == loc && c.DescendantId == r.LocationId));
        if (q.CategoryId is { } cat) rows = rows.Where(r => r.CategoryId == cat);
        if (!string.IsNullOrWhiteSpace(q.Status))
        {
            var statuses = q.Status.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            rows = rows.Where(r => statuses.Contains(r.Status));
        }

        if (q.Safety is { } safety) rows = rows.Where(r => r.SafetyFlag == safety);
        if (RequestRules.Clean(q.Source) is { } source) rows = rows.Where(r => r.Source == source);
        if (q.MyTeams == true)
        {
            var me = actor.ActorId;
            var teams = await db.Set<TeamMember>().AsNoTracking().Where(m => m.UserId == me && m.LeftOn == null).Select(m => m.TeamId).ToListAsync(ct);
            rows = rows.Where(r => r.RoutedTeamId != null && teams.Contains(r.RoutedTeamId.Value));
        }

        if (RequestRules.Clean(q.Q) is { } term)
        {
            if (RequestReferenceCodes.TryParse(term, out var code))
            {
                rows = rows.Where(r => r.ReferenceCode == code);
            }
            else
            {
                var like = "%" + term.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal) + "%";
                rows = rows.Where(r => EF.Functions.ILike(r.Description, like, "\\"));
            }
        }

        return rows;
    }

    private async Task<List<RequestListItem>> ItemsAsync(List<WorkRequest> list, bool staffLabels, CancellationToken ct)
    {
        var info = await locations.InfoAsync(list.Select(r => r.LocationId), ct);
        var assetIds = list.Where(r => r.AssetId != null).Select(r => r.AssetId!.Value).Distinct().ToList();
        var assets = await db.Set<Asset>().AsNoTracking().Where(x => assetIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var categoryIds = list.Where(r => r.CategoryId != null).Select(r => r.CategoryId!.Value).Distinct().ToList();
        var categoryNames = await db.Set<RequestCategory>().AsNoTracking().Where(c => categoryIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var userIds = list.Where(r => r.RequesterUserId != null).Select(r => r.RequesterUserId!.Value).Distinct().ToList();
        var users = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var contactIds = list.Where(r => r.ContactId != null).Select(r => r.ContactId!.Value).Distinct().ToList();
        var contacts = await db.Set<RequestContact>().AsNoTracking().Where(c => contactIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.ContactName, ct);
        var teamIds = list.Where(r => r.RoutedTeamId != null).Select(r => r.RoutedTeamId!.Value).Distinct().ToList();
        var teams = await db.Set<Team>().AsNoTracking().Where(t => teamIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var now = clock.UtcNow;
        return [.. list.Select(r =>
        {
            var place = info.GetValueOrDefault(r.LocationId);
            var requester = r.ContactId is { } cid && contacts.TryGetValue(cid, out var contactName) ? contactName
                : r.RequesterUserId is { } uid ? users.GetValueOrDefault(uid) : null;
            return new RequestListItem(r.Id, RequestReferenceCodes.Display(r.ReferenceCode), r.Status, staffLabels ? RequestStatusLabels.Staff(r.Status) : RequestStatusLabels.Requester(r.Status),
                r.SubmittedAt, r.SiteId, r.LocationId, place?.Label ?? string.Empty, r.SafetyFlag, r.Source, r.Description, place?.SiteName ?? string.Empty,
                r.AssetId is { } aid ? assets.GetValueOrDefault(aid) : null, r.CategoryId, r.CategoryId is { } c ? categoryNames.GetValueOrDefault(c) : null, r.SuggestedUrgency,
                requester, AgeDays(r.SubmittedAt, now), r.RoutedTeamId, r.RoutedTeamId is { } t ? teams.GetValueOrDefault(t) : null);
        })];
    }

    private static int AgeDays(DateTimeOffset submitted, DateTimeOffset now) => Math.Max(0, (int)(now - submitted).TotalDays);

    public async Task<RequestView> GetAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await VisibleAsync(id, ct), ct);

    /// <summary>The request when the caller may see it (site scope, and own unless they see all); otherwise 404.</summary>
    private async Task<WorkRequest> VisibleAsync(Guid id, CancellationToken ct)
    {
        var r = await db.Set<WorkRequest>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (!await access.HasForSiteAsync(Areas.Requests, Actions.View, r.SiteId, ct)) throw new NotFoundException(Entity);
        if (r.RequesterUserId != actor.ActorId && !await gate.SeesAllAsync(r.SiteId, ct)) throw new NotFoundException(Entity);
        return r;
    }

    private async Task<RequestView> ViewAsync(WorkRequest r, CancellationToken ct)
    {
        var info = await locations.OneAsync(r.LocationId, ct);
        var triage = await IsTriageAsync(r.SiteId, ct);
        var staffLabels = triage || await gate.SeesAllAsync(r.SiteId, ct);
        var contact = r.ContactId is { } cid ? await db.Set<RequestContact>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == cid, ct) : null;
        var asset = r.AssetId is { } aid ? await db.Set<Asset>().AsNoTracking().Where(a => a.Id == aid).Select(a => a.Name).SingleOrDefaultAsync(ct) : null;
        var requester = r.RequesterUserId is { } uid ? await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == uid).Select(u => u.FullName).SingleOrDefaultAsync(ct) : null;
        var attachments = await AttachmentViewsAsync(r.Id, null, ct);
        RequestCategoryValues? category = null;
        if (r.CategoryId is { } catId && r.CategoryFormVersion is { } version)
        {
            var cat = await db.Set<RequestCategory>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == catId, ct);
            var fields = await categories.FieldsOfAsync(catId, version, ct);
            var values = JsonNode.Parse(string.IsNullOrWhiteSpace(r.CustomValues) ? "{}" : r.CustomValues) as JsonObject ?? new JsonObject();
            category = new RequestCategoryValues(catId, cat?.Name ?? string.Empty, cat?.Active ?? false, version, CategoryFields.Views(fields), values);
        }

        var team = r.RoutedTeamId is { } tid
            ? await db.Set<Team>().AsNoTracking().Where(t => t.Id == tid).Select(t => new RequestTeamRef(t.Id, t.Name, t.Status == "active")).SingleOrDefaultAsync(ct)
            : null;
        var history = await HistoryAsync(r, contact, ct);
        // R3a: comments (all for reviewers, requester-visible for the requester), the caller's actions, the work order and the decline
        var commentList = await comments.ListAsync(r, staffLabels, ct);
        var allowed = await AllowedActionsAsync(r, ct);
        RequestWorkOrderRef? order = null;
        if (r.ConvertedWorkOrderId is { } woId)
        {
            order = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == woId)
                .Select(w => new RequestWorkOrderRef(w.Id, w.Number, w.Status, w.Status)).SingleOrDefaultAsync(ct);
            if (order is not null)
            {
                var woLabel = await db.Set<WorkOrderStatusSetting>().AsNoTracking().Where(x => x.Status == order.Status).Select(x => x.Label).SingleOrDefaultAsync(ct);
                order = order with { StatusLabel = woLabel ?? order.Status };
            }
        }

        var declineLabel = r.DeclinedReasonId is { } dr ? await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == dr).Select(v => v.Label).SingleOrDefaultAsync(ct) : null;
        var ackBy = r.SafetyAckBy is { } ab ? await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == ab).Select(u => u.FullName).SingleOrDefaultAsync(ct) : null;
        var triageInfo = new RequestTriageInfo(r.DuplicateOfRequestId, r.DuplicateOfWorkOrderId, staffLabels ? r.DeclineProposedBy : null, r.SafetyAckAt,
            staffLabels ? ackBy : null, r.SafetyEscalatedLevel, r.NeedsInfoSince);
        var label = staffLabels ? RequestStatusLabels.Staff(r.Status) : RequestStatusLabels.Requester(r.Status, order?.Status);
        return new RequestView(r.Id, RequestReferenceCodes.Display(r.ReferenceCode), r.Status, staffLabels ? RequestStatusLabels.Staff(r.Status) : RequestStatusLabels.Requester(r.Status),
            r.Source, r.SiteId, info?.SiteName ?? string.Empty, r.LocationId, info?.Label ?? string.Empty, r.AssetId, asset, r.Description, r.SubmittedDescription,
            r.SuggestedUrgency, r.SafetyFlag, r.RequesterKind, r.RequesterUserId, requester, contact?.ContactName, triage ? contact?.ContactEmail : null,
            contact is null ? null : contact.EmailVerifiedAt is not null, r.HeldReason, r.SubmittedAt, r.UpdatedAt, attachments, r.RowVersion,
            category, team, r.RoutingReason, AgeDays(r.SubmittedAt, clock.UtcNow), history, commentList, allowed, r.ConvertedWorkOrderId, order,
            r.DeclinedReasonId, declineLabel, r.DeclinedReasonText, triageInfo) { StatusLabel = label, ConvertedIncidentId = await IncidentForAsync(r, staffLabels, ct) };
    }

    /// <summary>
    /// Run 12 R6 screens (SAF-67, F1006): the incident of a request converted to one, for a staff reader who sees it by the pack record detail rule
    /// (site view, the incident visibility rule; a hidden, out-of-site or unknown record reads as absent); null for the requester view and for
    /// every reader who does not see it.
    /// </summary>
    private async Task<Guid?> IncidentForAsync(WorkRequest r, bool staff, CancellationToken ct) =>
        staff && r.ConvertedPackRecordId is { } inc && (await packRecords.VisibleAsync([inc], ct)).Contains(inc) ? inc : null;

    /// <summary>
    /// The action routes (spec 16) the caller may take now (contract A2): the state table and safety guards allow it, the
    /// caller holds the guard permissions at the site (withdraw: the requester only), an acknowledged flag is not
    /// acknowledged again, and the proposer or requester never decides a proposed safety decline (R-17).
    /// </summary>
    private async Task<IReadOnlyList<string>> AllowedActionsAsync(WorkRequest r, CancellationToken ct)
    {
        var result = new List<string>();
        var me = actor.ActorId;
        var owner = actor.ActorKind == ActorKind.User && r.RequesterUserId == me;
        foreach (var (route, transition) in RequestActions.Transitions)
        {
            if (RequestTransitionGuards.Refusal(transition, r.Status, r.SafetyFlag) is not null) continue;
            if (transition == RequestTransitions.Withdraw)
            {
                if (owner) result.Add(route);
                continue;
            }

            if (transition == RequestTransitions.AcknowledgeSafety && r.SafetyAckAt is not null) continue;
            if (transition is RequestTransitions.ConfirmDeclineSafety or RequestTransitions.RejectDeclineSafety && (r.DeclineProposedBy == me || r.RequesterUserId == me)) continue;
            var ok = true;
            foreach (var p in RequestTransitionGuards.PermissionsFor(transition))
            {
                var dot = p.IndexOf('.', StringComparison.Ordinal);
                if (!await access.HasForSiteAsync(p[..dot], p[(dot + 1)..], r.SiteId, ct)) { ok = false; break; }
            }

            if (ok) result.Add(route);
        }

        return result;
    }

    /// <summary>The status history, oldest first, with the actor's name (a person, the contact or the system; F36 History tab).</summary>
    private async Task<IReadOnlyList<RequestHistoryEntry>> HistoryAsync(WorkRequest r, RequestContact? contact, CancellationToken ct)
    {
        var rows = await db.Set<RequestStatusHistory>().AsNoTracking().Where(h => h.RequestId == r.Id).OrderBy(h => h.RecordedAt).ThenBy(h => h.Id).ToListAsync(ct);
        var userIds = rows.Where(h => h.ActorUserId != null).Select(h => h.ActorUserId!.Value).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. rows.Select(h => new RequestHistoryEntry(h.FromStatus, h.ToStatus, h.Transition, h.ActorKind,
            h.ActorUserId is { } u ? names.GetValueOrDefault(u) : h.ActorKind == "contact" ? contact?.ContactName ?? "Requester" : "System", h.OccurredAt, h.Reason))];
    }

    /// <summary>
    /// A stored attachment of a visible request, by attachment id or file id. Held files (scan_status not clean, F26) are not
    /// served: 404, exactly like an unknown id, and nothing is audited. Run 7 CO-R7-15 I-5: a served file is audited
    /// requests.attachment.downloaded (request, attachment and file ids, size and site; never the file name), like its
    /// siblings (comment files, work order files).
    /// </summary>
    public async Task<(StoredFile File, byte[] Content)> AttachmentAsync(Guid requestId, Guid attachmentId, CancellationToken ct = default)
    {
        var r = await VisibleAsync(requestId, ct);
        var a = await (from x in db.Set<RequestAttachment>().AsNoTracking()
                       join f in db.Set<FileObject>().AsNoTracking() on x.FileId equals f.Id
                       where x.RequestId == r.Id && (x.Id == attachmentId || x.FileId == attachmentId)
                       select new { x.Id, x.FileId, f.ScanStatus }).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Attachment");
        if (FileScan.IsHeld(a.ScanStatus)) throw new NotFoundException("Attachment"); // K8-95: the house rule (FileService refuses held bytes too)
        var file = await files.ReadAsync(a.FileId, ct) ?? throw new NotFoundException("Attachment");
        await audit.WriteAsync(new AuditEntry(RequestEvents.AttachmentDownloaded, RequestEntityTypes.Attachment, a.Id, null,
            new { request_id = r.Id, attachment_id = a.Id, file_id = a.FileId, size_bytes = file.File.SizeBytes, site_id = r.SiteId }, SiteId: r.SiteId), ct);
        return file;
    }

    /// <summary>The request's own photos (not those linked to a work order), by ordinal; one row when <paramref name="only"/> is given.</summary>
    /// K8-95: held follows the house rule FileScan.IsHeld (pending_scan or infected - the same rule FileService applies to every
    /// served byte); a staff photo is stored not_scanned and is viewable, as on a work order (K8-92 (6)); an intake file is never
    /// not_scanned (an anonymous file needs a configured scanner), so it stays held until its verdict. Photo mirrors the work-order view.
    private async Task<List<RequestAttachmentView>> AttachmentViewsAsync(Guid requestId, Guid? only, CancellationToken ct)
    {
        var rows = await (from a in db.Set<RequestAttachment>().AsNoTracking()
                          join f in db.Set<FileObject>().AsNoTracking() on a.FileId equals f.Id
                          where a.RequestId == requestId && a.LinkedWorkOrderId == null && (only == null || a.Id == only)
                          orderby a.Ordinal
                          select new { a.Id, a.FileId, a.Ordinal, a.SniffedType, a.SizeBytes, f.ScanStatus }).ToListAsync(ct);
        return [.. rows.Select(r => new RequestAttachmentView(r.Id, r.FileId, r.Ordinal, r.SniffedType, r.SizeBytes, r.ScanStatus,
            FileScan.IsHeld(r.ScanStatus), r.SniffedType is "image/jpeg" or "image/png"))];
    }

    /// <summary>Run 8 W3b (K8-92 (2)): GET /requests/{id}/attachments - the photos of a visible request (the same rows as the detail).</summary>
    public async Task<IReadOnlyList<RequestAttachmentView>> ListAttachmentsAsync(Guid requestId, CancellationToken ct = default) =>
        await AttachmentViewsAsync((await VisibleAsync(requestId, ct)).Id, null, ct);

    /// <summary>
    /// Run 8 W3b (K8-91 item 6, K8-92; MR8-19-AC1; MR8-10): a staff photo on a request. Scope: the request at a site where the caller holds
    /// requests.view (otherwise 404, like another organization's); permission: its author (created_by or the requesting user) or a holder of
    /// requests.edit at its site (otherwise 403). JPEG or PNG only (HEIC/WebP 422 photo_type_refused, anything else 422), at most the file
    /// service's MaxBytes (file.max_bytes, the rule the work-order route reads), metadata stripped by the image cleaner and the sender's file
    /// name not kept - the work-order photo rules, shared with <see cref="WorkOrderFileService"/>. Stored as the public intake stores a
    /// submitted photo (app.file_object attached to the request, app.request_attachment with the next ordinal), added_by_kind user, with the
    /// staff scan state (not_scanned; the public intake keeps its hold, K8-92 (6)). A client file id (UUIDv7) replays: the same id on this
    /// request answers the original (Replayed), on another request 422 client_id_conflict. A closed, converted or rejected request answers
    /// 409 request_closed (K8-92 (3)); a replay of a photo stored before still answers the original. Audited requests.attachment.added.
    /// </summary>
    public async Task<(RequestAttachmentView View, bool Replayed)> AttachAsync(Guid requestId, FileUpload upload, Guid? clientFileId = null, CancellationToken ct = default)
    {
        ClientIds.EnsureV7(clientFileId);
        var r = await db.Set<WorkRequest>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == requestId, ct) ?? throw new NotFoundException(Entity);
        if (!await access.HasForSiteAsync(Areas.Requests, Actions.View, r.SiteId, ct)) throw new NotFoundException(Entity);
        var me = actor.ActorId;
        var author = actor.ActorKind == ActorKind.User && (r.CreatedBy == me || r.RequesterUserId == me);
        if (!author && !await access.HasForSiteAsync(Areas.Requests, Actions.Edit, r.SiteId, ct))
        {
            throw new ForbiddenException("You cannot add photos to this request.");
        }

        // MR8-10 (G10): a retried upload with the same client file id answers the original attachment (uq_file_object_client_id)
        if (clientFileId is { } cid && await db.Set<FileObject>().AsNoTracking().SingleOrDefaultAsync(f => f.ClientFileId == cid, ct) is { } prior)
        {
            var original = await db.Set<RequestAttachment>().AsNoTracking()
                               .SingleOrDefaultAsync(a => a.FileId == prior.Id && a.RequestId == r.Id && a.LinkedWorkOrderId == null, ct)
                           ?? throw ClientIds.Conflict("photo");
            return ((await AttachmentViewsAsync(r.Id, original.Id, ct))[0], true);
        }

        if (!S.Open.Contains(r.Status))
        {
            throw new CodedException(409, RequestCodes.RequestClosed, "This request is closed, so it takes no more photos.");
        }

        var max = (await files.UploadRulesAsync(ct)).MaxBytes;
        var bytes = await WorkOrderFileService.ReadAtMostAsync(upload.Content, max, ct) ?? throw new ValidationException("file", "This photo is too large.");
        if (bytes.Length == 0) throw new ValidationException("file", "Choose a photo.");
        if (WorkOrderFileService.IsRefusedPhotoType(upload.FileName, upload.ContentType, bytes))
        {
            throw new CodedException(422, ChecklistCodes.PhotoTypeRefused, ChecklistCodes.PhotoTypeMessage);
        }

        var cleaned = images.Clean(bytes) ?? throw new ValidationException("file", "Photos must be JPEG or PNG: this file's content is not a JPEG or PNG image.");

        // two photos of one request at once take ordinals one after the other (a transaction lock, released at commit)
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"requests.attachments:" + r.Id}, 0))", ct);
        var name = cleaned.ContentType == "image/png" ? "photo.png" : "photo.jpg"; // the sender's file name is never kept
        var stored = await files.StoreAsync(name, cleaned.ContentType, cleaned.Content, RequestEntityTypes.Request, r.Id, ct);
        if (clientFileId is { } cfid)
        {
            var row = await db.Set<FileObject>().SingleAsync(f => f.Id == stored.Id, ct);
            row.ClientFileId = cfid;
        }

        var ordinal = (await db.Set<RequestAttachment>().AsNoTracking().Where(a => a.RequestId == r.Id && a.LinkedWorkOrderId == null)
            .MaxAsync(a => (int?)a.Ordinal, ct) ?? 0) + 1;
        var link = new RequestAttachment
        {
            Id = Ids.New(), RequestId = r.Id, FileId = stored.Id, SniffedType = cleaned.ContentType, SizeBytes = stored.SizeBytes, Ordinal = ordinal,
            AddedByKind = "user", AddedByUserId = me, ExifStripped = true,
        };
        db.Add(link);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && clientFileId is not null)
        {
            throw ClientIds.Conflict("photo"); // the same client file id arrived twice at once
        }

        await audit.WriteAsync(new AuditEntry(RequestEvents.AttachmentAdded, RequestEntityTypes.Attachment, link.Id, null,
            new
            {
                request_id = r.Id, attachment_id = link.Id, file_id = stored.Id, ordinal, sniffed_type = cleaned.ContentType, size_bytes = stored.SizeBytes,
                exif_stripped = true, added_by_kind = "user", site_id = r.SiteId,
            }, SiteId: r.SiteId), ct);
        log.LogInformation("Photo {FileId} added to request {RequestId} as attachment {AttachmentId}", stored.Id, r.Id, link.Id);
        return ((await AttachmentViewsAsync(r.Id, link.Id, ct))[0], false);
    }

    // ------------------------------------------------------------------------------------------------ T2 / T3 submit

    /// <summary>
    /// T2 (signed in) or T3 (staff-entered, when <see cref="CreateRequest.EnteredFor"/> is given): New with a reference code.
    /// The site must be inside the caller's requests.create scope (a hand-edited site answers 404) and the location must belong
    /// to it. A client UUIDv7 id makes the call idempotent (F28): the same id and payload answers the original (Replayed), a
    /// different payload 422 client_id_conflict. Nothing on this path counts requesters (WRQ-01-AC2, decision P2).
    /// </summary>
    public async Task<(RequestView View, bool Replayed)> CreateAsync(CreateRequest req, CancellationToken ct = default)
    {
        if (req.Id is { } clientId && !Ids.IsVersion7(clientId)) throw new CodedException(422, RequestCodes.InvalidId, "The id must be a version 7 UUID.");
        var errors = new Dictionary<string, string[]>();
        if (req.SiteId is null) errors["siteId"] = ["Choose the site."];
        if (req.LocationId is null) errors["locationId"] = ["Choose where the problem is."];
        var (description, urgency) = RequestRules.CheckWhat(req.Description, req.SuggestedUrgency, errors);
        var forName = RequestRules.Clean(req.EnteredFor?.Name);
        var forEmail = RequestRules.Clean(req.EnteredFor?.Email)?.ToLowerInvariant();
        var forPhone = RequestRules.Clean(req.EnteredFor?.Phone);
        if (forName is { Length: > RequestRules.ContactNameMax }) errors["enteredFor.name"] = [$"Keep the name to {RequestRules.ContactNameMax} characters."];
        if (forEmail is not null && !RequestRules.IsEmail(forEmail)) errors["enteredFor.email"] = ["Enter a valid email address."];
        if (forPhone is { Length: > RequestRules.ContactPhoneMax }) errors["enteredFor.phone"] = [$"Keep the phone number to {RequestRules.ContactPhoneMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var staffEntered = forName is not null || forEmail is not null || forPhone is not null;
        var source = staffEntered ? "staff_entered" : "signed_in";

        if (req.Id is { } existingId && await db.Set<WorkRequest>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == existingId, ct) is { } existing)
        {
            if (existing.RequesterUserId != actor.ActorId || existing.SiteId != req.SiteId || existing.LocationId != req.LocationId || existing.AssetId != req.AssetId
                || existing.SubmittedDescription != description || existing.Source != source || existing.CategoryId != req.CategoryId
                // Run 13b R3 (HCF-46): a category flag and floor are part of what was stored, so a replay compares the box and the urgency it sent
                || !SameStoredEffects(existing, urgency, req.SafetyConcern ?? false, await CategoryEffectsAsync(req.CategoryId, ct)))
            {
                throw new CodedException(422, RequestCodes.ClientIdConflict, "This id was already used for a different request.");
            }

            return (await ViewAsync(existing, ct), true);
        }

        var site = req.SiteId!.Value;
        if (!await access.HasForSiteAsync(Areas.Requests, Actions.Create, site, ct)) throw new NotFoundException("Site");
        var location = await locations.OneAsync(req.LocationId!.Value, ct);
        if (location is null || location.SiteId != site) throw new ValidationException("locationId", "Choose a location at the chosen site.");
        if (!location.Active) throw new ValidationException("locationId", "This location is closed. Choose an open location.");
        if (req.AssetId is { } assetId)
        {
            var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new ValidationException("assetId", "Choose an asset from the list.");
            var assetSite = await locations.OneAsync(asset.LocationId, ct);
            if (assetSite is null || assetSite.SiteId != site) throw new ValidationException("assetId", "The asset must be at the chosen site.");
            if (!AssetStatuses.IsLive(asset.Status)) throw new ValidationException("assetId", "A retired or disposed asset cannot be reported.");
        }

        // R2b (F33, WRQ-11): the category and its answers, validated against the category's current form version
        var captured = await categories.ResolveForSubmitAsync(req.CategoryId, req.CustomValues, anonymous: false, ct);
        var now = clock.UtcNow;
        var me = actor.ActorKind == ActorKind.User ? actor.ActorId : (Guid?)null;
        if (me is null) throw new ForbiddenException("Only a person can submit a request here.");
        var r = new WorkRequest
        {
            Id = req.Id ?? Ids.New(), ReferenceCode = await RequestRules.NewReferenceCodeAsync(db, ct), Status = S.New, Source = source, SiteId = site, LocationId = location.Id,
            // Run 13b R3 (HR21, HCF-46-AC1, AC3): the category's flag is set and its urgency floor raises (never lowers) the urgency chosen
            AssetId = req.AssetId, Description = description!, SubmittedDescription = description!, SuggestedUrgency = RequestUrgencyFloor.Apply(urgency, captured.UrgencyFloor) ?? urgency,
            SafetyFlag = (req.SafetyConcern ?? false) || captured.SetsSafetyFlag,
            RequesterKind = "user", RequesterUserId = me, SubmittedAt = now, RecordedAt = now,
            CategoryId = captured.CategoryId, CategoryFormVersion = captured.Version, CustomValues = captured.CustomValues,
        };
        db.Add(r);
        RequestContact? contact = null;
        if (forName is not null && forEmail is not null)
        {
            // the caller recorded by staff gets a contact row for notices (spec 4.4 T3); without both name and email only the audit keeps the name
            contact = new RequestContact { Id = Ids.New(), RequestId = r.Id, ContactName = forName, ContactEmail = forEmail, ContactPhone = forPhone };
            r.ContactId = contact.Id;
            db.Add(contact);
        }

        var transition = staffEntered ? RequestTransitions.SubmitStaff : RequestTransitions.SubmitSignedIn;
        db.Add(RequestRules.History(r.Id, null, r.Status, transition, "user", me, null, now));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } && req.Id is not null)
        {
            throw new CodedException(422, RequestCodes.ClientIdConflict, "This id is already used by another request.");
        }

        await audit.WriteAsync(new AuditEntry(RequestEvents.Submitted, RequestEntityTypes.Request, r.Id, null, new
        {
            request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, location_id = r.LocationId, asset_id = r.AssetId, status_from = (string?)null,
            status_to = r.Status, actor_kind = "user", source = r.Source, link_id = (Guid?)null, category_id = r.CategoryId, category_form_version = r.CategoryFormVersion,
            safety_flag = r.SafetyFlag, suggested_urgency = r.SuggestedUrgency,
            entered_for = staffEntered ? new { name = forName, email_hash = forEmail is null ? null : RequestTokens.EmailHashPrefix(forEmail, await OrgIdentifierHashKey.CurrentAsync(db, ct)), phone_given = forPhone is not null } : null,
        }, SiteId: r.SiteId), ct);
        log.LogInformation("Request {RequestId} submitted at site {SiteId} ({Source})", r.Id, r.SiteId, r.Source);
        await router.RouteAsync(r, ct); // R2b F34: T2 and T3 are routed at submit, in the same transaction
        if (r.SafetyFlag) await notices.SafetyFlaggedAsync(r, ct); // R3a WRQ-09-AC1: reviewers alerted at once
        // Run 13 R2 (FL11, FLT-34 AC1): a defect report on an asset with an intake target becomes its pack record in this transaction
        if (req.DefectReport == true) await recordConversion.AutoAsync(r, req.DefectGroupCode?.Trim(), ct);
        return (await ViewAsync(r, ct), false);
    }
}

/// <summary>The queue tabs of spec 8.1 (contract F35) and the statuses each holds.</summary>
public static class RequestTabs
{
    public const string NeedsTriage = "needs_triage";
    public const string Held = "held";
    public const string NeedsInformation = "needs_information";
    public const string Closed = "closed";
    public const string Spam = "spam";

    public static readonly string[] All = [NeedsTriage, Held, NeedsInformation, Closed, Spam];

    /// <summary>
    /// Needs triage holds New, In review and Pending second review (an open triage state), and Awaiting confirmation (only
    /// safety-flagged rows reach a reviewer's list); Closed holds Converted, Declined, Duplicate and Withdrawn.
    /// </summary>
    public static string[] StatusesOf(string tab) => tab switch
    {
        NeedsTriage => [S.New, S.InReview, S.PendingSecondReview, S.AwaitingConfirmation],
        Held => [S.Held],
        NeedsInformation => [S.NeedsInformation],
        Closed => [S.Converted, S.Declined, S.Duplicate, S.Withdrawn],
        Spam => [S.Spam],
        _ => [],
    };

    public static string? Clean(string? tab) => string.IsNullOrWhiteSpace(tab) ? null : tab.Trim().ToLowerInvariant();
}
