namespace Wrenchwell.Modules.Refrigerant.Contracts;

/// <summary>Run 14 R2 (spec R2 section 6): the 16 new audit events of the round (constants here, never in CalculationEvents.All).</summary>
public static class RefrigerantR2Events
{
    public const string TransactionReversed = "refrigerant.transaction.reversed";
    public const string TransactionCorrected = "refrigerant.transaction.corrected";
    public const string TransactionRecoded = "refrigerant.transaction.recoded";
    public const string TransactionExempted = "refrigerant.transaction.exempted";
    public const string TransactionSeasonDowngraded = "refrigerant.transaction.season_downgraded";
    public const string TransactionDocumented = "refrigerant.transaction.documented";
    public const string RateNotRun = "refrigerant.rate.not_run";
    public const string RateRefreshed = "refrigerant.rate.refreshed";
    public const string MethodLocked = "refrigerant.method.locked";
    public const string ContractorReminded = "refrigerant.contractor.reminded";
    public const string CylinderRegistered = "refrigerant.cylinder.registered";
    public const string CylinderUpdated = "refrigerant.cylinder.updated";
    public const string CylinderRetired = "refrigerant.cylinder.retired";
    public const string CylinderEventRecorded = "refrigerant.cylinder.event_recorded";
    public const string CylinderEventReversed = "refrigerant.cylinder.event_reversed";
    public const string CylinderVarianceFound = "refrigerant.cylinder.variance_found";

    public static readonly string[] All =
    [
        TransactionReversed, TransactionCorrected, TransactionRecoded, TransactionExempted, TransactionSeasonDowngraded, TransactionDocumented, RateNotRun, RateRefreshed,
        MethodLocked, ContractorReminded, CylinderRegistered, CylinderUpdated, CylinderRetired, CylinderEventRecorded, CylinderEventReversed, CylinderVarianceFound,
    ];
}

/// <summary>Run 14 R2 (spec R2 2.2): the closed reason vocabulary (structure: the arithmetic keys on the codes; which are exempt is parameter data).</summary>
public static class RefrigerantReasons
{
    public const string LeakService = "leak_service";
    public const string NewInstallation = "new_installation";
    public const string PostRetrofit = "post_retrofit";
    public const string SeasonalVariance = "seasonal_variance";
    public const string Other = "other";
    public static readonly string[] Additions = [LeakService, NewInstallation, PostRetrofit, SeasonalVariance, Other];
    public const string SeasonalRemoval = "seasonal_removal";
    public static readonly string[] Removals = [SeasonalRemoval, "leak_service_removal", "retrofit_removal", "other_removal"];
}

/// <summary>Run 14 R2 (spec R2 3, 5): the refusal codes of the round.</summary>
public static class RefrigerantR2Codes
{
    public const string AlreadyReversed = "already_reversed";
    public const string ReversalOfReversal = "reversal_of_reversal";
    public const string NotAContractorRow = "not_a_contractor_row";
    public const string CylinderRetired = "cylinder_retired";
    public const string CylinderTypeMismatch = "cylinder_type_mismatch";
    public const string CylinderCodeExists = "cylinder_code_exists";
    public const string MethodNotChosen = "method_not_chosen";
    public const string SuccessorExists = "documentation_successor_exists";
    public const string NotRunMethod = "method_not_chosen";
    public const string NotRunParameters = "parameters_not_approved";
    public const string NotRunActor = "actor_not_permitted";
}

/// <summary>The post's calculation answer (spec 5): the state and display rate of the run stored for the addition.</summary>
public sealed record PostedCalculation(string State, string? StateReason, string? RatePercent, Guid RunId, string Calculation);

/// <summary>Run 14 R3 (spec 3.1, T2): the post answer of an addition with no run: the derived state and R2's reason (runId null, no rate, never zero).</summary>
public sealed record DerivedCalculation(string State, string StateReason, string? RatePercent, Guid? RunId, string? Calculation);

public sealed record ReverseTransaction(string? Reason);

