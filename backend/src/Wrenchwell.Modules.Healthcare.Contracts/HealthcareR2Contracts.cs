using System.Text.Json;

namespace Wrenchwell.Modules.Healthcare.Contracts;

/// <summary>Run 13b R2 (spec R2 3, 4, 5): the codes of the impairment chain (pack content codes; RC3).</summary>
public static class HcfR2Codes
{
    public const string Impairment = "hcf_impairment";
    public const string PromptDismissal = "hcf_impairment_prompt_dismissal";
    public const string LimitClock = "healthcare.impairment_limit";
    public const string EntryResponse = "response";
    public const string EntryRestoration = "restoration";
    public const string ChoiceEvacuated = "evacuated";
    public const string ChoiceFireWatch = "fire_watch_established";

    /// <summary>The derived value when no response was needed (never selectable).</summary>
    public const string DerivedNotRequired = "not_required_restored_within_limit";

    public const string FireWatchPlanKey = "fire_watch";
    public const string StatusOpen = "open";
    public const string StatusRestored = "restored";
    public const string StatusClosed = "closed";
    public const string LinkRestorationTest = "restoration_test";
    public const string LinkPromptSource = "prompt_source";
    public const string SettingInternalLimit = "healthcare.internal_limit_hours";
    public const string SettingLateMargin = "healthcare.late_margin_minutes";
    public const string SettingFireWatchInterval = "healthcare.fire_watch_interval_minutes";
    public const string SettingDismissRoles = "healthcare.prompt_dismiss_notify_roles";

    /// <summary>The fields only the impairment record rules write (a request carrying one is refused 422 derived_field).</summary>
    public static readonly string[] Derived =
        ["restored_at", "elapsed_seconds", "over_limit", "internal_limit_passed", "response_value", "limit_passed_no_response", "calc_run_id", "delivery_state"];

    public static readonly string[] Choices = [ChoiceEvacuated, ChoiceFireWatch];
}

/// <summary>Run 13b R2: the refusal codes of the impairment routes.</summary>
public static class HcfR2Errors
{
    public const string DerivedField = "derived_field";
    public const string CapturedInFuture = "captured_in_future";
    public const string LateReasonRequired = "late_reason_required";
    public const string NotLifeSafetySystem = "not_life_safety_system";
    public const string WrongStatus = "impairment_wrong_status";
    public const string RestorationExists = "restoration_exists";
    public const string VerifierAvailable = "verifier_available";
    public const string SeparationOfDuties = "separation_of_duties";
    public const string PreconditionFailed = "sign_precondition_failed";
    public const string NoInterval = "fire_watch_interval_not_set";
}

/// <summary>Run 13b R2 (spec 6): the audit events of the impairment chain (three segments).</summary>
public static class HcfR2Events
{
    public const string Opened = "healthcare.impairment.opened";
    public const string ResponseRecorded = "healthcare.impairment.response_recorded";
    public const string ResponseSuperseded = "healthcare.impairment.response_superseded";
    public const string RestorationRecorded = "healthcare.impairment.restoration_recorded";
    public const string RestorationSigned = "healthcare.impairment.restoration_signed";
    public const string Closed = "healthcare.impairment.closed";
    public const string InternalLimitPassed = "healthcare.impairment.internal_limit_passed";
    public const string SignRefused = "healthcare.impairment.sign_refused";
    public const string FireWatchStarted = "healthcare.firewatch.plan_started";
    public const string FireWatchEntry = "healthcare.firewatch.entry_recorded";
    public const string FireWatchEnded = "healthcare.firewatch.plan_ended";
    public const string PromptAccepted = "healthcare.prompt.accepted";
    public const string PromptDismissed = "healthcare.prompt.dismissed";

    public static readonly string[] All =
        [Opened, ResponseRecorded, ResponseSuperseded, RestorationRecorded, RestorationSigned, Closed, InternalLimitPassed, SignRefused, FireWatchStarted,
         FireWatchEntry, FireWatchEnded, PromptAccepted, PromptDismissed];
}

/// <summary>Run 13b R2 (HCF-24, D3): the remote on-call verification of this request (set by the remote route before the slot signature; read by the final-sign rules).</summary>
public sealed class RemoteSignContext
{
    public string? Method { get; set; }

    public string? Reason { get; set; }

    public DateTimeOffset? At { get; set; }
}

