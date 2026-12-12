namespace Wrenchwell.Modules.Retention.Contracts;

// Run 12 R3 (periodic inspection, SAF-25 to SAF-33; Functional Spec Safety R3 sections 5, 7; Addendum S11 to S13, S36; forks F501 to F505,
// F509, F739): the audit events, codes, requests and views of the lockout inspection record, the procedure inspection marker, the eligible
// inspectors, the deviations and the certificate. The deviation events fold into records.packentry.* and records.packlink.added (F504).

/// <summary>Spec 7 after S41 / F504: the R3 audit events (module.entity.transition), written in the transaction of the change they record.</summary>
public static class SafetyInspectionEvents
{
    public const string ClockStarted = "records.inspectionclock.started";
    public const string ClockUseTriggered = "records.inspectionclock.use_triggered";
    public const string ClockRenewed = "records.inspectionclock.renewed";
    public const string MarkerActivated = "records.inspectionmarker.activated";
    public const string MarkerEnded = "records.inspectionmarker.ended";
    public const string InspectorRefused = "records.inspection.inspector_refused";
    public const string NoEligibleInspector = "records.inspection.no_eligible_inspector";
    public const string Reviewed = "records.inspection.reviewed";
    public const string Certified = "records.inspection.certified";
    public const string CertificatePrinted = "records.inspection.certificate_printed";

    public static readonly string[] All =
        [ClockStarted, ClockUseTriggered, ClockRenewed, MarkerActivated, MarkerEnded, InspectorRefused, NoEligibleInspector, Reviewed, Certified, CertificatePrinted];
}

/// <summary>The R3 problem codes and texts (spec 5; F503 required_fields_missing and F501 record_locked are R1's).</summary>
public static class SafetyInspectionCodes
{
    public const string InspectorNotEligible = "inspector_not_eligible";
    public const string InspectorNotEligibleText = "This person cannot be the inspector of this procedure: they use it or are authorized on it.";
    public const string FutureDate = "Date of inspection cannot be in the future.";
    public const string NoRevisionInForce = "The procedure has no approved revision on the date of inspection.";
    public const string DeviationAlreadyResolved = "deviation_already_resolved";
    public const string DeviationAlreadyResolvedText = "This deviation is already resolved.";
    public const string ReasonRequired = "reason_required";
    public const string ReasonRequiredText = "Give a reason of at least 3 characters.";
    public const string AcceptNeedsApprove = "Accepting a deviation needs the approve right.";
    public const string DeviationsNotFound = "Set Deviations found to yes before you record a deviation.";
    public const string EmployeeRequired = "Name the employee for a deviation in an employee's knowledge or use of the procedure.";
    public const string AssigneeRequired = "Name the person who gives the retraining.";
    public const string NotCertified = "record_not_certified";
    public const string NotCertifiedText = "This inspection is not certified yet.";

    /// <summary>Run 12 RF D (r3 item 3): a second follow-up of the same kind on one deviation (409; nothing is created).</summary>
    public const string FollowUpExists = "deviation_followup_exists";
    public const string FollowUpExistsText = "This deviation already has a follow-up of this kind.";

    /// <summary>Run 12 RF D (r3 item 7): an occurred_at edit that would change the procedure revision in force of the inspection (409).</summary>
    public const string RevisionChanged = "inspection_revision_changed";
    public const string RevisionChangedText = "The new date of inspection falls under another revision of the procedure. Open a new inspection for that revision.";

    /// <summary>Run 12 RF D (ruling F759): an inspection is recorded at its procedure's site (422; nothing is written).</summary>
    public const string SiteMismatch = "inspection_site_mismatch";
    public const string SiteMismatchText = "Record the inspection at the procedure's site.";

    /// <summary>Review fix cluster F (fixitems_r3b 2): a procedure inspection marker is created at its procedure's site, as the inspection (422; nothing is written).</summary>
    public const string MarkerSiteMismatch = "marker_site_mismatch";
    public const string MarkerSiteMismatchText = "Create the marker at the procedure's site.";
}

/// <summary>S12: the reason sets of the procedure-user exclusion (reason_set in the separation refusal and the excluded list).</summary>
public static class ProcedureUserReasons
{
    public const string AuthorizedEmployee = "authorized_employee";
    public const string WorkOrderAssignee = "work_order_assignee_12m";
    public const string LockoutApplicant = "lockout_applicant";
}

/// <summary>GET /pack-records/{id}/eligible-inspectors: one candidate.</summary>
public sealed record EligibleInspectorView(Guid UserId, string Name);

/// <summary>An excluded person with the reason set (shown to pack_records.edit holders only).</summary>
public sealed record ExcludedInspectorView(Guid UserId, string Name, string ReasonSet);

/// <summary>The eligible inspectors of an inspection record on its inspection date; <see cref="Excluded"/> is null for a view-only caller.</summary>
public sealed record EligibleInspectorsView(IReadOnlyList<EligibleInspectorView> Items, int Count, IReadOnlyList<ExcludedInspectorView>? Excluded);

/// <summary>POST /pack-records/{id}/deviations.</summary>
public sealed record RecordDeviation(string? Description, string? Category, Guid? Employee);

/// <summary>POST /pack-records/{id}/deviations/{entryId}/follow-up: kind work_order or retraining (assigneeUserId required for retraining).</summary>
public sealed record DeviationFollowUp(string? Kind, Guid? AssigneeUserId);

/// <summary>The follow-up made: the corrective work order or the retraining review task, and the link that names it.</summary>
public sealed record DeviationFollowUpView(Guid EntryId, string Kind, Guid? WorkOrderId, Guid? ReviewTaskId, Guid LinkId);

/// <summary>POST /pack-records/{id}/deviations/{entryId}/resolve: outcome closed or accepted, a reason of 3 to 500 characters.</summary>
public sealed record ResolveDeviation(string? Outcome, string? Reason);

/// <summary>
/// GET /pack-records/{id}/certificate (SAF-32-AC4): the printable certificate of a certified inspection; the certification IS the slot 2
/// signature (signer, meaning, level, hash) on the locked record.
/// </summary>
public sealed record InspectionCertificateView(
    Guid RecordId, string? ProcedureIdentifier, int? RevisionNo, IReadOnlyList<string> Equipment, string? InspectionDate, IReadOnlyList<string> Employees, int PendingCount,
    string? PerformedBy, string? Method, string? Result, int OpenDeviationsAtCertification, string SignerName, string Meaning, string Level, string Hash, string HashAlg,
    int? LayoutVersion, DateTimeOffset SignedAt, string Status);

/// <summary>
/// Run 12 R3 (SAF-33, S25): the shipped codes the lockout inspection register (RPT-16, source pack_review_register) reads: the inspection and
/// marker record types and the clock and use templates of the procedure inspection.
/// </summary>
public static class InspectionRegisterCodes
{
    public const string InspectionType = "lockout_inspection";
    public const string MarkerType = "procedure_inspection_marker";
    public const string ClockTemplate = "safety.proc_inspection";
    public const string UseTemplate = "safety.proc_inspection_use";
    public const string FieldProcedure = "procedure";
    public const string FieldOccurredAt = "occurred_at";
    public const string FieldPerformedBy = "performed_by";
    public const string DeviationKind = "deviation";
}
