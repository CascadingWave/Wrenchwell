using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R3a QA helpers (reports, dashboards, export: RPT-01, 02, 19, 22, 20, 04, 23, PLT-31, CO-R6-6). Contract:
/// Runs/Run6/work/dev_scratch/r3_contract.md (section 0 = orchestrator rulings, binding; the entries' numbers win over the contract's defaults).
/// Written before R3 exists: routes are JSON over HTTP, tables are SQL text, no Reporting type is referenced, so the project compiles and the
/// tests fail at run time (red). Synthetic data only. QA decisions where the documents disagree or name no field (each lives here once):
/// R3Q1. Catalog codes are the Reporting spec section 13 codes (RW-WO-01 ...), parsed from docs/prebuild/FunctionalSpec_Wrenchwell_Reporting_v1.md
///       (orchestrator ruling; the entries' WRK-01 / INV-02 / CST-01 / PUR-01 map to RW-WO-01 / RW-PT-04 / RW-CO-01 / RW-PU-01).
/// R3Q2. GET /reports/catalog answers families with items; every object carrying a "code" that starts "RW-" is a catalog item (the walk does not
///       depend on the nesting). An item carries title, description, available, reason, sourceVerb (or sourceArea + sourceVerb) and canExport.
/// R3Q3. A run (catalog, builder, saved) answers { columns: [{ key, label, type, cost }], rows: [{ key: value }], total, truncated, maxRows,
///       live | asOf } (the R2 ReportRunResult shape). A cost or price column is one flagged [C] or [P] in spec section 11.1, compared without
///       case and underscores (unit_cost == unitCost), or one whose "cost" flag is true.
/// R3Q4. Builder body { dataset, columns[], filters[{ column, op, value }], sort[{ column, dir }], groupBy, aggregates[{ column, fn }] } with the
///       spec 11 dataset codes (ds_work_orders) and the spec 11.1 snake_case column codes. Error codes are the orchestrator's: column_unknown,
///       column_cost_forbidden, operator_invalid, query_timeout (the entries' unknown_column / report_timeout / spec_* are overruled).
/// R3Q5. Refusals carry the code in the body (top-level "code", or the problem type urn with dashes); export_too_large carries rowCount and
///       maxRows somewhere in the body.
/// R3Q6. Every POST sends X-Client-Operation-Id (harmless where not required); PUT is sent with one too.
/// R3Q7. Rule data is set as an organization version of the set (R5 OrgRulesAsync pattern). The work, request, scheduling, automation and
///       override export cap is set on every candidate set name at once (contract "exports", entry CO-R6-6 "work.export", inventory.export for
///       the override report): the Developer picks one name, the test does not care which.
/// R3Q8. Alert recipient refusal: 422 with recipient_invalid (contract 5) or recipient_not_user (RPT-04-AC6): both accepted (documents disagree).
/// </summary>
public static class R3Fix
{
    // ------------------------------------------------------------------------------------------- routes (contract 2 to 6)

    public const string Catalog = Base + "/catalog";
    public const string Builder = Base + "/builder/run";
    public const string Saved = Base + "/saved";
    public const string Dashboards = Base + "/dashboards";
    public const string Home = Dashboards + "/home";
    public const string OpsPage = Base + "/operations";
    public const string Alerts = Base + "/alerts";
    public const string ImportsExports = Base + "/imports-exports";

    public static string RunPath(string code, string? query = null) => $"{Catalog}/{code}/run" + (query is null ? string.Empty : "?" + query);

    public static string ExportPath(string code, string? query = null) => $"{Catalog}/{code}/export" + (query is null ? string.Empty : "?" + query);

    // ------------------------------------------------------------------------------------------- names

    public const string ExportCreatedRpt = "reporting.export.created";
    public const string ReportSaved = "reporting.report.saved";
    public const string ReportShared = "reporting.report.shared";
    public const string ReportRetired = "reporting.report.retired";
    public const string DashboardSaved = "reporting.dashboard.saved";
    public const string DashboardRetired = "reporting.dashboard.retired";
    public const string AlertSaved = "reporting.alert.saved";
    public const string AlertRetired = "reporting.alert.retired";
    public const string AlertFired = "reporting.alert.fired";
    public const string DeleteDenied = "security.delete_denied";
    public const string NotForRole = "Not available for your role";

