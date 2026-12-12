namespace Wrenchwell.Modules.Platform.Contracts;

// Run 6 round R4a (builder C4; PLT-32, Addendum D19 as revised by A8; digest R4.7): sandbox organizations, created and reset by the
// platform operator only (RS7). The operator side reads and writes only the platform schema; everything inside the new organization
// (baseline, first administrator, synthetic seed, audit) runs through ITenantSideEffects in that organization's own scope.

/// <summary>Provisioning template kinds (PLT-32 rule 1): a production provisioning refuses a sandbox template and vice versa.</summary>
public static class TemplateKinds
{
    public const string Production = "production";
    public const string Sandbox = "sandbox";
    public static readonly IReadOnlyList<string> All = [Production, Sandbox];

    /// <summary>The reserved key of the stored template configuration that carries the kind (never a tenant configuration value).</summary>
    public const string ConfigKey = "template_kind";
}

/// <summary>The stable problem codes of the sandbox routes (digest R4.7 E-29 to E-31).</summary>
public static class SandboxErrors
{
    public const string TemplateInvalid = "sandbox_template_invalid";
    public const string ParentInvalid = "sandbox_parent_invalid";
    public const string CodeTaken = "sandbox_code_taken";
    public const string OnlyOperation = "sandbox_only_operation";
    public const string Resetting = "sandbox_resetting";
    public const string ConfirmCodeMismatch = "confirm_code_mismatch";
    public const string LimitReached = "sandbox_limit_reached";
}

/// <summary>Audit actions written in the sandbox organization's own chain (registered in ReportingEvents; the operator log names them too).</summary>
public static class SandboxActions
{
    public const string Created = "reporting.sandbox.created";
    public const string Reset = "reporting.sandbox.reset";
}

public sealed record CreateSandboxRequest(string? Name, string? Code, Guid? TemplateId, Guid? ParentOrgId, string? DefaultTimeZone, string? FirstAdminEmail);

public sealed record ResetSandboxRequest(string? Reason, string? ConfirmCode);

public sealed record SandboxListItem(
    Guid Id, string Code, string Name, string? ParentCode, string Status, string? SeedState, DateTimeOffset CreatedAt, DateTimeOffset? LastResetAt, Guid? ReplacedById);

/// <summary>The answer of a create or reset: the (new) sandbox, its state and the first administrator's one-time accept path (shown once).</summary>
public sealed record SandboxResult(Guid Id, string Code, string Status, string SeedState, Guid? ReplacesId, string? FirstAdminAcceptPath, DateTimeOffset? FirstAdminInvitationExpiresAt);

/// <summary>What the synthetic seed wrote (counts only; nothing is read from another organization).</summary>
public sealed record SandboxSeedOutcome(int Sites, int Locations);
