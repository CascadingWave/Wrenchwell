namespace Wrenchwell.Modules.Assets.Contracts;

// Round R5c: the asset record's documents (AST-19), warranties (AST-21), parts list (AST-20), cost of ownership
// (AST-23) and class fields (AST-09 S2). API shapes of scr-ast-asset-detail and scr-ast-asset-add.

// ---------- documents (AST-19) ----------

public sealed record UploadRulesView(IReadOnlyList<string> Extensions, IReadOnlyList<string> ContentTypes, long MaxBytes, string Citation);

public sealed record DocumentRevisionRow(
    Guid Id,
    int RevisionNo,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Sha256,
    string? RevisionNote,
    DateOnly? EffectiveDate,
    DateTimeOffset UploadedAt,
    string UploadedByName,
    DateTimeOffset? SupersededAt,
    bool Current);

public sealed record DocumentRow(
    Guid Id,
    string Title,
    Guid CategoryValueId,
    string CategoryLabel,
    string? Description,
    string Status,
    int? CurrentRevisionNo,
    bool OfflineWanted,
    DateTimeOffset? ArchivedAt,
    int RowVersion,
    IReadOnlyList<DocumentRevisionRow> Revisions,
    bool Linked = false, // Run 9 R5 (PEN-35-AC4): shown here through an open document link, owned elsewhere
    bool ApprovalRequired = false);

public sealed record DocumentPermissions(bool CanAdd, bool CanRevise, bool CanArchive, string? ReadOnlyReason);

public sealed record AssetDocumentsView(Guid AssetId, IReadOnlyList<DocumentRow> Items, IReadOnlyList<LookupItem> Categories, UploadRulesView Rules, DocumentPermissions Permissions);

/// <summary>The form fields that come with the first revision's file (multipart).</summary>
public sealed record NewDocument(string? Title, Guid? CategoryValueId, string? Description, string? RevisionNote, DateOnly? EffectiveDate);

/// <summary>The form fields that come with a new revision's file (multipart). RowVersion is the document's.</summary>
public sealed record NewRevision(string? RevisionNote, DateOnly? EffectiveDate, int? RowVersion);

/// <summary>Archive (the "retire" of a document): it stays readable and downloadable; it is never deleted.</summary>
public sealed record ArchiveDocument(string? Reason, int RowVersion);

/// <summary>A revision's bytes for download, always as an attachment.</summary>
public sealed record DocumentFile(string FileName, string ContentType, byte[] Content, string Sha256);

// ---------- warranties (AST-21) ----------

public static class WarrantyStatuses
{
    public const string NotStarted = "not_started";
    public const string Active = "active";
    public const string Expiring = "expiring";
    public const string Expired = "expired";
}

public sealed record WarrantyDocumentRef(Guid DocumentId, string Title);

public sealed record WarrantyRow(
    Guid Id,
    string Provider,
    DateOnly StartDate,
    DateOnly EndDate,
    string? Terms,
    int AlertLeadDays,
    DateOnly AlertFrom,
    string Status,
    IReadOnlyList<WarrantyDocumentRef> Documents,
    DateTimeOffset CreatedAt,
    string CreatedByName);

public sealed record AssetWarrantiesView(
    Guid AssetId,
    DateOnly Today,
    IReadOnlyList<WarrantyRow> Items,
    int DefaultLeadDays,
    string DefaultLeadDaysCitation,
    IReadOnlyList<WarrantyDocumentRef> DocumentChoices,
    bool CanAdd,
    string? ReadOnlyReason);

public sealed record NewWarranty(string? Provider, DateOnly? StartDate, DateOnly? EndDate, string? Terms, int? AlertLeadDays, IReadOnlyList<Guid>? DocumentIds);

// ---------- parts list (AST-20; INV-06 owns the bill of materials) ----------

public sealed record BomLineRow(Guid Id, string PartDescription, decimal Quantity, string? Note, Guid? PartId, DateTimeOffset CreatedAt, string CreatedByName,
    string? PartNumber = null); // Run 5 R2 (AST-20): the linked catalogue part number

public sealed record AssetBomView(Guid AssetId, IReadOnlyList<BomLineRow> Items, bool CanAdd, string? ReadOnlyReason);

public sealed record NewBomLine(string? PartDescription, decimal? Quantity, string? Note);

/// <summary>Run 5 R1 (INV-06): the catalogue part a parts list line links to; null clears the link.</summary>
public sealed record BomLinkRequest(Guid? PartId);

// ---------- cost of ownership (AST-23; computed on demand, never stored) ----------

public static class CostLineStates
{
    /// <summary>A figure computed from recorded values.</summary>
    public const string Value = "value";

    /// <summary>The asset has no value recorded for this line.</summary>
    public const string NotRecorded = "not_recorded";

    /// <summary>The source does not exist in this release (work orders); never shown as zero.</summary>
    public const string ProvidedWithWorkOrders = "provided_with_work_orders";

    /// <summary>Shown for reference; not part of the cost of ownership.</summary>
    public const string Reference = "reference";
}

/// <summary>One line of the Cost tab. Definition is the exact rule the figure was computed by (shown on screen).</summary>
public sealed record CostLine(string Code, string Label, decimal? Amount, string State, string Definition, bool InTotal);

public sealed record DowntimeCostInterval(DateTimeOffset Start, DateTimeOffset? End, decimal? Hours, decimal? RatePerHour, string? RateSource, decimal? Cost, string? NotCountedReason);

public sealed record CostOfOwnershipView(
    Guid AssetId,
    string Currency,
    IReadOnlyList<CostLine> Lines,
    decimal KnownTotal,
    string KnownTotalDefinition,
    IReadOnlyList<DowntimeCostInterval> Downtime,
    string TimeZone,
    DateTimeOffset ComputedAt);

// ---------- class fields (AST-09 S2; values in app.custom_field_value) ----------

/// <summary>A value typed as text: text as entered, number with a dot decimal, date as YYYY-MM-DD, boolean true/false, choice as listed.</summary>
public sealed record CustomFieldInput(Guid DefinitionId, string? Value);

/// <summary>A class field as the Add asset form needs it: the default pre-filled, editable.</summary>
public sealed record ClassFieldDefinitionView(Guid DefinitionId, string Label, string DataKind, IReadOnlyList<string>? Choices, bool Required, string? DefaultValue, string? HelpText);

public sealed record AssetClassFieldValue(Guid DefinitionId, string Label, string DataKind, IReadOnlyList<string>? Choices, bool Required, string? Value, string? HelpText, bool FromClass);

public sealed record AssetClassFieldsView(Guid AssetId, Guid ClassId, IReadOnlyList<AssetClassFieldValue> Fields, bool CanEdit, string? ReadOnlyReason);

public sealed record SaveClassFields(IReadOnlyList<CustomFieldInput>? Fields);
