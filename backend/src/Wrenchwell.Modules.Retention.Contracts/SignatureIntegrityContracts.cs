namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>
/// Run 15 R1 (REC-12, PD17; spec Pack D R1 4.9; fork F1624): the bulk verify of both signature stores of the caller's organization. One owner,
/// called by the nightly records job (trigger job), POST /audit/verify-signatures (manual), Tools audit-verify (restore) and the install
/// self-check of a later round (self_check). Each run appends one app.signature_verification_run row and one records.signature.verifiedall audit
/// row in the caller's unit of work; a second run appends a second row.
/// </summary>
public interface ISignatureIntegrity
{
    Task<SignatureVerificationRunView> VerifyAllAsync(string trigger, CancellationToken ct = default);

    /// <summary>
    /// Run 15 R3 (REC-44): the same run over at most <paramref name="maxRows"/> rows (record_signature first, then signature, each by (signed_at,
    /// id)); null reads every row. The install self-check passes selfcheck.signature_rows_max and reports rows beyond it as sampled.
    /// </summary>
    Task<SignatureVerificationRunView> VerifyAllAsync(string trigger, int? maxRows, CancellationToken ct = default) => VerifyAllAsync(trigger, ct);
}

/// <summary>
/// Run 15 R1 (REC-12, O3): the live content of work-order step signatures for the bulk verify (implemented by the Work module with the one step
/// content builder of its signing service; the Retention module never rebuilds a step itself).
/// </summary>
public interface IWorkSignatureContent
{
    Task<IReadOnlyDictionary<Guid, System.Text.Json.JsonElement>> StepContentsAsync(IReadOnlyCollection<Guid> stepIds, CancellationToken ct = default);
}

/// <summary>One mismatching signature of a run: ids and codes only (never a field value or a name). Ids are null when the caller cannot see the record.</summary>
public sealed record SignatureMismatchView(string Store, string Kind, Guid? SignatureId, Guid? RecordId, Guid? SignerUserId, DateTimeOffset? SignedAt, string Result);

/// <summary>
/// The answer of a bulk verify (REC-12): the counts by result (and by store), the first mismatch and up to 50 mismatches, with the ids only of
/// what the caller can see; mismatches at sites the caller cannot see are counted and named "at sites you cannot see" without ids.
/// </summary>
public sealed record SignatureVerificationRunView(Guid RunId, string Trigger, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, int Checked, int Verified, int MismatchCount,
    IReadOnlyDictionary<string, int> Counts, IReadOnlyDictionary<string, int> CountsByStore, IReadOnlyDictionary<string, int> HashAlgCounts, SignatureMismatchView? FirstMismatch,
    IReadOnlyList<SignatureMismatchView> Mismatches, int HiddenMismatchCount, string? HiddenNote);

/// <summary>The stores and result groups of the bulk verify.</summary>
public static class SignatureIntegrityValues
{
    public const string StoreRecord = "record_signature";
    public const string StoreWorkOrder = "signature";
    public const string HiddenNote = "at sites you cannot see";

    /// <summary>The results that are a mismatch (tampering or an unreadable shape); content_not_stored, superseded_stored_only and superseded_by_later_version are counted, never a mismatch.</summary>
    public static readonly IReadOnlyList<string> MismatchResults =
        [VerifyResults.ChangedAfterSigning, VerifyResults.StoredContentAltered, VerifyResults.SignatureSubjectMismatch, VerifyResults.ContentSchemaUnsupported];
}

/// <summary>
/// Run 15 R1 (REC-07-AC3, spec Pack D R1 4.11): every source file that renders a signature manifestation (it reads a record signature's printed
/// name), each naming the meaning beside the name. A structural test scans the tree and requires each such file to read the meaning and to be
/// named here (planted-omission control). "PDF" is the browser print of the print pages; no PDF library.
/// </summary>
public static class SignedRecordRenderers
{
    public static readonly IReadOnlyList<string> Names =
    [
        "pack screen: RecordSigning (signature list, slots), PackRecordService (record-level signature view)",
        "pack print: PackRecordPrintService",
        "permit print and slots: PermitService",
        "packet: PacketSafetyKinds",
        "single export and inspection copy: InspectionCertificationService, ProcedureExchangeService",
        "impairment board (pack module screen): ImpairmentBoard",
        "signature writers that store the manifestation: PermitSigning, FleetDriverService, ProcedureHeaders",
        "work-order screen: SignatureService (app.signature, signer_name and meaning_label)",
        "Run 15 R3 inspection copy and single-record export signatures (verify.json, signatures.csv): SignatureCopyService",
        "Run 15 R3 signed-record search (row source pack_signatures): PackSignaturesSource",
        "Run 15 R4 pack reports (awaiting signature with the slot meaning, access reviews with the reviewer's printed name): RegulatedRecordsReportRows",
    ];
}
