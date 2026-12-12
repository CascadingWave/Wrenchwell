using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R1b QA helpers (site time zone PLN-09, calendar exclusions PLN-08, deadline clocks PMS-21, carry-overs CO-1..CO-5). Everything
/// new is reached through HTTP or SQL text, so the project compiles before the round exists (red). Route contract: Developer's R1b brief
/// (dev_scratch/briefs/qa_r1b.md "Route contract"). Assumptions encoded once here (QA; the Developer rules at Gate 4 if they differ):
/// A1. JSON is camelCase of the contract names; dates are "yyyy-MM-dd"; validation answers 422 with "errors" by field (400 accepted for a
///     malformed body), refusals carry a top-level "code".
/// A2. Deadline-clock audit rows carry the clock row, an extension row or a correction row as entity_id (the Run 3 response clock writes
///     its audit on the clock row); the order id alone is NOT counted, so the order's response clock (minutes) never mixes in.
/// A3. Site-zone audit rows carry the site id or the new history row id as entity_id; exclusion audit rows carry the range id or one of the
///     range's row ids.
/// A4. Set-up SQL that moves time (order creation, template effective dates, due dates, close times) runs as the database superuser with
///     triggers off for that one statement (the R2/R6b back-dating pattern); never used to assert product behaviour.
/// </summary>
public static class R1b
{
    public const string Templates = "/api/v1/clocks/templates";
    public const string Sched = "/api/v1/scheduling/sites";
    public const string Wo = "/api/v1/work-orders";
    public const string Chicago = "America/Chicago";
    public const string Auckland = "Pacific/Auckland";

    public const string ZoneChanged = "scheduling.sitetimezone.changed";
    public const string ExclusionAdded = "scheduling.calendarexception.added";
    public const string ExclusionRemoved = "scheduling.calendarexception.removed";
    public const string ClockStarted = "workorders.clock.started";
    public const string ClockStopped = "workorders.clock.stopped";
    public const string ClockBreached = "workorders.clock.breached";
    public const string ClockRetargeted = "workorders.clock.retargeted";
    public const string SeparationCode = "wo_separation_of_duties";
    public const string NotEffectiveCode = "clk_not_effective";
    public const string InvalidTransitionCode = "clk_invalid_transition";

    // ------------------------------------------------------------------------------------------- dates

    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly ParseDay(JsonNode? n) => DateOnly.ParseExact(((string)n!)[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly LocalToday(string zone) => SiteDateMath.ToSiteLocalDate(DateTimeOffset.UtcNow, zone);

    public static string Code() => ("qa_" + Guid.NewGuid().ToString("N"))[..20];

    // ------------------------------------------------------------------------------------------- responses

    public static async Task<JsonObject> CreatedAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"{what}: expected 201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static async Task<JsonObject> OkAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static async Task<string> StatusAsync(HttpResponseMessage res, HttpStatusCode expected, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == expected, $"{what}: expected {(int)expected}, got {(int)res.StatusCode}: {text}");
        return text;
    }

    public static async Task<JsonObject> CodeAsync(HttpResponseMessage res, HttpStatusCode status, string code, string what)
    {
        var text = await StatusAsync(res, status, what);
        var json = (JsonNode.Parse(text) as JsonObject)!;
        Assert.True((string?)json["code"] == code, $"{what}: expected code {code}: {text}");
        return json;
    }

    private static string Norm(string key) => key.Replace("_", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal)
        .Replace("[", string.Empty, StringComparison.Ordinal).Replace("]", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    /// <summary>422 (400 accepted) with a field error whose key ends with one of <paramref name="fields"/> (so "params.dueDate" matches "dueDate"); returns the body text.</summary>
    public static async Task<string> FieldErrorAsync(HttpResponseMessage res, string label, params string[] fields)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, $"{label}: expected 422, got {(int)res.StatusCode}: {text}");
        var errors = (JsonNode.Parse(text) as JsonObject)?["errors"] as JsonObject;
        Assert.True(errors is not null, $"{label}: errors by field expected: {text}");
        var keys = errors!.Select(kv => Norm(kv.Key)).ToList();
        Assert.True(fields.Any(f => keys.Any(k => k.EndsWith(Norm(f), StringComparison.Ordinal))), $"{label}: expected a field error on {string.Join(" or ", fields)}: {text}");
        return text;
    }

