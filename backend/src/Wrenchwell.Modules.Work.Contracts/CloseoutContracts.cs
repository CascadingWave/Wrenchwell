namespace Wrenchwell.Modules.Work.Contracts;

// ---------- Run 3 R6a: closeout forward path (WOM-28, WOM-29, WOM-20, WOM-47, MOB-24, WOM-18, WOM-03; Functional Spec Closeout v1
// sections 5 to 11; contract F90-F103). Pure rules first (no database), then the wire shapes. No setting value is literal here:
// the low-risk rank, the creator exception and the failure field cap are passed in from rule data (workorders.closeout).

/// <summary>One asset of an order as the low-risk rule reads it (F98): its safety flag and its criticality RANK (1 = highest consequence; null = none).</summary>
public sealed record AssetRisk(bool SafetyCritical, int? CriticalityRank);

/// <summary>The verification mode table (Closeout spec 6.2, first match wins; computed at V1 and stored on the round).</summary>
public static class VerificationRules
{
    public const string None = "none";
    public const string SelfCertify = "self_certify";
    public const string SeparateVerifier = "separate_verifier";
    public const string RemoteOnCall = "remote_on_call";

    /// <summary>F98: low-risk = not safety-critical AND (no criticality OR its rank is beyond the excluded rank). Ranks, never labels.</summary>
    public static bool IsLowRisk(AssetRisk asset, int lowRiskExcludedRankMax) =>
        !asset.SafetyCritical && (asset.CriticalityRank is not { } rank || rank > lowRiskExcludedRankMax);

    /// <summary>Spec 6.2 rows 1 to 5, first match wins.</summary>
    public static string Mode(string level, bool safetyFlag, bool outOfServiceEpisode, IReadOnlyCollection<AssetRisk> assets, bool typeVerificationRequired,
        int lowRiskExcludedRankMax)
    {
        if (level == CloseoutLevels.SafetyCritical || safetyFlag) return SeparateVerifier;
        if (outOfServiceEpisode) return assets.All(a => IsLowRisk(a, lowRiskExcludedRankMax)) ? SelfCertify : SeparateVerifier;
        return typeVerificationRequired ? SeparateVerifier : None;
    }

    /// <summary>Why the mode applies, in words (stored as verification_reason; null for none).</summary>
    public static string? Reason(string level, bool safetyFlag, bool outOfServiceEpisode, string mode, bool typeVerificationRequired)
    {
        if (mode == None) return null;
        if (level == CloseoutLevels.SafetyCritical) return "The closeout level is safety-critical.";
        if (safetyFlag) return "The work order is safety-flagged.";
        if (outOfServiceEpisode) return mode == SelfCertify ? "Equipment was taken out of service; every asset is low-risk." : "Equipment was taken out of service.";
        return typeVerificationRequired ? "The work order type requires verification." : null;
    }
}

/// <summary>What separation of duties knows about an order (spec 6.2 (a), (b)).</summary>
public sealed record DoerFacts(Guid? CompletedBy, Guid CreatedBy, IReadOnlyCollection<Guid> TimeEntryUsers, IReadOnlyCollection<Guid> StepResultUsers,
    IReadOnlyCollection<Guid> Assignees, Guid? StartedBy);

/// <summary>A live delegation (PLT-17): the delegator's authority held by the delegate.</summary>
public sealed record LiveDelegation(Guid DelegatorId, Guid DelegateId);

public sealed record SeparationVerdict(bool Allowed, string? Code, string? Reason, string? ExceptionKind);

/// <summary>
/// Separation of duties at verify (spec 6.2; WOM-29; F92). The reason is one sentence in words and never names another person (WOM-29
/// AC5). The creator exception (closeout.verifier_may_be_creator) is passed in.
/// </summary>
public static class SeparationOfDuties
{
    public const string Code = "wo_separation_of_duties";
    public const string QualificationCode = "wo_verifier_qualification";
    public const string CreatorMayVerify = "creator_may_verify";

    /// <summary>Spec 6.2 (a): the completer, time entry and step result users, every assignee and the starter (the creator is not in it).</summary>
    public static IReadOnlySet<Guid> DoerSet(DoerFacts facts)
    {
        var set = new HashSet<Guid>();
        if (facts.CompletedBy is { } c) set.Add(c);
        set.UnionWith(facts.TimeEntryUsers);
        set.UnionWith(facts.StepResultUsers);
        set.UnionWith(facts.Assignees);
        if (facts.StartedBy is { } s) set.Add(s);
        set.Remove(Guid.Empty);
        return set;
    }

