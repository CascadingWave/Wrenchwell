using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.reminder_log (M048, Run 4 R3; Functional Spec Inspections v1 sections 5.2 and 7.5, PMS-22, PLN-10, CO-4; Addendum D13):
    /// the claim-send-record row of the one reminder service. <see cref="Run4PmGenerationValues.ReminderDedupe"/> UNIQUE (org_id,
    /// item_type, item_id, threshold, due_local_date, recipient_user_id) is the claim: INSERT ... ON CONFLICT ON CONSTRAINT
    /// uq_reminder_log_dedupe DO NOTHING before sending. <see cref="State"/> claimed, then sent, failed or suppressed; a failed row
    /// is re-claimed for a retry with <see cref="Attempt"/> + 1; sent and suppressed are final (WW001). Sent exactly when
    /// <see cref="SentAt"/> is set; a failed row names its <see cref="FailureCode"/> (23514). No recipient address and no message
    /// text are stored (CSE-17). The item, threshold, due date, recipient, site, local day and channel are immutable (WW003).
    /// Never deleted (WW002).
    /// </summary>
    public partial class ReminderLog : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }

        /// <summary>pm_instance, pm_cycle, clock or inspection (no foreign key on <see cref="ItemId"/>: it names a row of that table).</summary>
        public string ItemType { get; set; } = default!;

        public Guid ItemId { get; set; }

        /// <summary>1 to 40 characters, for example "due-14", "overdue", "hardmax-30", "clock-warn-7".</summary>
        public string Threshold { get; set; } = default!;

        public DateOnly DueLocalDate { get; set; }
        public Guid RecipientUserId { get; set; }
        public Guid SiteId { get; set; }

        /// <summary>The site-local day of the digest.</summary>
        public DateOnly LocalDay { get; set; }

        /// <summary>digest or immediate.</summary>
        public string Channel { get; set; } = default!;

        /// <summary>claimed (default), sent, failed or suppressed.</summary>
        public string State { get; set; } = "claimed";

        public DateTimeOffset ClaimedAt { get; set; }
        public DateTimeOffset? SentAt { get; set; }

        /// <summary>The app.notification row the send created (same organization).</summary>
        public Guid? NotificationId { get; set; }

        public int Attempt { get; set; } = 1;

        /// <summary>Up to 40 characters; required when failed.</summary>
        public string? FailureCode { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.pm_kpi_definition (M048; Functional Spec Preventive Maintenance v1 sections 4.2, 7.5 and 7.13; Addendum D11, D19): the
    /// versioned KPI counting rules of an organization, <see cref="Version"/> unique per organization
    /// (<see cref="Run4PmGenerationValues.KpiVersionUnique"/>). Each count is excluded, not_completed or
    /// completed_if_survivor_on_time. APPEND-ONLY: ww_app may only SELECT and INSERT (an UPDATE is 42501; for a role with the
    /// grant, WW001). Nothing is seeded by the migration: the service creates version 1 from rule data.
    /// </summary>
    public partial class PmKpiDefinitionVersion : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public int Version { get; set; }
        public int GraceDaysRegulated { get; set; }
        public int GraceDaysNonregulated { get; set; }
        public string CountCancelled { get; set; } = default!;
        public string CountSkipped { get; set; } = default!;
        public string CountSuspended { get; set; } = default!;
        public string CountConsolidated { get; set; } = default!;
        public DateOnly EffectiveFrom { get; set; }

        /// <summary>1 to 1000 characters; the formula shown on any tile.</summary>
        public string FormulaText { get; set; } = default!;

        public string? Reason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.pm_worker_heartbeat (M048; spec 7.2 item 5, D10): one row per organization
    /// (<see cref="Run4PmGenerationValues.HeartbeatOrgUnique"/>, the sweep's upsert target). <see cref="LastSweepResult"/> is a jsonb
    /// object; <see cref="WorkerInstance"/> 1 to 100 characters. Never deleted (WW002).
    /// </summary>
    public partial class PmWorkerHeartbeat : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public DateTimeOffset LastSweepAt { get; set; }
        public string? LastSweepResult { get; set; }
        public string? WorkerInstance { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>The constraint names and codes of M048.</summary>
    public static class Run4PmGenerationValues
    {
        /// <summary>The reminder claim: one row per item, threshold, due date and recipient (ON CONFLICT ON CONSTRAINT target; 23505 without it).</summary>
        public const string ReminderDedupe = "uq_reminder_log_dedupe";

        /// <summary>KPI definition version unique per organization (23505).</summary>
        public const string KpiVersionUnique = "uq_pm_kpi_definition_version";

        /// <summary>One heartbeat row per organization (the upsert target).</summary>
        public const string HeartbeatOrgUnique = "uq_pm_worker_heartbeat_org";

        /// <summary>The skip decider is never the requester (23514).</summary>
        public const string SkipNotRequester = "ck_pm_cycle_skip_not_requester";

        /// <summary>The reminder_log.item_type values.</summary>
        public static readonly string[] ReminderItemTypes = ["pm_instance", "pm_cycle", "clock", "inspection", "vendor_insurance_certificate", "stock_lot", "calibration_record", "clock_hours_warning", "clock_escalation", "qualification", "work_order_permit", "controlled_document", "derived_validity", "timed_entry", "procedure_pin", "permit_program_review", "no_eligible_inspector"]; // the full reminder_log_item_type_check list (M122 restates it; R9-F20: the mirror was stale since M085; Run 12 R3: M118 procedure_pin and M120 permit_program_review caught up)

        /// <summary>The KPI counting values of each outcome.</summary>
        public static readonly string[] KpiCountRules = ["excluded", "not_completed", "completed_if_survivor_on_time"];
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M048 tables (hand-written). Every property maps to the snake_case column of the same name; the key is
    /// (org_id, id); row_version is the concurrency token; created_at, updated_at, claimed_at and last_sweep_at take the
    /// database default when left unset; jsonb maps to a string. (The pm_cycle and pm_schedule columns of M048 are mapped in
    /// <see cref="HandWrittenModelRun4Pm"/>.)
    /// </summary>
    public static class HandWrittenModelRun4PmGeneration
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
            Table<ReminderLog>(modelBuilder, "reminder_log", e =>
            {
                e.Property(x => x.ClaimedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.HasIndex(x => new { x.OrgId, x.ItemType, x.ItemId, x.Threshold, x.DueLocalDate, x.RecipientUserId }).IsUnique()
                    .HasDatabaseName(Run4PmGenerationValues.ReminderDedupe);
                Fk<ReminderLog, AppUser>(e, nameof(ReminderLog.RecipientUserId));
                Fk<ReminderLog, Site>(e, nameof(ReminderLog.SiteId));
                Fk<ReminderLog, Notification>(e, nameof(ReminderLog.NotificationId));
            });
            Table<PmKpiDefinitionVersion>(modelBuilder, "pm_kpi_definition", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.Version }).IsUnique().HasDatabaseName(Run4PmGenerationValues.KpiVersionUnique);
            });
            Table<PmWorkerHeartbeat>(modelBuilder, "pm_worker_heartbeat", e =>
            {
                e.Property(x => x.LastSweepAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.LastSweepResult).HasColumnType("jsonb");
                e.HasIndex(x => x.OrgId).IsUnique().HasDatabaseName(Run4PmGenerationValues.HeartbeatOrgUnique);
            });
        }
    }
}
