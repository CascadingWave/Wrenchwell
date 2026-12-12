using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// M049 additions to app.pm_cycle (Run 4 R4; forks K47, K48, K50, K53, K54). The M049 tg_a_pm_cycle_frozen rules (WW001):
    /// a completed NON-regulated cycle may go back to open only with <see cref="ReopenCount"/> + 1 and <see cref="LastReopenedAt"/>
    /// set; on a completed REGULATED cycle only <see cref="ReopenCount"/> (+ 1) and <see cref="LastReopenedAt"/> may change (the
    /// completion stands); on a completed cycle <see cref="CorrectedCompletedLocalDate"/> changes only together with
    /// <see cref="Corrections"/> growing by exactly one element (earlier elements never change, the original completed_local_date
    /// never changes); a consolidated non-regulated child may become skipped with <see cref="CancelCause"/> skipped_group and a
    /// skip reason (K53); every other final outcome, suspended_excluded included, is frozen.
    /// </summary>
    public partial class PmCycle
    {
        /// <summary>K47: the instance progress before this completion advanced it (jsonb object: last_due, next_due, hard_max, effective_due, last_completion_*, cycle_counter).</summary>
        public string? AdvanceSnapshot { get; set; }

        /// <summary>K47: reopen count (>= 0, never goes down); set together with <see cref="LastReopenedAt"/> (ck_pm_cycle_reopened).</summary>
        public int ReopenCount { get; set; }

        public DateTimeOffset? LastReopenedAt { get; set; }

        /// <summary>K48/K53: order_cancelled, retired_cancelled or retired_converted on a cancelled cycle; skipped_group on a skipped one (ck_pm_cycle_cancel_cause).</summary>
        public string? CancelCause { get; set; }

        /// <summary>K50: the corrected completion date (needs at least one <see cref="Corrections"/> element, ck_pm_cycle_corrected).</summary>
        public DateOnly? CorrectedCompletedLocalDate { get; set; }

        /// <summary>K50: jsonb array, append-only correction history (default "[]"); one element per correction.</summary>
        public string Corrections { get; set; } = "[]";

        /// <summary>
        /// M050 (K76, PMS-03 AC4): when the PM sweep first found this cycle open past its hard maximum (site-local today after
        /// hard_max_local_date). Set once: the M050 tg_a_pm_cycle_frozen refuses any change once set, and clearing it (WW001).
        /// </summary>
        public DateTimeOffset? HardMaxBreachedAt { get; set; }
    }

    /// <summary>M049 addition to app.pm_change_proposal (K61): who raised it and from which import batch.</summary>
    public partial class PmChangeProposal
    {
        /// <summary>user, service_account, system_job, operator, ai, contact, rule or import; null for rows before M049.</summary>
        public string? CreatedActorKind { get; set; }

        /// <summary>The import batch that raised this proposal (fk_pm_change_proposal_import_batch_id).</summary>
        public Guid? ImportBatchId { get; set; }
    }

    /// <summary>M049 addition to app.work_order_part_line (K60): the PM part line a line was copied from at generation.</summary>
    public partial class WorkOrderPartLine
    {
        /// <summary>Set exactly when source is "pm" (ck_work_order_part_line_pm); written at INSERT only (WW003).</summary>
        public Guid? PmPartLineId { get; set; }
    }

    /// <summary>
    /// app.pm_import_batch (M049; K61, spec 7.12): one CSV import. <see cref="State"/> previewed, then committed or failed
    /// (tg_a_pm_import_batch_state, WW001; committed and failed are final, so a second commit is refused). Committed exactly when
    /// <see cref="CommittedAt"/> and <see cref="CommittedBy"/> are set (23514). <see cref="Report"/> is a jsonb object. No file
    /// content is stored. <see cref="FileName"/> and <see cref="RowCount"/> are immutable (WW003). Never deleted (WW002).
    /// </summary>
    public partial class PmImportBatch : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>1 to 255 characters.</summary>
        public string FileName { get; set; } = default!;

        public int RowCount { get; set; }

        /// <summary>previewed (default), committed or failed.</summary>
        public string State { get; set; } = "previewed";

        /// <summary>jsonb object: the dry-run report, then the commit result.</summary>
        public string Report { get; set; } = "{}";

        public Guid? CommittedBy { get; set; }
        public DateTimeOffset? CommittedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.pm_source_cursor (M049; K57, K59): one row per organization and <see cref="Source"/> (meter or event;
    /// <see cref="Run4PmR4Values.CursorSourceUnique"/>, the upsert target). <see cref="LastPositionAt"/> and
    /// <see cref="LastPositionId"/> together; the (at, id) position never goes backwards and is never cleared (WW001).
    /// </summary>
    public partial class PmSourceCursor : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>meter or event.</summary>
        public string Source { get; set; } = default!;

        public DateTimeOffset? LastPositionAt { get; set; }

        /// <summary>A meter_reading id (meter) or an audit_event id (event); no foreign key.</summary>
        public Guid? LastPositionId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.pm_instance_meter (M049; K57, K58): the meter state of one meter trigger of one PM instance, one row per instance and
    /// trigger (<see cref="Run4PmR4Values.InstanceMeterUnique"/>). The instance and the trigger belong to <see cref="PmScheduleId"/>
    /// (composite keys). <see cref="LastReadingValue"/> and <see cref="LastReadingAt"/> together. <see cref="RatePerDay"/> is
    /// display only (the forecast is never the due test). Schedule, instance, trigger and meter are immutable (WW003).
    /// </summary>
    public partial class PmInstanceMeter : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PmScheduleId { get; set; }
        public Guid InstanceId { get; set; }
        public Guid TriggerId { get; set; }
        public Guid MeterId { get; set; }

        /// <summary>The meter epoch the baseline belongs to (>= 1).</summary>
        public int EpochNo { get; set; }

        public decimal BaselineValue { get; set; }
        public decimal NextDueValue { get; set; }
        public decimal? LastReadingValue { get; set; }
        public DateTimeOffset? LastReadingAt { get; set; }

        /// <summary>The meter_reading consumed last (backdated corrections re-evaluate from it).</summary>
        public Guid? LastReadingId { get; set; }

        public decimal? RatePerDay { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.pm_part_line (M049; K60, spec 4.2 S6, D22): a part line of a PM definition, copied onto work_order_part_line (source
    /// "pm") only at generation. <see cref="LineNo"/> unique per PM among live lines (<see cref="Run4PmR4Values.PartLineNoLiveUnique"/>).
    /// Soft delete: <see cref="RetiredAt"/> and <see cref="RetiredBy"/> together; a retired line is final (WW001). Never deleted (WW002).
    /// </summary>
    public partial class PmPartLine : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid PmScheduleId { get; set; }
        public int LineNo { get; set; }

        /// <summary>1 to 64 characters (the Run 5 catalogue code; spec name item_ref).</summary>
        public string? ItemCode { get; set; }

        /// <summary>1 to 200 characters.</summary>
        public string Description { get; set; } = default!;

        /// <summary>&gt; 0, numeric(14,3) like work_order_part_line.quantity.</summary>
        public decimal Quantity { get; set; }

        /// <summary>1 to 20 characters.</summary>
        public string Unit { get; set; } = default!;

        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>The constraint names and values of M049.</summary>
    public static class Run4PmR4Values
    {
        /// <summary>One cursor per organization and source (ON CONFLICT ON CONSTRAINT target; 23505 without it).</summary>
        public const string CursorSourceUnique = "uq_pm_source_cursor_source";

        /// <summary>One meter state per instance and trigger (23505).</summary>
        public const string InstanceMeterUnique = "uq_pm_instance_meter_trigger";

        /// <summary>The PM part line number is unique among the PM's live lines (23505).</summary>
        public const string PartLineNoLiveUnique = "ux_pm_part_line_no_live";

        /// <summary>The cancel cause matches the outcome (23514).</summary>
        public const string CycleCancelCause = "ck_pm_cycle_cancel_cause";

        /// <summary>A committed batch records who and when (23514).</summary>
        public const string ImportBatchCommitted = "ck_pm_import_batch_committed";

        /// <summary>pm_source_cursor.source values.</summary>
        public const string CursorMeter = "meter";
        public const string CursorEvent = "event";

        /// <summary>pm_import_batch.state values.</summary>
        public const string ImportPreviewed = "previewed";
        public const string ImportCommitted = "committed";
        public const string ImportFailed = "failed";

        /// <summary>pm_cycle.source of the gap rows recorded on resume (K54).</summary>
        public const string CycleSourceResume = "resume";

        /// <summary>work_order_part_line.source of a line copied from the PM at generation (K60).</summary>
        public const string PartSourcePm = "pm";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M049 tables and the M049 columns on pm_cycle, pm_change_proposal and work_order_part_line (hand-written).
    /// Runs after <see cref="HandWrittenModelRun4Pm"/> and <see cref="HandWrittenModelExecutionData"/>, whose reflection mapping
    /// already gives the partial-class properties their snake_case columns; here only types, defaults and keys are added.
    /// </summary>
    public static class HandWrittenModelRun4PmR4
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
            Table<PmImportBatch>(modelBuilder, "pm_import_batch", e =>
            {
                e.Property(x => x.Report).HasColumnType("jsonb");
                Fk<PmImportBatch, AppUser>(e, nameof(PmImportBatch.CommittedBy));
            });
            Table<PmSourceCursor>(modelBuilder, "pm_source_cursor", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.Source }).IsUnique().HasDatabaseName(Run4PmR4Values.CursorSourceUnique);
            });
            Table<PmInstanceMeter>(modelBuilder, "pm_instance_meter", e =>
            {
                e.Property(x => x.BaselineValue).HasColumnType("numeric");
                e.Property(x => x.NextDueValue).HasColumnType("numeric");
                e.Property(x => x.LastReadingValue).HasColumnType("numeric");
                e.Property(x => x.RatePerDay).HasColumnType("numeric");
                e.HasIndex(x => new { x.OrgId, x.InstanceId, x.TriggerId }).IsUnique().HasDatabaseName(Run4PmR4Values.InstanceMeterUnique);
                Fk<PmInstanceMeter, PmSchedule>(e, nameof(PmInstanceMeter.PmScheduleId));
                Fk<PmInstanceMeter, PmInstance>(e, nameof(PmInstanceMeter.InstanceId));
                Fk<PmInstanceMeter, PmTrigger>(e, nameof(PmInstanceMeter.TriggerId));
                Fk<PmInstanceMeter, Meter>(e, nameof(PmInstanceMeter.MeterId));
                Fk<PmInstanceMeter, MeterReading>(e, nameof(PmInstanceMeter.LastReadingId));
            });
            Table<PmPartLine>(modelBuilder, "pm_part_line", e =>
            {
                e.Property(x => x.Quantity).HasColumnType("numeric(14,3)");
                Fk<PmPartLine, PmSchedule>(e, nameof(PmPartLine.PmScheduleId));
                Fk<PmPartLine, AppUser>(e, nameof(PmPartLine.RetiredBy));
            });

            modelBuilder.Entity<PmCycle>(e =>
            {
                e.Property(x => x.AdvanceSnapshot).HasColumnType("jsonb");
                e.Property(x => x.Corrections).HasColumnType("jsonb");
                e.Property(x => x.HardMaxBreachedAt).HasColumnType("timestamptz"); // M050 (K76)
            });
            modelBuilder.Entity<PmSchedule>(e => Fk<PmSchedule, PmImportBatch>(e, nameof(PmSchedule.ImportBatchId)));
            modelBuilder.Entity<PmChangeProposal>(e => Fk<PmChangeProposal, PmImportBatch>(e, nameof(PmChangeProposal.ImportBatchId)));
            modelBuilder.Entity<WorkOrderPartLine>(e => Fk<WorkOrderPartLine, PmPartLine>(e, nameof(WorkOrderPartLine.PmPartLineId)));
        }
    }
}
