using System.Text.Json.Nodes;

namespace Wrenchwell.Modules.Reporting.Contracts;

// Run 6 round R2a contracts (r2_contract.md sections 2 to 6): budgets (RPT-27), the data-quality dashboard (RPT-18), the typed report
// definition and the compliance reports (RPT-15, K299). The R2 error codes live in ReportingErrors (ReportingContracts.cs).

// ------------------------------------------------------------------------------------------------ report definitions (K299)

/// <summary>A column of a report: <see cref="Type"/> text | date | datetime | number | bool | id; <see cref="Cost"/> columns are absent without the cost right.</summary>
/// <remarks>Run 6 R3 (RPT-01-AC4, K250): <see cref="Price"/> columns (purchasing prices) are absent without purchasing.order or approve at every site in scope.</remarks>
public sealed record ReportColumn(string Key, string Label, string Type, bool Cost = false, bool Price = false);

/// <summary>
/// A typed catalog report (K299; RPT-15 now, RPT-01 in R3): <see cref="Code"/>, <see cref="Title"/>, <see cref="Family"/>, its columns, the
/// source area and verb a caller needs at a site (with reports.view) and the default sort. <see cref="Available"/> false is a source that is
/// not built ("Not set up", <see cref="Reason"/> and <see cref="Module"/>): never a count, a zero or a green state. <see cref="AllSites"/> a
/// report of personal data that needs the source verb at every site (conservative, RS). <see cref="OrgWide"/> rows carry no site.
/// </summary>
public sealed record ReportDefinition(
    string Code,
    string Title,
    string Family,
    IReadOnlyList<ReportColumn> Columns,
    ReportSource Source,
    string DefaultSort,
    bool Available = true,
    string? Reason = null,
    string? Module = null,
    bool AllSites = false,
    bool OrgWide = false)
{
    public string SourceArea => Source.Area;

    public string SourceVerb => Source.Verb;

    // Run 6 R3 (RPT-01, spec section 13, contract 2): the catalog report's one-paragraph description, its dataset (spec 11), the linked
    // KPI code and the export verb of the source area (every area holds "export"; RS5 C-29: the source export verb, else view)
    public string? Description { get; init; }

    public string? Dataset { get; init; }

    public string? KpiCode { get; init; }

    public string ExportVerb { get; init; } = "export";
}

/// <summary>The parameters of one report run (site filter, site-local date range, page).</summary>
public sealed record ReportQuery(Guid? SiteId, DateOnly? From, DateOnly? To, int Page, int PageSize)
{
    /// <summary>Run 14 R7 (REF-67-AC5, additive): one subject (an appliance) of a pack row source; an id the caller cannot see is the unknown 404.</summary>
    public Guid? SubjectId { get; init; }

    /// <summary>Run 13b R1 (HCF-09-AC2, F1509, additive): the as-of date a pack row source answers for (null = the site-local today of the source).</summary>
    public DateOnly? AsOf { get; init; }

    /// <summary>Run 13b R1 (F1509, additive): the other query parameters of the run (lower-case name to value), read only by a filtered pack row source.</summary>
    public IReadOnlyDictionary<string, string>? Filters { get; init; }
}

/// <summary>A compliance catalog entry as the caller may see it (filtered by the caller's verbs).</summary>
public sealed record ComplianceReportListItem(string Code, string Title, bool Available, string? Reason, string? Module, string SourceArea, string SourceVerb)
{
    /// <summary>Run 14 R7 (REF-67, additive): the formula and the inclusion rules a pack definition states (null when it states none).</summary>
    public string? FormulaText { get; init; }

    public string? RulesText { get; init; }

    /// <summary>Run 15 R8 (FDA-54, spec 3.6; additive): the definition version a pack definition states (pack data; null when it states none).</summary>
    public string? DefinitionVersion { get; init; }
}

/// <summary>
/// A report run (LIVE, never cached, D5): the visible columns, the rows of the page, <see cref="Total"/> rows in scope, <see cref="Truncated"/>
/// when more rows exist than the row cap (rule reporting.query max_rows) lets the report show, and an optional summary (counts).
/// <see cref="EmptyText"/> is the zero-row wording ("Nothing due in this window"), never "Not set up".
/// </summary>
/// <remarks>Run 6 R3 (spec 11.2, BR-RPT-33): <see cref="Notice"/> "Cost columns hidden for your role" when a cost or price column was left out.</remarks>
public sealed record ReportRunResult(string Code, string Title, bool Available, bool Live, Guid? SiteId, IReadOnlyList<ReportColumn> Columns, IReadOnlyList<JsonObject> Rows,
    int Total, bool Truncated, int Page, int PageSize, int MaxRows, JsonObject? Summary, string? EmptyText, string? Notice = null)
{
    /// <summary>Run 14 R7 (REF-67, additive): the formula and the inclusion rules the definition states (pack data; null when none).</summary>
    public string? FormulaText { get; init; }

    public string? RulesText { get; init; }

    /// <summary>Run 15 R8 (FDA-54, additive): the definition version the pack states for the definition (null when none).</summary>
    public string? DefinitionVersion { get; init; }
}

