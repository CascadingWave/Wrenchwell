namespace Wrenchwell.Data.Entities
{
    /// <summary>M236 (REF-38, RR11): the write-once source key of a pack record (for example exceedance:&lt;appliance asset id&gt;:&lt;root run id&gt;).
    /// Unique per organization and record type among keyed rows (<see cref="Run14RefrigerantR4Values.SourceRefUnique"/>); written at insert and
    /// never changed (tg_immutable_source_ref, WW003).</summary>
    public partial class PackRecord
    {
        /// <summary>1 to 200 characters, no whitespace; null for a record not keyed by a source.</summary>
        public string? SourceRef { get; set; }
    }

    /// <summary>M237 (REF-36, REF-39, REF-40, REF-46): the R4 columns of app.work_order_clock (tg_a_work_order_clock_r4_guard, WW003).
    /// second_input_local_date is NOT here: it is the M046 column <see cref="WorkOrderClock.SecondInputLocalDate"/>.</summary>
    public partial class WorkOrderClock
    {
        /// <summary>null (normal length) or <see cref="Run14RefrigerantR4Values.VariantIndustrialProcessShutdown"/>; deadline clocks only; never changes on a terminal clock.</summary>
        public string? Variant { get; set; }

        /// <summary>Created from a confirm task (case b) or started beyond the admin margin; written at insert, never changes.</summary>
        public bool LateDiscovered { get; set; }

        /// <summary><see cref="Run14RefrigerantR4Values.ClosedReasonKinds"/>; only on a closed clock; written once.</summary>
        public string? ClosedReasonKind { get; set; }

        /// <summary>The case (c) flag; the database clock when set (the guard stamps now()); cleared by a keep decision; deadline clocks only.</summary>
        public DateTimeOffset? StartRecordReviewSince { get; set; }
    }

    /// <summary>M238 (REF-40, REF-46): the cap in days of the shutdown variant (content); only with <see cref="ClockTemplateVersion.VariantLength"/>. Frozen with the version.</summary>
    public partial class ClockTemplateVersion
    {
        public int? VariantCapDays { get; set; }
    }

    /// <summary>M239 (REF-46, RR16): the recorded path. A recorded row (<see cref="Run14RefrigerantR4Values.ExtensionRecorded"/>) has
    /// <see cref="SourcePackRecordId"/> and <see cref="SubmittedOn"/>, no approver and no decision reason; its requested_at and decided_at are
    /// the database clock (stamp trigger); it is final at insert (the M046 frozen trigger).</summary>
    public partial class WorkOrderClockExtension
    {
        /// <summary>The extension request pack record whose submission moved the due.</summary>
        public Guid? SourcePackRecordId { get; set; }

        /// <summary>The customer-entered submission date.</summary>
        public DateOnly? SubmittedOn { get; set; }

        /// <summary>The request window clock the submission was judged against (another clock).</summary>
        public Guid? RequestClockId { get; set; }

        /// <summary>The cap the new due was checked against (new due not after it).</summary>
        public DateOnly? CapLocalDate { get; set; }
    }

    /// <summary>M240 (REF-36, REF-40, REF-46, RC14): what was corrected and why (the idempotent cause). A correction is always a person's act:
    /// <see cref="WorkOrderClockCorrection.CorrectedBy"/> stays required (no system actor; the restatement job opens a review task instead).</summary>
    public partial class WorkOrderClockCorrection
    {
        /// <summary><see cref="Run14RefrigerantR4Values.CorrectionKinds"/>; default start (the as-built correction).</summary>
        public string Kind { get; set; } = Run14RefrigerantR4Values.CorrectionStart;

        /// <summary>For example restatement:&lt;row id&gt;; unique per clock (<see cref="Run14RefrigerantR4Values.CorrectionCauseUnique"/>).</summary>
        public string? Cause { get; set; }

        /// <summary>Variant corrections only.</summary>
        public string? OldVariant { get; set; }

        /// <summary>Variant corrections only (null = back to the normal length).</summary>
        public string? NewVariant { get; set; }

        /// <summary>Second-input corrections only.</summary>
        public DateOnly? OldSecondInputLocalDate { get; set; }

        /// <summary>Required on a second-input correction, only there.</summary>
        public DateOnly? NewSecondInputLocalDate { get; set; }
    }

    /// <summary>M241 (REF-41, RR15): the pack identity of a provisioned work order type setting; both or neither; written at insert, never changes.</summary>
    public partial class WorkOrderTypeSetting
    {
        public string? PackCode { get; set; }

        public string? PackItemCode { get; set; }
    }

    /// <summary>M241 (REF-41, RR15): the pack identity of a provisioned work order template; both or neither; unique among ACTIVE templates (a
    /// changed definition retires the old template and creates a new one with the same code); written at insert, never changes.</summary>
    public partial class WorkOrderTemplate
    {
        public string? PackCode { get; set; }

        public string? PackItemCode { get; set; }
    }

    /// <summary>Values and constraint names of M236 to M241 the services read.</summary>
    public static class Run14RefrigerantR4Values
    {
        public const string VariantIndustrialProcessShutdown = "industrial_process_shutdown";
        public static readonly string[] Variants = [VariantIndustrialProcessShutdown];

        public const string ClosedNotApplicableStartCorrected = "not_applicable_start_corrected";
        public const string ClosedManual = "manual";
        public static readonly string[] ClosedReasonKinds = [ClosedNotApplicableStartCorrected, ClosedManual];

        public const string ExtensionRecorded = "recorded";

        public const string CorrectionStart = "start";
        public const string CorrectionVariant = "variant";
        public const string CorrectionStartRecord = "start_record";
        public const string CorrectionSecondInput = "second_input";
        public static readonly string[] CorrectionKinds = [CorrectionStart, CorrectionVariant, CorrectionStartRecord, CorrectionSecondInput];

        /// <summary>23505: a pack record with this source key and record type exists in the organization (return the winner).</summary>
        public const string SourceRefUnique = "ux_pack_record_source_ref";

        /// <summary>23505: this cause was already applied to the clock (idempotent restatement apply).</summary>
        public const string CorrectionCauseUnique = "ux_work_order_clock_correction_cause";

        /// <summary>23505: a work order type setting of this pack item exists.</summary>
        public const string TypeSettingPackItemUnique = "ux_work_order_type_setting_pack_item";

        /// <summary>23505: an active work order template of this pack item exists.</summary>
        public const string TemplatePackItemUnique = "ux_work_order_template_pack_item";

        /// <summary>WW003: late_discovered or closed_reason_kind changed, or the variant or review flag of a terminal clock changed.</summary>
        public const string ClockR4Guard = "ck_work_order_clock_r4_guard";

        /// <summary>23514: a variant on a non-deadline clock or an unknown variant.</summary>
        public const string ClockVariantCheck = "ck_work_order_clock_variant";

        /// <summary>23514: a closed reason kind on a clock that is not closed, or an unknown kind.</summary>
        public const string ClockClosedReasonKindCheck = "ck_work_order_clock_closed_reason_kind";

        /// <summary>23514: a variant cap without a variant length, or not greater than 0.</summary>
        public const string VariantCapDaysCheck = "ck_clock_template_version_variant_cap_days";

        /// <summary>23514: a recorded extension without its source record or submission date, with an approver, past its cap, or new columns on another status.</summary>
        public const string ExtensionRecordedCheck = "ck_work_order_clock_extension_recorded";

        /// <summary>23514: variant columns on another kind, or a variant correction that changes nothing.</summary>
        public const string CorrectionVariantCheck = "ck_work_order_clock_correction_variant";

        /// <summary>23514: a second-input correction without its new date, or second-input dates on another kind.</summary>
        public const string CorrectionSecondInputCheck = "ck_work_order_clock_correction_second_input";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore;
    using Wrenchwell.Data.Entities;

    /// <summary>Run 14 R4: the M236 to M241 columns on existing tables (hand-written; no new table in R4). Every property maps to the
    /// snake_case column of the same name.</summary>
    internal static class HandWrittenModelRun14RefrigerantR4
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            // M236
            modelBuilder.Entity<PackRecord>(e =>
            {
                e.Property(x => x.SourceRef).HasColumnName("source_ref").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.RecordTypeId, x.SourceRef }).IsUnique().HasDatabaseName(Run14RefrigerantR4Values.SourceRefUnique).HasFilter("source_ref IS NOT NULL");
            });

            // M237
            modelBuilder.Entity<WorkOrderClock>(e =>
            {
                e.Property(x => x.Variant).HasColumnName("variant").HasColumnType("text");
                e.Property(x => x.LateDiscovered).HasColumnName("late_discovered").HasColumnType("boolean"); // the CLR default false is the database default
                e.Property(x => x.ClosedReasonKind).HasColumnName("closed_reason_kind").HasColumnType("text");
                e.Property(x => x.StartRecordReviewSince).HasColumnName("start_record_review_since").HasColumnType("timestamptz");
            });

            // M238
            modelBuilder.Entity<ClockTemplateVersion>(e => e.Property(x => x.VariantCapDays).HasColumnName("variant_cap_days").HasColumnType("integer"));

            // M239
            modelBuilder.Entity<WorkOrderClockExtension>(e =>
            {
                e.Property(x => x.SourcePackRecordId).HasColumnName("source_pack_record_id").HasColumnType("uuid");
                e.Property(x => x.SubmittedOn).HasColumnName("submitted_on").HasColumnType("date");
                e.Property(x => x.RequestClockId).HasColumnName("request_clock_id").HasColumnType("uuid");
                e.Property(x => x.CapLocalDate).HasColumnName("cap_local_date").HasColumnType("date");
                e.HasOne<PackRecord>().WithMany().HasForeignKey(x => new { x.OrgId, x.SourcePackRecordId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<WorkOrderClock>().WithMany().HasForeignKey(x => new { x.OrgId, x.RequestClockId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });

            // M240
            modelBuilder.Entity<WorkOrderClockCorrection>(e =>
            {
                e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
                e.Property(x => x.Cause).HasColumnName("cause").HasColumnType("text");
                e.Property(x => x.OldVariant).HasColumnName("old_variant").HasColumnType("text");
                e.Property(x => x.NewVariant).HasColumnName("new_variant").HasColumnType("text");
                e.Property(x => x.OldSecondInputLocalDate).HasColumnName("old_second_input_local_date").HasColumnType("date");
                e.Property(x => x.NewSecondInputLocalDate).HasColumnName("new_second_input_local_date").HasColumnType("date");
                e.HasIndex(x => new { x.OrgId, x.ClockId, x.Cause }).IsUnique().HasDatabaseName(Run14RefrigerantR4Values.CorrectionCauseUnique).HasFilter("cause IS NOT NULL");
            });

            // M241
            modelBuilder.Entity<WorkOrderTypeSetting>(e =>
            {
                e.Property(x => x.PackCode).HasColumnName("pack_code").HasColumnType("text");
                e.Property(x => x.PackItemCode).HasColumnName("pack_item_code").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.PackCode, x.PackItemCode }).IsUnique().HasDatabaseName(Run14RefrigerantR4Values.TypeSettingPackItemUnique).HasFilter("pack_item_code IS NOT NULL");
            });
            modelBuilder.Entity<WorkOrderTemplate>(e =>
            {
                e.Property(x => x.PackCode).HasColumnName("pack_code").HasColumnType("text");
                e.Property(x => x.PackItemCode).HasColumnName("pack_item_code").HasColumnType("text");
                e.HasIndex(x => new { x.OrgId, x.PackCode, x.PackItemCode }).IsUnique().HasDatabaseName(Run14RefrigerantR4Values.TemplatePackItemUnique)
                    .HasFilter("pack_item_code IS NOT NULL AND status = 'active'");
            });
        }
    }
}
