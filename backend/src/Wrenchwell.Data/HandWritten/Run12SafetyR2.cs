using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    // Run 12 R2, M119 and M120 (Pack A Safety permits, S17, S18, S27, S28, S34, S37; forks F510, F513, F526, F527): the append-only post-sign
    // values of a permit. The new columns of existing entities (permit_template_version, permit_template, work_order_permit) are mapped by the
    // service slice that writes them. No regulatory number is a literal here.

    /// <summary>app.permit_field_entry (M119, S17c): one value of a post_sign field of a permit; append-only; a correction is a new entry that supersedes it; a person only.</summary>
    public partial class PermitFieldEntry : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderPermitId { get; set; }

        /// <summary>The key of a post_sign field of the permit's version.</summary>
        public string FieldKey { get; set; } = default!;

        /// <summary>1 upward per permit and field (uq_permit_field_entry_seq).</summary>
        public int EntrySeq { get; set; }

        /// <summary>JSON text of the value, typed by the field kind (never JSON null).</summary>
        public string Value { get; set; } = default!;

        /// <summary>Initials or name of the tester, 1 to 40 characters, or null.</summary>
        public string? TesterLabel { get; set; }

        /// <summary>The person's or device's time of the observation (offline entry); not authoritative.</summary>
        public DateTimeOffset? OccurredAt { get; set; }

        /// <summary>The database clock of the insert (the trigger sets it when null).</summary>
        public DateTimeOffset? EnteredAt { get; set; }

        public Guid EnteredBy { get; set; }
        public string ActorKind { get; set; } = Run9RecordValues.HumanActor;

        /// <summary>An entry of the same permit this one corrects (once per entry), or null.</summary>
        public Guid? SupersedesEntryId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>M120 (S17 d f h m, S18, S34, F510): the new columns of a permit template version (set while draft; frozen after publish).</summary>
    public partial class PermitTemplateVersion
    {
        public DateOnly? EffectiveFrom { get; set; }
        public string? AnchorField { get; set; }

        /// <summary>JSON object text {field_key, equals | in[]}, or null (always).</summary>
        public string? MinWaitCondition { get; set; }

        public string? CancelSignerRole { get; set; }
        public bool DurationRequired { get; set; }
        public bool OfflineStartAllowed { get; set; }
        public int? OfflineStalenessMinutes { get; set; }
        public string? OfflineReason { get; set; }
        public int? RetentionDays { get; set; }
        public int? ProgramReviewMonths { get; set; }
    }

    /// <summary>M120 (S17 a j, F513): the pack identity of a template (set by the loader at insert, immutable) and its mode selector.</summary>
    public partial class PermitTemplate
    {
        public string? PackTemplateCode { get; set; }
        public string? SelectorGroup { get; set; }
        public string? SelectorFlagCode { get; set; }
        public bool? SelectorWhenFlag { get; set; }
    }

    /// <summary>M120 (S17 f h): the planner's duration and its setter, and the cancel authority of a cancelled permit.</summary>
    public partial class WorkOrderPermit
    {
        public int? RequestedDurationMinutes { get; set; }
        public Guid? DurationSetBy { get; set; }
        public DateTimeOffset? DurationSetAt { get; set; }
        public string? CancelAuthorityBasis { get; set; }
        public string? CancelOverrideReason { get; set; }
    }

    /// <summary>Values and constraint names of M119 and M120 the services read (map a database error by its constraint name to the service code).</summary>
    public static class Run12PermitValues
    {
        /// <summary>23505: one entry per permit, field and seq (retry with the next seq, or 409).</summary>
        public const string EntrySeqUnique = "uq_permit_field_entry_seq";

        /// <summary>23505: a second correction of the same entry (409).</summary>
        public const string EntrySupersedesUnique = "ux_permit_field_entry_supersedes";

        /// <summary>23503: the superseded entry is not an entry of the same permit (422).</summary>
        public const string EntrySupersedesSamePermit = "fk_permit_field_entry_supersedes_entry_id";

        /// <summary>WW002: an entry never changes.</summary>
        public const string EntryAppendOnly = "ck_permit_field_entry_append_only";

        /// <summary>WW001: an entry on a cancelled permit (409 permit_already_closed).</summary>
        public const string EntryPermitCancelled = "ck_permit_field_entry_permit_cancelled";

        /// <summary>23514: actor_kind is human only (S27 backstop; the service refuses first with 403 regulated_action_person_only).</summary>
        public const string EntryActorKind = "ck_permit_field_entry_actor_kind";

        /// <summary>23514: the requested duration exceeds the version's max_duration_minutes (422 permit_duration_exceeds_template).</summary>
        public const string DurationMax = "ck_work_order_permit_duration_max";

        /// <summary>23514: requested_duration_minutes, duration_set_by and duration_set_at are set together.</summary>
        public const string DurationSet = "ck_work_order_permit_duration_set";

        /// <summary>23514: cancel_authority_basis only on a cancelled permit; cancel_override_reason exactly with basis administer (422 override_reason_required).</summary>
        public const string CancelAuthority = "ck_work_order_permit_cancel_authority";

        /// <summary>23514: selector_group, selector_flag_code and selector_when_flag set together.</summary>
        public const string TemplateSelector = "ck_permit_template_selector";

        /// <summary>23505: one template per pack template code and organization (the loader keeps the existing one).</summary>
        public const string TemplatePackCodeUnique = "ux_permit_template_pack_template_code";

        /// <summary>23514: offline start allowed without offline_staleness_minutes.</summary>
        public const string VersionOfflineStaleness = "ck_permit_template_version_offline_staleness";

        /// <summary>23514: offline start allowed on a hard-stop version without offline_reason (422 offline_reason_required).</summary>
        public const string VersionOfflineReason = "ck_permit_template_version_offline_reason";

        /// <summary>23514: both retention_months and retention_days.</summary>
        public const string VersionRetentionOne = "ck_permit_template_version_retention_one";

        public const string CancelBasisRole = "role";
        public const string CancelBasisAdminister = "administer";

        /// <summary>The clock subject kind of a permit's minimum-wait clock (S17i, M120).</summary>
        public const string ClockSubjectPermit = "permit";

        /// <summary>The reminder_log item type of the program review sweep (S18, M120).</summary>
        public const string ReminderProgramReview = "permit_program_review";

        /// <summary>The record type of the entries (system-seed.json; follows work_order_permit by work_order_permit_id).</summary>
        public const string EntryRecordType = "permit_field_entry";

        /// <summary>F527: the record type of a permit without a work order (system-seed.json; app.work_order_permit, event cancelled, not following).</summary>
        public const string SubjectPermitRecordType = "subject_permit";

        public const string EntryEntityType = "permit_field_entry";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M119 table (hand-written). Every property maps to the snake_case column of the same name.</summary>
    public static class HandWrittenModelRun12SafetyR2
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            // M120 columns of the hand-written permit tables (Table<T> maps every property by its snake_case name; the types and defaults here)
            modelBuilder.Entity<PermitTemplateVersion>(e =>
            {
                e.Property(x => x.MinWaitCondition).HasColumnType("jsonb");
                e.Property(x => x.EffectiveFrom).HasColumnType("date");
            });
            modelBuilder.Entity<WorkOrderPermit>(e =>
            {
                e.Property(x => x.DurationSetAt).HasColumnType("timestamptz");
                Fk<WorkOrderPermit, AppUser>(e, nameof(WorkOrderPermit.DurationSetBy));
            });
            modelBuilder.Entity<PermitFieldEntry>(e =>
            {
                e.ToTable("permit_field_entry", "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(PermitFieldEntry).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                e.Property(x => x.Value).HasColumnType("jsonb");
                e.Property(x => x.ActorKind).HasDefaultValue(Run9RecordValues.HumanActor);
                e.Property(x => x.EnteredAt).HasColumnType("timestamptz").HasDefaultValueSql("clock_timestamp()");
                e.HasIndex(x => new { x.OrgId, x.WorkOrderPermitId, x.FieldKey, x.EntrySeq }).IsUnique().HasDatabaseName(Run12PermitValues.EntrySeqUnique);
                Fk<PermitFieldEntry, WorkOrderPermit>(e, nameof(PermitFieldEntry.WorkOrderPermitId));
                Fk<PermitFieldEntry, AppUser>(e, nameof(PermitFieldEntry.EnteredBy));
            });
        }
    }
}