// ------------------------------------------------------------------------------------------------ budgets (RPT-27)

/// <summary>Set (or replace) the budget of a site, a site-local month (the first day) and a category. A replace needs a reason.</summary>
public sealed record ReportBudgetBody(Guid? SiteId, DateOnly? PeriodStart, string? Category, decimal? AmountUsd, string? Note, string? Reason, Guid? AssetClassId = null,
    int? RowVersion = null);

public sealed record ReportBudgetRetireBody(string? Reason, int? RowVersion = null);

public sealed record ReportBudgetView(Guid Id, Guid SiteId, string? SiteName, DateOnly PeriodStart, string Category, Guid? AssetClassId, decimal AmountUsd, string? Note,
    Guid SetBy, string? SetByName, DateTimeOffset SetAt, DateTimeOffset? RetiredAt, Guid? RetiredBy, string? RetiredReason, int RowVersion);

/// <summary>
/// One line of budget against actual: <see cref="VarianceUsd"/> = actual minus budget (positive = over budget), <see cref="VariancePct"/> =
/// variance / budget x 100 to one decimal (null with "Not available (zero budget)" when the budget is 0.00). <see cref="NotSetUp"/> when the
/// site has no budget for the month (no figure, never 0); <see cref="NoBudget"/> an actual category with no budget line (kept out of the
/// total variance, counted). <see cref="Partial"/> when parts cost is not available for <see cref="NotAvailableOrders"/> orders.
/// </summary>
public sealed record BudgetVsActualRow(string Category, string Label, decimal? BudgetUsd, decimal? ActualUsd, decimal? VarianceUsd, decimal? VariancePct, string? PercentText,
    bool NotSetUp, bool NoBudget, bool Partial, int NotAvailableOrders, string? Note);

/// <summary>
/// Budget against actual of one site for a month (or the calendar year: <see cref="Coverage"/> "budget covers m of 12 months"). Live.
/// <see cref="ExcludedOrders"/> orders flagged kpi_excluded are left out and counted.
/// </summary>
/// <remarks><see cref="SiteId"/> null = the roll-up of the caller's budget sites (K309); <see cref="ScopeLabel"/> "All sites" or "Your sites (n of m)".</remarks>
public sealed record BudgetVsActualView(Guid? SiteId, string SiteName, DateOnly PeriodStart, DateOnly PeriodEnd, string Grain, bool Live, bool NotSetUp,
    IReadOnlyList<BudgetVsActualRow> Rows, int ExcludedOrders, string? Coverage, string KpiCode, int? VersionNo, DateTimeOffset ComputedAt, string ScopeLabel);

// ------------------------------------------------------------------------------------------------ data quality (RPT-18)

public sealed record DataQualityKindCount(string Kind, string Label, int Open, int? OldestDays, string Link);

public sealed record DataQualitySiteCount(Guid? SiteId, string SiteName, int Open);

public sealed record DataQualityAgeBucket(string Key, string Label, int Open, int FromDays, int? ToDays);

/// <summary>A live work-order measure (dq_breakdown_no_code, dq_breakdown_no_time): listed only for a caller with work_orders.view (absent otherwise, never 0).</summary>
public sealed record DataQualityMeasure(string Key, string Label, int Count, IReadOnlyDictionary<string, int> Excluded, string? ExcludedText, string Link);

/// <summary>A measure that cannot be computed yet: the label says "Not set up" and why; no figure.</summary>
public sealed record DataQualityNotSetUp(string Key, string Title, string Label, string Module, string Detail);

/// <summary>
/// The data-quality dashboard (RPT-18): LIVE counts (<see cref="AsOf"/> null, <see cref="Live"/> true) by kind, site and age (site zone), the
/// acknowledged count apart, the work-order measures, the three WOM-46 tiles "Not set up" and the trend of dq.open_by_kind snapshots (as of).
/// </summary>
public sealed record DataQualityDashboardView(DateTimeOffset? AsOf, bool Live, int Open, int Acknowledged, IReadOnlyList<DataQualityKindCount> ByKind,
    IReadOnlyList<DataQualitySiteCount> BySite, IReadOnlyList<DataQualityAgeBucket> AgeBuckets, IReadOnlyList<DataQualityMeasure> Measures,
    IReadOnlyList<DataQualityNotSetUp> NotSetUp, KpiTrendView? Trend, string? TrendLabel, string? EmptyText, string ListLink);
