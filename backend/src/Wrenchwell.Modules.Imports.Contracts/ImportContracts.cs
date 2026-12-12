namespace Wrenchwell.Modules.Imports.Contracts;

/// <summary>
/// CSV import extension point (AST-08, PLT-34). The import framework owns staging (app.import_batch, app.import_row_result),
/// parsing, the dry run, all-or-nothing versus skip-bad-rows, duplicate external keys inside one file, the error file
/// (the same CSV plus an error column) and batch undo. A module that can be imported registers one
/// <see cref="IImportTemplate"/> per target kind in DI; the framework calls it row by row.
///
/// The dry run and the commit call exactly the same <see cref="IImportTemplate.ApplyRowAsync"/> inside one database
/// transaction; the dry run rolls that transaction back. A template therefore never branches on dry run for its
/// writes: it validates and writes as if committing. <see cref="ImportRowContext.DryRun"/> exists only for messages.
/// </summary>
public interface IImportTemplate
{
    /// <summary>platform.import_template.target_kind, for example "locations", "assets", "asset_classes", "meter_readings".</summary>
    string TargetKind { get; }

    /// <summary>Template version; the header of an uploaded file must match this version's columns.</summary>
    int Version { get; }

    /// <summary>Order in which kinds are imported when several are loaded together (classes, locations, assets, hierarchy, meters, readings).</summary>
    int ImportOrder { get; }

    /// <summary>Columns in template order. The first column named "external_key" (when present) is the idempotency key.</summary>
    IReadOnlyList<ImportColumn> Columns { get; }

    /// <summary>The permission needed to import this kind, as area and action (for example "assets", "create").</summary>
    (string Area, string Action) Permission { get; }

    /// <summary>
    /// Validate and apply one row. Re-importing a row whose external key already maps to a record must not create a
    /// second record: return "unchanged" when nothing differs, "updated" in update mode, or an error in create-only mode.
    /// Errors are returned, not thrown; an exception aborts the batch.
    /// </summary>
    Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default);

    /// <summary>
    /// Why the record a committed row created cannot be undone (it has been used since: referenced, edited, moved,
    /// has readings or history), or null when undo is allowed. Undo of a batch is refused when any row has a blocker.
    /// </summary>
    Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default);

    /// <summary>Undo one created record (retire, close or void it as the record type requires; never a hard delete unless the domain rules allow it).</summary>
    Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default);
}

public sealed record ImportColumn(string Name, bool Required, string Description, string? Example = null)
{
    /// <summary>Run 7 R3b: the header aliases the server also accepts for this column (sent with the template list so the wizard's column
    /// mapping recognises them, exactly as the server's header check does); null when none.</summary>
    public IReadOnlyList<string>? Aliases { get; init; }
}

/// <summary>Mode is "create_only" or "update" (app.import_batch.mode).</summary>
public sealed record ImportRowContext(Guid BatchId, string BatchNumber, int RowNumber, string Mode, bool DryRun);

public static class ImportOutcomes
{
    public const string Created = "created";
    public const string Updated = "updated";
    public const string Unchanged = "unchanged";
    public const string Error = "error";
}

public sealed record ImportMessage(string? Column, string Text, bool IsWarning = false);

public sealed record ImportRowOutcome(
    string Outcome,
    string? TargetRecordType,
    Guid? TargetRecordId,
    string? ExternalKey,
    IReadOnlyList<ImportMessage> Messages)
{
    public static ImportRowOutcome Fail(string? externalKey, params ImportMessage[] messages) =>
        new(ImportOutcomes.Error, null, null, externalKey, messages);
}

/// <summary>
/// Run 3 R7a (F130): other header names a template accepts for its columns (alias to column name, both lower case). A file whose
/// header uses an alias is read as if it named the column; the downloadable template always shows the column name.
/// </summary>
public interface IImportColumnAliases
{
    IReadOnlyDictionary<string, string> ColumnAliases { get; }
}

/// <summary>
/// Run 3 R7a (F130, WOM-44 AC4): warnings a template raises at staging, before any dry run (for example rows whose duplicate key is
/// already imported). Read-only: it never writes. <paramref name="rows"/> are the staged rows' values by column name.
/// </summary>
public interface IImportStagingCheck
{
    Task<IReadOnlyList<string>> StagingWarningsAsync(IReadOnlyList<IReadOnlyDictionary<string, string?>> rows, CancellationToken ct = default);
}

/// <summary>The outcome of a committed batch, handed to <see cref="IImportBatchObserver"/>.</summary>
public sealed record ImportBatchCommitted(Guid BatchId, string BatchNumber, string FileName, int Created, int Updated, int Unchanged, int Errors, bool SkipBadRows);

