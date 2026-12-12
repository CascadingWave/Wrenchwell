namespace Wrenchwell.Modules.Retention.Contracts;

// ---------- Run 13 R2 (Pack B Fleet, DVIR: FLT-23 to FLT-31, FLT-33, FLT-34; Functional Spec Fleet R2 sections 3, 5, 7; contract 1 to 9) ----------

/// <summary>
/// The R2 audit events of the driver vehicle inspection report (contract 2, F1221; the records module owns pack records). Each is written in
/// the same transaction as its change; certification refusals are written in a unit of their own; validation refusals write nothing.
/// </summary>
public static class DvirEvents
{
    public const string Reported = "records.dvir.reported";
    public const string LateEntered = "records.dvir.late_entered";
    public const string LateAfterUseFlagged = "records.dvir.late_after_use_flagged";
    public const string CertificationRefused = "records.dvir.certification_refused";
    public const string DriverReviewed = "records.dvir.driver_reviewed";
    public const string ReportedByRecorded = "records.dvir.reported_by_recorded";
    public const string DefectWorkOrderCreated = "records.dvirdefect.work_order_created";
    public const string DefectCertified = "records.dvirdefect.certified";

    /// <summary>Run 13 R5 FLT-60 (spec 7): the server flagged a report made offline on a stale hold cache or after a hold it could not know of.</summary>
    public const string OfflineFlagged = "records.packrecord.offline_flagged";

    /// <summary>Run 13 R5 FLT-59-AC2 (spec 7): the certification acknowledged the pending-certification notices of its report (actor system, source certification).</summary>
    public const string PackNoticeAcknowledged = "records.packnotice.acknowledged";
}

/// <summary>The R2 refusal codes of the driver routes and the certification (contract 5; the occurrence codes are the layout's data).</summary>
public static class DvirCodes
{
    public const string OtherDescriptionRequired = "fleet_dvir_other_description_required";
    public const string NoDefectCheckOff = "fleet_dvir_no_defect_check_off";
    public const string VehicleHeld = "fleet_dvir_vehicle_held";
    public const string HoldUnverified = "fleet_dvir_hold_unverified";
    public const string UnitInCombination = "fleet_unit_in_combination";
    public const string ReviewAlready = "fleet_review_already_recorded";

    /// <summary>Run 13 fix round 1 (F1275): a personal (password) session that signs without signature.confirm true (422).</summary>
    public const string SignatureConfirmRequired = "signature_confirm_required";
    public const string NextAnotherVehicle = "another_vehicle_prompt";
}

public sealed record DvirGroupInput(string? GroupCode, string? Result);

public sealed record DvirDefectInput(string? GroupCode, string? Item, string? Description, Guid? UnitAssetId, Guid? PhotoFileId);

/// <summary>The signature of a driver route: the signer's own PIN (a shared device) or a confirmation (a personal session).</summary>
public sealed record DvirSignature(string? Pin, bool? Confirm)
{
    /// <summary>The PIN is a secret: never printed (Run 7 CO-R7-15 AC9 rule).</summary>
    public override string ToString() => nameof(DvirSignature);
}

/// <summary>POST /fleet/dvir (D2): occurredAt defaults to now; recordedAt is always the server's.</summary>
/// <remarks>
/// Run 13 R5 (FLT-60; FL24): additive: clientCapturedAt (the device time of the capture; the occurred-at when occurredAt is absent) and holdCheckAsOf
/// (the as-of instant of the cached hold status the device used, UTC). A client's own offline flag is never read.
/// </remarks>
public sealed record PostDvir(Guid? AssetId, DateTimeOffset? OccurredAt, string? CheckKind, IReadOnlyList<DvirGroupInput>? Groups, IReadOnlyList<DvirDefectInput>? Defects,
    string? MeterReading, string? LateReason, DvirSignature? Signature, DateTimeOffset? ClientCapturedAt = null, DateTimeOffset? HoldCheckAsOf = null);

public sealed record DvirDefectView(Guid Id, string GroupCode, string? Item, string? Description, bool ReviewFirst, string Status, Guid? WorkOrderId, Guid? UnitAssetId,
    bool AwaitingSecondCertifier = false, string? WorkOrderNumber = null, string? WorkOrderStatus = null);

public sealed record DvirRef(Guid Id);

public sealed record DvirOrderRef(Guid Id, string Number);

public sealed record DvirPosted(Guid Id, string Status, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, bool LateEntry, bool UsedBeforeReport, string CheckKind,
    IReadOnlyList<DvirDefectView> Defects, IReadOnlyList<DvirRef> Holds, IReadOnlyList<DvirOrderRef> WorkOrders, string NextAction, bool OfflineUnverified = false);

public sealed record DvirVehicle(Guid Id, string Name, string Tag);

public sealed record DvirHoldView(Guid Id, string State, string Reason, string? ReasonNote, DateTimeOffset StartedAt, string? ContactText);

public sealed record DvirCertificationView(Guid Id, Guid HoldId, Guid? DefectEntryId, string Outcome, Guid CertifierUserId, string? CertifierName, DateTimeOffset CertifiedAt)
{
    public DateTimeOffset RecordedAt => CertifiedAt;

    public string? CertifiedByName => CertifierName;
}

