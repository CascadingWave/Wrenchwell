using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Permits on a work order (Run 3 R4b: WOM-27; Functional Spec Checklists v1 section 8 "Permits"; contract F61, F65, F67). A
/// permit is entered by a holder of work_orders.execute or work_orders.edit at the order's site (the assignee or the planner):
/// template, number (when the template requires one), issued and expiry time. It is current while its status is current and
/// it has not expired. A wrong permit is cancelled with a reason (never deleted, never edited into another permit); expired and
/// cancelled permits never change (M038). Permits are never asked for at complete or close (domain rule 5).
/// </summary>
public sealed partial class WorkOrderService
{
    private const int PermitConflict = 409;
    private const int PermitUnprocessable = 422;
    private const int PermitNumberMax = 100;
    private const int PermitReasonMax = 500;
    private const string PermitNotCurrent = "permit_not_current";
    private const string PermitClosed = "permit_order_finished";

    public async Task<WorkOrderPermitView> AddPermitAsync(Guid id, AddPermitRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 12 Gate 4 self-close review round 2 (CR2-5, F1105; the F880 order): a person behind an import or sync replay is site-evaluated, so
        // the order is loaded under visibility first (an unknown or unseen order is the 404, no refusal row); AI, rule, job and service-account
        // actors (F893, F522) keep the guard before any load
        var visibleFirst = actor.ActorKind == ActorKind.User && RegulatedActorGuard.IsRefusedSource(actor.Source);
        var w = visibleFirst ? await VisibleAsync(id, ct) : null;
        await permitCore.RegulatedActorGuardAsync(req.Id, "issue", ct); // Run 12 R2 (F502): issuing a permit is a person's (one refusal row)
        w ??= await VisibleAsync(id, ct);
        await EnsurePermitRightsAsync(w, ct);
        if (S.IsSealed(w.Status) || w.Status == S.Completed) throw new CodedException(PermitConflict, PermitClosed, "The work is finished; permits can no longer be added.");

        var errors = new Dictionary<string, string[]>();
        if (req.PermitTemplateVersionId is not null || req.TemplateGroup is not null) return await AddVersionedPermitAsync(w, req, ct);
        PermitTemplate? template = null;
        if (req.PermitTemplateId is not { } templateId) errors["permitTemplateId"] = ["Choose the permit."];
        else
        {
            template = await db.Set<PermitTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == templateId, ct);
            if (template is null || !template.Active || template.RetiredAt is not null) errors["permitTemplateId"] = ["Choose an active permit from the list."];
        }

        // Run 9 Gate 4 H1: a template with a published version takes its permits under that version (its maximum duration, fields and signer
        // slots); the version-less route stays only for a template that has none, so a client can never bypass the version
        if (template is not null && errors.Count == 0
            && await db.Set<PermitTemplateVersion>().AsNoTracking().AnyAsync(v => v.PermitTemplateId == template.Id && v.State == R5Values.VersionPublished, ct))
        {
            throw new CodedException(PermitUnprocessable, PermitR5Codes.VersionRequired, "This permit has a published version: choose the version and enter the permit under it.",
                new Dictionary<string, object?> { ["field"] = "permitTemplateVersionId" });
        }

        // Run 12 Gate 4 (CSE-4, Developer ruling F1059; legal hard stop): a PACK permit template is never issued without a published version (its
        // fields, signer slots, duration limit and selector); with drafts only it answers 409 permit_template_not_published and stores nothing.
        // An organization's own template without versions keeps the Run 3 version-less route.
        if (template is { PackId: not null } && errors.Count == 0)
        {
            throw new CodedException(PermitConflict, PermitR12Codes.TemplateNotPublished,
                $"{template.Name} has no published version yet; a permit of it is issued only under a published version.",
                new Dictionary<string, object?> { ["field"] = "permitTemplateId" });
        }