/// <summary>
/// Run 3 R7a (F130, WOM-44 AC1): called once when a batch of the template's kind is committed (never for a dry run or a rejected
/// commit), inside the commit's transaction, so a module can write its own completion event.
/// </summary>
public interface IImportBatchObserver
{
    Task CommittedAsync(ImportBatchCommitted batch, CancellationToken ct = default);
}

/// <summary>
/// Run 5 R4 (INV-33, fork K233): a template's own row limit (rule data, for example inventory.import max_rows), checked at staging
/// IN ADDITION to the organization's limit.import_rows. A file with more data rows is refused with 422
/// <see cref="ImportErrors.TooLarge"/> before anything is stored.
/// </summary>
public interface IImportRowLimit
{
    Task<int> MaxRowsAsync(CancellationToken ct = default);
}

public static class ImportErrors
{
    public const string TooLarge = "import_too_large";

    /// <summary>Run 7 ONB-R7-7 (RB-17): a file over file.max_bytes (SharedKernel SizeRefusal).</summary>
    public const string FileTooLarge = "import_file_too_large";

    /// <summary>Run 7 ONB-R7-5: a column mapping that names a target outside the template, maps two sources to one target, has more than 100 pairs or leaves a required column uncovered.</summary>
    public const string ColumnMapInvalid = "column_map_invalid";

    /// <summary>Run 7 ONB-R7-1 (RB-1): a mode the template does not take (the users import is create-only).</summary>
    public const string ModeNotSupported = "import_mode_not_supported";

    /// <summary>Run 7 ONB-R7-1 (RB-5): a template a service account (API key) can never run.</summary>
    public const string PersonOnly = "person_only";

    /// <summary>Run 7 ONB-R7-1 (RB-3): the commit needs the organization's mail server (invitations travel only by mail).</summary>
    public const string MailNotConfigured = "mail_not_configured";
}

/// <summary>Run 7 R3 audit events of the import framework (also listed in docs/audit/event-catalog.md).</summary>
public static class ImportEvents
{
    /// <summary>ONB-R7-5: a batch was uploaded with a column mapping (the pairs of header names; never cell values).</summary>
    public const string BatchMapped = "imports.batch.mapped";
}

/// <summary>
/// Run 7 ONB-R7-1: a template's own guards around the framework's staging and runs (the users import). The framework calls
/// <see cref="BeforeStageAsync"/> after the file is parsed and before anything is stored, and <see cref="BeforeRunAsync"/> before a dry run
/// or commit applies a row; either may refuse with a coded error. <see cref="BeforeRunAsync"/> returns warnings shown with the run's result.
/// </summary>
public interface IImportRunGuard
{
    /// <summary>True when only a person may stage, run or undo the template (a service account is refused 403 person_only).</summary>
    bool PersonOnly { get; }

    Task BeforeStageAsync(int rows, CancellationToken ct = default);

    Task<IReadOnlyList<string>> BeforeRunAsync(string mode, bool dryRun, int rows, CancellationToken ct = default);
}

/// <summary>
/// Run 7 ONB-R7-1 (RB-7): the permission needed, besides seeing the batch, to read its staged rows, its source file and its error file
/// (users: users.view, because the rows are a staff directory). The batch header and counts stay visible without it.
/// </summary>
public interface IImportRowsPermission
{
    (string Area, string Action) RowsPermission { get; }
}

/// <summary>
/// Run 5 R4 (INV-33, K233: the vendor tax id is write-only): columns whose cell values the framework never shows back. The staged row values
/// (GET /imports/{id}/rows) and the error file carry <see cref="ImportRedaction.Mask"/> instead of a non-empty value; the template itself
/// still reads the real value from the stored source file when the batch runs.
/// </summary>
public interface IImportRedactedColumns
{
    IReadOnlyCollection<string> RedactedColumns { get; }
}

public static class ImportRedaction
{
    public const string Mask = "(hidden)";
}

/// <summary>Audit entity type of an import batch (the framework's own record type; templates write their completion events against it).</summary>
public static class ImportEntityTypes
{
    public const string Batch = "import_batch";
}

/// <summary>
/// Run 14 R7 (REF-69, additive): lines a template adds to the result of a dry run or a commit after its rows were applied (for example the
/// refrigerant history's pounds by appliance against the previous batch). Read-only: it never writes. <paramref name="rows"/> are the planned
/// rows' values by column name, in file order.
/// </summary>
public interface IImportRunSummary
{
    Task<IReadOnlyList<string>> RunSummaryAsync(Guid batchId, IReadOnlyList<IReadOnlyDictionary<string, string?>> rows, bool dryRun, CancellationToken ct = default);
}