    public static SeparationVerdict Check(Guid verifier, DoerFacts facts, bool verifierMayBeCreator, IReadOnlyCollection<LiveDelegation> delegations,
        IReadOnlyDictionary<Guid, string> requiredQualifications, IReadOnlyCollection<Guid> verifierQualifications)
    {
        if (facts.CompletedBy == verifier) return Refused("You completed this work, so a different person must verify it.");
        if (facts.TimeEntryUsers.Contains(verifier)) return Refused("You recorded time on this order, so you are not independent of the work.");
        if (facts.StepResultUsers.Contains(verifier)) return Refused("You recorded a checklist result on this order, so you are not independent of the work.");
        if (facts.Assignees.Contains(verifier)) return Refused("You are assigned to this order, so a different person must verify it.");
        if (facts.StartedBy == verifier) return Refused("You started the work on this order, so a different person must verify it.");
        var doers = DoerSet(facts);
        if (delegations.Any(d => d.DelegateId == verifier && doers.Contains(d.DelegatorId)))
        {
            return Refused("You hold a delegation from someone who worked on this order, so you may not verify it.");
        }

        string? exception = null;
        if (facts.CreatedBy == verifier)
        {
            if (!verifierMayBeCreator) return Refused("You created this order, and the creator may not verify it.");
            exception = CreatorMayVerify;
        }

        var missing = requiredQualifications.Where(q => !verifierQualifications.Contains(q.Key)).Select(q => q.Value).OrderBy(n => n, StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            return new SeparationVerdict(false, QualificationCode, $"You need the qualification {string.Join(" and ", missing)} to verify this order.", null);
        }

        return new SeparationVerdict(true, null, null, exception);
    }

    private static SeparationVerdict Refused(string reason) => new(false, Code, reason, null);
}

/// <summary>One time entry as the roll-up reads it: effective hours and the rate snapshot (null = no rate).</summary>
public sealed record LaborLine(decimal Hours, decimal? RateSnapshotUsd);

public sealed record CostRollupResult(decimal LaborUsd, decimal? PartsUsd, decimal OtherUsd, decimal TotalUsd, int EntriesWithoutRate, bool IncompleteCost,
    bool PartsIncluded, string Currency);

/// <summary>
/// WOM-18 cost roll-up (F96): labour = sum of hours x rate snapshot, each line to cents; entries without a rate are counted and mark the
/// cost incomplete (never a silent 0); parts are NOT computed in Run 3 (null = "Not available", excluded from the total); other = sum;
/// total = labour + other. Deterministic code (DI4).
/// </summary>
public static class CostRollup
{
    public const string Usd = "USD";
    public const string PartsNotAvailable = "Not available";
    public const string PartsNotIncluded = "Parts not included";
    private const int Cents = 2;

    public static decimal? LineCost(LaborLine line) =>
        line.RateSnapshotUsd is { } rate ? decimal.Round(line.Hours * rate, Cents, MidpointRounding.AwayFromZero) : null;

    public static CostRollupResult Compute(IEnumerable<LaborLine> labor, IEnumerable<decimal?> partUnitCostsUsd, IEnumerable<decimal> otherAmountsUsd)
    {
        _ = partUnitCostsUsd; // F96: entered unit costs stay on the part lines, unused this run
        var lines = labor.ToList();
        var priced = lines.Select(LineCost).Where(c => c is not null).Select(c => c!.Value).ToList();
        var laborUsd = priced.Sum();
        var without = lines.Count(l => l.RateSnapshotUsd is null);
        var otherUsd = decimal.Round(otherAmountsUsd.Sum(), Cents, MidpointRounding.AwayFromZero);
        return new CostRollupResult(laborUsd, null, otherUsd, laborUsd + otherUsd, without, without > 0, false, Usd);
    }

    /// <summary>
    /// Run 5 R3 (WOM-21, WOM-62, D6, RS11): parts are included when the order is eligible (closed - or live - at or after the parts-cost
    /// cutover of rule inventory.costing) AND it has at least one used, issued or returned part line AND every one of those lines has a
    /// cost (issue cost from the ledger, a direct purchase, or an entered unit cost on a text line). Otherwise parts stay null ("Not
    /// available") and out of the total, exactly as before. Each line cost is already in cents.
    /// </summary>
    public static CostRollupResult Compute(IEnumerable<LaborLine> labor, IReadOnlyList<decimal?> usedPartLineCostsUsd, bool partsEligible, IEnumerable<decimal> otherAmountsUsd)
    {
        var baseline = Compute(labor, [], otherAmountsUsd);
        if (!partsEligible || usedPartLineCostsUsd.Count == 0 || usedPartLineCostsUsd.Any(c => c is null)) return baseline;
        var parts = decimal.Round(usedPartLineCostsUsd.Sum(c => c!.Value), Cents, MidpointRounding.AwayFromZero);
        return baseline with { PartsUsd = parts, TotalUsd = baseline.TotalUsd + parts, PartsIncluded = true };
    }
}

