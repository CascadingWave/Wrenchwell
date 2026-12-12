using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Platform;

/// <summary>
/// Operator realm settings (configuration section "Operator", WW_Operator__*). The ww_operator role has no privilege on
/// the rules schema, so the operator realm's security settings are installation configuration; the defaults mirror the
/// platform.security_defaults rule set v1 (decision recorded in the R3 operator notes). These are security settings,
/// not regulatory values.
/// </summary>
public sealed class OperatorOptions
{
    public const string Section = "Operator";

    /// <summary>When false the /api/v1/operator routes are not mapped (installed mode without hosting, PLT-43 AC8).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>When true only bootstrap operators (created by the Tools create-operator command) may sign in (PLT-43 AC8).</summary>
    public bool BootstrapOnly { get; set; }

    public string Issuer { get; set; } = "Wrenchwell operator console";

    public int PasswordMinLength { get; set; } = 12;

    public int LockoutThreshold { get; set; } = 5;

    public int LockoutMinutes { get; set; } = 5;

    public int SessionIdleMinutes { get; set; } = 30;

    public int SessionAbsoluteMinutes { get; set; } = 720;

    public int TotpWindowSteps { get; set; } = 1;

    public int RecoveryCodeCount { get; set; } = 10;

    public int SetupLinkHours { get; set; } = 72;
}

/// <summary>The signed-in operator of the current request (set by the operator endpoint filter).</summary>
public sealed class OperatorContext
{
    public Guid OperatorId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string Role { get; private set; } = string.Empty;
    public Guid SessionId { get; private set; }
    public Guid RequestId { get; set; } = Ids.New();
    public System.Net.IPAddress? SourceAddress { get; set; }

    public bool IsSignedIn => OperatorId != Guid.Empty;

    public bool IsConsoleAdministrator => Role == OperatorRoles.ConsoleAdministrator;

    public void Set(OperatorPrincipal p)
    {
        OperatorId = p.OperatorId;
        Name = p.Name;
        Role = p.Role;
        SessionId = p.SessionId;
    }

    public OperatorActor Actor => new(Require(), Name, RequestId, SourceAddress);

    public Guid Require() => IsSignedIn ? OperatorId : throw new UnauthenticatedException();
}

/// <summary>Saving through <see cref="PlatformDbContext"/>: audit columns and row_version (tg_bump_row_version wants old + 1).</summary>
public static class PlatformStore
{
    public static async Task SaveAsync(PlatformDbContext db, Guid actorId, CancellationToken ct = default)
    {
        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (entry.State == EntityState.Added && entry.Entity is IAuditColumns a)
            {
                if (a.CreatedBy == Guid.Empty) a.CreatedBy = actorId;
                if (a.UpdatedBy == Guid.Empty) a.UpdatedBy = actorId;
            }
            else if (entry.State == EntityState.Modified)
            {
                if (entry.Entity is IAuditColumns m) m.UpdatedBy = actorId;
                if (entry.Entity is IVersioned v) v.RowVersion = (int)entry.Property(nameof(IVersioned.RowVersion)).OriginalValue! + 1;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Adds one insert-only operator_action_log row (saved with the caller's next save).</summary>
    public static void Log(PlatformDbContext db, IClock clock, Guid operatorId, Guid requestId, System.Net.IPAddress? source, string action,
        Guid? targetOrgId = null, string? entityType = null, Guid? entityId = null, object? detail = null)
    {
        db.Add(new OperatorActionLog
        {
            Id = Ids.New(), OperatorId = operatorId, OccurredAt = clock.UtcNow, Action = action, TargetOrgId = targetOrgId, EntityType = entityType,
            EntityId = entityId, Detail = detail is null ? null : JsonSerializer.Serialize(detail), RequestId = requestId, SourceAddress = source,
            CreatedBy = operatorId, UpdatedBy = operatorId,
        });
    }

    public static void Log(PlatformDbContext db, IClock clock, OperatorContext op, string action, Guid? targetOrgId = null, string? entityType = null,
        Guid? entityId = null, object? detail = null) =>
        Log(db, clock, op.Require(), op.RequestId, op.SourceAddress, action, targetOrgId, entityType, entityId, detail);

    public static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public static string Reference(string prefix, Guid id) => $"{prefix}-{id.ToString("N")[^6..].ToUpperInvariant()}";
}

/// <summary>Action names written to platform.operator_action_log.</summary>
public static class OperatorActions
{
    public const string SignIn = "operator.signed_in";
    public const string SignInFailed = "operator.sign_in_failed";
    public const string Lockout = "operator.locked_out";
    public const string SignOut = "operator.signed_out";
    public const string MfaEnrolled = "operator.mfa_enrolled";
    public const string MfaFailed = "operator.mfa_failed";
    public const string RecoveryCodeUsed = "operator.recovery_code_used";
    public const string PasswordSet = "operator.password_set";
    public const string Created = "operator.created";
    public const string Updated = "operator.updated";
    public const string Deactivated = "operator.deactivated";
    public const string Reactivated = "operator.reactivated";
    public const string MfaReset = "operator.mfa_reset";
    public const string TenantProvisioned = "tenant.provisioned";
    public const string TenantSuspended = "tenant.suspended";
    public const string TenantReactivated = "tenant.reactivated";
    public const string OffboardingStarted = "tenant.offboarding_started";
    public const string ExportRequested = "tenant.export_requested";
    public const string ExportDelivered = "tenant.export_delivered";
    public const string OffboardingKeep = "tenant.offboarding_keep";
    public const string OffboardingPurge = "tenant.offboarding_purge";
    public const string Offboarded = "tenant.offboarded";
    public const string LimitSet = "tenant.limit_set";
    public const string TemplateSaved = "template.saved";
    public const string TemplateDeactivated = "template.deactivated";
    public const string TemplateReactivated = "template.reactivated";
    public const string TenantDataDenied = "tenant_data.denied";
}
