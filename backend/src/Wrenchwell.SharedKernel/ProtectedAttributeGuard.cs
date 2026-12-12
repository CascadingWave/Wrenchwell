namespace Wrenchwell.SharedKernel;

/// <summary>
/// Run 9 R4 (PEN-39-AC2, AC4; Addendum D18, AM-14): pack flags are protected attributes that only a person sets or clears. The guard is
/// table-driven over <see cref="ActorKind"/> in the safe direction: <see cref="ActorKind.User"/> is the one kind let through, so every other
/// kind (service account, system job, import, rule, AI, operator, contact, and any kind added later) is refused with 403
/// protected_attribute_person_only. Every writer of app.asset_pack_flag and app.location_pack_flag calls it first (the single-writer scan).
/// </summary>
public static class ProtectedAttributeGuard
{
    public const string Code = "protected_attribute_person_only";
    public const string Message = "Pack flags can only be set or cleared by a person.";

    /// <summary>The actor kinds allowed to set or clear a protected attribute (a person only).</summary>
    private static readonly HashSet<ActorKind> Allowed = [ActorKind.User];

    public static bool IsAllowed(ActorKind kind) => Allowed.Contains(kind);

    /// <summary>
    /// Run 12 R1c (SAF-23 AC2, A-20, F522): a person acting through an import, a rule, a sync replay, an AI hook or a system path is refused too
    /// (an import acts as the committing user with source import_batch): the source decides as much as the kind.
    /// </summary>
    public static bool IsAllowed(ActorKind kind, string? source) => Allowed.Contains(kind) && !RegulatedActorGuard.IsRefusedSource(source);

    /// <summary>Refuses every actor kind but a person (403 protected_attribute_person_only).</summary>
    public static void EnsurePerson(ActorKind kind)
    {
        if (!IsAllowed(kind)) throw new CodedException(403, Code, Message);
    }

    /// <summary>Run 12 R1c (F522): refuses every actor kind but a person, and a person whose request source is a non-person path.</summary>
    public static void EnsurePerson(ActorKind kind, string? source)
    {
        if (!IsAllowed(kind, source)) throw new CodedException(403, Code, Message);
    }
}
