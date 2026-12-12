using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Imports;

/// <summary>
/// The CSV import framework (PLT-31 owner, AST-08 templates; scr-ast-import-wizard / list / detail).
/// Staging: the file is kept through IFileService (hash recorded), the header is checked against the template
/// version, and every data row is staged in app.import_row_result. Dry run and commit run the SAME code
/// (<see cref="ApplyAsync"/>): one database transaction (a savepoint inside the request transaction), every row
/// through <see cref="IImportTemplate.ApplyRowAsync"/> under its own savepoint; the dry run then rolls the whole run
/// back, a commit keeps it (or rolls it back and rejects the batch when a row failed and skip-bad-rows is off).
/// Row results and counts are stored either way; bad rows go to an error file (the same CSV plus row_number and error).
/// </summary>
public sealed class ImportService(
    AppDbContext db,
    ActorContext actor,
    IAuditWriter audit,
    IAccessEvaluator access,
    IFileService files,
    INumberingService numbering,
    ITenantLimits limits,
    RuleLookup rules,
    ImportKeyMap keys,
    IEnumerable<IImportTemplate> templates,
    IClock clock,
    ILogger<ImportService> log)
{
    public const string RecordType = "import_batch";
    private const string NumberSequence = "import_batch";
    private const string RunSavepoint = "ww_import_run";
    private const string RowSavepoint = "ww_import_row";

    /// <summary>Longest file name kept (app.file_object.original_name is bounded); longer names are shortened, not refused.</summary>
    private const int MaxFileName = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---------------------------------------------------------------- templates (wizard step 1)

    public IImportTemplate Template(string kind) =>
        templates.FirstOrDefault(t => t.TargetKind == kind) ?? throw new ValidationException("kind", "Choose a template from the list.");

    public async Task<IReadOnlyList<ImportTemplateView>> TemplatesAsync(CancellationToken ct = default)
    {
        var installed = await db.Set<ImportTemplate>().Select(t => new { t.TargetKind, t.Version }).ToListAsync(ct);
        var effective = await EffectiveAsync(ct);
        return templates.Where(t => installed.Any(i => i.TargetKind == t.TargetKind && i.Version == t.Version))
            .OrderBy(t => t.ImportOrder).ThenBy(t => t.TargetKind, StringComparer.Ordinal)
            .Select(t => new ImportTemplateView(t.TargetKind, t.Version, t.ImportOrder, WithAliases(t), t.Permission.Area, t.Permission.Action,
                effective is null || (effective.Has(Areas.Imports, Actions.Create) && effective.Has(t.Permission.Area, t.Permission.Action))))
            .ToList();
    }

    /// <summary>Run 7 R3b: the template's columns with the aliases the server's header check accepts (the same IImportColumnAliases map).</summary>
    private static IReadOnlyList<ImportColumn> WithAliases(IImportTemplate t)
    {
        if ((t as IImportColumnAliases)?.ColumnAliases is not { Count: > 0 } map) return t.Columns;
        return [.. t.Columns.Select(c =>
        {
            var aliases = map.Where(kv => string.Equals(kv.Value, c.Name, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList();
            return aliases.Count == 0 ? c : c with { Aliases = aliases };
        })];
    }

    /// <summary>The downloadable template: the header and one example row (wizard step 1, "Download template").</summary>
    public (byte[] Content, string FileName) TemplateCsv(string kind)
    {
        var t = Template(kind);
        var bytes = Csv.Write(t.Columns.Select(c => c.Name).ToList(), [t.Columns.Select(c => c.Example ?? string.Empty).ToList()]);
        return (bytes, $"{t.TargetKind}-template-v{t.Version}.csv");
    }

    // ---------------------------------------------------------------- staging (wizard step 2)

    public async Task<(ImportBatchDetail Batch, IReadOnlyList<string> Warnings)> UploadAsync(UploadImport req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var template = Template((req.Kind ?? string.Empty).Trim());
        await EnsureMayImportAsync(template, ct);
        var name = Path.GetFileName((req.FileName ?? string.Empty).Trim());
        if (name.Length == 0) throw new ValidationException("fileName", "Choose a CSV file.");
        if (name.Length > MaxFileName) name = name[..(MaxFileName - 4)] + ".csv";
        byte[] content;
        try
        {
            content = Convert.FromBase64String(req.ContentBase64 ?? string.Empty);
        }
        catch (FormatException)
        {
            throw new ValidationException("file", "The file could not be read. Choose it again.");
        }

        if (content.Length == 0) throw new ValidationException("file", "The file is empty. It needs a header row and at least one data row.");
        var maxBytes = await rules.IntAsync(RuleSets.Operational, "file.max_bytes", ct);
        // Run 7 ONB-R7-7 (RB-17): the one size-refusal shape (422 import_file_too_large, bytes and maxBytes, errors.file)
        if (content.Length > maxBytes) throw SizeRefusal.FileTooLarge(content.Length, maxBytes);

        CsvDocument doc;
        try
        {
            doc = Csv.ParseForImport(content);
        }
        catch (CsvFormatException ex)
        {
            throw new ValidationException("file", ex.Message);
        }

        // Run 7 ONB-R7-5 (RB-13): the person's column mapping is checked against the file and the template, then applied to the header by
        // the one mapping function; the stored file stays the bytes as chosen
        var map = MapOf(req.ColumnMap);
        if (map is not null && ImportPlan.CheckMap(doc.Header, map, template.Columns) is { } mapProblem) throw ColumnMapInvalid(mapProblem);
        var header = ImportPlan.CheckHeader(ImportPlan.ApplyMap(doc.Header, map), template.Columns, (template as IImportColumnAliases)?.ColumnAliases, map is not null);
        if (header.Errors.Count > 0 && map is not null) throw ColumnMapInvalid(string.Join(" ", header.Errors));
        if (header.Errors.Count > 0) throw new ValidationException(new Dictionary<string, string[]> { ["file"] = [.. header.Errors, .. header.Warnings] }, "Fix the file and upload again.");
        if (doc.Rows.Count == 0) throw new ValidationException("file", "The file has a header but no data rows.");
        await EnsureRowLimitsAsync(template, doc.Rows.Count, ct);
        if (template is IImportRunGuard guard) await guard.BeforeStageAsync(doc.Rows.Count, ct); // Run 7 ONB-R7-1: users daily bound

        await limits.EnsureWithinAsync(LimitKinds.FileStorageBytes, content.LongLength, ct);

        var templateRow = await db.Set<ImportTemplate>().SingleOrDefaultAsync(t => t.TargetKind == template.TargetKind && t.Version == template.Version, ct)
                          ?? throw new ConflictException($"The {template.TargetKind} template version {template.Version} is not installed. Ask your administrator to run the update.");
        var batchId = Ids.New();
        var stored = await files.StoreAsync(name, "text/csv", content, RecordType, batchId, ct);
        var batch = new ImportBatch
        {
            OrgId = orgId, Id = batchId, BatchNumber = await numbering.NextAsync(NumberSequence, null, ct), ImportTemplateId = templateRow.Id, SourceFileId = stored.Id,
            FileHash = stored.Sha256, Mode = ImportModes.CreateOnly, SkipBadRows = false, Status = ImportBatchStatuses.Validated, RowsTotal = doc.Rows.Count,
            // ONB-R7-5-AC5: the ONE writer of column_map (set in the upload INSERT; the database refuses any later change, WW003)
            ColumnMap = map is null ? null : JsonSerializer.Serialize(map),
        };
        db.Add(batch);
        var plan = ImportPlan.Plan(doc, header, template.Columns, null).ToDictionary(p => p.RowNumber);
        foreach (var r in Redacted(doc, template, map).Rows)
        {
            var raw = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (var i = 0; i < doc.Header.Count; i++) raw[doc.Header[i]] = i < r.Cells.Count ? r.Cells[i] : null;
            db.Add(new ImportRowResult
            {
                OrgId = orgId, Id = Ids.New(), BatchId = batchId, RowNumber = r.RowNumber, RawValues = JsonSerializer.Serialize(raw, Json),
                Outcome = ImportRowStates.Pending, ExternalKey = Key(plan[r.RowNumber].ExternalKey),
            });
        }

        await db.SaveChangesAsync(ct); // one batched insert for the staged rows (Standards Guide 4)
        var duplicateOf = await DuplicateOfAsync(batch, ct);
        await audit.WriteAsync(new AuditEntry("import_batch.uploaded", RecordType, batchId, null, new
        {
            batch_number = batch.BatchNumber, kind = template.TargetKind, template_version = template.Version, file_name = name, file_hash = batch.FileHash,
            rows = batch.RowsTotal, duplicate_of = duplicateOf, column_map = map, // ONB-R7-5: the header-name pairs, never cell values
        }), ct);
        if (map is not null)
        {
            await audit.WriteAsync(new AuditEntry(ImportEvents.BatchMapped, RecordType, batchId, null,
                new { batch_number = batch.BatchNumber, kind = template.TargetKind, pairs = map.Count, mapping = map }), ct);
        }
        var warnings = header.Warnings.ToList();
        // R7a (F130, WOM-44 AC4): the template's own staging warnings (for example duplicate keys already imported); read-only
        if (template is IImportStagingCheck check) warnings.AddRange(await check.StagingWarningsAsync([.. plan.Values.OrderBy(p => p.RowNumber).Select(p => p.Values)], ct));
        if (duplicateOf is not null) warnings.Add($"This file was already imported in batch {duplicateOf}. Importing it again creates nothing new: rows that match are reported unchanged.");
        log.LogInformation("Import batch {BatchId} staged: {Rows} rows of {Kind}", batchId, batch.RowsTotal, template.TargetKind);
        return (await DetailAsync(batchId, warnings, ct), warnings);
    }

    // ---------------------------------------------------------------- dry run and commit (steps 4 and 5)

    public Task<ImportBatchDetail> DryRunAsync(Guid id, RunImport req, CancellationToken ct = default) => RunAsync(id, req, true, ct);

    public Task<ImportBatchDetail> CommitAsync(Guid id, RunImport req, CancellationToken ct = default) => RunAsync(id, req, false, ct);

    private async Task<ImportBatchDetail> RunAsync(Guid id, RunImport req, bool dryRun, CancellationToken ct)
    {
        var batch = await LockVisibleAsync(id, ct);
        if (req.RowVersion != batch.RowVersion) throw new ConcurrencyException();
        if (batch.Status is not (ImportBatchStatuses.Validated or ImportBatchStatuses.DryRunDone))
        {
            throw new ConflictException($"This batch is {StatusText(batch.Status)} and cannot be run again. Upload the file again to start a new batch.");
        }

        var mode = (req.Mode ?? string.Empty).Trim();
        // PLT-23 AC1 (R6d): an import never removes records; a replace request is refused at the mode field and audited as a denied delete
        if (string.Equals(mode, "replace", StringComparison.OrdinalIgnoreCase))
        {
            throw DeleteDenial.Mark(new ValidationException("mode", "An import cannot replace or remove existing records: records are kept by the retention rules and are never deleted by users. Choose create only or update existing, and retire records instead."), "import_batch", id);
        }

        if (mode is not (ImportModes.CreateOnly or ImportModes.Update)) throw new ValidationException("mode", "Choose create only or update existing.");
        var (template, _) = await TemplateOfAsync(batch, ct);
        await EnsureMayImportAsync(template, ct);
        // Run 7 ONB-R7-1: the template's own run guards (users: create only, mail needed to commit, the daily bound); dry-run warnings
        IReadOnlyList<string> runWarnings = template is IImportRunGuard guard ? await guard.BeforeRunAsync(mode, dryRun, batch.RowsTotal, ct) : [];
        var source = await files.ReadAsync(batch.SourceFileId, ct) ?? throw new ConflictException("The uploaded file is no longer available. Upload it again.");
        var doc = Csv.ParseForImport(source.Content);
        // ONB-R7-5-AC5: every run re-applies the map stored at upload to the re-read header (the one mapping function)
        var map = StoredMap(batch);
        var header = ImportPlan.CheckHeader(ImportPlan.ApplyMap(doc.Header, map), template.Columns, (template as IImportColumnAliases)?.ColumnAliases, map is not null);
        var plan = ImportPlan.Plan(doc, header, template.Columns, (template as IImportParentLink)?.ParentKeyColumn);

        var batchId = batch.Id;
        var batchNumber = batch.BatchNumber;
        var skip = req.SkipBadRows;
        var outcomes = await ApplyAsync(template, plan, batchId, batchNumber, mode, skip, dryRun, ct);
        // Run 14 R7 (REF-69, additive): the template's own summary lines of the run (read-only), shown with the run's warnings
        if (template is IImportRunSummary summary) runWarnings = [.. runWarnings, .. await summary.RunSummaryAsync(batchId, [.. plan.Select(p => p.Values)], dryRun, ct)];

        // reload: the change tracker was cleared after every row
        batch = await db.Set<ImportBatch>().SingleAsync(b => b.Id == batchId, ct);
        var errors = outcomes.Values.Count(o => o.Outcome == ImportOutcomes.Error);
        var rejected = !dryRun && errors > 0 && !skip;
        var results = await db.Set<ImportRowResult>().Where(r => r.BatchId == batchId).ToListAsync(ct);
        foreach (var r in results)
        {
            var o = outcomes[r.RowNumber];
            var outcome = o.Outcome;
            var messages = o.Messages.ToList();
            if (outcome == ImportOutcomes.Error && !dryRun && skip) outcome = ImportRowStates.Skipped;
            else if (rejected && outcome != ImportOutcomes.Error)
            {
                outcome = ImportRowStates.Pending;
                messages = [new ImportMessage(null, $"Not imported: the batch was rejected because {errors} row(s) have errors and skip bad rows was off.")];
            }

            r.Outcome = outcome;
            r.Messages = messages.Count == 0 ? null : JsonSerializer.Serialize(messages, Json);
            r.ExternalKey = Key(o.ExternalKey) ?? r.ExternalKey;
            var keep = !dryRun && !rejected && outcome is ImportOutcomes.Created or ImportOutcomes.Updated or ImportOutcomes.Unchanged;
            r.TargetRecordType = keep ? o.TargetRecordType : null;
            r.TargetRecordId = keep ? o.TargetRecordId : null;
        }

        batch.Mode = mode;
        batch.SkipBadRows = skip;
        var created = results.Count(r => r.Outcome == ImportOutcomes.Created);
        var updated = results.Count(r => r.Outcome == ImportOutcomes.Updated);
        var unchanged = results.Count(r => r.Outcome == ImportOutcomes.Unchanged);
        var bad = results.Count(r => r.Outcome is ImportOutcomes.Error or ImportRowStates.Skipped);
        batch.RowsAccepted = rejected ? 0 : created + updated;
        batch.RowsUnchanged = rejected ? 0 : unchanged;
        batch.RowsError = bad;
        batch.Status = dryRun ? ImportBatchStatuses.DryRunDone : rejected ? ImportBatchStatuses.Rejected : ImportBatchStatuses.Committed;
        if (batch.Status == ImportBatchStatuses.Committed)
        {
            batch.CommittedAt = clock.UtcNow;
            batch.CommittedBy = actor.ActorKind == ActorKind.User ? actor.ActorId : null;
        }

        batch.ErrorReportFileId = bad > 0 ? (await files.StoreAsync(ErrorFileName(source.File.OriginalName), "text/csv", ErrorFile(Redacted(doc, template, map), results), RecordType, batchId, ct)).Id : null;
        await db.SaveChangesAsync(ct);

        if (batch.Status == ImportBatchStatuses.Committed && template is IImportBatchObserver observer)
        {
            // R7a (F130, WOM-44 AC1): the module's own completion event, in the commit's transaction
            await observer.CommittedAsync(new ImportBatchCommitted(batchId, batchNumber, source.File.OriginalName, created, updated, unchanged, bad, skip), ct);
        }

        if (!dryRun)
        {
            // one batch-level audit event; each record the batch created or changed has its own event with source import_batch
            await audit.WriteAsync(new AuditEntry(rejected ? "import_batch.rejected" : "import_batch.committed", RecordType, batchId,
                new { status = ImportBatchStatuses.DryRunDone },
                new { status = batch.Status, batch_number = batchNumber, kind = template.TargetKind, mode, skip_bad_rows = skip, created, updated, unchanged, errors = bad }), ct);
        }

        log.LogInformation("Import batch {BatchId} {Run}: {Created} created, {Updated} updated, {Unchanged} unchanged, {Errors} errors -> {Status}",
            batchId, dryRun ? "dry run" : "commit", created, updated, unchanged, bad, batch.Status);
        return await DetailAsync(batchId, runWarnings, ct);
    }

    /// <summary>
    /// The one apply path for dry run and commit. Returns the outcome per row number. Leaves the change tracker empty.
    /// The dry run (and a rejected commit) rolls every row back; a template exception that is not a domain error
    /// rolls the run back and propagates (the batch stays as it was).
    /// </summary>
    private async Task<Dictionary<int, ImportRowOutcome>> ApplyAsync(IImportTemplate template, IReadOnlyList<PlannedRow> plan, Guid batchId, string batchNumber,
        string mode, bool skipBadRows, bool dryRun, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction ?? throw new TenantContextRequiredException();
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var previousSource = actor.Source;
        actor.Source = "import_batch";
        keys.BeginRun();
        var outcomes = new Dictionary<int, ImportRowOutcome>();
        await tx.CreateSavepointAsync(RunSavepoint, ct);
        try
        {
            foreach (var row in plan)
            {
                if (row.PreErrors.Count > 0)
                {
                    outcomes[row.RowNumber] = ImportRowOutcome.Fail(row.ExternalKey, [.. row.PreErrors]);
                    continue;
                }

                await tx.CreateSavepointAsync(RowSavepoint, ct);
                ImportRowOutcome outcome;
                try
                {
                    outcome = await template.ApplyRowAsync(new ImportRowContext(batchId, batchNumber, row.RowNumber, mode, dryRun), row.Values, ct);
                }
                catch (DomainException ex)
                {
                    outcome = ImportRowOutcome.Fail(row.ExternalKey, [.. Messages(ex)]);
                }
                catch (DbUpdateException ex) when (Postgres(ex)?.SqlState?.StartsWith("23", StringComparison.Ordinal) == true)
                {
                    outcome = ImportRowOutcome.Fail(row.ExternalKey, new ImportMessage(null, "This row conflicts with an existing record (a value that must be unique is already used)."));
                }

                if (outcome.Outcome == ImportOutcomes.Error) await tx.RollbackToSavepointAsync(RowSavepoint, ct);
                else
                {
                    await tx.ReleaseSavepointAsync(RowSavepoint, ct);
                    if (Key(outcome.ExternalKey ?? row.ExternalKey) is { } k && outcome.TargetRecordId is { } target) keys.Register(template.TargetKind, k, target);
                }

                outcomes[row.RowNumber] = outcome with { ExternalKey = outcome.ExternalKey ?? row.ExternalKey };
                db.ChangeTracker.Clear(); // keeps SaveChanges O(1) per row on large files; templates do not carry entities across rows
            }

            var anyError = outcomes.Values.Any(o => o.Outcome == ImportOutcomes.Error);
            if (dryRun || (anyError && !skipBadRows)) await tx.RollbackToSavepointAsync(RunSavepoint, ct);
            else await tx.ReleaseSavepointAsync(RunSavepoint, ct);
            return outcomes;
        }
        catch
        {
            await tx.RollbackToSavepointAsync(RunSavepoint, CancellationToken.None);
            throw;
        }
        finally
        {
            db.ChangeTracker.Clear();
            keys.BeginRun();
            actor.Source = previousSource;
        }
    }

    private static IEnumerable<ImportMessage> Messages(DomainException ex)
    {
        if (ex is ValidationException v && v.Errors.Count > 0)
        {
            foreach (var (field, texts) in v.Errors)
            {
                if (field == "acknowledgedWarnings") continue;
                foreach (var t in texts) yield return new ImportMessage(field, t);
            }

            yield break;
        }

        yield return new ImportMessage(null, ex.Message);
    }

    private static PostgresException? Postgres(Exception? ex)
    {
        while (ex is not null)
        {
            if (ex is PostgresException pg) return pg;
            ex = ex.InnerException;
        }

        return null;
    }

    // ---------------------------------------------------------------- undo

    public async Task<UndoCheck> UndoCheckAsync(Guid id, CancellationToken ct = default)
    {
        var batch = await LoadVisibleAsync(id, ct);
        var (template, _) = await TemplateOfAsync(batch, ct);
        var rows = await CreatedRowsAsync(id, ct);
        if (batch.Status != ImportBatchStatuses.Committed) return new UndoCheck(false, $"Only a committed batch can be undone; this batch is {StatusText(batch.Status)}.", rows.Count);
        if (rows.Count == 0) return new UndoCheck(false, "This batch created no records, so there is nothing to undo.", 0);
        var blocker = await BlockerAsync(template, rows, ct);
        return new UndoCheck(blocker is null, blocker, rows.Count);
    }

    /// <summary>
    /// AST-08 S6: undo only when nothing the batch created has been used since; otherwise refused with the reason (the
    /// user retires the records instead). Undo retires or closes each created record as its module requires (never a
    /// hard delete), marks the batch undone and writes one batch audit event. Records the batch updated stay as they are.
    /// </summary>
    public async Task<ImportBatchDetail> UndoAsync(Guid id, UndoImport req, CancellationToken ct = default)
    {
        var batch = await LockVisibleAsync(id, ct);
        if (req.RowVersion != batch.RowVersion) throw new ConcurrencyException();
        var reason = (req.Reason ?? string.Empty).Trim();
        if (reason.Length == 0) throw new ValidationException("reason", "Give a reason for undoing the batch.");
        if (reason.Length > 500) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        if (batch.Status != ImportBatchStatuses.Committed) throw new ConflictException($"Only a committed batch can be undone; this batch is {StatusText(batch.Status)}.");
        var (template, _) = await TemplateOfAsync(batch, ct);
        await EnsureMayImportAsync(template, ct);
        var rows = await CreatedRowsAsync(id, ct);
        if (rows.Count == 0) throw new ConflictException("This batch created no records, so there is nothing to undo.");
        if (await BlockerAsync(template, rows, ct) is { } blocker) throw new ConflictException($"Undo is not possible: {blocker} Retire the records instead.");

        var batchNumber = batch.BatchNumber;
        var previousSource = actor.Source;
        actor.Source = "import_batch";
        try
        {
            // newest first (UUIDv7 ids are time ordered), so components go before the record they belong to
            foreach (var r in rows.OrderByDescending(r => r.TargetRecordId))
            {
                await template.UndoAsync(r.TargetRecordType!, r.TargetRecordId!.Value, $"Import batch {batchNumber} undone: {reason}", ct);
                db.ChangeTracker.Clear();
            }
        }
        finally
        {
            actor.Source = previousSource;
        }

        batch = await db.Set<ImportBatch>().SingleAsync(b => b.Id == id, ct);
        batch.Status = ImportBatchStatuses.Undone;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("import_batch.undone", RecordType, id, new { status = ImportBatchStatuses.Committed },
            new { status = ImportBatchStatuses.Undone, batch_number = batchNumber, records_undone = rows.Count }, reason), ct);
        return await DetailAsync(id, [], ct);
    }

    private async Task<List<ImportRowResult>> CreatedRowsAsync(Guid batchId, CancellationToken ct) =>
        await db.Set<ImportRowResult>().AsNoTracking()
            .Where(r => r.BatchId == batchId && r.Outcome == ImportOutcomes.Created && r.TargetRecordId != null && r.TargetRecordType != null)
            .OrderBy(r => r.RowNumber).ToListAsync(ct);

    private static async Task<string?> BlockerAsync(IImportTemplate template, IReadOnlyList<ImportRowResult> rows, CancellationToken ct)
    {
        foreach (var r in rows)
        {
            if (await template.UndoBlockerAsync(r.TargetRecordType!, r.TargetRecordId!.Value, ct) is { } why) return $"row {r.RowNumber}: {why}";
        }

        return null;
    }

    // ---------------------------------------------------------------- reads (list, detail, rows, files)

    /// <summary>Server sort (UX1 contract E): the list's columns; default newest first.</summary>
    private static readonly SortMap<BatchRow> ListSorts = SortMap<BatchRow>.By(x => x.B.Id)
        .Key("batchNumber", x => x.B.BatchNumber).Key("kind", x => x.TargetKind).Key("fileName", x => x.OriginalName).Key("uploadedByName", x => x.UserName)
        .Key("uploadedAt", x => x.B.CreatedAt).Key("status", x => x.B.Status).Key("rowsTotal", x => x.B.RowsTotal).Key("rowsError", x => x.B.RowsError);

    /// <summary>A batch with its template kind, file name and uploader (the list's row before paging).</summary>
    private sealed class BatchRow
    {
        public ImportBatch B { get; init; } = default!;
        public string TargetKind { get; init; } = default!;
        public string OriginalName { get; init; } = default!;
        public string? UserName { get; init; }
    }

    /// <summary>
    /// The batch list. UX1 contract A (Orchestrator ruling 2): an uncommitted batch (a draft) is listed to its owner only,
    /// with the wizard step it resumes at; committed, rejected, undone and discarded batches keep the Run 1 visibility
    /// (the uploader, or imports.view on all sites; system jobs see every batch).
    /// </summary>
    public async Task<ImportPage> ListAsync(ImportQuery q, CancellationToken ct = default)
    {
        var max = await rules.IntAsync(RuleSets.Operational, "page.max_size", ct);
        var size = Math.Clamp(q.PageSize <= 0 ? 25 : q.PageSize, 1, max);
        var page = Math.Max(1, q.Page);
        var any = await db.Set<ImportBatch>().AnyAsync(ct);
        var query = from b in db.Set<ImportBatch>()
                    join t in db.Set<ImportTemplate>() on b.ImportTemplateId equals t.Id
                    join f in db.Set<FileObject>() on b.SourceFileId equals f.Id
                    join u in db.Set<AppUser>() on b.CreatedBy equals u.Id into us
                    from u in us.DefaultIfEmpty()
                    select new BatchRow { B = b, TargetKind = t.TargetKind, OriginalName = f.OriginalName, UserName = u != null ? u.FullName : null };
        if (!string.IsNullOrWhiteSpace(q.Status)) query = query.Where(x => x.B.Status == q.Status);
        if (!string.IsNullOrWhiteSpace(q.Kind)) query = query.Where(x => x.TargetKind == q.Kind);
        var effective = await EffectiveAsync(ct);
        var me = actor.ActorId;
        if (!SeesEveryBatch(effective)) query = query.Where(x => x.B.CreatedBy == me);
        if (effective is not null)
        {
            query = query.Where(x => x.B.CreatedBy == me || (x.B.Status != ImportBatchStatuses.Validated && x.B.Status != ImportBatchStatuses.DryRunDone));
        }

        var ordered = ListSorts.Apply(query, q.Sort) ?? query.OrderByDescending(x => x.B.CreatedAt).ThenByDescending(x => x.B.Id);
        var total = await query.CountAsync(ct);
        var rows = await ordered.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        var canStart = effective is null || effective.Has(Areas.Imports, Actions.Create);
        return new ImportPage(rows.Select(x => new ImportListItem(x.B.Id, x.B.BatchNumber, x.TargetKind, x.OriginalName, x.UserName ?? "Wrenchwell system", x.B.CreatedAt,
                x.B.Status, x.B.RowsTotal, x.B.RowsAccepted + x.B.RowsUnchanged, x.B.RowsError, x.B.ErrorReportFileId != null, DraftOf(x.B.Status),
                ImportBatchStatuses.IsUncommitted(x.B.Status))).ToList(),
            total, page, size, any, canStart, await OrgZoneAsync(ct));
    }

    private static ImportDraftStep? DraftOf(string status) =>
        ImportBatchStatuses.DraftStep(status) is { } step ? new ImportDraftStep(step, ImportBatchStatuses.DraftSteps) : null;

    /// <summary>
    /// Other people's drafts (GET /imports/drafts/others, imports.administer): owner, kind, file name, age and step only,
    /// so an administrator can see what is left unfinished and discard it. Never the rows or the file, and no resume.
    /// </summary>
    public async Task<OtherDraftList> OtherDraftsAsync(CancellationToken ct = default)
    {
        if (!AdministersEveryBatch(await EffectiveAsync(ct))) throw new ForbiddenException($"Other people's drafts need the {Areas.Imports}.{Actions.Administer} permission on all sites.");
        var me = actor.ActorId;
        var rows = await (from b in db.Set<ImportBatch>()
                          join t in db.Set<ImportTemplate>() on b.ImportTemplateId equals t.Id
                          join f in db.Set<FileObject>() on b.SourceFileId equals f.Id
                          join u in db.Set<AppUser>() on b.CreatedBy equals u.Id into us
                          from u in us.DefaultIfEmpty()
                          where b.CreatedBy != me && (b.Status == ImportBatchStatuses.Validated || b.Status == ImportBatchStatuses.DryRunDone)
                          orderby b.CreatedAt descending, b.Id descending
                          select new { b.Id, b.BatchNumber, t.TargetKind, f.OriginalName, UserName = u != null ? u.FullName : null, b.CreatedAt, b.Status, b.RowVersion })
            .ToListAsync(ct);
        return new OtherDraftList(rows.Select(r => new OtherDraftItem(r.Id, r.BatchNumber, r.TargetKind, r.OriginalName, r.UserName ?? "Wrenchwell system", r.CreatedAt,
            ImportBatchStatuses.DraftStep(r.Status)!.Value, ImportBatchStatuses.DraftSteps, r.RowVersion)).ToList());
    }

    // ---------------------------------------------------------------- discard (UX1 contract A)

    /// <summary>
    /// Discards an unfinished import: allowed to its owner and to an imports.administer holder (and to system jobs, the
    /// draft lifetime); anyone else gets the same 404 as a missing batch. Only an uncommitted batch can be discarded (409
    /// otherwise); a stale row version is 412. Status, discarded_at and discarded_by change in one update (the database
    /// requires them together); nothing the batch staged is imported. Audited as import.discarded.
    /// </summary>
    public async Task DiscardAsync(Guid id, DiscardImport req, CancellationToken ct = default)
    {
        var reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        if (reason is { Length: > 500 }) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        if (req.RowVersion is not { } rowVersion) throw new ValidationException("rowVersion", "Reload the import and try again.");
        var batch = await LockAsync(id, ct);
        var effective = await EffectiveAsync(ct);
        var owner = batch.CreatedBy == actor.ActorId;
        var administers = AdministersEveryBatch(effective); // CSE-UX1-02: an own all-sites grant, as the Run 1 visibility rule
        var mayDiscard = owner || administers;
        var visible = ImportBatchStatuses.IsUncommitted(batch.Status) ? mayDiscard : owner || SeesEveryBatch(effective);
        if (!visible) throw new NotFoundException("Import batch");
        if (rowVersion != batch.RowVersion) throw new ConcurrencyException();
        if (!ImportBatchStatuses.IsUncommitted(batch.Status))
        {
            throw new ConflictException($"This batch is {StatusText(batch.Status)}. Only an unfinished import can be discarded.");
        }

        if (!mayDiscard) throw new ForbiddenException($"Discarding another person's import needs the {Areas.Imports}.{Actions.Administer} permission.");
        await DiscardLockedAsync(batch, reason, ct);
    }

    /// <summary>
    /// The draft lifetime (worker job imports.discard_expired): every uncommitted batch older than the organization's
    /// import_draft_days is discarded by the system actor with the reason "Draft lifetime passed". Returns how many.
    /// </summary>
    public async Task<int> DiscardExpiredAsync(CancellationToken ct = default)
    {
        var days = await db.Set<TenantConfiguration>().Select(c => c.ImportDraftDays).SingleOrDefaultAsync(ct);
        if (days < 1) return 0; // no configuration row: nothing is discarded by default
        var cutoff = clock.UtcNow.AddDays(-days);
        var expired = await db.Set<ImportBatch>()
            // code review / CSE-UX1-10: the lifetime counts from the draft's last activity (upload, dry run), not the upload
            .Where(b => (b.Status == ImportBatchStatuses.Validated || b.Status == ImportBatchStatuses.DryRunDone) && b.UpdatedAt < cutoff)
            .OrderBy(b => b.UpdatedAt).Select(b => b.Id).ToListAsync(ct);
        foreach (var id in expired)
        {
            var batch = await LockAsync(id, ct);
            if (!ImportBatchStatuses.IsUncommitted(batch.Status)) continue;
            await DiscardLockedAsync(batch, DraftLifetimeReason, ct);
        }

        if (expired.Count > 0) log.LogInformation("Draft lifetime: {Count} unfinished import(s) discarded after {Days} days", expired.Count, days);
        return expired.Count;
    }

    /// <summary>The audit reason of a draft the lifetime job discarded.</summary>
    public const string DraftLifetimeReason = "Draft lifetime passed";

    private async Task DiscardLockedAsync(ImportBatch batch, string? reason, CancellationToken ct)
    {
        var before = batch.Status;
        batch.Status = ImportBatchStatuses.Discarded;
        batch.DiscardedAt = clock.UtcNow;
        batch.DiscardedBy = actor.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("import.discarded", RecordType, batch.Id, new { status = before },
            new { status = ImportBatchStatuses.Discarded, batch_number = batch.BatchNumber }, reason), ct);
        log.LogInformation("Import batch {BatchId} discarded (was {Status})", batch.Id, before);
    }

    public async Task<ImportBatchDetail> DetailAsync(Guid id, CancellationToken ct = default)
    {
        await LoadVisibleAsync(id, ct);
        return await DetailAsync(id, [], ct);
    }

    private async Task<ImportBatchDetail> DetailAsync(Guid id, IReadOnlyList<string> warnings, CancellationToken ct)
    {
        var b = await LoadAsync(id, ct);
        var (template, version) = await TemplateOfAsync(b, ct);
        var file = await db.Set<FileObject>().Where(f => f.Id == b.SourceFileId).Select(f => new { f.OriginalName, f.SizeBytes }).SingleAsync(ct);
        var names = await db.Set<AppUser>().Where(u => u.Id == b.CreatedBy || u.Id == b.CommittedBy).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var counts = await db.Set<ImportRowResult>().Where(r => r.BatchId == id).GroupBy(r => r.Outcome).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int C(string o) => counts.SingleOrDefault(x => x.Key == o)?.Count ?? 0;
        var effective = await EffectiveAsync(ct);
        bool Has(string area, string action) => effective is null || effective.Has(area, action);
        var mayImport = Has(Areas.Imports, Actions.Create) && Has(template.Permission.Area, template.Permission.Action);
        return new ImportBatchDetail(b.Id, b.BatchNumber, template.TargetKind, version, b.SourceFileId, file.OriginalName, file.SizeBytes, b.FileHash, b.Mode, b.SkipBadRows,
            b.Status, names.GetValueOrDefault(b.CreatedBy, "Wrenchwell system"), b.CreatedAt, b.CommittedBy is { } cb ? names.GetValueOrDefault(cb, "Wrenchwell system") : null,
            b.CommittedAt, b.RowsTotal,
            new ImportCounts(C(ImportOutcomes.Created), C(ImportOutcomes.Updated), C(ImportOutcomes.Unchanged), C(ImportOutcomes.Error), C(ImportRowStates.Skipped), C(ImportRowStates.Pending)),
            b.ErrorReportFileId is not null, await DuplicateOfAsync(b, ct), warnings,
            mayImport && b.Status is ImportBatchStatuses.Validated or ImportBatchStatuses.DryRunDone,
            mayImport && Has(Areas.Imports, Actions.Administer) && b.Status == ImportBatchStatuses.Committed,
            b.RowVersion, await OrgZoneAsync(ct))
        {
            ColumnMap = StoredMap(b), // ONB-R7-5: read-only here (the detail page's "Columns mapped" list)
        };
    }

    public async Task<ImportRowPage> RowsAsync(Guid id, string? outcome, int page, int pageSize, CancellationToken ct = default)
    {
        await EnsureRowsReadableAsync(await LoadVisibleAsync(id, ct), ct);
        var max = await rules.IntAsync(RuleSets.Operational, "page.max_size", ct);
        var size = Math.Clamp(pageSize <= 0 ? 25 : pageSize, 1, max);
        page = Math.Max(1, page);
        var q = db.Set<ImportRowResult>().Where(r => r.BatchId == id);
        if (!string.IsNullOrWhiteSpace(outcome)) q = q.Where(r => r.Outcome == outcome);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderBy(r => r.RowNumber).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new ImportRowPage(rows.Select(r => new ImportRowView(r.RowNumber,
            JsonSerializer.Deserialize<Dictionary<string, string?>>(r.RawValues, Json) ?? [], r.Outcome,
            r.Messages is null ? [] : JsonSerializer.Deserialize<List<ImportMessage>>(r.Messages, Json) ?? [], r.ExternalKey, r.TargetRecordType, r.TargetRecordId)).ToList(),
            total, page, size);
    }

    public async Task<StoredFileContent> ErrorFileAsync(Guid id, CancellationToken ct = default)
    {
        var b = await LoadVisibleAsync(id, ct);
        await EnsureRowsReadableAsync(b, ct);
        if (b.ErrorReportFileId is not { } fileId) throw new NotFoundException("Error report");
        var f = await files.ReadAsync(fileId, ct) ?? throw new NotFoundException("Error report");
        return new StoredFileContent(f.Content, f.File.OriginalName);
    }

    public async Task<StoredFileContent> SourceFileAsync(Guid id, CancellationToken ct = default)
    {
        var b = await LoadVisibleAsync(id, ct);
        // Run 5 R4 (K243, RS): a template with redacted columns (vendors: tax id) keeps them in the original file, so that file goes back
        // only to the person who uploaded it (who had the data); anyone else gets the same 404 as a missing file
        var (template, _) = await TemplateOfAsync(b, ct);
        await EnsureRowsReadableAsync(b, ct);
        if (template is IImportRedactedColumns { RedactedColumns.Count: > 0 } && b.CreatedBy != actor.ActorId) throw new NotFoundException("Source file");
        var f = await files.ReadAsync(b.SourceFileId, ct) ?? throw new NotFoundException("Source file");
        return new StoredFileContent(f.Content, f.File.OriginalName);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<ImportBatch> LoadAsync(Guid id, CancellationToken ct) =>
        await db.Set<ImportBatch>().SingleOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Import batch");

    /// <summary>
    /// R6f finding 6 (D84): a batch's detail, rows and files carry the uploaded data of every site the file touched, so they
    /// are visible to the person who uploaded it and to people holding imports.view on all sites (and to system jobs).
    /// Anyone else gets the same 404 as a batch that does not exist. R6g item 2 (D87): the same rule governs dry run, commit,
    /// undo check and undo, checked before anything runs.
    /// </summary>
    private async Task<ImportBatch> LoadVisibleAsync(Guid id, CancellationToken ct) => await EnsureVisibleAsync(await LoadAsync(id, ct), ct);

    private async Task<ImportBatch> LockVisibleAsync(Guid id, CancellationToken ct) => await EnsureVisibleAsync(await LockAsync(id, ct), ct);

    /// <remarks>
    /// UX1 contract A (Orchestrator ruling 2): an uncommitted batch (a draft) is its owner's only - anyone else, whatever
    /// their role or site scope, gets the same 404 (system jobs excepted). Other people's drafts are listed to
    /// administrators through <see cref="OtherDraftsAsync"/> without their rows or file.
    /// </remarks>
    private async Task<ImportBatch> EnsureVisibleAsync(ImportBatch b, CancellationToken ct)
    {
        if (b.CreatedBy == actor.ActorId) return b;
        var effective = await EffectiveAsync(ct);
        if (effective is not null && ImportBatchStatuses.IsUncommitted(b.Status)) throw new NotFoundException("Import batch");
        if (!SeesEveryBatch(effective)) throw new NotFoundException("Import batch");
        return b;
    }

    /// <summary>UX1 (CSE-UX1-02): other people's drafts are an organization-wide view, so only an own all-sites imports.administer grant.</summary>
    private static bool AdministersEveryBatch(EffectiveAccess? effective) =>
        effective is null || (effective.OwnGrants.TryGetValue($"{Areas.Imports}.{Actions.Administer}", out var sites) && sites.AllSites);

    private static bool SeesEveryBatch(EffectiveAccess? effective) =>
        effective is null || (effective.OwnGrants.TryGetValue($"{Areas.Imports}.{Actions.View}", out var sites) && sites.AllSites);

    /// <summary>The batch row locked for the run (FOR UPDATE): two runs of one batch never overlap.</summary>
    private async Task<ImportBatch> LockAsync(Guid id, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.import_batch WHERE org_id = {org} AND id = {id} FOR UPDATE", ct);
        return await LoadAsync(id, ct);
    }

    private async Task<(IImportTemplate Template, int Version)> TemplateOfAsync(ImportBatch b, CancellationToken ct)
    {
        var row = await db.Set<ImportTemplate>().Where(t => t.Id == b.ImportTemplateId).Select(t => new { t.TargetKind, t.Version }).SingleAsync(ct);
        var template = templates.FirstOrDefault(t => t.TargetKind == row.TargetKind && t.Version == row.Version)
                       ?? throw new ConflictException($"The {row.TargetKind} template version {row.Version} is no longer available.");
        return (template, row.Version);
    }

    private async Task<string?> DuplicateOfAsync(ImportBatch b, CancellationToken ct) =>
        await db.Set<ImportBatch>().Where(x => x.FileHash == b.FileHash && x.Id != b.Id && x.ImportTemplateId == b.ImportTemplateId && x.Status == ImportBatchStatuses.Committed)
            .OrderByDescending(x => x.CommittedAt).Select(x => x.BatchNumber).FirstOrDefaultAsync(ct);

    private async Task<EffectiveAccess?> EffectiveAsync(CancellationToken ct) =>
        ActorKinds.IsEvaluated(actor.ActorKind) ? await access.ForUserAsync(actor.ActorId, null, ct) : null;

    /// <summary>imports.create plus the template's own permission (for example assets.create). System actors (seed, worker) may import.</summary>
    private async Task EnsureMayImportAsync(IImportTemplate template, CancellationToken ct)
    {
        // Run 7 ONB-R7-1 (RB-5): a person-only template (users) is never staged, run or undone by a service account (API key)
        if (template is IImportRunGuard { PersonOnly: true } && actor.ActorKind == ActorKind.ServiceAccount)
        {
            throw new CodedException(403, ImportErrors.PersonOnly, "Only a person can run this import. An API key cannot import people.");
        }

        var effective = await EffectiveAsync(ct);
        if (effective is null) return;
        if (!effective.Has(Areas.Imports, Actions.Create) || !effective.Has(template.Permission.Area, template.Permission.Action))
        {
            throw new ForbiddenException($"Importing this template needs the {Areas.Imports}.{Actions.Create} and {template.Permission.Area}.{template.Permission.Action} permissions.");
        }
    }

    private async Task<string> OrgZoneAsync(CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        using (db.UnscopedRegistryRead())
        {
            return await db.Set<Organization>().Where(o => o.Id == org).Select(o => o.DefaultTimeZone).SingleAsync(ct);
        }
    }

    private static string? Key(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Length > 100 ? key[..100] : key.Trim();

    private static string StatusText(string status) => status switch
    {
        ImportBatchStatuses.DryRunDone => "dry run done",
        _ => status,
    };

    private static string ErrorFileName(string source)
    {
        var stem = Path.GetFileNameWithoutExtension(source);
        if (stem.Length > 150) stem = stem[..150];
        return $"{stem}-errors.csv";
    }

    /// <summary>
    /// Run 7 ONB-R7-7 (RB-17): the tenant limit import_rows and the template's own rule-data row limit (Run 5 K233), both answered with the
    /// one size-refusal shape (422 import_too_large, rowCount and maxRows, errors.file) before anything is stored. K368: the tenant limit,
    /// 429 before Run 7, is now 422 import_too_large like every other row limit.
    /// </summary>
    private async Task EnsureRowLimitsAsync(IImportTemplate template, int rows, CancellationToken ct)
    {
        try
        {
            await limits.EnsureWithinAsync(LimitKinds.ImportRows, rows, ct);
        }
        catch (TenantLimitExceededException e) when (e.Kind == LimitKinds.ImportRows)
        {
            var max = (long)e.Limit;
            throw SizeRefusal.ImportTooLarge(rows, max,
                $"The file has {rows} rows; your organization's limit is {max} rows per import. Split it into smaller files.");
        }

        if (template is IImportRowLimit rowLimit && await rowLimit.MaxRowsAsync(ct) is var maxRows && rows > maxRows)
        {
            throw SizeRefusal.ImportRows(rows, maxRows, $"{template.TargetKind} import");
        }
    }

    /// <summary>Run 7 ONB-R7-1 (RB-7): the rows, source file and error file of a template with its own rows permission (users: users.view).</summary>
    private async Task EnsureRowsReadableAsync(ImportBatch b, CancellationToken ct)
    {
        var (template, _) = await TemplateOfAsync(b, ct);
        if (template is not IImportRowsPermission { RowsPermission: var (area, action) }) return;
        var effective = await EffectiveAsync(ct);
        if (effective is not null && !effective.Has(area, action))
        {
            throw new ForbiddenException($"The rows and files of this import need the {area}.{action} permission.");
        }
    }

    /// <summary>ONB-R7-5: the posted map with names trimmed; null when no map (null or empty) was sent.</summary>
    private static Dictionary<string, string>? MapOf(IReadOnlyDictionary<string, string>? posted)
    {
        if (posted is null || posted.Count == 0) return null;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (source, target) in posted)
        {
            var key = (source ?? string.Empty).Trim();
            if (!map.TryAdd(key, (target ?? string.Empty).Trim())) throw ColumnMapInvalid($"The file column \"{key}\" is mapped more than once.");
        }

        return map;
    }

    /// <summary>ONB-R7-5: the map stored with the batch at upload (header-name pairs), or null.</summary>
    private static Dictionary<string, string>? StoredMap(ImportBatch b) =>
        string.IsNullOrWhiteSpace(b.ColumnMap) ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(b.ColumnMap, Json);

    private static CodedException ColumnMapInvalid(string problem) =>
        new(422, ImportErrors.ColumnMapInvalid, problem, new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["columnMap"] = [problem] } });

    /// <summary>
    /// Run 5 R4 (K233): the document with the template's redacted columns masked (non-empty cells only); unchanged for other templates.
    /// Run 7 ONB-R7-5 (RB-13, AC3): the redacted columns are found on the MAPPED header (the one mapping function), so a renamed tax id
    /// column is masked exactly like the template's own; the document keeps the person's own header for the staged rows and the error file.
    /// </summary>
    private static CsvDocument Redacted(CsvDocument doc, IImportTemplate template, IReadOnlyDictionary<string, string>? map)
    {
        if (template is not IImportRedactedColumns { RedactedColumns.Count: > 0 } red) return doc;
        var effective = ImportPlan.ApplyMap(doc.Header, map);
        // code review round 1 (6): a cell is masked when its column is redacted under the mapped name OR as written in the file, so mapping
        // a redacted column (e.g. tax_id) to another column never unmasks it (K243)
        var hidden = Enumerable.Range(0, effective.Count).Where(i => red.RedactedColumns.Contains(effective[i].Trim().ToLowerInvariant())
                                                                     || (i < doc.Header.Count && red.RedactedColumns.Contains(doc.Header[i].Trim().ToLowerInvariant()))).ToHashSet();
        if (hidden.Count == 0) return doc;
        return doc with
        {
            Rows = doc.Rows.Select(r => r with { Cells = r.Cells.Select((c, i) => hidden.Contains(i) && !string.IsNullOrWhiteSpace(c) ? ImportRedaction.Mask : c).ToList() }).ToList(),
        };
    }

    /// <summary>
    /// The bad rows as the same CSV (same columns, same order, original cells) plus row_number and error. Every cell is
    /// neutralised against spreadsheet formulas (<see cref="Csv.Neutralise"/>, R6f finding 8): a cell that began with
    /// = + - @ tab or carriage return shows with a leading single quote.
    /// </summary>
    public static byte[] ErrorFile(CsvDocument doc, IReadOnlyList<ImportRowResult> results)
    {
        var bad = results.Where(r => r.Outcome is ImportOutcomes.Error or ImportRowStates.Skipped).ToDictionary(r => r.RowNumber);
        var header = doc.Header.Concat([ImportPlan.RowNumberColumn, ImportPlan.ErrorColumn]).ToList();
        var rows = doc.Rows.Where(r => bad.ContainsKey(r.RowNumber)).Select(r =>
        {
            var cells = Enumerable.Range(0, doc.Header.Count).Select(i => i < r.Cells.Count ? r.Cells[i] : string.Empty).ToList();
            var messages = bad[r.RowNumber].Messages is { } m ? JsonSerializer.Deserialize<List<ImportMessage>>(m, Json) ?? [] : [];
            var text = string.Join("; ", messages.Where(x => !x.IsWarning).Select(x => x.Column is null ? x.Text : $"{x.Column}: {x.Text}"));
            cells.Add(r.RowNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
            cells.Add(text);
            return (IReadOnlyList<string>)cells.Select(Csv.Neutralise).ToList();
        });
        return Csv.Write(header.Select(Csv.Neutralise).ToList(), rows);
    }
}

/// <summary>A file to download.</summary>
public sealed record StoredFileContent(byte[] Content, string FileName);
