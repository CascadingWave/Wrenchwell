namespace Wrenchwell.Modules.Assets.Contracts;

// Run 12 R1d (SAF-16, SAF-17, SAF-19 to SAF-22; Addendum S6 to S8, S28; forks F515 to F519, F602 to F612): the procedure library, its revision
// signatures, the point-of-work reads and the revision pins. Three-segment events (docs/audit/event-catalog.md); the existing names stay (F516).

/// <summary>The R1d audit events of procedures and their revisions (spec R1 section 7, events 16 to 21).</summary>
public static class ProcedureEvents
{
    public const string RevisionSigned = "assets.documentrevision.signed";
    public const string RetrainingWaived = "assets.documentrevision.retraining_waived";
    public const string RevisionPrinted = "assets.documentrevision.printed";
    public const string RevisionExported = "assets.documentrevision.exported";
    public const string PinMoved = "assets.documentpin.moved";
    public const string SupervisorNotified = "assets.documentpin.supervisor_notified";
}

/// <summary>The R1d refusal codes of the procedure library (the existing document codes stay, F516).</summary>
public static class ProcedureCodes
{
    public const string KindInvalid = "procedure_kind_invalid";
    public const string DraftExists = "procedure_draft_exists";
    public const string NothingApproved = "procedure_not_approved";
    public const string FileRequired = "procedure_file_required";
    public const string LinkTypeInvalid = "document_link_type_invalid";

    /// <summary>Run 12 R1 review item 1 (F660): a generic document write route on a document of a kind (a procedure); the procedure paths change it.</summary>
    public const string UseProcedureRoutes = "procedure_use_procedure_routes";

    /// <summary>Run 12 RF (r1c item 3): a headerless (legacy) procedure revision cannot be approved; reject it and draft a new one on the procedure route.</summary>
    public const string RevisionNoHeader = "procedure_revision_no_header";
}

/// <summary>The notification type of the supervisor notice (pack data, shipped by the energy control content).</summary>
public static class ProcedureNoticeTypes
{
    public const string NewerRevision = "procedure_newer_revision";
}

/// <summary>The procedure forms (the header's form field, F552 structure only).</summary>
public static class ProcedureForms
{
    public const string Structured = "structured";
    public const string Attached = "attached";

    public static readonly string[] All = [Structured, Attached];
}

/// <summary>POST /procedures (JSON, or multipart with a file part "file" for the attached form).</summary>
public sealed record CreateProcedure(string? Title, string? Identifier, string? Kind, string? Form, Guid? SiteId, string? IntendedUse);

/// <summary>The answer of POST /procedures: the document id, the header record of revision 1 and its number.</summary>
public sealed record ProcedureCreated(Guid Id, Guid HeaderRecordId, int RevisionNo, string Identifier, string Title, string Kind, Guid SiteId);

/// <summary>POST /procedures/{id}/revisions: a draft copying the latest approved revision (reason for change 3 to 500).</summary>
public sealed record NewProcedureRevision(string? RevisionNote, bool? MinorEdit);

public sealed record ProcedureRevisionCreated(Guid DocumentId, int RevisionNo, Guid HeaderRecordId);

/// <summary>GET /procedures: one row.</summary>
public sealed record ProcedureListItem(Guid Id, string Identifier, string Title, string Kind, Guid? SiteId, int? CurrentRevisionNo, DateOnly? EffectiveDate, string Status);

/// <summary>One revision of a procedure.</summary>
public sealed record ProcedureRevisionView(Guid Id, int RevisionNo, string State, Guid? HeaderRecordId, DateOnly? EffectiveDate, Guid? ApprovedBy, string? ApprovedByName,
    Guid CreatedBy, bool MinorEdit, string? RevisionNote);

/// <summary>An entry of the header of the newest revision (energy source, isolation point).</summary>
public sealed record ProcedureEntryView(Guid Id, string EntryKind, int Seq, IReadOnlyDictionary<string, string?> Fields, string Status);

/// <summary>GET /procedures/{id}: the procedure, its revisions, the header and entries of the newest revision and its links.</summary>
public sealed record ProcedureView(Guid Id, string Identifier, string Title, string Kind, Guid? SiteId, string Status, int? CurrentRevisionNo,
    IReadOnlyList<ProcedureRevisionView> Revisions, IReadOnlyDictionary<string, string?> Header, IReadOnlyList<ProcedureEntryView> Entries, IReadOnlyList<DocumentLinkView> Links);

/// <summary>The "no retraining needed" waiver of an approval (S9): a reason of 10 to 500 characters.</summary>
public sealed record RetrainingWaiver(string? Reason);

/// <summary>
/// The optional body of POST /documents/{id}/revisions/{n}/approve (S6, F515): the signature meaning and the credential of the signing
/// ceremony for a document of a regulated kind (a document without a kind is approved as before and ignores the body), and the waiver.
/// </summary>
public sealed record ApproveRevision(string? Meaning, string? Password, string? Credential, string? SecondFactorCode, RetrainingWaiver? NoRetraining)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(ApproveRevision);
}

/// <summary>
/// GET /documents/{id}/revisions/{n}/print: the print page data of a procedure revision (SAF-22). Run 12 R1f (F629, F630): <see cref="Layout"/>
/// is the layout of the revision's header record (its own layout version, camelCase keys), null when it has none; the page takes the section
/// order and labels and the entry columns from it.
/// </summary>
public sealed record ProcedurePrintView(Guid DocumentId, string Identifier, string Title, int RevisionNo, string State, DateOnly? EffectiveDate,
    IReadOnlyList<IReadOnlyDictionary<string, string?>> EnergySources, IReadOnlyList<IReadOnlyDictionary<string, string?>> IsolationPoints,
    IReadOnlyDictionary<string, string?> Sections, IReadOnlyDictionary<string, string?> Header, string? Banner, Guid? WorkOrderId, DateTimeOffset PrintedAt,
    System.Text.Json.Nodes.JsonObject? Layout = null);

/// <summary>GET /assets/no-procedure: a lockout-required asset with no procedure linked and no locked exception in force (SAF-17).</summary>
public sealed record NoProcedureRow(Guid AssetId, string Name, string Tag, Guid SiteId, Guid? FlaggedBy, DateTimeOffset FlaggedAt);

public sealed record NoProcedureList(IReadOnlyList<NoProcedureRow> Items, int Count);

/// <summary>
/// Run 12 R6 (SAF-70 tile procedures_gaps, D12): the number of rows GET /assets/no-procedure lists for a site, from the same query (one
/// definition, never a second derivation). The caller has already decided the site is in the viewer's scope; no access check here.
/// </summary>
public interface INoProcedureCounts
{
    Task<int> CountAsync(Guid siteId, CancellationToken ct = default);
}

/// <summary>Run 12 R1d (SAF-17): the link types of a procedure link (a common procedure covers similar machines; a specific one, one asset) and the location limit.</summary>
public static class ProcedureLinkTypes
{
    public const string Common = "common";
    public const string Specific = "specific";
    public const int LocationMax = 200;

    public static readonly string[] All = [Common, Specific];
}

/// <summary>
/// Run 12 R1d (S7, S10; F611): the shipped energy control codes the no-procedure list reads: the lockout-required asset flag and the exception
/// claim record type (pack codes named by the Addendum, not regulatory values).
/// </summary>
public static class ProcedureSafetyCodes
{
    public const string LockoutRequiredFlag = "safety.lockout_required";
    public const string ExceptionRecordType = "energy_exception";
    public const string WithdrawnField = "withdrawn";
}