        var number = Clean(req.PermitNumber);
        if (template is { RequiresNumber: true } && number is null) errors["permitNumber"] = ["Enter the permit number."];
        if (number is { Length: > PermitNumberMax }) errors["permitNumber"] = [$"Keep the permit number to {PermitNumberMax} characters."];
        // Run 9 Gate 4 H1 (K742 extended): the client's issuedAt and expiresAt are not trusted. The permit is issued at the database clock of
        // the request; its expiry is the issue plus the template's validity hours. Only a template without validity hours takes the client's
        // expiry, later than the issue and never past PermitRules.MaxMinutes (fork-A-1).
        var now = await PermitNowAsync(ct);
        var issued = now;
        DateTimeOffset? expires = template?.ValidityHours is { } hours ? issued.AddHours(hours) : req.ExpiresAt;
        if (expires is null) errors["expiresAt"] = ["Enter when the permit expires."];
        else if (expires <= issued) errors["expiresAt"] = ["The expiry must be later than the issue time."];
        else if (expires > issued.AddMinutes(PermitRules.MaxMinutes)) expires = issued.AddMinutes(PermitRules.MaxMinutes);
        if (req.Id is { } clientId && !Ids.IsVersion7(clientId)) errors["id"] = ["The id must be a UUIDv7."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (template!.PackId is { } packId) await packGuard.EnsureActiveAsync(packId, w.SiteId, ct); // Run 9 R7 (PEN-52-AC7)

        var permit = new WorkOrderPermit
        {
            Id = req.Id ?? Ids.New(), WorkOrderId = w.Id, PermitTemplateId = template!.Id, PermitNumber = number, IssuedAt = issued, ExpiresAt = expires!.Value,
            Status = SignatureValues.PermitCurrent, EnteredBy = ActorUserId, SiteId = w.SiteId,
        };
        db.Add(permit);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SignatureEvents.PermitAdded, SignatureEntityTypes.Permit, permit.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, permit_template_id = template.Id, permit_name = template.Name, legally_required = template.LegallyRequired,
                permit_number = number, issued_at = issued, expires_at = permit.ExpiresAt,
            }, SiteId: w.SiteId), ct);
        log.LogInformation("Permit {PermitId} added to work order {WorkOrderId}", permit.Id, w.Id);
        return PermitView(permit, template, actor.ActorName, now);
    }

    /// <summary>
    /// Run 9 R5 (D15, K532): a permit under a published version takes the version's maximum duration, fields and signer slots; it is pending
    /// (no times) while a required slot is unsigned, otherwise current from now. Audited workorders.permit.added with the version.
    /// </summary>
    /// <remarks>
    /// Run 12 R2 (F525): the one permit core (PermitService.CreateCoreAsync) creates it, so a draft with empty required fields, the planner's
    /// duration, the selector group resolved by the order's asset and every refusal are the same as on POST /permits.
    /// </remarks>
    private async Task<WorkOrderPermitView> AddVersionedPermitAsync(WorkOrder w, AddPermitRequest req, CancellationToken ct)
    {
        var (permit, template, version, _) = await permitCore.CreateCoreAsync(new PermitCreateInput(req.Id, req.PermitTemplateVersionId, req.PermitTemplateId, req.TemplateGroup,
            null, null, req.PermitNumber, req.FieldValues, req.RequestedDurationMinutes), w, ct);
        var now = await PermitNowAsync(ct); // Run 9 Gate 4 H4 (K749): the answer's "current" by the database clock
        log.LogInformation("Permit {PermitId} ({Status}) added to work order {WorkOrderId} under version {VersionId}", permit.Id, permit.Status, w.Id, version.Id);
        return PermitView(permit, template, actor.ActorName, now, version);
    }

    /// <summary>PUT /work-orders/{id}/permits/{permitId}: cancel a current permit with a reason (status cancelled). Audited workorders.permit.cancelled.</summary>
    /// <remarks>
    /// Run 12 R2 (F525, F502): the cancel is the one permit core's (PermitService.CancelCoreAsync): the authority (the version's cancel role or
    /// permits.administer with overrideReason), the at-cancel entries, the minimum wait from the anchor, a decision for every open child, the
    /// retention stamp and the expired -> cancelled move (S37) are the same as on POST /permits/{id}/cancel. A non-person is refused first.
    /// </remarks>
    public async Task<WorkOrderPermitView> UpdatePermitAsync(Guid id, Guid permitId, UpdatePermitRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 12 Gate 4 (CSE-33, F1064, the F880 order): the order and its permit are loaded under visibility first (an unknown or unseen one is
        // the 404, no refusal row), then the person-only guard with one refusal row (F502)
        var w = await VisibleAsync(id, ct);
        var permit = await db.Set<WorkOrderPermit>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == permitId && p.WorkOrderId == w.Id, ct) ?? throw new NotFoundException("Permit");
        await permitCore.RegulatedActorGuardAsync(permitId, "cancel", ct);
        await EnsurePermitRightsAsync(w, ct);
        if (req.RowVersion is { } rv && rv != permit.RowVersion)
        {
            throw new ConcurrencyException(PermitView(permit, await db.Set<PermitTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == permit.PermitTemplateId, ct), null,
                await PermitNowAsync(ct)));
        }

        if (!string.Equals(req.Status?.Trim(), SignatureValues.PermitCancelled, StringComparison.Ordinal))
        {
            throw new ValidationException("status", "A permit is cancelled with a reason; a wrong permit is cancelled and entered again.");
        }

        var reason = Clean(req.Reason) ?? throw new ValidationException("reason", "Give the reason for cancelling the permit.");
        if (reason.Length > PermitReasonMax) throw new ValidationException("reason", $"Keep the reason to {PermitReasonMax} characters.");
        if (permit.Status == SignatureValues.PermitCancelled) throw new CodedException(PermitConflict, PermitNotCurrent, $"This permit is already {permit.Status}.");
        var version = permit.PermitTemplateVersionId is { } pv ? await db.Set<PermitTemplateVersion>().AsNoTracking().SingleOrDefaultAsync(v => v.Id == pv, ct) : null;
        if (version is { CancelRequiresSignature: true }) throw new CodedException(PermitConflict, "permit_cancel_needs_signature", "This permit is cancelled with your signature: use Cancel on the permit.");

        var cancelled = await permitCore.CancelCoreAsync(permitId, w.SiteId, new CancelPermit(reason, Entries: req.Entries, ChildDecisions: req.ChildDecisions,
            OverrideReason: req.OverrideReason), req.RowVersion, ct);
        var template = await db.Set<PermitTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == cancelled.PermitTemplateId, ct);
        log.LogInformation("Permit {PermitId} on work order {WorkOrderId} cancelled", cancelled.Id, w.Id);
        return PermitView(cancelled, template, null, await PermitNowAsync(ct));
    }

    /// <summary>F67: the assignee (work_orders.execute) or the planner (work_orders.edit) at the order's site.</summary>
    private async Task EnsurePermitRightsAsync(WorkOrder w, CancellationToken ct)
    {
        if (await access.HasForSiteAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, ct) || await access.HasForSiteAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, ct)) return;
        throw new ForbiddenException("You cannot enter permits on work orders at this site.");
    }
}

