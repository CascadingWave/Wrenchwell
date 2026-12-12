namespace Wrenchwell.Modules.Work.Contracts;

// ---------- safety panel, permits and the start gate (Run 3 R4b: WOM-26, WOM-27; Functional Spec Checklists v1 section 8; D8; contract F65) ----------

/// <summary>A required permit and whether a current one is on file (a permit is current when its status is current and it has not expired).</summary>
public sealed record GatePermit(Guid PermitTemplateId, string Name, bool LegallyRequired, bool Current);

/// <summary>A before_start step; <see cref="BlockMode"/> hard or warn_reason.</summary>
public sealed record GateStep(Guid StepId, string Label, string BlockMode, bool Passed);

/// <summary>What the gate looks at. <see cref="Evaluable"/> false = a part of it could not be read (fail closed, PD4).</summary>
public sealed record GateInput(bool HasSafetyItems, bool Acknowledged, IReadOnlyList<GatePermit> Permits, IReadOnlyList<GateStep> BeforeStartSteps, bool Evaluable);

/// <summary>One missing item; <see cref="Kind"/> acknowledgement, permit, step or unavailable.</summary>
public sealed record GateMissing(string Kind, string Name, bool Hard, string Message);

public sealed record GateResult(bool Ready, IReadOnlyList<GateMissing> Missing)
{
    public bool HasHard => Missing.Any(m => m.Hard);
}

/// <summary>The kinds of <see cref="GateMissing"/>.</summary>
public static class GateMissingKinds
{
    public const string Acknowledgement = "acknowledgement";
    public const string Permit = "permit";
    public const string Step = "step";
    public const string Unavailable = "unavailable";
}

/// <summary>
/// The start gate of transition WO9 as a pure function (spec 8 table; domain rules 4 and 5). The panel acknowledgement is
/// required in both modes when the order has safety items; a legally required permit missing or not current is a hard stop
/// that no reason overrides; an internal permit and a warn_reason before_start step need a reason; a hard before_start step
/// must have passed; when the gate cannot be evaluated it fails closed. It applies to the start only - never complete or close.
/// </summary>
public static class StartGate
{
    public const string Blocked = "wo_gate_blocked";

    /// <summary>The fail-closed message (Orchestrator ruling; spec 8 table, PD4).</summary>
    public const string UnavailableMessage = "Cannot confirm the permit, try again";

    public const string AcknowledgementName = "Safety panel acknowledgement";

    public static GateResult Evaluate(GateInput input)
    {
        if (!input.Evaluable) return new GateResult(false, [new GateMissing(GateMissingKinds.Unavailable, UnavailableMessage, true, UnavailableMessage + ".")]);
        var missing = new List<GateMissing>();
        if (input.HasSafetyItems && !input.Acknowledged)
        {
            missing.Add(new GateMissing(GateMissingKinds.Acknowledgement, AcknowledgementName, true, "Read the safety panel and confirm \"I have read this\" before starting."));
        }

        foreach (var p in input.Permits.Where(p => !p.Current).GroupBy(p => p.PermitTemplateId).Select(g => g.First()))
        {
            missing.Add(p.LegallyRequired
                ? new GateMissing(GateMissingKinds.Permit, p.Name, true, $"{p.Name} is required by law and is missing or not current. Add a current permit; there is no override.")
                : new GateMissing(GateMissingKinds.Permit, p.Name, false, $"{p.Name} is missing or not current. Add it, or start anyway with a reason (your supervisor is told)."));
        }

        foreach (var s in input.BeforeStartSteps.Where(s => !s.Passed))
        {
            missing.Add(s.BlockMode == ChecklistBlockModes.Hard
                ? new GateMissing(GateMissingKinds.Step, s.Label, true, $"Complete the step \"{s.Label}\" before starting.")
                : new GateMissing(GateMissingKinds.Step, s.Label, false, $"The step \"{s.Label}\" is not done. Do it, or start anyway with a reason (your supervisor is told)."));
        }

        return new GateResult(missing.Count == 0, missing);
    }

    /// <summary>WO9: null = the start may proceed; <see cref="Blocked"/> when a hard item is missing, or a soft one and no reason (blank is no reason).</summary>
    public static string? StartRefusal(GateResult result, string? gateReason)
    {
        if (result.Ready) return null;
        if (result.HasHard) return Blocked;
        return string.IsNullOrWhiteSpace(gateReason) ? Blocked : null;
    }

    /// <summary>Domain rule 5: the gate is a start gate only.</summary>
    public static bool AppliesTo(string transition) => transition == WorkOrderTransitions.Start;

    /// <summary>The refusal text: everything missing, each once, in order.</summary>
    public static string RefusalMessage(GateResult result) => "Start is blocked: " + string.Join(" ", result.Missing.Select(m => m.Message));
}

