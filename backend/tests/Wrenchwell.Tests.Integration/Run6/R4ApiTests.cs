using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R4a, the API surface: PLT-29 (version policy, X-Api-Version, the /api/v2 reservation, deprecation headers from endpoint metadata, the
/// OpenAPI 3 document covering every /api/v1 endpoint with x-ww-permission, keys never hold view_costs) and RPT-24 (key reads of report rows,
/// the CSV export and KPI values with scopes reports.view / reports.export and cost ABSENT; the BI role ww_reporting: NOLOGIN, registered logins
/// see only their organization through reporting.bi_* views, a session SET app.org_id does not widen, no cost / personal / audit column granted,
/// hosted mode refused). Contract r4_contract.md section 0 (PLT-29, RPT-24); R4Q1 routes, R4Q5 codes, R4Q8 deprecation metadata. Red until R4.
/// </summary>
public sealed class R4ApiTests(TestDatabase fx)
{
    private Task<Ctx> CAsync() => CtxAsync(fx, "r6r4-api");

    private static readonly string[] CostCols = ["average_unit_cost", "averageUnitCost", "stock_value", "stockValue"];

    // ============================================================================ PLT-29

    [Fact] // PLT-29 section 1: every /api/v1 response carries X-Api-Version: v1
    public async Task PLT29_GivenAnyV1Call_WhenAnswered_ThenXApiVersionV1()
    {
        var c = await CAsync();
        var res = await c.Admin.GetAsync(Access);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(res.Headers.TryGetValues("X-Api-Version", out var v) && v.Single() == "v1", "X-Api-Version: v1");
        var refused = await fx.Api.CreateClient().GetAsync(Access); // an unauthenticated answer carries it too
        Assert.True(refused.Headers.Contains("X-Api-Version"), "the 401 answer carries X-Api-Version");
    }

    [Fact] // PLT-29-AC2: /api/v2 is reserved: GET /api/v2/anything is 404 version_not_available (entry; digest api_version_unsupported) with X-Api-Supported-Versions: v1
    public async Task PLT29_AC2_GivenV2Prefix_WhenCalled_Then404WithSupportedVersions()
    {
        var c = await CAsync();
        foreach (var res in new[] { await c.Admin.GetAsync("/api/v2/anything"), await fx.Api.CreateClient().GetAsync("/api/v2/work-orders") })
        {
            await RefusedAnyAsync(res, 404, "GET /api/v2", "version_not_available", "api_version_unsupported");
            Assert.True(res.Headers.TryGetValues("X-Api-Supported-Versions", out var v) && v.Single() == "v1", "X-Api-Supported-Versions: v1");
        }
    }

    private List<RouteEndpoint> Endpoints() => [.. fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()];

    private static object? DeprecationMeta(Endpoint e) =>
        e.Metadata.FirstOrDefault(m => m.GetType().Name.Contains("Deprecat", StringComparison.Ordinal) && m is not ObsoleteAttribute);

    [Fact] // PLT-29-AC1 (R4Q8): an endpoint marked deprecated by metadata answers its normal body with Deprecation, Sunset, Link rel="deprecation" and X-Api-Version: v1 (the one endpoint filter)
    public async Task PLT29_AC1_GivenDeprecatedEndpoint_WhenCalledBeforeSunset_ThenHeaders()
    {
        _ = await CAsync();
        var deprecated = Endpoints().Where(e => DeprecationMeta(e) is not null).ToList();
        Assert.True(deprecated.Count >= 1, "at least one endpoint carries deprecation metadata (DeprecatedEndpoint(since, sunset))");
        var get = deprecated.FirstOrDefault(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("GET") == true);
        Assert.True(get is not null, "a deprecated GET endpoint exists to call: " + string.Join(", ", deprecated.Select(e => e.RoutePattern.RawText)));
        var meta = DeprecationMeta(get!)!;
        var since = DateProp(meta, "Since", "Deprecat", "On");
        var sunset = DateProp(meta, "Sunset");
        Assert.True(since is not null && sunset is not null, $"{meta.GetType().Name} exposes its since and sunset dates");
        Assert.True(sunset!.Value.DayNumber - since!.Value.DayNumber >= 180, $"{get!.RoutePattern.RawText}: sunset at least 180 days after deprecation");

        var c = await CAsync();
        var path = Regex.Replace(get.RoutePattern.RawText!, @"\{[^}]+\}", Guid.CreateVersion7().ToString());
        var res = await c.Admin.GetAsync(path);
        Assert.NotEqual(HttpStatusCode.Gone, res.StatusCode);
        Assert.True(res.Headers.Contains("Deprecation"), $"{path}: Deprecation header");
        Assert.True(res.Headers.Contains("Sunset"), $"{path}: Sunset header");
        Assert.True(res.Headers.TryGetValues("Link", out var links) && links.Any(l => l.Contains("rel=\"deprecation\"", StringComparison.Ordinal)), $"{path}: Link rel=deprecation");
        Assert.True(res.Headers.TryGetValues("X-Api-Version", out var v) && v.Single() == "v1");
    }

    private static string Template(string raw) => Regex.Replace(raw, @"\{([^}:=?]+)[^}]*\}", "{$1}").TrimEnd('/');

    private static bool Excluded(string raw) =>
        raw.StartsWith("/api/v1/operator", StringComparison.Ordinal) || raw.StartsWith("/api/v1/auth", StringComparison.Ordinal)
        || raw.StartsWith("/api/v1/account", StringComparison.Ordinal) || raw.StartsWith("/api/v1/public", StringComparison.Ordinal)
        || raw.StartsWith("/api/v1/openapi", StringComparison.Ordinal);

    [Fact] // PLT-29-AC3 / CS 8: GET /api/v1/openapi.json (signed in) is an OpenAPI 3 document; every /api/v1 route (except operator, auth, account, public) is an operation with its method and x-ww-permission; anonymous is 401
    public async Task PLT29_AC3_GivenOpenApiDocument_WhenRead_ThenCoversEveryV1EndpointWithPermission()
    {
        var c = await CAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await fx.Api.CreateClient().GetAsync(OpenApi)).StatusCode);
        var res = await c.Admin.GetAsync(OpenApi);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET {OpenApi}: 200, got {(int)res.StatusCode}: {text[..Math.Min(400, text.Length)]}");
        var doc = JsonNode.Parse(text) as JsonObject ?? throw new Xunit.Sdk.XunitException("the document is a JSON object");
        Assert.StartsWith("3.", (string?)doc["openapi"] ?? string.Empty, StringComparison.Ordinal);
        var paths = doc["paths"] as JsonObject ?? throw new Xunit.Sdk.XunitException("the document has paths");
        var norm = paths.ToDictionary(p => Template(p.Key.StartsWith("/api/v1", StringComparison.Ordinal) ? p.Key : "/api/v1" + p.Key), p => p.Value as JsonObject);

        var missing = new List<string>();
        var noPermission = new List<string>();
        foreach (var e in Endpoints().Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1", StringComparison.Ordinal) && !Excluded(e.RoutePattern.RawText!)))
        {
            var key = Template(e.RoutePattern.RawText!);
            foreach (var method in e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
            {
                if (!norm.TryGetValue(key, out var item) || item?[method.ToLowerInvariant()] is not JsonObject op) missing.Add($"{method} {key}");
                else if (op["x-ww-permission"] is null && op["x-required-permission"] is null) noPermission.Add($"{method} {key}");
            }
        }

        Assert.True(missing.Count == 0, $"{missing.Count} routes missing from the document, e.g. " + string.Join("; ", missing.Take(15)));
        Assert.True(noPermission.Count == 0, $"{noPermission.Count} operations without x-ww-permission, e.g. " + string.Join("; ", noPermission.Take(15)));
        Assert.DoesNotContain(norm.Keys, k => k.StartsWith("/api/v1/operator", StringComparison.Ordinal));
    }

    [Fact] // PLT-29-AC5 / CO-R6-7 item 3 (A7): the issue route's operation lists "work_orders.execute or work_orders.edit"
    public async Task PLT29_AC5_GivenOpenApiDocument_WhenIssueRouteRead_ThenAnyOfPermissionListed()
    {
        var c = await CAsync();
        var doc = JsonNode.Parse(await (await c.Admin.GetAsync(OpenApi)).Content.ReadAsStringAsync()) as JsonObject;
        var item = (doc?["paths"] as JsonObject)?.FirstOrDefault(p => Template(p.Key).EndsWith("/work-orders/{id}/part-lines/{lineId}/issue", StringComparison.Ordinal)).Value;
        var perm = item?["post"]?["x-ww-permission"]?.ToJsonString() ?? string.Empty;
        Assert.Contains("work_orders.execute", perm, StringComparison.Ordinal);
        Assert.Contains("work_orders.edit", perm, StringComparison.Ordinal);
    }

    [Fact] // PLT-29-AC5 / RPT-24-AC2 (pinned): a service account or key with scope work_orders.view_costs is refused; nothing is created; the key cannot read users, roles or configuration (403)
    public async Task PLT29_AC5_GivenViewCostsScope_WhenRequested_ThenRefusedAndHumanOnlyAreas403()
    {
        var c = await CAsync();
        var before = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.service_account");
        var res = await ServiceAccountRawAsync(c.Admin, c.AdminId, "QA cost feed", "work_orders.view", "work_orders.view_costs");
        Assert.True((int)res.StatusCode is 400 or 403 or 422, $"view_costs scope refused, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(before, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.service_account"));

        var account = await R6.ServiceAccountAsync(c.Admin, c.AdminId, "QA plain feed " + Hex(6), "work_orders.view");
        var keyRes = await c.Admin.PostAsync($"/api/v1/service-accounts/{account}/keys", new { label = "qa key", scopes = new[] { "work_orders.view_costs" }, expiresOn = InDays(30) });
        Assert.True((int)keyRes.StatusCode is 400 or 403 or 422, $"key scope view_costs refused, got {(int)keyRes.StatusCode}");

        var (_, key, _) = await KeyAsync(c.Admin, c.AdminId, "QA scoped", "work_orders.view", "reports.view");
        using var http = R6.Machine(fx, key);
        foreach (var path in new[] { "/api/v1/users", "/api/v1/roles", "/api/v1/rules/sets" })
            Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(path)).StatusCode);
    }

    // ============================================================================ RPT-24 Part A (keys)

    private async Task<(Ctx C, string PartA, string PartB)> StockAsync()
    {
        var c = await CAsync();
        var (pa, _, _) = await Inv.StockedAsync(fx, c.I, c.SiteA, 3m);
        var (pb, _, _) = await Inv.StockedAsync(fx, c.I, c.SiteB, 4m);
        return (c, (string)(await Inv.GetPartAsync(c.Admin, pa))["partNumber"]!, (string)(await Inv.GetPartAsync(c.Admin, pb))["partNumber"]!);
    }

    [Fact] // RPT-24-AC1 / AC2: a key with reports.view + inventory.view reads GET /reports/RW-PT-01/rows?page=1: 200 page envelope (items, page, pageSize, total), cost columns ABSENT (not zero, not null); the human administrator sees them; the key use is audited
    public async Task RPT24_AC1_AC2_GivenScopedKey_WhenReadingRows_ThenPageWithoutCostAndAudited()
    {
        var (c, partA, _) = await StockAsync();
        var (_, key, keyId) = await KeyAsync(c.Admin, c.AdminId, "QA BI feed", "reports.view", "inventory.view");
        using var http = R6.Machine(fx, key);
        var used = await fx.AuditCountAsync(c.Org, "security.api_key_used", keyId);

        var res = await http.GetAsync(RowsPath("RW-PT-01", "page=1"));
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"key rows: 200, got {(int)res.StatusCode}: {body}");
        var page = JsonNode.Parse(body) as JsonObject ?? [];
        Assert.True(page["items"] is JsonArray && page["page"] is not null && page["pageSize"] is not null && page["total"] is not null, "page envelope: " + body[..Math.Min(300, body.Length)]);
        Assert.Contains(partA, body, StringComparison.Ordinal);
        var keys = Inv.AllKeys(page["items"]).Concat(ItemsOf(page["columns"]).Select(col => S(col, "key") ?? S(col, "code") ?? string.Empty)).ToHashSet();
        Assert.True(!CostCols.Any(keys.Contains), "no cost column for a key: " + string.Join(", ", keys.Where(k => CostCols.Contains(k))));
        Assert.True(await fx.AuditCountAsync(c.Org, "security.api_key_used", keyId) > used, "the key use is audited");

        var human = await c.Admin.GetAsync(RowsPath("RW-PT-01", "page=1"));
        var humanBody = await human.Content.ReadAsStringAsync();
        Assert.True(human.StatusCode == HttpStatusCode.OK, $"human rows: 200, got {(int)human.StatusCode}: {humanBody}");
        Assert.True(CostCols.Any(k => humanBody.Contains($"\"{k}\"", StringComparison.Ordinal)), "the administrator sees the cost column");
    }

    [Fact] // RPT-24-AC1 negative: the key as a query parameter is refused before anything is read (400 per entry; Run 5 code answers 422: both accepted)
    public async Task RPT24_AC1_GivenKeyInQuery_WhenCalled_ThenRefused()
    {
        var c = await CAsync();
        var (_, key, _) = await KeyAsync(c.Admin, c.AdminId, "QA BI feed", "reports.view", "inventory.view");
        using var http = R6.Machine(fx, null);
        var res = await http.GetAsync(RowsPath("RW-PT-01", "page=1&api_key=" + Uri.EscapeDataString(key)));
        Assert.True((int)res.StatusCode is 400 or 422, $"key in the query refused, got {(int)res.StatusCode}");
    }

    [Fact] // RPT-24-AC3 / AC4: a key with reports.view only is 403 on export.csv; with reports.export the CSV streams with a UTF-8 BOM, no cost header, and one reporting.export.created event
    public async Task RPT24_AC3_AC4_GivenKeys_WhenExportingCsv_ThenScopeEnforcedBomAndOneEvent()
    {
        var (c, partA, _) = await StockAsync();
        var (_, viewKey, _) = await KeyAsync(c.Admin, c.AdminId, "QA view only", "reports.view", "inventory.view");
        using (var viewOnly = R6.Machine(fx, viewKey))
            Assert.Equal(HttpStatusCode.Forbidden, (await viewOnly.GetAsync(CsvPath("RW-PT-01"))).StatusCode);

        var (_, key, _) = await KeyAsync(c.Admin, c.AdminId, "QA export", "reports.view", "reports.export", "inventory.view", "inventory.export");
        using var http = R6.Machine(fx, key);
        var seq = await SeqAsync(fx, c.Org);
        var res = await http.GetAsync(CsvPath("RW-PT-01"));
        var bytes = await res.Content.ReadAsByteArrayAsync();
        var text = new UTF8Encoding(false).GetString(bytes);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"key CSV: 200, got {(int)res.StatusCode}: {text}");
        Assert.True(Inv.HasBom(bytes), "UTF-8 with BOM");
        var header = text.TrimStart('﻿').Split("\r\n")[0];
        Assert.Empty(R3Fix.CostHeaders(header));
        Assert.Contains(partA, text, StringComparison.Ordinal);
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, R3Fix.ExportCreatedRpt, seq));
    }

    [Fact] // RPT-24 Part A / E-19: GET /kpis for a key marks a cost KPI available false with reason "not available to API keys" and carries no value for it
    public async Task RPT24_AC2_GivenKey_WhenListingKpis_ThenCostKpiUnavailable()
    {
        var c = await CAsync();
        var (_, key, _) = await KeyAsync(c.Admin, c.AdminId, "QA KPI feed", "reports.view", "work_orders.view");
        using var http = R6.Machine(fx, key);
        var res = await http.GetAsync(KpisApi);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET /kpis: 200, got {(int)res.StatusCode}: {body}");
        var all = ItemsOf(JsonNode.Parse(body));
        var downtime = all.SingleOrDefault(k => S(k, "code") == Downtime);
        if (downtime is not null)
        {
            Assert.False(B(downtime, "available") ?? true, "cost.downtime is not available to a key: " + downtime.ToJsonString());
            Assert.Contains("not available to API keys", downtime.ToJsonString(), StringComparison.OrdinalIgnoreCase);
            Assert.True(downtime["value"] is null && downtime["latestValue"] is null, "no cost figure for a key");
        }

        Assert.Contains(all, k => S(k, "code") == Backlog);
    }

    [Fact] // RPT-24-AC5: GET /kpis/{code}/values for a key returns each snapshot value with its definitionVersion and asOf (computed_at); the definition endpoint returns the formula text; an unknown code is 404; another org's site is 404
    public async Task RPT24_AC5_GivenSnapshots_WhenKeyReadsValues_ThenVersionAndAsOfPerValue()
    {
        var c = await CAsync();
        var today = await TodayAsync(fx, c.Org);
        await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteA, today.AddDays(-3), 4m);
        await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteA, today.AddDays(-2), 5m);
        var (_, key, _) = await KeyAsync(c.Admin, c.AdminId, "QA KPI feed", "reports.view", "work_orders.view");
        using var http = R6.Machine(fx, key);

        var res = await http.GetAsync($"{KpisApi}/{Backlog}/values?siteId={c.SiteA}&from={Day(today.AddDays(-5))}&to={Day(today.AddDays(-1))}&grain=day");
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"values: 200, got {(int)res.StatusCode}: {body}");
        var values = ItemsOf(JsonNode.Parse(body) is JsonObject o && o["values"] is JsonArray va ? va : JsonNode.Parse(body));
        Assert.True(values.Length >= 2, "two snapshot values: " + body);
        Assert.All(values, v => Assert.True((v["definitionVersion"] ?? v["definition_version"]) is not null && (v["asOf"] ?? v["computedAt"] ?? v["computed_at"]) is not null,
            "each value carries definitionVersion and asOf: " + v.ToJsonString()));

        var def = await http.GetAsync($"{KpisApi}/{Backlog}/definition");
        Assert.Equal(HttpStatusCode.OK, def.StatusCode);
        Assert.Contains("formula", (await def.Content.ReadAsStringAsync()).ToLowerInvariant(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{KpisApi}/no.such_kpi/values?siteId={c.SiteA}")).StatusCode);

        var other = await CtxAsync(fx, "r6r4-api-b");
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{KpisApi}/{Backlog}/values?siteId={other.SiteA}&from={Day(today.AddDays(-5))}&to={Day(today)}")).StatusCode);
    }

    // ============================================================================ RPT-24 Part B (BI role, installed mode)

    private static string RoleName(string tag) => $"qa_bi_{tag}_{Guid.NewGuid().ToString("N")[..8]}";

    private async Task<(Guid A, Guid B)> BiOrgsAsync()
    {
        var a = await CtxAsync(fx, "r6r4-bi-a");
        var b = await CtxAsync(fx, "r6r4-bi-b");
        await OrderAtAsync(fx, a, siteB: false);
        await OrderAtAsync(fx, b, siteB: false);
        return (a.Org, b.Org);
    }

    [Fact] // RPT-24 / A1: ww_reporting exists, NOLOGIN, not BYPASSRLS, not superuser; reporting.current_bi_org() and reporting.register_bi_login(role, org_id) exist; ww_reporting has no privilege on audit.* or v_audit_chain_health
    public async Task RPT24_A1_GivenCatalog_WhenRead_ThenRoleNologinFunctionsAndNoAuditGrant()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal("false|false|false", await Sql.ScalarAsync<string>(owner,
            "SELECT rolcanlogin || '|' || rolbypassrls || '|' || rolsuper FROM pg_roles WHERE rolname = 'ww_reporting'"));
        Assert.Equal(2L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'reporting' AND p.proname IN ('current_bi_org', 'register_bi_login')
            """));
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_reporting', 'audit.audit_event', 'SELECT')"));
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_reporting', 'reporting.v_audit_chain_health', 'SELECT')"));
        Assert.True(await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_views WHERE schemaname = 'reporting' AND viewname LIKE 'bi\\_%'") >= 1, "reporting.bi_* views exist");
    }

    [Fact] // RPT-24-AC7: L1 registered to A sees only A's rows in reporting.bi_work_orders, before and after SET app.org_id = B; L2 registered to B sees only B's; L3 (member, unregistered) sees none (fail closed). NC1_: the registered login does reach its rows
    public async Task RPT24_AC7_NC1_GivenRegisteredLogins_WhenSelecting_ThenOwnOrganizationOnlyAndSetDoesNotWiden()
    {
        var (a, b) = await BiOrgsAsync();
        string l1 = RoleName("l1"), l2 = RoleName("l2"), l3 = RoleName("l3");
        await using var su = await fx.OpenAsync(DbRole.Super);
        await using var tx = await su.BeginTransactionAsync();
        foreach (var r in new[] { l1, l2, l3 }) await Sql.ExecAsync(su, $"CREATE ROLE {r} LOGIN IN ROLE ww_reporting");
        await Sql.ExecAsync(su, $"SELECT reporting.register_bi_login('{l1}', '{a}'::uuid)");
        await Sql.ExecAsync(su, $"SELECT reporting.register_bi_login('{l2}', '{b}'::uuid)");

        async Task<(long All, long Own)> CountAs(string role, Guid own)
        {
            await Sql.ExecAsync(su, $"SET LOCAL ROLE {role}");
            var all = await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM reporting.bi_work_orders");
            var mine = await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM reporting.bi_work_orders WHERE org_id = @o", ("o", own));
            await Sql.ExecAsync(su, "RESET ROLE");
            return (all, mine);
        }

        var l1Before = await CountAs(l1, a);
        Assert.True(l1Before.Own > 0, "NC1_: L1 reaches organization A's rows"); // negative control
        Assert.Equal(l1Before.Own, l1Before.All);
        await Sql.ExecAsync(su, $"SET LOCAL ROLE {l1}");
        await Sql.ExecAsync(su, "SELECT set_config('app.org_id', @b, true)", ("b", b.ToString()));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM reporting.bi_work_orders WHERE org_id = @b", ("b", b)));
        Assert.Equal(l1Before.All, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM reporting.bi_work_orders"));
        await Sql.ExecAsync(su, "RESET ROLE");

        var l2c = await CountAs(l2, b);
        Assert.True(l2c.Own > 0 && l2c.Own == l2c.All, $"L2 sees B only ({l2c.Own}/{l2c.All})");
        Assert.Equal(0L, (await CountAs(l3, a)).All);
        await tx.RollbackAsync();
    }

    [Fact] // RPT-24-AC8: L1 cannot INSERT/UPDATE/DELETE through a view, cannot SELECT app.work_order or audit.audit_event, cannot CREATE TABLE: every statement 42501
    public async Task RPT24_AC8_GivenLogin_WhenWritingOrReachingBaseColumns_Then42501()
    {
        var (a, _) = await BiOrgsAsync();
        var l1 = RoleName("w1");
        await using var su = await fx.OpenAsync(DbRole.Super);
        await using var tx = await su.BeginTransactionAsync();
        await Sql.ExecAsync(su, $"CREATE ROLE {l1} LOGIN IN ROLE ww_reporting");
        await Sql.ExecAsync(su, $"SELECT reporting.register_bi_login('{l1}', '{a}'::uuid)");
        await Sql.ExecAsync(su, $"SET LOCAL ROLE {l1}");
        foreach (var sql in new[]
                 {
                     "UPDATE reporting.bi_work_orders SET org_id = org_id", "DELETE FROM reporting.bi_work_orders", "INSERT INTO reporting.bi_work_orders SELECT * FROM reporting.bi_work_orders LIMIT 1",
                     "SELECT * FROM app.work_order LIMIT 1", "SELECT count(*) FROM audit.audit_event", "CREATE TABLE public.qa_bi_probe (x int)",
                 })
        {
            var ex = await TryAsync(su, sql);
            Assert.True(ex is not null && ex.SqlState == PostgresErrorCodes.InsufficientPrivilege,
                $"{sql}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
        }

        await tx.RollbackAsync();
    }

    /// <summary>Column names that are cost, personal or free text (RPT-24-AC6); a bare KPI "value" is not cost.</summary>
    public static bool Forbidden(string column) =>
        Regex.IsMatch(column, @"(?i)cost|price|total|amount|(^|_)rate($|_)|stock_value|labou?r|user|(^|_)name($|_)|email|note|title|comment|description|_by$");

    [Fact] // RPT-24-AC6: no column of a reporting.bi_* view and no column granted to ww_reporting is cost, personal or free text; the scanner flags a planted unit_cost_usd (negative control)
    public async Task RPT24_AC6_GivenBiViewsAndGrants_WhenScanned_ThenNoCostPersonalOrAuditColumns()
    {
        Assert.True(Forbidden("unit_cost_usd") && Forbidden("assigned_to_name") && Forbidden("created_by") && !Forbidden("value") && !Forbidden("site_id")); // control
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var viewCols = await Sql.RowsAsync(owner, "SELECT c.table_name || '.' || c.column_name FROM information_schema.columns c JOIN information_schema.views v ON v.table_schema = c.table_schema AND v.table_name = c.table_name WHERE c.table_schema = 'reporting' AND c.table_name LIKE 'bi\\_%'");
        Assert.NotEmpty(viewCols);
        var granted = await Sql.RowsAsync(owner, "SELECT table_schema || '.' || table_name || '.' || column_name FROM information_schema.column_privileges WHERE grantee = 'ww_reporting'");
        var bad = viewCols.Concat(granted).Where(x => Forbidden(x.Split('.').Last())).ToList();
        Assert.True(bad.Count == 0, "forbidden BI columns: " + string.Join(", ", bad));
        Assert.DoesNotContain(granted, g => g.StartsWith("audit.", StringComparison.Ordinal));
    }

    [Fact] // RPT-24-AC9 / RS8: hosted mode does not offer the views: register_bi_login for a hosted organization is refused; no login is registered
    public async Task RPT24_AC9_GivenHostedOrganization_WhenRegisteringLogin_ThenRefused()
    {
        var org = await fx.CreateOrganizationAsync($"qa-hosted-{Guid.NewGuid().ToString("N")[..6]}", "QA hosted org");
        var l = RoleName("h1");
        await using var su = await fx.OpenAsync(DbRole.Super);
        await using var tx = await su.BeginTransactionAsync();
        await Sql.ExecAsync(su, "UPDATE platform.organization SET deployment_mode = 'hosted', row_version = row_version + 1 WHERE id = @o", ("o", org));
        await Sql.ExecAsync(su, $"CREATE ROLE {l} LOGIN IN ROLE ww_reporting");
        var ex = await TryAsync(su, $"SELECT reporting.register_bi_login('{l}', '{org}'::uuid)");
        Assert.True(ex is not null, "register_bi_login refuses a hosted organization");
        await Sql.ExecAsync(su, $"SET LOCAL ROLE {l}");
        Assert.Equal(0L, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM reporting.bi_work_orders"));
        await tx.RollbackAsync();
    }
}
