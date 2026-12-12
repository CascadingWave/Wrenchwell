using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The one runner of catalog reports (K299; RPT-15 in R2, the R3 catalog and builder on the same pieces). Every run goes through ReportAccess:
/// reports.view with the A11 catalog rule plus the definition's source verb (403 report_source_forbidden), every site for a personal-data
/// report, 404 for a site outside the caller's sites (or another organization's), 422 report_not_available for a source that is not built.
/// The site scope is applied INSIDE the query; cost columns are absent without the cost right; the row cap and the statement timeout come
/// from rule reporting.query (max_rows, timeout_seconds): a run past the cap says truncated, it is never silently cut. Live, never cached.
/// </summary>
public sealed class ReportRunner(AppDbContext db, ReportAccess gate, KpiStore store, RuleLookup rules, IClock clock)
{
    public const string QuerySet = "reporting.query";
    public const string MaxRows = "max_rows";
    public const string TimeoutSeconds = "timeout_seconds";
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 200;

    /// <summary>The gate of one run; returns the caller's scope for the definition's source.</summary>
    /// <remarks>
    /// Run 12 R2c (SAF-49, fork F685): a pack-provided report (<paramref name="catalogRule"/> false) is read with reports.view and its source verb
    /// at the caller's sites, as the pack's own list of the same rows (GET /permits/review-list) is; the A11 catalog rule stays for the rest.
    /// </remarks>
    public async Task<DatasetScope> AuthorizeAsync(ReportDefinition def, Guid? siteId, CancellationToken ct, bool catalogRule = true)
    {
        if (catalogRule) await gate.EnsureCatalogAsync(ct);
        else if (!await gate.HasAsync(Areas.Reports, Actions.View, ct)) throw new ForbiddenException("This report needs reports.view.");
        var scope = await gate.ScopeAsync(def.Source, null, ct);
        if (def.AllSites && !scope.AllSitesVisible)
            throw new CodedException(403, ReportingErrors.ReportSourceForbidden, $"This report holds personal data; it needs {def.SourceArea}.{def.SourceVerb} at every site.");
        if (siteId is { } s && (!(await store.SitesAsync(ct)).ContainsKey(s) || !scope.Covers(s))) throw new NotFoundException("Site");
        if (!def.Available)
        {
            throw new CodedException(422, ReportingErrors.ReportNotAvailable, $"Not set up: {def.Reason}",
                new Dictionary<string, object?> { ["available"] = false, ["reason"] = "Not set up: " + def.Reason, ["module"] = def.Module });
        }

        return scope;
    }

    /// <summary>True when the caller may see the definition in a catalog list (its source verb, every site when the report needs it).</summary>
    public async Task<bool> VisibleAsync(ReportDefinition def, CancellationToken ct)
    {
        try
        {
            var scope = await gate.ScopeAsync(def.Source, null, ct);
            return !def.AllSites || scope.AllSitesVisible;
        }
        catch (DomainException)
        {
            return false;
        }
    }