/// <summary>A safety panel item on the work order view (D6). <see cref="NewerRevisionExists"/>: the pinned procedure revision has a newer revision.</summary>
/// <remarks>
/// Run 12 R1d (SAF-20, SAF-22; S8, F519): a lockout/tagout item of a procedure names its document; while unpinned (pinned at acknowledgment)
/// it shows the revision in force; <see cref="NewerRevisionExists"/> counts approved revisions only (a draft is never newer); the banners are
/// the entries' sentences.
/// </remarks>
public sealed record SafetyPanelItemView(Guid Id, int Sequence, string Kind, string? Text, bool Required, string Origin, Guid? PpeValueId, string? PpeLabel,
    Guid? PermitTemplateId, string? PermitName, bool? LegallyRequired, Guid? DocumentRevisionId, string? DocumentRevisionLabel, bool NewerRevisionExists,
    Guid? DocumentId = null, int? RevisionNo = null, DateOnly? EffectiveDate = null, string? Banner = null, string? PinNote = null)
{
    /// <summary>
    /// PinNote is the revision-pin note (which approved revision the item is pinned to), not a secret; the record still declares its own
    /// ToString under the Run 7 CO-R7-15 I-3 rule for records with a Pin-named member, so a log line never prints a member it should not.
    /// </summary>
    public override string ToString() => nameof(SafetyPanelItemView);
}

/// <summary>A permit on the order (spec 8). <see cref="Current"/>: status current and not yet expired.</summary>
/// <summary>Run 9 R5 (K532, D15): issued and expiry are null while pending; a permit linked to the order (open permit link) is listed too.</summary>
public sealed record WorkOrderPermitView(Guid Id, Guid PermitTemplateId, string Name, bool LegallyRequired, string? PermitNumber, DateTimeOffset? IssuedAt,
    DateTimeOffset? ExpiresAt, string Status, bool Current, Guid EnteredBy, string? EnteredByName, DateTimeOffset? CancelledAt, string? CancelReason, DateTimeOffset? ExpiredAt,
    int RowVersion, Guid? PermitTemplateVersionId = null, int? VersionNo = null, Guid? WorkOrderId = null, Guid? LinkId = null);

public sealed record GateView(bool Ready, IReadOnlyList<GateMissing> Missing);

/// <summary>The work order view's "safety" block (D6).</summary>
public sealed record WorkOrderSafetyView(IReadOnlyList<SafetyPanelItemView> Items, bool Acknowledged, string? AcknowledgedBy, Guid? AcknowledgedByUserId,
    DateTimeOffset? AcknowledgedAt, IReadOnlyList<WorkOrderPermitView> Permits, GateView Gate);

/// <summary>PUT /work-orders/{id}/safety-items: the whole panel (items not listed are removed, never deleted), with the order's row version.</summary>
public sealed record SaveSafetyItems(IReadOnlyList<SafetyItemInput>? Items, int? RowVersion);

/// <summary>POST /work-orders/{id}/safety-ack.</summary>
public sealed record SafetyAckRequest(DateTimeOffset? OccurredAt, string? LateReason = null);

/// <summary>POST /work-orders/{id}/permits.</summary>
/// <summary>Run 9 R5 (D15): with a published version, the permit takes its duration, fields and signer slots (pending until the required slots are signed).</summary>
public sealed record AddPermitRequest(Guid? Id, Guid? PermitTemplateId, string? PermitNumber, DateTimeOffset? IssuedAt, DateTimeOffset? ExpiresAt,
    Guid? PermitTemplateVersionId = null, System.Text.Json.Nodes.JsonObject? FieldValues = null, string? TemplateGroup = null, int? RequestedDurationMinutes = null);

/// <summary>PUT /work-orders/{id}/permits/{permitId}: cancel (status cancelled with a reason) or correct the validity times while current.</summary>
/// <remarks>Run 12 R2 (F525): the cancel carries the same override reason, child decisions and at-cancel entries as POST /permits/{id}/cancel (one core).</remarks>
public sealed record UpdatePermitRequest(string? Status, string? Reason, DateTimeOffset? IssuedAt, DateTimeOffset? ExpiresAt, int? RowVersion, string? OverrideReason = null,
    IReadOnlyList<PermitChildDecision>? ChildDecisions = null, IReadOnlyList<AddPermitEntry>? Entries = null);


/// <summary>Notification type codes of R4b (seeded in system-seed.json).</summary>
public static class SafetyNoticeTypes
{
    public const string GateOverride = "work_order_gate_override";
    public const string PermitExpired = "work_order_permit_expired";
    public const string SignatureFailures = "signature.failures";
}
