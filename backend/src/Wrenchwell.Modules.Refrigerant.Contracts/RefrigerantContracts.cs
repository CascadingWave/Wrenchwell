namespace Wrenchwell.Modules.Refrigerant.Contracts;

/// <summary>
/// Run 14 R1 (Pack C refrigerant; spec R1 sections 2.2, 4, 7): the contracts of the refrigerant module. The module records, calculates and
/// reminds; it never certifies compliance and never files with EPA. Every write is person-only (RR2, D9, D30).
/// </summary>
public static class RefrigerantEvents
{
    public const string TransactionPosted = "refrigerant.transaction.posted";
    public const string TransactionLateEntry = "refrigerant.transaction.late_entry";
    public const string ApplianceInlineCreated = "refrigerant.appliance.inline_created";

    // the retrofit record writes records.packrecord.attributes_applied (the writer is the generic Retention rule; F1357, RC13)
    public static readonly string[] All = [TransactionPosted, TransactionLateEntry, ApplianceInlineCreated];
}

/// <summary>The entity types of the module's audit rows.</summary>
public static class RefrigerantEntityTypes
{
    public const string Transaction = "refrigerant_transaction";
    public const string Asset = "asset";
}

/// <summary>Run 14 R1 (spec R1 2.2): the stored values of app.refrigerant_transaction.</summary>
public static class RefrigerantValues
{
    public const string DirectionAdd = "add";
    public const string DirectionRecover = "recover";
    public const string DirectionDisposalRemoval = "disposal_removal";
    public static readonly string[] Directions = [DirectionAdd, DirectionRecover, DirectionDisposalRemoval];
    public const string SourceOwn = "own";
    public const string SourceContractor = "contractor";
    public const string SourceImport = "import";
    public const string ActorHuman = "human";

    /// <summary>The site-local time of an entry that gave only a date (spec 4.5: 12:00 in the site zone).</summary>
    public static readonly TimeOnly DateOnlyTime = new(12, 0);

    public const int LateReasonMin = 3;
    public const int LateReasonMax = 500;
    public const int PartsMax = 40;
}

/// <summary>Run 14 R1 (spec R1 4.2, 4.5): the refusal and warning codes of the module.</summary>
public static class RefrigerantCodes
{
    public const string QuantityNotExact = "quantity_not_exact";
    public const string QuantityInvalid = "quantity_invalid";
    public const string OuncesOutOfRange = "ounces_out_of_range";
    public const string QuantityAmbiguous = "quantity_ambiguous";
    public const string OccurrenceFuture = "occurrence_future_time";
    public const string LateReasonRequired = "occurrence_late_reason_required";
    public const string OperationKeyReused = "operation_key_reused";
    public const string NotAnAppliance = "not_a_refrigerant_appliance";
    public const string WarningFullChargeUnknown = "full_charge_unknown";
    public const string WarningTypeDiffers = "type_differs_from_appliance";
}

/// <summary>
/// Run 14 R1 (RR28, F1346): the identity of the pack the module serves, registered once by the host (pack content names, never a literal in
/// module code): the pack code and the asset class item code of the appliance class.
/// </summary>
public sealed record RefrigerantPackIdentity(string PackCode, string ApplianceClassItemCode);

/// <summary>The minimal appliance created inside a post (REF-10): name, location, optional parent equipment and tag.</summary>
public sealed record NewApplianceInput(string? Name, Guid? LocationId, Guid? ParentAssetId, string? Tag, IReadOnlyList<string>? AcknowledgedWarnings = null,
    IReadOnlyList<NewApplianceAttribute>? Attributes = null);

/// <summary>An attribute value sent with an inline appliance (none is needed; a protected one needs the class's edit_protected verb).</summary>
public sealed record NewApplianceAttribute(string? Code, string? Value);

/// <summary>One part serviced (codes of the pack lists refrigerant_serviced_parts and refrigerant_service_types).</summary>
public sealed record PartServiced(string? Part, string? Service);