/// <summary>The failure picks of one asset line (F97).</summary>
public sealed record FailurePick(Guid? ObservedFailureId, Guid? CauseId, Guid? MechanismId, Guid? FailedComponentId, Guid? HowDetectedId, Guid? RemedyId);

/// <summary>Failure data rules (Closeout spec 8; WOM-20; F97).</summary>
public static class FailureRules
{
    public const int OtherTextMax = 200;
    public const string ObservedFailure = "observed_failure";
    public const string Cause = "cause";
    public const string Mechanism = "mechanism";
    public const string FailedComponent = "failed_component";
    public const string HowDetected = "how_detected";
    public const string Remedy = "remedy";
    public const string OtherCode = "other";

    public static IReadOnlyList<string> Kinds { get; } = [ObservedFailure, Cause, Mechanism, FailedComponent, HowDetected, Remedy];

    public static IReadOnlyList<string> RequiredKinds { get; } = [ObservedFailure, Cause, FailedComponent, HowDetected, Remedy];

    /// <summary>The words a screen and a refusal use for each kind.</summary>
    public static string Label(string kind) => kind switch
    {
        ObservedFailure => "Observed failure",
        Cause => "Cause",
        Mechanism => "Mechanism",
        FailedComponent => "Failed component",
        HowDetected => "How detected",
        Remedy => "Remedy",
        _ => kind,
    };

    /// <summary>Spec 8.1: breakdown always; safety_critical when unplanned; regulated_inspection for an asset with a failed result; routine never.</summary>
    public static bool Required(string level, bool plannedWork, bool assetFailed) => level switch
    {
        CloseoutLevels.Breakdown => true,
        CloseoutLevels.SafetyCritical => !plannedWork,
        CloseoutLevels.RegulatedInspection => assetFailed,
        _ => false,
    };

    public static Guid? Of(FailurePick pick, string kind) => kind switch
    {
        ObservedFailure => pick.ObservedFailureId,
        Cause => pick.CauseId,
        Mechanism => pick.MechanismId,
        FailedComponent => pick.FailedComponentId,
        HowDetected => pick.HowDetectedId,
        Remedy => pick.RemedyId,
        _ => null,
    };

    /// <summary>The required kinds with no pick, in display order.</summary>
    public static IReadOnlyList<string> Missing(FailurePick pick) => Missing(pick, RequiredKinds);

    public static IReadOnlyList<string> Missing(FailurePick pick, IReadOnlyList<string> required) => [.. required.Where(k => Of(pick, k) is null)];

    public static bool OtherTextWithinCap(string? text) => text is null || text.Length <= OtherTextMax;

    /// <summary>The kinds shown under closeout.failure_fields_max: the optional mechanism is the first to go.</summary>
    public static IReadOnlyList<string> VisibleKinds(int failureFieldsMax) =>
        failureFieldsMax >= Kinds.Count ? Kinds : [.. RequiredKinds.Take(Math.Max(1, failureFieldsMax))];

    /// <summary>The required kinds among the visible ones.</summary>
    public static IReadOnlyList<string> RequiredVisible(int failureFieldsMax)
    {
        var visible = VisibleKinds(failureFieldsMax);
        return [.. RequiredKinds.Where(visible.Contains)];
    }
}

public sealed record ThreeTapFacts(string Level, bool PlannedWork, bool VerificationRequired, bool RequiredValueStepEmpty, bool GateNeedsAcknowledgement);

/// <summary>The 3-tap routine closeout (Closeout spec 11; MOB-24; F99): when it is offered and when the start is implicit.</summary>
public static class ThreeTap
{
    public const string RequiredStepEmpty = "required_step_empty";
    public const string FailureRequired = "failure_required";
    public const string VerificationRequired = "verification_required";

