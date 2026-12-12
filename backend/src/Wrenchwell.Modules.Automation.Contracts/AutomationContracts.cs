using System.Text.Json.Nodes;

namespace Wrenchwell.Modules.Automation.Contracts;

// Run 4 R7 (PLT-55..PLT-61; Functional Spec Automation v1 sections 4, 6, 7, 9; forks K131-K144). The API shapes of the automation routes
// (camelCase JSON). Rule bodies are read as JSON objects (Q1: name, description, priority, triggerEvent, conditions, actions, siteIds,
// includeImports, cooldownMinutes, rowVersion; or templateCode, params, name, siteIds), so an unknown action kind or an OR clause is refused
// by field (422) instead of failing to bind.

/// <summary>
/// A rule as the caller may see it, with its CURRENT version flat (K144). <see cref="EnabledVersion"/> is the version that runs (K136: an edit
/// of an enabled rule adds a version that is not enabled until enabled again). <see cref="OwnerName"/> and <see cref="CreatedByName"/> read
/// "Former user" once the person is deactivated (E14). <see cref="NeedsAttention"/>: a team, role, template or list value the rule names was
/// retired (E15); the rule does not run and cannot be enabled until it is fixed.
/// </summary>
public sealed record RuleView(
    Guid Id, string Code, string Name, string? Description, int Priority, string State, int CurrentVersion, int? EnabledVersion, string TriggerEvent,
    string TriggerEventLabel, JsonNode Conditions, JsonNode Actions, int CooldownMinutes, bool IncludeImports, Guid[]? SiteIds, IReadOnlyList<string> SiteNames,
    bool OrganizationWide, bool NeedsAttention, string? NeedsAttentionReason, string Summary, string? TemplateCode, string? LastRunOutcome, DateTimeOffset? LastRunAt,
    string OwnerName, string CreatedByName, DateTimeOffset CreatedAt, DateTimeOffset? EnabledAt, string? EnabledByName, DateTimeOffset? RetiredAt, int RowVersion);

/// <summary>GET /automation/rules/{id}/versions: one row per immutable version, newest first.</summary>
public sealed record RuleVersionView(
    int Version, string TriggerEvent, string TriggerEventLabel, JsonNode Conditions, JsonNode Actions, int CooldownMinutes, bool IncludeImports, Guid[]? SiteIds,
    bool Enabled, bool Current, string? ChangeNote, DateTimeOffset CreatedAt, string CreatedByName, string Summary);

/// <summary>A starter template (spec 6.9): shipped as data, choosing one creates a Draft rule.</summary>
public sealed record RuleTemplateView(string Code, string Name, string Description, string TriggerEvent, IReadOnlyList<string> Parameters);

/// <summary>POST /rules/{id}/enable | disable | retire.</summary>
public sealed record RuleTransitionRequest(int? RowVersion, string? Reason);

/// <summary>POST /rules/{id}/test (K139): a real past event (its audit row id) or a chosen record.</summary>
public sealed record DryRunRequest(Guid? EventAuditId, DryRunSample? Sample);

public sealed record DryRunSample(string? SubjectType, Guid? SubjectId);

public sealed record DryRunCondition(string Field, string Label, bool Matched);

public sealed record DryRunAction(int Index, string Kind, string Description, string? Refusal);

/// <summary>The dry run answer (K144): the dry_run row id, whether the rule would fire, why not, each condition and the would-be actions.</summary>
public sealed record DryRunResult(Guid RunId, string Outcome, bool WouldFire, string? ReasonCode, string TriggerEvent, string? SubjectType, Guid? SubjectId,
    IReadOnlyList<DryRunCondition> Conditions, IReadOnlyList<DryRunAction> Actions);

/// <summary>GET /automation/engine (K144): the tenant kill switch.</summary>
public sealed record EngineStateView(bool Paused, DateTimeOffset? PausedAt, string? PausedByName, string? Reason, DateTimeOffset? ResumedAt, string? ResumedByName, int RowVersion);

/// <summary>POST /automation/engine: {paused: true|false, reason} (also {action: pause|resume}).</summary>
public sealed record EngineCommand(bool? Paused, string? Action, string? Reason);

/// <summary>A row of the run log (spec 4.3, 9 scr-aut-run-log; L1): every time with the site's zone id.</summary>
public sealed record RunListItem(
    Guid Id, Guid? RuleId, string? RuleCode, string? RuleName, int? RuleVersion, string? TriggerEvent, string? TriggerEventLabel, string? EventCode, string? EventRef,
    string? SubjectType, Guid? SubjectId, string? SubjectLabel, string? SubjectNumber, Guid? SiteId, string? SiteName, string SiteTzId, string Outcome, string? ReasonCode,
    int Attempts, Guid? CausedByRunId, int Depth, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, DateTimeOffset CreatedAt, string? ErrorText);

public sealed record RunPage(IReadOnlyList<RunListItem> Items, int Total, int Page, int PageSize);

