using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.automation_rule (M055; Automation spec 4.1, fork K132). <see cref="Code"/> (numbering sequence automation_rule,
    /// default "R-" + 4 digits) is unique per organization and immutable (WW003); <see cref="Name"/> 3 to 120, unique among the
    /// organization's non-retired rules ignoring case (<see cref="Run4AutomationValues.RuleNameUnique"/>, 23505).
    /// <see cref="Priority"/> 0 to 9999; evaluation order (priority, created_at, id). <see cref="State"/> draft | enabled |
    /// disabled | retired (tg_a_automation_rule_state, WW001): inserted draft (or disabled for an imported rule); draft to
    /// enabled, disabled or retired; enabled to disabled or retired; disabled to enabled or retired; retired is terminal and
    /// content-frozen. <see cref="CurrentVersion"/> never goes down; <see cref="EnabledVersion"/> (null until the first enable,
    /// never above the current version) and both name versions of THIS rule through deferred keys (checked at commit).
    /// An enable (entering Enabled, or promoting the current version of an enabled rule, K136) sets
    /// <see cref="EnabledVersion"/> = <see cref="CurrentVersion"/> with a NEW <see cref="EnabledAt"/>, <see cref="EnabledBy"/>
    /// and <see cref="EnabledSnapshot"/> (jsonb object: the enabler's verbs and sites, K137); nothing else may touch them. An
    /// edit of an enabled rule adds a version and leaves <see cref="EnabledVersion"/> as it is. <see cref="SiteIds"/> null =
    /// organization-wide, else sites of the organization, each once (23503 / 23514); it must equal the current version's
    /// <see cref="AutomationRuleVersion.SiteIds"/> at commit (<see cref="Run4AutomationValues.RuleScopeCurrent"/>, WW001).
    /// <see cref="NeedsAttention"/> exactly with <see cref="NeedsAttentionReason"/>; <see cref="RetiredAt"/> and
    /// <see cref="RetiredBy"/> exactly when retired. No DELETE grant (WW002).
    /// </summary>
    public partial class AutomationRule : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public string Code { get; set; } = default!;
        public string Name { get; set; } = default!;
        public string? Description { get; set; }
        public int Priority { get; set; } = 100;
        public string State { get; set; } = Run4AutomationValues.RuleDraft;
        public int CurrentVersion { get; set; } = 1;
        public int? EnabledVersion { get; set; }
        public DateTimeOffset? EnabledAt { get; set; }
        public Guid? EnabledBy { get; set; }
        public string? EnabledSnapshot { get; set; }
        public Guid[]? SiteIds { get; set; }
        public bool NeedsAttention { get; set; }
        public string? NeedsAttentionReason { get; set; }
        public string? TemplateCode { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
        public Guid? RetiredBy { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.automation_rule_version (M055; spec 4.2, D14, K132): INSERT-ONLY (no UPDATE grant; tg_reject_update, WW001). One row
    /// per version number of a rule (<see cref="Run4AutomationValues.RuleVersionUnique"/>, 23505), numbered 1..n without gaps
    /// (tg_a_automation_rule_version_insert, WW001); a retired rule takes no new version. <see cref="TriggerEvent"/> is an
    /// AutomationTriggerEvents code. <see cref="Conditions"/>: jsonb array of {field, op, value} (op one of
    /// <see cref="Run4AutomationValues.ConditionOps"/>; 23514 otherwise); <see cref="Actions"/>: jsonb array of 1 to 3
    /// {kind, params} with kind one of <see cref="Run4AutomationValues.ActionKinds"/> (23514 otherwise).
    /// <see cref="SiteIds"/> is the scope snapshot of the version (null = organization-wide).
    /// </summary>
    public partial class AutomationRuleVersion : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RuleId { get; set; }
        public int Version { get; set; }
        public string TriggerEvent { get; set; } = default!;
        public string Conditions { get; set; } = "[]";
        public string Actions { get; set; } = default!;
        public int CooldownMinutes { get; set; }
        public bool IncludeImports { get; set; }
        public Guid[]? SiteIds { get; set; }
        public string? ChangeNote { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.automation_run (M055; spec 4.3, K132, K136, K139). APPEND-ONLY EXCEPT the progress of a pending run
    /// (tg_a_automation_run_state, WW001): only a <see cref="Outcome"/> pending row changes, and only in outcome (to executed or
    /// failed, once), reason, attempts (never down), next attempt, started/finished, error text and result; every other
    /// outcome is inserted final. A run leaves pending only when none of its actions is pending; executed needs no failed
    /// action. <see cref="RuleId"/> + <see cref="RuleVersion"/> = the version that ran. The event is
    /// <see cref="EventAuditId"/> (with <see cref="EventAuditSeq"/>) or <see cref="SyntheticEventId"/>, exactly one except a dry
    /// run on a chosen record; one non-dry-run run per (rule, event) (<see cref="Run4AutomationValues.RunEventUnique"/>, 23505).
    /// <see cref="CausedByRunId"/>: a run of the organization (checked at insert, 23503); <see cref="Depth"/> = parent depth + 1
    /// and <see cref="ChainRuleIds"/> contains the parent's chain and the parent's rule (WW001); a pending, executed or failed
    /// run's rule is never in its own chain (23514). The ENGINE NOTE: <see cref="RuleId"/> null exactly for the one row per
    /// pause period (skipped, engine_paused, <see cref="PausePeriodAt"/> = the engine state's paused_at;
    /// <see cref="Run4AutomationValues.RunPauseNoteUnique"/>). <see cref="FinishedAt"/> null exactly while pending.
    /// Purge-supported through the retention engine only (DELETE refused otherwise, WW002); a run whose action created a work
    /// order must not be stamped (it is kept with the order, fk_work_order_created_by_rule_run_id).
    /// </summary>
    public partial class AutomationRun : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid? RuleId { get; set; }
        public int? RuleVersion { get; set; }
        public string? RuleCode { get; set; }
        public string? TriggerEvent { get; set; }
        public Guid? EventAuditId { get; set; }
        public long? EventAuditSeq { get; set; }
        public string? SyntheticEventId { get; set; }
        public string? SubjectType { get; set; }
        public Guid? SubjectId { get; set; }
        public Guid? SiteId { get; set; }
        public string Outcome { get; set; } = default!;
        public string? ReasonCode { get; set; }
        public Guid? CausedByRunId { get; set; }
        public Guid[] ChainRuleIds { get; set; } = [];
        public int Depth { get; set; }
        public int Attempts { get; set; }
        public DateTimeOffset? NextAttemptAt { get; set; }
        public DateTimeOffset? StartedAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public string? ErrorText { get; set; }
        public string? Result { get; set; }
        public DateTimeOffset? PausePeriodAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.automation_run_action (M055; spec 4.4, K132): one row per action of a run (<see cref="Run4AutomationValues.RunActionUnique"/>
    /// = the idempotency key (run, index), 23505). <see cref="ActionIndex"/> 0 to 2; <see cref="State"/> pending to done, failed
    /// or skipped once; a final action never changes (tg_a_automation_run_action_state, WW001). Written and changed only while
    /// the run is pending, never for a dry run (WW001). <see cref="FinishedAt"/> null exactly while pending. Purge-supported,
    /// following its run.
    /// </summary>
    public partial class AutomationRunAction : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid RunId { get; set; }
        public short ActionIndex { get; set; }
        public string Kind { get; set; } = default!;
        public string State { get; set; } = Run4AutomationValues.ActionPending;
        public int Attempts { get; set; }
        public string? Result { get; set; }
        public string? DedupeKey { get; set; }
        public string? ErrorText { get; set; }
        public DateTimeOffset? StartedAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.automation_cursor (M055; spec 6.1, K132): the audit event cursor, one row per organization
    /// (<see cref="Run4AutomationValues.CursorUnique"/>). <see cref="LastAuditSeq"/> (the per-organization audit sequence) never
    /// goes down (WW001). <see cref="LastAuditId"/> and <see cref="LastAuditOccurredAt"/> are set together. No DELETE grant.
    /// </summary>
    public partial class AutomationCursor : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public long LastAuditSeq { get; set; }
        public Guid? LastAuditId { get; set; }
        public DateTimeOffset? LastAuditOccurredAt { get; set; }
        public DateTimeOffset? LastCycleAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.automation_engine_state (M055; spec 6.8, K132, K136): the tenant kill switch, one row per organization
    /// (<see cref="Run4AutomationValues.EngineStateUnique"/>). A pause (false to true) writes a NEW <see cref="PausedAt"/> with
    /// <see cref="PausedBy"/> (a user) and <see cref="PauseReason"/> (1 to 500); a resume (true to false) a NEW
    /// <see cref="ResumedAt"/> with <see cref="ResumedBy"/> and <see cref="ResumeReason"/>; each set changes only on its own
    /// transition (tg_a_automation_engine_state, WW001). <see cref="PausedAt"/> is the key of the pause period's one note run.
    /// No DELETE grant.
    /// </summary>
    public partial class AutomationEngineState : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public bool Paused { get; set; }
        public DateTimeOffset? PausedAt { get; set; }
        public Guid? PausedBy { get; set; }
        public string? PauseReason { get; set; }
        public DateTimeOffset? ResumedAt { get; set; }
        public Guid? ResumedBy { get; set; }
        public string? ResumeReason { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// M055 (Run 4 R7; K132, K135) addition to app.work_order: the run whose create_work_order action made the order
    /// (fk_work_order_created_by_rule_run_id, same organization). Set exactly when <see cref="Source"/> is
    /// <see cref="Run4AutomationValues.WorkOrderSourceRule"/> (<see cref="Run4AutomationValues.WorkOrderRuleProvenance"/>, 23514);
    /// written at INSERT only (WW003).
    /// </summary>
    public partial class WorkOrder
    {
        public Guid? CreatedByRuleRunId { get; set; }
    }

    /// <summary>The constraint names and values of M055.</summary>
    public static class Run4AutomationValues
    {
        /// <summary>numbering_sequence.applies_to of the rule code.</summary>
        public const string NumberingAppliesTo = "automation_rule";

        public const string RuleCodeUnique = "uq_automation_rule_code";
        public const string RuleNameUnique = "ux_automation_rule_name_live";
        public const string RuleScopeCurrent = "ctrg_automation_rule_scope_current";
        public const string RuleVersionUnique = "uq_automation_rule_version_version";
        public const string RuleCurrentVersionKey = "fk_automation_rule_current_version";
        public const string RuleEnabledVersionKey = "fk_automation_rule_enabled_version";

        /// <summary>The label of the "site of the scope is not a site of the organization" error (23503, raised by app.automation_check_sites).</summary>
        public const string RuleSitesKey = "fk_automation_rule_site_ids";

        public const string RunEventUnique = "ux_automation_run_event";
        public const string RunPauseNoteUnique = "ux_automation_run_pause_note";
        public const string RunCausedByKey = "ck_automation_run_caused_by";
        public const string RunActionUnique = "uq_automation_run_action_index";
        public const string CursorUnique = "uq_automation_cursor_org";
        public const string EngineStateUnique = "uq_automation_engine_state_org";
        public const string WorkOrderRuleProvenance = "ck_work_order_rule_provenance";
        public const string WorkOrderSourceRule = "rule";

        public const string RuleDraft = "draft";
        public const string RuleEnabled = "enabled";
        public const string RuleDisabled = "disabled";
        public const string RuleRetired = "retired";

        public const string OutcomePending = "pending";
        public const string OutcomeExecuted = "executed";
        public const string OutcomeSkipped = "skipped";
        public const string OutcomeThrottled = "throttled";
        public const string OutcomeLoopBlocked = "loop_blocked";
        public const string OutcomeFailed = "failed";
        public const string OutcomeDryRun = "dry_run";

        public const string ReasonConditionsFalse = "conditions_false";
        public const string ReasonEnginePaused = "engine_paused";
        public const string ReasonRuleDisabled = "rule_disabled";
        public const string ReasonNeedsAttention = "needs_attention";
        public const string ReasonImportExcluded = "import_excluded";
        public const string ReasonCooldown = "cooldown";
        public const string ReasonDuplicate = "duplicate";
        public const string ReasonDeniedRegulated = "denied_regulated";
        public const string ReasonDeniedSafeguard = "denied_safeguard";
        public const string ReasonDeniedScope = "denied_scope";
        public const string ReasonDeniedPermission = "denied_permission";
        public const string ReasonTenantCap = "tenant_cap";
        public const string ReasonRuleCap = "rule_cap";
        public const string ReasonSelfChain = "self_chain";
        public const string ReasonDepthCap = "depth_cap";
        public const string ReasonActionError = "action_error";
        public const string ReasonRetryExhausted = "retry_exhausted";
        public const string ReasonRecipientInactive = "recipient_inactive";
        public const string ReasonTargetInvalid = "target_invalid";

        /// <summary>Every reason_code the run CHECK accepts.</summary>
        public static readonly string[] ReasonCodes =
        [
            ReasonConditionsFalse, ReasonEnginePaused, ReasonRuleDisabled, ReasonNeedsAttention, ReasonImportExcluded, ReasonCooldown, ReasonDuplicate,
            ReasonDeniedRegulated, ReasonDeniedSafeguard, ReasonDeniedScope, ReasonDeniedPermission,
            ReasonTenantCap, ReasonRuleCap, ReasonSelfChain, ReasonDepthCap,
            ReasonActionError, ReasonRetryExhausted, ReasonRecipientInactive, ReasonTargetInvalid,
        ];

        public const string ActionNotify = "notify";
        public const string ActionAssign = "assign";
        public const string ActionSetField = "set_field";
        public const string ActionCreateWorkOrder = "create_work_order";

        /// <summary>The action kinds the version and the action log accept (K135).</summary>
        public static readonly string[] ActionKinds = [ActionNotify, ActionAssign, ActionSetField, ActionCreateWorkOrder];

        public const string ActionPending = "pending";
        public const string ActionDone = "done";
        public const string ActionFailed = "failed";
        public const string ActionSkipped = "skipped";

        /// <summary>The condition operators the version accepts (K134).</summary>
        public static readonly string[] ConditionOps = ["eq", "ne", "in", "not_in", "gt", "gte", "lt", "lte", "is_null", "is_not_null"];

        /// <summary>The longest run / action error_text (characters; never a recipient address, CSE-17).</summary>
        public const int ErrorTextMax = 500;

        /// <summary>The audit client_operation_key prefix that carries the run id on a rule action's audit rows (the run id is also the request_id).</summary>
        public const string AuditOperationKeyPrefix = "automation_run:";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M055 automation tables and the work_order provenance column (hand-written).</summary>
    public static class HandWrittenModelRun4Automation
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
            // The rule's current_version / enabled_version keys to the version table are deferred SQL keys only: declaring them
            // in the model would make EF see a cycle (rule -> version -> rule) and refuse to order the inserts.
            Table<AutomationRule>(modelBuilder, "automation_rule", e =>
            {
                e.Property(x => x.EnabledSnapshot).HasColumnType("jsonb");
                e.Property(x => x.SiteIds).HasColumnType("uuid[]");
                e.HasIndex(x => new { x.OrgId, x.Code }).IsUnique().HasDatabaseName(Run4AutomationValues.RuleCodeUnique);
                Fk<AutomationRule, AppUser>(e, nameof(AutomationRule.EnabledBy));
                Fk<AutomationRule, AppUser>(e, nameof(AutomationRule.RetiredBy));
            });
            Table<AutomationRuleVersion>(modelBuilder, "automation_rule_version", e =>
            {
                e.Property(x => x.Conditions).HasColumnType("jsonb");
                e.Property(x => x.Actions).HasColumnType("jsonb");
                e.Property(x => x.SiteIds).HasColumnType("uuid[]");
                e.HasIndex(x => new { x.OrgId, x.RuleId, x.Version }).IsUnique().HasDatabaseName(Run4AutomationValues.RuleVersionUnique);
                Fk<AutomationRuleVersion, AutomationRule>(e, nameof(AutomationRuleVersion.RuleId));
            });
            Table<AutomationRun>(modelBuilder, "automation_run", e =>
            {
                e.Property(x => x.ChainRuleIds).HasColumnType("uuid[]");
                e.Property(x => x.Result).HasColumnType("jsonb");
                Fk<AutomationRun, AutomationRule>(e, nameof(AutomationRun.RuleId));
                Fk<AutomationRun, Site>(e, nameof(AutomationRun.SiteId));
                // the version that ran: (org_id, rule_id, rule_version) -> (org_id, rule_id, version)
                e.HasOne<AutomationRuleVersion>().WithMany()
                    .HasForeignKey(x => new { x.OrgId, x.RuleId, x.RuleVersion })
                    .HasPrincipalKey(x => new { x.OrgId, x.RuleId, x.Version }).OnDelete(DeleteBehavior.NoAction);
            });
            Table<AutomationRunAction>(modelBuilder, "automation_run_action", e =>
            {
                e.Property(x => x.Result).HasColumnType("jsonb");
                e.HasIndex(x => new { x.OrgId, x.RunId, x.ActionIndex }).IsUnique().HasDatabaseName(Run4AutomationValues.RunActionUnique);
                Fk<AutomationRunAction, AutomationRun>(e, nameof(AutomationRunAction.RunId));
            });
            Table<AutomationCursor>(modelBuilder, "automation_cursor", e =>
            {
                e.HasIndex(x => x.OrgId).IsUnique().HasDatabaseName(Run4AutomationValues.CursorUnique);
            });
            Table<AutomationEngineState>(modelBuilder, "automation_engine_state", e =>
            {
                e.HasIndex(x => x.OrgId).IsUnique().HasDatabaseName(Run4AutomationValues.EngineStateUnique);
                Fk<AutomationEngineState, AppUser>(e, nameof(AutomationEngineState.PausedBy));
                Fk<AutomationEngineState, AppUser>(e, nameof(AutomationEngineState.ResumedBy));
            });
            modelBuilder.Entity<WorkOrder>(e =>
            {
                e.Property(x => x.CreatedByRuleRunId).HasColumnName("created_by_rule_run_id").HasColumnType("uuid");
                e.HasOne<AutomationRun>().WithMany().HasForeignKey(x => new { x.OrgId, x.CreatedByRuleRunId })
                    .HasPrincipalKey(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
            });
        }
    }
}
