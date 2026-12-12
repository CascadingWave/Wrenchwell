namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.credential_reset_request (M266; REC-20, REC-32; fork F1602): one administrator's request to reset another person's credential,
    /// decided by a second administrator. Inserted <c>pending</c>; status moves once to applied, rejected, withdrawn or expired, and a
    /// terminal row never changes (WW001). While pending only the decision columns, <see cref="SingleAdministrator"/> and
    /// <see cref="SigningLockId"/> may change (WW001). Never deleted (WW002). Retention: record type credential_reset_request (identity,
    /// regulated, purge false). No credential or secret is ever stored here.
    /// </summary>
    public class CredentialResetRequest : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        /// <summary>The person whose credential is reset (FK app_user); never the decider.</summary>
        public Guid TargetUserId { get; set; }

        /// <summary><see cref="Run15IdentityR2Values.Kinds"/>.</summary>
        public string Kind { get; set; } = default!;

        /// <summary>FK app.mfa_factor; required exactly when <see cref="Kind"/> is factor_deauthorize.</summary>
        public Guid? TargetFactorId { get; set; }

        /// <summary><see cref="Run15IdentityR2Values.Statuses"/>; inserted pending.</summary>
        public string Status { get; set; } = Run15IdentityR2Values.StatusPending;

        /// <summary>10 to 1000 characters after trimming.</summary>
        public string Reason { get; set; } = default!;

        public Guid RequestedBy { get; set; }

        /// <summary>Database default now().</summary>
        public DateTimeOffset RequestedAt { get; set; }

        public bool TargetIsSigner { get; set; }

        /// <summary>True only on an applied row the requester applied alone (no second administrator existed); flagged.</summary>
        public bool SingleAdministrator { get; set; }

        /// <summary>Set on applied and rejected; null on pending, withdrawn and expired. Never the target; never the requester unless
        /// <see cref="SingleAdministrator"/>.</summary>
        public Guid? DecidedBy { get; set; }

        /// <summary>Set on every terminal row; null while pending.</summary>
        public DateTimeOffset? DecidedAt { get; set; }

        /// <summary>3 to 1000 characters after trimming when set; null while pending.</summary>
        public string? DecisionReason { get; set; }

        /// <summary>Set exactly on applied.</summary>
        public DateTimeOffset? AppliedAt { get; set; }

        /// <summary>After <see cref="RequestedAt"/>.</summary>
        public DateTimeOffset ExpiresAt { get; set; }

        /// <summary>Only on kind signing_unlock; the FK to app.signing_lock is added by R3's migration.</summary>
        public Guid? SigningLockId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>Values of M266 the services read.</summary>
    public static class Run15IdentityR2Values
    {
        public const string KindPasswordRecall = "password_recall";
        public const string KindSecondFactorReset = "second_factor_reset";
        public const string KindFactorDeauthorize = "factor_deauthorize";
        public const string KindRecoveryCodesVoid = "recovery_codes_void";
        public const string KindSigningUnlock = "signing_unlock";
        public static readonly IReadOnlyList<string> Kinds =
            [KindPasswordRecall, KindSecondFactorReset, KindFactorDeauthorize, KindRecoveryCodesVoid, KindSigningUnlock];

        public const string StatusPending = "pending";
        public const string StatusApplied = "applied";
        public const string StatusRejected = "rejected";
        public const string StatusWithdrawn = "withdrawn";
        public const string StatusExpired = "expired";
        public static readonly IReadOnlyList<string> Statuses = [StatusPending, StatusApplied, StatusRejected, StatusWithdrawn, StatusExpired];

        public const int ReasonMin = 10;
        public const int ReasonMax = 1000;
        public const int DecisionReasonMin = 3;
        public const int DecisionReasonMax = 1000;

        /// <summary>The partial unique index of one pending request per person and kind (23505).</summary>
        public const string PendingIndex = "ux_credential_reset_request_pending";

        public const string RecordType = "credential_reset_request";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 15 R2: the M266 table (hand-written). Every property maps to the snake_case column of the same name.</summary>
    internal static class HandWrittenModelRun15IdentityR2
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<CredentialResetRequest>(e =>
            {
                e.ToTable("credential_reset_request", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                foreach (var p in typeof(CredentialResetRequest).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.RequestedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.DecidedAt).HasColumnType("timestamptz");
                e.Property(x => x.AppliedAt).HasColumnType("timestamptz");
                e.Property(x => x.ExpiresAt).HasColumnType("timestamptz");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.TargetUserId, x.Kind }).HasDatabaseName(Run15IdentityR2Values.PendingIndex).IsUnique()
                    .HasFilter("status = 'pending'");
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.TargetUserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequestedBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.DecidedBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<MfaFactor>().WithMany().HasForeignKey(x => new { x.OrgId, x.TargetFactorId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