    public static IReadOnlyList<string> Blockers(ThreeTapFacts facts)
    {
        var list = new List<string>();
        if (facts.RequiredValueStepEmpty) list.Add(RequiredStepEmpty);
        if (FailureRules.Required(facts.Level, facts.PlannedWork, false)) list.Add(FailureRequired);
        if (facts.VerificationRequired) list.Add(VerificationRequired);
        return list;
    }

    public static bool Offered(ThreeTapFacts facts) => Blockers(facts).Count == 0;

    public static bool ImplicitStart(string status, bool gateNeedsAcknowledgement) =>
        !gateNeedsAcknowledgement && status is WorkOrderStatuses.Approved or WorkOrderStatuses.Planned or WorkOrderStatuses.Scheduled;
}

/// <summary>The closeout settings (rule set workorders.closeout, system seed; Closeout spec 7).</summary>
public static class CloseoutRuleKeys
{
    public const string RuleSet = "workorders.closeout";
    public const string ReopenWindowDays = "closeout.reopen_window_days";
    public const string VerifierMayBeCreator = "closeout.verifier_may_be_creator";
    public const string FailureFieldsMax = "closeout.failure_fields_max";
    public const string LowRiskExcludedRankMax = "closeout.low_risk_excluded_rank_max";
    public const string AutoCloseDays = "closeout.auto_close_days";
}

/// <summary>The R6a audit events (F94: Closeout spec names, then the WorkOrders names; three segments).</summary>
public static class CloseoutEvents
{
    public const string Recorded = "workorders.closeout.recorded";
    public const string Verified = "workorders.closeout.verified";
    public const string VerifiedRemote = "workorders.closeout.verified_remote";
    public const string Returned = "workorders.closeout.returned";
    public const string Superseded = "workorders.closeout.superseded";
    public const string OutOfService = "workorders.closeout.out_of_service";
    public const string ReturnPending = "workorders.closeout.return_pending";
    public const string ReturnedToService = "workorders.closeout.returned_to_service";
    public const string WorkOrderSealed = "workorders.workorder.sealed";
    public const string WorkOrderVerified = "workorders.workorder.verified";
    public const string VerificationRefused = "workorders.workorder.verification_refused";
    public const string FailureRecorded = "workorders.workorder.failure_recorded";
    public const string LevelOverridden = "workorders.workorder.level_overridden";
    public const string SettingsUpdated = "workorders.closeout.settings_updated";
    public const string SettingsDrafted = "workorders.closeout.settings_drafted"; // Run 7 CO-R7-3 (F114)
    public const string SettingsRejected = "workorders.closeout.settings_rejected"; // Run 7 CO-R7-3: a draft withdrawn by its drafter or rejected
    public const string FailureCodeCreated = "workorders.failurecode.created";
    public const string FailureCodeRetired = "workorders.failurecode.retired";
}

/// <summary>The R6a refusal codes.</summary>
public static class CloseoutCodes
{
    public const string UseCloseout = "use_closeout";
    public const string SettingsDraftOpen = "closeout_settings_draft_open"; // Run 7 CO-R7-3: one open draft per organization
    public const string RemoteTimeOutOfRange = "wo_remote_time_out_of_range"; // Run 4 R1b CO-2 (CSE-16)
    public const string FailureRequired = "wo_failure_required";
    public const string CloseoutMissing = "wo_closeout_missing";
    public const string VerificationRequired = "wo_verification_required";
    public const string NotAwaitingVerification = "wo_not_awaiting_verification";
    public const string VerifierAvailable = "wo_verifier_available";
    public const string SignoffRequired = "signoff_required";
    public const string OutOfServiceOpen = "wo_out_of_service_open";
    public const string NotOutOfService = "wo_asset_not_out_of_service";
    public const string FailureCodeExists = "failure_code_exists";
    public const string FailureCodeSystem = "failure_code_system";
}

/// <summary>Audit entity types of the round.</summary>
public static class CloseoutEntityTypes
{
    public const string Closeout = "work_order_closeout";
    public const string FailureCode = "failure_code";
}

/// <summary>Notification types of the round (seeded with templates in system-seed.json).</summary>
public static class CloseoutNotices
{
    public const string Returned = "work_order_returned";
    public const string AwaitingVerification = "work_order_awaiting_verification";
}

// ---------- wire shapes ----------

/// <summary>The signature as the closeout, verify and return-to-service bodies carry it (the R4b D1 factors; a personal session at the simple level needs none).</summary>
public sealed record CloseoutSignatureInput(string? Meaning, string? Credential, string? Pin, string? SecondFactor)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(CloseoutSignatureInput);
}

