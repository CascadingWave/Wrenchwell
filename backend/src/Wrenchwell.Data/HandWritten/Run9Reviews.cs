using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    // Run 9 R1b, M086 (PEN-10 review tasks; fork K509) and M087 (PEN-07 calculated checklist step, PEN-12 keep-running PM; fork K501). The
    // two review tables are new; the M087 columns are partial halves of their existing entities. No regulatory number is a literal here.

    /// <summary>
    /// app.review_task_template (M086, PEN-10): a review a pack's content or an administrator defines: the role whose holders at a site do
    /// the review, the clock template code of its due clock, the subject kinds it applies to, batch, signature and justification settings and
    /// an optional event that creates tasks. active &gt; retired, then frozen (WW001). Never deleted.
    /// </summary>
    public partial class ReviewTaskTemplate : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Code { get; set; } = default!;
        public string Name { get; set; } = default!;
        public int Version { get; set; } = 1;

        /// <summary>Run 12 R3 (M123): null for a pack template that names a role template instead (<see cref="AssigneeRoleTemplate"/>).</summary>
        public Guid? AssigneeRoleId { get; set; }
        public string ClockTemplateCode { get; set; } = default!;
        public string[] SubjectKinds { get; set; } = [];
        public bool BatchAllowed { get; set; }
        public bool SignatureRequired { get; set; }
        public int JustificationMinLength { get; set; }
        public string? CreateOnEventCode { get; set; }
        public string? PackCode { get; set; }

        /// <summary>active or retired.</summary>
        public string Status { get; set; } = "active";

        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetireReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.review_task (M086, PEN-10): one review of one subject (or one batch) at a site for the template's role, with its due clock (a deadline
    /// clock with subject_kind review_task). open &gt; done | cancelled, then frozen (WW001). One open task per template and subject
    /// (<see cref="Run9ReviewValues.OpenSubjectUnique"/>); an event-created task once per template and event (<see cref="Run9ReviewValues.SourceEventUnique"/>).
    /// <see cref="BatchItems"/> is a JSON array of record references. Never deleted.
    /// </summary>
    public partial class ReviewTask : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }
        public Guid TemplateId { get; set; }

        /// <summary>work_order, calc_run, asset, location, pack_record or batch.</summary>
        public string SubjectKind { get; set; } = default!;

        public Guid? SubjectId { get; set; }
        public string? BatchRef { get; set; }
        public string? BatchItems { get; set; }
        public string? SourceEventRef { get; set; }
        /// <summary>Run 12 R1d (M116, F511): the role a task is assigned to; null for a per-person task (assignee_user_id), exactly one of the two.</summary>
        public Guid? AssigneeRoleId { get; set; }
        public Guid? ClaimedBy { get; set; }
        public DateTimeOffset? ClaimedAt { get; set; }

        /// <summary>open, done or cancelled.</summary>
        public string State { get; set; } = "open";

        public Guid? ClockId { get; set; }
        public string? Outcome { get; set; }
        public Guid? CompletedBy { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public string? CancelReason { get; set; }

        /// <summary>The record signature of a signed review (R2, PEN-13); always null in R1 (signature_required templates are refused).</summary>
        public Guid? RecordSignatureId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>M087 columns of app.checklist_template_step (PEN-07 calculated step; new draft versions only, the published ones stay frozen).</summary>
    public partial class ChecklistTemplateStep
    {
        public string? CalculationName { get; set; }
        public int? CalculationVersion { get; set; }
        public string? ParameterSetCode { get; set; }

        /// <summary>jsonb object: calculation input name to "step:&lt;sequence&gt;" of the same version, or a constant string.</summary>
        public string? InputMap { get; set; }

        public string? ResultName { get; set; }
        public string? PassResultName { get; set; }
    }

    /// <summary>M087 column of app.work_order_step (PEN-07): the calculation run whose result a calculated step shows.</summary>
    public partial class WorkOrderStep
    {
        public Guid? CalculationRunId { get; set; }
    }

    /// <summary>M087 column of app.pm_schedule (PEN-12): a non-regulated PM keeps running while its asset is out of service (ck_pm_schedule_keep_running).</summary>
    public partial class PmSchedule
    {
        public bool KeepRunningWhenOutOfService { get; set; }
    }

    /// <summary>The M086 / M087 constraint and index names the services translate into problem codes.</summary>
    public static class Run9ReviewValues
    {
        public const string OpenSubjectUnique = "ux_review_task_open_subject";
        public const string SourceEventUnique = "ux_review_task_source_event";
        public const string TemplateCodeUnique = "uq_review_task_template_code";
        public const string KeepRunningCheck = "ck_pm_schedule_keep_running";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M086 tables and the M087 columns (hand-written). Every property maps to the snake_case column of the same name.</summary>
    public static class HandWrittenModelRun9Reviews
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Table<T>(ModelBuilder modelBuilder, string table, Action<EntityTypeBuilder<T>>? extra = null)
            where T : class, ITenantOwned, IVersioned, IAuditColumns
        {
            modelBuilder.Entity<T>(e =>
            {
                e.ToTable(table, "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(T).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                extra?.Invoke(e);
            });
        }

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            Table<ReviewTaskTemplate>(modelBuilder, "review_task_template", e =>
            {
                e.Property(x => x.SubjectKinds).HasColumnType("text[]");
                e.HasIndex(x => new { x.OrgId, x.Code }).IsUnique().HasDatabaseName(Run9ReviewValues.TemplateCodeUnique);
                Fk<ReviewTaskTemplate, Role>(e, nameof(ReviewTaskTemplate.AssigneeRoleId));
                Fk<ReviewTaskTemplate, AppUser>(e, nameof(ReviewTaskTemplate.RetiredBy));
            });
            Table<ReviewTask>(modelBuilder, "review_task", e =>
            {
                e.Property(x => x.BatchItems).HasColumnType("jsonb");
                e.HasIndex(x => new { x.OrgId, x.TemplateId, x.SubjectKind, x.SubjectId }).IsUnique().HasFilter("state = 'open' AND subject_id IS NOT NULL")
                    .HasDatabaseName(Run9ReviewValues.OpenSubjectUnique);
                e.HasIndex(x => new { x.OrgId, x.TemplateId, x.SourceEventRef }).IsUnique().HasFilter("source_event_ref IS NOT NULL").HasDatabaseName(Run9ReviewValues.SourceEventUnique);
                Fk<ReviewTask, Site>(e, nameof(ReviewTask.SiteId));
                Fk<ReviewTask, ReviewTaskTemplate>(e, nameof(ReviewTask.TemplateId));
                Fk<ReviewTask, Role>(e, nameof(ReviewTask.AssigneeRoleId));
                Fk<ReviewTask, AppUser>(e, nameof(ReviewTask.ClaimedBy));
                Fk<ReviewTask, AppUser>(e, nameof(ReviewTask.CompletedBy));
                Fk<ReviewTask, WorkOrderClock>(e, nameof(ReviewTask.ClockId));
            });
            modelBuilder.Entity<ChecklistTemplateStep>(e =>
            {
                e.Property(x => x.CalculationName).HasColumnName("calculation_name").HasColumnType("text");
                e.Property(x => x.CalculationVersion).HasColumnName("calculation_version").HasColumnType("integer");
                e.Property(x => x.ParameterSetCode).HasColumnName("parameter_set_code").HasColumnType("text");
                e.Property(x => x.InputMap).HasColumnName("input_map").HasColumnType("jsonb");
                e.Property(x => x.ResultName).HasColumnName("result_name").HasColumnType("text");
                e.Property(x => x.PassResultName).HasColumnName("pass_result_name").HasColumnType("text");
            });
            modelBuilder.Entity<WorkOrderStep>(e =>
            {
                e.Property(x => x.CalculationRunId).HasColumnName("calculation_run_id").HasColumnType("uuid");
                e.HasOne<CalcRun>().WithMany().HasForeignKey(x => new { x.OrgId, x.CalculationRunId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<PmSchedule>(e => e.Property(x => x.KeepRunningWhenOutOfService).HasColumnName("keep_running_when_out_of_service").HasColumnType("boolean"));
        }
    }
}
