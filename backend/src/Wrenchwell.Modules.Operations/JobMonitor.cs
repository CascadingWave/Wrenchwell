using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Operations;

/// <summary>
/// Background job monitor (scr-plt-jobs-list, PLT-06). Lists the organization's own jobs from app.background_job_record
/// (platform jobs without an organization live in platform.platform_job_record and are never read here; another
/// organization's job id answers not found). A store that cannot be read is reported as unavailable, never as an
/// empty list. Retry re-queues the same record (one outcome record); cancel stops a queued job.
/// </summary>
public sealed class JobMonitor(AppDbContext db, IAuditWriter audit, IClock clock)
{
    /// <summary>
    /// Server sort (UX1 contract E): kind, status and the three times. Default (no sort): failures first, then newest; an
    /// explicit sort is the person's own order (sorting by status still groups the failures).
    /// </summary>
    private static readonly SortMap<BackgroundJobRecord> ListSorts = SortMap<BackgroundJobRecord>.By(j => j.Id)
        .Key("kind", j => j.JobKind).Key("status", j => j.Status).Key("queuedAt", j => j.QueuedAt).Key("startedAt", j => j.StartedAt).Key("finishedAt", j => j.FinishedAt);

    public Task<JobPage> ListAsync(string? status, string? kind, string? search, int page, int pageSize, CancellationToken ct = default) =>
        ListAsync(status, kind, search, page, pageSize, SortRequest.None, ct);

    public async Task<JobPage> ListAsync(string? status, string? kind, string? search, int page, int pageSize, SortRequest? sort, CancellationToken ct = default)
    {
        ListSort.Parse(sort, ListSorts.Keys); // a bad sort is a 422 before the store is read, never "unavailable"
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 200);
        try
        {
            var q = db.Set<BackgroundJobRecord>().AsNoTracking();
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(j => j.Status == status);
            if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(j => j.JobKind == kind);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                q = q.Where(j => j.JobKind.Contains(s) || (j.FailureDetail != null && j.FailureDetail.ToLower().Contains(s)));
            }

            var total = await q.CountAsync(ct);
            // failures first so a failed job never hides below routine successes
            var ordered = ListSorts.Apply(q, sort) ?? q.OrderByDescending(j => j.Status == "failed").ThenByDescending(j => j.QueuedAt).ThenByDescending(j => j.Id);
            var rows = await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
            return new JobPage(await ViewsAsync(rows, ct), total, page, pageSize);
        }
        catch (Exception e) when (IsStoreFailure(e))
        {
            throw new SourceUnavailableException("The background job list");
        }
    }

    public async Task<JobRow> GetAsync(Guid id, CancellationToken ct = default)
    {
        try
        {
            var j = await db.Set<BackgroundJobRecord>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Job");
            return (await ViewsAsync([j], ct))[0];
        }
        catch (Exception e) when (IsStoreFailure(e))
        {
            throw new SourceUnavailableException("The background job");
        }
    }

    public async Task<JobRow> RetryAsync(Guid id, CancellationToken ct = default)
    {
        var j = await db.Set<BackgroundJobRecord>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Job");
        if (j.Status != "failed") throw new ConflictException("Only a failed job can be retried.");
        if (!JobKinds.Retryable.Contains(j.JobKind)) throw new ConflictException("This kind of job runs again on its own schedule; it cannot be re-queued.");
        var before = new { j.Status, j.Attempts, j.FailureDetail };
        j.Status = "queued";
        j.FailureDetail = null;
        j.FinishedAt = null;
        j.QueuedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("job.retried", "background_job", j.Id, before, new { j.Status, kind = j.JobKind }), ct);
        return (await ViewsAsync([j], ct))[0];
    }

    public async Task<JobRow> CancelAsync(Guid id, string? reason, CancellationToken ct = default)
    {
        var j = await db.Set<BackgroundJobRecord>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Job");
        if (j.Status != "queued") throw new ConflictException("Only a queued job can be cancelled; a running job finishes its attempt.");
        // code review round 2 (2): a queued report export belongs to its requester's request (app.report_export_request); cancelling only
        // the job here would leave that request queued for good, so it is cancelled by its requester on My exports
        if (j.JobKind == Wrenchwell.Data.Run7OnboardingValues.ExportJobKind)
            throw new ConflictException("A queued report export is cancelled by the person who asked for it, on My exports.");
        j.Status = "cancelled";
        j.FinishedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("job.cancelled", "background_job", j.Id, new { status = "queued" }, new { j.Status, kind = j.JobKind }, reason), ct);
        return (await ViewsAsync([j], ct))[0];
    }

    private async Task<List<JobRow>> ViewsAsync(List<BackgroundJobRecord> rows, CancellationToken ct)
    {
        var alertType = await db.Set<NotificationType>().Where(t => t.Code == NotificationTypes.JobFailed).Select(t => t.Id).SingleAsync(ct);
        var alerted = new HashSet<Guid>();
        foreach (var r in rows.Where(r => r.Status == "failed"))
        {
            var prefix = $"job:{r.Id:N}:";
            if (r.JobKind == JobKinds.NotificationDelivery || await db.Set<Notification>().AnyAsync(n => n.NotificationTypeId == alertType && n.DedupeKey != null && n.DedupeKey.StartsWith(prefix), ct))
            {
                alerted.Add(r.Id);
            }
        }

        return rows.Select(j => new JobRow(j.Id, j.JobKind, JobKinds.Name(j.JobKind), j.Status, j.QueuedAt, j.StartedAt, j.FinishedAt, j.Attempts, j.FailureDetail,
            j.RelatedType, j.RelatedId, j.Status == "failed" && JobKinds.Retryable.Contains(j.JobKind), j.Status == "queued", alerted.Contains(j.Id))).ToList();
    }

    private static bool IsStoreFailure(Exception e) =>
        e is Npgsql.NpgsqlException || e.InnerException is Npgsql.NpgsqlException || e is InvalidOperationException { InnerException: Npgsql.PostgresException };
}

