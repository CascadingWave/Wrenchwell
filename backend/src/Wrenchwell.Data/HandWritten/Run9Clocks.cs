using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    // Run 9 R1b, M085 (PEN-02 to PEN-05, PEN-07, PEN-09; Addendum D4, D5; forks K502 to K504): the clock engine hooks. The columns added to
    // the Run 4 clock tables are partial halves of their entities; the three new tables are below. No clock length, lead or limit is a
    // literal here: they are template or rule data.

    /// <summary>M085 columns of app.work_order_clock (hour clocks, minimum wait, pauses, subject clocks, late entries, event chains).</summary>
    public partial class WorkOrderClock
    {
        /// <summary>work_order (default), calc_run, review_task, asset or location; a work-order clock names its order, any other its subject and site.</summary>
        public string SubjectKind { get; set; } = "work_order";

        public Guid? SubjectId { get; set; }

        /// <summary>K502: the site of a clock without a work order (work-order clocks keep reading the order's site).</summary>
        public Guid? SiteId { get; set; }

        /// <summary>PEN-02: the due instant of an hour clock (due_local_date keeps its site-local date, K504).</summary>
        public DateTimeOffset? DueAt { get; set; }

        /// <summary>PEN-03: the earliest close instant of a clock with a minimum wait (with <see cref="EarlyCloseMode"/>).</summary>
        public DateTimeOffset? EarliestCloseAt { get; set; }

        /// <summary>block or reason.</summary>
        public string? EarlyCloseMode { get; set; }

        public int? LastWarnedHours { get; set; }
        public int? LastEscalatedHours { get; set; }

        /// <summary>PEN-04: the days spent paused (sum of the ended pauses).</summary>
        public int PausedTotalDays { get; set; }

        /// <summary>PEN-07: the calculation run whose event started the clock.</summary>
        public Guid? SourceRunId { get; set; }

        /// <summary>SAF-K1-24: started more than clocks.engine late_entry_minutes before it was recorded.</summary>
        public bool LateEntry { get; set; }

        /// <summary>PEN-07 loop guard: the chain depth of the event that started the clock.</summary>
        public short ChainDepth { get; set; }
    }

    /// <summary>M085 columns of app.clock_template (PEN-07).</summary>
    public partial class ClockTemplate
    {
        /// <summary>jsonb object: payload keys the start event must equal (null = every event of the code).</summary>
        public string? StartEventFilter { get; set; }

        /// <summary>earliest_wins (default) or each_event.</summary>
        public string RepeatEventPolicy { get; set; } = "earliest_wins";
    }

    /// <summary>M085 columns of app.clock_template_version (PEN-02 to PEN-04); frozen once published like the Run 4 columns.</summary>
    public partial class ClockTemplateVersion
    {
        public int[] WarnLeadHours { get; set; } = [];
        public int[] EscalationHours { get; set; } = [];
        public bool PauseAllowed { get; set; }
        public bool PauseReasonRequired { get; set; } = true;
        public string? PauseEventCode { get; set; }
        public string? ResumeEventCode { get; set; }
        public bool PauseExtendsCap { get; set; }
        public int? MinWaitLength { get; set; }

        /// <summary>hours or days (all three minimum-wait fields or none).</summary>
        public string? MinWaitUnit { get; set; }

        /// <summary>block or reason.</summary>
        public string? EarlyClose { get; set; }
    }

    /// <summary>M085 columns of app.work_order_clock_extension (hour clocks).</summary>
    public partial class WorkOrderClockExtension
    {
        public DateTimeOffset? PreviousDueAt { get; set; }
        public DateTimeOffset? NewDueAt { get; set; }
    }

    /// <summary>M085 columns of app.work_order_clock_correction (hour clocks).</summary>
    public partial class WorkOrderClockCorrection
    {
        public DateTimeOffset? OldDueAt { get; set; }
        public DateTimeOffset? NewDueAt { get; set; }
    }

    /// <summary>
    /// app.work_order_clock_pause (M085, PEN-04): one pause of a deadline clock. Exactly one update ends it (resume or close: end kind,
    /// time, actor, the shift and the due after); an ended pause never changes again (WW001). One open pause per clock
    /// (<see cref="Run9ClockValues.OpenPauseUnique"/>). Never deleted.
    /// </summary>
    public partial class WorkOrderClockPause : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid ClockId { get; set; }

        /// <summary>user or event.</summary>
        public string PauseKind { get; set; } = default!;

        public string? PauseEventRef { get; set; }
        public string? Reason { get; set; }
        public Guid PausedBy { get; set; }

        /// <summary>user or system_job.</summary>
        public string PausedByKind { get; set; } = default!;

        public DateTimeOffset PausedAt { get; set; }
        public Guid? ResumedBy { get; set; }
        public string? ResumedByKind { get; set; }
        public DateTimeOffset? ResumedAt { get; set; }
        public string? ResumeEventRef { get; set; }

        /// <summary>resume or closed.</summary>
        public string? EndKind { get; set; }

        public int? DaysShifted { get; set; }
        public DateOnly? DueBefore { get; set; }
        public DateOnly? DueAfter { get; set; }
        public DateTimeOffset? DueAtBefore { get; set; }
        public DateTimeOffset? DueAtAfter { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_clock_version_change (M085, PEN-05, D5): a proposed move of an open clock to another version of its template.
    /// proposed &gt; approved | rejected | withdrawn, once (WW001); the decider is never the proposer (row CHECK); one open proposal per
    /// clock (<see cref="Run9ClockValues.OpenVersionChangeUnique"/>). Never deleted.
    /// </summary>
    public partial class WorkOrderClockVersionChange : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid ClockId { get; set; }
        public Guid FromVersionId { get; set; }
        public Guid ToVersionId { get; set; }
        public Guid ProposedBy { get; set; }
        public DateTimeOffset ProposedAt { get; set; }
        public string Reason { get; set; } = default!;
        public DateOnly DueBefore { get; set; }
        public DateOnly DueAfter { get; set; }
        public DateTimeOffset? DueAtBefore { get; set; }
        public DateTimeOffset? DueAtAfter { get; set; }
        public bool Shortens { get; set; }
        public string State { get; set; } = "proposed";
        public Guid? DecidedBy { get; set; }
        public DateTimeOffset? DecidedAt { get; set; }
        public string? DecisionNote { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>app.clock_event_cursor (M085, PEN-07; operational scratch): the clock event starter's read position, one per organization and source.</summary>
    public partial class ClockEventCursor : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>audit.</summary>
        public string Source { get; set; } = "audit";

        public DateTimeOffset? LastOccurredAt { get; set; }
        public Guid? LastAuditId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>The M085 constraint and index names the services translate into problem codes.</summary>
    public static class Run9ClockValues
    {
        public const string OpenPauseUnique = "ux_work_order_clock_pause_open";
        public const string OpenVersionChangeUnique = "ux_work_order_clock_version_change_open";
        public const string SubjectStartUnique = "ux_work_order_clock_subject_start";
        public const string CursorSourceUnique = "uq_clock_event_cursor_source";
        public const string CursorAudit = "audit";
    }
}

namespace Wrenchwell.Data
{
    using Microsoft.EntityFrameworkCore.Metadata.Builders;
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M085 columns and tables (hand-written). Every property maps to the snake_case column of the same name.</summary>
    public static class HandWrittenModelRun9Clocks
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

        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<WorkOrderClock>(e =>
            {
                e.Property(x => x.SubjectKind).HasColumnName("subject_kind").HasColumnType("text");
                e.Property(x => x.SubjectId).HasColumnName("subject_id").HasColumnType("uuid");
                e.Property(x => x.SiteId).HasColumnName("site_id").HasColumnType("uuid");
                e.Property(x => x.DueAt).HasColumnName("due_at").HasColumnType("timestamptz");
                e.Property(x => x.EarliestCloseAt).HasColumnName("earliest_close_at").HasColumnType("timestamptz");
                e.Property(x => x.EarlyCloseMode).HasColumnName("early_close_mode").HasColumnType("text");
                e.Property(x => x.LastWarnedHours).HasColumnName("last_warned_hours").HasColumnType("integer");
                e.Property(x => x.LastEscalatedHours).HasColumnName("last_escalated_hours").HasColumnType("integer");
                e.Property(x => x.PausedTotalDays).HasColumnName("paused_total_days").HasColumnType("integer");
                e.Property(x => x.SourceRunId).HasColumnName("source_run_id").HasColumnType("uuid");
                e.Property(x => x.LateEntry).HasColumnName("late_entry").HasColumnType("boolean");
                e.Property(x => x.ChainDepth).HasColumnName("chain_depth").HasColumnType("smallint");
                e.HasOne<Site>().WithMany().HasForeignKey(x => new { x.OrgId, x.SiteId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<CalcRun>().WithMany().HasForeignKey(x => new { x.OrgId, x.SourceRunId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            modelBuilder.Entity<ClockTemplate>(e => e.Property(x => x.StartEventFilter).HasColumnType("jsonb"));
            modelBuilder.Entity<ClockTemplateVersion>(e =>
            {
                e.Property(x => x.WarnLeadHours).HasColumnType("integer[]");
                e.Property(x => x.EscalationHours).HasColumnType("integer[]");
            });
            Table<WorkOrderClockPause>(modelBuilder, "work_order_clock_pause", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.ClockId }).IsUnique().HasFilter("resumed_at IS NULL").HasDatabaseName(Run9ClockValues.OpenPauseUnique);
                e.HasOne<WorkOrderClock>().WithMany().HasForeignKey(x => new { x.OrgId, x.ClockId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            Table<WorkOrderClockVersionChange>(modelBuilder, "work_order_clock_version_change", e =>
            {
                e.Property(x => x.ProposedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.HasIndex(x => new { x.OrgId, x.ClockId }).IsUnique().HasFilter("state = 'proposed'").HasDatabaseName(Run9ClockValues.OpenVersionChangeUnique);
                e.HasOne<WorkOrderClock>().WithMany().HasForeignKey(x => new { x.OrgId, x.ClockId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<ClockTemplateVersion>().WithMany().HasForeignKey(x => new { x.OrgId, x.FromVersionId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
                e.HasOne<ClockTemplateVersion>().WithMany().HasForeignKey(x => new { x.OrgId, x.ToVersionId }).HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
            Table<ClockEventCursor>(modelBuilder, "clock_event_cursor", e =>
                e.HasIndex(x => new { x.OrgId, x.Source }).IsUnique().HasDatabaseName(Run9ClockValues.CursorSourceUnique));
        }
    }
}
