using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// Refused deletes are audited (PLT-23 AC1, R6d). The API maps no DELETE route at all (PLT-23 AC2, PLT-15, AST-16:
/// records are kept by the retention engine, users are deactivated, assets retired). A signed-in caller who still sends
/// DELETE to a record's address (an API call, or a screen that would try) gets the record-specific refusal instead of a
/// bare 405: the record is looked up in the caller's organization (another organization's id answers 404 exactly like a
/// missing one), nothing is changed, and the refusal surfaces as a <see cref="DeleteNotAllowedException"/> (405), which the
/// problem middleware records as a security.delete_denied event in its own transaction (the request's is rolled back).
/// The same event is written for an import "replace" and for a database guard refusal (WW002) reached through the API.
/// </summary>
public sealed class DeleteGuardMiddleware(RequestDelegate next)
{
    /// <summary>Collection segment of the address to (record type, table). Table names come only from this allow-list.</summary>
    private static readonly Dictionary<string, (string Type, string Table, string Noun)> Governed = new(StringComparer.Ordinal)
    {
        ["users"] = ("app_user", "app.app_user", "user"),
        ["roles"] = ("role", "app.role", "role"),
        ["sites"] = ("site", "app.site", "site"),
        ["locations"] = ("location_node", "app.location_node", "location"),
        ["assets"] = ("asset", "app.asset", "asset"),
        ["documents"] = ("document", "app.document", "document"),
        ["warranties"] = ("warranty", "app.warranty", "warranty"),
        ["meters"] = ("meter", "app.meter", "meter"),
        ["transfers"] = ("asset_transfer", "app.asset_transfer", "transfer"),
        ["imports"] = ("import_batch", "app.import_batch", "import batch"),
        ["exports"] = ("export_manifest", "audit.export_manifest", "export"),
        ["holds"] = ("legal_hold", "rules.legal_hold", "legal hold"),
        ["service-accounts"] = ("service_account", "app.service_account", "service account"),
        ["teams"] = ("team", "app.team", "team"),
        ["work-orders"] = ("work_order", "app.work_order", "work order"), // Run 3 R1a (spec 2.3: drafts are cancelled, never deleted)
        ["saved"] = ("saved_report", "app.saved_report", "saved report"), // Run 6 R3a (contract 0: /reports/saved/{id}; retire only)
        ["saved-reports"] = ("saved_report", "app.saved_report", "saved report"), // Run 6 R3a (the collection name of contract 0)
        ["dashboards"] = ("dashboard", "app.dashboard", "dashboard"), // Run 6 R3a (contract 0: /reports/dashboards/{id}; retire only)
        ["alerts"] = ("kpi_alert_rule", "app.kpi_alert_rule", "alert rule"), // Run 6 R3b K320 (RPT-04-AC9: /reports/alerts/{id}; retire only)
    };

    public async Task InvokeAsync(HttpContext ctx, AppDbContext db, ActorContext actor, IClock clock)
    {
        if (!HttpMethods.IsDelete(ctx.Request.Method) || !db.InTenantScope || actor.OrgId is null || ctx.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: not null } matched && IsMappedDelete(matched)
            || Target(ctx.Request.Path) is not { } target)
        {
            await next(ctx);
            return;
        }

        var (type, table, noun) = Governed[target.Collection];
        var sql = "SELECT count(*)::int AS \"Value\" FROM " + table + " t WHERE t.id = @p0";
        if (await db.Database.SqlQueryRaw<int>(sql, target.Id).SingleAsync(ctx.RequestAborted) == 0) throw new NotFoundException("Record");
        var until = await db.Set<RetentionStamp>().Where(s => s.RecordId == target.Id).OrderByDescending(s => s.RetainUntil).Select(s => (DateOnly?)s.RetainUntil).FirstOrDefaultAsync(ctx.RequestAborted);
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var kept = until is { } u && u >= today
            ? $"It is inside its retention period (kept until {u:yyyy-MM-dd})."
            : "Records are removed only by an approved purge after their retention period; until then they are kept.";
        var instead = type switch
        {
            "app_user" => " Deactivate the user instead.",
            "asset" => " Retire the asset instead.",
            "document" => " Archive the document instead.",
            "legal_hold" => " Release the hold with a reason instead.",
            "work_order" => " Cancel the work order instead.",
            "saved_report" => " Retire the report instead.",
            "dashboard" => " Retire the dashboard instead.",
            "kpi_alert_rule" => " Retire the alert rule instead.",
            _ => string.Empty,
        };
        throw new DeleteNotAllowedException($"This {noun} cannot be deleted. {kept}{instead}", type, target.Id);
    }

    private static bool IsMappedDelete(RouteEndpoint e) =>
        e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>() is { } m && m.HttpMethods.Contains(HttpMethods.Delete, StringComparer.OrdinalIgnoreCase);

    /// <summary>The last "collection/{guid}" pair of an /api/v1 address whose collection is governed, e.g. /assets/{a}/documents/{d}.</summary>
    internal static (string Collection, Guid Id)? Target(PathString path)
    {
        if (!path.StartsWithSegments("/api/v1", out var rest) || !rest.HasValue) return null;
        var parts = rest.Value!.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = parts.Length - 1; i >= 1; i--)
        {
            if (Guid.TryParse(parts[i], out var id) && Governed.ContainsKey(parts[i - 1]))
            {
                return i == parts.Length - 1 ? (parts[i - 1], id) : null; // the address must end at the record itself
            }
        }

        return null;
    }
}