public sealed record CorrectTransactionNew(DateTimeOffset? OccurredAt, decimal? Quantity, decimal? QuantityPounds, string? RefrigerantType, Guid? ApplianceAssetId,
    string? ReasonCode, string? ReasonText, string? ServiceEventRef, Guid? CylinderId, string? LateReason);

public sealed record CorrectTransaction(string? Reason, CorrectTransactionNew? New);

public sealed record ReversedTransaction(RefrigerantTransactionView Original, RefrigerantTransactionView Reversal, RefrigerantTransactionView? Replacement);

public sealed record RecordDocumentation(string? ContractorCompany, string? PerformerName, string? CertificationType, string? CertificationNumber, Guid? DocumentId,
    DateOnly? ReceivedOn, Guid? SupersedesId, string? ContractorTechnicianName = null);

public sealed record DocumentationView(Guid Id, Guid TransactionId, string ContractorCompany, string PerformerName, string CertificationType, string CertificationNumber,
    Guid? DocumentId, DateOnly? ReceivedOn, Guid? SupersedesId, DateTimeOffset? RecordedAt, Guid RecordedBy, bool Head);

public sealed record CalculationChainItem(Guid RunId, Guid? SupersededByRunId, string ActorKind, string? Reason, DateTimeOffset RecordedAt);

public sealed record TransactionCalculationView(string Calculation, string State, string? StateReason, IReadOnlyDictionary<string, string> Results,
    IReadOnlyDictionary<string, string> Inputs, string ParameterSetCode, int ParameterSetVersion, Guid RunId, IReadOnlyList<CalculationChainItem> Chain);

public sealed record RegisterCylinder(Guid? SiteId, string? CylinderCode, string? RefrigerantType, string? Condition, string? ContainerClass, decimal? SizeLb, decimal? TareLb,
    Guid? BinId, string? Notes);

public sealed record UpdateCylinder(int? RowVersion, string? Condition, decimal? SizeLb, decimal? TareLb, Guid? BinId, string? Notes, string? CylinderCode = null,
    string? RefrigerantType = null, string? ContainerClass = null);

public sealed record RetireCylinder(string? Reason);

public sealed record RecordCylinderEvent(string? EventKind, DateTimeOffset? OccurredAt, string? LateReason, decimal? QuantityLb, decimal? GrossLb, decimal? TareLb, decimal? NetLb,
    Guid? CustodyUserId, string? SupplierName, string? InvoiceRef, Guid? StockTransactionId, decimal? CountedNetLb, Guid? VarianceOfId, string? DispositionCode,
    string? RecipientName, bool? RecipientIsReclaimer, DateOnly? DisposedOn, bool? NoticeAcknowledged, Guid? RecoveryTransactionId, string? Note);

public sealed record CylinderBalanceView(string Received, string RecoveredIn, string AddedOut, string DisposedOut, string ExpectedOnHand, bool Overdrawn);

public sealed record CylinderEventView(Guid Id, string EventKind, Guid? ReversesId, DateTimeOffset OccurredAt, DateOnly? ServiceDate, DateTimeOffset? RecordedAt, bool LateEntry,
    string? QuantityLb, string? GrossLb, string? TareLb, string? NetLb, string? ExpectedNetLb, string? CountedNetLb, string? VarianceLb, string? ToleranceLb, bool? VarianceFlag,
    Guid? VarianceOfId, string? DispositionCode, string? RecipientName, bool? RecipientIsReclaimer, DateOnly? DisposedOn, bool NoticeAcknowledged, Guid? RecoveryTransactionId,
    string? Note, Guid CreatedBy, bool Reversed);

public sealed record CylinderView(Guid Id, Guid SiteId, string CylinderCode, string RefrigerantType, string Condition, string ContainerClass, string SizeLb, string? TareLb,
    Guid? BinId, string Status, DateTimeOffset? RetiredAt, string? RetiredReason, string? Notes, int RowVersion, CylinderBalanceView Balance, IReadOnlyList<CylinderEventView> Events);

public sealed record CylinderVarianceRow(Guid CylinderId, string CylinderCode, Guid EventId, DateTimeOffset OccurredAt, string ExpectedNetLb, string CountedNetLb, string VarianceLb,
    string ToleranceLb);
