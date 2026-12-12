using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.clock_template (M046, Run 4 R1a; PEN-01, Addendum D20; Functional Spec Clocks v1 sections 4.1 and 6.1): the stable
    /// identity of a deadline rule. <see cref="Code"/> is a lowercase slug (^[a-z][a-z0-9_]{2,59}$), unique per organization
    /// (<see cref="Run4ClockValues.TemplateCodeUnique"/>, 23505) and immutable (WW003). <see cref="State"/> active or retired;
    /// retired is terminal and a retired template never changes again (WW001); <see cref="RetiredAt"/>,
    /// <see cref="RetiredBy"/> and <see cref="RetireReason"/> are set exactly when retired. <see cref="NextTemplateId"/>
    /// chains to another template of the organization (never itself). <see cref="CurrentVersion"/> never goes down (WW001).
    /// Never deleted (WW002).
    /// </summary>
    public partial class ClockTemplate : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Code { get; set; } = default!;
        public string Name { get; set; } = default!;

        /// <summary>active or retired.</summary>
        public string State { get; set; } = Run4ClockValues.TemplateActive;

        public bool Regulated { get; set; }
        public string? StartEventCode { get; set; }
        public Guid? NextTemplateId { get; set; }
        public int CurrentVersion { get; set; } = 1;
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
    /// app.clock_template_version (M046; Clocks 4.1, amendment A8): one published version, immutable once inserted. The only
    /// UPDATE sets <see cref="EffectiveTo"/> from null to a date when the next version is published (WW001 for anything
    /// else). At most one open version (EffectiveTo null) per template (<see cref="Run4ClockValues.OpenVersionUnique"/>):
    /// PUBLISH in one transaction = (1) close the open version, (2) insert the new one, (3) bump the template's
    /// CurrentVersion. <see cref="StartDayCounts"/>, <see cref="EndInclusive"/> and <see cref="Roll"/> have no database
    /// default (template data: the service writes them); <see cref="Length"/> and <see cref="CapDays"/> have none either.
    /// </summary>
    public partial class ClockTemplateVersion : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid TemplateId { get; set; }
        public int Version { get; set; }

        /// <summary>duration, fixed_date, capped or working_days.</summary>
        public string Kind { get; set; } = default!;

        /// <summary>days, months or working_days (working_days kind uses working_days; duration uses days or months).</summary>
        public string Unit { get; set; } = default!;

        public int Length { get; set; }
        public int? CapDays { get; set; }

        /// <summary>start or second_input.</summary>
        public string CapAnchor { get; set; } = "start";

        public short? FixedMonth { get; set; }
        public short? FixedDay { get; set; }
        public short FixedYearOffset { get; set; }
        public bool StartDayCounts { get; set; }
        public bool EndInclusive { get; set; }

        /// <summary>forward, back or none.</summary>
        public string Roll { get; set; } = default!;

        public string? Citation { get; set; }
        public DateOnly EffectiveFrom { get; set; }
        public DateOnly? EffectiveTo { get; set; }

        /// <summary>integer[]: reminder thresholds in days, each greater than 0.</summary>
        public int[] WarnLeadDays { get; set; } = [];

        public Guid? EscalationRoleId { get; set; }
        public int ExtensionMaxCount { get; set; }
        public int? ExtensionCapDays { get; set; }
        public Guid PublishedBy { get; set; }
        public DateTimeOffset PublishedAt { get; set; }
        public string? Reason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.site_timezone_history (M046; PLN-09, Addendum D4; Functional Spec Planning v1 4.4, Clocks 7.3): the zone in force at
    /// a site from <see cref="EffectiveFrom"/> on. APPEND-ONLY: ww_app may only SELECT and INSERT (an UPDATE is 42501; for a
    /// role with the grant, WW001). <see cref="TzId"/> must be a known IANA zone (23514). One row per site and instant
    /// (<see cref="Run4ClockValues.ZoneFromUnique"/>). A real change (with <see cref="PreviousTzId"/>) names
    /// <see cref="ChangedBy"/> and moves to a different zone. M046 seeded one row per existing site (previous null,
    /// effective_from = site creation); a site created later needs its first row written by the site service.
    /// </summary>
    public partial class SiteTimeZoneHistory : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }
        public string TzId { get; set; } = default!;
        public string? PreviousTzId { get; set; }
        public DateTimeOffset EffectiveFrom { get; set; }
        public string Reason { get; set; } = default!;
        public Guid? ChangedBy { get; set; }

        /// <summary>Planning 4.4: the open clocks and scheduled orders shown in the change warning (optional).</summary>
        public int? OpenClockCount { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_clock_extension (M046; Clocks 6.3, DC3/DC4, contradiction C2): an extension request on a clock of the
    /// same order. <see cref="Status"/> requested, then once approved or refused (with <see cref="DecidedBy"/>, never the
    /// requester, <see cref="DecidedAt"/> and <see cref="DecisionReason"/>) or withdrawn (DecidedAt only). Only the decision
    /// columns change, once (WW001 / WW003). One open request per clock (<see cref="Run4ClockValues.OpenExtensionUnique"/>).
    /// No new request on a Closed or imported order (WW001). Never deleted.
    /// </summary>
    public partial class WorkOrderClockExtension : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid ClockId { get; set; }

        /// <summary>Run 9 R1b (M085, K503): null on an extension of a clock whose subject is not a work order (a review task's due clock).</summary>
        public Guid? WorkOrderId { get; set; }

        /// <summary>requested, approved, refused or withdrawn.</summary>
        public string Status { get; set; } = Run4ClockValues.ExtensionRequested;

        public Guid RequestedBy { get; set; }
        public DateTimeOffset RequestedAt { get; set; }

        /// <summary>The site-local date of the request.</summary>
        public DateOnly RequestDate { get; set; }

        public DateOnly NewDueLocalDate { get; set; }
        public string Reason { get; set; } = default!;
        public Guid? DecidedBy { get; set; }
        public DateTimeOffset? DecidedAt { get; set; }
        public string? DecisionReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.work_order_clock_correction (M046; Clocks 6.2 DC10): the wrong start of a clock replaced, old and new start and due
    /// retained. APPEND-ONLY (ww_app SELECT and INSERT only; WW001 for a role with the grant). <see cref="Explanation"/> is
    /// jsonb (the re-run ComputeDue lines). No correction on a Closed or imported order (WW001). Never deleted.
    /// </summary>
    public partial class WorkOrderClockCorrection : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid ClockId { get; set; }
        /// <summary>Null for a clock without a work order (review-task and other subject clocks; the M085 relaxation, K503).</summary>
        public Guid? WorkOrderId { get; set; }
        public DateTimeOffset OldStartedAt { get; set; }
        public DateOnly OldStartLocalDate { get; set; }
        public DateOnly OldDueLocalDate { get; set; }
        public DateTimeOffset NewStartedAt { get; set; }
        public DateOnly NewStartLocalDate { get; set; }
        public DateOnly NewDueLocalDate { get; set; }
        public string Reason { get; set; } = default!;
        public string Explanation { get; set; } = "[]";
        public Guid CorrectedBy { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// M046 additions to app.business_calendar_exception (PLN-08; Planning 4.5 "calendar_exception", Clocks 7.5). The existing
    /// <see cref="Kind"/> (closed, extra_working_day) is reused unchanged (finding F16). <see cref="ExclusionKind"/> holiday or
    /// shutdown, only on a closed row. <see cref="Affects"/> generation_and_capacity (default) or capacity_only.
    /// RETIRE = one UPDATE setting <see cref="RetiredAt"/>, <see cref="RetiredBy"/> AND <see cref="SupersededById"/> = Id (the
    /// Run 1 withdraw marker; ck_business_calendar_exception_retired), so Run 1 readers treat it as gone.
    /// </summary>
    public partial class BusinessCalendarException
    {
        public string? Name { get; set; }
        public string? ExclusionKind { get; set; }
        public string Affects { get; set; } = Run4ClockValues.AffectsGenerationAndCapacity;
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }

        /// <summary>PLN-08 AC1: the dates of one multi-day exclusion share this id (uuid v7); null for a single date.</summary>
        public Guid? RangeId { get; set; }
    }

    /// <summary>The CHECK values and constraint names of M046.</summary>
    public static class Run4ClockValues
    {
        public const string TemplateActive = "active";
        public const string TemplateRetired = "retired";

        public const string RuleTypeMinutes = "minutes";
        public const string RuleTypeDeadline = "deadline";

        public const string DeadlineRunning = "running";
        public const string DeadlineExtended = "extended";
        public const string DeadlineSatisfied = "satisfied";
        public const string DeadlineBreached = "breached";
        public const string DeadlineClosed = "closed";
        public const string DeadlineTransferred = "transferred";
        public static readonly string[] DeadlineStatuses = [DeadlineRunning, DeadlineExtended, DeadlineSatisfied, DeadlineBreached, DeadlineClosed, DeadlineTransferred];

        public const string ExtensionRequested = "requested";
        public const string ExtensionApproved = "approved";
        public const string ExtensionRefused = "refused";
        public const string ExtensionWithdrawn = "withdrawn";

        public const string ExclusionHoliday = "holiday";
        public const string ExclusionShutdown = "shutdown";
        public const string AffectsGenerationAndCapacity = "generation_and_capacity";
        public const string AffectsCapacityOnly = "capacity_only";

        /// <summary>Unique code per organization (23505).</summary>
        public const string TemplateCodeUnique = "uq_clock_template_code";

        /// <summary>Unique version number per template (23505).</summary>
        public const string VersionNumberUnique = "uq_clock_template_version_version";

        /// <summary>At most one open version per template (23505 when the open one was not closed first).</summary>
        public const string OpenVersionUnique = "ux_clock_template_version_open";

        /// <summary>One response clock per order (replaces M030 uq_work_order_clock_order).</summary>
        public const string ResponseClockUnique = "ux_work_order_clock_response";

        /// <summary>Idempotent deadline start: (order, template, start event, link index) (23505 = already started).</summary>
        public const string DeadlineStartUnique = "ux_work_order_clock_deadline_start";

        /// <summary>One open extension request per clock (23505).</summary>
        public const string OpenExtensionUnique = "ux_work_order_clock_extension_open";

        /// <summary>One site zone row per site and instant (23505).</summary>
        public const string ZoneFromUnique = "uq_site_timezone_history_from";

        /// <summary>The shape check of a deadline / response clock (23514).</summary>
        public const string DeadlineShape = "ck_work_order_clock_deadline";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M046 tables and columns (hand-written, never in the generated files). Every property maps to the
    /// snake_case column of the same name; the key is (org_id, id); row_version is the concurrency token; created_at,
    /// updated_at, published_at, requested_at and recorded_at take the database default when left unset. The composite keys
    /// that carry the work order or the template (clock of the same order, version of the named template) are deliberately
    /// not mapped as relationships beyond the (org_id, x) ones.
    /// </summary>
    public static class HandWrittenModelRun4Clocks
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
            Table<ClockTemplate>(modelBuilder, "clock_template", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.Code }).IsUnique().HasDatabaseName(Run4ClockValues.TemplateCodeUnique);
                Fk<ClockTemplate, ClockTemplate>(e, nameof(ClockTemplate.NextTemplateId));
                Fk<ClockTemplate, AppUser>(e, nameof(ClockTemplate.RetiredBy));
            });
            Table<ClockTemplateVersion>(modelBuilder, "clock_template_version", e =>
            {
                e.Property(x => x.WarnLeadDays).HasColumnType("integer[]");
                e.Property(x => x.PublishedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.HasIndex(x => new { x.OrgId, x.TemplateId, x.Version }).IsUnique().HasDatabaseName(Run4ClockValues.VersionNumberUnique);
                Fk<ClockTemplateVersion, ClockTemplate>(e, nameof(ClockTemplateVersion.TemplateId));
                Fk<ClockTemplateVersion, Role>(e, nameof(ClockTemplateVersion.EscalationRoleId));
                Fk<ClockTemplateVersion, AppUser>(e, nameof(ClockTemplateVersion.PublishedBy));
            });
            Table<SiteTimeZoneHistory>(modelBuilder, "site_timezone_history", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.SiteId, x.EffectiveFrom }).IsUnique().HasDatabaseName(Run4ClockValues.ZoneFromUnique);
                Fk<SiteTimeZoneHistory, Site>(e, nameof(SiteTimeZoneHistory.SiteId));
                Fk<SiteTimeZoneHistory, AppUser>(e, nameof(SiteTimeZoneHistory.ChangedBy));
            });
            Table<WorkOrderClockExtension>(modelBuilder, "work_order_clock_extension", e =>
            {
                e.Property(x => x.RequestedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                Fk<WorkOrderClockExtension, WorkOrder>(e, nameof(WorkOrderClockExtension.WorkOrderId));
                Fk<WorkOrderClockExtension, AppUser>(e, nameof(WorkOrderClockExtension.RequestedBy));
                Fk<WorkOrderClockExtension, AppUser>(e, nameof(WorkOrderClockExtension.DecidedBy));
            });
            Table<WorkOrderClockCorrection>(modelBuilder, "work_order_clock_correction", e =>
            {
                e.Property(x => x.Explanation).HasColumnType("jsonb");
                e.Property(x => x.RecordedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                Fk<WorkOrderClockCorrection, WorkOrder>(e, nameof(WorkOrderClockCorrection.WorkOrderId));
                Fk<WorkOrderClockCorrection, AppUser>(e, nameof(WorkOrderClockCorrection.CorrectedBy));
            });
            modelBuilder.Entity<BusinessCalendarException>(e =>
            {
                e.Property(x => x.Name).HasColumnName("name").HasColumnType("text");
                e.Property(x => x.ExclusionKind).HasColumnName("exclusion_kind").HasColumnType("text");
                e.Property(x => x.Affects).HasColumnName("affects").HasColumnType("text");
                e.Property(x => x.RetiredAt).HasColumnName("retired_at").HasColumnType("timestamptz");
                e.Property(x => x.RetiredBy).HasColumnName("retired_by").HasColumnType("uuid");
                e.Property(x => x.RangeId).HasColumnName("range_id").HasColumnType("uuid");
                Fk<BusinessCalendarException, AppUser>(e, nameof(BusinessCalendarException.RetiredBy));
            });
        }
    }
}