    // ------------------------------------------------------------------------------------------- spec (R3Q1, R3Q3)

    private static string? _specText;

    public static string SpecText
    {
        get
        {
            if (_specText is not null) return _specText;
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var p = Path.Combine(dir.FullName, "docs", "prebuild", "FunctionalSpec_Wrenchwell_Reporting_v1.md");
                if (File.Exists(p)) return _specText = File.ReadAllText(p);
            }

            throw new InvalidOperationException("docs/prebuild/FunctionalSpec_Wrenchwell_Reporting_v1.md not found above the test output");
        }
    }

    /// <summary>The report codes of the Reporting spec section 13 table (first cell of each row).</summary>
    public static string[] SpecCodes()
    {
        var s13 = Section(SpecText, "## 13.", "## 14.");
        return [.. Regex.Matches(s13, @"^\|\s*(RW-[A-Z]{2}-\d{2})\s*\|", RegexOptions.Multiline).Select(m => m.Groups[1].Value)];
    }

    /// <summary>Spec 13 row of <paramref name="code"/>: (title, family, dataset cell, cost cell).</summary>
    public static (string Title, string Family, string Dataset, string Cost) SpecRow(string code)
    {
        var s13 = Section(SpecText, "## 13.", "## 14.");
        var line = s13.Split('\n').Single(l => l.StartsWith("| " + code + " ", StringComparison.Ordinal));
        var cells = line.Split('|').Select(x => x.Trim()).ToArray();
        return (cells[2], cells[3], cells[4], cells[6]);
    }

    /// <summary>Every column flagged [C] (cost) or [P] (price) in spec section 11.1, normalised (lower case, no underscores).</summary>
    public static HashSet<string> SpecCostColumns(bool price = true)
    {
        var s = Section(SpecText, "### 11.1", "### 11.2");
        var flag = price ? @"\[(C|P)\]" : @"\[C\]";
        return [.. Regex.Matches(s, @"`?([a-z_]+)`?(?::[a-z]+(?:\([^)]*\))?)?\s*" + flag).Select(m => Norm(m.Groups[1].Value))];
    }

    private static string Section(string text, string from, string to)
    {
        var a = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(a >= 0, $"spec section {from}");
        var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
        return b < 0 ? text[a..] : text[a..b];
    }

    public static string Norm(string s) => s.Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    // ------------------------------------------------------------------------------------------- JSON walking

    public static IEnumerable<JsonObject> Objects(JsonNode? n)
    {
        switch (n)
        {
            case JsonObject o:
                yield return o;
                foreach (var (_, v) in o)
                foreach (var inner in Objects(v))
                    yield return inner;
                break;
            case JsonArray a:
                foreach (var item in a)
                foreach (var inner in Objects(item))
                    yield return inner;
                break;
        }
    }

    /// <summary>The first number under a key named <paramref name="key"/> (case-insensitive) anywhere in <paramref name="n"/>.</summary>
    public static decimal? FindNumber(JsonNode? n, string key)
    {
        foreach (var o in Objects(n))
        foreach (var (k, v) in o)
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase) && v is JsonValue jv && jv.TryGetValue<decimal>(out var d))
                return d;
        return null;
    }

    public static JsonNode? Parse(string text)
    {
        try
        {
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------------------------------- answers (R3Q5)

    public static bool HasCode(string body, string code) =>
        body.Contains(code, StringComparison.Ordinal) || body.Contains(code.Replace('_', '-'), StringComparison.Ordinal);

    public static async Task<string> RefusedCodeAsync(HttpResponseMessage res, int status, string code, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status, $"{what}: expected {status}, got {(int)res.StatusCode}: {body}");
        Assert.True(HasCode(body, code), $"{what}: expected code {code}: {body}");
        return body;
    }

    /// <summary>422 export_too_large with rowCount and maxRows, and no CSV body (nothing streamed).</summary>
    public static async Task TooLargeAsync(HttpResponseMessage res, long rowCount, long maxRows, string what)
    {
        var body = await RefusedCodeAsync(res, 422, "export_too_large", what);
        Assert.False(body.StartsWith('﻿') || res.Content.Headers.ContentType?.MediaType == "text/csv", $"{what}: refused before the first byte (no CSV): {body}");
        var json = Parse(body);
        Assert.True(FindNumber(json, "rowCount") == rowCount, $"{what}: rowCount {rowCount}: {body}");
        Assert.True(FindNumber(json, "maxRows") == maxRows, $"{what}: maxRows {maxRows}: {body}");
    }

    /// <summary>A streamed answer: no Content-Length header (read from the raw headers, before the body is buffered into a length).</summary>
    public static void AssertStreamed(HttpResponseMessage res, string what)
    {
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: 200, got {(int)res.StatusCode}");
        var hasLength = res.Content.Headers.NonValidated.Contains("Content-Length") || res.Headers.NonValidated.Contains("Content-Length");
        Assert.False(hasLength, $"{what}: a streamed CSV has no Content-Length (chunked; Results.Stream, not Results.File(byte[]))");
    }

    public sealed record Sheet(HttpResponseMessage Res, byte[] Bytes, string Text)
    {
        public string[] Lines => Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        public string Header => Lines.Length > 0 ? Lines[0] : string.Empty;

        public int DataRows => Math.Max(0, Lines.Length - 1);
    }

    /// <summary>GET a CSV: asserts 200, streamed, UTF-8 with BOM; returns the body.</summary>
    public static async Task<Sheet> StreamedCsvAsync(ApiClient c, string path)
    {
        var res = await c.GetAsync(path);
        var hasLength = res.Content.Headers.NonValidated.Contains("Content-Length") || res.Headers.NonValidated.Contains("Content-Length");
        var bytes = await res.Content.ReadAsByteArrayAsync();
        var text = new UTF8Encoding(false).GetString(bytes);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET {path}: 200, got {(int)res.StatusCode}: {text}");
        Assert.False(hasLength, $"GET {path}: a streamed CSV has no Content-Length (chunked)");
        Assert.True(Inv.HasBom(bytes), $"GET {path}: UTF-8 with BOM");
        return new Sheet(res, bytes, text.TrimStart('﻿'));
    }

    // ------------------------------------------------------------------------------------------- rule data (R3Q7)

    /// <summary>The organization's own approved next version of <paramref name="set"/> holding the given keys, in force since yesterday.</summary>
    public static async Task RulesAsync(TestDatabase fx, Guid org, Guid approver, Guid creator, string set, params (string Key, object Value)[] values)
    {
        var setId = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, @n, (SELECT coalesce(max(version), 0) + 1 FROM rules.rule_set WHERE org_id = @o AND name = @n), 'QA organization rule R3 (synthetic)',
                    current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", org), ("id", setId), ("n", set), ("a", approver), ("c", creator));
        foreach (var (key, value) in values)
        {
            var (kind, column, param) = value switch
            {
                bool b => ("bool", "value_bool", (object)b),
                int or decimal or double or long => ("number", "value_number", (object)Convert.ToDecimal(value, CultureInfo.InvariantCulture)),
                _ => ("json", "value_json", (object)JsonSerializer.Serialize(value)),
            };
            var cast = kind == "json" ? "@v::jsonb" : "@v";
            await fx.SuperExecAsync($"""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, {column}, citation, effective_from, created_by, updated_by)
                VALUES (@o, uuidv7(), @s, @k, '{kind}', {cast}, 'QA organization rule R3 (synthetic)', current_date - 1, @c, @c)
                """, ("o", org), ("s", setId), ("k", key), ("v", param), ("c", creator));
        }
    }

    public static Task RulesAsync(TestDatabase fx, Ctx c, string set, params (string Key, object Value)[] values) => RulesAsync(fx, c.Org, c.Admin2Id, c.AdminId, set, values);

    /// <summary>Every export cap rule set to <paramref name="max"/> (R3Q7); reporting.export keeps queue_rows 10000.</summary>
    public static async Task CapAllAsync(TestDatabase fx, Guid org, Guid approver, Guid creator, int max)
    {
        foreach (var set in new[] { "inventory.export", "purchasing.export", "exports", "work.export" })
            await RulesAsync(fx, org, approver, creator, set, ("max_rows", max));
        await RulesAsync(fx, org, approver, creator, "reporting.export", ("max_rows", max), ("queue_rows", 10000));
    }

    public static Task CapAllAsync(TestDatabase fx, Ctx c, int max) => CapAllAsync(fx, c.Org, c.Admin2Id, c.AdminId, max);

    // ------------------------------------------------------------------------------------------- catalog and runs (R3Q2, R3Q3)

    public static JsonObject[] CatalogItems(JsonNode? catalog) =>
        [.. Objects(catalog).Where(o => S(o, "code") is { } code && code.StartsWith("RW-", StringComparison.Ordinal))];

    public static async Task<JsonObject[]> CatalogAsync(ApiClient c)
    {
        var res = await c.GetAsync(Catalog);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET {Catalog}: 200, got {(int)res.StatusCode}: {text}");
        return CatalogItems(JsonNode.Parse(text));
    }

    public static async Task<string[]> CatalogCodesAsync(ApiClient c) => [.. (await CatalogAsync(c)).Select(i => S(i, "code")!).Distinct().Order(StringComparer.Ordinal)];

    public static async Task<JsonObject> RunOkAsync(ApiClient c, string code, string? query = null) =>
        await Inv.StatusAsync(await c.GetAsync(RunPath(code, query)), HttpStatusCode.OK, $"run {code} {query}");

    public static JsonObject[] Cols(JsonObject run) => Inv.Items(run["columns"]);

    public static string[] ColKeys(JsonObject run) => [.. Cols(run).Select(col => S(col, "key") ?? S(col, "code") ?? S(col, "column") ?? string.Empty)];

    public static JsonObject[] RunRows(JsonObject run) => run["rows"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    /// <summary>The cost or price columns of a run (R3Q3): flagged in the answer or named [C]/[P] in spec 11.1.</summary>
    public static string[] CostCols(JsonObject run, bool price = true)
    {
        var spec = SpecCostColumns(price);
        return [.. Cols(run).Where(col => B(col, "cost") == true || B(col, "price") == true || spec.Contains(Norm(S(col, "key") ?? S(col, "code") ?? string.Empty)))
            .Select(col => S(col, "key") ?? S(col, "code") ?? "?")];
    }

    /// <summary>Cost or price header cells of a CSV header (spec 11.1 names, or the labels of <paramref name="run"/>'s cost columns).</summary>
    public static string[] CostHeaders(string header, bool price = true)
    {
        var spec = SpecCostColumns(price);
        return [.. header.Split(',').Select(h => h.Trim('"', ' ')).Where(h => spec.Contains(Norm(h.Replace(" ", "_", StringComparison.Ordinal)))
            || Regex.IsMatch(h, @"\b(cost|price|value \(USD\)|total \(USD\)|amount)\b", RegexOptions.IgnoreCase))];
    }

    // ------------------------------------------------------------------------------------------- builder and saved reports (R3Q4)

    public static Dictionary<string, object?> Spec(string dataset, string[] columns, object[]? filters = null, object[]? sort = null, string? groupBy = null, object[]? aggregates = null) => new()
    {
        ["dataset"] = dataset, ["columns"] = columns, ["filters"] = filters ?? [], ["sort"] = sort ?? [], ["groupBy"] = groupBy, ["aggregates"] = aggregates ?? [],
    };

    public static object F(string column, string op, object? value) => new Dictionary<string, object?> { ["column"] = column, ["op"] = op, ["value"] = value };

    public static Task<HttpResponseMessage> BuildAsync(ApiClient c, object spec) => WriteAsync(c, Builder, spec);

    public static Task<HttpResponseMessage> SaveAsync(ApiClient c, string name, Dictionary<string, object?> spec, string? description = "QA saved report (R3)") =>
        WriteAsync(c, Saved, new Dictionary<string, object?> { ["name"] = name, ["description"] = description, ["dataset"] = spec["dataset"], ["spec"] = spec });

    public static async Task<Guid> SaveOkAsync(ApiClient c, string name, Dictionary<string, object?> spec) => Inv.Id(await Inv.OkAsync(await SaveAsync(c, name, spec), $"save {name}"));

    public static Task<HttpResponseMessage> ShareAsync(ApiClient c, string path, Guid[] roles, Guid[]? sites = null) =>
        WriteAsync(c, path + "/share", new Dictionary<string, object?> { ["roles"] = roles, ["siteIds"] = sites ?? [] });

    public static Task<HttpResponseMessage> RetireAsync(ApiClient c, string path, string reason = "No longer reviewed in the weekly meeting (QA)") =>
        WriteAsync(c, path + "/retire", new Dictionary<string, object?> { ["reason"] = reason });

    public static async Task<HttpResponseMessage> PutOpAsync(ApiClient c, string path, object body)
    {
        using (ApiClient.FlowScope(ApiClient.Op(Guid.NewGuid().ToString(), OpHeader))) // FX13b-7: never the shared Headers
        {
            return await c.PutAsync(path, body);
        }
    }

    public static Task<HttpResponseMessage> DeleteAsync(ApiClient c, string path) => c.SendAsync(HttpMethod.Delete, path, null);

    /// <summary>DELETE refused record-specifically: 405 with the delete-refused problem and one security.delete_denied for the record.</summary>
    public static async Task DeleteRefusedAsync(TestDatabase fx, Guid org, ApiClient c, string path, Guid id, string what)
    {
        var before = await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", DeleteDenied), ("e", id));
        var res = await DeleteAsync(c, path);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.MethodNotAllowed, $"{what}: DELETE answers 405, got {(int)res.StatusCode}: {body}");
        Assert.Contains("delete-refused", body, StringComparison.Ordinal);
        Assert.Contains("cannot be deleted", body, StringComparison.Ordinal);
        Assert.Equal(before + 1, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", DeleteDenied), ("e", id)));
    }

    // ------------------------------------------------------------------------------------------- dashboards

    public static object Tile(string kind, string reference, object? settings = null) =>
        new Dictionary<string, object?> { ["kind"] = kind, ["ref"] = reference, ["settings"] = settings };

    public static Task<HttpResponseMessage> CreateDashboardAsync(ApiClient c, string name, params object[] tiles) =>
        WriteAsync(c, Dashboards, new Dictionary<string, object?> { ["name"] = name, ["description"] = "QA dashboard (R3)", ["tiles"] = tiles });

    public static async Task<Guid> DashboardOkAsync(ApiClient c, string name, params object[] tiles) =>
        Inv.Id(await Inv.OkAsync(await CreateDashboardAsync(c, name, tiles), $"create dashboard {name}"));

    public static async Task<JsonObject> DashboardViewAsync(ApiClient c, Guid id) =>
        await Inv.StatusAsync(await c.GetAsync($"{Dashboards}/{id}"), HttpStatusCode.OK, $"GET dashboard {id}");

    public static JsonObject[] Tiles(JsonObject dashboard) => Inv.Items(dashboard["tiles"]);

    public static string? TileRef(JsonObject tile) => S(tile, "ref") ?? S(tile, "code") ?? S(tile, "kpiCode") ?? S(tile, "reportCode") ?? S(tile, "listCode");

    /// <summary>A restricted tile: it states the notice and carries no figure (no value, no rows).</summary>
    public static void AssertRestricted(JsonObject tile, string what)
    {
        var text = tile.ToJsonString();
        Assert.True(text.Contains(NotForRole, StringComparison.Ordinal) || text.Contains("You do not have access to this tile", StringComparison.Ordinal),
            $"{what}: the tile states it is not available: {text}");
        Assert.True(tile["value"] is null && (tile["rows"] is null || tile["rows"] is JsonArray { Count: 0 }), $"{what}: no figure for a restricted tile: {text}");
    }

    // ------------------------------------------------------------------------------------------- alerts

    public static Dictionary<string, object?> AlertBody(string kpi, Guid? site, string comparison, decimal threshold, Guid[] recipients, string? name = null, int cooldown = 1) => new()
    {
        ["name"] = name ?? "QA alert " + R2Fix.Hex(6), ["kpiCode"] = kpi, ["siteId"] = site, ["comparison"] = comparison, ["threshold"] = threshold,
        ["thresholdSource"] = "fixed", ["cooldownPeriods"] = cooldown, ["periodKind"] = "day", ["recipients"] = recipients,
    };

    public static Task<HttpResponseMessage> CreateAlertAsync(ApiClient c, Dictionary<string, object?> body) => WriteAsync(c, Alerts, body);

    public static Task<long> FiringsAsync(TestDatabase fx, Guid org, Guid rule) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.kpi_alert_firing f WHERE to_jsonb(f)::text LIKE '%' || @r || '%'", ("r", rule.ToString()));

    public static Task<long> AlertNoticesAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE n.recipient_user_id = @u AND t.code LIKE '%kpi%alert%'
            """, ("u", user));

    public static Task<long> AlertEmailsAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.outbox_message m JOIN app.notification n ON n.org_id = m.org_id AND n.id = m.notification_id
            JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE n.recipient_user_id = @u AND m.channel = 'email' AND t.code LIKE '%kpi%alert%'
            """, ("u", user));

    // ------------------------------------------------------------------------------------------- data

    public static Task<Guid> RoleIdAsync(TestDatabase fx, Guid org, string name) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.role WHERE name = @n ORDER BY created_at LIMIT 1", ("n", name)));

    public static Task<string> SiteCodeAsync(TestDatabase fx, Guid org, Guid site) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT short_code FROM app.location_node WHERE id = @s", ("s", site)));

    /// <summary>
    /// <paramref name="n"/> open (approved) fixture orders at Site A (<paramref name="siteB"/> false) or Site B of the R1 context, created
    /// 2025-01-02 (copies of a real order, R2Q3); one asset line each (the plain asset at A, the depot compressor at B). Returns the ids.
    /// </summary>
    public static async Task<Guid[]> OpenOrdersAsync(TestDatabase fx, R2Fix.Fx f, int n, bool siteB, JsonObject? extra = null)
    {
        var ids = new Guid[n];
        var c = f.C;
        for (var i = 0; i < n; i++)
        {
            var patch = R2Fix.Merge(new JsonObject
            {
                ["status"] = "approved", ["site_id"] = siteB ? c.SiteB : c.SiteA, ["location_id"] = siteB ? c.X.S.Site2Room : c.X.S.Room1, ["estimated_hours"] = 2m,
            }, extra);
            ids[i] = await R2Fix.OrderAsync(fx, f, patch, R2Fix.Line(siteB ? c.X.Site2Asset : c.X.PlainAsset));
            // Run 6 test fix (R3a, alert fixtures): the closed-period backlog reads work_order_status_event, which a cloned order lacks, so one
            // status event into the order's status is planted at its creation (superuser, triggers off; RQ7 setup only)
            await R2Fix.InsertAsync(fx, "work_order_status_event", new JsonObject
            {
                ["org_id"] = c.Org, ["id"] = Guid.CreateVersion7(), ["work_order_id"] = ids[i], ["from_status"] = null,
                ["to_status"] = patch["status"]?.GetValue<string>() ?? "approved", ["transition"] = "create", ["actor_kind"] = "human", ["actor_user_id"] = c.AdminId, // ck_work_order_status_event_human_actor
                ["occurred_at"] = patch["created_at"]?.DeepClone() ?? "2025-01-02T12:00:00+00:00", ["created_by"] = c.AdminId, ["updated_by"] = c.AdminId,
            });
        }

        return ids;
    }

    /// <summary>Plants <paramref name="n"/> negative-override ledger rows copied from <paramref name="source"/> (superuser, triggers off; setup only).</summary>
    public static async Task PlantOverridesAsync(TestDatabase fx, Guid org, Guid source, int n)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = (await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'stock_transaction' AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """)).Select(x => x.Trim('"')).ToArray();
        var list = string.Join(", ", cols);
        var tag = R2Fix.Hex(6);
        var rows = await fx.SuperExecWithoutTriggersAsync($"""
            INSERT INTO app.stock_transaction ({list})
            SELECT {list} FROM (
              SELECT (jsonb_populate_record(NULL::app.stock_transaction, to_jsonb(s) || jsonb_build_object(
                'id', uuidv7(), 'idempotency_key', 'qa-ovr-{tag}-' || g, 'negative_override', true, 'kind', 'adjust', 'quantity_base', -1,
                'override_reason', 'Planted override for the export test (QA)', -- Run 6 K328: override_reason required (ck_stock_transaction_override_reason)
                'recorded_at', s.recorded_at + make_interval(secs => g)))).*
              FROM app.stock_transaction s CROSS JOIN generate_series(1, @n) g WHERE s.org_id = @o AND s.id = @src) r
            """, ("o", org), ("src", source), ("n", n));
        Assert.Equal(n, rows);
    }
}
