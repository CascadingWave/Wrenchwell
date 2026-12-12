namespace Wrenchwell.Modules.Imports.Contracts;

// API shapes of the import screens (scr-ast-import-wizard, scr-ast-import-list, scr-ast-import-detail), round R5a.

/// <summary>An installed template as the wizard lists it (step 1). CanImport: the user holds imports.create and the template's own permission.</summary>
public sealed record ImportTemplateView(string Kind, int Version, int ImportOrder, IReadOnlyList<ImportColumn> Columns, string PermissionArea, string PermissionAction, bool CanImport);

/// <summary>Step 2: the file as base64 (the bytes are kept exactly, so encoding is checked on the server).</summary>
public sealed record UploadImport(string? Kind, string? FileName, string? ContentBase64)
{
    /// <summary>
    /// Run 7 ONB-R7-5 (RB-13): the person's column mapping {source header as written: template column}, at most 100 pairs; a file column
    /// left out of the map is ignored without a warning. Null or empty = no mapping (the headers already fit). Header names only, never values.
    /// </summary>
    public IReadOnlyDictionary<string, string>? ColumnMap { get; init; }
}

/// <summary>Steps 4 and 5: dry run or commit with the chosen mode (create_only or update) and skip-bad-rows option.</summary>
public sealed record RunImport(string? Mode, bool SkipBadRows, int RowVersion);

public sealed record UndoImport(string? Reason, int RowVersion);

/// <summary>Discard of an unfinished import (UX1 contract A): an optional reason and the batch's row version.</summary>
public sealed record DiscardImport(string? Reason, int? RowVersion);

public sealed record ImportQuery(string? Status, string? Kind, int Page, int PageSize, Wrenchwell.SharedKernel.SortRequest? Sort = null);

/// <summary>Where a draft stands in the import wizard (step of steps); null for a batch that is not a draft.</summary>
public sealed record ImportDraftStep(int Step, int Of);

public sealed record ImportListItem(
    Guid Id,
    string BatchNumber,
    string Kind,
    string FileName,
    string UploadedByName,
    DateTimeOffset UploadedAt,
    string Status,
    int RowsTotal,
    int RowsOk,
    int RowsError,
    bool HasErrorFile,
    ImportDraftStep? Draft = null,
    bool Discardable = false);

/// <summary>
/// Another person's draft as an administrator sees it (GET /imports/drafts/others, UX1 contract A): who owns it and how
/// far it got, never its rows or file. RowVersion lets the administrator discard it.
/// </summary>
public sealed record OtherDraftItem(Guid Id, string Number, string Kind, string FileName, string OwnerName, DateTimeOffset CreatedAt, int Step, int Of, int RowVersion);

public sealed record OtherDraftList(IReadOnlyList<OtherDraftItem> Items);

public sealed record ImportPage(IReadOnlyList<ImportListItem> Items, int Total, int PageNumber, int PageSize, bool AnyBatches, bool CanStart, string TimeZone);

public sealed record ImportCounts(int Created, int Updated, int Unchanged, int Errors, int Skipped, int Pending);

public sealed record ImportBatchDetail(
    Guid Id,
    string BatchNumber,
    string Kind,
    int TemplateVersion,
    Guid SourceFileId,
    string FileName,
    long FileSizeBytes,
    string FileHash,
    string Mode,
    bool SkipBadRows,
    string Status,
    string UploadedByName,
    DateTimeOffset UploadedAt,
    string? CommittedByName,
    DateTimeOffset? CommittedAt,
    int RowsTotal,
    ImportCounts Counts,
    bool HasErrorFile,
    string? DuplicateOfBatch,
    IReadOnlyList<string> Warnings,
    bool CanRun,
    bool CanUndo,
    int RowVersion,
    string TimeZone)
{
    /// <summary>Run 7 ONB-R7-5: the column mapping stored with the batch at upload (header names only); null when the file was not mapped.</summary>
    public IReadOnlyDictionary<string, string>? ColumnMap { get; init; }
}

public sealed record ImportRowView(
    int RowNumber,
    IReadOnlyDictionary<string, string?> RawValues,
    string Outcome,
    IReadOnlyList<ImportMessage> Messages,
    string? ExternalKey,
    string? TargetRecordType,
    Guid? TargetRecordId);

public sealed record ImportRowPage(IReadOnlyList<ImportRowView> Items, int Total, int PageNumber, int PageSize);

/// <summary>Whether the batch can be undone now, and why not (scr-ast-import-detail locked state).</summary>
public sealed record UndoCheck(bool CanUndo, string? Reason, int RecordsToUndo);