public sealed record AssetFailureInput(Guid? LineId, Guid? ObservedFailureId, Guid? CauseId, Guid? MechanismId, Guid? FailedComponentId, Guid? HowDetectedId, Guid? RemedyId,
    string? ObservedFailureOtherText, string? CauseOtherText, string? MechanismOtherText, string? FailedComponentOtherText, string? HowDetectedOtherText,
    string? RemedyOtherText, DateTimeOffset? FailureOccurredAt, bool? FailureTimeUnknown);

/// <summary>POST /work-orders/{id}/closeout (WO12 + V1).</summary>
public sealed record CompleteCloseoutRequest(string? Finding, string? WhatWasDone, string? CompletionNote, IReadOnlyList<AssetFailureInput>? AssetFailures, string? SelfCertReason,
    CloseoutSignatureInput? Signature, DateTimeOffset? OccurredAt, string? LateReason,
    CreateFollowUpRequest? FollowUp = null, // R6b F116: "Needs more work" - the follow-up created with the completion, same unit of work
    string? PmFinding = null, string? PmFindingNote = null, // Run 4 R3 PMS-16: nothing, minor or major, required for an order of a PM cycle
    string? OverdueRegulatedReason = null); // Run 13 Gate 4 code review round 1 (CR1-3): the FLT-42 warn-mode reason of a self-certification's return

public sealed record VerifyCloseoutRequest(CloseoutSignatureInput? Signature, int? RowVersion, string? OverdueRegulatedReason = null); // CR1-3: the FLT-42 warn-mode reason

public sealed record VerifyRemoteRequest(string? Method, DateTimeOffset? At, string? Reason, CloseoutSignatureInput? Signature, int? RowVersion, string? OverdueRegulatedReason = null); // CR1-3

public sealed record ReturnCloseoutRequest(string? Reason, int? RowVersion);

public sealed record CloseWorkOrderRequest(int? RowVersion);

public sealed record OutOfServiceRequest(Guid? AssetId, Guid? ReasonId, DateTimeOffset? OccurredAt);

public sealed record ReturnToServiceRequest(Guid? AssetId, CloseoutSignatureInput? Signature, string? OverdueRegulatedReason = null); // Run 13 R3 (FLT-42): the warn-mode reason

public sealed record SaveFailureCode(string? Kind, string? Code, string? Label, Guid? AssetClassId);

public sealed record RetireFailureCode(string? Reason);

/// <summary>One item of "What is missing", in words (Closeout spec 2(4)).</summary>
public sealed record CloseoutMissingItem(string Code, string? Field, Guid? LineId, string Message);

public sealed record CloseoutRoundView(Guid Id, int RoundNo, string Level, string Finding, string? WhatWasDone, string? CompletionNote, string VerificationMode,
    string? VerificationReason, string State, Guid CompletedBy, string? CompletedByName, DateTimeOffset CompletedAt, string? SelfCertReason, string? ExceptionKind,
    Guid? RemoteMethodId, string? RemoteMethod, DateTimeOffset? RemoteAt, Guid? VerifierUserId, string? VerifierName, DateTimeOffset? VerifiedAt, string? ReturnReason,
    DateTimeOffset? SupersededAt, bool LateEntry, string? LateReason, IReadOnlyList<CloseoutAssetFailureView>? AssetFailures = null,
    CloseoutSignatureView? CompleterSignature = null);

/// <summary>The failure data of one asset line as the closeout shows it (ids, labels and "Other" texts per kind; spec 8.2).</summary>
public sealed record CloseoutAssetFailureView(Guid LineId, Guid AssetId, string AssetName,
    Guid? ObservedFailureId, string? ObservedFailureLabel, string? ObservedFailureOtherText,
    Guid? CauseId, string? CauseLabel, string? CauseOtherText,
    Guid? MechanismId, string? MechanismLabel, string? MechanismOtherText,
    Guid? FailedComponentId, string? FailedComponentLabel, string? FailedComponentOtherText,
    Guid? HowDetectedId, string? HowDetectedLabel, string? HowDetectedOtherText,
    Guid? RemedyId, string? RemedyLabel, string? RemedyOtherText,
    DateTimeOffset? FailureOccurredAt, bool FailureTimeUnknown);

/// <summary>A signature on the round: who, the meaning and when (state signed or superseded).</summary>
public sealed record CloseoutSignatureView(Guid Id, string SignerName, string Meaning, DateTimeOffset SignedAt, string State);