/// <summary>POST /refrigerant/transactions (spec R1 4.2). quantityPounds OR enteredPounds/enteredOunces; occurredAt OR occurredOn.</summary>
public sealed record PostRefrigerantTransaction(
    Guid? Id,
    Guid? ApplianceId,
    NewApplianceInput? NewAppliance,
    string? Direction,
    DateTimeOffset? OccurredAt,
    DateOnly? OccurredOn,
    decimal? EnteredPounds,
    decimal? EnteredOunces,
    decimal? QuantityPounds,
    string? RefrigerantType,
    IReadOnlyList<PartServiced>? Parts,
    Guid? PerformedByUserId,
    Guid? WorkOrderId,
    string? LateReason,
    IReadOnlyList<string>? AcknowledgedWarnings,
    // Run 14 R2 (spec R2 5, F1322): reason code and text, the seasonal confirmation, the service event, a contractor service, the cylinder
    string? ReasonCode = null,
    string? ReasonText = null,
    bool? ConfirmedSeasonChange = null,
    string? ServiceEventRef = null,
    string? Source = null,
    string? ContractorCompany = null,
    string? PerformedByName = null,
    Guid? CylinderId = null,
    // Run 14 R6 (REF-63, spec 2.6): the supervising technician named on the post (additive; null = none named)
    Guid? SupervisorUserId = null);

public sealed record RefrigerantWarning(string Code, string Message);

public sealed record RefrigerantTransactionView(
    Guid Id, Guid SiteId, Guid ApplianceId, string Direction, DateTimeOffset OccurredAt, bool OccurredTimeKnown, DateOnly? ServiceDate, string SiteTimeZone,
    DateTimeOffset? RecordedAt, bool LateEntry, string? LateReason, string RefrigerantType, string QuantityPounds, string? EnteredPounds, string? EnteredOunces,
    string? FullChargePounds, string FullChargeState, Guid? FullChargeHistoryId, IReadOnlyDictionary<string, string> ApplianceSnapshot, IReadOnlyList<PartServiced> Parts,
    Guid? PerformerUserId, string? PerformerName, string? PerformerCert, Guid? SupervisorUserId, string? SupervisorCert, IReadOnlyList<string> StampFlags,
    Guid? WorkOrderId, Guid? ReversesId, Guid? CorrectsId, string Source, string? OperationKey, Guid CreatedBy, DateTimeOffset CreatedAt, bool PackActive)
{
    /// <summary>REF-09-AC3: a field not recorded on the row reads "not recorded yet".</summary>
    public const string NotRecordedYet = "not recorded yet";

    public string ReasonCode { get; init; } = NotRecordedYet;
    public string Cylinder { get; init; } = NotRecordedYet;
    public string LeakRate { get; init; } = NotRecordedYet;

    // Run 14 R2 (spec R2 2.2, 3.3)
    public string? ReasonText { get; init; }
    public string? ServiceEventRef { get; init; }
    public Guid? CylinderId { get; init; }
    public string? ContractorCompany { get; init; }
    public string? DocumentationState { get; init; }

    /// <summary>Run 14 R2 (spec 8): the reversal row that reverses this one and the entry that corrects it (lineage), when any.</summary>
    public Guid? ReversedById { get; init; }
    public Guid? CorrectedById { get; init; }

    /// <summary>The post's seasonal confirmation, handed to the observers in the post's unit (not stored on the row).</summary>
    public bool? SeasonConfirmed { get; init; }
}

/// <summary>The answer of a post: the stored row, whether the appliance was created inline, the warnings and the calculation result (R2 and R3).</summary>
public sealed record PostedRefrigerantTransaction(RefrigerantTransactionView Transaction, bool ApplianceCreated, IReadOnlyList<RefrigerantWarning> Warnings,
    object? Calculation, bool Replayed)
{
    /// <summary>Run 14 R6 (REF-60 to REF-63, spec 2.6): the certification stamp facts of the saved row as user text (never a block; empty on a replay).</summary>
    public IReadOnlyList<RefrigerantStampWarning> StampWarnings { get; init; } = [];

    /// <summary>Run 14 R7 (REF-71, additive): the exceedance record this post created in the same request (the quick add "a repair review was started" link), else null.</summary>
    public Guid? ExceedanceId { get; init; }
}

/// <summary>Run 14 R6: one stamp warning of a save answer (the code is a stamp flag; the words never claim a certification).</summary>
public sealed record RefrigerantStampWarning(string Code, string Message, Guid? UserId);

/// <summary>
/// Run 14 R1 (spec R1 4.5): the draft a post is about to insert, handed to the pre-insert seams (R2 adds the reason code, contractor fields and
/// cylinder through <see cref="Extra"/>), all in the poster's unit of work.
/// </summary>
public sealed class RefrigerantTransactionDraft
{
    public required Guid Id { get; init; }
    public required Guid SiteId { get; init; }
    public required Guid ApplianceId { get; init; }
    public required string Direction { get; init; }
    public required DateTimeOffset OccurredAt { get; init; }
    public required DateOnly ServiceDate { get; init; }
    public required decimal QuantityPounds { get; init; }
    public required string RefrigerantType { get; init; }
    public required PostRefrigerantTransaction Request { get; init; }

