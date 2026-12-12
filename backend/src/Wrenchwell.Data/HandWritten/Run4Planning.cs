using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.site_freeze_rule (M053; Planning spec 5 scheduling.freeze, forks K100, K105): a site's opt-in to the frozen week, one
    /// row per site (<see cref="Run4PlanningValues.SiteFreezeRuleUnique"/>). No site has a row by default (no freeze configured:
    /// no flags, the screens say so). The service copies the scheduling.freeze / scheduling.board rule values into a new row;
    /// <see cref="Enabled"/> false switches the freeze off (never deleted). <see cref="FreezeWeekday"/> and
    /// <see cref="WeekStartDay"/> are lower-case English weekday names (monday to sunday); <see cref="FreezeLocalTime"/> is
    /// site-local; <see cref="LeadWeeks"/> &gt;= 1. A change applies to future freezes only (each week keeps its rule snapshot).
    /// The site is immutable (WW003). No DELETE grant (WW002).
    /// </summary>
    public partial class SiteFreezeRule : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }
        public bool Enabled { get; set; } = true;
        public string FreezeWeekday { get; set; } = default!;
        public TimeOnly FreezeLocalTime { get; set; }
        public short LeadWeeks { get; set; }
        public string WeekStartDay { get; set; } = default!;
        public DateOnly EffectiveFrom { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.schedule_freeze (M053; spec 4.2 and 6.1, K105): one row per site per week (<see cref="Run4PlanningValues.FreezeWeekUnique"/>).
    /// <see cref="State"/> open, frozen or elapsed (tg_a_schedule_freeze_state, WW001): inserted open (FZ1) or frozen (Freeze now
    /// before the job created the week); open to frozen (FZ2, writes a NEW <see cref="FrozenAt"/>, <see cref="FrozenByKind"/>
    /// system or human, <see cref="FrozenByUserId"/> for a human), frozen to open (FZ4 thaw: a NEW <see cref="ThawedAt"/> with
    /// <see cref="ThawedByUserId"/> and <see cref="ThawReason"/> 1 to 500, kept when frozen again), open or frozen to elapsed
    /// (FZ5). Elapsed is terminal and content-frozen. The frozen fields change only on a freeze, the thaw fields only on a thaw;
    /// <see cref="FreezeAt"/>, <see cref="SiteTzId"/> and <see cref="RuleSnapshot"/> (jsonb object) change only while open and
    /// never frozen. Site and week are immutable (WW003). That a thaw is before the week starts is the service's check.
    /// </summary>
    public partial class ScheduleFreeze : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }

        /// <summary>Local date: the first day of the frozen week (site week start day).</summary>
        public DateOnly WeekStart { get; set; }

        /// <summary>The freeze moment computed from the site rule in the site zone (instant).</summary>
        public DateTimeOffset FreezeAt { get; set; }

        public string State { get; set; } = "open";
        public DateTimeOffset? FrozenAt { get; set; }
        public string? FrozenByKind { get; set; }
        public Guid? FrozenByUserId { get; set; }
        public DateTimeOffset? ThawedAt { get; set; }
        public Guid? ThawedByUserId { get; set; }
        public string? ThawReason { get; set; }
        public string SiteTzId { get; set; } = default!;
        public string RuleSnapshot { get; set; } = "{}";
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.schedule_freeze_item (M053; spec 4.2): insert-only (no UPDATE grant; tg_reject_update, WW001); one row per order per
    /// week (<see cref="Run4PlanningValues.FreezeItemUnique"/>, 23505 = already recorded). <see cref="InSnapshot"/> true: a member
    /// of the snapshot written at the FIRST freeze (tg_a_schedule_freeze_item_insert, WW001: only into a frozen week never
    /// thawed; a re-freeze re-uses the snapshot). <see cref="InSnapshot"/> false: the break-in marker of an order added to the
    /// frozen week afterwards (only into a frozen week; the unique key makes "once per order per week" idempotent);
    /// <see cref="ScheduleChangeId"/> names the move that broke in, when there is one (never on a snapshot member).
    /// </summary>
    public partial class ScheduleFreezeItem : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid FreezeId { get; set; }
        public Guid WorkOrderId { get; set; }
        public bool InSnapshot { get; set; } = true;
        public Guid? ScheduleChangeId { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.person_availability (M053; spec 4.3 and 6.2, K104). <see cref="Kind"/> working_hours (<see cref="WeeklyPattern"/> jsonb
    /// object, <see cref="EffectiveFrom"/>, <see cref="EffectiveTo"/> null = open, both inclusive; no leave fields) or leave
    /// (<see cref="LeaveType"/> = a code of config list "Leave type", <see cref="StartsLocal"/> &lt;= <see cref="EndsLocal"/>,
    /// site-local wall-clock times (timestamp without time zone, DateTime of kind Unspecified); no pattern or effective dates).
    /// <see cref="SiteId"/> null = every site the person works. <see cref="State"/> active or removed
    /// (tg_a_person_availability_state, WW001: inserted active; removed is terminal and content-frozen); the removal fields are
    /// set together exactly when removed. <see cref="ReasonText"/> is private (shown to scheduling.availability holders only).
    /// Active working-hours entries of one person never overlap for one site key
    /// (<see cref="Run4PlanningValues.AvailabilityNoOverlap"/>, 23P01). User and kind are immutable (WW003). No DELETE grant.
    /// </summary>
    public partial class PersonAvailability : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid UserId { get; set; }
        public string Kind { get; set; } = default!;
        public Guid? SiteId { get; set; }
        public DateOnly? EffectiveFrom { get; set; }
        public DateOnly? EffectiveTo { get; set; }
        public string? WeeklyPattern { get; set; }
        public string? LeaveType { get; set; }
        public DateTime? StartsLocal { get; set; }
        public DateTime? EndsLocal { get; set; }
        public string? ReasonText { get; set; }
        public string State { get; set; } = "active";
        public Guid? RemovedByUserId { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public string? RemovedReason { get; set; }
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.schedule_change (M053; spec 4.1 and 6.3, K100, K102): APPEND-ONLY decision log of every move command, refusals
    /// included (no UPDATE grant; tg_reject_update, WW001). <see cref="Outcome"/> moved or refused (refused exactly when
    /// <see cref="GuardResult"/> is wo_not_schedulable or hard_max_blocked); a moved row has <see cref="ToStart"/> or is an
    /// <see cref="Unschedule"/> (no to_start / to_end). <see cref="Guards"/> are names of <see cref="Run4PlanningValues.Guards"/>;
    /// <see cref="GuardResult"/> is the most severe of them in the order of <see cref="Run4PlanningValues.GuardSeverity"/>, or
    /// none when there is no guard (ck_schedule_change_guard_result). <see cref="Override"/> needs hard_max_warned, a move and a
    /// reason (SC3); a hard max guard carries <see cref="HardMaxLocal"/>; <see cref="LaterThanOriginal"/> needs
    /// <see cref="OriginalStart"/> (the order's first ever scheduled start). <see cref="MoveKind"/> drag, dialog, bulk, rule,
    /// import or system; <see cref="ActorKind"/> human (names <see cref="ActorUserId"/>), system, rule or import. The SC7 reason
    /// rule (later than the original, manual kind, order not in Draft) and the break-in reason rule are the service's checks.
    /// </summary>
    public partial class ScheduleChange : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid WorkOrderId { get; set; }
        public Guid SiteId { get; set; }
        public string Outcome { get; set; } = default!;
        public bool Unschedule { get; set; }
        public DateTimeOffset? FromStart { get; set; }
        public DateTimeOffset? ToStart { get; set; }
        public DateTimeOffset? FromEnd { get; set; }
        public DateTimeOffset? ToEnd { get; set; }
        public DateTimeOffset? OriginalStart { get; set; }
        public Guid? FromAssigneeUserId { get; set; }
        public Guid? ToAssigneeUserId { get; set; }
        public Guid? FromAssigneeTeamId { get; set; }
        public Guid? ToAssigneeTeamId { get; set; }
        public DateOnly? FromDueLocal { get; set; }
        public DateOnly? ToDueLocal { get; set; }
        public string SiteTzId { get; set; } = default!;
        public string MoveKind { get; set; } = default!;
        public bool LaterThanOriginal { get; set; }

        /// <summary>A code of config list "Reschedule reason" (1 to 60).</summary>
        public string? ReasonCode { get; set; }

        /// <summary>1 to 200.</summary>
        public string? ReasonText { get; set; }

        public string[] Guards { get; set; } = [];
        public string GuardResult { get; set; } = "none";
        public DateOnly? HardMaxLocal { get; set; }
        public bool BreakIn { get; set; }
        public bool Override { get; set; }
        public Guid? ActorUserId { get; set; }
        public string ActorKind { get; set; } = default!;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>The constraint names and values of M053.</summary>
    public static class Run4PlanningValues
    {
        /// <summary>One freeze rule per site (23505).</summary>
        public const string SiteFreezeRuleUnique = "uq_site_freeze_rule_site";

        /// <summary>One freeze row per site and week (23505; the job and Freeze now race).</summary>
        public const string FreezeWeekUnique = "uq_schedule_freeze_week";

        /// <summary>One snapshot member or break-in marker per order per week (23505).</summary>
        public const string FreezeItemUnique = "uq_schedule_freeze_item_order";

        /// <summary>Overlapping active working hours for one person and site key (23P01, constraint trigger).</summary>
        public const string AvailabilityNoOverlap = "ctrg_person_availability_no_overlap";

        public const string OutcomeMoved = "moved";
        public const string OutcomeRefused = "refused";

        public const string GuardNone = "none";
        public const string GuardHardMaxOk = "hard_max_ok";
        public const string GuardHardMaxWarned = "hard_max_warned";
        public const string GuardHardMaxBlocked = "hard_max_blocked";
        public const string GuardFrozenWeekConfirmed = "frozen_week_confirmed";
        public const string GuardCapacityWarned = "capacity_warned";
        public const string GuardLeaveOverlapConfirmed = "leave_overlap_confirmed";
        public const string GuardWoNotSchedulable = "wo_not_schedulable";

        /// <summary>The names schedule_change.guards accepts (ck_schedule_change_guards).</summary>
        public static readonly string[] Guards =
            [GuardHardMaxOk, GuardHardMaxWarned, GuardHardMaxBlocked, GuardFrozenWeekConfirmed, GuardCapacityWarned, GuardLeaveOverlapConfirmed, GuardWoNotSchedulable];

        /// <summary>Most severe first: guard_result is the first of these present in guards, else none (ck_schedule_change_guard_result).</summary>
        public static readonly string[] GuardSeverity =
            [GuardWoNotSchedulable, GuardHardMaxBlocked, GuardHardMaxWarned, GuardFrozenWeekConfirmed, GuardLeaveOverlapConfirmed, GuardCapacityWarned, GuardHardMaxOk];

        /// <summary>The guards that refuse a move (outcome refused).</summary>
        public static readonly string[] BlockGuards = [GuardWoNotSchedulable, GuardHardMaxBlocked];

        /// <summary>The most severe guard of <paramref name="guards"/> (the value ck_schedule_change_guard_result requires).</summary>
        public static string MostSevere(IEnumerable<string> guards)
        {
            var set = guards.ToHashSet(StringComparer.Ordinal);
            return GuardSeverity.FirstOrDefault(set.Contains) ?? GuardNone;
        }

        public const string MoveKindDrag = "drag";
        public const string MoveKindDialog = "dialog";
        public const string MoveKindBulk = "bulk";
        public const string MoveKindRule = "rule";
        public const string MoveKindImport = "import";
        public const string MoveKindSystem = "system";

        public const string ActorHuman = "human";
        public const string ActorSystem = "system";
        public const string ActorRule = "rule";
        public const string ActorImport = "import";

        public const string FreezeOpen = "open";
        public const string FreezeFrozen = "frozen";
        public const string FreezeElapsed = "elapsed";
        public const string FrozenBySystem = "system";
        public const string FrozenByHuman = "human";

        public const string AvailabilityWorkingHours = "working_hours";
        public const string AvailabilityLeave = "leave";
        public const string AvailabilityActive = "active";
        public const string AvailabilityRemoved = "removed";

        /// <summary>config_list names (owning area scheduling) seeded by the configuration baseline.</summary>
        public const string RescheduleReasonList = "Reschedule reason";
        public const string LeaveTypeList = "Leave type";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M053 planning tables (hand-written).</summary>
    public static class HandWrittenModelRun4Planning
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
            Table<SiteFreezeRule>(modelBuilder, "site_freeze_rule", e =>
            {
                e.Property(x => x.FreezeLocalTime).HasColumnType("time");
                e.HasIndex(x => new { x.OrgId, x.SiteId }).IsUnique().HasDatabaseName(Run4PlanningValues.SiteFreezeRuleUnique);
                Fk<SiteFreezeRule, Site>(e, nameof(SiteFreezeRule.SiteId));
            });
            Table<ScheduleFreeze>(modelBuilder, "schedule_freeze", e =>
            {
                e.Property(x => x.RuleSnapshot).HasColumnType("jsonb");
                e.HasIndex(x => new { x.OrgId, x.SiteId, x.WeekStart }).IsUnique().HasDatabaseName(Run4PlanningValues.FreezeWeekUnique);
                Fk<ScheduleFreeze, Site>(e, nameof(ScheduleFreeze.SiteId));
                Fk<ScheduleFreeze, AppUser>(e, nameof(ScheduleFreeze.FrozenByUserId));
                Fk<ScheduleFreeze, AppUser>(e, nameof(ScheduleFreeze.ThawedByUserId));
            });
            Table<ScheduleFreezeItem>(modelBuilder, "schedule_freeze_item", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.FreezeId, x.WorkOrderId }).IsUnique().HasDatabaseName(Run4PlanningValues.FreezeItemUnique);
                Fk<ScheduleFreezeItem, ScheduleFreeze>(e, nameof(ScheduleFreezeItem.FreezeId));
                Fk<ScheduleFreezeItem, WorkOrder>(e, nameof(ScheduleFreezeItem.WorkOrderId));
                Fk<ScheduleFreezeItem, ScheduleChange>(e, nameof(ScheduleFreezeItem.ScheduleChangeId));
            });
            Table<PersonAvailability>(modelBuilder, "person_availability", e =>
            {
                e.Property(x => x.WeeklyPattern).HasColumnType("jsonb");
                e.Property(x => x.StartsLocal).HasColumnType("timestamp without time zone");
                e.Property(x => x.EndsLocal).HasColumnType("timestamp without time zone");
                Fk<PersonAvailability, AppUser>(e, nameof(PersonAvailability.UserId));
                Fk<PersonAvailability, Site>(e, nameof(PersonAvailability.SiteId));
                Fk<PersonAvailability, AppUser>(e, nameof(PersonAvailability.RemovedByUserId));
            });
            Table<ScheduleChange>(modelBuilder, "schedule_change", e =>
            {
                e.Property(x => x.Guards).HasColumnType("text[]");
                Fk<ScheduleChange, WorkOrder>(e, nameof(ScheduleChange.WorkOrderId));
                Fk<ScheduleChange, Site>(e, nameof(ScheduleChange.SiteId));
                Fk<ScheduleChange, AppUser>(e, nameof(ScheduleChange.FromAssigneeUserId));
                Fk<ScheduleChange, AppUser>(e, nameof(ScheduleChange.ToAssigneeUserId));
                Fk<ScheduleChange, Team>(e, nameof(ScheduleChange.FromAssigneeTeamId));
                Fk<ScheduleChange, Team>(e, nameof(ScheduleChange.ToAssigneeTeamId));
                Fk<ScheduleChange, AppUser>(e, nameof(ScheduleChange.ActorUserId));
            });
        }
    }
}
