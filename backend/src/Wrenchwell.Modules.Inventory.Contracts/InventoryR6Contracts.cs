namespace Wrenchwell.Modules.Inventory.Contracts;

// Run 15 R6 (Pack D Food F2: FDA-24 to FDA-28; spec Pack D R6 3.3 to 4.10; PD26; R6-RC7, RC11): the calibration record extension contracts. Core
// contracts only: no pack is named; the profile is the generic content key calibration_profile.

/// <summary>The latest approved calibration record of an instrument (either kind): its kind, result, approval and the certificate facts it carries.</summary>
public sealed record ApprovedCalibrationFact(Guid RecordId, string Number, string RecordKind, string Result, DateOnly PerformedOn, DateTimeOffset? ApprovedAt, string? Provider,
    Guid? CertificateFileId, DateOnly? CertificateExpiry);

/// <summary>
/// What the return gate knows about an instrument (FDA-28): whether it is a measuring instrument, whether the profile in force at its site says a
/// return needs a pass, the latest approved record (by performed date, then approval time, both kinds), the latest approval of a passing or
/// adjusted record, and the open out-of-service episode (its start and machine reason key, out_of_calibration or at_vendor).
/// </summary>
public sealed record ReturnCalibrationFacts(Guid AssetId, bool IsInstrument, bool ProfileRequiresPass, ApprovedCalibrationFact? LatestApproved,
    DateTimeOffset? LatestPassingApprovedAt, DateTimeOffset? EpisodeStart, string? EpisodeReasonKey);

/// <summary>
/// Run 15 R6 (FDA-28; spec Pack D R6 4.10; RC11): a rule of the calibration return gate. The gate asks each registered rule in turn; the first
/// non-null answer refuses the return (409 return_requires_calibration with the rule's words). R6 ships the passing-calibration rule; R7 adds its
/// at-vendor certificate rule on the same seam.
/// </summary>
public interface IReturnCalibrationRule
{
    /// <summary>The refusal words when this rule refuses the return of the instrument, else null.</summary>
    Task<string?> RefusalAsync(ReturnCalibrationFacts facts, CancellationToken ct = default);
}

/// <summary>Run 15 R6 codes of the calibration record extension (spec Pack D R6 4.8, 4.10).</summary>
public static class CalibrationR6Codes
{
    /// <summary>409: a return to service of an instrument out of calibration without a later passing or adjusted calibration (FDA-28).</summary>
    public const string ReturnRequiresCalibration = "return_requires_calibration";

    /// <summary>422 (Run 16 R5, FX16-44): the method revision is not an approved revision of a document the caller may see (one text for every cause).</summary>
    public const string ProcedureRevisionInvalid = "procedure_revision_invalid";

    public const string ToleranceModeRequired = "tolerance_mode_required";
    public const string ToleranceInputInvalid = "tolerance_input_invalid";
    public const string OccurredAtInFuture = "occurred_at_in_future";
    public const string PerformedOnMismatch = "performed_on_mismatch";
    public const string LateReasonRequired = "late_reason_required";
    public const string CorrectionReasonRequired = "correction_reason_required";
    public const string AdjustmentMismatch = "adjustment_mismatch";
    public const string AdjustmentChoiceRequired = "adjustment_choice_required";
    public const string OccurredAtRequired = "occurred_at_required";
    public const string ProcedureRequired = "procedure_required";
    public const string StandardRequired = "standard_required";
    public const string EnvironmentRequired = "environment_required";
    public const string AsLeftRequired = "as_left_required";
    public const string StandardNotAnInstrument = "standard_not_an_instrument";
    public const string KindNotInProfile = "record_kind_not_in_profile";
    public const string CycleNotForInstrument = "pm_cycle_not_for_instrument";
}

/// <summary>Run 15 R6 (FDA-28; R6-RC7): the machine reason keys of an out-of-service episode the calibration work sets or reads.</summary>
public static class CalibrationReasonKeys
{
    public const string OutOfCalibration = "out_of_calibration";

    /// <summary>R7's send-out to a vendor (FDA-32); the R6 gate does not decide it.</summary>
    public const string AtVendor = "at_vendor";
}

/// <summary>Run 15 R7 (FDA-32; spec Pack D R7 4.2): the codes of the vendor certificate and the send-out.</summary>
public static class CalibrationR7Codes
{
    /// <summary>422: a vendor record at a profile site is approved only with both certificate dates.</summary>
    public const string CertificateDatesRequired = "certificate_dates_required";

    /// <summary>422: the certificate expiry is before the certificate date.</summary>
    public const string CertificateDatesInvalid = "certificate_dates_invalid";

    /// <summary>Run 15 G4 (OR37-2) 409: a send-out of an instrument already out of service for another reason (its open episode is not at a vendor).</summary>
    public const string NotAtVendor = "instrument_not_at_vendor";
}

/// <summary>Run 15 R7 (FDA-32): POST /inventory/calibration/instruments/{assetId}/send-out: the vendor (2 to 200), the expected return date and a note (0 to 500).</summary>
public sealed record SendOutBody(string? Vendor, DateOnly? ExpectedBack, string? Note);

/// <summary>Run 15 R7 (FDA-32): the send-out answer: the instrument, its at-vendor episode's status event (null when it was already out of service) and whether this call started it.</summary>
public sealed record SendOutView(Guid AssetId, string Status, string ReasonKey, string Vendor, DateOnly? ExpectedBack, Guid? StatusEventId, bool Started);
