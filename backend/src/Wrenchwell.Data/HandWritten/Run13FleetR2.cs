namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.pack_site_setting (M213, F1217, FLT-56-AC4): a protected pack setting of an organization (<see cref="SiteId"/> null) or of a site
    /// from a site-local date. Drafted by a person, approved by a second administrator (never the drafter), superseded by a newer approved
    /// row or withdrawn as a draft. Frozen once not a draft (an approved row only moves to superseded). Never deleted.
    /// </summary>
    public partial class PackSiteSetting : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }

        public Guid Id { get; set; }

        /// <summary>The site, or null for the organization value (the lookup reads the site row, else the organization row, else the pack default).</summary>
        public Guid? SiteId { get; set; }

        public string PackCode { get; set; } = default!;

        /// <summary>A dotted code, for example fleet.dvir.no_defect_check (<see cref="Run13FleetR2Values.SettingKeys"/>).</summary>
        public string SettingKey { get; set; } = default!;

        /// <summary>JSON text of a scalar (boolean, number or string); its meaning per key is pack data.</summary>
        public string Value { get; set; } = default!;

        /// <summary>3 to 500 characters (trimmed).</summary>
        public string Reason { get; set; } = default!;

        public DateOnly EffectiveFrom { get; set; }

        /// <summary>draft, approved, superseded or withdrawn.</summary>
        public string Status { get; set; } = Run13FleetR2Values.SettingDraft;

        public Guid DraftedBy { get; set; }

        public DateTimeOffset DraftedAt { get; set; }

        public Guid? ApprovedBy { get; set; }

        public DateTimeOffset? ApprovedAt { get; set; }

        /// <summary>The approved row this row replaces (set at insert, immutable).</summary>
        public Guid? SupersedesId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public Guid CreatedBy { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid UpdatedBy { get; set; }

        public int RowVersion { get; set; } = 1;
    }

    /// <summary>M214 (F1220, F1223): the audience and template of a pack notification type (null for a core type and until the loader writes them).</summary>
    public partial class NotificationType
    {
        /// <summary>A role template code or a baseline role name, 1 to 60 characters.</summary>
        public string? AudienceRole { get; set; }

        /// <summary>The template code of the notice (^[a-z][a-z0-9_]{0,59}$).</summary>
        public string? TemplateKey { get; set; }
    }

    /// <summary>M215 (FL9, F1212): the occurrence of a record of a layout with an occurrence block; written at insert, never changed (WW003).</summary>
    public partial class PackRecord
    {
        public DateTimeOffset? OccurredAt { get; set; }

        public bool LateEntry { get; set; }

        /// <summary>1 to 500 characters (trimmed); required when <see cref="LateEntry"/>.</summary>
        public string? LateReason { get; set; }
    }

    /// <summary>M216 (row 28): the work order a repair certification names (set at insert; the certification is append-only).</summary>
    public partial class Certification
    {
        public Guid? LinkedWorkOrderId { get; set; }
    }

    /// <summary>M216 (row 31): the pack record entry a signature is about (for example the DVIR driver_review entry); an entry of the same
    /// record (subject_kind pack_record), with no slot_no; one signature per entry.</summary>
    public partial class RecordSignature
    {
        public Guid? EntryId { get; set; }
    }

    /// <summary>Values and constraint names of M213 to M216 the services read.</summary>
    public static class Run13FleetR2Values
    {
        public const string SettingDraft = "draft";
        public const string SettingApproved = "approved";
        public const string SettingSuperseded = "superseded";
        public const string SettingWithdrawn = "withdrawn";
        public static readonly string[] SettingStatuses = [SettingDraft, SettingApproved, SettingSuperseded, SettingWithdrawn];

        public const int SettingReasonMin = 3;
        public const int SettingReasonMax = 500;

        /// <summary>The seven protected fleet settings of R2 spec 2.</summary>
        public const string KeyNoDefectCheck = "fleet.dvir.no_defect_check";
        public const string KeyLateMarginMinutes = "fleet.dvir.late_margin_minutes";
        public const string KeyWorkOrderMode = "fleet.dvir.work_order_mode";
        public const string KeySecondCertifierReviewFirst = "fleet.dvir.second_certifier_review_first";
        public const string KeySmallFleetException = "fleet.dvir.small_fleet_exception";
        public const string KeyHoldContactText = "fleet.dvir.hold_contact_text";
        public const string KeyRequestAutoConvert = "fleet.dvir.request_auto_convert";
        public static readonly string[] SettingKeys =
            [KeyNoDefectCheck, KeyLateMarginMinutes, KeyWorkOrderMode, KeySecondCertifierReviewFirst, KeySmallFleetException, KeyHoldContactText, KeyRequestAutoConvert];

        /// <summary>23505: one approved row per organization or site, pack, key and effective date (409).</summary>
        public const string SettingApprovedUnique = "ux_pack_site_setting_approved";

        /// <summary>23514: the approver is never the drafter (the FLT-56-AC4 floor under 409 approver_must_differ).</summary>
        public const string SettingSecondAdmin = "ck_pack_site_setting_second_admin";

        /// <summary>WW001: a non-draft row changed other than approved to superseded.</summary>
        public const string SettingFrozen = "ck_pack_site_setting_frozen";

        /// <summary>The entity type of the setting audit events (config.packsetting.*) and its retention record type.</summary>
        public const string SettingEntityType = "pack_site_setting";

        public const int AudienceRoleMax = 60;

        public const int LateReasonMax = 500;

        /// <summary>23514: a late entry carries its reason and its occurred_at.</summary>
        public const string PackRecordLate = "ck_pack_record_late";

        /// <summary>23514: a given certification reason is 3 to 2000 characters; repair_unnecessary carries one.</summary>
        public const string CertificationReason = "certification_reason_check";

        /// <summary>The request status of a request converted to a pack record (FL11).</summary>
        public const string RequestConvertedToRecord = "converted_to_record";

        /// <summary>23514: a converted_to_record request carries its record (converted_pack_record_id).</summary>
        public const string RequestConvertedRecord = "ck_work_request_converted_record";

        /// <summary>23505: one signature per pack record entry (409).</summary>
        public const string SignatureEntryUnique = "ux_record_signature_entry";

        /// <summary>23514: an entry signature is a pack_record subject with no slot_no.</summary>
        public const string SignatureEntry = "ck_record_signature_entry";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 13 R2: the M213 table and the M214 to M216 columns on existing entities (hand-written). Every M213 property maps to the snake_case column of the same name.</summary>
    internal static class HandWrittenModelRun13FleetR2
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        /// <summary>M214 on platform.notification_type, for both contexts (the generated mapping names every column explicitly).</summary>
        public static void ConfigurePlatform(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<NotificationType>(e =>
            {
                e.Property(x => x.AudienceRole).HasColumnName("audience_role").HasColumnType("text");
                e.Property(x => x.TemplateKey).HasColumnName("template_key").HasColumnType("text");
            });

        public static void Configure(ModelBuilder modelBuilder)
        {
            ConfigurePlatform(modelBuilder);

            // M213
            modelBuilder.Entity<PackSiteSetting>(e =>
            {
                e.ToTable("pack_site_setting", "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(PackSiteSetting).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.Value).HasColumnType("jsonb");
                e.Property(x => x.EffectiveFrom).HasColumnType("date");
                e.Property(x => x.DraftedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.ApprovedAt).HasColumnType("timestamptz");
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                Fk<PackSiteSetting, Site>(e, nameof(PackSiteSetting.SiteId));
                Fk<PackSiteSetting, AppUser>(e, nameof(PackSiteSetting.DraftedBy));
                Fk<PackSiteSetting, AppUser>(e, nameof(PackSiteSetting.ApprovedBy));
                Fk<PackSiteSetting, PackSiteSetting>(e, nameof(PackSiteSetting.SupersedesId));
            });

            // M215: pack_record is mapped by name by its hand-written table mapping; the column types are named here for clarity
            modelBuilder.Entity<PackRecord>(e =>
            {
                e.Property(x => x.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamptz");
                e.Property(x => x.LateEntry).HasColumnName("late_entry").HasColumnType("boolean");
                e.Property(x => x.LateReason).HasColumnName("late_reason").HasColumnType("text");
            });

            // M216: certification and record_signature are mapped by name by their hand-written table mappings; the certification reason is
            // nullable now (only repair_unnecessary carries one, certification_reason_check)
            modelBuilder.Entity<Certification>(e =>
            {
                e.Property(x => x.LinkedWorkOrderId).HasColumnName("linked_work_order_id").HasColumnType("uuid");
                e.Property(x => x.Reason).IsRequired(false);
                Fk<Certification, WorkOrder>(e, nameof(Certification.LinkedWorkOrderId));
            });
            modelBuilder.Entity<RecordSignature>(e => e.Property(x => x.EntryId).HasColumnName("entry_id").HasColumnType("uuid"));
        }
    }
}
