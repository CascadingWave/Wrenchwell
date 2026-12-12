using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.RequestStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// T14 convert (WRQ-13, WOM-01 AC1; Functional Spec Requests v1 section 9; contract F41) in the request's one transaction:
/// the work order through the creation routine (source request, request_id and the requester set, the request's safety flag
/// carried, the suggested urgency as a description note and never the priority), the request's stored files linked to the
/// order by new app.work_order_attachment rows (the same file ids, never copies), the comments copied with
/// origin_comment_id and the same visibility, the request Converted with converted_work_order_id, both audit events and the
/// requester notice. Idempotent by X-Client-Operation-Id (the platform replay); a converted request answers 409
/// already_converted with its order; a retired asset 409 asset_retired_choose unless the planner confirms (it is then left
/// off the order and stays on the request).
/// </summary>
public sealed class RequestConversion(
    AppDbContext db,
    IAuditWriter audit,
    RequestGate gate,
    WorkOrderService workOrders,
    RequestNotices notices,
    IClock clock,
    ILogger<RequestConversion> log,
    IIncidentIntake incidents) // Run 12 R6 (SAF-67, D10): the incident create through Retention.Contracts only (Work never references the Retention module)
{
    private const int DescriptionMax = 4000;

    private readonly RequestLocations locations = new(db);

    public async Task<WorkOrderView> ConvertAsync(Guid id, ConvertRequestBody? req, CancellationToken ct = default)
    {
        req ??= new ConvertRequestBody(null, null, null, null, null, null, null, null);
        // Run 12 R6 (SAF-67 AC6, D10): the request row is locked first, so a conversion to a work order and one to an incident at the same
        // moment are decided one after the other on the committed status (the loser answers its own already-converted refusal)
        await LockAsync(id, ct);
        var r = await gate.VisibleAsync(id, track: true, ct);
        if (!await gate.HasAllAsync(RequestTransitionGuards.PermissionsFor(RequestTransitions.Convert), r.SiteId, ct))
        {
            throw new ForbiddenException("Converting needs request triage and work order create rights at this site.");
        }

        if (r.Status == S.Converted)
        {
            throw new CodedException(409, RequestCodes.AlreadyConverted, "This request was already converted to a work order.",
                new Dictionary<string, object?> { ["workOrderId"] = r.ConvertedWorkOrderId });
        }

        // Run 12 R6 (Developer ruling F921): a request converted to an incident keeps the existing work order conversion code (no new code)
        if (r.Status is S.ConvertedToIncident or S.ConvertedToRecord) throw new CodedException(409, RequestCodes.AlreadyConverted, "This request has already been converted.");

        if (RequestTransitionGuards.Refusal(RequestTransitions.Convert, r.Status, r.SafetyFlag) is { } refusal)
        {
            throw new CodedException(409, refusal, $"A request that is {RequestStatusLabels.Staff(r.Status)} cannot be converted.");
        }

        var errors = new Dictionary<string, string[]>();
        if (req.TypeId is null) errors["typeId"] = ["Choose the type."];
        if (req.PriorityId is null) errors["priorityId"] = ["Choose the priority."];
        if (string.IsNullOrWhiteSpace(req.Title)) errors["title"] = ["Enter a title."];
        var locationId = req.LocationId ?? r.LocationId;
        var place = await locations.OneAsync(locationId, ct);
        if (place is null || place.SiteId != r.SiteId) errors["locationId"] = ["Choose a location at the request's site."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var assetIds = (req.AssetIds ?? []).Distinct().ToList();
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).Select(a => new { a.Id, a.Status }).ToListAsync(ct);
        var retired = assets.Where(a => !AssetStatuses.IsLive(a.Status)).Select(a => a.Id).ToList();
        if (retired.Count > 0)
        {
            if (req.ConfirmRetiredAsset != true)
            {
                throw new CodedException(409, RequestCodes.AssetRetiredChoose, "An asset was retired after the request was sent. Choose another asset, or confirm to continue without it.",
                    new Dictionary<string, object?> { ["retiredAssetIds"] = retired });
            }

            assetIds = [.. assetIds.Where(a => !retired.Contains(a))];
        }

        var description = RequestTriageService.Clean(req.Description) ?? r.Description;
        var note = $"Suggested urgency from the request: {r.SuggestedUrgency}.";
        description = description.Length + note.Length + 2 > DescriptionMax ? description[..(DescriptionMax - note.Length - 2)] : description;
        description = $"{description}\n\n{note}";

        var origin = new WorkOrderOrigin(WorkOrderSources.Request, RequestId: r.Id, RequesterUserId: r.RequesterUserId, RequesterContactId: r.ContactId, SafetyFlag: r.SafetyFlag);
        var (order, _) = await workOrders.CreateFromAsync(new CreateWorkOrder(null, req.Title, description, req.TypeId, req.PriorityId, locationId, assetIds, null, null, null,
            null, null, null, null), origin, ct);

        // the same stored files, linked (never copied)
        var files = await db.Set<RequestAttachment>().AsNoTracking().Where(a => a.RequestId == r.Id).OrderBy(a => a.Ordinal).ToListAsync(ct);
        foreach (var f in files.GroupBy(f => f.FileId).Select(g => g.First()))
        {
            db.Add(new WorkOrderAttachment { Id = Ids.New(), WorkOrderId = order.Id, FileId = f.FileId, RequestAttachmentId = f.Id });
        }

        // the thread, each comment with its own visibility (never widened)
        var now = clock.UtcNow;
        var thread = await db.Set<Comment>().AsNoTracking()
            .Where(c => c.SubjectType == CommentValues.SubjectRequest && c.SubjectId == r.Id && c.Status == CommentValues.Posted).OrderBy(c => c.OccurredAt).ToListAsync(ct);
        foreach (var c in thread)
        {
            db.Add(new Comment
            {
                Id = Ids.New(), SubjectType = CommentValues.SubjectWorkOrder, SubjectId = order.Id, SiteId = order.SiteId, AuthorKind = c.AuthorKind, AuthorUserId = c.AuthorUserId,
                AuthorContactId = c.AuthorContactId, Body = c.Body, Visibility = c.Visibility, Kind = c.Kind, OccurredAt = c.OccurredAt, RecordedAt = now, OriginCommentId = c.Id,
                FirstShownToRequesterAt = c.FirstShownToRequesterAt,
            });
        }

        var from = r.Status;
        r.Status = S.Converted;
        r.ConvertedWorkOrderId = order.Id;
        db.Add(RequestRules.History(r.Id, from, r.Status, RequestTransitions.Convert, "user", gate.Me, null, now));
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.Converted, RequestEntityTypes.Request, r.Id, new { status = from },
            new
            {
                request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, status_from = from, status_to = r.Status, actor_kind = "user",
                work_order_id = order.Id, work_order_number = order.Number, attachments_linked = files.Count, comments_copied = thread.Count,
            }, SiteId: r.SiteId), ct);
        await notices.RequesterAsync(r, RequestNotices.ConvertedNotice, ContactMailKinds.Notice, "converted", new Dictionary<string, object?> { ["work_order_id"] = order.Id }, ct);
        log.LogInformation("Request {RequestId} converted to work order {WorkOrderId}", r.Id, order.Id);
        return await workOrders.GetAsync(order.Id, ct);
    }

    /// <summary>
    /// Run 12 R6 (SAF-67, F530, F921; Addendum S21, S27, S42; D10): POST /requests/{id}/convert-to-incident. A person only, decided FIRST (403
    /// regulated_action_person_only with exactly one records.regulatedaction.refused row, through <see cref="IIncidentIntake"/>); the request row
    /// locked FOR UPDATE (as the work order conversion), read under the request rules (404 with the unknown-id body), requests.triage and
    /// pack_records.create at its site (403); converted either way 409 request_already_converted; not a safety concern 422
    /// request_not_safety_concern; a state the conversion does not leave from 409 request_not_open. Then, in the request's one transaction: the
    /// incident through the pack record create (the request's site, location and asset; occurred_at the submission time unless given;
    /// what_happened the request description), the request converted_to_incident with converted_pack_record_id (description, history,
    /// attachments and comments kept), one history row (transition convert) and requests.request.converted_to_incident. No requester notice:
    /// the requester's status reads "Under review".
    /// </summary>
    public async Task<RequestIncidentRef> ConvertToIncidentAsync(Guid id, ConvertToIncidentBody? body, CancellationToken ct = default)
    {
        // Run 12 review fix I7 (fixitems_r6b 7): a site-only read first (row-level security: another organization's or an unknown id has no site),
        // so the person-only refusal row carries the request's site; the person gate still comes before every permission check
        var requestSite = await db.Set<WorkRequest>().AsNoTracking().Where(w => w.Id == id).Select(w => (Guid?)w.SiteId).SingleOrDefaultAsync(ct);
        await incidents.EnsurePersonAsync(requestSite, ct);
        body ??= new ConvertToIncidentBody(null, null, null);
        await LockAsync(id, ct);
        var r = await gate.VisibleAsync(id, track: true, ct);
        if (!await gate.HasAllAsync([TriagePermission, IncidentCreatePermission], r.SiteId, ct))
        {
            throw new ForbiddenException("Converting to an incident needs request triage and pack record create rights at this site.");
        }

        if (r.Status is S.Converted or S.ConvertedToIncident or S.ConvertedToRecord) throw new CodedException(409, RequestCodes.RequestAlreadyConverted, "This request has already been converted.");
        if (!r.SafetyFlag)
        {
            throw new CodedException(422, RequestCodes.RequestNotSafetyConcern, "Only a request marked as a safety concern can be converted to an incident.");
        }

        if (!RequestStateTable.TryGet(r.Status, RequestTransitions.Convert, out _))
        {
            throw new CodedException(409, RequestCodes.RequestNotOpen, $"A request that is {RequestStatusLabels.Staff(r.Status)} cannot be converted.");
        }

        var made = await incidents.CreateAsync(new IncidentIntakeRequest(r.SiteId, r.LocationId, r.AssetId, body.IncidentType?.Trim(), body.Severity?.Trim(),
            body.OccurredAt ?? r.SubmittedAt, r.Description, $"Incident from {PrintedReference(r.ReferenceCode)}"), ct); // Run 12 R6b (O-1): as printed
        var incidentId = made.Id;

        var from = r.Status;
        r.Status = S.ConvertedToIncident;
        r.ConvertedPackRecordId = incidentId;
        db.Add(RequestRules.History(r.Id, from, r.Status, RequestTransitions.Convert, "user", gate.Me, null, clock.UtcNow));
        await db.SaveChangesAsync(ct);
        var converted = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["request_id"] = r.Id, ["reference_code"] = r.ReferenceCode, ["site_id"] = r.SiteId, ["status_from"] = from, ["status_to"] = r.Status, ["actor_kind"] = "user",
            ["pack_record_id"] = incidentId,
        };
        // Run 12 review fix I7 (fixitems_r6b 7): the description was cut to the incident field's cap (named only when it was)
        if (made.WhatHappenedShortened) converted[WhatHappenedShortenedKey] = true;
        await audit.WriteAsync(new AuditEntry(RequestEvents.ConvertedToIncident, RequestEntityTypes.Request, r.Id, new { status = from }, converted, SiteId: r.SiteId), ct);
        log.LogInformation("Request {RequestId} converted to incident {IncidentId}", r.Id, incidentId);
        return new RequestIncidentRef(r.Id, incidentId);
    }

    private const string TriagePermission = "requests.triage";

    /// <summary>The key of the conversion's audit payload naming a description cut to the incident field's cap (present and true only then).</summary>
    private const string WhatHappenedShortenedKey = "what_happened_shortened";

    /// <summary>pack_records.create: the incident is a pack record created at the request's site.</summary>
    private const string IncidentCreatePermission = "pack_records.create";

    /// <summary>The request row FOR UPDATE (row-level security: another organization's or an unknown id locks nothing and reads as 404 next).</summary>
    private Task LockAsync(Guid id, CancellationToken ct) => db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.work_request WHERE id = {id} FOR UPDATE", ct);

    /// <summary>
    /// Run 12 R6b (observation O-1): the reference as the request screens print it (frontend displayReference): an 8-character code grouped
    /// XXXX-XXXX, so a person searching the incident list by the printed reference finds the incident; any other length as stored.
    /// </summary>
    internal static string PrintedReference(string code)
    {
        var bare = (code ?? string.Empty).Replace("-", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        return bare.Length == 8 ? $"{bare[..4]}-{bare[4..]}" : code ?? string.Empty;
    }
}