/// <summary>GET/PUT /work-orders/settings/closeout (Closeout spec 7): the organization's values of rule set workorders.closeout.</summary>
public sealed record CloseoutSettingsView(int ReopenWindowDays, bool VerifierMayBeCreator, int FailureFieldsMax, int LowRiskExcludedRankMax, int? AutoCloseDays,
    int? Version, string Source, DateOnly EffectiveFrom, string? Citation, int RowVersion, CloseoutPendingDraft? PendingDraft = null);

/// <summary>
/// Run 7 CO-R7-3 (F114): the organization's open draft of the closeout settings, waiting for a different administrator. Values the draft
/// does not set are null (a draft made through the generic rule-set route may carry only some keys). <c>DraftedByYou</c> is the server's
/// decision the screen shows (the drafter may withdraw but never approve).
/// </summary>
public sealed record CloseoutPendingDraft(Guid Id, int Version, int? ReopenWindowDays, bool? VerifierMayBeCreator, int? FailureFieldsMax, int? LowRiskExcludedRankMax,
    DateOnly EffectiveFrom, Guid DraftedById, string? DraftedByName, DateTimeOffset DraftedAt, bool DraftedByYou);

/// <summary>Run 7 CO-R7-3: the reason for rejecting or withdrawing a closeout settings draft (1 to 1000 characters).</summary>
public sealed record RejectCloseoutDraft(string? Reason);

public sealed record SaveCloseoutSettings(int? ReopenWindowDays, bool? VerifierMayBeCreator, int? FailureFieldsMax, int? LowRiskExcludedRankMax, int? Version,
    DateOnly? EffectiveFrom, int? RowVersion);

/// <summary>A person considered as verifier and why not (shown to verify and verify_remote holders only).</summary>
public sealed record VerifierCandidateView(Guid UserId, string Name, bool Eligible, string? Reason);

public sealed record VerifyRefusalView(string Code, string Reason);

/// <summary>An open out-of-service episode of an asset of the order.</summary>
public sealed record OutOfServiceEpisodeView(Guid AssetId, string AssetName, Guid? WorkOrderId, bool ThisOrder, bool LowRisk);

/// <summary>GET /work-orders/{id}/closeout.</summary>
public sealed record CloseoutView(Guid WorkOrderId, string Status, CloseoutRoundView? Current, IReadOnlyList<CloseoutRoundView> Rounds, string Level, bool FailureRequired,
    IReadOnlyList<Guid> FailureLineIds, IReadOnlyList<string> FailureKinds, IReadOnlyList<string> RequiredFailureKinds, string VerificationMode, string? VerificationReason,
    bool SignatureRequired, IReadOnlyList<CloseoutMissingItem> Missing, bool ThreeTap, IReadOnlyList<string> ThreeTapBlockers, bool MayComplete, bool MayVerify,
    bool MayVerifyRemote, bool MayReturn, bool MayClose, VerifyRefusalView? VerifyRefusal, IReadOnlyList<VerifierCandidateView>? Verifiers,
    IReadOnlyList<OutOfServiceEpisodeView> OpenEpisodes, string? OverdueRegulatedPm, int RowVersion,
    IReadOnlyList<Wrenchwell.Modules.Scheduling.Contracts.OverdueRegulatedItem>? OverdueRegulated = null); // Run 13 R3 (FLT-42, FL19): the overdue regulated items of the order's assets

public sealed record CloseoutResult(CloseoutRoundView Closeout, WorkOrderView Order, IReadOnlyList<CloseoutMissingItem> Missing, WorkOrderView? FollowUp = null);

public sealed record CostLineView(Guid TimeEntryId, Guid UserId, decimal Hours, decimal? RateSnapshotUsd, decimal? Cost);

/// <summary>GET /work-orders/{id}/cost (F96): live roll-up of an open order, the frozen snapshot of a closed one.</summary>
public sealed record WorkOrderCostView(Guid WorkOrderId, decimal LaborCost, decimal? PartsCost, string PartsText, decimal OtherCost, decimal TotalCost, string Currency,
    int EntriesWithoutRate, bool IncompleteCost, bool PartsIncluded, string TotalNote, IReadOnlyList<CostLineView> Lines, bool Frozen, DateTimeOffset? FrozenAt);

public sealed record FailureCodeView(Guid Id, string Kind, string Code, string Label, Guid? AssetClassId, bool Active, bool System, int SortOrder);

public sealed record OutOfServiceResult(Guid EventId, Guid AssetId, string AssetStatus);