    /// <summary>Column values a seam adds (column name to value); R1 defines none.</summary>
    public Dictionary<string, object?> Extra { get; } = new(StringComparer.Ordinal);
}

/// <summary>Run 14 R1 (spec R1 4.5): a seam run after the post's own checks and before the insert; it may add problems (one 422 lists all).</summary>
public interface IRefrigerantTransactionPreInsert
{
    Task PrepareAsync(RefrigerantTransactionDraft draft, IDictionary<string, string[]> problems, CancellationToken ct = default);
}

/// <summary>Run 14 R1 (spec R1 4.5): a seam run in the same unit after the insert (R2 the leak-rate runner, R4 the exceedance); a failure rolls the post back.</summary>
public interface IRefrigerantTransactionObserver
{
    /// <summary>Returns a result to place in the post answer's calculation (or null).</summary>
    Task<object?> OnPostedAsync(RefrigerantTransactionView row, CancellationToken ct = default);
}

// ------------------------------------------------------------------------------------------- appliance reads (REF-03, 04, 05, 07)

/// <summary>One attribute value in force on a date: set or unknown (a blank value is unknown, never zero).</summary>
public sealed record ApplianceValue(string State, string? Value, DateOnly? EffectiveFrom, string? EditKind)
{
    public const string Set = "set";
    public const string Unknown = "unknown";
    public static readonly ApplianceValue None = new(Unknown, null, null, null);
}

public sealed record ApplianceRow(Guid Id, string Tag, string Name, Guid? ParentAssetId, string? ParentTag, Guid SiteId, string RuleSet, string? Category,
    ApplianceValue FullCharge, bool NeedsCompletion, IReadOnlyList<string> Missing, bool? Late, string? Verdict = null, string? LateText = null);

public sealed record ApplianceSummary(Guid Id, string Tag, string Name, Guid? ParentAssetId, Guid SiteId, DateOnly On, string RuleSet,
    IReadOnlyDictionary<string, ApplianceValue> Values, bool NeedsCompletion, IReadOnlyList<string> Missing, bool? Late);

public sealed record AdvisoryCheckView(string Code, string State, string? Value, string? Threshold, string Source);

public sealed record AdvisorySetView(string Set, string Verdict, IReadOnlyList<AdvisoryCheckView> Checks);

/// <summary>GET /refrigerant/appliances/{id}/advisory: never a decision; the text says "likely", never "applies".</summary>
public sealed record AdvisoryView(DateOnly AsOf, string RuleSetChosen, IReadOnlyList<AdvisorySetView> Sets, string? LikelyRuleSet, string TextCode, string Text);

public sealed record ContentVersionView(string Version, DateOnly EffectiveFrom, string Status, string? UnverifiedReason);

public sealed record RuleSetView(string Name, int Version, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string Citation, string Status);

/// <summary>GET /refrigerant/form-options: the pack list values and attribute choices a poster needs (refrigerant.view; F1366).</summary>
public sealed record RefrigerantFormOptions(IReadOnlyList<RefrigerantOption> Parts, IReadOnlyList<RefrigerantOption> ServiceTypes,
    IReadOnlyDictionary<string, IReadOnlyList<string>> AttributeChoices, IReadOnlyDictionary<string, string> AttributeLabels);

public sealed record RefrigerantOption(string Code, string Label);

/// <summary>One row of the daily provisional list: the clock with its appliance, age in days and the advisory verdict now (spec R1 4.2).</summary>
public sealed record ProvisionalClockRow(Guid ClockId, Guid? ReviewTaskId, Guid SiteId, string SubjectKind, Guid? SubjectId, Guid? ApplianceId, string? ApplianceTag, string? ApplianceName, string State,
    string TemplateCode, DateOnly? StartedOn, DateOnly? DueLocalDate, string DeadlineStatus, int? AgeDays, string? AdvisoryText, string? LikelyRuleSet);

public sealed record ContentSummaryView(IReadOnlyList<ContentVersionView> ContentVersions, IReadOnlyList<RuleSetView> RuleSets, IReadOnlyList<string> NotRead);

/// <summary>Run 14 R7 review B1: the appliances of a bounded read and whether more exist than it read.</summary>
public sealed record ApplianceRowsPage(IReadOnlyList<ApplianceRow> Rows, bool Truncated);