/// <summary>POST /healthcare/impairments. Fields carries nothing but is read to refuse a derived field (422 derived_field).</summary>
public sealed record OpenImpairment(Guid? SiteId, Guid? LocationNodeId, Guid? SystemAssetId, string? SystemLabel, DateTimeOffset? StartAt, string? Reason, string? LateReason,
    DateTimeOffset? ClientCapturedAt, string? ClientRecordKey, IReadOnlyDictionary<string, JsonElement>? Fields = null, Guid? AssetId = null);

/// <remarks>RefEntryId and Reason: a correction names the response it supersedes and says why (3 to 500); Fields is read only to refuse a derived field.</remarks>
public sealed record RecordImpairmentResponse(string? Choice, Guid? DecidedBy, Guid? CarriedOutBy, DateTimeOffset? OccurredAt, string? LateReason, DateTimeOffset? ClientCapturedAt,
    Guid? RefEntryId = null, string? Reason = null, IReadOnlyDictionary<string, JsonElement>? Fields = null);

/// <remarks>OccurredAt is accepted for RestoredAt (the entry's occurred-at); Fields is read only to refuse a derived field (422 derived_field).</remarks>
public sealed record RecordImpairmentRestoration(DateTimeOffset? RestoredAt, string? TestNote, string? LateReason, DateTimeOffset? ClientCapturedAt,
    DateTimeOffset? OccurredAt = null, IReadOnlyDictionary<string, JsonElement>? Fields = null);

/// <summary>POST /healthcare/impairments/{id}/sign-remote: the on-call remote verification (method from the remote method list, reason, the instant), plus the signature body.</summary>
public sealed record RemoteImpairmentSign(string? Method, string? Reason, DateTimeOffset? At, string? Password, string? SecondFactorCode, string? Credential = null, string? SecondFactor = null,
    int? RecordVersion = null)
{
    /// <summary>Never prints the credential members (CO-R7-15-AC9).</summary>
    public override string ToString() => $"RemoteImpairmentSign {{ Method = {Method}, At = {At} }}";
}

public sealed record FireWatchEntryRequest(int? SlotNo, DateTimeOffset? OccurredAt, string? Note, string? Area, DateTimeOffset? ClientCapturedAt = null);

public sealed record FireWatchAddendumRequest(int? SlotNo, DateTimeOffset? OccurredAt, string? Note, string? Reason);

public sealed record FireWatchEndRequest(string? Reason);

public sealed record AcceptImpairmentPrompt(Guid? WorkOrderId, Guid? AssetId, Guid? StatusEventId, Guid? LocationNodeId, DateTimeOffset? StartAt, string? Reason);

public sealed record DismissImpairmentPrompt(Guid? WorkOrderId, Guid? AssetId, Guid? StatusEventId, string? Reason);

public sealed record ImpairmentEntryView(Guid Id, string Kind, string Status, DateTimeOffset OccurredAt, Guid ActorUserId, IReadOnlyDictionary<string, string?> Fields, Guid? RefEntryId);

/// <summary>The impairment as read: the stored fields, the facts derived at read (elapsed from the stored instants, never receipt time), entries, plan and clock.</summary>
public sealed record ImpairmentView(
    Guid Id, string Title, string Status, Guid SiteId, Guid? LocationNodeId, Guid? SystemAssetId, IReadOnlyDictionary<string, string?> Fields, DateTimeOffset StartAt,
    DateTimeOffset? RestoredAt, long ElapsedSeconds, long ElapsedMinutes, bool OverLimit, int LimitHours, int? InternalLimitHours, bool InternalLimitPassed, string? ResponseValue,
    bool LimitPassedNoResponse, bool Late, string? LateReason, DateTimeOffset RecordedAt, IReadOnlyList<ImpairmentEntryView> Entries, Guid? FireWatchPlanId, Guid? ClockId,
    string? ClockStatus, IReadOnlyList<string> WarningsNotDeliveredOffline, int RecordVersion)
{
    /// <summary>Run 13b R2 (HCF-21-AC2): facts for the clock panel: early warning leads set, warning and escalation roles named (nothing invented).</summary>
    public bool EarlyWarningSet { get; init; }

    public bool WarningRolesNamed { get; init; }

    public bool EscalationRolesNamed { get; init; }
}

public sealed record ImpairmentElapsedView(Guid Id, long ElapsedSeconds, long ElapsedMinutes, bool OverLimit, int LimitHours, bool Open);

/// <summary>A prompt the work order view or the status change answers (never blocking): open an impairment record for the asset?</summary>
public sealed record ImpairmentPromptView(string Code, string RecordType, Guid AssetId, string Event, Guid? WorkOrderId, Guid? StatusEventId, string Text);
