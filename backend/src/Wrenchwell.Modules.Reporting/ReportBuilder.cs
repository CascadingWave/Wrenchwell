using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>How a spec is applied: the builder refuses what the caller may not use; a catalog or saved run leaves cost columns out (BR-RPT-33).</summary>
public enum SpecMode
{
    Builder,
    Saved,
    Catalog,
}

/// <summary>A validated, scoped query ready to run or export (every SQL fragment comes from the dataset allow-list; every value is a parameter).</summary>
public sealed class CompiledReport
{
    internal CompiledReport(ReportDataset dataset, DatasetScope scope, IReadOnlyList<OutColumn> columns, string inner, string where, IReadOnlyList<string> groups, string order,
        IReadOnlyList<Func<NpgsqlParameter>> filterParams, bool hidden, Guid? siteId, JsonObject filterSummary, bool grouped)
    {
        Grouped = grouped;
        Dataset = dataset;
        Scope = scope;
        Columns = columns;
        Inner = inner;
        Where = where;
        Groups = groups;
        Order = order;
        FilterParams = filterParams;
        Hidden = hidden;
        SiteId = siteId;
        FilterSummary = filterSummary;
    }

    public ReportDataset Dataset { get; }
    public DatasetScope Scope { get; }
    internal IReadOnlyList<OutColumn> Columns { get; }
    internal string Inner { get; }
    internal string Where { get; }
    internal IReadOnlyList<string> Groups { get; }
    internal string Order { get; }
    internal IReadOnlyList<Func<NpgsqlParameter>> FilterParams { get; }

    /// <summary>A grouped or aggregated query (one row per group).</summary>
    internal bool Grouped { get; }

    /// <summary>True when a cost or price column was left out for the caller ("Cost columns hidden for your role").</summary>
    public bool Hidden { get; }

    public Guid? SiteId { get; }

    /// <summary>
    /// CR_06: the sites an equality site filter (site parameter, site eq or in) narrows the rows to, intersected across filters; null when no
    /// such filter applies (the rows are those of the whole scope).
    /// </summary>
    public IReadOnlyList<Guid>? SiteFilter { get; internal init; }

    /// <summary>The filter summary of the audit payload (columns, operators and values; never rows).</summary>
    public JsonObject FilterSummary { get; }

    public IReadOnlyList<ReportColumn> ReportColumns => [.. Columns.Select(c => new ReportColumn(c.Key, c.Label, c.Type, c.Cost, c.Price))];
}

/// <summary>Run 7 ONB-R7-8: the counted rows of an export and the queue threshold in force (rule reporting.export queue_rows).</summary>
public sealed record ExportCount(int Total, int QueueRows)
{
    public bool OverQueue => Total > QueueRows;

    internal IReadOnlyDictionary<string, object?> Values { get; init; } = new Dictionary<string, object?>();
}

/// <summary>An output column: <see cref="Select"/> is the constant SQL of its value over the dataset row "q".</summary>
internal sealed record OutColumn(string Key, string Label, string Type, string Kind, string Select, bool Cost, bool Price);

/// <summary>
/// The one allow-listed query composer of the builder, the catalog and saved reports (RPT-02, D10, K299; contract 0 and 3). No SQL text comes
/// from the client: the spec names a dataset code, column codes, operators and values; columns and operators outside the dataset allow-list
/// are 422 (column_unknown, operator_invalid), a bad value 422 filter_value_invalid, a cost or price column without the right 422
/// column_cost_forbidden (builder) or ABSENT (a catalog or saved run; sharing never widens: the VIEWER's access applies), a site filter
/// outside the caller's sites 404. The site scope is applied INSIDE the query through ReportAccess. The row cap and the statement timeout
/// come from rule data reporting.query (max_rows, timeout_seconds: statement_timeout is SET LOCAL for the query and restored; a cancelled
/// statement answers 422 query_timeout). Exports: reporting.export max_rows is checked against the COUNT before the first byte (422
/// export_too_large with rowCount and maxRows, no event); reporting.export.created is written and COMMITTED before the stream starts.
/// </summary>
public sealed class ReportBuilder(AppDbContext db, ReportAccess gate, KpiStore store, RuleLookup rules, IClock clock, IKpiLibrary kpis, IAuditWriter audit, IRecordVisibility visibility)
{
    public const string ExportSet = "reporting.export";
    public const string ExportMaxRows = "max_rows";
    public const string ExportQueueRows = "queue_rows";
    public const string QualificationRules = "platform.identity_defaults";
    public const string QualificationWindow = "qualification.expiring_days";
    public const string HiddenNotice = "Cost columns hidden for your role";
    public const string PrintSet = "reporting.print";
    private const int MaxColumns = 30;
    private const int MaxFilters = 10;
    private const int MaxSorts = 3;
    private const int MaxAggregates = 5;
    private const int MaxInValues = 200;
    private const int MaxLastDays = 3660;
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 200;
    private const int TimeoutGraceSeconds = 5;
    private const string QueryCanceled = "57014";

    private static readonly HashSet<string> SpecKeys = new(StringComparer.Ordinal) { "dataset", "columns", "filters", "sort", "groupBy", "group_by", "aggregates", "chart", "limit" };
    private static readonly HashSet<string> ClientFns = new(StringComparer.Ordinal) { "count", "sum", "avg" };

    // ------------------------------------------------------------------------------------------------ parsing (spec 8.3 grammar v1)