/// <summary>
/// PermitExpiryJobs work (Run 3 R4b, spec 8; contract F65), one organization per call inside its tenant scope as the system job,
/// with the database clock (Run 9 Gate 4 H4). A current permit whose expiry has passed becomes expired once (expired_at), audited
/// workorders.permit.expired; when its order is In progress the site's supervisors are told once per permit
/// (work_order_permit_expired). The work is never stopped. Orders that are cancelled, declined or imported are skipped (their
/// permits are sealed); Run 12 R2 (F526, F668): a closed order's current permit is marked expired (S37). One savepoint per permit, so one
/// failure does not stop the others; a re-run finds nothing new.
/// </summary>
public sealed class PermitExpiry(AppDbContext db, IAuditWriter audit, WorkOrderNotices notices, ILogger<PermitExpiry> log)
{
    private const string Savepoint = "work_order_permit_expiry";

    public sealed record Result(int Expired, int Failed);

    public async Task<Result> RunAsync(CancellationToken ct = default)
    {
        // Run 9 Gate 4 H4 (K749): the sweep selects and stamps expired_at by the database clock (one read per run), the clock the permit's
        // issued_at and expires_at carry; the host clock never decides an expiry
        var now = await DbClock.NowAsync(db, ct);
        // Run 12 R2 (F526, ruling F668, S37): a permit of a CLOSED order is marked expired too (only status, expired_at and the row stamps change,
        // the one move the child seal lets through), so a past-end permit is visible and is cancelled later; imported orders stay skipped.
        // Run 12 Gate 4 (CSE-15, fork F1077): a permit of a CANCELLED or DECLINED order is swept too (those orders are not sealed in the
        // database, M120): past its end it is marked expired, alerted, and then cancelled with its retention stamp and program review link,
        // instead of staying current for ever and holding the permit family switch
        // Run 9 R5 (K533, SAF-R9-44): a permit without a work order (on an asset or a location) is swept too
        // Run 12 R2c (SAF-53 AC2, S17k, S37): the past-end alert covers every permit past its end and not cancelled - on a work order (any
        // status the sweep keeps), an asset or a location - once per site day until it is cancelled; the expiry and the alert of one permit share
        // its savepoint, so an alert whose audit row cannot be written leaves neither (the next run retries)
        var ids = await (from p in db.Set<WorkOrderPermit>().AsNoTracking()
                         join w0 in db.Set<WorkOrder>().AsNoTracking() on p.WorkOrderId equals w0.Id into orders
                         from w in orders.DefaultIfEmpty()
                         where ((p.Status == SignatureValues.PermitCurrent && p.ExpiresAt <= now) || p.Status == SignatureValues.PermitExpired)
                               && (w == null || !w.Imported)
                         orderby p.ExpiresAt
                         select p.Id).ToListAsync(ct);
        var alerting = await db.Set<NotificationType>().AsNoTracking().AnyAsync(t => t.Code == PermitR12NoticeTypes.Expiry, ct);
        int expired = 0, failed = 0;
        foreach (var id in ids)
        {
            var tx = db.Database.CurrentTransaction;
            if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
            try
            {
                if (await ExpireAsync(id, now, ct)) expired++;
                if (alerting) await PastEndAlertAsync(id, now, ct);
                if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
                db.ChangeTracker.Clear();
                log.LogError(ex, "Permit expiry failed for permit {PermitId}", id);
            }
        }

        if (expired > 0) log.LogInformation("Permit expiry job marked {Count} permit(s) expired", expired);
        return new Result(expired, failed);
    }

