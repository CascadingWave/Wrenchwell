namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>
/// Run 12 R1d (S5, S6; forks F503, F515, F519, F604): the header pack record of a procedure revision, as the document module needs it. A
/// procedure is a register document (Assets); each revision has one header pack record of the kind's header record type (Records), linked
/// from the header by a pack_record_link of kind document_revision. The approval of a revision is a person-only signature on the revision
/// (record_signature subject document_revision) that also locks the header, in the approval's transaction.
/// </summary>
public interface IProcedureHeaders
{
    /// <summary>A new header of <paramref name="recordTypeCode"/> at the site with the given field values, linked to the revision; its id.</summary>
    Task<Guid> CreateAsync(string recordTypeCode, Guid siteId, string title, IReadOnlyDictionary<string, string?> fields, Guid revisionId, int revisionNo,
        CancellationToken ct = default);

    /// <summary>A new header for a new revision: the fields and the active entries of <paramref name="sourceHeaderId"/> copied; its id.</summary>
    Task<Guid> CopyAsync(Guid sourceHeaderId, Guid revisionId, int revisionNo, string title, CancellationToken ct = default);

    /// <summary>
    /// The codes the header still lacks for approval, in layout order (F503): the required_at certify fields, then the entry kinds below
    /// their min_count_at_certify (a field or kind marked not_required_when the header's values match is skipped).
    /// </summary>
    Task<IReadOnlyList<string>> MissingAtApprovalAsync(Guid headerId, CancellationToken ct = default);

    /// <summary>
    /// The approval signature of the revision (S6, F515): the signing ceremony at the header type's level, one app.record_signature (subject
    /// document_revision, record_version = the revision's row version, the hash over the revision and its header), assets.documentrevision.signed,
    /// then the header locked by that signature. Answers the signature id.
    /// </summary>
    Task<Guid> SignRevisionAsync(ProcedureRevisionSigning request, CancellationToken ct = default);

    /// <summary>
    /// Run 15 final review (S2, F1693): marks the start of a procedure approval's writes (a savepoint of the request's transaction) BEFORE the
    /// approval writes its own audit rows, so a refusal of <see cref="SignRevisionAsync"/> rolls those writes back (releasing the audit chain head)
    /// before its required records.signature.refused row is written. True when this call set the mark.
    /// </summary>
    Task<bool> MarkSigningAsync(CancellationToken ct = default);

    /// <summary>Run 15 final review (S2): the approval succeeded; the mark this caller set is released (never on an error path).</summary>
    Task ReleaseSigningAsync(bool owned, CancellationToken ct = default);
}

/// <summary>The signing of one procedure revision (never printed: it carries the typed credential).</summary>
public sealed record ProcedureRevisionSigning(Guid DocumentId, Guid RevisionId, int RevisionNo, Guid HeaderId, Guid SiteId, string Meaning, string? Password, string? SecondFactorCode)
{
    public override string ToString() => $"ProcedureRevisionSigning {{ DocumentId = {DocumentId}, RevisionNo = {RevisionNo} }}";
}
