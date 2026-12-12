using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The RPT-21 recorded send (K329, required by the orchestrator): POST /reports/exec-summary/send { month, recipientIds }. The sender needs
/// reports.create and reports.export; recipients are USERS only (an unknown or inactive id is 422 and nothing is sent). EACH recipient is
/// evaluated as that user (a fresh <see cref="ReportAccess"/> with <see cref="ReportAccess.ActAsRecipient"/>, IAccessEvaluator.ForUserAsync):
/// without reports.view and reports.export the recipient is skipped and logged (no content, no notice); otherwise the summary built for THAT
/// recipient (their sites and cost right) is recorded as one report_delivery row per method (in_app, and email_enqueued when the email was
/// enqueued; schedule and run are null), with an in-app notice and an ENQUEUED email carrying a LINK only, and one reporting.delivery.recorded.
/// The rendered view is never stored: only the row count and the content hash. No PDF, no outbound call.
/// </summary>
public sealed class ExecSummarySendService(AppDbContext db, IActorContext actor, ReportAccess gate, IAccessEvaluator evaluator, KpiStore store, INotifier notifier,
    IAuditWriter audit, IRetentionStamper stamper, IClock clock, ILogger<ExecSummarySendService> log)
{
    public async Task<ExecSummarySendResult> SendAsync(ExecSummarySendBody body, CancellationToken ct)
    {
        if (!await gate.HasAsync(Areas.Reports, Actions.Create, ct) || !await gate.HasAsync(Areas.Reports, Actions.Export, ct))
            throw new ForbiddenException("Sending the executive summary needs reports.create and reports.export.");
        if (!ExecSummaryBuilder.TryMonth(body.Month, out var month)) throw new ValidationException("month", "Give the month as YYYY-MM.");
        var ids = (body.RecipientIds ?? []).Distinct().ToList();
        if (ids.Count == 0) throw Invalid("Choose at least one person (recipients are users of the organization).", ids);
        var users = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id) && u.Status == "active" && u.Id != SystemActor.Id).Select(u => u.Id).ToListAsync(ct);
        var unknown = ids.Except(users).ToList();
        if (unknown.Count > 0) throw Invalid($"Every recipient must be an active user of this organization: {string.Join(", ", unknown)}.", unknown);
        var dashboardId = await db.Set<Dashboard>().AsNoTracking()
            .Where(d => d.Kind == Run6ReportingValues.DashboardOperationsLeader && d.State == Run6ReportingValues.StateActive).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct)
            ?? throw new CodedException(422, ReportingDeliveryErrors.SourceInvalid, "The operations overview is not set up for this organization.");
        var monthKey = month.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var link = ReportingDeliveryLinks.ExecSummary(monthKey);

        var results = new List<ExecSummarySendRecipient>();
        foreach (var userId in ids)
        {
            var recipientGate = new ReportAccess(actor, evaluator, db, clock);
            recipientGate.ActAsRecipient(userId);
            if (!await recipientGate.HasAsync(Areas.Reports, Actions.View, ct) || !await recipientGate.HasAsync(Areas.Reports, Actions.Export, ct))
            {
                await RowAsync(userId, dashboardId, monthKey, null, Run6ReportingValues.DeliverySkippedNoAccess, Run6ReportingValues.ReasonAccessLost, null, null, false, null, ct);
                await AuditAsync(dashboardId, monthKey, userId, Run6ReportingValues.DeliverySkippedNoAccess, Run6ReportingValues.ReasonAccessLost, [], null, false, ct);
                results.Add(new ExecSummarySendRecipient(userId, Run6ReportingValues.DeliverySkippedNoAccess, Run6ReportingValues.ReasonAccessLost, [], null));
                continue;
            }

            ExecSummaryView view;
            try
            {
                view = await new ExecSummaryBuilder(db, recipientGate, store).BuildAsync(month, null, ct);
            }
            catch (DomainException e) when (e.Status is 403 or 404)
            {
                // R4_06: the summary cannot be built for THIS recipient: skipped and recorded, the others are still delivered
                log.LogWarning("Executive summary {DashboardId} {Month}: recipient {UserId} skipped, the summary cannot be built for them ({Status})", dashboardId, monthKey, userId, e.Status);
                await RowAsync(userId, dashboardId, monthKey, null, Run6ReportingValues.DeliverySkippedNoAccess, Run6ReportingValues.ReasonNoSourceAccess, null, null, false, null, ct);
                await AuditAsync(dashboardId, monthKey, userId, Run6ReportingValues.DeliverySkippedNoAccess, Run6ReportingValues.ReasonNoSourceAccess, [], null, false, ct);
                results.Add(new ExecSummarySendRecipient(userId, Run6ReportingValues.DeliverySkippedNoAccess, Run6ReportingValues.ReasonNoSourceAccess, [], null));
                continue;
            }

            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(view.Tiles))));
            var cost = view.Tiles.Any(t => t.Code.StartsWith("cost.", StringComparison.Ordinal) && t.Value is not null);
            var primary = Ids.New();
            var data = new Dictionary<string, string> { ["report"] = view.Title, ["period"] = monthKey, ["link"] = ReportingDeliveryLinks.Delivery(primary), ["asof"] = view.AsOfText };
            var n = (await notifier.NotifyAsync(new NotifyRequest(ReportingDeliveryNotificationTypes.ReportDelivered, [userId], data, ReportingEntityTypes.Dashboard, dashboardId), ct))
                .Recipients.FirstOrDefault();
            var methods = new List<string>();
            if (n is not null)
            {
                await RowAsync(userId, dashboardId, monthKey, Run6ReportingValues.MethodInApp, Run6ReportingValues.DeliveryDeliveredStatus, null, view.Tiles.Count, hash, cost,
                    n.NotificationId, ct, primary);
                methods.Add(Run6ReportingValues.MethodInApp);
                if (n.EmailOutcome is "queued" or "deferred")
                {
                    await RowAsync(userId, dashboardId, monthKey, Run6ReportingValues.MethodEmailEnqueued, Run6ReportingValues.DeliveryDeliveredStatus, null, view.Tiles.Count, hash, cost,
                        n.NotificationId, ct);
                    methods.Add(Run6ReportingValues.MethodEmailEnqueued);
                }
            }

            await AuditAsync(dashboardId, monthKey, userId, Run6ReportingValues.DeliveryDeliveredStatus, null, methods, view.Tiles.Count, cost, ct);
            results.Add(new ExecSummarySendRecipient(userId, Run6ReportingValues.DeliveryDeliveredStatus, null, methods, n is null ? null : primary));
        }

        return new ExecSummarySendResult(monthKey, dashboardId, results, link);
    }

    private async Task RowAsync(Guid userId, Guid dashboardId, string period, string? method, string status, string? reason, int? rows, string? hash, bool cost, Guid? notificationId,
        CancellationToken ct, Guid? id = null)
    {
        var now = clock.UtcNow;
        var d = new ReportDelivery
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = id ?? Ids.New(), RecipientUserId = userId, DashboardId = dashboardId, PeriodKey = period,
            Method = method, Status = status, ReasonCode = reason, RowCount = rows, ContentHash = hash, CostIncluded = cost, NotificationId = notificationId, DeliveredAt = now,
            CreatedAt = now, CreatedBy = actor.ActorId,
        };
        db.Add(d);
        await db.SaveChangesAsync(ct);
        await stamper.StampAsync(Run6ReportingValues.RecordTypeReportDelivery, d.Id, now, ct);
    }

    private Task AuditAsync(Guid dashboardId, string period, Guid userId, string status, string? reason, IReadOnlyList<string> methods, int? rows, bool cost, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(ReportingEvents.DeliveryRecorded, ReportingEntityTypes.Dashboard, dashboardId, null,
            new { kind = "send_now", summary = "executive_summary", period, recipient_user_id = userId, methods, status, reason, row_count = rows, cost_included = cost }), ct);

    private static CodedException Invalid(string message, IReadOnlyList<Guid> ids) =>
        new(422, ReportingDeliveryErrors.RecipientInvalid, message,
            new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["recipientIds"] = [message] }, ["userIds"] = ids });
}
