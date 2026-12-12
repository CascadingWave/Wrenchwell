namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.signing_lock (M268; REC-33, PD12): signing disabled for a person after <c>signature.failure_disable_count</c> failed attempts
    /// inside <c>signature.failure_window_minutes</c>. Inserted open (<see cref="LockedAt"/> is the DB clock); cleared once by an applied
    /// <c>signing_unlock</c> <see cref="CredentialResetRequest"/> about this lock and person, decided by <see cref="ClearedBy"/> (mark the
    /// request applied first, then clear the lock, one transaction); a cleared row never changes (WW001). One open lock per person (23505 on
    /// <see cref="Run15R3Values.OpenLockIndex"/>). Never deleted (WW002). Break-glass never clears it. Retention: record type signing_lock
    /// (identity, regulated, purge false).
    /// </summary>
    public class SigningLock : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        /// <summary>The person whose signing is disabled (FK app_user).</summary>
        public Guid UserId { get; set; }

        /// <summary>Set by the database at insert (now()).</summary>
        public DateTimeOffset LockedAt { get; set; }

        /// <summary>The failure count that crossed the threshold (1 to 1000).</summary>
        public short Failures { get; set; }

        /// <summary>The window rule value in force (1 to 10080 minutes).</summary>
        public short WindowMinutes { get; set; }

        /// <summary>The subject kind of the attempt that crossed the count (work_order or a record type code; lower snake case).</summary>
        public string RecordType { get; set; } = default!;

        public Guid? RecordId { get; set; }

        /// <summary>FK app.site.</summary>
        public Guid? SiteId { get; set; }

        /// <summary>Set by the database (now()) at the one clear; the three cleared columns are set together.</summary>
        public DateTimeOffset? ClearedAt { get; set; }

        /// <summary>The decider of the clearing request; never <see cref="UserId"/>.</summary>
        public Guid? ClearedBy { get; set; }

        /// <summary>FK app.credential_reset_request: kind signing_unlock, status applied, same person, signing_lock_id = this lock.</summary>
        public Guid? ClearedByRequestId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.credential_check (M269; REC-34, PD12): one periodic authenticator check of a person holding a signing permission. Unique per
    /// (person, kind, due date) so the job is idempotent (<see cref="Run15R3Values.CheckUniqueKey"/>). Inserted pending, failed or
    /// not_testable; pending moves once to passed, failed or lapsed; every other row never changes (WW001). <see cref="RequestedAt"/> and
    /// <see cref="CheckedAt"/> are the DB clock. <see cref="FactorId"/> is an authenticator app factor of the same person. Never deleted
    /// (WW002). No code or secret is stored. Retention: record type credential_check (identity, regulated, purge false).
    /// </summary>
    public class CredentialCheck : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        /// <summary>FK app_user.</summary>
        public Guid UserId { get; set; }

        /// <summary><see cref="Run15R3Values.CheckKinds"/>.</summary>
        public string Kind { get; set; } = Run15R3Values.CheckKindAuthenticatorApp;

        /// <summary>Business today plus the grace days at insert.</summary>
        public DateOnly DueOn { get; set; }

        /// <summary>Set by the database at insert (now()).</summary>
        public DateTimeOffset RequestedAt { get; set; }

        /// <summary>Set by the database (now()) when first set; required on passed; null on pending, lapsed and not_testable.</summary>
        public DateTimeOffset? CheckedAt { get; set; }

        /// <summary><see cref="Run15R3Values.CheckResults"/>.</summary>
        public string Result { get; set; } = Run15R3Values.CheckPending;

        /// <summary><see cref="Run15R3Values.CheckReasonCodes"/>: failed has no_active_factor or wrong_code_final, lapsed has lapsed,
        /// not_testable has no_authenticator_app; pending and passed have none.</summary>
        public string? ReasonCode { get; set; }

        /// <summary>FK app.mfa_factor (the person's factor of <see cref="Kind"/>); required on passed; null on pending and not_testable.</summary>
        public Guid? FactorId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>Values of M268 and M269 the services read.</summary>
    public static class Run15R3Values
    {
        /// <summary>The partial unique index of one open lock per person (23505).</summary>
        public const string OpenLockIndex = "ux_signing_lock_open";

        /// <summary>The partial unique index of one lock cleared per request (23505).</summary>
        public const string ClearedByRequestIndex = "ux_signing_lock_cleared_by_request_id";

        public const string SigningLockRecordType = "signing_lock";

        public const string CheckKindAuthenticatorApp = "authenticator_app";
        public static readonly IReadOnlyList<string> CheckKinds = [CheckKindAuthenticatorApp];

        public const string CheckPending = "pending";
        public const string CheckPassed = "passed";
        public const string CheckFailed = "failed";
        public const string CheckLapsed = "lapsed";
        public const string CheckNotTestable = "not_testable";
        public static readonly IReadOnlyList<string> CheckResults = [CheckPending, CheckPassed, CheckFailed, CheckLapsed, CheckNotTestable];

        public const string ReasonNoActiveFactor = "no_active_factor";
        public const string ReasonNoAuthenticatorApp = "no_authenticator_app";
        public const string ReasonLapsed = "lapsed";
        public const string ReasonWrongCodeFinal = "wrong_code_final";
        public static readonly IReadOnlyList<string> CheckReasonCodes = [ReasonNoActiveFactor, ReasonNoAuthenticatorApp, ReasonLapsed, ReasonWrongCodeFinal];

        /// <summary>The unique key of one check per person, kind and due date (23505).</summary>
        public const string CheckUniqueKey = "uq_credential_check_user_kind_due_on";

        public const string CredentialCheckRecordType = "credential_check";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 15 R3: the M268 and M269 tables (hand-written). Every property maps to the snake_case column of the same name.</summary>
    internal static class HandWrittenModelRun15R3
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<SigningLock>(e =>
            {
                e.ToTable("signing_lock", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                foreach (var p in typeof(SigningLock).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.LockedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.ClearedAt).HasColumnType("timestamptz");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.UserId }).HasDatabaseName(Run15R3Values.OpenLockIndex).IsUnique().HasFilter("cleared_at IS NULL");
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.UserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.ClearedBy }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<CredentialResetRequest>().WithMany().HasForeignKey(x => new { x.OrgId, x.ClearedByRequestId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            // M268: the FK M266 deferred (a signing_unlock request names the lock it clears)
            modelBuilder.Entity<CredentialResetRequest>().HasOne<SigningLock>().WithMany().HasForeignKey(x => new { x.OrgId, x.SigningLockId })
                .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);

            modelBuilder.Entity<CredentialCheck>(e =>
            {
                e.ToTable("credential_check", "app");
                e.HasKey(x => new { x.OrgId, x.Id });
                foreach (var p in typeof(CredentialCheck).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.RequestedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CheckedAt).HasColumnType("timestamptz");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.UserId, x.Kind, x.DueOn }).HasDatabaseName(Run15R3Values.CheckUniqueKey).IsUnique();
                e.HasOne<AppUser>().WithMany().HasForeignKey(x => new { x.OrgId, x.UserId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<MfaFactor>().WithMany().HasForeignKey(x => new { x.OrgId, x.FactorId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
