using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The allow-listed query of a catalog report (K299): constant SQL text owned by the definition, never built from caller input. The query
/// exposes one column per <see cref="ReportColumn"/> key (quoted camelCase aliases) plus "siteId" (null for an organization-wide report); the
/// runner wraps it with the caller's site scope, the default sort, the page and the row cap. Parameters: @all (bool, every site visible),
/// @sites (uuid[]), @site (uuid or null: the site filter), @from and @to (site-local dates or null), @now (the clock, timestamptz), plus the
/// definition's own named values. <see cref="SummarySelect"/> is a jsonb expression aggregated over <see cref="SummarySql"/> (or the query
/// itself) inside the same scope, for the counts shown above the rows.
/// </summary>
public sealed record ReportSql(string Sql, string? SummarySelect = null, string? SummarySql = null);

/// <summary>Column helpers of the report definitions.</summary>
public static class Col
{
    public const string Text = "text";
    public const string Date = "date";
    public const string DateTime = "datetime";
    public const string Number = "number";
    public const string Bool = "bool";
    public const string Id = "id";

    public static ReportColumn T(string key, string label) => new(key, label, Text);

    public static ReportColumn D(string key, string label) => new(key, label, Date);

    public static ReportColumn Dt(string key, string label) => new(key, label, DateTime);

    public static ReportColumn N(string key, string label) => new(key, label, Number);

    public static ReportColumn B(string key, string label) => new(key, label, Bool);

    public static ReportColumn I(string key, string label) => new(key, label, Id);
}
