namespace Wrenchwell.Modules.Assets.Contracts;

// ---------- Run 9 R6 (PEN-41, PEN-42; D19, D30; forks K704 to K708; M100) ----------

/// <summary>The R6 audit events of couplings and derived valid-through dates (three segments; docs/audit/event-catalog.md).</summary>
public static class AssetR6Events
{
    public const string CouplingStarted = "assets.coupling.started";
    public const string CouplingEnded = "assets.coupling.ended";
    public const string CouplingCorrected = "assets.coupling.corrected";
    public const string ValidityDerived = "assets.validity.derived";
    public const string ValiditySuperseded = "assets.validity.superseded";
    public const string ValiditySkipped = "assets.validity.skipped"; // Run 9 R6-FIX (R6-2, F2): an older performance never replaces a later one
    public const string ValidityReminded = "assets.validity.reminded";
}

/// <summary>Entity types of the R6 asset audit events.</summary>
public static class AssetR6EntityTypes
{
    public const string Coupling = "asset_coupling";
    public const string DerivedValidity = "derived_validity";
}

/// <summary>The R6 coupling refusal codes and texts (R6Support T2).</summary>
public static class AssetR6Codes
{
    public const string CouplingOverlap = "coupling_overlap";
    public const string CouplingSelf = "coupling_self";
    public const string NotCouplable = "asset_not_couplable";
    public const string RangeInvalid = "coupling_range_invalid";
    public const string StartInFuture = "coupling_start_in_future";
    public const string ReasonRequired = "coupling_reason_required";
    public const string SelfText = "An asset cannot be coupled to itself.";
    public const string NotCouplableText = "A retired or disposed asset cannot be coupled.";
    public const string RangeText = "The end date cannot be before the start date.";
    public const string FutureText = "The start date cannot be in the future.";
    public const string ReasonText = "Give a reason for the correction.";
    public const string ConcurrentOverlapText = "These assets are already coupled for an overlapping period; end that coupling first.";

    public static string OverlapText(DateOnly from) => $"These assets are already coupled from {from:yyyy-MM-dd}; end that coupling first.";
}

/// <summary>The notice the derived valid-through reminder sends (PEN-42-AC3).</summary>
public static class AssetR6NoticeTypes
{
    public const string ValidityDue = "derived_validity_due";
}

/// <summary>POST /assets/{id}/couplings (PEN-41): the partner, the period (site dates, an open end allowed), an optional kind and note.</summary>
public sealed record StartCoupling(Guid? PartnerAssetId, DateOnly? StartedOn, DateOnly? EndedOn, Guid? CouplingKindValueId, string? Note);

/// <summary>PUT /assets/{id}/couplings/{couplingId}/end: the last day of the coupling (row version; an optional reason).</summary>
public sealed record EndCoupling(DateOnly? EndedOn, string? Reason, int? RowVersion);

/// <summary>
/// PUT /assets/{id}/couplings/{couplingId}: a correction of the period or note (a reason is required). Run 9 R6-FIX (R6-4, F4): an omitted (or
/// null) endedOn keeps the stored end; only clearEnd true reopens an ended coupling.
/// </summary>
public sealed record CorrectCoupling(DateOnly? StartedOn, DateOnly? EndedOn, string? Note, string? Reason, int? RowVersion, bool? ClearEnd = null);

/// <summary>A coupling as seen from <see cref="AssetId"/> (the asset of the route); <see cref="PartnerAssetId"/> is the other asset of the pair.</summary>
public sealed record CouplingView(Guid Id, Guid AssetId, Guid PartnerAssetId, string PartnerTag, string? PartnerName, DateOnly StartedOn, DateOnly? EndedOn,
    Guid? CouplingKindValueId, string? Note, string? EndReason, bool Open, int RowVersion);

/// <summary>Run 13 R1 (FLT-14 AC2): GET /assets/{id}/couplings?on=: the units coupled on the date.</summary>
public sealed record CouplingsOnView(DateOnly AsOf, IReadOnlyList<CoupledUnit> Units);

public sealed record CoupledUnit(Guid AssetId, string Tag, Guid? KindValueId, DateOnly StartedOn, DateOnly? EndedOn, bool ChangeoverDay);

/// <summary>GET /assets/{id}/validity (PEN-42): the current derived valid-through rows of the asset.</summary>
public sealed record ValidityView(Guid Id, string RecordType, string RecordTypeLabel, DateOnly ValidThrough, int DaysLeft, Guid SourceRecordId, string SourceKind,
    string DerivationCode, DateOnly PerformedOn, string? Detail = null, string State = "current"); // Run 13 R3 (FLT-41 AC1): the layout's label field of the record

/// <summary>Run 13 R3 (FL16, FLT-39; seam P8): a record type whose latest component set on the asset has a failed component (state not_passed).</summary>
public sealed record NotPassedView(string RecordType, string RecordTypeLabel, string State, Guid RecordId, DateOnly? InspectionDate, IReadOnlyList<string> Failing);