    /// <summary>
    /// Reads a builder body into a spec. Any property outside the grammar (for example "sql" or "expression") is refused 422 spec_invalid:
    /// the builder takes codes, never text to run.
    /// </summary>
    public static ReportSpec Parse(JsonObject? body)
    {
        if (body is null) throw Invalid(ReportingErrors.SpecInvalid, "spec", "Send a report spec: dataset, columns, filters, sort, group by and aggregates.");
        var extra = body.Select(kv => kv.Key).Where(k => !SpecKeys.Contains(k)).ToList();
        if (extra.Count > 0)
            throw Invalid(ReportingErrors.SpecInvalid, extra[0], $"The report spec does not take \"{extra[0]}\": the builder accepts dataset and column codes, never SQL or expressions.");
        var dataset = Str(body["dataset"]) ?? throw Invalid(ReportingErrors.DatasetUnknown, "dataset", "Choose a dataset.");
        var columns = Array(body["columns"]).Select(n => Str(n) ?? throw Invalid(ReportingErrors.ColumnUnknown, "columns", "A column is a column code.")).ToList();
        var filters = Array(body["filters"]).Select(n => n is JsonObject f
            ? new ReportFilterSpec(Str(f["column"]) ?? string.Empty, Str(f["op"]) ?? string.Empty, f["value"]?.DeepClone() ?? f["values"]?.DeepClone())
            : throw Invalid(ReportingErrors.SpecInvalid, "filters", "A filter is { column, op, value }.")).ToList();
        var sort = Array(body["sort"]).Select(n => n is JsonObject s
            ? new ReportSortSpec(Str(s["column"]) ?? string.Empty, Str(s["dir"]) ?? "asc")
            : throw Invalid(ReportingErrors.SpecInvalid, "sort", "A sort is { column, dir }.")).ToList();
        var aggregates = Array(body["aggregates"]).Select(n => n is JsonObject a
            ? new ReportAggregateSpec(Str(a["column"]) ?? string.Empty, Str(a["fn"]) ?? string.Empty)
            : throw Invalid(ReportingErrors.SpecInvalid, "aggregates", "An aggregate is { column, fn }.")).ToList();
        var groupBy = Str(body["groupBy"]) ?? Str(body["group_by"]);
        return new ReportSpec(dataset, columns, filters, sort, string.IsNullOrWhiteSpace(groupBy) ? null : groupBy, aggregates);
    }

    /// <summary>The stored form of a spec (a definition, never data).</summary>
    public static JsonObject ToJson(ReportSpec s) => new()
    {
        ["dataset"] = s.Dataset,
        ["columns"] = new JsonArray([.. s.Columns.Select(c => (JsonNode?)c)]),
        ["filters"] = new JsonArray([.. s.Filters.Select(f => (JsonNode?)new JsonObject { ["column"] = f.Column, ["op"] = f.Op, ["value"] = f.Value?.DeepClone() })]),
        ["sort"] = new JsonArray([.. s.Sort.Select(x => (JsonNode?)new JsonObject { ["column"] = x.Column, ["dir"] = x.Dir })]),
        ["groupBy"] = s.GroupBy,
        ["aggregates"] = new JsonArray([.. s.Aggregates.Select(a => (JsonNode?)new JsonObject { ["column"] = a.Column, ["fn"] = a.Fn })]),
    };

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static IEnumerable<JsonNode?> Array(JsonNode? n) => n switch
    {
        null => [],
        JsonArray a => a,
        _ => throw Invalid(ReportingErrors.SpecInvalid, "spec", "Columns, filters, sort and aggregates are lists."),
    };

    // ------------------------------------------------------------------------------------------------ the caller's scope of a dataset