    public static JsonObject[] Items(JsonNode? node, string key = "items") =>
        node?[key] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];

    public static Guid Id(JsonNode? n, string key = "id") => Guid.Parse((string)n![key]!);

    // ------------------------------------------------------------------------------------------- users

    public static async Task<R3bQa.U> UserAsync(TestDatabase fx, ApprovalOrg o, string role, string who, params Guid[] sites)
    {
        var email = $"{who}.{Guid.NewGuid():N}"[..24].ToLowerInvariant() + $"@{o.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserAsync(o.Org.OrgId, name, email, WoQa.Roles(role), sites.Length == 0 ? null : sites);
        return new R3bQa.U(id, await fx.SessionAsync(o.Org.Code, email), name, email);
    }

    // ------------------------------------------------------------------------------------------- clock templates (R1a routes)

    public static Dictionary<string, object?> ClockVersion(int length = 30, int extensionMaxCount = 0, int? extensionCapDays = null, DateOnly? effectiveFrom = null,
        string kind = "duration", int? capDays = null, string? citation = null, bool startDayCounts = false) => new()
    {
        ["kind"] = kind, ["unit"] = "days", ["length"] = length, ["capDays"] = capDays, ["capAnchor"] = "start", ["fixedMonth"] = null, ["fixedDay"] = null,
        ["fixedYearOffset"] = 0, ["startDayCounts"] = startDayCounts, ["endInclusive"] = true, ["roll"] = "none", ["citation"] = citation,
        ["effectiveFrom"] = effectiveFrom is { } e ? Day(e) : null, ["warnLeadDays"] = new[] { 14, 7, 3, 1 }, ["escalationRoleId"] = null,
        ["extensionMaxCount"] = extensionMaxCount, ["extensionCapDays"] = extensionCapDays,
    };

    /// <summary>Creates a template (version 1) as <paramref name="admin"/>; returns the template view.</summary>
    public static async Task<JsonObject> TemplateAsync(ApiClient admin, Dictionary<string, object?> version, Guid? nextTemplateId = null, bool regulated = false,
        string? code = null, string? name = null)
    {
        var c = code ?? Code();
        return await CreatedAsync(await admin.PostAsync(Templates, new Dictionary<string, object?>
        {
            ["id"] = R3.NewId(), ["code"] = c, ["name"] = name ?? "QA clock " + c[^4..], ["regulated"] = regulated, ["startEventCode"] = null,
            ["nextTemplateId"] = nextTemplateId, ["version"] = version, ["reason"] = "QA R1b template",
        }), "create clock template");
    }

    /// <summary>Moves version <paramref name="version"/> of a template to start on <paramref name="from"/> (set-up only, A4).</summary>
    public static Task<int> BackdateTemplateAsync(TestDatabase fx, Guid template, DateOnly from, int version = 1) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.clock_template_version SET effective_from = @d WHERE template_id = @t AND version = @v",
            ("d", from), ("t", template), ("v", version));

    // ------------------------------------------------------------------------------------------- orders

    /// <summary>Moves the order's creation back by <paramref name="days"/> so a start instant in the past is not "before the order exists" (A4).</summary>
    public static Task<int> BackdateOrderAsync(TestDatabase fx, Guid wo, int days) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET created_at = created_at - make_interval(days => @d) WHERE id = @w", ("d", days), ("w", wo));

    /// <summary>Sets a site's zone directly (set-up only for tests whose subject is not the zone change, A4).</summary>
    public static Task<int> SetSiteZoneSqlAsync(TestDatabase fx, Guid site, string zone) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.site SET time_zone = @z WHERE id = @s", ("z", zone), ("s", site));

    // ------------------------------------------------------------------------------------------- deadline clocks (PMS-21 routes)

    public static Dictionary<string, object?> StartBody(Guid template, DateTimeOffset startAt, string? startEventRef = null, DateOnly? second = null) => new()
    {
        ["templateId"] = template, ["startAt"] = startAt, ["startEventRef"] = startEventRef, ["secondInputLocalDate"] = second is { } s ? Day(s) : null,
    };

    public static Task<HttpResponseMessage> StartClockAsync(ApiClient c, Guid wo, Guid template, DateTimeOffset startAt, string? startEventRef = null, DateOnly? second = null) =>
        c.PostAsync($"{Wo}/{wo}/clocks", StartBody(template, startAt, startEventRef, second));

    public static async Task<JsonObject> StartClockOkAsync(ApiClient c, Guid wo, Guid template, DateTimeOffset startAt, string? startEventRef = null) =>
        await CreatedAsync(await StartClockAsync(c, wo, template, startAt, startEventRef), "start deadline clock");

    public static async Task<JsonObject> ClocksAsync(ApiClient c, Guid wo) => await OkAsync(await c.GetAsync($"{Wo}/{wo}/clocks"), "GET clocks");

    public static JsonObject[] Deadlines(JsonObject clocks) => Items(clocks, "deadlines");

    public static JsonObject DeadlineOf(JsonObject clocks, Guid clockId) => Deadlines(clocks).Single(d => (string?)d["id"] == clockId.ToString());

    public static Task<HttpResponseMessage> ExtendAsync(ApiClient c, Guid wo, Guid clock, DateOnly? newDue, string? reason) =>
        c.PostAsync($"{Wo}/{wo}/clocks/{clock}/extensions", new Dictionary<string, object?> { ["newDueLocalDate"] = newDue is { } d ? Day(d) : null, ["reason"] = reason });

    public static Task<HttpResponseMessage> DecideAsync(ApiClient c, Guid wo, Guid clock, Guid ext, bool approve, string? reason = "Parts on back order; verified with the vendor") =>
        c.PostAsync($"{Wo}/{wo}/clocks/{clock}/extensions/{ext}/decide", new Dictionary<string, object?> { ["approve"] = approve, ["reason"] = reason });

    public static Task<HttpResponseMessage> WithdrawAsync(ApiClient c, Guid wo, Guid clock, Guid ext) =>
        c.PostAsync($"{Wo}/{wo}/clocks/{clock}/extensions/{ext}/withdraw", new Dictionary<string, object?>());

    public static Task<HttpResponseMessage> CorrectAsync(ApiClient c, Guid wo, Guid clock, DateTimeOffset newStartAt, string? reason) =>
        c.PostAsync($"{Wo}/{wo}/clocks/{clock}/corrections", new Dictionary<string, object?> { ["newStartAt"] = newStartAt, ["reason"] = reason });

    public static Task<HttpResponseMessage> CloseClockAsync(ApiClient c, Guid wo, Guid clock, string? reasonText) =>
        c.PostAsync($"{Wo}/{wo}/clocks/{clock}/close", new Dictionary<string, object?> { ["reasonText"] = reasonText });

    public static Task<JsonObject> ClockRowAsync(TestDatabase fx, Guid org, Guid clock) =>
        R6aQa.RowAsync(fx, org, "SELECT to_jsonb(c)::text FROM app.work_order_clock c WHERE id = @id", clock);

    public static Task<long> DeadlineRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_clock WHERE work_order_id = @w AND rule_type = 'deadline'", ("w", wo));

    public static Task<long> ExtensionRowsAsync(TestDatabase fx, Guid org, Guid clock) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_clock_extension WHERE clock_id = @c", ("c", clock));

    public static Task<long> CorrectionRowsAsync(TestDatabase fx, Guid org, Guid clock) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_clock_correction WHERE clock_id = @c", ("c", clock));

    private const string OnDeadline = """
        entity_id IN (SELECT id FROM app.work_order_clock WHERE work_order_id = @w AND rule_type = 'deadline')
        OR entity_id IN (SELECT id FROM app.work_order_clock_extension WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.work_order_clock_correction WHERE work_order_id = @w)
        """;

    /// <summary>Audit rows of an action on the order's deadline clocks, their extensions or corrections (A2).</summary>
    public static Task<long> DeadlineAuditAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND ({OnDeadline})", ("a", action), ("w", wo));

    public static Task<string> DeadlineAuditTextAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"""
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || actor_kind, ' | '), '')
            FROM audit.audit_event WHERE action = @a AND ({OnDeadline})
            """, ("a", action), ("w", wo)));

    // ------------------------------------------------------------------------------------------- site time zone (PLN-09 routes)

    public static async Task<JsonObject> ZoneAsync(ApiClient c, Guid site) => await OkAsync(await c.GetAsync($"{Sched}/{site}/time-zone"), "GET site time zone");

    public static Task<HttpResponseMessage> PreviewZoneAsync(ApiClient c, Guid site, string? zone) =>
        c.PostAsync($"{Sched}/{site}/time-zone/preview", new Dictionary<string, object?> { ["timeZone"] = zone });

    public static Task<HttpResponseMessage> PutZoneAsync(ApiClient c, Guid site, string? zone, string? reason, int rowVersion, DateTimeOffset? effectiveFrom = null) =>
        c.PutAsync($"{Sched}/{site}/time-zone", new Dictionary<string, object?>
        {
            ["timeZone"] = zone, ["reason"] = reason, ["effectiveFrom"] = effectiveFrom, ["rowVersion"] = rowVersion,
        });

    public static Task<long> HistoryRowsAsync(TestDatabase fx, Guid org, Guid site) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.site_timezone_history WHERE site_id = @s", ("s", site));

    public static Task<long> ZoneAuditAsync(TestDatabase fx, Guid org, Guid site) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
            AND (entity_id = @s OR entity_id IN (SELECT id FROM app.site_timezone_history WHERE site_id = @s))
            """, ("a", ZoneChanged), ("s", site));

    public static Task<string> SiteZoneSqlAsync(TestDatabase fx, Guid org, Guid site) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT time_zone FROM app.site WHERE id = @s", ("s", site)));

    // ------------------------------------------------------------------------------------------- calendar exclusions (PLN-08 routes)

    public static Dictionary<string, object?> Exclusion(DateOnly from, DateOnly? to, string kind = "shutdown", string affects = "generation_and_capacity", string? name = "Winter shutdown",
        bool repeatsYearly = false, string? note = null) => new()
    {
        ["name"] = name, ["exclusionKind"] = kind, ["affects"] = affects, ["fromDate"] = Day(from), ["toDate"] = to is { } t ? Day(t) : null,
        ["repeatsYearly"] = repeatsYearly, ["note"] = note,
    };

    public static Task<HttpResponseMessage> AddExclusionAsync(ApiClient c, Guid site, Dictionary<string, object?> body) => c.PostAsync($"{Sched}/{site}/exclusions", body);

    public static Task<HttpResponseMessage> RetireExclusionAsync(ApiClient c, Guid site, Guid id, string? reason = "Shutdown cancelled by the plant manager") =>
        c.PostAsync($"{Sched}/{site}/exclusions/{id}/retire", new Dictionary<string, object?> { ["reason"] = reason });

    public static async Task<JsonObject> ExclusionsAsync(ApiClient c, Guid site, bool includeRetired = false) =>
        await OkAsync(await c.GetAsync($"{Sched}/{site}/exclusions?includeRetired={(includeRetired ? "true" : "false")}"), "GET exclusions");

    public static Task<long> ExclusionRowsAsync(TestDatabase fx, Guid org, Guid site) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.business_calendar_exception x JOIN app.business_calendar bc ON bc.org_id = x.org_id AND bc.id = x.calendar_id WHERE bc.site_id = @s", ("s", site));

    public static Task<long> ExclusionAuditAsync(TestDatabase fx, Guid org, string action, Guid site) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
            AND (entity_id IN (SELECT x.id FROM app.business_calendar_exception x JOIN app.business_calendar bc ON bc.org_id = x.org_id AND bc.id = x.calendar_id WHERE bc.site_id = @s)
                 OR entity_id IN (SELECT x.range_id FROM app.business_calendar_exception x JOIN app.business_calendar bc ON bc.org_id = x.org_id AND bc.id = x.calendar_id WHERE bc.site_id = @s AND x.range_id IS NOT NULL)
                 OR entity_id = @s)
            """, ("a", action), ("s", site));

    public static Task<string> ExclusionAuditTextAsync(TestDatabase fx, Guid org, string action, Guid site) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || coalesce(actor_id::text, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a
            AND (entity_id IN (SELECT x.id FROM app.business_calendar_exception x JOIN app.business_calendar bc ON bc.org_id = x.org_id AND bc.id = x.calendar_id WHERE bc.site_id = @s)
                 OR entity_id IN (SELECT x.range_id FROM app.business_calendar_exception x JOIN app.business_calendar bc ON bc.org_id = x.org_id AND bc.id = x.calendar_id WHERE bc.site_id = @s AND x.range_id IS NOT NULL)
                 OR entity_id = @s)
            """, ("a", action), ("s", site)));
}