    /// <summary>
    /// Run 12 R2c (SAF-53 AC2, AC6; S17k): one past-end alert per permit per site day while it is expired and not cancelled: the claim in
    /// app.reminder_log (item work_order_permit, threshold past_end, the site's date of the database clock) before the send, then permit_expiry
    /// to the enterer, the slot 1 signer and the site's Supervisor role holders, and ONE workorders.permit.past_end_alert_sent. A second run the
    /// same day finds the claim and sends nothing; two workers claim once.
    /// </summary>
    private async Task PastEndAlertAsync(Guid permitId, DateTimeOffset now, CancellationToken ct)
    {
        var p = await db.Set<WorkOrderPermit>().AsNoTracking().SingleAsync(x => x.Id == permitId, ct);
        if (p.Status != SignatureValues.PermitExpired) return;
        var w = p.WorkOrderId is { } wid ? await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == wid, ct) : null;
        if ((w?.SiteId ?? p.SiteId) is not { } site) return;
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var today = await R5Reads.LocalDateAsync(db, site, now, ct);
        var claimant = p.EnteredBy != SystemActor.Id ? p.EnteredBy : (await notices.SupervisorsAsync(site, ct)).FirstOrDefault();
        if (claimant == Guid.Empty) return;
        var claimId = Ids.New();
        var me = SystemActor.Id;
        var threshold = PermitR2cValues.PastEndThreshold;
        var claimed = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
            VALUES ({org}, {claimId}, {R5Values.SubjectWorkOrderPermit}, {p.Id}, {threshold}, {today}, {claimant}, {site}, {today}, 'immediate', {now}, {me}, {me})
            ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        if (claimed.Count == 0) return;
        var signer = await db.Set<RecordSignature>().AsNoTracking().Where(r => r.WorkOrderPermitId == p.Id && r.SlotNo == 1).Select(r => (Guid?)r.SignerUserId).FirstOrDefaultAsync(ct);
        var to = new List<Guid> { p.EnteredBy };
        if (signer is { } s) to.Add(s);
        to.AddRange(await notices.SupervisorsAsync(site, ct));
        var template = await db.Set<PermitTemplate>().AsNoTracking().Where(t => t.Id == p.PermitTemplateId).Select(t => t.Name).SingleOrDefaultAsync(ct);
        var result = await notices.PermitNoticeAsync(PermitR12NoticeTypes.Expiry, to,
            new Dictionary<string, string>
            {
                ["variant"] = "past_end", ["permit"] = template ?? string.Empty, ["number"] = p.PermitNumber ?? string.Empty,
                ["time"] = await R5Reads.LocalTimeAsync(db, site, p.ExpiresAt ?? now, ct), ["link"] = $"/permits/{p.Id:D}",
            }, p.Id, $"{PermitR12NoticeTypes.Expiry}:past_end:{claimed[0]:N}", ct);
        var row = await db.Set<ReminderLog>().SingleAsync(x => x.Id == claimed[0], ct);
        var sent = result?.Recipients.Count > 0;
        row.State = sent ? "sent" : "suppressed";
        row.SentAt = sent ? now : null;
        row.NotificationId = result?.Recipients.FirstOrDefault()?.NotificationId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PermitR12Events.PastEndAlertSent, SignatureEntityTypes.Permit, p.Id, null,
            new
            {
                permit_id = p.Id, permit_number = p.PermitNumber, work_order_id = w?.Id, subject_kind = p.SubjectKind, expires_at = p.ExpiresAt, local_day = today,
                recipients = result?.Recipients.Count ?? 0,
            }, "The permit is past its end and not cancelled", SiteId: site), ct);
    }

    private async Task<bool> ExpireAsync(Guid permitId, DateTimeOffset now, CancellationToken ct)
    {
        var p = await db.Set<WorkOrderPermit>().SingleAsync(x => x.Id == permitId, ct);
        if (p.Status != SignatureValues.PermitCurrent || p.ExpiresAt is not { } expiresAt || expiresAt > now) return false;
        var w = p.WorkOrderId is { } wid ? await db.Set<WorkOrder>().AsNoTracking().SingleAsync(x => x.Id == wid, ct) : null;
        var template = await db.Set<PermitTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == p.PermitTemplateId, ct);
        p.Status = SignatureValues.PermitExpired;
        p.ExpiredAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SignatureEvents.PermitExpired, SignatureEntityTypes.Permit, p.Id, new { status = SignatureValues.PermitCurrent },
            new
            {
                work_order_id = w?.Id, number = w?.Number, subject_kind = p.SubjectKind, subject_id = p.SubjectId, permit_name = template?.Name, permit_number = p.PermitNumber,
                expires_at = expiresAt, expired_at = now, order_status = w?.Status,
            },
            "The permit expired", SiteId: w?.SiteId ?? p.SiteId), ct);
        if (w is not null && w.Status == S.InProgress) await notices.PermitExpiredAsync(w, p.Id, template?.Name ?? p.PermitNumber ?? string.Empty, expiresAt, ct);
        log.LogInformation("Permit {PermitId} expired (work order {WorkOrderId})", p.Id, w?.Id);
        return true;
    }
}