    /// <summary>The scope of <paramref name="ds"/> for the caller (403 report_source_forbidden without the source verbs or, for a cost dataset, the cost right).</summary>
    public async Task<DatasetScope> ScopeAsync(ReportDataset ds, IReadOnlyList<ReportSource>? extra, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct); // K315: the A11 catalog rule (reports.view plus create, export, approve or administer), then the source verbs
        var scope = await gate.ScopeAsync([.. ds.Sources, .. extra ?? []], null, ct);
        if (ds.AllSites && !scope.AllSitesVisible)
            throw new CodedException(403, ReportingErrors.ReportSourceForbidden, $"This dataset holds organization-wide data; it needs {ds.Source.Area}.{ds.Source.Verb} at every site.");
        if (ds.CostOnly && !scope.CostAllowed)
            throw new CodedException(403, ReportingErrors.ReportSourceForbidden, "This dataset is cost data; it needs work_orders.view_costs at your sites.");
        return scope;
    }

    /// <summary>reports.export plus the source area's export verb (RS5 C-29: every area holds "export").</summary>
    public static IReadOnlyList<ReportSource> ExportSources(ReportDataset ds) =>
        [new(Areas.Reports, Actions.Export), .. ds.Sources.Select(s => s.Area).Where(a => a != Areas.Reports).Distinct().Select(a => new ReportSource(a, Actions.Export))];

    /// <summary>True when the caller may use the dataset at one site or more (the catalog's "absent, not greyed" rule).</summary>
    public async Task<bool> UsableAsync(ReportDataset ds, IReadOnlyList<ReportSource>? extra, CancellationToken ct)
    {
        try
        {
            await ScopeAsync(ds, extra, ct);
            return true;
        }
        catch (DomainException)
        {
            return false;
        }
    }

    /// <summary>The builder's picker: the columns the caller may use (cost and price columns absent without the right).</summary>
    public async Task<IReadOnlyList<ReportDatasetView>> DatasetsAsync(CancellationToken ct)
    {
        var list = new List<ReportDatasetView>();
        foreach (var ds in ReportDatasets.All)
        {
            DatasetScope scope;
            try
            {
                scope = await ScopeAsync(ds, null, ct);
            }
            catch (DomainException)
            {
                continue;
            }

            var cols = ds.Columns.Where(c => Allowed(c, scope)).Select(c => new ReportDatasetColumnView(c.Code, c.Label, c.Kind, c.Operators, c.Values, c.Cost, c.Price)).ToList();
            list.Add(new ReportDatasetView(ds.Code, ds.Title, ds.Source.Area, ds.Source.Verb, cols, ds.Columns.Count - cols.Count));
        }

        return list;
    }

    private static bool Allowed(DatasetColumn c, DatasetScope scope) => (!c.Cost || scope.CostAllowed) && (!c.Price || scope.PricesAllowed);

    // ------------------------------------------------------------------------------------------------ compile

    /// <summary>
    /// Validates <paramref name="spec"/> against the dataset allow-list and the caller's access and composes the query. <paramref name="extra"/>
    /// filters (catalog query parameters, the report's fixed filters) are validated the same way. <paramref name="siteId"/> is the site filter.
    /// </summary>
    public async Task<CompiledReport> CompileAsync(ReportSpec spec, SpecMode mode, Guid? siteId, IReadOnlyList<ReportFilterSpec>? extra, IReadOnlyList<ReportSource>? exportSources,
        CancellationToken ct)
    {
        var ds = ReportDatasets.Find(spec.Dataset) ?? throw Invalid(ReportingErrors.DatasetUnknown, "dataset", $"\"{spec.Dataset}\" is not a dataset of the catalog.");
        var builder = mode == SpecMode.Builder;
        if (spec.Columns.Count > MaxColumns || spec.Filters.Count > MaxFilters || spec.Sort.Count > MaxSorts || spec.Aggregates.Count > MaxAggregates)
            throw Invalid(ReportingErrors.SpecTooLarge, "spec", $"A report takes at most {MaxColumns} columns, {MaxFilters} filters, {MaxSorts} sorts and {MaxAggregates} aggregates.");
        if (builder && spec.Aggregates.Any(a => !ClientFns.Contains(a.Fn)))
            throw Invalid(ReportingErrors.OperatorInvalid, "aggregates", "An aggregate is count, sum or avg.");

        // every code is checked against the allow-list FIRST (an unknown code is 422 whoever asks), then the caller's access
        DatasetColumn Known(string code, string field) =>
            ds.Find(code) ?? throw Invalid(ReportingErrors.ColumnUnknown, field, $"\"{Clip(code)}\" is not a column of {ds.Code}.");
        var columns = spec.Columns.Select(c => Known(c, "columns")).ToList();
        var groups = (spec.GroupBy is null ? [] : mode == SpecMode.Builder ? [spec.GroupBy] : spec.GroupBy.Split(',')).Select(g => Known(g, "groupBy")).ToList();
        var filters = spec.Filters.Concat(extra ?? []).Select(f => (Col: Known(f.Column, "filters"), Spec: f)).ToList();
        var sorts = spec.Sort.Select(s => (Spec: s, Col: spec.Aggregates.Any(a => AggKey(a) == s.Column) ? null : Known(s.Column, "sort"))).ToList();
        var aggs = spec.Aggregates.Select(a => (Spec: a, Col: a.Fn == "count" && a.Column.Length == 0 ? null : Known(a.Column, "aggregates"))).ToList();
        if (builder && columns.Count == 0 && groups.Count == 0) throw Invalid(ReportingErrors.ColumnUnknown, "columns", "Choose at least one column.");
        foreach (var (col, f) in filters)
        {
            if (!col.Operators.Contains(f.Op) && (builder || f.Op != "present"))
                throw Invalid(ReportingErrors.OperatorInvalid, "filters", $"\"{Clip(f.Op)}\" is not an operator for {col.Code} ({col.Kind}); use {string.Join(", ", col.Operators)}.");
        }

        foreach (var (a, col) in aggs)
        {
            if (a.Fn is "sum" or "avg" && col is { Numeric: false })
                throw Invalid(ReportingErrors.OperatorInvalid, "aggregates", $"{a.Fn} needs a number column; {col.Code} is {col.Kind}.");
        }

        if (groups.Count > 0 && builder && columns.Any(c => !groups.Contains(c)))
            throw Invalid(ReportingErrors.SpecGroupInvalid, "columns", "With a group by, the columns are the group column; add counts, sums or averages as aggregates.");

        var scope = await ScopeAsync(ds, exportSources, ct);
        var hidden = false;
        bool Usable(DatasetColumn c, bool output)
        {
            if (Allowed(c, scope)) return true;
            if (builder || !output)
                throw new CodedException(422, ReportingErrors.ColumnCostForbidden, $"{c.Label} is a {(c.Cost ? "cost" : "price")} column; your role cannot see it at every site in scope.",
                    new Dictionary<string, object?> { ["column"] = c.Code });
            hidden = true;
            return false;
        }

        columns = [.. columns.Where(c => Usable(c, true))];
        groups = [.. groups.Where(c => Usable(c, true))];
        foreach (var (col, _) in filters) Usable(col, false);
        aggs = [.. aggs.Where(a => a.Col is null || Usable(a.Col, true))];
        sorts = [.. sorts.Where(s => s.Col is null || Usable(s.Col, true))];

        // the site filter: a site of another organization, a missing site or one outside the caller's scope is 404 (one body)
        var siteFilters = new List<Guid>();
        if (siteId is { } sid) siteFilters.Add(sid);
        foreach (var (col, f) in filters.Where(x => x.Col.Code == "site" && x.Col.IdExpr is not null))
            siteFilters.AddRange(Values(f.Value).Select(v => Uuid(v, col)));
        if (siteFilters.Count > 0)
        {
            var sites = await store.SitesAsync(ct);
            if (siteFilters.Any(s => !sites.ContainsKey(s) || !scope.Covers(s))) throw new NotFoundException("Site");
        }

        // compose: the inner select carries only the columns the query touches (constant fragments), the site and a stable key
        var needed = columns.Concat(groups).Concat(filters.Select(f => f.Col)).Concat(sorts.Where(s => s.Col is not null).Select(s => s.Col!))
            .Concat(aggs.Where(a => a.Col is not null).Select(a => a.Col!)).Distinct().ToList();
        var inner = new StringBuilder("SELECT ");
        foreach (var c in needed)
        {
            inner.Append('(').Append(c.Expr).Append(") AS \"").Append(c.Code).Append("\", ");
            if (c.IdExpr is not null) inner.Append('(').Append(c.IdExpr).Append(") AS \"").Append(c.Code).Append("__id\", ");
        }

        inner.Append('(').Append(ds.SiteExpr).Append(") AS \"row__site\", (").Append(ds.KeyExpr).Append(") AS \"row__key\" ").Append(ds.From);

        var where = new List<string> { ds.OrgWide ? "true" : "(@all OR q.\"row__site\" = ANY(@sites))" };
        if (siteId is not null && !ds.OrgWide) where.Add("q.\"row__site\" = @site");
        var parms = new List<Func<NpgsqlParameter>>();
        var summary = new JsonObject();
        foreach (var (col, f) in filters)
        {
            where.Add(FilterSql(col, f, parms));
            summary[col.Code] = new JsonObject { ["op"] = f.Op, ["value"] = f.Value?.DeepClone() };
        }

        if (siteId is { } site) summary["siteId"] = site.ToString();

        List<OutColumn> outCols;
        string order;
        if (groups.Count > 0 || aggs.Count > 0)
        {
            outCols = [.. groups.Select(g => Out(g, $"q.\"{g.Code}\""))];
            foreach (var (a, col) in aggs)
            {
                var key = AggKey(a);
                var label = (a.Fn, col?.Label) switch
                {
                    ("count", null) => "Count",
                    ("count", var l) => "Count of " + l,
                    ("sum", var l) => "Sum of " + l,
                    ("avg", var l) => "Average of " + l,
                    ("count_true", var l) => l + ": yes",
                    ("count_false", var l) => l + ": no",
                    ("pct_true", var l) => l + " (% of rows)",
                    _ => a.Fn,
                };
                var select = a.Fn switch
                {
                    "count" when col is null => "count(*)",
                    "count" => $"count(q.\"{col!.Code}\")",
                    "sum" => $"sum(q.\"{col!.Code}\")",
                    "avg" => $"round(avg(q.\"{col!.Code}\"), 2)",
                    "count_true" => $"count(*) FILTER (WHERE q.\"{col!.Code}\")",
                    "count_false" => $"count(*) FILTER (WHERE q.\"{col!.Code}\" IS NOT TRUE)",
                    "pct_true" => $"round(100.0 * count(*) FILTER (WHERE q.\"{col!.Code}\") / nullif(count(q.\"{col!.Code}\"), 0), 1)",
                    _ => throw Invalid(ReportingErrors.OperatorInvalid, "aggregates", "An aggregate is count, sum or avg."),
                };
                var cost = a.Fn is "sum" or "avg" && col is { Cost: true };
                var price = a.Fn is "sum" or "avg" && col is { Price: true };
                outCols.Add(new OutColumn(key, label, Col.Number, DatasetKinds.Num, select, cost, price));
            }

            var keys = outCols.ToDictionary(c => c.Key, c => c.Select, StringComparer.Ordinal);
            var parts = sorts.Where(s => keys.ContainsKey(s.Spec.Column)).Select(s => keys[s.Spec.Column] + Dir(s.Spec.Dir)).ToList();
            parts.AddRange(groups.Select(g => $"q.\"{g.Code}\" ASC NULLS LAST"));
            order = parts.Count == 0 ? "1" : string.Join(", ", parts);
        }
        else
        {
            outCols = [.. columns.Select(c => Out(c, $"q.\"{c.Code}\""))];
            var parts = sorts.Where(s => s.Col is not null).Select(s => $"q.\"{s.Col!.Code}\"" + Dir(s.Spec.Dir)).ToList();
            parts.Add("q.\"row__key\"");
            order = string.Join(", ", parts);
        }

        if (outCols.Count == 0) throw Invalid(ReportingErrors.ColumnUnknown, "columns", "Choose at least one column you may see.");
        // R2_06: an organization-wide dataset's rows cover every site; neither the siteId nor a site filter narrows them
        HashSet<Guid>? narrowed = !ds.OrgWide && siteId is { } only ? [only] : null;
        foreach (var (col, f) in filters.Where(x => !ds.OrgWide && x.Col.Code == "site" && x.Col.IdExpr is not null && x.Spec.Op is "eq" or "in"))
        {
            var set = Values(f.Value).Select(v => Uuid(v, col)).ToHashSet();
            if (narrowed is null) narrowed = set;
            else narrowed.IntersectWith(set);
        }

        return new CompiledReport(ds, scope, outCols, inner.ToString(), string.Join(" AND ", where), [.. groups.Select(g => $"q.\"{g.Code}\"")], order, parms, hidden, siteId, summary,
            groups.Count > 0 || aggs.Count > 0) { SiteFilter = narrowed is null ? null : [.. narrowed.Order()] };
    }

    private static OutColumn Out(DatasetColumn c, string select) => new(c.Code, c.Label, c.OutputType, c.Kind, select, c.Cost, c.Price);

    private static string AggKey(ReportAggregateSpec a) => a.Column.Length == 0 ? a.Fn : a.Fn + "_" + a.Column;

    private static string Dir(string dir) => dir.Equals("desc", StringComparison.OrdinalIgnoreCase) ? " DESC NULLS LAST" : " ASC NULLS LAST";

    private static string Clip(string s) => s.Length > 60 ? s[..60] : s;

    // ------------------------------------------------------------------------------------------------ filters (typed operators; every value a parameter)

    private static string FilterSql(DatasetColumn col, ReportFilterSpec f, List<Func<NpgsqlParameter>> parms)
    {
        string P(Func<string, NpgsqlParameter> make)
        {
            var name = "f" + parms.Count.ToString(CultureInfo.InvariantCulture);
            parms.Add(() => make(name));
            return "@" + name;
        }

        var q = $"q.\"{col.Code}\"";
        if (f.Op == "present") return $"{q} IS NOT NULL";
        switch (col.Kind)
        {
            case DatasetKinds.Bool:
                return f.Op == "is_true" ? $"{q} IS TRUE" : $"{q} IS NOT TRUE";
            case DatasetKinds.Int or DatasetKinds.Num or DatasetKinds.Usd:
            {
                if (f.Op == "between")
                {
                    var (lo, hi) = Pair(f.Value, col, v => Number(v, col));
                    return $"{q} BETWEEN {P(n => Num(n, lo))} AND {P(n => Num(n, hi))}";
                }

                var v = Number(f.Value, col);
                var op = f.Op switch { "eq" => "=", "ne" => "IS DISTINCT FROM", "lt" => "<", "lte" => "<=", "gt" => ">", _ => ">=" };
                return $"{q} {op} {P(n => Num(n, v))}";
            }

            case DatasetKinds.Date or DatasetKinds.Ts:
            {
                var day = col.Kind == DatasetKinds.Ts ? $"({q} AT TIME ZONE 'UTC')::date" : q;
                if (f.Op == "last_n_days")
                {
                    var n = Number(f.Value, col);
                    if (n < 1 || n > MaxLastDays || decimal.Truncate(n) != n) throw Bad(col, $"last_n_days takes a whole number from 1 to {MaxLastDays}.");
                    return $"{day} >= @today - {P(x => new NpgsqlParameter(x, NpgsqlDbType.Integer) { Value = (int)n })}";
                }

                if (f.Op == "between")
                {
                    var (a, b) = Pair(f.Value, col, v => Day(v, col));
                    return $"{day} BETWEEN {P(x => Dt(x, a))} AND {P(x => Dt(x, b))}";
                }

                var d = Day(f.Value, col);
                var op = f.Op switch { "eq" => "=", "before" => "<", _ => ">" };
                return $"{day} {op} {P(x => Dt(x, d))}";
            }

            case DatasetKinds.Ref when col.IdExpr is not null:
            {
                var ids = (f.Op == "in" ? Values(f.Value) : [f.Value]).Select(v => Uuid(v, col)).ToArray();
                if (ids.Length is 0 or > MaxInValues) throw Bad(col, $"Give 1 to {MaxInValues} values.");
                return $"q.\"{col.Code}__id\" = ANY({P(x => new NpgsqlParameter(x, NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = ids })})";
            }

            default:
            {
                if (f.Op is "in" || (col.Kind is DatasetKinds.Enum or DatasetKinds.Ref && f.Op == "eq"))
                {
                    var list = (f.Op == "in" ? Values(f.Value) : [f.Value]).Select(v => Text(v, col)).ToArray();
                    if (list.Length is 0 or > MaxInValues) throw Bad(col, $"Give 1 to {MaxInValues} values.");
                    if (col.Values is { } allowed && list.FirstOrDefault(x => !allowed.Contains(x)) is { } wrong)
                        throw Bad(col, $"\"{Clip(wrong)}\" is not a value of {col.Code}; use {string.Join(", ", allowed)}.");
                    return $"{q} = ANY({P(x => new NpgsqlParameter(x, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = list })})";
                }

                var t = Text(f.Value, col);
                return f.Op switch
                {
                    "eq" => $"{q} = {P(x => Txt(x, t))}",
                    "ne" => $"{q} IS DISTINCT FROM {P(x => Txt(x, t))}",
                    "contains" => $"position(lower({P(x => Txt(x, t))}) IN lower({q})) > 0",
                    _ => $"starts_with(lower({q}), lower({P(x => Txt(x, t))}))",
                };
            }
        }
    }

    private static NpgsqlParameter Num(string n, decimal v) => new(n, NpgsqlDbType.Numeric) { Value = v };

    private static NpgsqlParameter Dt(string n, DateOnly v) => new(n, NpgsqlDbType.Date) { Value = v };

    private static NpgsqlParameter Txt(string n, string v) => new(n, NpgsqlDbType.Text) { Value = v };

    private static IReadOnlyList<JsonNode?> Values(JsonNode? v) => v is JsonArray a ? [.. a] : [v];

    private static (T, T) Pair<T>(JsonNode? v, DatasetColumn col, Func<JsonNode?, T> read) =>
        v is JsonArray { Count: 2 } a ? (read(a[0]), read(a[1])) : throw Bad(col, "between takes two values [from, to].");

    private static decimal Number(JsonNode? v, DatasetColumn col)
    {
        if (v is JsonValue jv && (jv.TryGetValue<decimal>(out var d) || (jv.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out d))))
            return d;
        throw Bad(col, $"{col.Code} takes a number.");
    }

    private static DateOnly Day(JsonNode? v, DatasetColumn col) =>
        v is JsonValue jv && jv.TryGetValue<string>(out var s) && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : throw Bad(col, $"{col.Code} takes a date (yyyy-MM-dd).");

    private static Guid Uuid(JsonNode? v, DatasetColumn col) =>
        v is JsonValue jv && jv.TryGetValue<string>(out var s) && Guid.TryParse(s, out var g) ? g : throw Bad(col, $"{col.Code} takes an id.");

    private static string Text(JsonNode? v, DatasetColumn col)
    {
        if (v is JsonValue jv && jv.TryGetValue<string>(out var s) && s.Length is > 0 and <= 200) return s;
        throw Bad(col, $"{col.Code} takes a text value of 1 to 200 characters.");
    }

    private static CodedException Bad(DatasetColumn col, string message) =>
        new(422, ReportingErrors.FilterValueInvalid, message, new Dictionary<string, object?> { ["column"] = col.Code });

    private static CodedException Invalid(string code, string field, string message) =>
        new(422, code, message, new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { [field] = [message] } });

    // ------------------------------------------------------------------------------------------------ run

    /// <summary>Runs <paramref name="c"/>: the page of rows, the total in scope, truncated past the rule cap (never a silent cut). Live.</summary>
    /// <remarks>K320 print mode: one response of up to rule reporting.print max_rows rows (no page-size limit), truncated with the print notice; not an export (no event).</remarks>
    public async Task<ReportRunResult> RunAsync(CompiledReport c, string code, string title, int page, int pageSize, bool live, CancellationToken ct, bool print = false)
    {
        var max = await rules.IntAsync(print ? PrintSet : ReportRunner.QuerySet, ReportRunner.MaxRows, ct);
        var p = print ? 1 : Math.Max(1, page);
        var size = print ? max : pageSize < 1 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);
        var values = await ValuesAsync(c, ct);
        var (total, rows) = await WithTimeoutAsync(async () =>
        {
            var n = await db.Database.SqlQueryRaw<int>(CountSql(c), Params(c, values)).SingleAsync(ct);
            var offset = (p - 1) * size;
            var limit = Math.Max(0, Math.Min(size, max - offset));
            var list = new List<JsonObject>();
            if (limit > 0)
            {
                var sql = RowSql(c, json: true) + " OFFSET " + offset.ToString(CultureInfo.InvariantCulture) + " LIMIT " + limit.ToString(CultureInfo.InvariantCulture);
                list.AddRange((await db.Database.SqlQueryRaw<string>(sql, Params(c, values)).ToListAsync(ct)).Select(t => JsonNode.Parse(t) as JsonObject ?? []));
            }

            return (n, list);
        }, ct);
        return new ReportRunResult(code, title, true, live, c.SiteId, c.ReportColumns, rows, total, total > max, p, size, max, null,
            total == 0 ? "No rows match this report for your sites and filters" : null, Notice(c.Hidden, print && total > max, total, max));
    }

    /// <summary>The run notice: the print cap line and, when a cost or price column was left out, the hidden-columns line.</summary>
    public static string? Notice(bool hidden, bool printCut, int total, int max)
    {
        var parts = new List<string>();
        if (printCut) parts.Add($"Print view shows the first {max.ToString(CultureInfo.InvariantCulture)} of {total.ToString(CultureInfo.InvariantCulture)} rows; export CSV for all");
        if (hidden) parts.Add(HiddenNotice);
        return parts.Count == 0 ? null : string.Join(". ", parts);
    }

    // ------------------------------------------------------------------------------------------------ export (RPT-23, CO-R6-6 section 1)

    /// <summary>
    /// Prepares a streamed export: the COUNT (same scope and filters, under the query timeout) against reporting.export max_rows BEFORE any
    /// byte (422 export_too_large with rowCount and maxRows; no event); above queue_rows 422 export_queue_required for this path (a
    /// scheduled delivery; Run 7 ONB-R7-8: the interactive exports queue instead, ReportExportRequestService); then ONE reporting.export.created (code, filter, row count, sites scope, cost flag; never rows) is
    /// written and COMMITTED (ExportPlan.StreamAsync), and the stream reads in a fresh tenant transaction so an aborted download keeps its one event;
