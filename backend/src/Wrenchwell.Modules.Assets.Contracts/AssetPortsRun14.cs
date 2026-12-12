namespace Wrenchwell.Modules.Assets.Contracts;

/// <summary>
/// Run 14 R1 (F1308; REF-10, RR6): the asset create path for another module (a minimal record created inside the caller's unit of work, for
/// example the refrigerant appliance named inline in a transaction post). Exactly the Add asset path: the same validation, class rules, duplicate
/// warnings, data-quality item and audit.
/// </summary>
public interface IAssetQuickCreate
{
    Task<CreatedAsset> CreateAsync(CreateAsset req, CancellationToken ct = default);
}

/// <summary>
/// Run 14 R1 (F1308; REF-05, REF-09): the attribute value in force on a date WITH the history row it came from (the transaction stores the
/// history id of the full charge it read). The same head rule as IAttributeValues (the correction chain head of the latest changed row on or
/// before the date). Null when no value is in force: a blank value is "unknown", never zero.
/// </summary>
public interface IAttributeHistoryReader
{
    Task<IReadOnlyDictionary<string, AttributeInForce>> InForceAsync(string subjectKind, Guid subjectId, IReadOnlyCollection<string> codes, DateOnly asOf,
        CancellationToken ct = default);
}

public sealed record AttributeInForce(Guid HistoryId, string Code, string? Value, DateOnly EffectiveFrom, string EditKind);

/// <summary>
/// Run 14 R1 (REF-06; spec R1 4.1): the all-or-none attribute batch of an asset (the one POST /assets/{id}/attributes/batch path: person-only
/// protected attributes, the class verbs, the back-dated change refusal, one value per date) for another module, in the caller's unit of work.
/// </summary>
public interface IAttributeBatchPort
{
    Task<IReadOnlyList<AttributeBatchWrite>> SaveAsync(Guid assetId, AttributeBatch req, CancellationToken ct = default);
}

public sealed record AttributeBatchWrite(string Code, string? OldValue, string NewValue, DateOnly EffectiveFrom, string EditKind);

/// <summary>
/// Run 16 R5 (FX16-44, RS-R5-5, conservative: visible AND approved): the document revision a calibration record names as its method, for another
/// module, judged for the CALLER: an approved (current) revision of a document the caller may see (documents.view at the document's site and the
/// restricted-type mask, the predicate of the document picker). Hidden, absent, draft, superseded and foreign revisions all answer false.
/// </summary>
public interface IDocumentRevisionVisibility
{
    Task<bool> IsVisibleApprovedAsync(Guid revisionId, CancellationToken ct = default);

    /// <summary>The document and revision number of a STORED revision for a view, when the caller may see the document now (else null).</summary>
    Task<DocumentRevisionRef?> DescribeAsync(Guid revisionId, CancellationToken ct = default);
}

public sealed record DocumentRevisionRef(Guid DocumentId, string Title, int RevisionNo);
