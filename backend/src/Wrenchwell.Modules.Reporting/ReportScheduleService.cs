using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>The outcome of one recipient of one run.</summary>
public enum RecipientOutcome
{
    Delivered,
    Skipped,
    Failed,
    AlreadyDone,
}

/// <summary>A claimed run (D26): the claim row is committed before anything is built.</summary>
public sealed record ScheduleClaim(Guid RunId, Guid ScheduleId, string PeriodKey, IReadOnlyList<Guid> Recipients);

/// <summary>
/// Report schedules and their delivery (RPT-03, RPT-21; r4_contract.md section 0; digest R4.1, R4.2). A schedule names ONE saved report or ONE
/// dashboard (the executive summary is a monthly schedule of the operations-leader page, print link only); recipients are USERS only and are
/// checked at save (active, reports.view, the export verb for a file or the summary, and the content's source verb at a site; 422 naming them).
/// Retire only (no DELETE). The job side (<see cref="ClaimAsync"/>, <see cref="DeliverAsync"/>, <see cref="CompleteAsync"/>) claims one row per
/// schedule and period FIRST (uq_report_schedule_run_period), then evaluates EACH recipient as that user (<see cref="ReportAccess.ActAsRecipient"/>,
/// IAccessEvaluator.ForUserAsync: system jobs bypass per-user access, so nothing is inherited from the owner): a recipient who is inactive or lost
/// reports.view / reports.export is skipped with a reason, removed from the list and the owner is told once; a recipient without the source verb
/// is skipped. A delivered recipient gets the content limited to their own sites and cost right (a CSV stored with a retention stamp, readable by
/// that recipient only), an in-app notification and an ENQUEUED email through INotifier carrying a LINK, never rows or an attachment. The
/// delivery log stores who, when, method, status, row count and content hash, never the rows.
/// </summary>
public sealed class ReportScheduleService(AppDbContext db, ReportAccess gate, ReportBuilder builder, SavedReportService saved, DashboardService dashboards,
    ExecSummaryBuilder summaries, IAuditWriter audit, IClock clock, RuleLookup rules, INotifier notifier, IFileService files, IRetentionStamper stamper,
    ILogger<ReportScheduleService> log)
{
    private const int NameMin = 2;
    private const int NameMax = 80;
    private const int PauseReasonMax = 300;
    private const int RetireReasonMax = 500;
    private const int ReasonMin = 3;
    private const string Entity = "Report schedule";
    private const string KeyFormat = "yyyy-MM-dd'T'HH:mm";

    // ------------------------------------------------------------------------------------------------ read

    public async Task<IReadOnlyList<ReportScheduleView>> ListAsync(bool? retired, CancellationToken ct)
    {
        await EnsureViewAsync(ct);
        var admin = await gate.HasAsync(Areas.Reports, Actions.Administer, ct);
        var me = gate.ActorId;
        var q = db.Set<ReportSchedule>().AsNoTracking();
        if (!admin) q = q.Where(s => s.OwnerUserId == me);
        if (retired == false) q = q.Where(s => s.State != Run6ReportingValues.StateRetired);
        var rows = await q.OrderBy(s => s.State == Run6ReportingValues.StateRetired).ThenBy(s => s.Name).Take(500).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<ReportScheduleView> GetAsync(Guid id, CancellationToken ct) => (await ViewsAsync([await VisibleAsync(id, track: false, ct)], ct))[0];

    // ------------------------------------------------------------------------------------------------ create (SC1)

    public async Task<ReportScheduleView> CreateAsync(ReportScheduleBody body, CancellationToken ct)
    {
        await EnsureViewAsync(ct);
        if (!await gate.HasAsync(Areas.Reports, Actions.Create, ct)) throw new ForbiddenException("Scheduling a report needs reports.create.");
        var name = (body.Name ?? string.Empty).Trim();
        if (name.Length < NameMin || name.Length > NameMax) throw new ValidationException("name", $"Enter a name of {NameMin} to {NameMax} characters.");
        var kind = string.IsNullOrWhiteSpace(body.Kind) ? Run6ReportingValues.ScheduleKindReport : body.Kind.Trim();
        var frequency = (body.Frequency ?? string.Empty).Trim();
        var format = (body.Format ?? string.Empty).Trim();
        if (format is not (Run6ReportingValues.FormatCsv or Run6ReportingValues.FormatPrintLink))
            throw Coded(422, ReportingDeliveryErrors.FormatInvalid, "format", "Choose csv or print_link.");

        Guid? savedId = null, dashboardId = null;
        IReadOnlyList<ReportSource> sources = [];
        if (kind == Run6ReportingValues.ScheduleKindExecutiveSummary)
        {
            if (format != Run6ReportingValues.FormatPrintLink)
                throw Coded(422, ReportingDeliveryErrors.FormatInvalid, "format", "The executive summary is delivered as a print link only (no CSV, no PDF).");
            if (frequency != Run6ReportingValues.FrequencyMonthly)
                throw Coded(422, ReportingDeliveryErrors.TimeInvalid, "frequency", "The executive summary is monthly.");
            dashboardId = await db.Set<Dashboard>().AsNoTracking()
                .Where(d => d.Kind == Run6ReportingValues.DashboardOperationsLeader && d.State == Run6ReportingValues.StateActive).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct)
                ?? throw Coded(422, ReportingDeliveryErrors.SourceInvalid, "dashboardId", "The operations overview is not set up for this organization.");
            if (!await gate.HasAsync(Areas.Reports, Actions.Export, ct)) throw new ForbiddenException("The executive summary needs reports.view and reports.export.");
        }
        else if (kind == Run6ReportingValues.ScheduleKindReport)
        {
            if ((body.SavedReportId is null) == (body.DashboardId is null))
                throw Coded(422, ReportingDeliveryErrors.SourceInvalid, "savedReportId", "Choose one saved report or one dashboard.");
            if (body.SavedReportId is { } sid)
            {
                var view = await saved.GetAsync(sid, ct); // 404 when the creator cannot see it
                if (view.State != Run6ReportingValues.StateActive) throw Coded(409, ReportingDeliveryErrors.SourceRetired, "savedReportId", "This report was retired.");
                var row = await db.Set<SavedReport>().AsNoTracking().SingleAsync(r => r.Id == sid, ct);
                sources = SourcesOf(row);
                savedId = sid;
            }
            else
            {
                var did = body.DashboardId!.Value;
                await dashboards.GetAsync(did, ct); // 404 when the creator cannot see it
                var d = await db.Set<Dashboard>().AsNoTracking().SingleAsync(x => x.Id == did, ct);
                if (d.State != Run6ReportingValues.StateActive) throw Coded(409, ReportingDeliveryErrors.SourceRetired, "dashboardId", "This dashboard was retired.");
                if (d.Kind == Run6ReportingValues.DashboardPersonalCopy && d.OwnerUserId != gate.ActorId)
                    throw Coded(422, ReportingDeliveryErrors.DashboardCopyNotAllowed, "dashboardId", "A personal copy is scheduled only by its owner.");
                if (format == Run6ReportingValues.FormatCsv) throw Coded(422, ReportingDeliveryErrors.FormatInvalid, "format", "A dashboard is delivered as a print link.");
                dashboardId = did;
            }
        }
        else
        {
            throw Coded(422, ReportingDeliveryErrors.SourceInvalid, "kind", "Choose report_delivery or executive_summary.");
        }

        var (dow, dom, last) = Cadence(frequency, body.DayOfWeek, body.DayOfMonth, body.LastDay == true);
        var time = ParseTime(body.TimeOfDay);
        var needsExport = format == Run6ReportingValues.FormatCsv || kind == Run6ReportingValues.ScheduleKindExecutiveSummary;
        var recipients = await RecipientsAsync(body.Recipients, sources, needsExport, format == Run6ReportingValues.FormatCsv, ct);
        if (recipients.Any(r => r != gate.ActorId) && !await gate.HasAsync(Areas.Reports, Actions.Export, ct))
            throw new ForbiddenException("Sending a report to other people needs reports.export.");
        await EnsureNameFreeAsync(name, ct);

        var now = clock.UtcNow.ToUniversalTime(); // K332: timestamptz takes an offset-zero value
        var s = new ReportSchedule
        {
            OrgId = OrgId, Id = Ids.New(), Name = name, Kind = kind, SavedReportId = savedId, DashboardId = dashboardId, Frequency = frequency, DayOfWeek = dow,
            DayOfMonth = dom, LastDay = last, TimeOfDay = time, Format = format, State = Run6ReportingValues.StateActive, OwnerUserId = gate.ActorId,
        };
        s.NextRunLocal = ScheduleSlots.Next(s, await LocalNowAsync(ct));
        db.Add(s);
        foreach (var r in recipients)
        {
            db.Add(new ReportScheduleRecipient { OrgId = OrgId, Id = Ids.New(), ScheduleId = s.Id, UserId = r, AddedBy = gate.ActorId, AddedAt = now });
        }

        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ScheduleCreated, ReportingEntityTypes.ReportSchedule, s.Id, null,
            new
            {
                name, kind, saved_report_id = savedId, dashboard_id = dashboardId, frequency, day_of_week = dow, day_of_month = dom, last_day = last,
                time_of_day = time.ToString("HH:mm", CultureInfo.InvariantCulture), format, recipient_user_ids = recipients, next_run_local = s.NextRunLocal,
            }), ct);
        return (await ViewsAsync([s], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ pause, resume, retire (SC3-SC5)

    public async Task<ReportScheduleView> PauseAsync(Guid id, ReportScheduleReasonBody body, CancellationToken ct)
    {
        var s = await ChangeableAsync(id, body.RowVersion, ct);
        var reason = Reason(body.Reason, PauseReasonMax);
        if (s.State != Run6ReportingValues.StateActive) throw Coded(409, ReportingDeliveryErrors.ScheduleState, "state", "Only an active schedule can be paused.");
        s.State = Run6ReportingValues.StatePaused;
        s.PausedReason = reason;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.SchedulePaused, ReportingEntityTypes.ReportSchedule, s.Id, new { state = Run6ReportingValues.StateActive },
            new { state = s.State }, reason), ct);
        return (await ViewsAsync([s], ct))[0];
    }

    public async Task<ReportScheduleView> ResumeAsync(Guid id, ReportScheduleReasonBody body, CancellationToken ct)
    {
        var s = await ChangeableAsync(id, body.RowVersion, ct);
        var reason = string.IsNullOrWhiteSpace(body.Reason) ? null : Reason(body.Reason, RetireReasonMax);
        if (s.State != Run6ReportingValues.StatePaused) throw Coded(409, ReportingDeliveryErrors.ScheduleState, "state", "Only a paused schedule can be resumed.");
        if (!await SourceActiveAsync(s, ct)) throw Coded(409, ReportingDeliveryErrors.SourceRetired, "state", "The schedule's report or dashboard was retired.");
        s.State = Run6ReportingValues.StateActive;
        s.PausedReason = null;
        s.NextRunLocal = ScheduleSlots.Next(s, await LocalNowAsync(ct)); // the next future slot: no replay of missed periods (BR-RPT-40)
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ScheduleResumed, ReportingEntityTypes.ReportSchedule, s.Id, new { state = Run6ReportingValues.StatePaused },
            new { state = s.State, next_run_local = s.NextRunLocal }, reason), ct);
        return (await ViewsAsync([s], ct))[0];
    }

    public async Task<ReportScheduleView> RetireAsync(Guid id, ReportScheduleReasonBody body, CancellationToken ct)
    {
        var s = await ChangeableAsync(id, body.RowVersion, ct);
        var reason = Reason(body.Reason, RetireReasonMax);
        if (s.State == Run6ReportingValues.StateRetired) throw Coded(409, ReportingDeliveryErrors.ScheduleState, "state", "This schedule is already retired.");
        var before = s.State;
        s.State = Run6ReportingValues.StateRetired;
        s.PausedReason = null;
        s.RetiredAt = clock.UtcNow;
        s.RetiredBy = gate.ActorId;
        s.RetiredReason = reason;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ScheduleRetired, ReportingEntityTypes.ReportSchedule, s.Id, new { state = before }, new { state = s.State }, reason), ct);
        return (await ViewsAsync([s], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ delivery log and the delivered file

    public async Task<IReadOnlyList<ReportDeliveryView>> DeliveriesAsync(Guid? scheduleId, bool mine, CancellationToken ct)
    {
        await EnsureViewAsync(ct);
        var me = gate.ActorId;
        var admin = await gate.HasAsync(Areas.Reports, Actions.Administer, ct);
        var q = db.Set<ReportDelivery>().AsNoTracking();
        if (scheduleId is { } sid) q = q.Where(d => d.ScheduleId == sid);
        if (mine) q = q.Where(d => d.RecipientUserId == me);
        else if (!admin)
        {
            var own = db.Set<ReportSchedule>().AsNoTracking().Where(s => s.OwnerUserId == me).Select(s => s.Id);
            q = q.Where(d => d.RecipientUserId == me || (d.ScheduleId != null && own.Contains(d.ScheduleId.Value)));
        }

        var rows = await q.OrderByDescending(d => d.DeliveredAt).ThenBy(d => d.Id).Take(500).ToListAsync(ct);
        var names = await UserNamesAsync(rows.Select(r => r.RecipientUserId), ct);
        var scheduleIds = rows.Where(r => r.ScheduleId != null).Select(r => r.ScheduleId!.Value).Distinct().ToList();
        var schedules = await db.Set<ReportSchedule>().AsNoTracking().Where(s => scheduleIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return [.. rows.Select(r => new ReportDeliveryView(r.Id, r.ScheduleId, r.ScheduleId is { } x ? schedules.GetValueOrDefault(x) : null, r.RunId, r.RecipientUserId,
            names.GetValueOrDefault(r.RecipientUserId, "Unknown"), r.PeriodKey, r.Method, r.Status, r.ReasonCode, r.RowCount, r.CostIncluded, r.DeliveredAt,
            r.Status == Run6ReportingValues.DeliveryDeliveredStatus && r.RecipientUserId == me ? ReportingDeliveryLinks.Delivery(r.Id) : null))];
    }

    /// <summary>
    /// The stored CSV of a delivery: the RECIPIENT only, and only while the recipient still holds the access the content needs (re-evaluated at
    /// opening: a revoked user, another person and another organization all get the same 404). CSE-R6-04: the recipient's CURRENT scope must
    /// still see cost (when the file holds cost columns) and prices (when it holds price columns), and its site set must be a superset of the
    /// delivery-time site set (a row written before M074 has none: the current scope must then cover every site of the organization). The file
    /// is never re-rendered.
    /// </summary>
    public async Task<(string Name, byte[] Content)> FileAsync(Guid id, CancellationToken ct)
    {
        await EnsureViewAsync(ct);
        var d = await db.Set<ReportDelivery>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || d.RecipientUserId != gate.ActorId || d.FileId is not { } fileId || d.Status != Run6ReportingValues.DeliveryDeliveredStatus)
            throw new NotFoundException("Delivery");
        if (d.SavedReportId is { } sid)
        {
            var row = await db.Set<SavedReport>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == sid, ct) ?? throw new NotFoundException("Delivery");
            DatasetScope scope;
            try
            {
                scope = await gate.ScopeAsync(ExportRule(row), null, ct); // K327: the interactive export rule, re-checked at opening
            }
            catch (DomainException e) when (e.Status == 403)
            {
                throw new NotFoundException("Delivery");
            }

            if ((d.CostIncluded && !scope.CostAllowed) || (d.PricesIncluded && !scope.PricesAllowed)) throw new NotFoundException("Delivery");
            var covered = d.SiteIds is { } delivered ? delivered.All(scope.Covers) : scope.AllSitesVisible;
            if (!covered) throw new NotFoundException("Delivery");
        }

        var f = await files.ReadAsync(fileId, ct) ?? throw new NotFoundException("Delivery");
        return (f.File.OriginalName, f.Content);
    }

    // ------------------------------------------------------------------------------------------------ the job (ReportScheduleJob)

    /// <summary>Active schedules whose next slot has come (organization-zone wall time), oldest first, at most rule max_per_cycle.</summary>
    public async Task<IReadOnlyList<Guid>> DueAsync(CancellationToken ct)
    {
        var now = await LocalNowAsync(ct);
        var max = await rules.IntAsync(ReportingDeliveryRules.ScheduleSet, ReportingDeliveryRules.MaxPerCycle, ct);
        return await db.Set<ReportSchedule>().AsNoTracking()
            .Where(s => s.State == Run6ReportingValues.StateActive && s.NextRunLocal != null && s.NextRunLocal <= now)
            .OrderBy(s => s.NextRunLocal).ThenBy(s => s.Id).Select(s => s.Id).Take(max).ToListAsync(ct);
    }

    /// <summary>
    /// The claim (D26): INSERT ... ON CONFLICT ON CONSTRAINT uq_report_schedule_run_period DO NOTHING for the latest due slot. A run already
    /// completed only moves next_run_local on; a claim of another worker that is still fresh is left alone (null); a stale claim, or a failed
    /// first attempt, is taken over once and resumes only the recipients without a delivery row. A schedule whose source was retired is paused by
    /// the system (owner told) and its run is failed.
    /// </summary>
    public async Task<ScheduleClaim?> ClaimAsync(Guid scheduleId, CancellationToken ct)
    {
        var s = await db.Set<ReportSchedule>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == scheduleId, ct);
        if (s is null || s.State != Run6ReportingValues.StateActive) return null;
        var nowLocal = await LocalNowAsync(ct);
        if (s.NextRunLocal is null || s.NextRunLocal > nowLocal) return null;
        var slot = ScheduleSlots.Latest(s, nowLocal);
        var key = slot.ToString(KeyFormat, CultureInfo.InvariantCulture);
        var now = clock.UtcNow.ToUniversalTime(); // K332: timestamptz takes an offset-zero value
        var runId = Ids.New();
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO app.report_schedule_run (org_id, id, schedule_id, period_key, status, attempt, claimed_at, created_by, updated_by)
            VALUES ({OrgId}, {runId}, {s.Id}, {key}, 'claimed', 1, {now}, {SystemActor.Id}, {SystemActor.Id})
            ON CONFLICT ON CONSTRAINT uq_report_schedule_run_period DO NOTHING
            """, ct);
        if (inserted == 0)
        {
            var run = await db.Set<ReportScheduleRun>().AsNoTracking().SingleAsync(r => r.ScheduleId == s.Id && r.PeriodKey == key, ct);
            var timeout = await rules.IntAsync(ReportingDeliveryRules.ScheduleSet, ReportingDeliveryRules.ClaimTimeoutMinutes, ct);
            var taken = run.Status switch
            {
                Run6ReportingValues.RunClaimed when run.ClaimedAt < now.AddMinutes(-timeout) => await db.Database.ExecuteSqlAsync($"""
                    UPDATE app.report_schedule_run SET claimed_at = {now}, row_version = row_version + 1, updated_by = {SystemActor.Id}, updated_at = {now}
                    WHERE id = {run.Id} AND status = 'claimed' AND row_version = {run.RowVersion}
                    """, ct),
                Run6ReportingValues.RunFailed when run.Attempt < Run6ReportingValues.ScheduleRunMaxAttempts => await db.Database.ExecuteSqlAsync($"""
                    UPDATE app.report_schedule_run SET status = 'claimed', attempt = attempt + 1, claimed_at = {now}, finished_at = NULL, error_type = NULL,
                      row_version = row_version + 1, updated_by = {SystemActor.Id}, updated_at = {now}
                    WHERE id = {run.Id} AND status = 'failed' AND row_version = {run.RowVersion}
                    """, ct),
                _ => 0,
            };
            if (run.Status == Run6ReportingValues.RunCompleted || (run.Status == Run6ReportingValues.RunFailed && taken == 0))
            {
                await AdvanceAsync(s, nowLocal, ct); // the period is done: only the next slot moves on
                return null;
            }

            if (taken == 0) return null; // another worker holds a fresh claim
            runId = run.Id;
        }

        if (!await SourceActiveAsync(s, ct))
        {
            await SystemPauseAsync(s, "The schedule's report or dashboard was retired.", ct);
            await FailAsync(runId, Run6ReportingValues.ReasonSourceRetired, ct);
            return null;
        }

        var recipients = await db.Set<ReportScheduleRecipient>().AsNoTracking().Where(r => r.ScheduleId == s.Id && r.RemovedAt == null)
            .OrderBy(r => r.AddedAt).ThenBy(r => r.Id).Select(r => r.UserId).ToListAsync(ct);
        return new ScheduleClaim(runId, s.Id, key, recipients);
    }

    /// <summary>
    /// One recipient of one claimed run, in its own scope (the caller's unit of work). The recipient is evaluated as THAT user BEFORE any content
    /// is built; a recipient who already has a delivery row for the run is left alone (a retried run delivers nothing twice).
    /// </summary>
    public async Task<RecipientOutcome> DeliverAsync(ScheduleClaim claim, Guid userId, CancellationToken ct)
    {
        // CO-R7-11 (CSE-R6-22): a retried run keeps the recipient's first outcome (any delivered row wins, then skipped, then failed);
        // nothing is sent or recorded twice
        var earlier = await db.Set<ReportDelivery>().AsNoTracking().Where(d => d.RunId == claim.RunId && d.RecipientUserId == userId).Select(d => d.Status).ToListAsync(ct);
        if (earlier.Count > 0)
        {
            return earlier.Contains(Run6ReportingValues.DeliveryDeliveredStatus) ? RecipientOutcome.AlreadyDone
                : earlier.Any(st => st is Run6ReportingValues.DeliverySkippedInactive or Run6ReportingValues.DeliverySkippedNoAccess) ? RecipientOutcome.Skipped
                : RecipientOutcome.Failed;
        }

        var s = await db.Set<ReportSchedule>().AsNoTracking().SingleAsync(x => x.Id == claim.ScheduleId, ct);
        var user = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Id, u.FullName, u.Status }).SingleOrDefaultAsync(ct);
        if (user is null || user.Status != "active")
            return await SkipAsync(claim, s, userId, Run6ReportingValues.DeliverySkippedInactive, Run6ReportingValues.ReasonRecipientInactive, drop: true, user?.FullName, ct);

        gate.ActAsRecipient(userId);
        var csv = s.Format == Run6ReportingValues.FormatCsv;
        var needsExport = csv || s.Kind == Run6ReportingValues.ScheduleKindExecutiveSummary;
        if (!await gate.HasAsync(Areas.Reports, Actions.View, ct) || (needsExport && !await gate.HasAsync(Areas.Reports, Actions.Export, ct)))
            return await SkipAsync(claim, s, userId, Run6ReportingValues.DeliverySkippedNoAccess, Run6ReportingValues.ReasonAccessLost, drop: true, user.FullName, ct);

        // K327 (RS5, stricter wins): a scheduled CSV checks the SAME rule as an interactive export for THIS recipient (reports.export plus the
        // source area's export verb at the sites in scope, ReportBuilder.ExportSources); failing it is skipped and logged like lost access
        if (csv && s.SavedReportId is { } csvSource && !await ExportAllowedAsync(csvSource, ct))
            return await SkipAsync(claim, s, userId, Run6ReportingValues.DeliverySkippedNoAccess, Run6ReportingValues.ReasonAccessLost, drop: true, user.FullName, ct);

        Content content;
        try
        {
            content = await BuildAsync(s, claim, ct);
        }
        catch (DomainException e) when (e.Status is 403 or 404)
        {
            // R3_03a: the report cannot be built for this recipient (no source verb, or a site filter outside the recipient's scope, 404):
            // skipped and recorded (skipped_no_access / no_source_access), no file, never delivered; the other recipients carry on
            log.LogWarning("Report schedule {ScheduleId} run {RunId}: recipient {UserId} skipped, the report is outside their scope ({Status})", s.Id, claim.RunId, userId, e.Status);
            return await SkipAsync(claim, s, userId, Run6ReportingValues.DeliverySkippedNoAccess, Run6ReportingValues.ReasonNoSourceAccess, drop: false, user.FullName, ct);
        }
        catch (CodedException e) when (e.Status == 422)
        {
            // the cap (export_too_large, or more than queue_rows): never a truncated file; the owner sees the failed row in the log
            await RecordAsync(claim, s, userId, null, Run6ReportingValues.DeliveryFailed, Run6ReportingValues.ReasonExportTooLarge, null, null, null, false, null, ct);
            await AuditAsync(claim, s, userId, Run6ReportingValues.DeliveryFailed, Run6ReportingValues.ReasonExportTooLarge, [], null, false, ct);
            return RecipientOutcome.Failed;
        }

        var primary = Ids.New();
        Guid? fileId = null;
        if (content.Csv is { } bytes)
        {
            var stem = Regex(s.Name);
            fileId = (await files.StoreAsync($"{stem}-{claim.PeriodKey.Replace(':', '-')}.csv", "text/csv", bytes, "report_delivery", primary, ct)).Id;
        }

        var data = new Dictionary<string, string>
        {
            ["report"] = content.Title, ["period"] = claim.PeriodKey.Replace('T', ' '), ["link"] = ReportingDeliveryLinks.Delivery(primary), ["asof"] = content.AsOf,
        };
        var notified = await notifier.NotifyAsync(new NotifyRequest(ReportingDeliveryNotificationTypes.ReportDelivered, [userId], data, ReportingEntityTypes.ReportSchedule, s.Id,
            $"report_delivery:{claim.RunId}"), ct);
        var n = notified.Recipients.FirstOrDefault();
        var methods = new List<string>();
        if (fileId is { } fid)
        {
            await RecordAsync(claim, s, userId, Run6ReportingValues.MethodCsvFile, Run6ReportingValues.DeliveryDeliveredStatus, null, content.Rows, content.Hash, fid,
                content.Cost, n?.NotificationId, ct, primary, content.Sites, content.Prices);
            methods.Add(Run6ReportingValues.MethodCsvFile);
        }

        if (n is not null)
        {
            await RecordAsync(claim, s, userId, Run6ReportingValues.MethodInApp, Run6ReportingValues.DeliveryDeliveredStatus, null, content.Rows, content.Hash, null,
                content.Cost, n.NotificationId, ct, fileId is null ? primary : null);
            methods.Add(Run6ReportingValues.MethodInApp);
            if (n.EmailOutcome is "queued" or "deferred")
            {
                await RecordAsync(claim, s, userId, Run6ReportingValues.MethodEmailEnqueued, Run6ReportingValues.DeliveryDeliveredStatus, null, content.Rows, content.Hash, null,
                    content.Cost, n.NotificationId, ct);
                methods.Add(Run6ReportingValues.MethodEmailEnqueued);
            }
            else
            {
                log.LogInformation("Report schedule {ScheduleId}: the email to a recipient was not enqueued ({Outcome})", s.Id, n.EmailOutcome);
            }
        }

        await AuditAsync(claim, s, userId, Run6ReportingValues.DeliveryDeliveredStatus, null, methods, content.Rows, content.Cost, ct);
        return RecipientOutcome.Delivered;
    }

    /// <summary>The run is completed with its counts; the schedule moves to its next slot.</summary>
    public async Task CompleteAsync(ScheduleClaim claim, int delivered, int skipped, int failed, CancellationToken ct)
    {
        var now = clock.UtcNow.ToUniversalTime(); // K332: timestamptz takes an offset-zero value
        var total = Math.Max(claim.Recipients.Count, delivered + skipped + failed);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE app.report_schedule_run SET status = 'completed', finished_at = {now}, recipient_count = {total}, delivered_count = {delivered}, skipped_count = {skipped},
              failed_count = {failed}, row_version = row_version + 1, updated_by = {SystemActor.Id}, updated_at = {now}
            WHERE id = {claim.RunId} AND status = 'claimed'
            """, ct);
        var s = await db.Set<ReportSchedule>().AsNoTracking().SingleAsync(x => x.Id == claim.ScheduleId, ct);
        if (s.State == Run6ReportingValues.StateRetired) return;
        await AdvanceAsync(s, await LocalNowAsync(ct), ct, now);
    }

    /// <summary>
    /// R4_05: a schedule whose report cannot be built for ANYONE (its saved report filters on a site that is not, or no longer, an active
    /// site of the organization) fails the run as a whole with a reason and tells the owner (in-app + enqueued email, a link only); a
    /// recipient-level scope gap stays a per-recipient skipped_no_access (DeliverAsync). True when the run was failed here.
    /// </summary>
    public async Task<bool> FailIfUnbuildableAsync(ScheduleClaim claim, CancellationToken ct)
    {
        var s = await db.Set<ReportSchedule>().AsNoTracking().SingleAsync(x => x.Id == claim.ScheduleId, ct);
        if (s.SavedReportId is not { } rid) return false;
        var row = await db.Set<SavedReport>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == rid, ct);
        if (row is null) return false;
        var spec = ReportBuilder.Parse(JsonNode.Parse(row.Spec) as JsonObject);
        var named = new HashSet<Guid>();
        // CO-R7-11 (F4): only a narrowing filter (eq / in, the ReportBuilder site-filter rule) names sites that must be active; an exclusion
        // operator reads nothing from the site it names, so the report can still be built
        foreach (var f in spec.Filters.Where(f => f.Column == "site" && f.Op is "eq" or "in"))
        {
            var values = f.Value is JsonArray a ? a.ToList() : new List<JsonNode?> { f.Value };
            foreach (var v in values) if (v is JsonValue jv && jv.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id)) named.Add(id);
        }

        if (named.Count == 0) return false;
        var live = await (from site in db.Set<Site>().AsNoTracking()
                          join n in db.Set<LocationNode>().AsNoTracking() on site.Id equals n.Id
                          where named.Contains(site.Id) && n.Status == "active"
                          select site.Id).CountAsync(ct);
        if (live == named.Count) return false;

        await FailAsync(claim.RunId, Run6ReportingValues.ReasonSiteUnknown, ct);
        log.LogWarning("Report schedule {ScheduleId} run {RunId} failed: its saved report filters on a site that is not an active site of the organization", s.Id, claim.RunId);
        var data = new Dictionary<string, string> { ["schedule"] = s.Name, ["link"] = $"/reports/schedules/{s.Id}" };
        await notifier.NotifyAsync(new NotifyRequest(ReportingDeliveryNotificationTypes.ScheduleFailed, [s.OwnerUserId], data, ReportingEntityTypes.ReportSchedule, s.Id,
            $"report_schedule_failed:{claim.RunId:N}"), ct);
        return true;
    }

    /// <summary>A run that failed as a whole (error type only, never content); retried once on the next cycle.</summary>
    public Task FailAsync(Guid runId, string errorType, CancellationToken ct)
    {
        var now = clock.UtcNow.ToUniversalTime(); // K332: timestamptz takes an offset-zero value
        var type = errorType.Length > 80 ? errorType[..80] : errorType;
        return db.Database.ExecuteSqlAsync($"""
            UPDATE app.report_schedule_run SET status = 'failed', finished_at = {now}, error_type = {type}, row_version = row_version + 1, updated_by = {SystemActor.Id}, updated_at = {now}
            WHERE id = {runId} AND status = 'claimed'
            """, ct);
    }

    // ------------------------------------------------------------------------------------------------ content per recipient

    /// <summary>The built content; <see cref="Sites"/> and <see cref="Prices"/> are the delivery-time scope of a CSV file (CSE-R6-04).</summary>
    private sealed record Content(string Title, byte[]? Csv, int Rows, string Hash, bool Cost, string AsOf, Guid[]? Sites = null, bool Prices = false);

    private async Task<Content> BuildAsync(ReportSchedule s, ScheduleClaim claim, CancellationToken ct)
    {
        var asOf = clock.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";
        if (s.Kind == Run6ReportingValues.ScheduleKindExecutiveSummary)
        {
            var slot = DateTime.ParseExact(claim.PeriodKey, KeyFormat, CultureInfo.InvariantCulture);
            var month = new DateOnly(slot.Year, slot.Month, 1).AddMonths(-1); // the closed month before the send
            var view = await summaries.BuildAsync(month, null, ct);
            var json = JsonSerializer.Serialize(view.Tiles);
            return new Content(view.Title, null, view.Tiles.Count, Sha(Encoding.UTF8.GetBytes(json)), view.Tiles.Any(t => t.Code.StartsWith("cost.", StringComparison.Ordinal) && t.Value is not null),
                view.AsOfText);
        }

        if (s.DashboardId is { } did)
        {
            var d = await db.Set<Dashboard>().AsNoTracking().SingleAsync(x => x.Id == did, ct);
            await gate.ScopeAsync(new ReportSource(Areas.Reports, Actions.View), null, ct);
            var tiles = await db.Set<DashboardTile>().AsNoTracking().Where(t => t.DashboardId == did && t.RemovedAt == null).Select(t => t.Id).OrderBy(t => t).ToListAsync(ct);
            return new Content(d.Name, null, tiles.Count, Sha(Encoding.UTF8.GetBytes($"{did}|{claim.PeriodKey}|{string.Join(',', tiles)}")), false, asOf);
        }

        var row = await db.Set<SavedReport>().AsNoTracking().SingleAsync(r => r.Id == s.SavedReportId, ct);
        var spec = ReportBuilder.Parse(JsonNode.Parse(row.Spec) as JsonObject);
        if (s.Format == Run6ReportingValues.FormatCsv)
        {
            // K327: the interactive export rule for this recipient (reports.export plus the source area's export verb)
            var ds = ReportDatasets.Find(spec.Dataset) ?? throw new CodedException(422, ReportingErrors.DatasetUnknown, "The saved report's dataset is no longer in the catalog.");
            var compiled = await builder.CompileAsync(spec, SpecMode.Saved, null, null, ReportBuilder.ExportSources(ds), ct);
            var stream = await builder.ExportAsync(compiled, "saved:" + row.Id, "saved-report-" + row.Id.ToString("N")[..12], ct, commit: false); // CSE-R6-44: one unit of work
            var count = 0;
            async IAsyncEnumerable<IReadOnlyList<object?>> Counted()
            {
                await foreach (var r in stream.Rows.WithCancellation(ct))
                {
                    count++;
                    yield return r;
                }
            }

            using var ms = new MemoryStream();
            await CsvStreamWriter.WriteAsync(ms, stream.Header, Counted(), ct);
            var bytes = ms.ToArray();
            // CSE-R6-04: the sites whose rows the file holds (every organization site when the scope is all sites), re-checked at opening
            // CR_06: the file covers the report's site filter within the recipient's scope (all scope sites only when unfiltered)
            var scopeSites = compiled.Scope.Sites is { } some ? some.ToArray() : (await gate.OrgSitesAsync(ct)).ToArray();
            var sites = (compiled.SiteFilter is { } filter ? scopeSites.Intersect(filter) : scopeSites).Order().ToArray();
            if (sites.Length == 0) sites = scopeSites.Order().ToArray(); // R3_03b: never an empty site set (the recipient's scope sites)
            return new Content(row.Name, bytes, count, Sha(bytes), compiled.ReportColumns.Any(c => c.Cost), asOf, sites, compiled.ReportColumns.Any(c => c.Price));
        }

        var print = await builder.CompileAsync(spec, SpecMode.Saved, null, null, null, ct);
        var run = await builder.RunAsync(print, row.Id.ToString(), row.Name, 1, 1, true, ct, print: true);
        var text = string.Join('\n', run.Rows.Select(r => r.ToJsonString()));
        return new Content(row.Name, null, run.Total, Sha(Encoding.UTF8.GetBytes(text)), print.ReportColumns.Any(c => c.Cost), asOf);
    }

    // ------------------------------------------------------------------------------------------------ skips, rows, audit

    private async Task<RecipientOutcome> SkipAsync(ScheduleClaim claim, ReportSchedule s, Guid userId, string status, string reason, bool drop, string? name, CancellationToken ct)
    {
        await RecordAsync(claim, s, userId, null, status, reason, null, null, null, false, null, ct);
        if (drop)
        {
            var line = await db.Set<ReportScheduleRecipient>().SingleOrDefaultAsync(r => r.ScheduleId == s.Id && r.UserId == userId && r.RemovedAt == null, ct);
            if (line is not null)
            {
                line.RemovedAt = clock.UtcNow;
                line.RemovedReason = reason == Run6ReportingValues.ReasonRecipientInactive ? Run6ReportingValues.ReasonRecipientInactive : Run6ReportingValues.ReasonAccessLost;
                await SaveAsync(ct);
                var data = new Dictionary<string, string>
                {
                    ["schedule"] = s.Name, ["person"] = name ?? "A recipient", ["reason"] = reason == Run6ReportingValues.ReasonRecipientInactive ? "is no longer active" : "no longer has access",
                    ["link"] = $"/reports/schedules/{s.Id}",
                };
                await notifier.NotifyAsync(new NotifyRequest(ReportingDeliveryNotificationTypes.RecipientDropped, [s.OwnerUserId], data, ReportingEntityTypes.ReportSchedule, s.Id,
                    $"report_schedule_dropped:{s.Id}:{userId:N}"), ct);
            }
        }

        await AuditAsync(claim, s, userId, status, reason, [], null, false, ct);
        log.LogInformation("Report schedule {ScheduleId}: a recipient was skipped ({Reason})", s.Id, reason);
        return RecipientOutcome.Skipped;
    }

    private async Task RecordAsync(ScheduleClaim claim, ReportSchedule s, Guid userId, string? method, string status, string? reason, int? rows, string? hash, Guid? fileId,
        bool cost, Guid? notificationId, CancellationToken ct, Guid? id = null, Guid[]? sites = null, bool prices = false)
    {
        var now = clock.UtcNow.ToUniversalTime(); // K332: timestamptz takes an offset-zero value
        var d = new ReportDelivery
        {
            OrgId = OrgId, Id = id ?? Ids.New(), ScheduleId = s.Id, RunId = claim.RunId, RecipientUserId = userId, SavedReportId = s.SavedReportId, DashboardId = s.DashboardId,
            PeriodKey = claim.PeriodKey, Method = method, Status = status, ReasonCode = reason, RowCount = rows, ContentHash = hash, FileId = fileId, CostIncluded = cost,
            SiteIds = sites, PricesIncluded = prices,
            NotificationId = status == Run6ReportingValues.DeliveryDeliveredStatus ? notificationId : null, DeliveredAt = now, CreatedAt = now, CreatedBy = SystemActor.Id,
        };
        db.Add(d);
        await db.SaveChangesAsync(ct);
        await stamper.StampAsync(Run6ReportingValues.RecordTypeReportDelivery, d.Id, now, ct);
    }

    private Task AuditAsync(ScheduleClaim claim, ReportSchedule s, Guid userId, string status, string? reason, IReadOnlyList<string> methods, int? rows, bool cost, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(ReportingEvents.DeliveryRecorded, ReportingEntityTypes.ReportSchedule, s.Id, null,
            new { schedule_id = s.Id, run_id = claim.RunId, period = claim.PeriodKey, recipient_user_id = userId, methods, status, reason, row_count = rows, cost_included = cost }), ct);

    private async Task SystemPauseAsync(ReportSchedule s, string reason, CancellationToken ct)
    {
        var row = await db.Set<ReportSchedule>().SingleAsync(x => x.Id == s.Id, ct);
        if (row.State != Run6ReportingValues.StateActive) return;
        row.State = Run6ReportingValues.StatePaused;
        row.PausedReason = reason;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.SchedulePaused, ReportingEntityTypes.ReportSchedule, s.Id, new { state = Run6ReportingValues.StateActive },
            new { state = row.State, actor = "system job" }, reason), ct);
        log.LogWarning("Report schedule {ScheduleId} paused by the system: its source was retired", s.Id);
    }

    /// <summary>
    /// The next slot after now (organization wall time). K332: next_run_local is a timestamp (no time zone) column; EF maps a raw DateTime parameter to timestamptz by
    /// default (an Unspecified kind is then refused with ArgumentException), so the wall time goes in as an explicitly typed timestamp parameter.
    /// </summary>
    private async Task AdvanceAsync(ReportSchedule s, DateTime nowLocal, CancellationToken ct, DateTimeOffset? lastRun = null)
    {
        var next = ScheduleSlots.Next(s, nowLocal);
        var now = clock.UtcNow.ToUniversalTime(); // K332: timestamptz takes an offset-zero value
        var parameters = new object[]
        {
            new Npgsql.NpgsqlParameter("next", NpgsqlTypes.NpgsqlDbType.Timestamp) { Value = ScheduleSlots.Wall(next) },
            new Npgsql.NpgsqlParameter("ran", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = lastRun is { } r ? r.ToUniversalTime() : DBNull.Value },
            new Npgsql.NpgsqlParameter("by", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = SystemActor.Id },
            new Npgsql.NpgsqlParameter("at", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = now },
            new Npgsql.NpgsqlParameter("id", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = s.Id },
        };
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE app.report_schedule SET next_run_local = @next, last_run_at = coalesce(@ran, last_run_at), row_version = row_version + 1, updated_by = @by, updated_at = @at
            WHERE id = @id AND state <> 'retired' AND (next_run_local IS NULL OR next_run_local < @next)
            """, parameters, ct);
    }

    // ------------------------------------------------------------------------------------------------ validation helpers

    private async Task<List<Guid>> RecipientsAsync(IReadOnlyList<Guid>? raw, IReadOnlyList<ReportSource> sources, bool needsExport, bool csvExport, CancellationToken ct)
    {
        var ids = (raw ?? []).Distinct().ToList();
        if (ids.Count == 0) throw Coded(422, ReportingDeliveryErrors.RecipientInvalid, "recipients", "Choose at least one person (recipients are users of the organization).");
        var max = await rules.IntAsync(ReportingDeliveryRules.ScheduleSet, ReportingDeliveryRules.MaxRecipients, ct);
        if (ids.Count > max) throw Coded(422, ReportingDeliveryErrors.RecipientsTooMany, "recipients", $"A schedule has at most {max} recipients.");
        var users = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id) && u.Id != SystemActor.Id).Select(u => new { u.Id, u.FullName, u.Status }).ToListAsync(ct);
        var unknown = ids.Where(i => users.All(u => u.Id != i || u.Status != "active")).ToList();
        if (unknown.Count > 0)
            throw Coded(422, ReportingDeliveryErrors.RecipientInvalid, "recipients", $"Every recipient must be an active user of this organization: {string.Join(", ", unknown)}.", unknown);

        var needed = new List<ReportSource>(sources);
        if (needsExport) needed.Add(new ReportSource(Areas.Reports, Actions.Export));
        if (csvExport) needed.AddRange(sources.Select(x => x.Area).Where(a => a != Areas.Reports).Distinct().Select(a => new ReportSource(a, Actions.Export))); // K327
        var refused = new List<Guid>();
        foreach (var id in ids)
        {
            try
            {
                await gate.ScopeAsync(needed.Count == 0 ? [new ReportSource(Areas.Reports, Actions.View)] : needed, new ReportPrincipal(id), ct);
            }
            catch (DomainException e) when (e.Status == 403)
            {
                refused.Add(id);
            }
        }

        if (refused.Count > 0)
        {
            var names = users.Where(u => refused.Contains(u.Id)).Select(u => $"{u.FullName} ({u.Id})");
            throw Coded(422, ReportingDeliveryErrors.RecipientNoAccess, "recipients",
                $"These people cannot see this content (reports.view{(needsExport ? ", reports.export" : string.Empty)} and the report's source permission at a site are needed): {string.Join(", ", names)}.",
                refused);
        }

        return ids;
    }

    private static (short? Dow, short? Dom, bool Last) Cadence(string frequency, int? dow, int? dom, bool last)
    {
        switch (frequency)
        {
            case Run6ReportingValues.FrequencyDaily when dow is null && dom is null && !last:
                return (null, null, false);
            case Run6ReportingValues.FrequencyWeekly when dow is >= 1 and <= 7 && dom is null && !last:
                return ((short)dow.Value, null, false);
            case Run6ReportingValues.FrequencyMonthly when dow is null && (last ? dom is null : dom is >= 1 and <= Run6ReportingValues.ScheduleMaxDayOfMonth):
                return (null, last ? null : (short)dom!.Value, last);
            case Run6ReportingValues.FrequencyDaily or Run6ReportingValues.FrequencyWeekly or Run6ReportingValues.FrequencyMonthly:
                throw Coded(422, ReportingDeliveryErrors.TimeInvalid, "dayOfMonth",
                    $"Daily takes no day; weekly takes a day of the week 1 (Monday) to 7; monthly takes a day 1 to {Run6ReportingValues.ScheduleMaxDayOfMonth} or Last day.");
            default:
                throw Coded(422, ReportingDeliveryErrors.TimeInvalid, "frequency", "Choose daily, weekly or monthly.");
        }
    }

    private static TimeOnly ParseTime(string? text)
    {
        if (text is null || !TimeOnly.TryParseExact(text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            throw Coded(422, ReportingDeliveryErrors.TimeInvalid, "timeOfDay", "Give the time of day as HH:mm (organization time zone, whole minutes).");
        return t;
    }

    private static string Reason(string? reason, int max)
    {
        var r = (reason ?? string.Empty).Trim();
        if (r.Length < ReasonMin || r.Length > max) throw new ValidationException("reason", $"Enter a reason of {ReasonMin} to {max} characters.");
        return r;
    }

    private async Task EnsureNameFreeAsync(string name, CancellationToken ct)
    {
        var key = name.ToLowerInvariant();
        if (await db.Set<ReportSchedule>().AsNoTracking().AnyAsync(s => s.State != Run6ReportingValues.StateRetired && s.Name.Trim().ToLower() == key, ct))
            throw Coded(409, ReportingDeliveryErrors.NameTaken, "name", "Another schedule already has this name.");
    }

    private async Task EnsureViewAsync(CancellationToken ct)
    {
        if (!await gate.HasAsync(Areas.Reports, Actions.View, ct)) throw new ForbiddenException("Report schedules need reports.view.");
    }

    /// <summary>The owner, a reports administrator or a live recipient sees a schedule; anyone else (and another organization) gets 404.</summary>
    private async Task<ReportSchedule> VisibleAsync(Guid id, bool track, CancellationToken ct)
    {
        await EnsureViewAsync(ct);
        var q = db.Set<ReportSchedule>().Where(s => s.Id == id);
        var s = await (track ? q : q.AsNoTracking()).SingleOrDefaultAsync(ct) ?? throw new NotFoundException(Entity);
        var me = gate.ActorId;
        if (s.OwnerUserId == me || await gate.HasAsync(Areas.Reports, Actions.Administer, ct)) return s;
        if (await db.Set<ReportScheduleRecipient>().AsNoTracking().AnyAsync(r => r.ScheduleId == id && r.UserId == me && r.RemovedAt == null, ct)) return s;
        throw new NotFoundException(Entity);
    }

    private async Task<ReportSchedule> ChangeableAsync(Guid id, int? rowVersion, CancellationToken ct)
    {
        var s = await VisibleAsync(id, track: true, ct);
        if (s.OwnerUserId != gate.ActorId && !await gate.HasAsync(Areas.Reports, Actions.Edit, ct) && !await gate.HasAsync(Areas.Reports, Actions.Administer, ct))
            throw new ForbiddenException("Only the schedule's owner, reports.edit or reports.administer can change it.");
        if (rowVersion is null) throw new ValidationException("rowVersion", "Send the row version you read.");
        if (rowVersion != s.RowVersion) throw new ConflictException("This schedule was changed by someone else. Reload it and try again.");
        return s;
    }

    private async Task<bool> SourceActiveAsync(ReportSchedule s, CancellationToken ct) =>
        s.SavedReportId is { } sid
            ? await db.Set<SavedReport>().AsNoTracking().AnyAsync(r => r.Id == sid && r.State == Run6ReportingValues.StateActive, ct)
            : await db.Set<Dashboard>().AsNoTracking().AnyAsync(d => d.Id == s.DashboardId && d.State == Run6ReportingValues.StateActive, ct);

    /// <summary>K327: the sources plus the interactive export rule (reports.export and the source area's export verb, ReportBuilder.ExportSources).</summary>
    private static IReadOnlyList<ReportSource> ExportRule(SavedReport row) =>
        [.. SourcesOf(row), .. ReportBuilder.ExportSources(ReportDatasets.Find(row.DatasetCode)!)];

    /// <summary>K327: whether the evaluated principal (the recipient in the job) passes the export rule of the saved report at a site or more.</summary>
    private async Task<bool> ExportAllowedAsync(Guid savedReportId, CancellationToken ct)
    {
        var row = await db.Set<SavedReport>().AsNoTracking().SingleAsync(r => r.Id == savedReportId, ct);
        try
        {
            await gate.ScopeAsync(ExportRule(row), null, ct);
            return true;
        }
        catch (DomainException e) when (e.Status == 403)
        {
            return false;
        }
    }

    private static IReadOnlyList<ReportSource> SourcesOf(SavedReport row) =>
        ReportDatasets.Find(row.DatasetCode)?.Sources ?? throw new CodedException(422, ReportingErrors.DatasetUnknown, "The saved report's dataset is no longer in the catalog.");

    /// <summary>The organization-zone wall time now (Data/BusinessDate rule: the organization's default time zone).</summary>
    private async Task<DateTime> LocalNowAsync(CancellationToken ct)
    {
        var now = clock.UtcNow.ToUniversalTime();
        return ScheduleSlots.Wall(await db.Database.SqlQuery<DateTime>(
            $"SELECT ({now} AT TIME ZONE o.default_time_zone) AS \"Value\" FROM platform.organization o WHERE o.id = {OrgId}").SingleAsync(ct)); // K332
    }

    private async Task<Dictionary<Guid, string>> UserNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Set<AppUser>().AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    private async Task<List<ReportScheduleView>> ViewsAsync(IReadOnlyList<ReportSchedule> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var lines = await db.Set<ReportScheduleRecipient>().AsNoTracking().Where(r => ids.Contains(r.ScheduleId)).ToListAsync(ct);
        var names = await UserNamesAsync(lines.Select(l => l.UserId).Concat(rows.Select(r => r.OwnerUserId)), ct);
        var lastRuns = await db.Set<ReportScheduleRun>().AsNoTracking().Where(r => ids.Contains(r.ScheduleId) && r.Status == Run6ReportingValues.RunCompleted)
            .GroupBy(r => r.ScheduleId).Select(g => g.OrderByDescending(r => r.ClaimedAt).First()).ToListAsync(ct);
        return [.. rows.Select(s =>
        {
            var skipped = lastRuns.FirstOrDefault(r => r.ScheduleId == s.Id)?.SkippedCount ?? 0;
            var recipients = lines.Where(l => l.ScheduleId == s.Id).OrderBy(l => l.AddedAt)
                .Select(l => new ReportScheduleRecipientView(l.UserId, names.GetValueOrDefault(l.UserId, "Unknown"), l.RemovedAt == null, l.RemovedReason, l.RemovedAt)).ToList();
            return new ReportScheduleView(s.Id, s.Name, s.Kind, s.SavedReportId, s.DashboardId, s.Frequency, s.DayOfWeek, s.DayOfMonth, s.LastDay,
                s.TimeOfDay.ToString("HH:mm", CultureInfo.InvariantCulture), s.Format, s.State, s.PausedReason, s.OwnerUserId, names.GetValueOrDefault(s.OwnerUserId, "Unknown"),
                s.NextRunLocal, s.LastRunAt, recipients, skipped, skipped == 0 ? null : $"{skipped} recipient{(skipped == 1 ? string.Empty : "s")} skipped", s.RetiredAt, s.RetiredReason,
                s.RowVersion);
        })];
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505", ConstraintName: Run6ReportingValues.ScheduleNameUnique })
        {
            throw Coded(409, ReportingDeliveryErrors.NameTaken, "name", "Another schedule already has this name.");
        }
    }

    private Guid OrgId => db.ScopeOrgId ?? throw new TenantContextRequiredException();

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Regex(string name)
    {
        var s = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-').ToArray()).Trim('-');
        return s.Length == 0 ? "report" : s.Length > 60 ? s[..60] : s;
    }

    private static CodedException Coded(int status, string code, string field, string message, IReadOnlyList<Guid>? ids = null)
    {
        var ext = new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { [field] = [message] } };
        if (ids is not null) ext["userIds"] = ids;
        return new CodedException(status, code, message, ext);
    }
}

/// <summary>
/// The due slots of a schedule in organization-zone wall time (RPT-03: daily, weekly on an ISO day, monthly on a day 1-28 or the last day,
/// at a whole minute). <see cref="Latest"/> is the newest slot at or before now (a missed period is delivered once, for the latest due period
/// only); <see cref="Next"/> the first slot after now.
/// </summary>
public static class ScheduleSlots
{
    private const int MaxScanDays = 400;

    public static DateTime Latest(ReportSchedule s, DateTime now)
    {
        for (var i = 0; i <= MaxScanDays; i++)
        {
            var day = now.Date.AddDays(-i);
            if (!Matches(s, day)) continue;
            var slot = day + s.TimeOfDay.ToTimeSpan();
            if (slot <= now) return Wall(slot);
        }

        return Wall(now.Date + s.TimeOfDay.ToTimeSpan());
    }

    public static DateTime Next(ReportSchedule s, DateTime now)
    {
        for (var i = 0; i <= MaxScanDays; i++)
        {
            var day = now.Date.AddDays(i);
            if (!Matches(s, day)) continue;
            var slot = day + s.TimeOfDay.ToTimeSpan();
            if (slot > now) return Wall(slot);
        }

        return Wall(now.Date.AddDays(1) + s.TimeOfDay.ToTimeSpan());
    }

    private static bool Matches(ReportSchedule s, DateTime day) => s.Frequency switch
    {
        Run6ReportingValues.FrequencyDaily => true,
        Run6ReportingValues.FrequencyWeekly => IsoDay(day) == s.DayOfWeek,
        Run6ReportingValues.FrequencyMonthly => s.LastDay ? day.Day == DateTime.DaysInMonth(day.Year, day.Month) : day.Day == s.DayOfMonth,
        _ => false,
    };

    /// <summary>K332: next_run_local is `timestamp` (organization wall time, M072): always written with DateTimeKind.Unspecified, so Npgsql binds it as timestamp.</summary>
    public static DateTime Wall(DateTime local) => DateTime.SpecifyKind(local, DateTimeKind.Unspecified);

    private static int IsoDay(DateTime d) => d.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)d.DayOfWeek;
}
