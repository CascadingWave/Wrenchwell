namespace Wrenchwell.Modules.Identity.Contracts;

/// <summary>Run 15 R4 (REC-47, REC-48; spec Pack D R4 6): the three-segment events of the round's identity records.</summary>
public static class Run15R4IdentityEvents
{
    /// <summary>An acknowledgment row was written (payload document, revision, file hash, session).</summary>
    public const string PolicyAcknowledged = "identity.policyack.acknowledged";

    /// <summary>A non-person or a shared-device attempt to acknowledge (own unit, ids and code only).</summary>
    public const string PolicyAckRefused = "identity.policyack.refused";

    /// <summary>A role with a sign verb was granted to a person without valid e-record training (advisory; the grant is stored).</summary>
    public const string WarningAtGrant = "identity.qualification.warning_at_grant";

    public const string PolicyAckEntity = "policy_acknowledgment";
}

/// <summary>Run 15 R4 (REC-47, spec Pack D R4 4.1 item 3): one advisory warning of a role grant (the grant itself is never blocked).</summary>
public sealed record GrantWarningView(string Code, string TypeName, DateOnly? ExpiresOn);

/// <summary>Run 15 R4 (REC-47): the answer of POST /users/{id}/role-assignments: the new assignment id and the advisory warnings (additive).</summary>
public sealed record RoleAssignedView(Guid Id, IReadOnlyList<GrantWarningView> Warnings);

/// <summary>Run 16 R5 (FX16-42, RS-R5-6): one advisory training warning of a TEAM grant or a team join, per affected person (never a block).</summary>
// Run 17 R2 (FX17-18, OR66): Code is null for the generic "Training check needed" answer to an actor without qualifications.view (relaxing)
public sealed record TeamGrantWarningView(Guid UserId, string Name, string? Code, string TypeName, DateOnly? ExpiresOn);

/// <summary>Run 16 R5 (FX16-42): the answer of POST /teams/{id}/roles: the grant id, the first 50 warnings and how many more were written.</summary>
public sealed record TeamRoleGrantedView(Guid Id, IReadOnlyList<TeamGrantWarningView> Warnings, int More);

/// <summary>Run 16 R5 (FX16-42): the answer of POST /teams/{id}/members: the membership id and the joining person's warning (at most one).</summary>
public sealed record TeamMemberAddedView(Guid Id, IReadOnlyList<TeamGrantWarningView> Warnings);