public sealed record DvirLastReport(Guid Id, DateTimeOffset? OccurredAt, string CheckKind, IReadOnlyList<DvirCertificationView> Certifications);

public sealed record DvirGroupView(string Code, string Label, string StarterLabel, bool ReviewFirst);

public sealed record DvirReportedByOthers(int Open);

/// <summary>GET /fleet/dvir/start/{assetId} (D3).</summary>
public sealed record DvirStart(DvirVehicle Vehicle, IReadOnlyList<DvirHoldView> Holds, DvirLastReport? LastReport, bool ReviewRequired, bool NoDefectAllowed, int? LateMarginMinutes,
    IReadOnlyList<DvirGroupView> Groups, DvirReportedByOthers ReportedByOthers, string? PinHelp, int? FutureToleranceMinutes = null, string? StarterLabel = null)
{
    /// <summary>A PIN-named member is never printed (Run 7 CO-R7-15 AC9 rule; PinHelp is help text, the scan is by name).</summary>
    public override string ToString() => nameof(DvirStart);
}

public sealed record DvirMineItem(Guid Id, Guid VehicleId, string VehicleName, DateTimeOffset? OccurredAt, DateTimeOffset RecordedAt, string CheckKind, int DefectCount, int HoldsActive,
    bool LateEntry);

public sealed record DvirReviewView(Guid Id, Guid DriverUserId, string Status, DateTimeOffset RecordedAt, IReadOnlyList<Guid> DefectEntryIds, string? DriverName = null);

/// <summary>GET /fleet/dvir/{id}: the driver's limited view (no audit data).</summary>
public sealed record DvirReportView(Guid Id, Guid VehicleId, string VehicleName, string Status, DateTimeOffset? OccurredAt, DateTimeOffset RecordedAt, string CheckKind, bool LateEntry,
    string Source, IReadOnlyList<DvirDefectView> Defects, IReadOnlyList<DvirCertificationView> Certifications, IReadOnlyList<DvirReviewView> Reviews, Guid? SiteId = null,
    string? SiteTimeZone = null, string? Tag = null, string? DriverName = null);

/// <summary>GET /fleet/dvir?siteId=&amp;lateEntry= (the shop list).</summary>
public sealed record DvirShopItem(Guid Id, Guid VehicleId, string VehicleName, DateTimeOffset? OccurredAt, bool LateEntry, string CheckKind, string Source, bool Held,
    bool AwaitingSecondCertifier, bool ReviewFirst, IReadOnlyList<DvirDefectView> Defects, string? Tag = null, string? DriverName = null, int DefectCount = 0,
    bool ReviewsOutstanding = false, DateTimeOffset? RecordedAt = null, bool OfflineUnverified = false); // Run 13 R5 FLT-60: recorded-at (server) and the offline flag

/// <summary>POST /fleet/dvir/{id}/reviews (D4).</summary>
public sealed record PostDvirReview(string? Status, IReadOnlyList<Guid>? DefectEntryIds, string? Pin, DvirSignature? Signature)
{
    /// <summary>The PIN is a secret: never printed (Run 7 CO-R7-15 AC9 rule).</summary>
    public override string ToString() => nameof(PostDvirReview);
}

/// <summary>POST /fleet/dvir/{id}/certifications (D5).</summary>
public sealed record PostDvirCertification(string? Scope, IReadOnlyList<Guid>? DefectEntryIds, string? Outcome, string? Reason, string? OverrideReason, Guid? WorkOrderId,
    Guid? SupersedesId, DvirSignature? Signature);

public sealed record DvirCertified(IReadOnlyList<DvirCertifiedItem> Certifications);

public sealed record DvirCertifiedItem(Guid Id, Guid HoldId, Guid DefectEntryId, string Outcome, bool Cleared);

// ---------- request intake (FL11, contract 9) ----------

/// <summary>A defect a request reports (convert-to-record body item, or the request's own group and description).</summary>
public sealed record RequestDefect(string? GroupCode, string? Item, string? Description);

/// <summary>The pack record target of a request on an asset (request_intake_targets of a pack on at the site, matched by the asset's class).</summary>
public sealed record RequestIntakeTarget(string Code, string RecordType, string PackCode, bool AutoConvert);

/// <remarks>Run 13 fix round 1 (3b): <paramref name="ReportedBy"/> is the requester (WorkRequest.RequesterUserId; null for a contact).</remarks>
public sealed record RequestRecordIntakeRequest(Guid RequestId, string ReferenceCode, Guid SiteId, Guid AssetId, DateTimeOffset SubmittedAt, string Description,
    IReadOnlyList<RequestDefect> Defects, string TargetCode, Guid? ReportedBy = null);

/// <summary>
/// Run 13 R2 (FL11; RS-12): the generic request-to-pack-record intake (core, additive, data driven by request_intake_targets). A person only;
/// the request service decides its own permission (requests.triage for a conversion, the requester for an automatic one).
/// </summary>
public interface IRequestRecordIntake
{
    Task<RequestIntakeTarget?> TargetAsync(Guid siteId, Guid assetId, string? targetCode, CancellationToken ct = default);

    /// <summary>The pack record made from the request (its id), in the caller's transaction.</summary>
    Task<Guid> CreateAsync(RequestRecordIntakeRequest request, CancellationToken ct = default);
}
