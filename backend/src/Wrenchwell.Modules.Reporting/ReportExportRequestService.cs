using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>A report compiled for an export: its audit code, the file stem, the title the requester sees, the compiled query.</summary>
/// <param name="Spec">Review fix round 2 (33): the saved report's spec as compiled (snapshotted in a queued request); null for a catalog report.</param>
public sealed record ReportExportSource(string Code, string FileStem, string Title, CompiledReport Compiled, string? Spec = null);

/// <summary>An interactive export: the stream at or under queue_rows, or the queued request above it.</summary>
public sealed record ReportExportOutcome(CsvStream? Stream, ReportExportView? Queued);

/// <summary>A queued export job that ends failed with a <see cref="Code"/> the requester sees (no file is stored).</summary>
public sealed class ReportExportFailedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Run 7 ONB-R7-8 (PLT-31-AC6, RPT-23; spec 3.5, state table 4.4, BR-32 to BR-35; rulings RB-16, Gate 3): queued report exports. An
/// interactive export (the catalog or saved export route, or POST /reports/exports) is COUNTED first: over reporting.export max_rows it
/// is 422 export_too_large and nothing is written; at or under queue_rows the route streams exactly as in Run 6; above queue_rows it
/// is queued: one app.report_export_request row (status queued) and one background_job_record (job_kind report_export) in the request
/// transaction, ONE reporting.export.queued (report, filter, row count, sites scope, cost and price flags; never rows) and 202 {id}.
/// The job (OrganizationJobs) runs as the REQUESTER (ReportAccess.ActAsRecipient): the report is compiled again with the requester's
/// access at that moment, and a lost right (any source verb, a site of the request's scope, a cost or price column the request held)
/// ends it failed with failure_code access_changed and no file; a cap now exceeded ends it failed with export_too_large. Otherwise the
/// rows are written with CsvStreamWriter (BOM, CRLF, CsvText neutralisation), stored for the request (file_object attached to it),
/// stamped for retention (record type report_export) and the request becomes ready, expiring export_retention_days later; ONE
/// reporting.export.created is written then, in the job's unit of work (never at request time). View, list, download and cancel are
/// the requester's own (anyone else, any other organization: 404). The download checks the requester's access again (404 when it no
/// longer holds, never a file), answers 409 export_not_ready before ready and 410 export_expired past expires_at, and writes
/// reporting.export.downloaded. Cancel only while queued (409 export_not_cancellable). The expiry sweep marks ready rows past expires_at
/// expired with reporting.export.expired; the stored content is cleared content_clear_days later by ClearExpiredContentAsync (fix round 3
/// FR-R7-1: legal holds respected; the file_object row stays with content_cleared_at), the request row and the events stay. Scheduled
/// delivery never queues (ReportBuilder.ExportAsync keeps the refusal).
/// </summary>
public sealed class ReportExportRequestService(AppDbContext db, ReportBuilder builder, ReportAccess gate, ReportCatalog catalog, SavedReportService saved, IAuditWriter audit,
    IFileService files, IRetentionStamper stamper, IClock clock, RuleLookup rules, ILogger<ReportExportRequestService> log, ComplianceReports compliance, PackSourceReports packSources)
{
    private const string Entity = "Report export";
    private const string RelatedType = "report_export_request";
    private const int ListMax = 200;

    // ------------------------------------------------------------------------------------------------ interactive exports (the Run 6 routes)

    /// <summary>GET /reports/saved/{id}/export: streamed at or under queue_rows, queued above it.</summary>
    public async Task<ReportExportOutcome> SavedExportAsync(Guid id, Guid? siteId, IEnumerable<KeyValuePair<string, string>> query, CancellationToken ct, bool mayQueue = false)
    {
        var pairs = query.ToList();
        var src = await saved.CompileExportAsync(id, siteId, pairs, ct);
        return await ExportOrQueueAsync(src, Run7OnboardingValues.ExportKindSaved, null, id, siteId, pairs, ct, mayQueue);
    }

    /// <summary>GET /reports/catalog/{code}/export: streamed at or under queue_rows, queued above it (budget versus actual keeps its own export).</summary>
    public async Task<ReportExportOutcome> CatalogExportAsync(string code, Guid? siteId, IEnumerable<KeyValuePair<string, string>> query, CancellationToken ct, bool mayQueue = false)
    {
        var pairs = query.ToList();
        if (ReportCatalog.StreamsOnly(code)) return new ReportExportOutcome(await catalog.ExportAsync(code, siteId, pairs, ct), null);
        var src = await catalog.CompileExportAsync(code, siteId, pairs, ct);
        return await ExportOrQueueAsync(src, Run7OnboardingValues.ExportKindCatalog, code, null, siteId, pairs, ct, mayQueue);
    }

    private async Task<ReportExportOutcome> ExportOrQueueAsync(ReportExportSource src, string kind, string? code, Guid? savedId, Guid? siteId,
        IReadOnlyList<KeyValuePair<string, string>> query, CancellationToken ct, bool mayQueue = false)
    {
        await ExportPlan.BeginSnapshotAsync(db, ct); // fix round 3 FR-R7-2: count, event and read in one REPEATABLE READ snapshot
        var n = await builder.CountExportAsync(src.Compiled, ct);
        if (!n.OverQueue) return new ReportExportOutcome(await builder.StreamExportAsync(src.Compiled, n, src.Code, src.FileStem, ct), null);
        if (!mayQueue) // fix round 3 FR-R7-7 (CSE-R7-G4-06): a GET export never queues; the queue is POST /reports/exports with an operation id
        {
            await ExportPlan.ReleaseSnapshotAsync(db); // FR-R7-2: no read follows
            throw new CodedException(422, ReportingErrors.ExportQueueRequired,
                "This export is larger than one download. Queue it with POST /reports/exports (the Download CSV button of the report does this).",
                new Dictionary<string, object?> { ["rowCount"] = n.Total, ["queueRows"] = n.QueueRows });
        }
        return new ReportExportOutcome(null, await QueueAsync(src, kind, code, savedId, siteId, query, n.Total, ct));
    }

    // ------------------------------------------------------------------------------------------------ request (E-12)

    /// <summary>POST /reports/exports {savedReportId | reportCode, siteId, filter}: the counted report queued for the caller (202).</summary>
    public async Task<ReportExportView> RequestAsync(ReportExportRequestBody? body, CancellationToken ct)
    {
        EnsurePerson();
        if (body is null || (body.SavedReportId is null) == string.IsNullOrWhiteSpace(body.ReportCode))
            throw Invalid("report", "Choose one report: a saved report or a catalog report.");
        var query = Query(body.Filter);
        ReportExportSource src;
        string kind;
        if (body.SavedReportId is { } id)
        {
            kind = Run7OnboardingValues.ExportKindSaved;
            src = await saved.CompileExportAsync(id, body.SiteId, query, ct);
        }
        else
        {
            // Run 14 R7 (REF-67-AC6; ruling F1473 RS export, additive): a pack report definition is queued as well, with the access and site
            // checks of running it (cross-org and out of site: the unknown 404); the file carries its Formula and Rules lines
            if (await packSources.DefinitionAsync(body.ReportCode!.Trim(), ct) is not null) return await QueuePackAsync(body.ReportCode!.Trim(), body.SiteId, ct);
            kind = Run7OnboardingValues.ExportKindCatalog;
            src = await catalog.CompileExportAsync(body.ReportCode!.Trim(), body.SiteId, query, ct);
        }

        var n = await builder.CountExportAsync(src.Compiled, ct); // over max_rows: 422 export_too_large, nothing written
        return await QueueAsync(src, kind, kind == Run7OnboardingValues.ExportKindCatalog ? body.ReportCode!.Trim() : null, body.SavedReportId, body.SiteId, query, n.Total, ct);
    }

    // ------------------------------------------------------------------------------------------------ Run 14 R7: pack report definitions (F1473)

    // R7 close: the export marker of a pack report definition (not a pack switch or tier: the RPT-06 scan); the filter key stays "pack"
    private const string PackDefinitionMarker = "pack";

    private static bool IsPack(ReportExportRequest r) => JsonNode.Parse(r.Filter) is JsonObject o && o[PackDefinitionMarker] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>
    /// Run 14 R7 (REF-67-AC6; F1473): a pack report export queued as a catalog-kind request (report_kind catalog, the pack code): the run of page
    /// one under the requester's access decides access and site scope exactly as GET /reports/compliance/{code} (a refusal answers before anything
    /// is stored); the same double-request answer, the same reporting.export.queued row; the job writes the file through the compliance export
    /// (its reporting.export.created row, the Formula and Rules lines first).
    /// </summary>
    private async Task<ReportExportView> QueuePackAsync(string code, Guid? siteId, CancellationToken ct)
    {
        EnsurePerson();
        var first = await compliance.RunAsync(code, new ReportQuery(siteId, null, null, 1, 1), ct);
        if (!first.Available) throw new CodedException(422, ReportingErrors.ReportNotAvailable, first.Notice ?? "Not set up.");
        var filter = new JsonObject
        {
            ["title"] = first.Title, ["siteId"] = siteId?.ToString(), ["query"] = new JsonObject(), ["summary"] = new JsonObject(), ["sites"] = null,
            ["columns"] = new JsonArray([.. first.Columns.Select(x => (JsonNode?)x.Key)]), ["cost"] = false, ["prices"] = false, [PackDefinitionMarker] = true,
        }.ToJsonString();
        var me = gate.ActorId;
        var kind = Run7OnboardingValues.ExportKindCatalog;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"reporting.export.request:" + me + ":" + kind + ":" + code}, 0))", ct);
        var asked = JsonNode.Parse(filter);
        var waiting = await db.Set<ReportExportRequest>().AsNoTracking()
            .Where(r => r.RequestedBy == me && r.ReportKind == kind && r.ReportCode == code && (r.Status == Run7OnboardingValues.ExportQueued || r.Status == Run7OnboardingValues.ExportRunning))
            .OrderByDescending(r => r.Id).Take(ListMax).ToListAsync(ct);
        if (waiting.FirstOrDefault(r => JsonNode.DeepEquals(JsonNode.Parse(r.Filter), asked)) is { } same)
        {
            var sameJob = await db.Set<BackgroundJobRecord>().AsNoTracking().SingleOrDefaultAsync(j => j.Id == same.BackgroundJobId, ct);
            return View(same, sameJob, clock.UtcNow);
        }

        var now = clock.UtcNow;
        var request = new ReportExportRequest
        {
            OrgId = OrgId, Id = Ids.New(), RequestedBy = me, ReportKind = kind, ReportCode = code, SavedReportId = null, Filter = filter, SpecSnapshot = null,
            Status = Run7OnboardingValues.ExportQueued, RowCount = first.Total,
        };
        var job = new BackgroundJobRecord
        {
            OrgId = OrgId, Id = Ids.New(), JobKind = Run7OnboardingValues.ExportJobKind, Status = "queued", QueuedAt = now, RelatedType = RelatedType, RelatedId = request.Id,
        };
        request.BackgroundJobId = job.Id;
        db.Add(job);
        db.Add(request);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ExportQueued, ReportingEntityTypes.Export, request.Id, null,
            new { report_code = code, dataset = ComplianceReports.Family, filter = new JsonObject { ["siteId"] = siteId?.ToString() }.ToJsonString(), row_count = first.Total,
                sites_scope = siteId is null ? "export sites" : "one site", cost = false, prices = false, format = "csv" }), ct);
        log.LogInformation("Report export {RequestId} queued with {RowCount} rows", request.Id, first.Total);
        return View(request, null, now);
    }

    /// <summary>Run 14 R7 (F1473, RB-16): the requester still runs the pack report at the request's site (a 403 or 404 now: no file).</summary>
    private async Task<bool> PackHoldsAsync(ReportExportRequest r, CancellationToken ct)
    {
        try
        {
            var siteId = JsonNode.Parse(r.Filter)?["siteId"] is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, out var g) ? g : (Guid?)null;
            return (await compliance.RunAsync(r.ReportCode!, new ReportQuery(siteId, null, null, 1, 1), ct)).Available;
        }
        catch (DomainException e) when (e.Status is 403 or 404)
        {
            return false;
        }
    }

    private async Task RunPackAsync(ReportExportRequest r, CancellationToken ct)
    {
        if (!await PackHoldsAsync(r, ct)) throw new ReportExportFailedException(ReportExportValues.AccessChanged, "The requester's access to the report changed before the export ran.");
        var siteId = JsonNode.Parse(r.Filter)?["siteId"] is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, out var g) ? g : (Guid?)null;
        var stream = await compliance.ExportAsync(r.ReportCode!, siteId, ct); // the one reporting.export.created, with the file
        using var ms = new MemoryStream();
        await CsvStreamWriter.WriteAsync(ms, stream.Header, stream.Rows, ct, stream.Preamble);
        var stored = await files.StoreAsync(stream.FileName + ".csv", "text/csv", ms.ToArray(), ReportExportValues.AttachedType, r.Id, ct);
        var now = clock.UtcNow;
        await stamper.StampAsync(Run7OnboardingValues.ExportRecordType, r.Id, now, ct);
        var days = await rules.IntAsync(ReportBuilder.ExportSet, ReportExportValues.RetentionDays, ct);
        r.Status = Run7OnboardingValues.ExportReady;
        r.FileId = stored.Id;
        r.ExpiresAt = now.AddDays(days);
        await db.SaveChangesAsync(ct);
        log.LogInformation("Report export {RequestId} ready (pack report)", r.Id);
    }

    private async Task<ReportExportView> QueueAsync(ReportExportSource src, string kind, string? code, Guid? savedId, Guid? siteId,
        IReadOnlyList<KeyValuePair<string, string>> query, int rows, CancellationToken ct)
    {
        EnsurePerson(); // review fix round 2 (29): requested_by is a person (FK to app_user); an API key is refused before anything is stored
        var c = src.Compiled;
        var cost = c.ReportColumns.Any(x => x.Cost);
        var prices = c.ReportColumns.Any(x => x.Price);
        var filter = new JsonObject
        {
            ["title"] = src.Title,
            ["siteId"] = siteId?.ToString(),
            ["query"] = new JsonObject([.. query.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))]),
            ["summary"] = c.FilterSummary.DeepClone(),
            ["sites"] = c.Scope.Sites is { } s ? new JsonArray([.. s.Order().Select(x => (JsonNode?)x.ToString())]) : null,
            ["columns"] = new JsonArray([.. c.ReportColumns.Select(x => (JsonNode?)x.Key)]),
            ["cost"] = cost,
            ["prices"] = prices,
        }.ToJsonString();
        // Review fix round 2 (34): measured as the database stores it (jsonb text adds spaces), the same measure as ck_report_export_request_filter_size
        var stored = await db.Database.SqlQuery<int>($"SELECT octet_length(({filter})::jsonb::text) AS \"Value\"").SingleAsync(ct);
        if (stored > Run7OnboardingValues.ExportFilterMaxBytes) throw Invalid("filter", "The filter is too long to queue. Narrow it and export again.");

        // Review fix round 2 (34): the same request again (a double click; GET has no operation id) answers the caller's request still waiting;
        // Gate 4 item 41: two such requests at once are serialised on the person, kind and report (a transaction lock), so one row is made
        var me = gate.ActorId;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"reporting.export.request:" + me + ":" + kind + ":" + (code ?? savedId?.ToString() ?? "")}, 0))", ct);
        var waiting = await db.Set<ReportExportRequest>().AsNoTracking()
            .Where(r => r.RequestedBy == me && r.ReportKind == kind && r.ReportCode == code && r.SavedReportId == savedId
                        && (r.Status == Run7OnboardingValues.ExportQueued || r.Status == Run7OnboardingValues.ExportRunning))
            .OrderByDescending(r => r.Id).Take(ListMax).ToListAsync(ct);
        var asked = JsonNode.Parse(filter);
        var askedSpec = src.Spec is null ? null : JsonNode.Parse(src.Spec);
        if (waiting.FirstOrDefault(r => JsonNode.DeepEquals(JsonNode.Parse(r.Filter), asked)
                                        && JsonNode.DeepEquals(r.SpecSnapshot is null ? null : JsonNode.Parse(r.SpecSnapshot), askedSpec)) is { } same)
        {
            var sameJob = await db.Set<BackgroundJobRecord>().AsNoTracking().SingleOrDefaultAsync(j => j.Id == same.BackgroundJobId, ct);
            return View(same, sameJob, clock.UtcNow);
        }

        var now = clock.UtcNow;
        var request = new ReportExportRequest
        {
            OrgId = OrgId, Id = Ids.New(), RequestedBy = me, ReportKind = kind, ReportCode = code, SavedReportId = savedId, Filter = filter,
            SpecSnapshot = src.Spec, // Gate 4 item 39 (M081): the saved spec as queued, outside the 16 KB filter cap; null for a catalog report
            Status = Run7OnboardingValues.ExportQueued, RowCount = rows,
        };
        var job = new BackgroundJobRecord
        {
            OrgId = OrgId, Id = Ids.New(), JobKind = Run7OnboardingValues.ExportJobKind, Status = "queued", QueuedAt = now, RelatedType = RelatedType, RelatedId = request.Id,
        };
        request.BackgroundJobId = job.Id;
        db.Add(job);
        db.Add(request);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ExportQueued, ReportingEntityTypes.Export, request.Id, null,
            new
            {
                report_code = src.Code, dataset = c.Dataset.Code, filter = c.FilterSummary.ToJsonString(), row_count = rows,
                sites_scope = c.Scope.AllSitesVisible ? "all" : "export sites", cost, prices, format = "csv",
            }), ct);
        log.LogInformation("Report export {RequestId} queued with {RowCount} rows", request.Id, rows);
        return View(request, null, now);
    }

    // ------------------------------------------------------------------------------------------------ list, view, file, cancel (E-13, E-14)

    /// <summary>GET /reports/exports: the caller's own queued exports, newest first.</summary>
    public async Task<IReadOnlyList<ReportExportView>> MineAsync(CancellationToken ct)
    {
        var me = gate.ActorId;
        var rows = await db.Set<ReportExportRequest>().AsNoTracking().Where(r => r.RequestedBy == me)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(ListMax).ToListAsync(ct);
        var jobIds = rows.Select(r => r.BackgroundJobId).ToList();
        var jobs = await db.Set<BackgroundJobRecord>().AsNoTracking().Where(j => jobIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, ct);
        var now = clock.UtcNow;
        return [.. rows.Select(r => View(r, jobs.GetValueOrDefault(r.BackgroundJobId), now))];
    }

    /// <summary>GET /reports/exports/{id}: the requester's own export (404 for anyone else).</summary>
    public async Task<ReportExportView> GetAsync(Guid id, CancellationToken ct)
    {
        var r = await OwnAsync(id, track: false, ct);
        var job = await db.Set<BackgroundJobRecord>().AsNoTracking().SingleOrDefaultAsync(j => j.Id == r.BackgroundJobId, ct);
        return View(r, job, clock.UtcNow);
    }

    /// <summary>
    /// GET /reports/exports/{id}/file: the requester's ready file. 410 export_expired past expires_at (or purged), 409 export_not_ready before
    /// ready, 404 when the requester no longer holds the access the export was made with (never a file). One reporting.export.downloaded.
    /// </summary>
    public async Task<(string Name, byte[] Content)> DownloadAsync(Guid id, CancellationToken ct)
    {
        var r = await OwnAsync(id, track: false, ct);
        var now = clock.UtcNow;
        if (Expired(r, now)) throw ExpiredError();
        if (r.Status != Run7OnboardingValues.ExportReady || r.FileId is not { } fileId)
            throw new CodedException(409, ReportingErrors.ExportNotReady, "This export is not ready yet. Its status shows when the file is made.");

        // RB-16: the requester's access is checked again at download; a right lost since the file was made answers 404, never the file
        if (IsPack(r))
        {
            if (!await PackHoldsAsync(r, ct)) throw new NotFoundException(Entity); // Run 14 R7 (F1473): the pack report under the requester's access now
        }
        else
        {
            ReportExportSource? holds;
            try
            {
                holds = await HoldsAsync(r, Snapshot.Parse(r.Filter), ct);
            }
            catch (ReportExportFailedException)
            {
                holds = null; // the report itself can no longer be exported (retired or gone): no file either
            }

            if (holds is null) throw new NotFoundException(Entity);
        }
        var read = await files.ReadAsync(fileId, ct);
        if (read is not { } f) throw ExpiredError(); // purged by the retention engine
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ExportDownloaded, ReportingEntityTypes.Export, r.Id, null,
            new { report_kind = r.ReportKind, report_code = r.ReportCode, saved_report_id = r.SavedReportId, row_count = r.RowCount, bytes = f.File.SizeBytes }), ct);
        return (f.File.OriginalName, f.Content);
    }

    /// <summary>POST /reports/exports/{id}/cancel: the requester cancels a queued export (409 export_not_cancellable in any other state).</summary>
    public async Task<ReportExportView> CancelAsync(Guid id, CancellationToken ct)
    {
        var r = await OwnAsync(id, track: true, ct);
        if (r.Status != Run7OnboardingValues.ExportQueued)
            throw new CodedException(409, ReportingErrors.ExportNotCancellable, "Only a queued export can be cancelled; this one has already started or ended.");
        var job = await db.Set<BackgroundJobRecord>().SingleOrDefaultAsync(j => j.Id == r.BackgroundJobId, ct);
        if (job is { Status: not "queued" })
            throw new CodedException(409, ReportingErrors.ExportNotCancellable, "Only a queued export can be cancelled; this one has already started.");
        var now = clock.UtcNow;
        r.Status = Run7OnboardingValues.ExportCancelled;
        if (job is not null)
        {
            job.Status = "cancelled";
            job.FinishedAt = now;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // code review round 1 (2): the job claimed or finished the request between this read and the write: it is no longer queued
            throw new CodedException(409, ReportingErrors.ExportNotCancellable, "Only a queued export can be cancelled; this one has already started.");
        }

        await audit.WriteAsync(new AuditEntry(ReportingEvents.ExportCancelled, ReportingEntityTypes.Export, r.Id, new { status = Run7OnboardingValues.ExportQueued },
            new { status = r.Status, report_kind = r.ReportKind, report_code = r.ReportCode, saved_report_id = r.SavedReportId }), ct);
        return View(r, job, now);
    }

    // ------------------------------------------------------------------------------------------------ the job (OrganizationJobs.RunQueuedAsync)

    /// <summary>
    /// Makes the file of the request queued with job <paramref name="jobId"/>, under the system actor with the REQUESTER's access. A known
    /// failure throws <see cref="ReportExportFailedException"/>; the runner rolls this unit of work back and records it (<see cref="FailedAsync"/>).
    /// </summary>
    public async Task RunAsync(Guid jobId, CancellationToken ct)
    {
        var r = await db.Set<ReportExportRequest>().SingleOrDefaultAsync(x => x.BackgroundJobId == jobId, ct) ?? throw new InvalidOperationException("report export job without a request");
        if (r.Status != Run7OnboardingValues.ExportQueued) return; // cancelled meanwhile: no file
        r.Status = Run7OnboardingValues.ExportRunning;
        await db.SaveChangesAsync(ct);

        // Gate 4 CSE-R7-G4-05: a requester who is no longer active gets no file (as a scheduled delivery skips an inactive recipient)
        if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == r.RequestedBy && u.Status == "active", ct))
            throw new ReportExportFailedException(ReportExportValues.AccessChanged, "The requester is no longer active.");
        gate.ActAsRecipient(r.RequestedBy);
        if (IsPack(r))
        {
            await RunPackAsync(r, ct); // Run 14 R7 (F1473): a pack report definition
            return;
        }

        var snap = Snapshot.Parse(r.Filter);
        var src = await HoldsAsync(r, snap, ct)
                  ?? throw new ReportExportFailedException(ReportExportValues.AccessChanged, "The requester's access to the report changed before the export ran.");
        ExportCount n;
        try
        {
            n = await builder.CountExportAsync(src.Compiled, ct);
        }
        catch (CodedException e) when (e.Code == ExportPlan.TooLarge)
        {
            throw new ReportExportFailedException(ReportExportValues.TooLarge, "The report now has more rows than one export takes.");
        }

        var stream = await builder.StreamExportAsync(src.Compiled, n, src.Code, src.FileStem, ct, commit: false); // the one reporting.export.created, with the file
        using var ms = new MemoryStream();
        await CsvStreamWriter.WriteAsync(ms, stream.Header, stream.Rows, ct);
        var stored = await files.StoreAsync(stream.FileName, "text/csv", ms.ToArray(), ReportExportValues.AttachedType, r.Id, ct);
        var now = clock.UtcNow;
        await stamper.StampAsync(Run7OnboardingValues.ExportRecordType, r.Id, now, ct);
        var days = await rules.IntAsync(ReportBuilder.ExportSet, ReportExportValues.RetentionDays, ct);
        r.Status = Run7OnboardingValues.ExportReady;
        r.FileId = stored.Id;
        r.RowCount = n.Total;
        r.ExpiresAt = now.AddDays(days);
        await db.SaveChangesAsync(ct);
        log.LogInformation("Report export {RequestId} ready with {RowCount} rows", r.Id, n.Total);
    }

    /// <summary>A failed job (OrganizationJobs, its own unit of work): the request failed with <paramref name="code"/>, one reporting.export.failed, no file.</summary>
    public async Task FailedAsync(Guid jobId, string code, CancellationToken ct)
    {
        var r = await db.Set<ReportExportRequest>().SingleOrDefaultAsync(x => x.BackgroundJobId == jobId, ct);
        if (r is null || r.Status is not (Run7OnboardingValues.ExportQueued or Run7OnboardingValues.ExportRunning)) return;
        r.Status = Run7OnboardingValues.ExportFailed;
        r.FailureCode = code;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ExportFailed, ReportingEntityTypes.Export, r.Id, new { status = Run7OnboardingValues.ExportQueued },
            new { status = r.Status, failure_code = code, report_kind = r.ReportKind, report_code = r.ReportCode, saved_report_id = r.SavedReportId, outcome = "failed" }), ct);
        log.LogWarning("Report export {RequestId} failed: {FailureCode}", r.Id, code);
    }

    /// <summary>The expiry sweep (every cycle, idempotent): ready requests past expires_at become expired, one reporting.export.expired each.</summary>
    public async Task<int> ExpireDueAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var due = await db.Set<ReportExportRequest>().Where(r => r.Status == Run7OnboardingValues.ExportReady && r.ExpiresAt != null && r.ExpiresAt <= now)
            .OrderBy(r => r.ExpiresAt).Take(ListMax).ToListAsync(ct);
        foreach (var r in due) r.Status = Run7OnboardingValues.ExportExpired;
        if (due.Count == 0) return 0;
        await db.SaveChangesAsync(ct);
        foreach (var r in due)
        {
            await audit.WriteAsync(new AuditEntry(ReportingEvents.ExportExpired, ReportingEntityTypes.Export, r.Id, new { status = Run7OnboardingValues.ExportReady },
                new { status = r.Status, report_kind = r.ReportKind, report_code = r.ReportCode, saved_report_id = r.SavedReportId, expires_at = r.ExpiresAt }), ct);
        }

        return due.Count;
    }

    /// <summary>
    /// Run 7 fix round 3 FR-R7-1 (ruling 5, CSE-R7-G4-04): the stored CSV of an export expired at least content_clear_days (rule
    /// reporting.export, default 0) before now is cleared through IFileService.ClearContentAsync (the bytes go; app.file_object keeps its row
    /// with content_cleared_at; the request row is never changed, its final state stays). An export under an active legal hold (record type
    /// report_export) is skipped. One reporting.export.content_cleared event per sweep that cleared something: counts only, never names,
    /// files or content. Every cycle, idempotent. The download of an expired export answers 410 before and after.
    /// </summary>
    public async Task<int> ClearExpiredContentAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var days = await rules.IntAsync(ReportBuilder.ExportSet, ReportExportValues.ContentClearDays, ct);
        var cutoff = now.AddDays(-Math.Max(0, days));
        var today = await BusinessDate.DateOfAsync(db, now, ct); // Run 17 R4 (S17-13): the organization's business date, never the UTC date
        int cleared = 0;
        DateTimeOffset? afterAt = null;
        var afterId = Guid.Empty;
        // review item 4: held rows are left out IN THE SELECT, so they never fill a batch; each batch is stamped by ONE set-based UPDATE (no
        // per-row queries); at most twenty batches per sweep. Item D: the due rows and the held count share ONE predicate (DueFrom) and
        // ONE legal-hold fragment (HeldBy), so held_skipped counts exactly the rows that would be due but are held.
        for (var page = 0; page < 20; page++)
        {
            var due = await db.Database.SqlQueryRaw<DueExport>(
                "SELECT r.id AS \"Id\", r.file_id AS \"FileId\", r.expires_at AS \"ExpiresAt\" " + DueFrom
                + " AND (@after_at IS NULL OR (r.expires_at, r.id) > (@after_at, @after_id)) AND NOT " + HeldBy
                + " ORDER BY r.expires_at, r.id LIMIT @limit",
                [.. DueParameters(cutoff, today), At("after_at", afterAt), new NpgsqlParameter("after_id", NpgsqlDbType.Uuid) { Value = afterId },
                    new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = ListMax }]).ToListAsync(ct);
            if (due.Count == 0) break;
            cleared += await files.ClearContentAsync([.. due.Select(r => r.FileId)], ReportExportValues.AttachedType, ct);
            if (due.Count < ListMax) break;
            (afterAt, afterId) = (due[^1].ExpiresAt, due[^1].Id);
        }

        if (cleared > 0)
        {
            var held = await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" " + DueFrom + " AND " + HeldBy,
                [.. DueParameters(cutoff, today)]).SingleAsync(ct);
            await audit.WriteAsync(new AuditEntry(ReportingEvents.ExportContentCleared, ReportingEntityTypes.Export, Guid.Empty, null,
                new { cleared_count = cleared, held_skipped = held, content_clear_days = days }), ct);
            log.LogInformation("Report export content cleared for {Cleared} expired exports ({Held} under a legal hold kept)", cleared, held);
        }

        return cleared;
    }

    /// <summary>
    /// The expired exports whose content may be cleared, before holds (CSE-FR3-4 a): expired at or before the cutoff, file not yet cleared, and
    /// a retention stamp (the longest applicable policy) that has passed and is not held; no stamp = keep. RLS: this organization's rows only.
    /// Run 17 R4 (S17-13): "passed" means retain_until is before the organization's business date (@today), so the bytes stay through that day.
    /// </summary>
    private const string DueFrom =
        "FROM app.report_export_request r JOIN app.file_object f ON f.id = r.file_id "
        + "WHERE r.status = @expired AND r.expires_at IS NOT NULL AND r.expires_at <= @cutoff AND f.content_cleared_at IS NULL "
        + "AND EXISTS (SELECT 1 FROM rules.retention_stamp s JOIN rules.record_type t ON t.id = s.record_type_id "
        + "WHERE s.record_id = r.id AND t.code = @export_type AND s.retain_until < @today AND s.status <> 'held')"; // Run 17 R4 (S17-13): kept through retain_until itself

    /// <summary>
    /// An active legal hold on the export or on its stored file, or a record type range hold on either record type (the test of
    /// RetentionService.IsHeldAsync, CSE-FR3-4 b), as ONE SQL fragment for the due query and the held count (item D).
    /// </summary>
    private const string HeldBy =
        "EXISTS (SELECT 1 FROM rules.legal_hold h WHERE h.released_at IS NULL "
        + "AND ((h.scope_kind <> 'record_type_range' AND h.scope_record_id IN (r.id, r.file_id)) "
        + "OR (h.scope_kind = 'record_type_range' AND h.scope_record_type_id IN "
        + "(SELECT ht.id FROM rules.record_type ht WHERE ht.code IN (@export_type, @file_type)))))";

    private static NpgsqlParameter[] DueParameters(DateTimeOffset cutoff, DateOnly today) =>
    [
        new("expired", NpgsqlDbType.Text) { Value = Run7OnboardingValues.ExportExpired },
        new("cutoff", NpgsqlDbType.TimestampTz) { Value = cutoff.ToUniversalTime() },
        new("export_type", NpgsqlDbType.Text) { Value = Run7OnboardingValues.ExportRecordType },
        new("file_type", NpgsqlDbType.Text) { Value = FileRecordType },
        new("today", NpgsqlDbType.Date) { Value = today },
    ];

    private static NpgsqlParameter At(string name, DateTimeOffset? value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = value is { } v ? v.ToUniversalTime() : DBNull.Value };

    /// <summary>The retention record type of a stored file (system seed record_types code file).</summary>
    private const string FileRecordType = "file";

    private sealed class DueExport
    {
        public Guid Id { get; set; }

        public Guid FileId { get; set; }

        public DateTimeOffset ExpiresAt { get; set; }
    }

    // ------------------------------------------------------------------------------------------------ access (RB-16)

    /// <summary>
    /// The report compiled again with the current principal's access, or null when that access no longer covers what the request was made
    /// with: a refusal (403 or 404, including a saved report the principal can no longer see), a column of the request now left out (a cost or
    /// price right lost), or a site of the request's scope no longer covered.
    /// </summary>
    private async Task<ReportExportSource?> HoldsAsync(ReportExportRequest r, Snapshot snap, CancellationToken ct)
    {
        ReportExportSource src;
        try
        {
            src = r.ReportKind == Run7OnboardingValues.ExportKindSaved
                ? await saved.CompileExportAsync(r.SavedReportId!.Value, snap.SiteId, snap.Query, ct, r.SpecSnapshot ?? snap.Spec)
                : await catalog.CompileExportAsync(r.ReportCode!, snap.SiteId, snap.Query, ct);
        }
        catch (DomainException e) when (e.Status is 403 or 404)
        {
            return null;
        }
        catch (DomainException e)
        {
            throw new ReportExportFailedException(ReportExportValues.SourceUnavailable, $"The report can no longer be exported ({e.Status}).");
        }

        var c = src.Compiled;
        if (!c.ReportColumns.Select(x => x.Key).SequenceEqual(snap.Columns, StringComparer.Ordinal)) return null;
        if (snap.Sites is null) return c.Scope.Sites is null ? src : null;
        if (c.Scope.Sites is { } now && !snap.Sites.All(now.Contains)) return null;
        return src;
    }

    /// <summary>The request's stored filter: the viewer's query values, the site, and the access it was made with (sites, columns).</summary>
    private sealed record Snapshot(string Title, Guid? SiteId, IReadOnlyList<KeyValuePair<string, string>> Query, IReadOnlyList<Guid>? Sites, IReadOnlyList<string> Columns,
        string? Spec)
    {
        public static Snapshot Parse(string json)
        {
            var o = JsonNode.Parse(json) as JsonObject ?? [];
            var query = (o["query"] as JsonObject ?? []).Select(kv => KeyValuePair.Create(kv.Key, kv.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : kv.Value?.ToJsonString() ?? string.Empty))
                .ToList();
            var site = o["siteId"] is JsonValue sv && sv.TryGetValue<string>(out var st) && Guid.TryParse(st, out var g) ? g : (Guid?)null;
            IReadOnlyList<Guid>? sites = o["sites"] is JsonArray a ? [.. a.Select(x => Guid.Parse(x!.GetValue<string>()))] : null;
            IReadOnlyList<string> columns = o["columns"] is JsonArray cols ? [.. cols.Select(x => x!.GetValue<string>())] : [];
            // a request queued before M081 carried the spec inside the filter (unreleased; kept readable)
            var spec = o["spec"] is JsonValue pv && pv.TryGetValue<string>(out var p) ? p : null;
            return new Snapshot(o["title"] is JsonValue tv && tv.TryGetValue<string>(out var t) ? t : Entity, site, query, sites, columns, spec);
        }
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>Review fix round 2 (29): a queued export belongs to a person (requested_by references app_user); an API key gets 403 before anything is stored.</summary>
    private void EnsurePerson()
    {
        if (gate.IsServiceAccount)
            throw new CodedException(403, ReportingErrors.ExportQueuePersonOnly, "Only a person can queue a report export. Narrow the report to at most the streamed row limit to export it with an API key.");
    }

    private async Task<ReportExportRequest> OwnAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = db.Set<ReportExportRequest>().Where(r => r.Id == id);
        var r = await (track ? q : q.AsNoTracking()).SingleOrDefaultAsync(ct);
        if (r is null || r.RequestedBy != gate.ActorId) throw new NotFoundException(Entity); // another person's or organization's export: the same 404
        return r;
    }

    private static bool Expired(ReportExportRequest r, DateTimeOffset now) =>
        r.Status == Run7OnboardingValues.ExportExpired || (r.Status == Run7OnboardingValues.ExportReady && r.ExpiresAt is { } at && at <= now);

    private static CodedException ExpiredError() =>
        new(410, ReportingErrors.ExportExpired, "This export passed its retention period and its file was removed. Export the report again.");

    private static ReportExportView View(ReportExportRequest r, BackgroundJobRecord? job, DateTimeOffset now)
    {
        var state = Expired(r, now) ? Run7OnboardingValues.ExportExpired
            : r.Status == Run7OnboardingValues.ExportQueued && job?.Status == "running" ? Run7OnboardingValues.ExportRunning
            : r.Status;
        var message = state switch
        {
            Run7OnboardingValues.ExportQueued => "Queued. The file is made shortly; come back to this list to download it.",
            Run7OnboardingValues.ExportRunning => "The file is being made.",
            Run7OnboardingValues.ExportExpired => "This export passed its retention period. Export the report again.",
            Run7OnboardingValues.ExportCancelled => "You cancelled this export.",
            Run7OnboardingValues.ExportFailed => r.FailureCode switch
            {
                ReportExportValues.AccessChanged => "Your access to this report changed before the file was made, so no file was made. Export it again.",
                ReportExportValues.TooLarge => "The report grew past the export limit before the file was made. Narrow the filter and export again.",
                ReportExportValues.SourceUnavailable => "The report can no longer be exported. Open it again and export.",
                _ => "The file could not be made. Export the report again.",
            },
            _ => null,
        };
        return new ReportExportView(r.Id, state, r.ReportKind, r.ReportCode, r.SavedReportId, Snapshot.Parse(r.Filter).Title, r.RowCount, r.CreatedAt == default ? now : r.CreatedAt,
            job?.FinishedAt, r.ExpiresAt, r.FailureCode, message, state == Run7OnboardingValues.ExportReady ? $"/api/v1/reports/exports/{r.Id}/file" : null);
    }

    /// <summary>The filter of a request body: the viewer's query values (strings, numbers, booleans; a list is comma separated).</summary>
    private static List<KeyValuePair<string, string>> Query(JsonObject? filter)
    {
        var list = new List<KeyValuePair<string, string>>();
        foreach (var (key, value) in filter ?? [])
        {
            string text = value switch
            {
                null => string.Empty,
                JsonValue v when v.TryGetValue<string>(out var s) => s,
                JsonValue v => v.ToJsonString(),
                JsonArray a when a.All(x => x is JsonValue) => string.Join(",", a.Select(x => x is JsonValue xv && xv.TryGetValue<string>(out var s) ? s : x!.ToJsonString())),
                _ => throw Invalid("filter", $"The filter value of \"{(key.Length > 60 ? key[..60] : key)}\" is a text, a number or a list."),
            };
            list.Add(KeyValuePair.Create(key, text));
        }

        return list;
    }

    private static CodedException Invalid(string field, string message) =>
        new(422, ReportingErrors.ExportRequestInvalid, message, new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { [field] = [message] } });

    private Guid OrgId => db.ScopeOrgId ?? throw new TenantContextRequiredException();
}
