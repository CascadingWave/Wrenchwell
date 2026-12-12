using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.kpi_definition (M069; Reporting spec 4.1, RPT-08): <see cref="Code"/> (^[a-z][a-z0-9_.]{2,59}$) unique per
    /// organization and never reused (<see cref="Run6ReportingValues.KpiCodeUnique"/>); <see cref="Family"/>,
    /// <see cref="Unit"/>, <see cref="Direction"/> (up | down | none, A3) and <see cref="Grain"/> from
    /// <see cref="Run6ReportingValues"/>; <see cref="ComputeKey"/> the KpiComputeRegistry code. A usd KPI always
    /// <see cref="NeedsCost"/> (23514 <see cref="Run6ReportingValues.KpiNeedsCostUnit"/>). Retired exactly with when, who and
    /// why; a <see cref="PlatformDefault"/> KPI is never retired (23514 <see cref="Run6ReportingValues.KpiPlatformDefault"/>)
    /// and a retirement is final (WW001 <see cref="Run6ReportingValues.KpiRetiredFinal"/>). Code, compute key, family, unit and
    /// platform_default immutable (WW003). Never deleted (WW002).
    /// </summary>
    public partial class KpiDefinition : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Code { get; set; } = default!;
        public string Name { get; set; } = default!;
        public string Family { get; set; } = default!;
        public string Unit { get; set; } = default!;
        public string Direction { get; set; } = default!;
        public string Grain { get; set; } = default!;
        public string ComputeKey { get; set; } = default!;
        public bool NeedsCost { get; set; }
        public string? SourceNote { get; set; }
        public bool PlatformDefault { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetiredReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.kpi_definition_version (M069; spec 4.2, A4): <see cref="VersionNo"/> unique per KPI (the service assigns max + 1).
    /// <see cref="Parameters"/> (a JSON object), <see cref="FormulaText"/>, <see cref="InclusionRules"/>,
    /// <see cref="TimeBasis"/>, <see cref="EffectiveFrom"/>, change reason and citation are IMMUTABLE (WW003): a wrong draft is
    /// withdrawn and redrafted. <see cref="Status"/> moves only draft &gt; approved (naming <see cref="ApprovedBy"/>, never
    /// the drafter: 23514 <see cref="Run6ReportingValues.KpiVersionSeparateApprover"/>), draft &gt; superseded (discarded |
    /// rejected, with <see cref="SupersededNote"/>) and approved &gt; superseded (replaced, naming
    /// <see cref="SupersededByVersionId"/>); each move writes only its own columns and a superseded version never changes
    /// (WW001 <see cref="Run6ReportingValues.KpiVersionTransition"/> / <see cref="Run6ReportingValues.KpiVersionFinal"/>).
    /// <see cref="EffectiveTo"/> is set once (WW001 <see cref="Run6ReportingValues.KpiVersionEffectiveToOnce"/>). The seeded
    /// version 1 is inserted approved with <see cref="ApprovedAt"/> and no <see cref="ApprovedBy"/>; every other new row is a
    /// draft (WW001 <see cref="Run6ReportingValues.KpiVersionInsert"/>). One draft per KPI
    /// (<see cref="Run6ReportingValues.KpiVersionOneDraft"/>, 23505) and one approved version per KPI and effective date
    /// (<see cref="Run6ReportingValues.KpiVersionEffectiveUnique"/>). K282: in force on a date = approved or replaced, with
    /// effective_from &lt;= date &lt;= effective_to (never the status alone).
    /// </summary>
    public partial class KpiDefinitionVersion : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid KpiDefinitionId { get; set; }
        public int VersionNo { get; set; }
        public string Status { get; set; } = Run6ReportingValues.VersionDraft;

        /// <summary>JSON object text (jsonb), typed per KPI by its KpiFormula.</summary>
        public string Parameters { get; set; } = "{}";

        public string FormulaText { get; set; } = default!;
        public string InclusionRules { get; set; } = default!;
        public string TimeBasis { get; set; } = default!;
        public DateOnly EffectiveFrom { get; set; }
        public DateOnly? EffectiveTo { get; set; }
        public string? ChangeReason { get; set; }
        public string? Citation { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public DateTimeOffset? SupersededAt { get; set; }

        /// <summary>replaced, discarded or rejected.</summary>
        public string? SupersededReason { get; set; }

        /// <summary>The reject or withdraw reason (3 to 500), required when discarded or rejected.</summary>
        public string? SupersededNote { get; set; }

        public Guid? SupersededByVersionId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.kpi_target (M069; spec 5.1, C-14, F-20): a KPI's target for one <see cref="SiteId"/> or org-wide (null);
    /// <see cref="Value"/> &gt;= 0; <see cref="Direction"/> higher_is_better | lower_is_better (from the KPI direction at set
    /// time). Never edited: a change is a new row plus <see cref="EffectiveTo"/> on the previous one, set once (WW001
    /// <see cref="Run6ReportingValues.TargetFinal"/> / <see cref="Run6ReportingValues.TargetEffectiveToOnce"/>; the other
    /// columns WW003). One open target per KPI and scope (<see cref="Run6ReportingValues.TargetOpenUnique"/>, 23505). No
    /// asset-class targets this run.
    /// </summary>
    public partial class KpiTarget : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid KpiDefinitionId { get; set; }
        public Guid? SiteId { get; set; }
        public decimal Value { get; set; }
        public string Direction { get; set; } = default!;
        public DateOnly EffectiveFrom { get; set; }
        public DateOnly? EffectiveTo { get; set; }
        public string? Note { get; set; }
        public Guid SetBy { get; set; }
        public DateTimeOffset SetAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.kpi_snapshot (M069; spec 6.1, A3, K281): APPEND-ONLY (SELECT and INSERT only; tg_reject_update, WW001). One computed
    /// value of a KPI for a scope (site, or all with no <see cref="SiteId"/>) and a closed period; the
    /// <see cref="KpiDefinitionVersionId"/> in force on <see cref="PeriodEnd"/> (same KPI, composite key). <see cref="Value"/>
    /// or a <see cref="ReasonCode"/>, exactly one (23514 <see cref="Run6ReportingValues.SnapshotValue"/>). A recompute is a new
    /// row naming <see cref="SupersedesId"/> (same KPI, scope and period: WW001
    /// <see cref="Run6ReportingValues.SnapshotSupersedesKey"/>) with a <see cref="ComputeReason"/>. Current = the row no other
    /// row supersedes (<see cref="Run6ReportingValues.SnapshotSupersedesUnique"/>,
    /// <see cref="Run6ReportingValues.SnapshotFirstUnique"/>: a 23505 in the job means already computed).
    /// </summary>
    public partial class KpiSnapshot : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid KpiDefinitionId { get; set; }
        public Guid KpiDefinitionVersionId { get; set; }

        /// <summary>site or all.</summary>
        public string ScopeKind { get; set; } = default!;

        public Guid? SiteId { get; set; }

        /// <summary>day, week or month.</summary>
        public string PeriodKind { get; set; } = default!;

        public DateOnly PeriodStart { get; set; }
        public DateOnly PeriodEnd { get; set; }
        public decimal? Numerator { get; set; }
        public decimal? Denominator { get; set; }
        public decimal? Value { get; set; }

        /// <summary>not_available, not_set_up, no_data or restricted; set exactly when <see cref="Value"/> is null.</summary>
        public string? ReasonCode { get; set; }

        /// <summary>JSON object text (jsonb): counts of the excluded records by kind.</summary>
        public string Excluded { get; set; } = "{}";

        public int ExcludedCount { get; set; }
        public int NotAvailableCount { get; set; }
        public DateTimeOffset ComputedAt { get; set; }
        public string? ComputeReason { get; set; }
        public Guid? SupersedesId { get; set; }
        public Guid? JobRunId { get; set; }

        /// <summary>M070: the MTBF failure count (RPT-10); null for every other KPI (&gt;= 0, 23514 <see cref="Run6ReportingValues.SnapshotFailureCount"/>).</summary>
        public int? FailureCount { get; set; }

        /// <summary>
        /// M070: JSON object text (jsonb) or null: the per-kind (dq_open_count, RPT-18) or per-category (cost_budget_variance,
        /// RPT-27) figures kept as computed (23514 <see cref="Run6ReportingValues.SnapshotBreakdown"/>).
        /// </summary>
        public string? Breakdown { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.report_budget (M070; RPT-27, D7, D22; retained, retire only): a budget for one <see cref="SiteId"/>, one site-local
    /// month (<see cref="PeriodStart"/> = the first day, 23514 <see cref="Run6ReportingValues.BudgetPeriodFirstOfMonth"/>) and one
    /// <see cref="Category"/> (labor | parts | other; "total" is derived, never stored), optionally for one
    /// <see cref="AssetClassId"/> (null = the site line). <see cref="AmountUsd"/> numeric(14,2) &gt;= 0 (the service refuses a
    /// third decimal, 422, since the column would round it). One live row per site, month, category and class
    /// (<see cref="Run6ReportingValues.BudgetLiveUnique"/>, 23505 = 409). Never edited: a change retires the previous row FIRST
    /// and inserts the new one in the same unit of work (the live unique index is not deferrable). Only the retirement columns
    /// change, once (WW001 <see cref="Run6ReportingValues.BudgetFinal"/> / <see cref="Run6ReportingValues.BudgetRetiredFinal"/>;
    /// the other columns WW003); retired exactly with when, who and why (23514 <see cref="Run6ReportingValues.BudgetRetired"/>).
    /// Never deleted (WW002). Cost data: reports.administer or reports.view PLUS work_orders.view_costs at the site.
    /// </summary>
    public partial class ReportBudget : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }
        public DateOnly PeriodStart { get; set; }

        /// <summary>labor, parts or other.</summary>
        public string Category { get; set; } = default!;

        public Guid? AssetClassId { get; set; }
        public decimal AmountUsd { get; set; }
        public string? Note { get; set; }
        public Guid SetBy { get; set; }
        public DateTimeOffset SetAt { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetiredReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.saved_report (M071; RPT-02, spec 8.1, D11; retained, retire only): a builder definition, never data.
    /// <see cref="Name"/> 1 to 80, unique per <see cref="OwnerUserId"/> among active rows ignoring case
    /// (<see cref="Run6ReportingValues.SavedReportNameUnique"/>, 23505 = 409 report_name_taken). <see cref="Spec"/> a JSON object
    /// (never SQL) of at most 20 480 bytes (23514 <see cref="Run6ReportingValues.SavedReportSpecSize"/>), validated against the
    /// catalog allow-list on every write and run. <see cref="Visibility"/> private | shared (the audience is
    /// <see cref="ReportShare"/>); <see cref="State"/> active | retired, retired exactly with when, who and why (23514
    /// <see cref="Run6ReportingValues.SavedReportRetired"/>), and a retirement is final (WW001
    /// <see cref="Run6ReportingValues.SavedReportRetiredFinal"/>). Owner immutable (WW003). Never deleted (WW002).
    /// </summary>
    public partial class SavedReport : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid OwnerUserId { get; set; }
        public string Name { get; set; } = default!;
        public string? Description { get; set; }
        public string DatasetCode { get; set; } = default!;
        public string? BaseReportCode { get; set; }

        /// <summary>JSON object text (jsonb): the validated builder spec, grammar <see cref="SpecVersion"/>.</summary>
        public string Spec { get; set; } = "{}";

        public int SpecVersion { get; set; } = 1;
        public string Visibility { get; set; } = Run6ReportingValues.VisibilityPrivate;
        public string State { get; set; } = Run6ReportingValues.StateActive;
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetiredReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.dashboard (M071; RPT-19, RPT-22, RPT-20, spec 9.1; retained, retire only). <see cref="Kind"/> role_default | custom |
    /// personal_copy | operations_leader: an organization dashboard (role_default, operations_leader) has no
    /// <see cref="OwnerUserId"/> and is shared; the others name their owner (23514 <see cref="Run6ReportingValues.DashboardOwner"/>).
    /// <see cref="RoleId"/> exactly for a role_default (<see cref="Run6ReportingValues.DashboardRole"/>); one active role default
    /// per role and one active operations-leader page per organization (23505). <see cref="CopiedFromId"/> required for a
    /// personal_copy, which is never shared (<see cref="Run6ReportingValues.DashboardVisibility"/>). <see cref="Layout"/> a JSON
    /// object of at most 8 KB. A role default or the operations-leader page is never retired (WW001
    /// <see cref="Run6ReportingValues.DashboardProtected"/> = 409 dashboard_protected); a retirement is final (WW001
    /// <see cref="Run6ReportingValues.DashboardRetiredFinal"/>). Kind, owner, role and copied_from immutable (WW003).
    /// </summary>
    public partial class Dashboard : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Kind { get; set; } = default!;
        public Guid? OwnerUserId { get; set; }
        public Guid? RoleId { get; set; }
        public string Name { get; set; } = default!;
        public string? Description { get; set; }
        public Guid? CopiedFromId { get; set; }

        /// <summary>JSON object text (jsonb): {columns, order}.</summary>
        public string Layout { get; set; } = "{}";

        public string Visibility { get; set; } = Run6ReportingValues.VisibilityPrivate;
        public string State { get; set; } = Run6ReportingValues.StateActive;
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetiredReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.dashboard_tile (M071; spec 9.1): <see cref="TileKind"/> kpi | report | list | note with exactly the reference of its
    /// kind (23514 <see cref="Run6ReportingValues.TileRefMatchesKind"/>: kpi = <see cref="KpiDefinitionId"/>; report =
    /// <see cref="SavedReportId"/> OR <see cref="ReportCode"/>; list = <see cref="ListCode"/>; note = <see cref="NoteText"/>).
    /// <see cref="Position"/> unique among the live tiles of a dashboard (<see cref="Run6ReportingValues.TilePositionUnique"/>, not
    /// deferrable: reorder through free positions). Removed with <see cref="RemovedAt"/> and <see cref="RemovedBy"/>, once (WW001
    /// <see cref="Run6ReportingValues.TileRemovedFinal"/>). The live tile cap is rule data (reporting.dashboard.max_tiles). The
    /// dashboard, kind and references are immutable (WW003).
    /// </summary>
    public partial class DashboardTile : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid DashboardId { get; set; }
        public string TileKind { get; set; } = default!;
        public Guid? KpiDefinitionId { get; set; }
        public Guid? SavedReportId { get; set; }
        public string? ReportCode { get; set; }
        public string? ListCode { get; set; }
        public string? NoteText { get; set; }

        /// <summary>JSON object text (jsonb): site, period, show_target, size (at most 2 KB).</summary>
        public string Options { get; set; } = "{}";

        public int Position { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.report_share (M071; RPT-02, RPT-22, spec 8.1): one audience line of a <see cref="SavedReportId"/> OR a
    /// <see cref="DashboardId"/> (23514 <see cref="Run6ReportingValues.ShareOneTarget"/>); <see cref="ShareKind"/> role
    /// (<see cref="RoleId"/>) | site (<see cref="SiteId"/>, a narrowing of the audience that never grants data; 23514
    /// <see cref="Run6ReportingValues.ShareKindCheck"/>). One live line per target, kind and role or site
    /// (<see cref="Run6ReportingValues.ShareLiveUnique"/>). Unshare = <see cref="RemovedAt"/> and <see cref="RemovedBy"/>, once;
    /// never edited otherwise (WW001 <see cref="Run6ReportingValues.ShareFinal"/>; the other columns WW003).
    /// </summary>
    public partial class ReportShare : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid? SavedReportId { get; set; }
        public Guid? DashboardId { get; set; }
        public string ShareKind { get; set; } = default!;
        public Guid? RoleId { get; set; }
        public Guid? SiteId { get; set; }
        public Guid SharedBy { get; set; }
        public DateTimeOffset SharedAt { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.kpi_alert_rule (M071; RPT-04, D9, A5, spec 5.2; retained, retire only): a threshold alert on one KPI for one
    /// <see cref="SiteId"/> or all the owner's sites (null: evaluated per site). <see cref="Name"/> 2 to 80 unique among live
    /// rules ignoring case (<see cref="Run6ReportingValues.AlertRuleNameUnique"/>, 409 alert_rule_name_taken).
    /// <see cref="Comparison"/> below | above (a fixed <see cref="Threshold"/>, required) | below_target | above_target (the
    /// effective kpi_target at evaluation, no threshold) (23514 <see cref="Run6ReportingValues.AlertRuleThreshold"/>).
    /// <see cref="CooldownHours"/> &gt;= 1 (bounds are rule data). <see cref="State"/> active | paused (with
    /// <see cref="PausedReason"/>) | retired (with when, who and why); a retirement is final (WW001
    /// <see cref="Run6ReportingValues.AlertRuleRetiredFinal"/>). <see cref="LastState"/> ok | breached and
    /// <see cref="LastFiredAt"/>: fire once per crossing. KPI and owner immutable (WW003). Never deleted (WW002).
    /// </summary>
    public partial class KpiAlertRule : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid KpiDefinitionId { get; set; }
        public Guid? SiteId { get; set; }
        public string Name { get; set; } = default!;
        public string Comparison { get; set; } = default!;
        public decimal? Threshold { get; set; }
        public string PeriodKind { get; set; } = Run6ReportingValues.PeriodDay;
        public int CooldownHours { get; set; } = 24;
        public string State { get; set; } = Run6ReportingValues.StateActive;
        public string LastState { get; set; } = Run6ReportingValues.AlertLastOk;
        public DateTimeOffset? LastFiredAt { get; set; }
        public string? PausedReason { get; set; }
        public Guid OwnerUserId { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetiredReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.kpi_alert_recipient (M071; spec 5.2): a USER of a rule (no address column exists). One live line per rule and user
    /// (<see cref="Run6ReportingValues.AlertRecipientLiveUnique"/>). Removed with <see cref="RemovedAt"/> and
    /// <see cref="RemovedBy"/>, once; never edited otherwise (WW001 <see cref="Run6ReportingValues.AlertRecipientFinal"/>).
    /// </summary>
    public partial class KpiAlertRecipient : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid AlertRuleId { get; set; }
        public Guid UserId { get; set; }
        public Guid AddedBy { get; set; }
        public DateTimeOffset AddedAt { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.kpi_alert_firing (M071; spec 5.2): APPEND-ONLY (SELECT and INSERT only; tg_reject_update, WW001). One evaluation that
    /// fired (or was <see cref="SuppressedByCooldown"/>) for a rule, a scope (<see cref="SiteId"/>; null = the organization rollup)
    /// and a closed period, naming the current <see cref="KpiSnapshotId"/> and the <see cref="KpiDefinitionVersionId"/> in force;
    /// <see cref="Value"/>, <see cref="ThresholdApplied"/> and <see cref="Comparison"/> as evaluated. <see cref="DedupeKey"/>
    /// (kpi_alert:{rule}:{site}:{period}) unique per organization (<see cref="Run6ReportingValues.AlertFiringDedupeUnique"/>: a
    /// 23505 in the job means already fired). Skipped recipients' ids ride in the audit payload, never here.
    /// </summary>
    public partial class KpiAlertFiring : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid AlertRuleId { get; set; }
        public Guid KpiSnapshotId { get; set; }
        public Guid KpiDefinitionVersionId { get; set; }
        public Guid? SiteId { get; set; }
        public string PeriodKind { get; set; } = default!;
        public DateOnly PeriodStart { get; set; }
        public DateOnly PeriodEnd { get; set; }
        public string Comparison { get; set; } = default!;
        public decimal Value { get; set; }
        public decimal ThresholdApplied { get; set; }
        public string DedupeKey { get; set; } = default!;
        public DateTimeOffset FiredAt { get; set; }
        public int NotificationCount { get; set; }
        public int SkippedCount { get; set; }
        public bool SuppressedByCooldown { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.report_schedule (M072; RPT-03, RPT-21, D12; retained, retire only). <see cref="Kind"/> report_delivery |
    /// executive_summary; exactly one of <see cref="SavedReportId"/> or <see cref="DashboardId"/>
    /// (<see cref="Run6ReportingValues.ScheduleOneSource"/>); <see cref="Frequency"/> daily | weekly (<see cref="DayOfWeek"/> 1-7,
    /// ISO) | monthly (<see cref="DayOfMonth"/> 1-28 or <see cref="LastDay"/>) (<see cref="Run6ReportingValues.ScheduleCadence"/>);
    /// <see cref="TimeOfDay"/> whole minutes in the organization zone; <see cref="Format"/> csv (saved reports only) | print_link.
    /// <see cref="NextRunLocal"/> is organization-zone wall time. Name unique among non-retired schedules
    /// (<see cref="Run6ReportingValues.ScheduleNameUnique"/>, 409 schedule_name_taken). A retirement is final (WW001
    /// <see cref="Run6ReportingValues.ScheduleRetiredFinal"/>). Kind, owner, created_* immutable (WW003). Never deleted (WW002).
    /// </summary>
    public partial class ReportSchedule : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Name { get; set; } = default!;
        public string Kind { get; set; } = Run6ReportingValues.ScheduleKindReport;
        public Guid? SavedReportId { get; set; }
        public Guid? DashboardId { get; set; }
        public string Frequency { get; set; } = default!;
        public short? DayOfWeek { get; set; }
        public short? DayOfMonth { get; set; }
        public bool LastDay { get; set; }
        public TimeOnly TimeOfDay { get; set; }
        public string Format { get; set; } = default!;
        public string State { get; set; } = Run6ReportingValues.StateActive;
        public string? PausedReason { get; set; }
        public Guid OwnerUserId { get; set; }
        public DateTime? NextRunLocal { get; set; }
        public DateTimeOffset? LastRunAt { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public string? RetiredReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.report_schedule_recipient (M072; RS3): a USER of a schedule (no address column). Removed once with
    /// <see cref="RemovedReason"/> recipient_inactive | access_lost (the job; <see cref="RemovedBy"/> null) | removed_by_owner
    /// (<see cref="RemovedBy"/> named); never edited otherwise (WW001 <see cref="Run6ReportingValues.ScheduleRecipientFinal"/>).
    /// One live line per schedule and user (<see cref="Run6ReportingValues.ScheduleRecipientLiveUnique"/>).
    /// </summary>
    public partial class ReportScheduleRecipient : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid ScheduleId { get; set; }
        public Guid UserId { get; set; }
        public Guid AddedBy { get; set; }
        public DateTimeOffset AddedAt { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public Guid? RemovedBy { get; set; }
        public string? RemovedReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.report_schedule_run (M072; D26; retained): the claim row of one schedule and <see cref="PeriodKey"/>. Claim with
    /// INSERT ... ON CONFLICT ON CONSTRAINT <see cref="Run6ReportingValues.ScheduleRunPeriodUnique"/> DO NOTHING before building
    /// anything. <see cref="Status"/> claimed > completed | failed; a stale claim may be re-claimed; failed > claimed once with
    /// <see cref="Attempt"/> + 1 (at most 2); a completed run never changes (WW001 <see cref="Run6ReportingValues.ScheduleRunFinal"/>,
    /// <see cref="Run6ReportingValues.ScheduleRunTransition"/>). <see cref="ErrorType"/> is a type code only.
    /// </summary>
    public partial class ReportScheduleRun : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid ScheduleId { get; set; }
        public string PeriodKey { get; set; } = default!;
        public string Status { get; set; } = Run6ReportingValues.RunClaimed;
        public short Attempt { get; set; } = 1;
        public DateTimeOffset ClaimedAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public int RecipientCount { get; set; }
        public int DeliveredCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public string? ErrorType { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.report_delivery (M072; D12, D21): APPEND-ONLY (SELECT and INSERT; tg_reject_update, tg_reject_delete; K323: no DELETE
    /// grant, retention 400 days recorded, purge left to an owner-run path) (record type <see cref="Run6ReportingValues.RecordTypeReportDelivery"/>). One recipient
    /// outcome: <see cref="Status"/> delivered | skipped_inactive | skipped_no_access | failed with <see cref="ReasonCode"/>
    /// exactly when not delivered; <see cref="Method"/> in_app | email_enqueued | csv_file (required when delivered);
    /// <see cref="RowCount"/> and <see cref="ContentHash"/> (SHA-256 hex), NEVER the rows; a skipped row holds no content.
    /// <see cref="ScheduleId"/> and <see cref="RunId"/> are null for a "Send now". Unique per run, recipient and method
    /// (<see cref="Run6ReportingValues.DeliveryOnceUnique"/>).
    /// </summary>
    public partial class ReportDelivery : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid? ScheduleId { get; set; }
        public Guid? RunId { get; set; }
        public Guid RecipientUserId { get; set; }
        public Guid? SavedReportId { get; set; }
        public Guid? DashboardId { get; set; }
        public string? PeriodKey { get; set; }
        public string? Method { get; set; }
        public string Status { get; set; } = default!;
        public string? ReasonCode { get; set; }
        public int? RowCount { get; set; }
        public string? ContentHash { get; set; }
        public Guid? FileId { get; set; }
        public bool CostIncluded { get; set; }
        public Guid? NotificationId { get; set; }
        public DateTimeOffset DeliveredAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.webhook_subscription (M072; PLT-30, D17, C-09; retained, revoke only). <see cref="EventTypes"/> a non-empty subset of
    /// <see cref="Run6ReportingValues.WebhookEventTypes"/>; <see cref="SiteIds"/> null (all the account's sites) or a narrowing;
    /// <see cref="TargetUrl"/> https only, stored for the consumer's tooling and NEVER called. The secret is stored only as
    /// Data Protection ciphertext (<see cref="SecretProtected"/>; HMAC needs the secret, so it is never hashed) with
    /// <see cref="SecretLast4"/> and <see cref="SecretVersion"/>; null exactly when revoked (revoke destroys it). A rotation bumps
    /// <see cref="SecretVersion"/> by one (WW001 <see cref="Run6ReportingValues.WebhookRotation"/>); a revocation is final (WW001
    /// <see cref="Run6ReportingValues.WebhookRevokedFinal"/>). Name unique among non-revoked
    /// (<see cref="Run6ReportingValues.WebhookNameUnique"/>, 409 webhook_name_taken). service_account_id immutable (WW003).
    /// </summary>
    public partial class WebhookSubscription : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Name { get; set; } = default!;
        public Guid ServiceAccountId { get; set; }
        public string[] EventTypes { get; set; } = [];
        public Guid[]? SiteIds { get; set; }
        public string? TargetUrl { get; set; }
        public byte[]? SecretProtected { get; set; }
        public string SecretLast4 { get; set; } = default!;
        public int SecretVersion { get; set; } = 1;
        public int ReplayWindowSeconds { get; set; } = 300;
        public int RetryLimit { get; set; } = 5;
        public string State { get; set; } = Run6ReportingValues.StateActive;
        public string? PausedReason { get; set; }
        public DateTimeOffset? RevokedAt { get; set; }
        public Guid? RevokedBy { get; set; }
        public string? RevokeReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.webhook_event (M072; A9): APPEND-ONLY signed outbox (SELECT and INSERT; tg_reject_update, tg_reject_delete), retention
    /// 90 days recorded, no DELETE (K323) (record type <see cref="Run6ReportingValues.RecordTypeWebhookEvent"/>). <see cref="Seq"/> monotonic per subscription
    /// (allocated from <see cref="WebhookCursor.LastSeq"/>; <see cref="Run6ReportingValues.WebhookEventSeqUnique"/>); one event
    /// per subscription, type and <see cref="SourceRef"/> (<see cref="Run6ReportingValues.WebhookEventSourceUnique"/>: 23505 =
    /// already emitted). <see cref="Payload"/> is thin JSON (at most 4 KB; never cost, names or free text);
    /// <see cref="Signature"/> "t=&lt;unix&gt;,v1=&lt;hex HMAC-SHA256&gt;" signed with <see cref="SecretVersion"/>.
    /// </summary>
    public partial class WebhookEvent : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SubscriptionId { get; set; }
        public long Seq { get; set; }
        public string EventType { get; set; } = default!;
        public string SourceRef { get; set; } = default!;
        public Guid? SiteId { get; set; }
        public string SubjectKind { get; set; } = default!;
        public Guid SubjectId { get; set; }
        public DateTimeOffset OccurredAt { get; set; }
        public string Payload { get; set; } = "{}";
        public string PayloadSha256 { get; set; } = default!;
        public string Signature { get; set; } = default!;
        public DateTimeOffset SignedAt { get; set; }
        public int SecretVersion { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.webhook_delivery_log (M072): APPEND-ONLY (SELECT and INSERT; tg_reject_update, tg_reject_delete), retention 400 days recorded,
    /// no DELETE (K323) (record type <see cref="Run6ReportingValues.RecordTypeWebhookDeliveryLog"/>). One pull (<see cref="FromSeq"/> to
    /// <see cref="ToSeq"/>, <see cref="EventCount"/>), acknowledgement or per-event outcome (<see cref="EventSeq"/>; by seq, not
    /// by key: an event is purged first). Never the payload, an IP address or a URL. A requeue names who and why.
    /// </summary>
    public partial class WebhookDeliveryLog : ITenantOwned
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SubscriptionId { get; set; }
        public string Outcome { get; set; } = default!;
        public long? EventSeq { get; set; }
        public long? FromSeq { get; set; }
        public long? ToSeq { get; set; }
        public int EventCount { get; set; }
        public int? AttemptNo { get; set; }
        public Guid? ServiceAccountId { get; set; }
        public Guid? ApiKeyId { get; set; }
        public Guid? RequeuedBy { get; set; }
        public string? Reason { get; set; }
        public short? HttpStatus { get; set; }
        public DateTimeOffset At { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
    }

    /// <summary>
    /// app.webhook_cursor (M072; retained): one row per subscription (<see cref="Run6ReportingValues.WebhookCursorUnique"/>).
    /// <see cref="LastSeq"/> is the seq allocator (UPDATE ... SET last_seq = last_seq + 1, row_version = row_version + 1
    /// RETURNING last_seq); <see cref="AuditSeqEmitted"/> the fan-out position in the organization audit chain. Forward only
    /// (WW001 <see cref="Run6ReportingValues.WebhookCursorForward"/>).
    /// </summary>
    public partial class WebhookCursor : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid SubscriptionId { get; set; }
        public long LastSeq { get; set; }
        public long LastServedSeq { get; set; }
        public long LastAckedSeq { get; set; }
        public long AuditSeqEmitted { get; set; }
        public DateTimeOffset? LastPollAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.onboarding_progress (M072; PLT-54, A10, C-11; retained): ONE row per organization
    /// (<see cref="Run6ReportingValues.OnboardingOrgUnique"/>, 409 onboarding_sequence_exists). <see cref="State"/> draft | done
    /// (completed exactly with when and who); <see cref="ChosenKinds"/> a subset of <see cref="Run6ReportingValues.OnboardingKinds"/>;
    /// <see cref="Skips"/> a JSON object of per-kind skip choices (at most 4 KB); <see cref="CurrentStep"/> 1-7;
    /// <see cref="StartedBy"/> the owner of the draft (immutable). A done row changes only by a reset to draft with a reason
    /// (WW001 <see cref="Run6ReportingValues.OnboardingDoneFinal"/>).
    /// </summary>
    public partial class OnboardingProgress : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string State { get; set; } = Run6ReportingValues.OnboardingDraft;
        public string[] ChosenKinds { get; set; } = [];
        public string Skips { get; set; } = "{}";
        public short CurrentStep { get; set; } = 1;
        public Guid StartedBy { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public Guid? CompletedBy { get; set; }
        public DateTimeOffset? ResetAt { get; set; }
        public Guid? ResetBy { get; set; }
        public string? ResetReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// platform.organization columns added by M072 (PLT-32, D19, A8). <see cref="OrgKind"/> production | sandbox, set once at
    /// provisioning (WW003 <see cref="Run6ReportingValues.OrgKindImmutable"/>); the sandbox columns are null on a production
    /// organization (<see cref="Run6ReportingValues.OrgSandboxFields"/>). ww_app may read only org_kind and sandbox_seed_state:
    /// project them, never load the whole entity as ww_app.
    /// </summary>
    public partial class Organization
    {
        public string OrgKind { get; set; } = Run6ReportingValues.OrgKindProduction;
        public Guid? SandboxParentOrgId { get; set; }
        public string? SandboxSeedState { get; set; }
        public DateTimeOffset? SandboxLastResetAt { get; set; }
    }

    /// <summary>
    /// app.stock_transaction.override_reason (M073; CO-R6-7 item 1, CSE-R5-25): the negative-stock override reason stored on the
    /// ledger row (3 to 500 characters whenever <see cref="NegativeOverride"/> is true: 23514
    /// <see cref="Run6ReportingValues.StockOverrideReason"/>, new rows only); <see cref="ReasonText"/> keeps the movement reason.
    /// </summary>
    public partial class StockTransaction
    {
        public string? OverrideReason { get; set; }
    }

    /// <summary>
    /// app.report_delivery.site_ids and prices_included (M074; CSE-R6-04): the delivery-time site set of a delivered CSV (null on rows
    /// written before M074, then opening the file needs the current scope to cover every site of the organization) and whether
    /// purchasing price columns were in it. Opening the stored file re-checks the recipient's current scope against both.
    /// </summary>
    public partial class ReportDelivery
    {
        public Guid[]? SiteIds { get; set; }
        public bool PricesIncluded { get; set; }
    }

    /// <summary>The constraint names and CHECK vocabularies of M069, M070, M071, M072 and M073.</summary>
    public static class Run6ReportingValues
    {
        public const string KpiCodeUnique = "uq_kpi_definition_code";
        public const string KpiNeedsCostUnit = "ck_kpi_definition_needs_cost_unit";
        public const string KpiRetired = "ck_kpi_definition_retired";
        public const string KpiPlatformDefault = "ck_kpi_definition_platform_default";

        /// <summary>WW001 label of tg_kpi_definition_guard.</summary>
        public const string KpiRetiredFinal = "ck_kpi_definition_retired_final";

        public const string KpiVersionNoUnique = "uq_kpi_version_no";
        public const string KpiVersionOneDraft = "ux_kpi_version_one_draft";
        public const string KpiVersionEffectiveUnique = "ux_kpi_version_effective";
        public const string KpiVersionChangeReason = "ck_kpi_version_change_reason";
        public const string KpiVersionApproved = "ck_kpi_version_approved";
        public const string KpiVersionApprover = "ck_kpi_version_approver";
        public const string KpiVersionSeparateApprover = "ck_kpi_version_separate_approver";
        public const string KpiVersionSuperseded = "ck_kpi_version_superseded";
        public const string KpiVersionSupersededNote = "ck_kpi_version_superseded_note";

        /// <summary>WW001 labels of tg_kpi_version_guard.</summary>
        public const string KpiVersionInsert = "ck_kpi_version_insert";
        public const string KpiVersionTransition = "ck_kpi_version_transition";
        public const string KpiVersionFinal = "ck_kpi_version_final";
        public const string KpiVersionEffectiveToOnce = "ck_kpi_version_effective_to_once";

        public const string TargetOpenUnique = "ux_kpi_target_open";

        /// <summary>WW001 labels of tg_kpi_target_guard.</summary>
        public const string TargetFinal = "ck_kpi_target_final";
        public const string TargetEffectiveToOnce = "ck_kpi_target_effective_to_once";

        public const string SnapshotScope = "ck_kpi_snapshot_scope";
        public const string SnapshotValue = "ck_kpi_snapshot_value";
        public const string SnapshotComputeReason = "ck_kpi_snapshot_compute_reason";
        public const string SnapshotSupersedesUnique = "ux_kpi_snapshot_supersedes";
        public const string SnapshotFirstUnique = "ux_kpi_snapshot_first";

        /// <summary>WW001 label of tg_kpi_snapshot_rules.</summary>
        public const string SnapshotSupersedesKey = "ck_kpi_snapshot_supersedes_key";

        // kpi_definition.family
        public const string FamilyWork = "work";
        public const string FamilyPm = "pm";
        public const string FamilyReliability = "reliability";
        public const string FamilyCost = "cost";
        public const string FamilyInventory = "inventory";
        public const string FamilyPurchasing = "purchasing";
        public const string FamilyDataQuality = "data_quality";
        public const string FamilyCompliance = "compliance";
        public static readonly IReadOnlyList<string> Families =
            [FamilyWork, FamilyPm, FamilyReliability, FamilyCost, FamilyInventory, FamilyPurchasing, FamilyDataQuality, FamilyCompliance];

        // kpi_definition.unit
        public const string UnitPercent = "percent";
        public const string UnitCount = "count";
        public const string UnitHours = "hours";
        public const string UnitDays = "days";
        public const string UnitUsd = "usd";
        public const string UnitRatio = "ratio";
        public static readonly IReadOnlyList<string> Units = [UnitPercent, UnitCount, UnitHours, UnitDays, UnitUsd, UnitRatio];

        // kpi_definition.direction (A3)
        public const string DirectionUp = "up";
        public const string DirectionDown = "down";
        public const string DirectionNone = "none";
        public static readonly IReadOnlyList<string> Directions = [DirectionUp, DirectionDown, DirectionNone];

        // kpi_definition.grain
        public const string GrainSitePeriod = "site_period";
        public const string GrainSite = "site";
        public const string GrainAssetClass = "asset_class";
        public const string GrainPriority = "priority";
        public const string GrainAsset = "asset";
        public const string GrainPart = "part";
        public static readonly IReadOnlyList<string> Grains = [GrainSitePeriod, GrainSite, GrainAssetClass, GrainPriority, GrainAsset, GrainPart];

        // kpi_definition_version.status and superseded_reason
        public const string VersionDraft = "draft";
        public const string VersionApproved = "approved";
        public const string VersionSuperseded = "superseded";
        public static readonly IReadOnlyList<string> VersionStatuses = [VersionDraft, VersionApproved, VersionSuperseded];
        public const string SupersededReplaced = "replaced";
        public const string SupersededDiscarded = "discarded";
        public const string SupersededRejected = "rejected";
        public static readonly IReadOnlyList<string> SupersededReasons = [SupersededReplaced, SupersededDiscarded, SupersededRejected];

        // kpi_target.direction (C-14: up -> higher_is_better, down -> lower_is_better)
        public const string TargetHigherIsBetter = "higher_is_better";
        public const string TargetLowerIsBetter = "lower_is_better";
        public static readonly IReadOnlyList<string> TargetDirections = [TargetHigherIsBetter, TargetLowerIsBetter];

        // kpi_snapshot.scope_kind, period_kind, reason_code
        public const string ScopeSite = "site";
        public const string ScopeAll = "all";
        public static readonly IReadOnlyList<string> ScopeKinds = [ScopeSite, ScopeAll];
        public const string PeriodDay = "day";
        public const string PeriodWeek = "week";
        public const string PeriodMonth = "month";
        public static readonly IReadOnlyList<string> PeriodKinds = [PeriodDay, PeriodWeek, PeriodMonth];
        public const string ReasonNotAvailable = "not_available";
        public const string ReasonNotSetUp = "not_set_up";
        public const string ReasonNoData = "no_data";
        public const string ReasonRestricted = "restricted";
        public static readonly IReadOnlyList<string> ReasonCodes = [ReasonNotAvailable, ReasonNotSetUp, ReasonNoData, ReasonRestricted];

        // M070: kpi_snapshot additions
        public const string SnapshotFailureCount = "ck_kpi_snapshot_failure_count";
        public const string SnapshotBreakdown = "ck_kpi_snapshot_breakdown";

        // M070: report_budget (RPT-27)
        public const string BudgetLiveUnique = "ux_report_budget_live";
        public const string BudgetPeriodFirstOfMonth = "ck_report_budget_period_first_of_month";
        public const string BudgetRetired = "ck_report_budget_retired";

        /// <summary>WW001 labels of tg_report_budget_guard.</summary>
        public const string BudgetFinal = "ck_report_budget_final";
        public const string BudgetRetiredFinal = "ck_report_budget_retired_final";

        // report_budget.category ("total" is derived, never stored)
        public const string BudgetLabor = "labor";
        public const string BudgetParts = "parts";
        public const string BudgetOther = "other";
        public static readonly IReadOnlyList<string> BudgetCategories = [BudgetLabor, BudgetParts, BudgetOther];

        /// <summary>The site-aware data-quality read of RPT-18 (security_invoker; open and acknowledged items, no detail column).</summary>
        public const string DataQualityFactsView = "reporting.v_data_quality_facts";

        // M071: shared vocabularies of saved_report, dashboard and kpi_alert_rule
        public const string VisibilityPrivate = "private";
        public const string VisibilityShared = "shared";
        public static readonly IReadOnlyList<string> Visibilities = [VisibilityPrivate, VisibilityShared];
        public const string StateActive = "active";
        public const string StatePaused = "paused";
        public const string StateRetired = "retired";

        /// <summary>saved_report.state and dashboard.state.</summary>
        public static readonly IReadOnlyList<string> RetireStates = [StateActive, StateRetired];

        /// <summary>kpi_alert_rule.state.</summary>
        public static readonly IReadOnlyList<string> AlertRuleStates = [StateActive, StatePaused, StateRetired];

        // M071: saved_report (RPT-02)
        public const string SavedReportNameUnique = "ux_saved_report_name";
        public const string SavedReportSpecSize = "ck_saved_report_spec_size";
        public const string SavedReportRetired = "ck_saved_report_retired";

        /// <summary>WW001 label of tg_saved_report_guard.</summary>
        public const string SavedReportRetiredFinal = "ck_saved_report_retired_final";

        /// <summary>The spec size cap of ck_saved_report_spec_size (bytes of the JSON text): a storage bound, not a rule.</summary>
        public const int SavedReportSpecMaxBytes = 20480;

        // M071: dashboard (RPT-19, RPT-22, RPT-20)
        public const string DashboardRoleDefaultUnique = "ux_dashboard_role_default";
        public const string DashboardOpsLeaderUnique = "ux_dashboard_ops_leader";
        public const string DashboardOwnerNameUnique = "ux_dashboard_owner_name";
        public const string DashboardOwner = "ck_dashboard_owner";
        public const string DashboardRole = "ck_dashboard_role";
        public const string DashboardCopiedFrom = "ck_dashboard_copied_from";
        public const string DashboardVisibility = "ck_dashboard_visibility";
        public const string DashboardLayoutSize = "ck_dashboard_layout_size";
        public const string DashboardRetired = "ck_dashboard_retired";

        /// <summary>WW001 labels of tg_dashboard_guard.</summary>
        public const string DashboardProtected = "ck_dashboard_protected";
        public const string DashboardRetiredFinal = "ck_dashboard_retired_final";

        /// <summary>The layout size cap of ck_dashboard_layout_size (bytes of the JSON text): a storage bound, not a rule.</summary>
        public const int DashboardLayoutMaxBytes = 8192;

        // dashboard.kind
        public const string DashboardRoleDefault = "role_default";
        public const string DashboardCustom = "custom";
        public const string DashboardPersonalCopy = "personal_copy";
        public const string DashboardOperationsLeader = "operations_leader";
        public static readonly IReadOnlyList<string> DashboardKinds = [DashboardRoleDefault, DashboardCustom, DashboardPersonalCopy, DashboardOperationsLeader];

        // M071: dashboard_tile
        public const string TileRefMatchesKind = "ck_tile_ref_matches_kind";
        public const string TileOptionsSize = "ck_dashboard_tile_options_size";
        public const string TileRemoved = "ck_dashboard_tile_removed";
        public const string TilePositionUnique = "ux_dashboard_tile_position";

        /// <summary>WW001 label of tg_dashboard_tile_guard.</summary>
        public const string TileRemovedFinal = "ck_dashboard_tile_removed_final";

        /// <summary>The options size cap of ck_dashboard_tile_options_size (bytes of the JSON text): a storage bound, not a rule.</summary>
        public const int TileOptionsMaxBytes = 2048;

        // dashboard_tile.tile_kind
        public const string TileKpi = "kpi";
        public const string TileReport = "report";
        public const string TileList = "list";
        public const string TileNote = "note";
        public static readonly IReadOnlyList<string> TileKinds = [TileKpi, TileReport, TileList, TileNote];

        // M071: report_share
        public const string ShareOneTarget = "ck_report_share_one_target";
        public const string ShareKindCheck = "ck_report_share_kind";
        public const string ShareRemoved = "ck_report_share_removed";
        public const string ShareLiveUnique = "ux_report_share_live";

        /// <summary>WW001 label of tg_report_share_guard.</summary>
        public const string ShareFinal = "ck_report_share_final";

        // report_share.share_kind
        public const string ShareRole = "role";
        public const string ShareSite = "site";
        public static readonly IReadOnlyList<string> ShareKinds = [ShareRole, ShareSite];

        // M071: kpi_alert_rule (RPT-04)
        public const string AlertRuleNameUnique = "ux_kpi_alert_rule_name";
        public const string AlertRuleThreshold = "ck_kpi_alert_rule_threshold";
        public const string AlertRulePaused = "ck_kpi_alert_rule_paused";
        public const string AlertRuleRetired = "ck_kpi_alert_rule_retired";

        /// <summary>WW001 label of tg_kpi_alert_rule_guard.</summary>
        public const string AlertRuleRetiredFinal = "ck_kpi_alert_rule_retired_final";

        // kpi_alert_rule.comparison (entry RPT-04): below / above use the fixed threshold; *_target read the effective kpi_target
        public const string AlertBelow = "below";
        public const string AlertAbove = "above";
        public const string AlertBelowTarget = "below_target";
        public const string AlertAboveTarget = "above_target";
        public static readonly IReadOnlyList<string> AlertComparisons = [AlertBelow, AlertAbove, AlertBelowTarget, AlertAboveTarget];

        // kpi_alert_rule.last_state
        public const string AlertLastOk = "ok";
        public const string AlertLastBreached = "breached";
        public static readonly IReadOnlyList<string> AlertLastStates = [AlertLastOk, AlertLastBreached];

        // M071: kpi_alert_recipient and kpi_alert_firing
        public const string AlertRecipientLiveUnique = "ux_kpi_alert_recipient_live";
        public const string AlertRecipientRemoved = "ck_kpi_alert_recipient_removed";

        /// <summary>WW001 label of tg_kpi_alert_recipient_guard.</summary>
        public const string AlertRecipientFinal = "ck_kpi_alert_recipient_final";

        public const string AlertFiringDedupeUnique = "uq_kpi_alert_firing_dedupe";
        public const string AlertFiringPeriod = "ck_kpi_alert_firing_period";

        // M071: platform.import_template.target_kind additions (PLT-31, RPT-27)
        public const string ImportKpiTargets = "kpi_targets";
        public const string ImportReportBudgets = "report_budgets";

        // M072: report_schedule (RPT-03, RPT-21)
        public const string ScheduleNameUnique = "ux_report_schedule_name";
        public const string ScheduleOneSource = "ck_report_schedule_one_source";
        public const string ScheduleCadence = "ck_report_schedule_cadence";
        public const string ScheduleFormat = "ck_report_schedule_format";
        public const string ScheduleExecutive = "ck_report_schedule_executive";
        public const string SchedulePaused = "ck_report_schedule_paused";
        public const string ScheduleRetired = "ck_report_schedule_retired";

        /// <summary>WW001 label of tg_report_schedule_guard.</summary>
        public const string ScheduleRetiredFinal = "ck_report_schedule_retired_final";

        // report_schedule.kind
        public const string ScheduleKindReport = "report_delivery";
        public const string ScheduleKindExecutiveSummary = "executive_summary";
        public static readonly IReadOnlyList<string> ScheduleKinds = [ScheduleKindReport, ScheduleKindExecutiveSummary];

        // report_schedule.frequency
        public const string FrequencyDaily = "daily";
        public const string FrequencyWeekly = "weekly";
        public const string FrequencyMonthly = "monthly";
        public static readonly IReadOnlyList<string> ScheduleFrequencies = [FrequencyDaily, FrequencyWeekly, FrequencyMonthly];

        /// <summary>The highest day_of_month a monthly schedule may name (later days use last_day): a CHECK bound.</summary>
        public const int ScheduleMaxDayOfMonth = 28;

        // report_schedule.format
        public const string FormatCsv = "csv";
        public const string FormatPrintLink = "print_link";
        public static readonly IReadOnlyList<string> ScheduleFormats = [FormatCsv, FormatPrintLink];

        /// <summary>report_schedule.state.</summary>
        public static readonly IReadOnlyList<string> ScheduleStates = [StateActive, StatePaused, StateRetired];

        // M072: report_schedule_recipient
        public const string ScheduleRecipientLiveUnique = "ux_report_schedule_recipient_live";
        public const string ScheduleRecipientRemoved = "ck_report_schedule_recipient_removed";

        /// <summary>WW001 label of tg_report_schedule_recipient_guard.</summary>
        public const string ScheduleRecipientFinal = "ck_report_schedule_recipient_final";

        // report_schedule_recipient.removed_reason
        public const string RecipientRemovedInactive = "recipient_inactive";
        public const string RecipientRemovedAccessLost = "access_lost";
        public const string RecipientRemovedByOwner = "removed_by_owner";
        public static readonly IReadOnlyList<string> RecipientRemovedReasons = [RecipientRemovedInactive, RecipientRemovedAccessLost, RecipientRemovedByOwner];

        // M072: report_schedule_run (the claim row)
        public const string ScheduleRunPeriodUnique = "uq_report_schedule_run_period";
        public const string ScheduleRunFinished = "ck_report_schedule_run_finished";
        public const string ScheduleRunCounts = "ck_report_schedule_run_counts";

        /// <summary>WW001 labels of tg_report_schedule_run_guard.</summary>
        public const string ScheduleRunFinal = "ck_report_schedule_run_final";
        public const string ScheduleRunTransition = "ck_report_schedule_run_transition";

        /// <summary>The attempt CHECK bound: a failed run is retried once.</summary>
        public const int ScheduleRunMaxAttempts = 2;

        // report_schedule_run.status
        public const string RunClaimed = "claimed";
        public const string RunCompleted = "completed";
        public const string RunFailed = "failed";
        public static readonly IReadOnlyList<string> RunStatuses = [RunClaimed, RunCompleted, RunFailed];

        // M072: report_delivery
        public const string DeliveryOnceUnique = "ux_report_delivery_once";
        public const string DeliveryRun = "ck_report_delivery_run";
        public const string DeliverySource = "ck_report_delivery_source";
        public const string DeliveryReason = "ck_report_delivery_reason";
        public const string DeliveryDelivered = "ck_report_delivery_delivered";
        public const string DeliverySkippedEmpty = "ck_report_delivery_skipped_empty";
        public const string DeliveryFile = "ck_report_delivery_file";

        // report_delivery.method
        public const string MethodInApp = "in_app";
        public const string MethodEmailEnqueued = "email_enqueued";
        public const string MethodCsvFile = "csv_file";
        public static readonly IReadOnlyList<string> DeliveryMethods = [MethodInApp, MethodEmailEnqueued, MethodCsvFile];

        // report_delivery.status
        public const string DeliveryDeliveredStatus = "delivered";
        public const string DeliverySkippedInactive = "skipped_inactive";
        public const string DeliverySkippedNoAccess = "skipped_no_access";
        public const string DeliveryFailed = "failed";
        public static readonly IReadOnlyList<string> DeliveryStatuses = [DeliveryDeliveredStatus, DeliverySkippedInactive, DeliverySkippedNoAccess, DeliveryFailed];

        // report_delivery.reason_code (skipped_inactive: recipient_inactive; skipped_no_access: access_lost | no_source_access;
        // failed: schedule_retired | source_retired | file_failed | export_too_large)
        public const string ReasonRecipientInactive = "recipient_inactive";
        public const string ReasonAccessLost = "access_lost";
        public const string ReasonNoSourceAccess = "no_source_access";
        public const string ReasonScheduleRetired = "schedule_retired";
        public const string ReasonSourceRetired = "source_retired";
        public const string ReasonFileFailed = "file_failed";
        public const string ReasonExportTooLarge = "export_too_large";

        /// <summary>R4_05: report_schedule_run.error_type of a run failed because the saved report's site filter names no active site of the organization.</summary>
        public const string ReasonSiteUnknown = "site_unknown";
        public static readonly IReadOnlyList<string> DeliveryReasons =
            [ReasonRecipientInactive, ReasonAccessLost, ReasonNoSourceAccess, ReasonScheduleRetired, ReasonSourceRetired, ReasonFileFailed, ReasonExportTooLarge];

        // M072: webhook_subscription (PLT-30)
        public const string WebhookNameUnique = "ux_webhook_subscription_name";
        public const string WebhookPaused = "ck_webhook_subscription_paused";
        public const string WebhookRevoked = "ck_webhook_subscription_revoked";
        public const string WebhookSecret = "ck_webhook_subscription_secret";

        /// <summary>WW001 labels of tg_webhook_subscription_guard.</summary>
        public const string WebhookRevokedFinal = "ck_webhook_subscription_revoked_final";
        public const string WebhookRotation = "ck_webhook_subscription_rotation";

        /// <summary>webhook_subscription.state (suspended is derived, never stored).</summary>
        public const string StateRevoked = "revoked";
        public static readonly IReadOnlyList<string> WebhookStates = [StateActive, StatePaused, StateRevoked];

        // webhook event types (A9; the CHECK of webhook_subscription.event_types and webhook_event.event_type)
        public const string EventWorkOrderClosed = "workorder.closed";
        public const string EventRequestCreated = "request.created";
        public const string EventPmOverdue = "pm.overdue";
        public const string EventKpiAlert = "kpi.alert";
        public const string EventWorkOrderCreated = "workorder.created";
        public const string EventWorkOrderStatusChanged = "workorder.status_changed";
        public static readonly IReadOnlyList<string> WebhookEventTypes =
            [EventWorkOrderClosed, EventRequestCreated, EventPmOverdue, EventKpiAlert, EventWorkOrderCreated, EventWorkOrderStatusChanged];

        // M072: webhook_event, webhook_delivery_log, webhook_cursor
        public const string WebhookEventSeqUnique = "uq_webhook_event_seq";
        public const string WebhookEventSourceUnique = "uq_webhook_event_source";
        public const string WebhookEventPayloadSize = "ck_webhook_event_payload_size";

        /// <summary>The payload size cap of ck_webhook_event_payload_size (bytes of the JSON text): a storage bound, not a rule.</summary>
        public const int WebhookEventPayloadMaxBytes = 4096;

        public const string WebhookLogRange = "ck_webhook_delivery_log_range";
        public const string WebhookLogRequeued = "ck_webhook_delivery_log_requeued";

        // webhook_delivery_log.outcome
        public const string OutcomeServed = "served";
        public const string OutcomeAcknowledged = "acknowledged";
        public const string OutcomeWithheldScope = "withheld_scope";
        public const string OutcomeWithheldSite = "withheld_site";
        public const string OutcomeSuppressedPaused = "suppressed_paused";
        public const string OutcomeSuppressedSandbox = "suppressed_sandbox";
        public const string OutcomeSuppressedPushUnavailable = "suppressed_push_unavailable";
        public const string OutcomeDead = "dead";
        public const string OutcomeRequeued = "requeued";
        public static readonly IReadOnlyList<string> WebhookOutcomes =
            [OutcomeServed, OutcomeAcknowledged, OutcomeWithheldScope, OutcomeWithheldSite, OutcomeSuppressedPaused, OutcomeSuppressedSandbox,
             OutcomeSuppressedPushUnavailable, OutcomeDead, OutcomeRequeued];

        public const string WebhookCursorUnique = "uq_webhook_cursor_subscription";
        public const string WebhookCursorBounds = "ck_webhook_cursor_bounds";

        /// <summary>WW001 label of tg_webhook_cursor_guard.</summary>
        public const string WebhookCursorForward = "ck_webhook_cursor_forward";

        // M072: onboarding_progress (PLT-54, A10)
        public const string OnboardingOrgUnique = "uq_onboarding_progress_org";
        public const string OnboardingDone = "ck_onboarding_progress_done";
        public const string OnboardingReset = "ck_onboarding_progress_reset";
        public const string OnboardingSkipsSize = "ck_onboarding_progress_skips_size";

        /// <summary>WW001 label of tg_onboarding_progress_guard.</summary>
        public const string OnboardingDoneFinal = "ck_onboarding_progress_done_final";

        public const string OnboardingDraft = "draft";
        public const string OnboardingDoneState = "done";
        public static readonly IReadOnlyList<string> OnboardingStates = [OnboardingDraft, OnboardingDoneState];

        /// <summary>onboarding_progress.chosen_kinds: the five import template kinds of the steps (people are invited, not imported).</summary>
        public static readonly IReadOnlyList<string> OnboardingKinds = ["asset_classes", "locations", "assets", "parts", "vendors"];

        /// <summary>The step CHECK bound (seven steps, W1 maximum).</summary>
        public const int OnboardingMaxStep = 7;

        // M072: platform.organization (PLT-32, D19, A8)
        public const string OrgKindCheck = "ck_organization_org_kind";
        public const string OrgSandboxFields = "ck_organization_sandbox_fields";

        /// <summary>WW003 label (org_kind, sandbox_parent_org_id set once) and WW001 label (a sandbox is for a production org) of tg_organization_kind_guard.</summary>
        public const string OrgKindImmutable = "ck_organization_org_kind_immutable";
        public const string OrgSandboxParent = "ck_organization_sandbox_parent";

        public const string OrgKindProduction = "production";
        public const string OrgKindSandbox = "sandbox";
        public static readonly IReadOnlyList<string> OrgKinds = [OrgKindProduction, OrgKindSandbox];

        // platform.organization.sandbox_seed_state
        public const string SandboxSeeding = "seeding";
        public const string SandboxReady = "ready";
        public const string SandboxResetting = "resetting";
        public const string SandboxResetFailed = "reset_failed";
        public static readonly IReadOnlyList<string> SandboxSeedStates = [SandboxSeeding, SandboxReady, SandboxResetting, SandboxResetFailed];

        // platform.tenant_lifecycle_event.event_kind additions and app.outbox_message.status addition (A8)
        public const string LifecycleSandboxCreated = "sandbox_created";
        public const string LifecycleSandboxReset = "sandbox_reset";
        public const string OutboxSuppressed = "suppressed";

        // M072: BI read-only access (RPT-24, A1)
        public const string BiRole = "ww_reporting";
        public const string BiCurrentOrgFunction = "reporting.current_bi_org";
        public const string BiRegisterFunction = "reporting.register_bi_login";
        public const string BiUnregisterFunction = "reporting.unregister_bi_login";
        public const string BiReadPolicy = "ww_bi_read";
        public const string BiLoginRole = "ck_bi_login_role";
        public const string BiLoginInstalledOnly = "ck_bi_login_installed_only";
        public const string BiLoginOneOrg = "ck_bi_login_one_org";
        public static readonly IReadOnlyList<string> BiViews =
            ["reporting.bi_work_orders", "reporting.bi_pm_cycles", "reporting.bi_assets", "reporting.bi_downtime", "reporting.bi_kpi_snapshots"];

        /// <summary>The base tables carrying a ww_bi_read policy and a column grant to ww_reporting.</summary>
        public static readonly IReadOnlyList<string> BiBaseTables =
            ["app.work_order", "app.pm_cycle", "app.pm_instance", "app.asset", "app.asset_status_event", "app.location_closure", "app.site",
             "app.kpi_definition", "app.kpi_definition_version", "app.kpi_snapshot"];

        // record types (system-seed.json record_types)
        public const string RecordTypeReportSchedule = "report_schedule";
        public const string RecordTypeReportDelivery = "report_delivery";
        public const string RecordTypeWebhookEvent = "webhook_event";
        public const string RecordTypeWebhookDeliveryLog = "webhook_delivery_log";

        // M073: CO-R6-7 carry-over constraints
        public const string StockOverrideReason = "ck_stock_transaction_override_reason";

        /// <summary>WW003 label of app.tg_po_receipt_line_rules (M073): expires_on never changes after the insert.</summary>
        public const string ReceiptLineExpiresOn = "ck_po_receipt_line_expires_on";

        // M074: Run 6 Gate 4 (CSE-R6-04, CSE-R6-26)
        public const string ReportDeliverySiteIds = "ck_report_delivery_site_ids";

        /// <summary>WW003 label of app.tg_kpi_definition_guard (M074): needs_cost may be set, never cleared.</summary>
        public const string KpiNeedsCostOneWay = "ck_kpi_definition_needs_cost_one_way";

        /// <summary>The read-only orphan list of fk_asset_bom_line_part (security_invoker, ww_app).</summary>
        public const string BomLineOrphanPartsView = "reporting.v_bom_line_orphan_parts";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M069, M070 and M071 reporting tables (hand-written). Runs right after <see cref="HandWrittenModelRun5R4"/>. Every
    /// numeric is decimal; jsonb columns are JSON text. The database also enforces the same-KPI composite keys (snapshot
    /// version, superseded_by_version_id); the model maps the (org_id, id) keys.
    /// </summary>
    public static class HandWrittenModelRun6Reporting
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

        private static void AppendOnly<T>(ModelBuilder modelBuilder, string table, Action<EntityTypeBuilder<T>>? extra = null)
            where T : class, ITenantOwned
        {
            modelBuilder.Entity<T>(e =>
            {
                e.ToTable(table, "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(T).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("now()");
                extra?.Invoke(e);
            });
        }

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            Table<KpiDefinition>(modelBuilder, "kpi_definition", e =>
            {
                e.Property(x => x.RetiredAt).HasColumnType("timestamptz");
                e.HasIndex(x => new { x.OrgId, x.Code }).IsUnique().HasDatabaseName(Run6ReportingValues.KpiCodeUnique);
                Fk<KpiDefinition, AppUser>(e, nameof(KpiDefinition.RetiredBy));
            });
            Table<KpiDefinitionVersion>(modelBuilder, "kpi_definition_version", e =>
            {
                e.Property(x => x.Parameters).HasColumnType("jsonb");
                e.Property(x => x.EffectiveFrom).HasColumnType("date");
                e.Property(x => x.EffectiveTo).HasColumnType("date");
                e.Property(x => x.ApprovedAt).HasColumnType("timestamptz");
                e.Property(x => x.SupersededAt).HasColumnType("timestamptz");
                e.HasIndex(x => new { x.OrgId, x.KpiDefinitionId, x.VersionNo }).IsUnique().HasDatabaseName(Run6ReportingValues.KpiVersionNoUnique);
                Fk<KpiDefinitionVersion, KpiDefinition>(e, nameof(KpiDefinitionVersion.KpiDefinitionId));
                Fk<KpiDefinitionVersion, AppUser>(e, nameof(KpiDefinitionVersion.ApprovedBy));
                Fk<KpiDefinitionVersion, KpiDefinitionVersion>(e, nameof(KpiDefinitionVersion.SupersededByVersionId));
            });
            Table<KpiTarget>(modelBuilder, "kpi_target", e =>
            {
                e.Property(x => x.Value).HasColumnType("numeric(18,4)");
                e.Property(x => x.EffectiveFrom).HasColumnType("date");
                e.Property(x => x.EffectiveTo).HasColumnType("date");
                e.Property(x => x.SetAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                Fk<KpiTarget, KpiDefinition>(e, nameof(KpiTarget.KpiDefinitionId));
                Fk<KpiTarget, Site>(e, nameof(KpiTarget.SiteId));
                Fk<KpiTarget, AppUser>(e, nameof(KpiTarget.SetBy));
            });
            AppendOnly<KpiSnapshot>(modelBuilder, "kpi_snapshot", e =>
            {
                e.Property(x => x.PeriodStart).HasColumnType("date");
                e.Property(x => x.PeriodEnd).HasColumnType("date");
                e.Property(x => x.Numerator).HasColumnType("numeric(18,4)");
                e.Property(x => x.Denominator).HasColumnType("numeric(18,4)");
                e.Property(x => x.Value).HasColumnType("numeric(18,4)");
                e.Property(x => x.Excluded).HasColumnType("jsonb");
                e.Property(x => x.Breakdown).HasColumnType("jsonb");
                e.Property(x => x.ComputedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                Fk<KpiSnapshot, KpiDefinition>(e, nameof(KpiSnapshot.KpiDefinitionId));
                Fk<KpiSnapshot, KpiDefinitionVersion>(e, nameof(KpiSnapshot.KpiDefinitionVersionId));
                Fk<KpiSnapshot, Site>(e, nameof(KpiSnapshot.SiteId));
                Fk<KpiSnapshot, KpiSnapshot>(e, nameof(KpiSnapshot.SupersedesId));
            });
            Table<ReportBudget>(modelBuilder, "report_budget", e =>
            {
                e.Property(x => x.PeriodStart).HasColumnType("date");
                e.Property(x => x.AmountUsd).HasColumnType("numeric(14,2)");
                e.Property(x => x.SetAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.RetiredAt).HasColumnType("timestamptz");
                Fk<ReportBudget, Site>(e, nameof(ReportBudget.SiteId));
                Fk<ReportBudget, AssetClass>(e, nameof(ReportBudget.AssetClassId));
                Fk<ReportBudget, AppUser>(e, nameof(ReportBudget.SetBy));
                Fk<ReportBudget, AppUser>(e, nameof(ReportBudget.RetiredBy));
            });

            // M071 (Run 6 R3): saved reports, dashboards, tiles, shares and KPI alerts
            Table<SavedReport>(modelBuilder, "saved_report", e =>
            {
                e.Property(x => x.Spec).HasColumnType("jsonb");
                e.Property(x => x.RetiredAt).HasColumnType("timestamptz");
                Fk<SavedReport, AppUser>(e, nameof(SavedReport.OwnerUserId));
                Fk<SavedReport, AppUser>(e, nameof(SavedReport.RetiredBy));
            });
            Table<Dashboard>(modelBuilder, "dashboard", e =>
            {
                e.Property(x => x.Layout).HasColumnType("jsonb");
                e.Property(x => x.RetiredAt).HasColumnType("timestamptz");
                Fk<Dashboard, AppUser>(e, nameof(Dashboard.OwnerUserId));
                Fk<Dashboard, Role>(e, nameof(Dashboard.RoleId));
                Fk<Dashboard, Dashboard>(e, nameof(Dashboard.CopiedFromId));
                Fk<Dashboard, AppUser>(e, nameof(Dashboard.RetiredBy));
            });
            Table<DashboardTile>(modelBuilder, "dashboard_tile", e =>
            {
                e.Property(x => x.Options).HasColumnType("jsonb");
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<DashboardTile, Dashboard>(e, nameof(DashboardTile.DashboardId));
                Fk<DashboardTile, KpiDefinition>(e, nameof(DashboardTile.KpiDefinitionId));
                Fk<DashboardTile, SavedReport>(e, nameof(DashboardTile.SavedReportId));
                Fk<DashboardTile, AppUser>(e, nameof(DashboardTile.RemovedBy));
            });
            Table<ReportShare>(modelBuilder, "report_share", e =>
            {
                e.Property(x => x.SharedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<ReportShare, SavedReport>(e, nameof(ReportShare.SavedReportId));
                Fk<ReportShare, Dashboard>(e, nameof(ReportShare.DashboardId));
                Fk<ReportShare, Role>(e, nameof(ReportShare.RoleId));
                Fk<ReportShare, Site>(e, nameof(ReportShare.SiteId));
                Fk<ReportShare, AppUser>(e, nameof(ReportShare.SharedBy));
                Fk<ReportShare, AppUser>(e, nameof(ReportShare.RemovedBy));
            });
            Table<KpiAlertRule>(modelBuilder, "kpi_alert_rule", e =>
            {
                e.Property(x => x.Threshold).HasColumnType("numeric(18,4)");
                e.Property(x => x.LastFiredAt).HasColumnType("timestamptz");
                e.Property(x => x.RetiredAt).HasColumnType("timestamptz");
                Fk<KpiAlertRule, KpiDefinition>(e, nameof(KpiAlertRule.KpiDefinitionId));
                Fk<KpiAlertRule, Site>(e, nameof(KpiAlertRule.SiteId));
                Fk<KpiAlertRule, AppUser>(e, nameof(KpiAlertRule.OwnerUserId));
                Fk<KpiAlertRule, AppUser>(e, nameof(KpiAlertRule.RetiredBy));
            });
            Table<KpiAlertRecipient>(modelBuilder, "kpi_alert_recipient", e =>
            {
                e.Property(x => x.AddedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<KpiAlertRecipient, KpiAlertRule>(e, nameof(KpiAlertRecipient.AlertRuleId));
                Fk<KpiAlertRecipient, AppUser>(e, nameof(KpiAlertRecipient.UserId));
                Fk<KpiAlertRecipient, AppUser>(e, nameof(KpiAlertRecipient.AddedBy));
                Fk<KpiAlertRecipient, AppUser>(e, nameof(KpiAlertRecipient.RemovedBy));
            });
            AppendOnly<KpiAlertFiring>(modelBuilder, "kpi_alert_firing", e =>
            {
                e.Property(x => x.PeriodStart).HasColumnType("date");
                e.Property(x => x.PeriodEnd).HasColumnType("date");
                e.Property(x => x.Value).HasColumnType("numeric(18,4)");
                e.Property(x => x.ThresholdApplied).HasColumnType("numeric(18,4)");
                e.Property(x => x.FiredAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.HasIndex(x => new { x.OrgId, x.DedupeKey }).IsUnique().HasDatabaseName(Run6ReportingValues.AlertFiringDedupeUnique);
                Fk<KpiAlertFiring, KpiAlertRule>(e, nameof(KpiAlertFiring.AlertRuleId));
                Fk<KpiAlertFiring, KpiSnapshot>(e, nameof(KpiAlertFiring.KpiSnapshotId));
                Fk<KpiAlertFiring, KpiDefinitionVersion>(e, nameof(KpiAlertFiring.KpiDefinitionVersionId));
                Fk<KpiAlertFiring, Site>(e, nameof(KpiAlertFiring.SiteId));
            });

            // M072 (Run 6 R4): schedules and deliveries, webhooks, onboarding, organization kind
            Table<ReportSchedule>(modelBuilder, "report_schedule", e =>
            {
                e.Property(x => x.TimeOfDay).HasColumnType("time");
                e.Property(x => x.NextRunLocal).HasColumnType("timestamp");
                e.Property(x => x.LastRunAt).HasColumnType("timestamptz");
                e.Property(x => x.RetiredAt).HasColumnType("timestamptz");
                Fk<ReportSchedule, SavedReport>(e, nameof(ReportSchedule.SavedReportId));
                Fk<ReportSchedule, Dashboard>(e, nameof(ReportSchedule.DashboardId));
                Fk<ReportSchedule, AppUser>(e, nameof(ReportSchedule.OwnerUserId));
                Fk<ReportSchedule, AppUser>(e, nameof(ReportSchedule.RetiredBy));
            });
            Table<ReportScheduleRecipient>(modelBuilder, "report_schedule_recipient", e =>
            {
                e.Property(x => x.AddedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.RemovedAt).HasColumnType("timestamptz");
                Fk<ReportScheduleRecipient, ReportSchedule>(e, nameof(ReportScheduleRecipient.ScheduleId));
                Fk<ReportScheduleRecipient, AppUser>(e, nameof(ReportScheduleRecipient.UserId));
                Fk<ReportScheduleRecipient, AppUser>(e, nameof(ReportScheduleRecipient.AddedBy));
                Fk<ReportScheduleRecipient, AppUser>(e, nameof(ReportScheduleRecipient.RemovedBy));
            });
            Table<ReportScheduleRun>(modelBuilder, "report_schedule_run", e =>
            {
                e.Property(x => x.ClaimedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.FinishedAt).HasColumnType("timestamptz");
                e.HasIndex(x => new { x.OrgId, x.ScheduleId, x.PeriodKey }).IsUnique().HasDatabaseName(Run6ReportingValues.ScheduleRunPeriodUnique);
                Fk<ReportScheduleRun, ReportSchedule>(e, nameof(ReportScheduleRun.ScheduleId));
            });
            AppendOnly<ReportDelivery>(modelBuilder, "report_delivery", e =>
            {
                e.Property(x => x.DeliveredAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.SiteIds).HasColumnType("uuid[]"); // M074 (CSE-R6-04)
                Fk<ReportDelivery, ReportSchedule>(e, nameof(ReportDelivery.ScheduleId));
                Fk<ReportDelivery, ReportScheduleRun>(e, nameof(ReportDelivery.RunId));
                Fk<ReportDelivery, AppUser>(e, nameof(ReportDelivery.RecipientUserId));
                Fk<ReportDelivery, SavedReport>(e, nameof(ReportDelivery.SavedReportId));
                Fk<ReportDelivery, Dashboard>(e, nameof(ReportDelivery.DashboardId));
                Fk<ReportDelivery, FileObject>(e, nameof(ReportDelivery.FileId));
                Fk<ReportDelivery, Notification>(e, nameof(ReportDelivery.NotificationId));
            });
            Table<WebhookSubscription>(modelBuilder, "webhook_subscription", e =>
            {
                e.Property(x => x.EventTypes).HasColumnType("text[]");
                e.Property(x => x.SiteIds).HasColumnType("uuid[]");
                e.Property(x => x.SecretProtected).HasColumnType("bytea");
                e.Property(x => x.RevokedAt).HasColumnType("timestamptz");
                Fk<WebhookSubscription, ServiceAccount>(e, nameof(WebhookSubscription.ServiceAccountId));
                Fk<WebhookSubscription, AppUser>(e, nameof(WebhookSubscription.RevokedBy));
            });
            AppendOnly<WebhookEvent>(modelBuilder, "webhook_event", e =>
            {
                e.Property(x => x.OccurredAt).HasColumnType("timestamptz");
                e.Property(x => x.Payload).HasColumnType("jsonb");
                e.Property(x => x.SignedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.HasIndex(x => new { x.OrgId, x.SubscriptionId, x.Seq }).IsUnique().HasDatabaseName(Run6ReportingValues.WebhookEventSeqUnique);
                e.HasIndex(x => new { x.OrgId, x.SubscriptionId, x.EventType, x.SourceRef }).IsUnique().HasDatabaseName(Run6ReportingValues.WebhookEventSourceUnique);
                Fk<WebhookEvent, WebhookSubscription>(e, nameof(WebhookEvent.SubscriptionId));
                Fk<WebhookEvent, Site>(e, nameof(WebhookEvent.SiteId));
            });
            AppendOnly<WebhookDeliveryLog>(modelBuilder, "webhook_delivery_log", e =>
            {
                e.Property(x => x.At).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                Fk<WebhookDeliveryLog, WebhookSubscription>(e, nameof(WebhookDeliveryLog.SubscriptionId));
                Fk<WebhookDeliveryLog, ServiceAccount>(e, nameof(WebhookDeliveryLog.ServiceAccountId));
                Fk<WebhookDeliveryLog, ApiKey>(e, nameof(WebhookDeliveryLog.ApiKeyId));
                Fk<WebhookDeliveryLog, AppUser>(e, nameof(WebhookDeliveryLog.RequeuedBy));
            });
            Table<WebhookCursor>(modelBuilder, "webhook_cursor", e =>
            {
                e.Property(x => x.LastPollAt).HasColumnType("timestamptz");
                e.HasIndex(x => new { x.OrgId, x.SubscriptionId }).IsUnique().HasDatabaseName(Run6ReportingValues.WebhookCursorUnique);
                Fk<WebhookCursor, WebhookSubscription>(e, nameof(WebhookCursor.SubscriptionId));
            });
            Table<OnboardingProgress>(modelBuilder, "onboarding_progress", e =>
            {
                e.Property(x => x.ChosenKinds).HasColumnType("text[]");
                e.Property(x => x.Skips).HasColumnType("jsonb");
                e.Property(x => x.CompletedAt).HasColumnType("timestamptz");
                e.Property(x => x.ResetAt).HasColumnType("timestamptz");
                e.HasIndex(x => x.OrgId).IsUnique().HasDatabaseName(Run6ReportingValues.OnboardingOrgUnique);
                Fk<OnboardingProgress, AppUser>(e, nameof(OnboardingProgress.StartedBy));
                Fk<OnboardingProgress, AppUser>(e, nameof(OnboardingProgress.CompletedBy));
                Fk<OnboardingProgress, AppUser>(e, nameof(OnboardingProgress.ResetBy));
            });
            ConfigureOrganization(modelBuilder);
        }

        /// <summary>
        /// The M072 platform.organization columns (org kind and sandbox state). Called by <see cref="Configure"/> and by
        /// PlatformDbContext, which maps the platform schema from the generated model only.
        /// </summary>
        public static void ConfigureOrganization(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Organization>(e =>
            {
                e.Property(x => x.OrgKind).HasColumnName("org_kind").HasColumnType("text");
                e.Property(x => x.SandboxParentOrgId).HasColumnName("sandbox_parent_org_id").HasColumnType("uuid");
                e.Property(x => x.SandboxSeedState).HasColumnName("sandbox_seed_state").HasColumnType("text");
                e.Property(x => x.SandboxLastResetAt).HasColumnName("sandbox_last_reset_at").HasColumnType("timestamptz");
            });
    }
}
