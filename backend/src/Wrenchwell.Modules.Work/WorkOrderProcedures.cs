using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 12 R1d (SAF-20, SAF-35; Addendum S8, S9, S15; forks F519, F540, F602): the procedures of a work order. At creation every procedure linked
/// to one of the order's assets becomes one lockout/tagout item of the safety panel naming the procedure (origin procedure_link), not yet
/// pinned ("will be pinned when you acknowledge"); the acknowledgment pins it (WorkOrderSafetyPanel). The scope-aware authorized-employee
/// warnings (IProcedureQualificationCheck) are shown at assignment (409 qualification_warning until a reason is given, the Run 3 pattern) and
/// at start (200 with warnings[]), never a block; each warning shown is written in its own unit.
/// </summary>
public sealed partial class WorkOrderService
{
    private const int ProcedureTextMax = 500;

    /// <summary>The loto items of the procedures linked to the order's assets (one per procedure), made in the creation's transaction.</summary>
    private async Task<IReadOnlyList<Guid>> AddProcedureItemsAsync(WorkOrder w, IReadOnlyCollection<Guid> assetIds, CancellationToken ct)
    {
        var procedures = (await R12Procedures.OfAssetsAsync(db, assetIds, ct)).Select(p => p.DocumentId).Distinct().ToList();
        if (procedures.Count == 0) return [];
        var identifiers = await R12Procedures.IdentifiersAsync(db, procedures, ct);
        var titles = await db.Set<Document>().AsNoTracking().Where(d => procedures.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Title, ct);
        var sequence = await db.Set<WorkOrderSafetyItem>().Where(x => x.WorkOrderId == w.Id).Select(x => (int?)x.Sequence).MaxAsync(ct) ?? 0;
        foreach (var doc in procedures)
        {
            var text = identifiers.GetValueOrDefault(doc) ?? titles.GetValueOrDefault(doc) ?? "Lockout/tagout procedure";
            db.Add(new WorkOrderSafetyItem
            {
                Id = Ids.New(), WorkOrderId = w.Id, Sequence = ++sequence, Origin = Run12ProcedureValues.OriginProcedureLink, Kind = ChecklistSafetyKinds.Loto,
                Text = text.Length > ProcedureTextMax ? text[..ProcedureTextMax] : text, DocumentId = doc, Required = true,
            });
        }

        await db.SaveChangesAsync(ct);
        return procedures;
    }

    /// <summary>The scope-aware warnings of a person on the order at a check point (assignment, start), as assignment warnings (status = the code).</summary>
    private async Task<IReadOnlyList<ProcedureWarning>> ProcedureWarningsAsync(WorkOrder w, Guid user, string checkAt, CancellationToken ct) =>
        await procedureChecks.ForWorkOrderAsync(w.Id, user, checkAt, ct);

    private static List<AssignmentWarning> AsAssignmentWarnings(IReadOnlyList<ProcedureWarning> warnings) =>
        [.. warnings.Select(p => new AssignmentWarning(p.UserId, null, p.TypeName, p.Code, null, p.Message))];

    /// <summary>
    /// S15 / SAF-35-AC2: the warnings of the person starting the order (never a block, D6): written in their own unit
    /// (identity.qualificationwarning.shown, check_at start) and answered on the view.
    /// </summary>
    private async Task<IReadOnlyList<WorkOrderProcedureWarning>> StartWarningsAsync(WorkOrder w, CancellationToken ct)
    {
        if (!IsPerson) return [];
        var warnings = await ProcedureWarningsAsync(w, actor.ActorId, QualificationCheckPoints.Start, ct);
        if (warnings.Count == 0) return [];
        await procedureChecks.ShownAsync(w.Id, w.SiteId, actor.ActorId, QualificationCheckPoints.Start, warnings, true, null, ct, ownUnit: false);
        log.LogInformation("Work order {WorkOrderId} started with {Count} authorized-employee warning(s)", w.Id, warnings.Count);
        return [.. warnings.Select(p => new WorkOrderProcedureWarning(p.Code, p.UserId, p.DocumentId, p.Identifier, p.Message))];
    }
}

/// <summary>The check points of the scope-aware warning (qualification_requirement.check_at, M116).</summary>
public static class QualificationCheckPoints
{
    public const string Assignment = "assignment";
    public const string Start = "start";
}