/// <summary>
/// Job failure alerting (fn-plt-job-failure-alert, PLT-06 AC1/AC4). Each failed job attempt raises one in-app
/// job_failed notification to the administrators (dedupe per job and attempt, so a run never alerts twice); when a
/// retried job succeeds, its earlier alerts are marked resolved (read and acknowledged by the system). Delivery runs
/// alert through delivery_dead instead.
/// </summary>
public sealed class JobAlerts(AppDbContext db, INotifier notifier, IAuditWriter audit, IClock clock)
{
    public async Task<(int Raised, int Resolved)> RunAsync(CancellationToken ct = default)
    {
        var alertType = await db.Set<NotificationType>().Where(t => t.Code == NotificationTypes.JobFailed).Select(t => t.Id).SingleAsync(ct);
        var failed = await db.Set<BackgroundJobRecord>().AsNoTracking().Where(j => j.Status == "failed" && j.JobKind != JobKinds.NotificationDelivery).ToListAsync(ct);
        var raised = 0;
        foreach (var j in failed)
        {
            var key = $"job:{j.Id:N}:{j.Attempts.ToString(CultureInfo.InvariantCulture)}";
            if (await db.Set<Notification>().AnyAsync(n => n.NotificationTypeId == alertType && n.DedupeKey != null && n.DedupeKey.StartsWith(key + ":"), ct)) continue;
            var r = await notifier.NotifyAdministratorsAsync(NotificationTypes.JobFailed, new Dictionary<string, string>
            {
                ["job"] = JobKinds.Name(j.JobKind), ["attempts"] = j.Attempts.ToString(CultureInfo.InvariantCulture), ["detail"] = Scrub.Text(j.FailureDetail ?? "no detail recorded"),
            }, "background_job", j.Id, key, ct);
            raised += r.Recipients.Count(x => x.EmailOutcome != "duplicate");
        }

        // a job that failed and then succeeded on retry: its alerts are resolved
        var resolved = 0;
        var succeededIds = await db.Set<BackgroundJobRecord>().AsNoTracking().Where(j => j.Status == "succeeded" && j.Attempts > 1).Select(j => j.Id).ToListAsync(ct);
        foreach (var id in succeededIds)
        {
            var prefix = $"job:{id:N}:";
            var open = await db.Set<Notification>().Where(n => n.NotificationTypeId == alertType && n.DedupeKey != null && n.DedupeKey.StartsWith(prefix) && n.AcknowledgedAt == null).ToListAsync(ct);
            if (open.Count == 0) continue;
            var now = clock.UtcNow;
            foreach (var n in open)
            {
                n.AcknowledgedAt = now;
                n.ReadAt ??= now;
            }

            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("job.alert_resolved", "background_job", id, null, new { alerts = open.Count, reason = "succeeded on retry" }), ct);
            resolved += open.Count;
        }

        return (raised, resolved);
    }
}