    /// <summary>Runs the allow-listed query of <paramref name="def"/> inside <paramref name="scope"/>.</summary>
    public async Task<ReportRunResult> RunSqlAsync(ReportDefinition def, ReportSql sql, ReportQuery q, DatasetScope scope, IReadOnlyDictionary<string, object?>? extra,
        CancellationToken ct)
    {
        var (page, size) = Paging(q);
        var max = await rules.IntAsync(QuerySet, MaxRows, ct);
        var timeout = await rules.IntAsync(QuerySet, TimeoutSeconds, ct);
        var filter = def.OrgWide ? "true" : "(@all OR q.\"siteId\" = ANY(@sites)) AND (@site IS NULL OR q.\"siteId\" = @site)";
        var previous = db.Database.GetCommandTimeout();
        db.Database.SetCommandTimeout(timeout);
        try
        {
            // the SQL text is the definition's constant query wrapped by constant text; every value is a parameter
            var countSql = "SELECT count(*)::int AS \"Value\" FROM (" + sql.Sql + ") q WHERE " + filter;
            var total = await db.Database.SqlQueryRaw<int>(countSql, Params(scope, q, extra)).SingleAsync(ct);
            var offset = (page - 1) * size;
            var limit = Math.Max(0, Math.Min(size, max - offset));
            var rows = new List<JsonObject>();
            if (limit > 0)
            {
                var rowSql = "SELECT to_jsonb(q)::text AS \"Value\" FROM (" + sql.Sql + ") q WHERE " + filter + " ORDER BY " + def.DefaultSort
                             + " OFFSET " + offset.ToString(System.Globalization.CultureInfo.InvariantCulture) + " LIMIT " + limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var text = await db.Database.SqlQueryRaw<string>(rowSql, Params(scope, q, extra)).ToListAsync(ct);
                rows.AddRange(text.Select(t => JsonNode.Parse(t) as JsonObject ?? []));
            }

            JsonObject? summary = null;
            if (sql.SummarySelect is { } select)
            {
                var summarySql = "SELECT (" + select + ")::text AS \"Value\" FROM (" + (sql.SummarySql ?? sql.Sql) + ") q WHERE " + filter;
                var s = await db.Database.SqlQueryRaw<string>(summarySql, Params(scope, q, extra)).SingleAsync(ct);
                summary = JsonNode.Parse(s) as JsonObject;
            }

            return Result(def, q, scope, rows, total, page, size, max, summary);
        }
        finally
        {
            db.Database.SetCommandTimeout(previous);
        }
    }

    /// <summary>Pages rows a definition built in code (already in scope and in the definition's order), with the same cap and cost rule.</summary>
    public async Task<ReportRunResult> RunRowsAsync(ReportDefinition def, ReportQuery q, DatasetScope scope, IReadOnlyList<JsonObject> ordered, JsonObject? summary,
        CancellationToken ct)
    {
        var (page, size) = Paging(q);
        var max = await rules.IntAsync(QuerySet, MaxRows, ct);
        var offset = (page - 1) * size;
        var limit = Math.Max(0, Math.Min(size, max - offset));
        return Result(def, q, scope, [.. ordered.Skip(offset).Take(limit)], ordered.Count, page, size, max, summary);
    }

    private static ReportRunResult Result(ReportDefinition def, ReportQuery q, DatasetScope scope, List<JsonObject> rows, int total, int page, int size, int max,
        JsonObject? summary)
    {
        var columns = def.Columns.Where(c => !c.Cost || scope.CostAllowed).ToList();
        if (!scope.CostAllowed)
        {
            // cost columns are ABSENT for a caller without the cost right (never zeroed)
            foreach (var c in def.Columns.Where(c => c.Cost))
            foreach (var r in rows)
                r.Remove(c.Key);
        }

        return new ReportRunResult(def.Code, def.Title, true, true, q.SiteId, columns, rows, total, total > max, page, size, max, summary,
            total == 0 ? "Nothing due in this window" : null);
    }

    private static (int Page, int Size) Paging(ReportQuery q) => (Math.Max(1, q.Page), q.PageSize < 1 ? DefaultPageSize : Math.Min(q.PageSize, MaxPageSize));

    private object[] Params(DatasetScope scope, ReportQuery q, IReadOnlyDictionary<string, object?>? extra)
    {
        var list = new List<object>
        {
            new NpgsqlParameter("all", NpgsqlDbType.Boolean) { Value = scope.Sites is null },
            new NpgsqlParameter("sites", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = scope.Sites?.ToArray() ?? [] },
            new NpgsqlParameter("site", NpgsqlDbType.Uuid) { Value = (object?)q.SiteId ?? DBNull.Value },
            new NpgsqlParameter("from", NpgsqlDbType.Date) { Value = (object?)q.From ?? DBNull.Value },
            new NpgsqlParameter("to", NpgsqlDbType.Date) { Value = (object?)q.To ?? DBNull.Value },
            new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = clock.UtcNow.ToUniversalTime() },
        };
        foreach (var (name, value) in extra ?? new Dictionary<string, object?>())
        {
            list.Add(value switch
            {
                int i => new NpgsqlParameter(name, NpgsqlDbType.Integer) { Value = i },
                DateOnly d => new NpgsqlParameter(name, NpgsqlDbType.Date) { Value = d },
                _ => new NpgsqlParameter(name, value ?? DBNull.Value),
            });
        }

        return [.. list];
    }
}