/// <summary>
/// Run 12 R1d (SAF-20-AC2; S8, F519): the supervisor notice of a newer approved revision. A started order (in progress or on hold) keeps its
/// pin; when a newer revision of a pinned procedure is approved, the site's supervisors (Supervisor/Approver holders who see work orders at the
/// site) get one procedure_newer_revision notice per order, revision and person: the claim (app.reminder_log, item type procedure_pin) comes
/// before the send, so two sweeps at once send one; assets.documentpin.supervisor_notified names the order once per order and revision.
/// </summary>
public sealed class ProcedureRevisionNotices(AppDbContext db, IAuditWriter audit, IClock clock, INotifier notifier, WorkOrderNotices notices, ILogger<ProcedureRevisionNotices> log)
{
    private static readonly string[] Started = [WorkOrderStatuses.InProgress, WorkOrderStatuses.OnHold];

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var pinned = await (from i in db.Set<WorkOrderSafetyItem>().AsNoTracking()
                            join w in db.Set<WorkOrder>().AsNoTracking() on i.WorkOrderId equals w.Id
                            join r in db.Set<DocumentRevision>().AsNoTracking() on i.DocumentRevisionId equals r.Id
                            join d in db.Set<Document>().AsNoTracking() on r.DocumentId equals d.Id
                            where i.RemovedAt == null && i.Kind == ChecklistSafetyKinds.Loto && Started.Contains(w.Status) && d.DocumentKindCode != null
                            select new { WorkOrderId = w.Id, w.Number, w.SiteId, r.DocumentId, r.RevisionNo, d.Title }).ToListAsync(ct);
        if (pinned.Count == 0) return 0;
        var revisions = await R12Procedures.RevisionsAsync(db, [.. pinned.Select(p => p.DocumentId).Distinct()], ct);
        var identifiers = await R12Procedures.IdentifiersAsync(db, [.. pinned.Select(p => p.DocumentId).Distinct()], ct);
        var now = clock.UtcNow;
        var sent = 0;
        foreach (var p in pinned)
        {
            var facts = revisions.Where(r => r.DocumentId == p.DocumentId).Select(r => new ProcedureRevisionFact(r.RevisionNo, r.State, r.EffectiveDate)).ToList();
            if (ProcedurePinRules.NewerApproved(p.RevisionNo, facts) is not { } newer) continue;
            var supervisors = await notices.SupervisorsAsync(p.SiteId, ct);
            if (supervisors.Count == 0) continue;
            var today = await R5Reads.LocalDateAsync(db, p.SiteId, now, ct);
            var threshold = $"revision_{newer.RevisionNo}";
            var claimedAny = new List<Guid>();
            foreach (var user in supervisors)
            {
                var id = Ids.New();
                var me = SystemActor.Id;
                var itemType = Run12ProcedureValues.PinNoticeItemType;
                var due = newer.EffectiveDate ?? today;
                // the claim is per order, document revision and person (due_local_date carries the revision's effective date, fixed per revision)
                var claimed = await db.Database.SqlQuery<Guid>($"""
                    INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
                    VALUES ({org}, {id}, {itemType}, {p.WorkOrderId}, {threshold}, {due}, {user}, {p.SiteId}, {today}, 'immediate', {now}, {me}, {me})
                    ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
                    RETURNING id AS "Value"
                    """).ToListAsync(ct);
                if (claimed.Count == 0) continue;
                var identifier = identifiers.GetValueOrDefault(p.DocumentId) ?? p.Title;
                var banner = ProcedurePinRules.NewerBanner(newer);
                var result = await notifier.NotifyAsync(new NotifyRequest(ProcedureNoticeTypes.NewerRevision, [user],
                    new Dictionary<string, string>
                    {
                        ["subject"] = $"{identifier}: a newer revision is approved ({p.Number})",
                        ["body"] = $"{banner}. Work order {p.Number} is in progress on revision {p.RevisionNo}; it keeps revision {p.RevisionNo} unless it is acknowledged again.",
                    }, WorkEntityTypes.WorkOrder, p.WorkOrderId, $"{ProcedureNoticeTypes.NewerRevision}:{p.WorkOrderId:N}:{newer.RevisionNo}:{user:N}"), ct);
                var row = await db.Set<ReminderLog>().SingleAsync(x => x.Id == claimed[0], ct);
                var notice = result.Recipients.FirstOrDefault(x => x.UserId == user);
                row.State = notice is null ? "suppressed" : "sent";
                row.SentAt = notice is null ? null : now;
                row.NotificationId = notice?.NotificationId;
                await db.SaveChangesAsync(ct);
                claimedAny.Add(user);
            }

            if (claimedAny.Count == 0) continue;
            await audit.WriteAsync(new AuditEntry(ProcedureEvents.SupervisorNotified, WorkEntityTypes.WorkOrder, p.WorkOrderId, null,
                new
                {
                    work_order_id = p.WorkOrderId, number = p.Number, document_id = p.DocumentId, pinned_revision_no = p.RevisionNo, newer_revision_no = newer.RevisionNo,
                    newer_effective_date = newer.EffectiveDate, recipient_user_ids = claimedAny,
                }, SiteId: p.SiteId), ct);
            sent++;
        }

        if (sent > 0) log.LogInformation("Procedure newer-revision notices: {Count} work order(s)", sent);
        return sent;
    }
}