public sealed record RunActionView(int Index, string Kind, string State, string Label, int Attempts, JsonNode? Result, string? ErrorText, DateTimeOffset? FinishedAt);

/// <summary>GET /automation/runs/{id}: the row, its action log and the result (a dry run's would-be actions).</summary>
public sealed record RunDetailView(RunListItem Run, IReadOnlyList<RunActionView> Actions, JsonNode? Result, IReadOnlyList<Guid> ChainRuleIds);

/// <summary>GET /automation/runs query (ruleId, outcome, from, to, siteId; page).</summary>
public sealed record RunQuery(Guid? RuleId, string? Outcome, DateOnly? From, DateOnly? To, Guid? SiteId, Guid? SubjectId, string? TriggerEvent, int? Page, int? PageSize);

public sealed record RunLogCsv(Wrenchwell.SharedKernel.CsvStream File, int Rows);

/// <summary>GET /automation/events?limit= (K144): recent registry events the test page may rehearse against.</summary>
public sealed record RecentEventView(Guid AuditId, string EventCode, string EventLabel, string? SubjectType, Guid SubjectId, string? SubjectLabel, Guid? SiteId, DateTimeOffset OccurredAt);

// ------------------------------------------------------------------------------------------- catalog (K141, K144)

public sealed record CatalogEvent(string Code, string Label, bool Synthetic, string SubjectType);

public sealed record CatalogValue(string Code, string Label);

public sealed record CatalogField(string Field, string Label, string Type, IReadOnlyList<string> Operators, IReadOnlyList<CatalogValue> Values);

public sealed record CatalogOperator(string Op, string Label);

public sealed record CatalogAction(string Kind, string Label);

public sealed record CatalogKind(string Kind, string Label);

public sealed record CatalogSettableField(string Field, string Label);

/// <summary>Everything the rule form offers: the fixed registry, the K134 fields and operators, the four actions and the settable fields from rule data.</summary>
public sealed record AutomationCatalog(
    IReadOnlyList<CatalogEvent> Events, IReadOnlyList<CatalogField> ConditionFields, IReadOnlyList<CatalogOperator> Operators, IReadOnlyList<CatalogAction> Actions,
    IReadOnlyList<CatalogKind> NotifyRecipients, IReadOnlyList<CatalogKind> AssignTargets, IReadOnlyList<CatalogSettableField> SettableFields,
    IReadOnlyList<string> MessagePlaceholders);

/// <summary>The rule administration, run log, catalog and kill switch (the API's service; every read and write is tenant- and site-scoped).</summary>
public interface IAutomationService
{
    Task<IReadOnlyList<RuleView>> ListRulesAsync(CancellationToken ct = default);

    Task<RuleView> GetRuleAsync(Guid id, CancellationToken ct = default);

    Task<RuleView> CreateRuleAsync(JsonObject body, CancellationToken ct = default);

    Task<RuleView> EditRuleAsync(Guid id, JsonObject body, CancellationToken ct = default);

    Task<RuleView> EnableAsync(Guid id, RuleTransitionRequest req, CancellationToken ct = default);

    Task<RuleView> DisableAsync(Guid id, RuleTransitionRequest req, CancellationToken ct = default);

    Task<RuleView> RetireAsync(Guid id, RuleTransitionRequest req, CancellationToken ct = default);

    Task<IReadOnlyList<RuleVersionView>> VersionsAsync(Guid id, CancellationToken ct = default);

    Task<DryRunResult> DryRunAsync(Guid id, DryRunRequest req, CancellationToken ct = default);

    Task<IReadOnlyList<RuleTemplateView>> TemplatesAsync(CancellationToken ct = default);

    Task<AutomationCatalog> CatalogAsync(CancellationToken ct = default);

    Task<EngineStateView> EngineAsync(CancellationToken ct = default);

    Task<EngineStateView> SetEngineAsync(EngineCommand cmd, CancellationToken ct = default);

    Task<RunPage> RunsAsync(RunQuery q, CancellationToken ct = default);

    Task<RunDetailView> RunAsync(Guid id, CancellationToken ct = default);

    Task<RunLogCsv> RunsCsvAsync(RunQuery q, CancellationToken ct = default);

    Task<IReadOnlyList<RecentEventView>> RecentEventsAsync(Guid? ruleId, int? limit, CancellationToken ct = default);
}

/// <summary>The result of one engine cycle of one organization (the job logs the counts only).</summary>
public sealed record AutomationCycleResult(bool Paused, int Events, int Runs, int Executed, int Pending, int Failed, int Skipped, int Throttled, int LoopBlocked);

/// <summary>The engine (spec 6.1): one cycle of one organization in its tenant scope, as the system actor (the job host calls it).</summary>
public interface IAutomationEngine
{
    Task<AutomationCycleResult> RunCycleAsync(CancellationToken ct = default);
}
