namespace Wrenchwell.SharedKernel;

/// <summary>
/// Run 12 R1c (S27, F502, F522; SAF-23, SAF-18 AC8, SAF-24 AC2): regulated actions on safety records are done by a person only. Table-driven in
/// the safe direction like <see cref="ProtectedAttributeGuard"/>: <see cref="ActorKind.User"/> is the one kind let through, and only when the
/// request source is not one of the non-person paths (an import, a rule, a sync replay, an AI hook or a system path acting under a person's id,
/// A-20). Every regulated write calls it right after the subject is loaded under RLS, before site, permission and validation checks; the one
/// refusal audit row (records.regulatedaction.refused) is written in its own unit by the caller's audited wrapper.
/// </summary>
public static class RegulatedActorGuard
{
    public const string Code = "regulated_action_person_only";
    public const string Message = "Only a person can do this on a regulated safety record.";
    public const string RefusedEvent = "records.regulatedaction.refused";

    /// <summary>The actor kinds allowed to act on a regulated record (a person only).</summary>
    private static readonly HashSet<ActorKind> AllowedKinds = [ActorKind.User];

    /// <summary>Request sources refused even under a person's id.</summary>
    // Run 13 R5 FX13-4 F1066 (ruling RS-21, no behaviour change): "sync" stays refused although the request pipeline never sets it today (a
    // person's HTTP write is source "ui"; a device replay goes through the sync processor, which keeps its own source); it is kept so a future
    // sync path that names itself is refused on a regulated record by default
    public static readonly IReadOnlyCollection<string> RefusedSources = ["import_batch", "rule", "sync", "ai", "system"];

    public static bool IsAllowed(ActorKind kind, string? source) =>
        AllowedKinds.Contains(kind) && (source is null || !RefusedSources.Contains(source, StringComparer.OrdinalIgnoreCase));

    /// <summary>True when only the source refuses (the actor kind is a person); Run 9 regulated types keep their own code for kind refusals (F588).</summary>
    public static bool IsRefusedSource(string? source) => source is not null && RefusedSources.Contains(source, StringComparer.OrdinalIgnoreCase);

    /// <summary>Refuses with 403 regulated_action_person_only when the actor is not a person acting directly.</summary>
    public static void Ensure(ActorKind kind, string? source)
    {
        if (!IsAllowed(kind, source)) throw new CodedException(403, Code, Message);
    }
}

/// <summary>Run 12 R1c (S27, SAF-23 design): the subject kinds whose regulated actions go through <see cref="RegulatedActorGuard"/>.</summary>
public static class RegulatedSubjects
{
    public const string DocumentRevision = "document_revision";
    public const string PackRecord = "pack_record";
    public const string Permit = "permit";
    public const string LockoutRecord = "lockout_record";
    public const string Incident = "incident";
    public const string Certification = "certification";
    public const string RetentionFloorAcknowledgment = "retention_floor_acknowledgment";

    /// <summary>Run 15 R4 (REC-50, RC8): the signature level of a record type (a change or the approval of a lowering, a person only).</summary>
    public const string RecordTypeLevel = "record_type_level";

    /// <summary>Run 15 R6 (FDA-28-AC5): the approval and seal of a calibration record (it may set the instrument out of service), a person only.</summary>
    public const string CalibrationRecord = "calibration_record";

    public static IReadOnlyCollection<string> All { get; } =
        [DocumentRevision, PackRecord, Permit, LockoutRecord, Incident, Certification, RetentionFloorAcknowledgment, RecordTypeLevel, CalibrationRecord];
}
