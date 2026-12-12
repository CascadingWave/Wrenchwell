using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>M281 (Run 15 R7, FDA-36; R7-RC13): a task of this template is completed by the signed review record that names it
    /// (FoodReviewCompletion), never by the generic complete. Default false (the built behaviour); written by the pack review loader from
    /// the content key complete_by_record. Not an immutable key (the renews_on_complete precedent); a retired template is frozen whole row
    /// (tg_review_task_template_guard, WW001).</summary>
    public partial class ReviewTaskTemplate
    {
        public bool CompleteByRecord { get; set; }
    }

    /// <summary>M281 (Run 15 R7, FDA-32; SA32): the external VENDOR calibration certificate (date and expiry). Distinct from
    /// <see cref="StandardCertExpiry"/> (R6, the certificate of the reference standard used) and from the M065 standard_certificate_ref /
    /// certificate_file_id (reference and file). Both nullable; the expiry is never before the date when both are set
    /// (ck_calibration_record_certificate_dates, 23514); written while a draft and sealed at approval (WW001 calibration_sealed).</summary>
    public partial class CalibrationRecord
    {
        public DateOnly? CertificateDate { get; set; }

        public DateOnly? CertificateExpiry { get; set; }
    }

    /// <summary>Values and constraint names of M279 to M281 the services read.</summary>
    public static class Run15R7Values
    {
        /// <summary>app.pack_record_link link kinds added by M279 (pack_record_link_link_kind_check). <see cref="Run12SafetyValues.LinkKinds"/>
        /// is the route's accepted list; adding these two to it (with the target check) is the service's change.</summary>
        public const string LinkCalibrationRecord = "calibration_record";
        public const string LinkWorkOrderStep = "work_order_step";

        /// <summary>The review subject kind added by M280 (ck_review_task_template_subject_kinds, review_task_subject_kind_check);
        /// ReviewSubjectKinds (Work.Contracts) mirrors it.</summary>
        public const string ReviewSubjectCalibrationRecord = "calibration_record";

        public const string LinkKindCheck = "pack_record_link_link_kind_check";
        public const string TemplateSubjectKindsCheck = "ck_review_task_template_subject_kinds";
        public const string TaskSubjectKindCheck = "review_task_subject_kind_check";
        public const string RecordCertificateDatesCheck = "ck_calibration_record_certificate_dates";
    }

    internal static class HandWrittenModelRun15R7
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ReviewTaskTemplate>(e => e.Property(x => x.CompleteByRecord).HasColumnName("complete_by_record").HasColumnType("boolean"));
            modelBuilder.Entity<CalibrationRecord>(e =>
            {
                e.Property(x => x.CertificateDate).HasColumnName("certificate_date").HasColumnType("date");
                e.Property(x => x.CertificateExpiry).HasColumnName("certificate_expiry").HasColumnType("date");
            });
        }
    }
}
