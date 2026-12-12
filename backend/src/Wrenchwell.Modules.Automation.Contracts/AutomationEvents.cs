namespace Wrenchwell.Modules.Automation.Contracts;

/// <summary>
/// The automation audit event catalog (Run 4 R7; Functional Spec Automation v1 section 10, fork K140; three segments module.entity.transition).
/// Exactly these fifteen names: rule events are written by the person (actor kind user), run events by the rule (actor kind rule, the run id
/// as provenance: request_id and client_operation_key "automation_run:&lt;id&gt;"), the kill switch by the person, and the run-log CSV export
/// (automation.runlog.exported, replacing the spec's shared export entry G-A2; filters and row count, never the rows). A rule's own audit
/// events are never trigger events (<see cref="AutomationTriggerEvents"/>).
/// </summary>
public static class AutomationEvents
{
    public const string RuleCreated = "automation.rule.created";
    public const string RuleEdited = "automation.rule.edited";
    public const string RuleEnabled = "automation.rule.enabled";
    public const string RuleDisabled = "automation.rule.disabled";
    public const string RuleRetired = "automation.rule.retired";
    public const string RuleTested = "automation.rule.tested";
    public const string RunExecuted = "automation.run.executed";
    public const string RunSkipped = "automation.run.skipped";
    public const string RunThrottled = "automation.run.throttled";
    public const string RunLoopBlocked = "automation.run.loopblocked";
    public const string RunFailed = "automation.run.failed";
    public const string RunDryRun = "automation.run.dryrun";
    public const string EnginePaused = "automation.engine.paused";
    public const string EngineResumed = "automation.engine.resumed";
    public const string RunLogExported = "automation.runlog.exported";
}

/// <summary>The audit entity types of the automation events (K140: rule and run; the frontend audit filter lists both).</summary>
public static class AutomationEntityTypes
{
    public const string Rule = "rule";
    public const string Run = "run";
    public const string Engine = "automation_engine";
}

/// <summary>The rule data set of the engine (K132: automation.engine version 1, orchestrator default 2026-11-06, to confirm) and its keys.</summary>
public static class AutomationRuleKeys
{
    public const string RuleSet = "automation.engine";
    public const string DepthCap = "depth_cap";
    public const string TenantRatePerMinute = "tenant_rate_per_minute";
    public const string RuleRatePerMinute = "rule_rate_per_minute";
    public const string RetryLimit = "retry_limit";
    public const string RetryBackoffSeconds = "retry_backoff_seconds";
    public const string RunlogRetentionDays = "runlog_retention_days";
    public const string SettableFields = "settable_fields";
    public const string OverdueDays = "overdue_days";
    public const string OnHoldAgeDays = "on_hold_age_days";
    public const string RepeatFailureDays = "repeat_failure_days";
    public const string DowntimeThresholdHours = "downtime_threshold_hours";
}

/// <summary>The notification types of the engine (spec 11; seeded in system-seed.json, in-app and email).</summary>
public static class AutomationNotificationTypes
{
    public const string RuleNotify = "automation_rule_notify";
    public const string ThrottleAlert = "automation_throttle_alert";
    public const string RunFailed = "automation_run_failed";
    public const string EnginePaused = "automation_engine_paused";
}

/// <summary>The record types of the retention registry (K132): rules and versions retained, the run log purge-supported.</summary>
public static class AutomationRecordTypes
{
    public const string Rule = "automation_rule";
    public const string RuleVersion = "automation_rule_version";
    public const string Run = "automation_run";
    public const string RunAction = "automation_run_action";
}

/// <summary>Stable refusal codes (top-level "code" of the problem body).</summary>
public static class AutomationCodes
{
    public const string InvalidTransition = "rule_invalid_transition";
    public const string NeedsAttention = "rule_needs_attention";
    public const string AlreadyEnabled = "rule_already_enabled";
    public const string EngineAlreadyPaused = "engine_already_paused";
    public const string EngineNotPaused = "engine_not_paused";
    public const string ScopeAllSites = "rule_scope_all_sites";
}
