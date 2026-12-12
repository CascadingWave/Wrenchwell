using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R2b helpers (request categories, routing, queue and detail, work order creation sources and custom fields:
/// WRQ-10, WRQ-11, WOM-01 AC2-AC5, WOM-40; PEN-31 AC5 and MOB-02 AC2 server halves). Contract:
/// Runs/Run3/work/dev_scratch/briefs/R2b_contract.md (forks F33-F38, routes, JSON names, codes, events) and
/// FunctionalSpec_Wrenchwell_Requests_v1 sections 4.1, 8.1, 8.2, 14, 15; FunctionalSpec_Wrenchwell_WorkOrders_v1 7.1, 7.6.
/// Everything new is reached through HTTP or SQL text, so this project compiles before the round exists (red at run time).
/// Plain static methods (not extension methods) so no name can collide with the R1/R2a helpers of this namespace.
///
/// Assumptions encoded (QA; the contract does not fix these - Developer rules at Gate 3 if they differ, each lives in one place here):
/// - List answers (categories, routing rules, requirements) may be a bare array or {items:[...]}: <see cref="Items"/> takes both.
/// - Category view: id, name, active, systemCode ("other" for the locked seed, else null), defaultTeamId, sortOrder, version (int,
///   the current form version), fields [{key,label,type,required,options,visibleToAnonymous}], rowVersion; GET /{id} adds a
///   history list ("versions" or "history"). Create answers 201 with the view. PUT carries rowVersion. retire/activate take
///   {rowVersion, note}.
/// - Request customValues is a JSON object keyed by the category field key; the work order customValues is a JSON object
///   keyed by the custom field definition id (text). Values: text and pick as strings, number as a JSON number, date as
///   "yyyy-MM-dd", checkbox and yesno as true/false.
/// - Queue tab values are snake_case: needs_triage (default when tab is omitted), held, needs_information, closed, spam.
/// - Routing rule create answers 201 with {id, ...}; PUT carries rowVersion; site queue PUT body {teamId}.
/// - Custom field requirement settings: GET answers the requirement list; PUT body {requirements:[{definitionId, typeId,
///   requiredAt}]} replaces the list (requiredAt create|start|closeout, omitted = closeout).
/// - Pick-list value retirement REUSES the existing definition edit: a choice removed from "choices" by PUT
///   /config/custom-fields/{id} is retired (old orders keep and show it; new orders cannot choose it).
/// </summary>
public static class Rb
{
    public const string Categories = "/api/v1/admin/requests/categories";
    public const string RoutingRules = "/api/v1/admin/requests/routing-rules";
    public const string SiteQueues = "/api/v1/admin/requests/site-queues";
    public const string Teams = "/api/v1/teams";
    public const string CustomFields = "/api/v1/config/custom-fields";
    public const string Requirements = "/api/v1/work-orders/settings/custom-field-requirements";
    public const string RequestLookups = "/api/v1/requests/lookups";

    public const string TabTriage = "needs_triage";
    public const string TabHeld = "held";
    public const string TabInfo = "needs_information";
    public const string TabClosed = "closed";
    public const string TabSpam = "spam";

    public const string RetiredTeamNotice = "requests.routing_team_retired";

    /// <summary>F33 seeds per organization.</summary>
    public static readonly string[] SeededCategories = ["Electrical", "Plumbing or leak", "Heating and cooling", "Equipment fault", "Building or structure", "Other"];

    // ------------------------------------------------------------------------------------------- answers

    public static JsonObject[] Items(JsonNode? node) => node switch
    {
        JsonArray arr => [.. arr.Select(n => n!.AsObject())],
        JsonObject o when o["items"] is JsonArray items => [.. items.Select(n => n!.AsObject())],
        JsonObject o when o["requirements"] is JsonArray reqs => [.. reqs.Select(n => n!.AsObject())],
        _ => throw new Xunit.Sdk.XunitException("expected an array or {items:[...]}: " + node?.ToJsonString()),
    };

    public static async Task<JsonNode?> GetOkAsync(ApiClient c, string url, string what)
    {
        var res = await c.GetAsync(url);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200, got {(int)res.StatusCode}: {text}");
        return JsonNode.Parse(text);
    }

    public static async Task<JsonObject> CreatedAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"{what}: expected 201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static async Task<string> TextAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    // ------------------------------------------------------------------------------------------- teams (REUSE Run 1 API)

    /// <summary>A team (optionally of one site) with members; the name gets a unique suffix.</summary>
    public static async Task<Guid> TeamAsync(ApiClient admin, string name, Guid? site = null, params Guid[] members)
    {
        var json = await CreatedAsync(await admin.PostAsync(Teams, new { name = $"{name} {Guid.NewGuid().ToString("N")[..6]}", description = (string?)null, siteId = site, rowVersion = (int?)null }), "create team");
        var id = Guid.Parse((string)json["id"]!);
        foreach (var m in members) await R2.OkJsonAsync(await admin.PostAsync($"{Teams}/{id}/members", new { userId = m }));
        return id;
    }

    public static async Task RetireTeamAsync(ApiClient admin, Guid team)
    {
        var res = await admin.PostAsync($"{Teams}/{team}/retire", new { reason = "Crew disbanded (QA)" });
        Assert.True(res.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.OK, $"retire team: {(int)res.StatusCode} {await TextAsync(res)}");
    }

    // ------------------------------------------------------------------------------------------- categories (F33)

    public static Dictionary<string, object?> Field(string key, string label, string type = "text", bool required = false, string[]? options = null, bool visibleToAnonymous = false) => new()
    {
        ["key"] = key,
        ["label"] = label,
        ["type"] = type,
        ["required"] = required,
        ["options"] = options ?? [],
        ["visibleToAnonymous"] = visibleToAnonymous,
    };

    public static Dictionary<string, object?> NewCategory(string? name = null, Guid? defaultTeam = null, params Dictionary<string, object?>[] fields) => new()
    {
        ["name"] = name ?? $"QA category {Guid.NewGuid():N}"[..24],
        ["defaultTeamId"] = defaultTeam,
        ["sortOrder"] = null,
        ["fields"] = fields,
        ["note"] = "QA setup",
    };

    public static async Task<JsonObject> CreateCategoryAsync(ApiClient admin, Dictionary<string, object?> body) =>
        await CreatedAsync(await admin.PostAsync(Categories, body), "create category");

    public static async Task<JsonObject> CategoryAsync(ApiClient c, Guid id) => await WoQa.OkAsync(await c.GetAsync($"{Categories}/{id}"), "GET category");

    public static async Task<JsonObject[]> CategoryListAsync(ApiClient c) => Items(await GetOkAsync(c, Categories, "GET categories"));

    public static int VersionOf(JsonObject category) => (int?)category["version"] ?? (int?)category["formVersion"] ?? 0;

    public static JsonObject[] FieldsOf(JsonObject category) => category["fields"] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];

    /// <summary>PUT of a category with the current values (from GET) and the given changes; returns the raw answer.</summary>
    public static async Task<HttpResponseMessage> UpdateCategoryAsync(ApiClient admin, Guid id, Action<Dictionary<string, object?>> change)
    {
        var v = await CategoryAsync(admin, id);
        var body = new Dictionary<string, object?>
        {
            ["name"] = (string?)v["name"],
            ["defaultTeamId"] = (string?)v["defaultTeamId"],
            ["sortOrder"] = (int?)v["sortOrder"],
            ["active"] = (bool?)v["active"] ?? true,
            ["fields"] = v["fields"]?.DeepClone(),
            ["rowVersion"] = (int?)v["rowVersion"],
            ["note"] = "QA edit",
        };
        change(body);
        return await admin.PutAsync($"{Categories}/{id}", body);
    }

    public static async Task<HttpResponseMessage> CategoryActionAsync(ApiClient c, Guid id, string action, ApiClient? rvFrom = null)
    {
        var rv = await (rvFrom ?? c).GetAsync($"{Categories}/{id}");
        int? rowVersion = rv.StatusCode == HttpStatusCode.OK ? (int?)(JsonNode.Parse(await rv.Content.ReadAsStringAsync()) as JsonObject)!["rowVersion"] : 0;
        return await c.PostAsync($"{Categories}/{id}/{action}", new { rowVersion, note = $"QA {action}" });
    }

    public static async Task<Guid> CategoryIdAsync(ApiClient c, string name) =>
        WoQa.Id((await CategoryListAsync(c)).Single(x => (string?)x["name"] == name));

    // ------------------------------------------------------------------------------------------- routing (F34)

    public static Dictionary<string, object?> NewRule(Guid site, Guid team, Guid? category = null, Guid? location = null) => new()
    {
        ["siteId"] = site,
        ["categoryId"] = category,
        ["locationId"] = location,
        ["teamId"] = team,
    };

    public static async Task<Guid> CreateRuleAsync(ApiClient admin, Dictionary<string, object?> body) =>
        WoQa.Id(await CreatedAsync(await admin.PostAsync(RoutingRules, body), "create routing rule"));

    public static async Task<JsonObject> RuleAsync(ApiClient c, Guid id) => await WoQa.OkAsync(await c.GetAsync($"{RoutingRules}/{id}"), "GET routing rule");

    public static async Task SiteQueueAsync(ApiClient admin, Guid site, Guid team)
    {
        var res = await admin.PutAsync($"{SiteQueues}/{site}", new { teamId = team });
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"PUT site queue: expected 200, got {(int)res.StatusCode}: {await TextAsync(res)}");
    }

    /// <summary>
    /// An enabled intake link under R2b: the link's site gets a default queue (the new enable precondition routing_queue) and then
    /// RqQa.EnabledLinkAsync does the R2a steps (mail test, reviewers, enable).
    /// </summary>
    public static async Task<RqQa.Link> EnabledLinkWithQueueAsync(RqQa.Ctx x, SmtpSink sink, Guid queueTeam, Dictionary<string, object?>? body = null)
    {
        await SiteQueueAsync(x.Admin, x.Site, queueTeam);
        return await RqQa.EnabledLinkAsync(x, sink, body);
    }

    // ------------------------------------------------------------------------------------------- requests with a category

    public static Dictionary<string, object?> WithCategory(Dictionary<string, object?> body, Guid? category, object? values)
    {
        body["categoryId"] = category;
        body["customValues"] = values;
        return body;
    }

    public static Task<string> ColumnAsync(TestDatabase fx, Guid org, Guid id, string column) => fx.RequestColumnAsync(org, id, column);

    /// <summary>GET /requests with a query string (no leading "?"); the queue answer {items, total, counts}.</summary>
    public static async Task<JsonObject> QueueAsync(ApiClient c, string query = "") =>
        await WoQa.OkAsync(await c.GetAsync(query.Length == 0 ? RqQa.Requests : $"{RqQa.Requests}?{query}"), $"GET /requests?{query}");

    public static JsonObject[] QueueItems(JsonObject queue) => [.. queue["items"]!.AsArray().Select(n => n!.AsObject())];

    public static Guid[] QueueIds(JsonObject queue) => [.. QueueItems(queue).Select(WoQa.Id)];

    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t
            """, ("t", type));

    public static Task<long> AuditAnyAsync(TestDatabase fx, Guid org, string action) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    /// <summary>old_value, new_value and reason of the latest audit event of an action (any entity) as one text.</summary>
    public static Task<string> LastAuditTextAsync(TestDatabase fx, Guid org, string action) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') FROM audit.audit_event WHERE action = @a ORDER BY seq DESC LIMIT 1",
            ("a", action)));

    // ------------------------------------------------------------------------------------------- work order custom fields (F38)

    public static object NewWoField(string label, string dataKind, string[]? choices = null) =>
        new { appliesTo = "work_order", assetClassId = (Guid?)null, label = $"{label} {Guid.NewGuid().ToString("N")[..4]}", dataKind, choices, required = false, helpText = (string?)null, sortOrder = (int?)null, rowVersion = (int?)null, note = "QA" };

    public static async Task<(Guid Id, string Label)> CreateWoFieldAsync(ApiClient admin, string label, string dataKind, string[]? choices = null)
    {
        var json = await R2.OkJsonAsync(await admin.PostAsync(CustomFields, NewWoField(label, dataKind, choices)));
        return (Guid.Parse((string)json["id"]!), (string)json["label"]!);
    }

    public static async Task<HttpResponseMessage> PutRequirementsAsync(ApiClient c, params (Guid Definition, Guid Type, string? RequiredAt)[] items) =>
        await c.PutAsync(Requirements, new { requirements = items.Select(i => new { definitionId = i.Definition, typeId = i.Type, requiredAt = i.RequiredAt }).ToArray() });

    public static async Task SetRequirementsAsync(ApiClient admin, params (Guid Definition, Guid Type, string? RequiredAt)[] items)
    {
        var res = await PutRequirementsAsync(admin, items);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"PUT custom field requirements: expected 200, got {(int)res.StatusCode}: {await TextAsync(res)}");
    }

    public static Dictionary<string, object?> WoWithValues(WoQa.Ctx x, Guid type, Dictionary<string, object?> values, Guid[]? assets = null)
    {
        var body = WoQa.NewWo(x, type: type, assets: assets);
        body["customValues"] = values;
        return body;
    }

    /// <summary>The stored custom field value of one record as text (value_text, value_number, value_date or value_bool), or null.</summary>
    public static Task<string> StoredValueAsync(TestDatabase fx, Guid org, Guid definition, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(value_text, value_number::text, value_date::text, value_bool::text)
            FROM app.custom_field_value WHERE definition_id = @d AND record_type = 'work_order' AND record_id = @r
            """, ("d", definition), ("r", record)));
}