/// since fix round 3 FR-R7-2 that read adopts the snapshot of the count (ExportPlan.BeginSnapshotAsync), so the file has the counted rows.
    /// Run 7 CO-R7-11 (CSE-R6-44): a scheduled delivery passes <paramref name="commit"/> false, so the event commits or rolls back with the delivery.
    /// </summary>
    public async Task<CsvStream> ExportAsync(CompiledReport c, string code, string fileStem, CancellationToken ct, bool commit = true)
    {
        // fix round 3 FR-R7-2: one snapshot for the count and the read when this export owns its commit; a scheduled delivery (commit false)
        // keeps its own unit of work (the event, the stored file and the delivery rows commit together, CO-R7-11)
        if (commit) await ExportPlan.BeginSnapshotAsync(db, ct);
        var n = await CountExportAsync(c, ct);
        if (n.OverQueue) throw QueueRequired(n.Total, n.QueueRows); // Run 7 ONB-R7-8: scheduled delivery keeps the refusal (never queues, never truncates)
        return await StreamExportAsync(c, n, code, fileStem, ct, commit);
    }

    /// <summary>
    /// Run 7 ONB-R7-8 (BR-32): the COUNT of an export (same scope and filters, under the query timeout) checked against reporting.export
    /// max_rows (422 export_too_large, nothing written) and compared with queue_rows. The caller streams at or under queue_rows
    /// (<see cref="StreamExportAsync"/>), queues an interactive export above it, and a scheduled delivery refuses it (<see cref="ExportAsync"/>).
    /// </summary>
    public async Task<ExportCount> CountExportAsync(CompiledReport c, CancellationToken ct)
    {
        var values = await ValuesAsync(c, ct);
        var total = await WithTimeoutAsync(() => db.Database.SqlQueryRaw<int>(CountSql(c), Params(c, values)).SingleAsync(ct), ct);
        await ExportPlan.EnsureCapAsync(rules, ExportSet, total, ct);
        var queue = await rules.IntAsync(ExportSet, ExportQueueRows, ct);
        return new ExportCount(total, queue) { Values = values };
    }

    /// <summary>
    /// The export of a counted report: ONE reporting.export.created (code, filter, row count, sites scope, cost flag; never rows), then the
    /// rows streamed in the query's order. With <paramref name="commit"/> false (scheduled delivery, queued export job) the event stays in the
    /// caller's unit of work, so it exists only when the file is made.
    /// </summary>
    public async Task<CsvStream> StreamExportAsync(CompiledReport c, ExportCount n, string code, string fileStem, CancellationToken ct, bool commit = true)
    {
        await ExportPlan.AfterCountAsync(db, ct); // fix round 3 FR-R7-2: the event in a short default transaction (no holder: nothing happens)
        await AuditExportAsync(code, c.Dataset.Code, c.FilterSummary, n.Total, c.Scope, c.ReportColumns.Any(x => x.Cost), c.ReportColumns.Any(x => x.Price), ct);
        var header = c.Columns.Select(x => x.Label).ToList();
        return await ExportPlan.StreamAsync(db, fileStem + ".csv", header, StreamRows(c, n.Values, n.Total, ct), ct, rules: rules, commit: commit);
    }

    /// <summary>
    /// The cap rule of report exports (rule data reporting.export), checked before the first byte: max_rows and, for the callers that never
    /// queue (the budget export), queue_rows.
    /// </summary>
    public async Task EnsureCapAsync(int total, CancellationToken ct, bool siteChosen = false)
    {
        await ExportPlan.EnsureCapAsync(rules, ExportSet, total, ct);
        var queue = await rules.IntAsync(ExportSet, ExportQueueRows, ct);
        // review fix round 2 (34): the budget export never queues, so its refusal does not point to the report viewer's queue
        if (total > queue)
        {
            throw new CodedException(422, ReportingErrors.ExportQueueRequired,
                $"This export has {total.ToString(CultureInfo.InvariantCulture)} rows; at most {queue.ToString(CultureInfo.InvariantCulture)} rows are exported here. "
                + (siteChosen ? "Ask an administrator to raise the limit for this export." : "Choose one site to narrow it."), // Gate 4 item 41: never "choose a site" when one is chosen
                new Dictionary<string, object?> { ["rowCount"] = total, ["queueRows"] = queue });
        }
    }

    private static CodedException QueueRequired(int total, int queue) =>
        new(422, ReportingErrors.ExportQueueRequired,
            $"This export has {total.ToString(CultureInfo.InvariantCulture)} rows; more than {queue.ToString(CultureInfo.InvariantCulture)} rows are not delivered by this path. Narrow the filter, or export the report from the report viewer, which queues it.",
            new Dictionary<string, object?> { ["rowCount"] = total, ["queueRows"] = queue });

    /// <summary>One reporting.export.created (contract 1, spec 15.6): the report or dataset, the filter summary, the row count, the sites scope and the cost flag.</summary>
    public async Task AuditExportAsync(string code, string dataset, JsonObject filter, int rows, DatasetScope scope, bool cost, bool prices, CancellationToken ct) =>
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ExportCreated, ReportingEntityTypes.Export, Ids.New(), null,
            new { report_code = code, dataset, filter = filter.ToJsonString(), row_count = rows, sites_scope = scope.AllSitesVisible ? "all" : "export sites", cost, prices, format = "csv" }), ct);

    /// <summary>
    /// Gate 4 CSE-R7-G4-02: the read is LIMITed to the counted total, so rows that arrive between the count and the stream can never make
    /// the file longer than the row_count its reporting.export.created event (and a queued request) states, nor longer than the cap.
    /// </summary>
    private async IAsyncEnumerable<IReadOnlyList<object?>> StreamRows(CompiledReport c, IReadOnlyDictionary<string, object?> values, int counted,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var sql = RowSql(c, json: false) + " LIMIT " + Math.Max(0, counted).ToString(CultureInfo.InvariantCulture);
        await foreach (var text in db.Database.SqlQueryRaw<string>(sql, Params(c, values)).AsAsyncEnumerable().WithCancellation(ct))
        {
            using var doc = JsonDocument.Parse(text);
            var cells = new List<object?>(c.Columns.Count);
            var i = 0;
            foreach (var e in doc.RootElement.EnumerateArray()) cells.Add(Cell(e, c.Columns[i++]));
            yield return cells;
        }
    }

    private static object? Cell(JsonElement e, OutColumn col) => e.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => e.GetDecimal(),
        JsonValueKind.String when col.Kind == DatasetKinds.Date && DateOnly.TryParse(e.GetString(), CultureInfo.InvariantCulture, out var d) => d,
        JsonValueKind.String when col.Kind == DatasetKinds.Ts && DateTimeOffset.TryParse(e.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) => t,
        _ => e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText(),
    };

    // ------------------------------------------------------------------------------------------------ SQL text (constant fragments only)

    private static string From(CompiledReport c) => " FROM (" + c.Inner + ") q WHERE " + c.Where;

    private static string GroupBy(CompiledReport c) => c.Groups.Count == 0 ? string.Empty : " GROUP BY " + string.Join(", ", c.Groups);

    private static string CountSql(CompiledReport c) => c.Grouped
        ? (c.Groups.Count == 0 ? "SELECT 1 AS \"Value\"" : "SELECT count(*)::int AS \"Value\" FROM (SELECT 1" + From(c) + GroupBy(c) + ") g")
        : "SELECT count(*)::int AS \"Value\"" + From(c);

    private static string RowSql(CompiledReport c, bool json)
    {
        var parts = c.Columns.Select(x => json ? $"'{x.Key}', {x.Select}" : x.Select);
        var select = json ? "json_build_object(" + string.Join(", ", parts) + ")::text" : "json_build_array(" + string.Join(", ", parts) + ")::text";
        return "SELECT " + select + " AS \"Value\"" + From(c) + GroupBy(c) + " ORDER BY " + c.Order;
    }

    // ------------------------------------------------------------------------------------------------ parameters

    /// <summary>The named values a dataset fragment may read (computed once per run).</summary>
    private async Task<IReadOnlyDictionary<string, object?>> ValuesAsync(CompiledReport c, CancellationToken ct)
    {
        var today = await BusinessDate.TodayAsync(db, ct);
        var v = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["today"] = today, ["grace"] = 0, ["qual_window"] = 0, ["dt_from"] = System.Array.Empty<DateOnly>(), ["dt_to"] = System.Array.Empty<DateOnly?>(),
            ["dt_flat"] = System.Array.Empty<bool>(), ["dt_rate"] = System.Array.Empty<decimal?>(), ["dt_ver"] = System.Array.Empty<int>(), ["dt_first"] = 0,
        };
        if (c.Dataset.Code == ReportDatasets.Downtime)
        {
            // CSE-R6-08 / CR_04: every approved cost.downtime version (window and rate rule) in KpiStore.InForce priority order (latest
            // effective_from, then version); the dataset picks per interval the version in force on its start day, the first version ruling
            // the days before it. A KPI snapshot uses the version in force at its PERIOD END instead, so the two agree for every period that no
            // version change falls inside (R2_02: each row names the version that costed it)
            var def = await db.Set<KpiDefinition>().AsNoTracking().FirstOrDefaultAsync(d => d.Code == KpiCodes.DowntimeCost, ct);
            if (def is not null && KpiComputeRegistry.Find(def.ComputeKey) is { } f)
            {
                var approved = (await store.VersionsAsync(def.Id, ct)).Where(KpiStore.WasApproved).ToList();
                var ordered = approved.OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.VersionNo).ToList();
                var p = ordered.Select(x => store.StoredParameters(f, x)).ToList();
                v["dt_from"] = ordered.Select(x => x.EffectiveFrom).ToArray();
                v["dt_to"] = ordered.Select(x => x.EffectiveTo).ToArray();
                v["dt_flat"] = p.Select(x => x.TextOrNull("rate_source") == "flat").ToArray();
                v["dt_rate"] = p.Select(x => x.Decimal("flat_usd_per_hour")).ToArray();
                v["dt_ver"] = ordered.Select(x => x.VersionNo).ToArray();
                var first = approved.OrderBy(x => x.VersionNo).FirstOrDefault();
                v["dt_first"] = first is null ? 0 : ordered.IndexOf(first) + 1;
            }
        }

        if (c.Dataset.Code == ReportDatasets.WorkOrders)
        {
            var inForce = await kpis.InForceAsync(KpiCodes.OverdueCount, today, ct);
            v["grace"] = inForce?.Parameters["grace_days"] is JsonValue g && g.TryGetValue<int>(out var days) ? days : 0;
        }

        if (c.Dataset.Code == ReportDatasets.Qualifications) v["qual_window"] = await rules.IntAsync(QualificationRules, QualificationWindow, ct);
        var scopeKeys = new List<string>();
        var costKeys = new List<string>();
        if (c.Dataset.Code == ReportDatasets.KpiSnapshots)
        {
            // the 3.3 gate per KPI: its own source verbs per site; a cost KPI's figures only with the cost right at every site of that scope
            foreach (var code in KpiComputeRegistry.Codes)
            {
                var formula = KpiComputeRegistry.Find(code)!;
                DatasetScope s;
                try
                {
                    s = await gate.ScopeAsync(formula.Sources, null, ct);
                }
                catch (DomainException)
                {
                    continue;
                }

                if (s.Sites is null) scopeKeys.Add(code + "|*");
                else scopeKeys.AddRange(s.Sites.Select(site => code + "|" + site));
                if (s.CostAllowed) costKeys.Add(code);
            }
        }

        v["kpi_scope"] = scopeKeys.ToArray();
        v["kpi_cost"] = costKeys.ToArray();
        // Run 12 RF D (r3 item 1, RS scope): the pack-record rows of ds_clock_breaches (pack_records.view at the site, a visible record type)
        v["pr_scope"] = c.Dataset.Code == ReportDatasets.ClockBreaches ? await PackRecordRowScope.OfAsync(gate, visibility, ct) : PackRecordRowScope.None;
        return v;
    }

    private object[] Params(CompiledReport c, IReadOnlyDictionary<string, object?> v)
    {
        var list = new List<object>
        {
            new NpgsqlParameter("all", NpgsqlDbType.Boolean) { Value = c.Scope.Sites is null },
            new NpgsqlParameter("sites", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = c.Scope.Sites?.ToArray() ?? [] },
            new NpgsqlParameter("site", NpgsqlDbType.Uuid) { Value = (object?)c.SiteId ?? DBNull.Value },
            new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = clock.UtcNow.ToUniversalTime() },
            new NpgsqlParameter("today", NpgsqlDbType.Date) { Value = (DateOnly)v["today"]! },
            new NpgsqlParameter("grace", NpgsqlDbType.Integer) { Value = (int)v["grace"]! },
            new NpgsqlParameter("qual_window", NpgsqlDbType.Integer) { Value = (int)v["qual_window"]! },
            new NpgsqlParameter("kpi_scope", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (string[])v["kpi_scope"]! },
            new NpgsqlParameter("kpi_cost", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (string[])v["kpi_cost"]! },
            new NpgsqlParameter("dt_from", NpgsqlDbType.Array | NpgsqlDbType.Date) { Value = v["dt_from"]! },
            new NpgsqlParameter("dt_to", NpgsqlDbType.Array | NpgsqlDbType.Date) { Value = v["dt_to"]! },
            new NpgsqlParameter("dt_flat", NpgsqlDbType.Array | NpgsqlDbType.Boolean) { Value = v["dt_flat"]! },
            new NpgsqlParameter("dt_rate", NpgsqlDbType.Array | NpgsqlDbType.Numeric) { Value = v["dt_rate"]! },
            new NpgsqlParameter("dt_ver", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = v["dt_ver"]! },
            new NpgsqlParameter("dt_first", NpgsqlDbType.Integer) { Value = (int)v["dt_first"]! },
        };
        list.AddRange(PackRecordRowScope.Parameters(((bool, Guid[], string[]))v["pr_scope"]!));
        list.AddRange(c.FilterParams.Select(f => f()));
        return [.. list];
    }

    // ------------------------------------------------------------------------------------------------ statement timeout (rule reporting.query timeout_seconds)

    /// <summary>
    /// Runs <paramref name="work"/> with statement_timeout SET LOCAL from rule reporting.query timeout_seconds (restored afterwards); a
    /// statement cancelled by the timeout answers 422 query_timeout (the request's transaction is then rolled back by the pipeline).
    /// </summary>
    private async Task<T> WithTimeoutAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        var seconds = await rules.IntAsync(ReportRunner.QuerySet, ReportRunner.TimeoutSeconds, ct);
        var previous = await db.Database.SqlQueryRaw<string>("SELECT current_setting('statement_timeout') AS \"Value\"").SingleAsync(ct);
        var commandTimeout = db.Database.GetCommandTimeout();
        await db.Database.ExecuteSqlRawAsync("SELECT set_config('statement_timeout', @p0, true)",
            [new NpgsqlParameter("p0", NpgsqlDbType.Text) { Value = (seconds * 1000).ToString(CultureInfo.InvariantCulture) }], ct);
        db.Database.SetCommandTimeout(seconds + TimeoutGraceSeconds);
        T result;
        try
        {
            result = await work();
        }
        catch (Exception ex) when (Cancelled(ex))
        {
            throw new CodedException(422, ReportingErrors.QueryTimeout,
                $"The report took longer than {seconds.ToString(CultureInfo.InvariantCulture)} seconds and was stopped. Narrow the filter or the columns and run it again.");
        }
        finally
        {
            db.Database.SetCommandTimeout(commandTimeout);
        }

        await db.Database.ExecuteSqlRawAsync("SELECT set_config('statement_timeout', @p0, true)", [new NpgsqlParameter("p0", NpgsqlDbType.Text) { Value = previous }], ct);
        return result;
    }

    private static bool Cancelled(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is PostgresException { SqlState: QueryCanceled }) return true;
        }

        return false;
    }
}
