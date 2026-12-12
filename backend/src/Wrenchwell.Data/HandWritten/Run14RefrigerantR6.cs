namespace Wrenchwell.Data.Entities
{
    /// <summary>M247 (REF-59; RR23, Q-R6-5): a qualification of a person-only type is added, updated, suspended, reinstated and revoked by a
    /// person only (rule, import, sync, API key and AI refused 403 regulated_action_person_only). Once true it is never cleared (WW001,
    /// tg_qualification_type_person_only_kept).</summary>
    public partial class QualificationType
    {
        public bool PersonOnly { get; set; }
    }

    /// <summary>M250 (REF-61, REF-62; RR23): rows of the same subject (and slot) with the same group code are one OR requirement; null is an
    /// ungrouped requirement (as built). Immutable once written (WW003).</summary>
    public partial class QualificationRequirement
    {
        /// <summary>A lower-case code (letters, digits, underscore, dot; 1 to 100), for example ref_any_certification.</summary>
        public string? AnyOfGroup { get; set; }
    }

    /// <summary>
    /// app.qualification_status_history (M248; REF-59, REF-60; RR23): one row per status-relevant act on a qualification, written in the same
    /// transaction as the qualification change and its audit row. Never updated or deleted (WW001). The performer stamp reads the latest row
    /// with <see cref="EffectiveOn"/> on or before the record's site-local date, ties by <see cref="Seq"/>. recorded_at is the database clock
    /// (set by the stamp trigger); rows of change kind backfilled (M249) are reconstructed, not observed, and carry no recording person.
    /// </summary>
    public class QualificationStatusHistory : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        /// <summary>UUIDv7.</summary>
        public Guid Id { get; set; }

        /// <summary>Identity (GENERATED ALWAYS): the order within equal effective dates; never sent by the application.</summary>
        public long Seq { get; set; }

        public Guid QualificationId { get; set; }

        /// <summary>The holder (equals the qualification's, checked by the stamp trigger).</summary>
        public Guid UserId { get; set; }

        /// <summary>Equals the qualification's (checked by the stamp trigger).</summary>
        public Guid QualificationTypeId { get; set; }

        /// <summary><see cref="Run14RefrigerantR6Values.ChangeKinds"/>.</summary>
        public string ChangeKind { get; set; } = default!;

        /// <summary><see cref="Run14RefrigerantR6Values.HistoryStatuses"/> (expiry is computed from <see cref="ExpiresOn"/>, never stored here).</summary>
        public string Status { get; set; } = default!;

        /// <summary>The number as it was from this row on.</summary>
        public string? CertificateNumber { get; set; }

        public string? Issuer { get; set; }

        public DateOnly? IssuedOn { get; set; }

        public DateOnly? ExpiresOn { get; set; }

        /// <summary>The first site-local day the row applies (from the start of that day).</summary>
        public DateOnly EffectiveOn { get; set; }

        /// <summary>10 to 500 trimmed for suspended, reinstated, revoked; else null or 1 to 500. A back-dated row's reason and "not in the future" are service rules on the application clock (F1452).</summary>
        public string? Reason { get; set; }

        /// <summary>The database clock (set by the stamp trigger whatever the client sent).</summary>
        public DateTimeOffset RecordedAt { get; set; }

        /// <summary>The person; null exactly for a backfilled row.</summary>
        public Guid? RecordedBy { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>Values and constraint names of M246 to M250 the services read.</summary>
    public static class Run14RefrigerantR6Values
    {
        /// <summary>The app.qualification status added by M246 (qualification_status_check).</summary>
        public const string StatusSuspended = "suspended";

        /// <summary>The stored qualification statuses after M246 (expiring is computed on read).</summary>
        public static readonly string[] QualificationStatuses = ["valid", "expired", "revoked", StatusSuspended];

        public const string ChangeAdded = "added";
        public const string ChangeUpdated = "updated";
        public const string ChangeSuspended = "suspended";
        public const string ChangeReinstated = "reinstated";
        public const string ChangeRevoked = "revoked";
        public const string ChangeBackfilled = "backfilled";
        public static readonly string[] ChangeKinds = [ChangeAdded, ChangeUpdated, ChangeSuspended, ChangeReinstated, ChangeRevoked, ChangeBackfilled];

        /// <summary>Change kinds whose reason is required (10 to 500 trimmed).</summary>
        public static readonly string[] ReasonRequiredKinds = [ChangeSuspended, ChangeReinstated, ChangeRevoked];

        public const string HistoryValid = "valid";
        public const string HistorySuspended = "suspended";
        public const string HistoryRevoked = "revoked";
        public static readonly string[] HistoryStatuses = [HistoryValid, HistorySuspended, HistoryRevoked];

        public const int ReasonMin = 10;
        public const int ReasonMax = 500;

        public const string HistoryEntityType = "qualification_status_history";

        /// <summary>WW001 from tg_qualification_status_transition (M246): revoked is terminal; suspended only from valid, only to valid or revoked.</summary>
        public const string StatusTransitionTrigger = "tg_qualification_status_transition";

        /// <summary>WW001 from tg_qualification_type_person_only_kept (M247).</summary>
        public const string PersonOnlyKeptTrigger = "tg_qualification_type_person_only_kept";

        public const string HistoryKindStatusCheck = "ck_qualification_status_history_kind_status";
        public const string HistoryRecordedByCheck = "ck_qualification_status_history_recorded_by";
        public const string HistoryReasonCheck = "ck_qualification_status_history_reason";

        /// <summary>23514 from tg_qualification_status_history_stamp: holder or type differs from the qualification's.</summary>
        public const string HistoryHolderCheck = "ck_qualification_status_history_holder";

        public const string AnyOfGroupCheck = "ck_qualification_requirement_any_of_group";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 14 R6: the M247 qualification_type and M250 qualification_requirement columns and the M248 table (hand-written). Every
    /// property of the new table maps to the snake_case column of the same name.</summary>
    internal static class HandWrittenModelRun14RefrigerantR6
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            // M247
            modelBuilder.Entity<QualificationType>(e =>
                e.Property(x => x.PersonOnly).HasColumnName("person_only").HasColumnType("boolean")); // the CLR default false is the database default

            // M250
            modelBuilder.Entity<QualificationRequirement>(e => e.Property(x => x.AnyOfGroup).HasColumnName("any_of_group").HasColumnType("text"));

            // M248
            modelBuilder.Entity<QualificationStatusHistory>(e =>
            {
                e.ToTable("qualification_status_history", "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(QualificationStatusHistory).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.Seq).HasColumnType("bigint").UseIdentityAlwaysColumn();
                e.Property(x => x.IssuedOn).HasColumnType("date");
                e.Property(x => x.ExpiresOn).HasColumnType("date");
                e.Property(x => x.EffectiveOn).HasColumnType("date");
                e.Property(x => x.RecordedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.HasIndex(x => new { x.OrgId, x.QualificationId, x.EffectiveOn, x.Seq }).HasDatabaseName("ix_qualification_status_history_qualification");
                e.HasIndex(x => new { x.OrgId, x.UserId, x.EffectiveOn, x.Seq }).HasDatabaseName("ix_qualification_status_history_user");
                Fk<QualificationStatusHistory, Qualification>(e, nameof(QualificationStatusHistory.QualificationId));
                Fk<QualificationStatusHistory, AppUser>(e, nameof(QualificationStatusHistory.UserId));
                Fk<QualificationStatusHistory, QualificationType>(e, nameof(QualificationStatusHistory.QualificationTypeId));
                Fk<QualificationStatusHistory, AppUser>(e, nameof(QualificationStatusHistory.RecordedBy));
            });
        }
    }
}
