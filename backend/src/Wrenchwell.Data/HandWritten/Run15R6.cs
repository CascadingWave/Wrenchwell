using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>M275 (Run 15 R6, FDA-25, FDA-26, FDA-28; PD26): the additive calibration record extension. Every column is nullable or
    /// defaulted, so an existing record reads as before (kind calibration, not late). Sealed with the record at approval (WW001
    /// calibration_sealed) except <see cref="PmCycleId"/>, settable once from null in the approving transaction (unique per organization,
    /// ux_calibration_record_pm_cycle, 23505; only on an approved pass or adjusted record, ck_calibration_record_pm_cycle).
    /// <see cref="RecordKind"/>, <see cref="ProfileCode"/>, <see cref="ProfileVersion"/> and <see cref="SourceWorkOrderId"/> are
    /// immutable after insert (WW003). <see cref="OccurredAt"/> is never after the approval instant (ck_calibration_record_occurred_at).
    /// The M065 columns standard_used, standard_certificate_ref, certificate_file_id, next_due and corrects_record_id are reused (SA32).</summary>
    public partial class CalibrationRecord
    {
        /// <summary>calibration (default) or accuracy_check (ck_calibration_record_record_kind).</summary>
        public string RecordKind { get; set; } = Run15R6Values.KindCalibration;

        /// <summary>The instant the work was done (null on a record saved without it, the non-profile behaviour).</summary>
        public DateTimeOffset? OccurredAt { get; set; }

        /// <summary>Late against the WOM-42 margin; an approved late record has <see cref="LateReason"/> (ck_calibration_record_late).</summary>
        public bool LateEntry { get; set; }

        /// <summary>3 to 500 characters; only on a late record.</summary>
        public string? LateReason { get; set; }

        /// <summary>FK (org_id, id) to app.document_revision: the immutable revision of the written method.</summary>
        public Guid? ProcedureDocumentRevisionId { get; set; }

        /// <summary>1 to 300 characters: a free reference when the method lives outside the product.</summary>
        public string? ProcedureText { get; set; }

        /// <summary>FK (org_id, id) to app.asset: the reference standard (a measuring instrument; the service's 422).</summary>
        public Guid? StandardAssetId { get; set; }

        /// <summary>Stored only (the expired-standard warning is FDA-30).</summary>
        public DateOnly? StandardCertExpiry { get; set; }

        /// <summary>1 to 300 characters.</summary>
        public string? EnvironmentText { get; set; }

        /// <summary>The explicit "adjusted: yes or no" (null when not asked).</summary>
        public bool? AdjustmentMade { get; set; }

        /// <summary>3 to 500 characters; only on a correction (corrects_record_id set; ck_calibration_record_correction_reason).</summary>
        public string? CorrectionReason { get; set; }

        /// <summary>FK (org_id, id) to app.work_order: the calibration job.</summary>
        public Guid? SourceWorkOrderId { get; set; }

        /// <summary>FK (org_id, id) to app.pm_cycle: the cycle this approved record completed (set once).</summary>
        public Guid? PmCycleId { get; set; }

        /// <summary>The calibration profile applied at first save (1 to 120 characters; with <see cref="ProfileVersion"/>, both or neither).</summary>
        public string? ProfileCode { get; set; }

        /// <summary>The content version of the profile (1 to 40 characters).</summary>
        public string? ProfileVersion { get; set; }
    }

    /// <summary>M276 (Run 15 R6, FDA-26, FDA-27): the tolerance mode of a point and the calculation runs that judged it. A null
    /// <see cref="ToleranceMode"/> is the M065 plus and minus point (judged as before, every new column null). A mode row has
    /// <see cref="ToleranceInput"/>, <see cref="FoundLimit"/> and <see cref="FoundRunId"/>, <see cref="SpanValue"/> exactly for
    /// percent_of_span, and the as-left, <see cref="LeftRunId"/> and <see cref="LeftLimit"/> together (ck_calibration_point_mode_columns);
    /// its limits equal the definition (ck_calibration_point_limit_definition), its flags the exact comparison
    /// (ck_calibration_point_run_limits) and tolerance_plus / tolerance_minus hold <see cref="FoundLimit"/> rounded half away to 6
    /// decimals (ck_calibration_point_display_copy). All 23514 on a mismatch.</summary>
    public partial class CalibrationPoint
    {
        /// <summary>absolute, percent_of_reading or percent_of_span (null = the plus and minus point).</summary>
        public string? ToleranceMode { get; set; }

        /// <summary>numeric(18,6): absolute in the point's unit, or a percentage (at most 100, at most 4 decimals).</summary>
        public decimal? ToleranceInput { get; set; }

        /// <summary>numeric(18,6), greater than 0.</summary>
        public decimal? SpanValue { get; set; }

        /// <summary>numeric(24,12): the exact limit the found run computed.</summary>
        public decimal? FoundLimit { get; set; }

        /// <summary>numeric(24,12): the exact limit the left run computed.</summary>
        public decimal? LeftLimit { get; set; }

        /// <summary>FK (org_id, id) to app.calc_run (append-only).</summary>
        public Guid? FoundRunId { get; set; }

        /// <summary>FK (org_id, id) to app.calc_run (append-only).</summary>
        public Guid? LeftRunId { get; set; }
    }

    /// <summary>M277 (Run 15 R6, FDA-28): the machine reason of an out-of-service episode (out_of_calibration; at_vendor for R7), the key
    /// form ^[a-z][a-z0-9_]{0,39}$ and only on a row moving the asset to out_of_service (ck_asset_status_event_reason_key, 23514). The
    /// row is append-only (tg_reject_update) and the key is in tg_immutable_keys.</summary>
    public partial class AssetStatusEvent
    {
        public string? ReasonKey { get; set; }
    }

    /// <summary>M278 (Run 15 R6, FDA-25; R6-RC3): calibration or accuracy_check: the PM completes from the approved calibration record of
    /// that kind (null = completes as today; ck_pm_schedule_completes_calibration_kind, 23514).</summary>
    public partial class PmSchedule
    {
        public string? CompletesCalibrationKind { get; set; }
    }

    /// <summary>Values and constraint names of M275 to M278 the services read.</summary>
    public static class Run15R6Values
    {
        public const string KindCalibration = "calibration";
        public const string KindAccuracyCheck = "accuracy_check";

        public const string ModeAbsolute = "absolute";
        public const string ModePercentOfReading = "percent_of_reading";
        public const string ModePercentOfSpan = "percent_of_span";

        /// <summary>asset_status_event.source of an episode set by an out-of-tolerance calibration approval.</summary>
        public const string StatusSourceCalibration = "calibration";

        public const string ReasonKeyOutOfCalibration = "out_of_calibration";
        public const string ReasonKeyAtVendor = "at_vendor";

        public const string RecordPmCycleUnique = "ux_calibration_record_pm_cycle";
        public const string RecordKindCheck = "ck_calibration_record_record_kind";
        public const string RecordOccurredAtCheck = "ck_calibration_record_occurred_at";
        public const string RecordLateCheck = "ck_calibration_record_late";
        public const string RecordCorrectionReasonCheck = "ck_calibration_record_correction_reason";
        public const string RecordPmCycleCheck = "ck_calibration_record_pm_cycle";
        public const string RecordProfileCheck = "ck_calibration_record_profile";
        public const string PointModeColumnsCheck = "ck_calibration_point_mode_columns";
        public const string PointLimitDefinitionCheck = "ck_calibration_point_limit_definition";
        public const string PointRunLimitsCheck = "ck_calibration_point_run_limits";
        public const string PointDisplayCopyCheck = "ck_calibration_point_display_copy";
        public const string PointToleranceInputCheck = "ck_calibration_point_tolerance_input";
        public const string StatusEventReasonKeyCheck = "ck_asset_status_event_reason_key";
        public const string PmCompletesCalibrationKindCheck = "ck_pm_schedule_completes_calibration_kind";
    }

    internal static class HandWrittenModelRun15R6
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            // the Run 5 R4 table mapping maps every CalibrationRecord / CalibrationPoint property by its snake_case name; types, keys and
            // indexes are stated here
            modelBuilder.Entity<CalibrationRecord>(e =>
            {
                e.Property(x => x.RecordKind).HasColumnName("record_kind").HasColumnType("text"); // DB default calibration; the CLR initializer sends it explicitly
                e.Property(x => x.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamptz");
                e.Property(x => x.LateEntry).HasColumnName("late_entry").HasColumnType("boolean");
                e.Property(x => x.LateReason).HasColumnName("late_reason").HasColumnType("text");
                e.Property(x => x.ProcedureDocumentRevisionId).HasColumnName("procedure_document_revision_id");
                e.Property(x => x.ProcedureText).HasColumnName("procedure_text").HasColumnType("text");
                e.Property(x => x.StandardAssetId).HasColumnName("standard_asset_id");
                e.Property(x => x.StandardCertExpiry).HasColumnName("standard_cert_expiry").HasColumnType("date");
                e.Property(x => x.EnvironmentText).HasColumnName("environment_text").HasColumnType("text");
                e.Property(x => x.AdjustmentMade).HasColumnName("adjustment_made").HasColumnType("boolean");
                e.Property(x => x.CorrectionReason).HasColumnName("correction_reason").HasColumnType("text");
                e.Property(x => x.SourceWorkOrderId).HasColumnName("source_work_order_id");
                e.Property(x => x.PmCycleId).HasColumnName("pm_cycle_id");
                e.Property(x => x.ProfileCode).HasColumnName("profile_code").HasColumnType("text");
                e.Property(x => x.ProfileVersion).HasColumnName("profile_version").HasColumnType("text");
                e.HasOne<DocumentRevision>().WithMany().HasForeignKey(x => new { x.OrgId, x.ProcedureDocumentRevisionId })
                    .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<Asset>().WithMany().HasForeignKey(x => new { x.OrgId, x.StandardAssetId })
                    .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<WorkOrder>().WithMany().HasForeignKey(x => new { x.OrgId, x.SourceWorkOrderId })
                    .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<PmCycle>().WithMany().HasForeignKey(x => new { x.OrgId, x.PmCycleId })
                    .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasIndex(x => new { x.OrgId, x.PmCycleId }).IsUnique().HasDatabaseName(Run15R6Values.RecordPmCycleUnique).HasFilter("pm_cycle_id IS NOT NULL");
            });
            modelBuilder.Entity<CalibrationPoint>(e =>
            {
                e.Property(x => x.ToleranceMode).HasColumnName("tolerance_mode").HasColumnType("text");
                e.Property(x => x.ToleranceInput).HasColumnName("tolerance_input").HasColumnType("numeric(18,6)");
                e.Property(x => x.SpanValue).HasColumnName("span_value").HasColumnType("numeric(18,6)");
                e.Property(x => x.FoundLimit).HasColumnName("found_limit").HasColumnType("numeric(24,12)");
                e.Property(x => x.LeftLimit).HasColumnName("left_limit").HasColumnType("numeric(24,12)");
                e.Property(x => x.FoundRunId).HasColumnName("found_run_id");
                e.Property(x => x.LeftRunId).HasColumnName("left_run_id");
                e.HasOne<CalcRun>().WithMany().HasForeignKey(x => new { x.OrgId, x.FoundRunId })
                    .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<CalcRun>().WithMany().HasForeignKey(x => new { x.OrgId, x.LeftRunId })
                    .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<AssetStatusEvent>(e => e.Property(x => x.ReasonKey).HasColumnName("reason_key").HasColumnType("text"));
            modelBuilder.Entity<PmSchedule>(e => e.Property(x => x.CompletesCalibrationKind).HasColumnName("completes_calibration_kind").HasColumnType("text"));
        }
    }
}
