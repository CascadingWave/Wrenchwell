using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R3 (onboarding finish and CSV polish, ONB-R7-1 to ONB-R7-8) QA helpers, written red-first by qa11 before the round exists:
/// every new API is reached by route over HTTP and every new table or column by SQL text, so the project compiles today and the tests fail
/// at run time. Gate 3 decisions are binding over the functional spec where they differ. QA seams assumed (each lives here once):
/// R3Q1. Routes (all /api/v1): users import is kind "users" on the existing /imports routes; GET /asset-classes/library and POST
///       /asset-classes/library/add {codes}; POST /labels/locations/preview {locationIds, formatId} and /labels/locations/print {locationIds,
///       formatId, copies, output}; GET /onboarding/first-steps; GET /assets/export.csv, /locations/export.csv, /asset-classes/export.csv
///       (siteId, includeRetired); GET /scheduling/pm/import/{batchId}/error-file; POST /reports/exports {savedReportId | reportCode, filter}
///       (202 {id, state}); GET /reports/exports, /reports/exports/{id}, /reports/exports/{id}/file; POST /reports/exports/{id}/cancel.
/// R3Q2. Refusal codes are read from the body (top-level "code", or the problem type, R3Fix.HasCode); numbers through R3Fix.FindNumber.
/// R3Q3. The upload carries "columnMap" ({source header: template column}); an ignored file column is simply absent from the map, and when a
///       map is present an unmapped header raises no "Unknown column" warning. The batch detail answers "columnMap".
/// R3Q4. The users template columns are spec 5.1 (external_key, full_name, email, employee_number, role, all_sites, sites, primary_site);
///       a role is named by its NAME, sites by site code separated by ";". The users rule set is "imports.users" (max_rows, daily_max).
/// R3Q5. A queued export request row is app.report_export_request (status queued | running | ready | failed | cancelled | expired,
///       failure_code, requested_by, file_id); the job runs through OrganizationJobs.RunQueuedAsync (R4Fix.RunQueuedAsync).
/// R3Q6. Event names: imports.batch.mapped, catalog.assetclass.library_added, labels.location.printed, assets.export.created,
///       locations.export.created, catalog.assetclass.export_created, reporting.export.queued / .downloaded / .expired; the queued file's
///       reporting.export.created is written once, when the file is made (Gate 3).
/// Synthetic data only.
/// </summary>
public static class R3Onb
{
    public const string ApiV1 = "/api/v1";
    public const string ImportsPath = ApiV1 + "/imports";
    public const string Library = ApiV1 + "/asset-classes/library";
    public const string LocationLabels = ApiV1 + "/labels/locations";
    public const string FirstSteps = ApiV1 + "/onboarding/first-steps";
    public const string ReportExports = ApiV1 + "/reports/exports";
    public const string OpHeader = "X-Client-Operation-Id";
    public const string UsersHeader = "external_key,full_name,email,employee_number,role,all_sites,sites,primary_site";

    public static string Hex(int n = 6) => Guid.NewGuid().ToString("N")[..n];

    /// <summary>A fresh organization (R2.OrgAsync: baseline, Main Plant "MP", Ada Admin, Theo Tech, Bea Approver) and its administrator.</summary>
    public static async Task<(ApprovalOrg O, ApiClient Admin)> OrgAsync(TestDatabase fx, string key)
    {
        var o = await R2.OrgAsync(fx, key + "-" + Hex());
        return (o, await fx.AdminAsync(o));
    }

    public sealed record Person(Guid Id, string Email, string Name, ApiClient Client);

    /// <summary>A custom role holding exactly <paramref name="permissions"/>, named <paramref name="name"/> (the name is what a users file names).</summary>
    public static async Task<Guid> RoleAsync(ApiClient admin, string name, params string[] permissions) =>
        Inv.Id(await Inv.OkAsync(await admin.PostAsync($"{ApiV1}/roles",
            new { name, description = "R7 R3 QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role " + name));

    /// <summary>A person holding one custom role with <paramref name="permissions"/> at <paramref name="sites"/> (empty = all sites), signed in.</summary>
    public static async Task<Person> PersonAsync(TestDatabase fx, ApprovalOrg o, ApiClient admin, string key, Guid[] sites, params string[] permissions)
    {
        var roleName = $"QA R3 {Hex(8)} {key}";
        var role = await RoleAsync(admin, roleName.Length > 28 ? roleName[..28] : roleName, permissions);
        var email = $"{key}.{Hex(8)}".ToLowerInvariant() + $"@{o.Org.Code}.test";
        var name = $"{key} {Hex(4)}";
        var id = await fx.CreateUserWithRoleAsync(o.Org.OrgId, name, email, role, sites.Length == 0 ? null : sites);
        return new Person(id, email, name, await fx.SessionAsync(o.Org.Code, email));
    }

    // ------------------------------------------------------------------------------------------- mail

    private static readonly Lazy<SmtpSink> Sink = new(() => new SmtpSink(), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The organization's mail server set (to a local SMTP sink kept for the run): MailConfiguredAsync answers true.</summary>
    public static Task<JsonObject> MailOnAsync(ApiClient admin) => R3.UseSinkAsync(admin, Sink.Value);

    // ------------------------------------------------------------------------------------------- answers

    public static async Task<string> BodyAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    public static async Task<JsonObject> OkAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{what}: expected 2xx, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject) ?? [];
    }

    /// <summary>A refusal with <paramref name="status"/> naming <paramref name="code"/> in the body (R3Q2); returns the body text.</summary>
    public static Task<string> RefusedAsync(HttpResponseMessage res, int status, string code, string what) => R3Fix.RefusedCodeAsync(res, status, code, what);

    public static async Task StatusAsync(HttpResponseMessage res, HttpStatusCode expected, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == expected, $"{what}: expected {(int)expected}, got {(int)res.StatusCode}: {body}");
    }

    /// <summary>
    /// ONB-R7-7 / RB-17: the one size-refusal shape: 422, the code, a plain detail naming the numbers, the extensions (rowCount and maxRows, or
    /// bytes and maxBytes) and an errors.file entry for browsers.
    /// </summary>
    public static async Task<JsonObject> SizeRefusalAsync(HttpResponseMessage res, string code, string what, long? count = null, long? max = null, bool bytes = false)
    {
        var text = await RefusedAsync(res, 422, code, what);
        var body = (JsonNode.Parse(text) as JsonObject) ?? [];
        Assert.True((string?)body["code"] == code, $"{what}: top-level code {code}: {text}");
        var detail = (string?)body["detail"];
        Assert.False(string.IsNullOrWhiteSpace(detail), $"{what}: a plain detail: {text}");
        var (countKey, maxKey) = bytes ? ("bytes", "maxBytes") : ("rowCount", "maxRows");
        var c = R3Fix.FindNumber(body, countKey);
        var m = R3Fix.FindNumber(body, maxKey);
        Assert.True(c is not null && m is not null, $"{what}: extensions {countKey} and {maxKey}: {text}");
        if (count is { } cc) Assert.True(c == cc, $"{what}: {countKey} {cc}: {text}");
        if (max is { } mm) Assert.True(m == mm, $"{what}: {maxKey} {mm}: {text}");
        Assert.True(detail!.Any(char.IsDigit), $"{what}: the detail names the numbers: {detail}");
        var file = body["errors"]?["file"];
        Assert.True(file is JsonArray { Count: > 0 }, $"{what}: errors.file kept for browsers: {text}");
        return body;
    }

    // ------------------------------------------------------------------------------------------- POST with an operation id

    public static Task<HttpResponseMessage> OpPostAsync(ApiClient c, string path, object? body, string? op = null) =>
        c.PostAsync(path, body ?? new { }, new Dictionary<string, string> { [OpHeader] = op ?? Guid.NewGuid().ToString() }); // R6 (REF53_AC8): per request, race safe

    // ------------------------------------------------------------------------------------------- database

    public static Task<long> CountAsync(TestDatabase fx, Guid org, string sql, params (string Name, object? Value)[] p) => fx.CountAsync(org, sql, p);

    public static Task<long> SeqAsync(TestDatabase fx, Guid org) => Inv.MaxSeqAsync(fx, org);

    public static Task<long> AuditSinceAsync(TestDatabase fx, Guid org, string action, long seq) => Inv.AuditSinceAsync(fx, org, action, seq);

    /// <summary>The payloads (new_value) of the audit rows of <paramref name="action"/> after <paramref name="seq"/>, as text.</summary>
    public static Task<List<string>> PayloadsSinceAsync(TestDatabase fx, Guid org, string action, long seq) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a AND seq > @s ORDER BY seq", ("a", action), ("s", seq)));

    /// <summary>Every audit payload text written after <paramref name="seq"/> (old and new values and reason), one string.</summary>
    public static Task<string> AllAuditTextSinceAsync(TestDatabase fx, Guid org, long seq) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE seq > @s
            """, ("s", seq)));

    /// <summary>Import batches of one kind in the organization.</summary>
    public static Task<long> BatchesOfKindAsync(TestDatabase fx, Guid org, string kind) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.import_batch b JOIN platform.import_template t ON t.id = b.import_template_id WHERE t.target_kind = @k", ("k", kind));

    // ------------------------------------------------------------------------------------------- CSV

    public static string Csv(string header, params string[] rows)
    {
        var sb = new StringBuilder(header).Append('\n');
        foreach (var r in rows) sb.Append(r).Append('\n');
        return sb.ToString();
    }

    /// <summary>Lines of a CSV body (BOM removed, CRLF or LF), empty lines dropped.</summary>
    public static string[] Lines(string text) => text.TrimStart('﻿').Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A minimal RFC 4180 split of one line (quotes, doubled quotes).</summary>
    public static string[] Cells(string line)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else if (ch == '"')
                {
                    quoted = false;
                }
                else
                {
                    sb.Append(ch);
                }
            }
            else if (ch == '"')
            {
                quoted = true;
            }
            else if (ch == ',')
            {
                cells.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(ch);
            }
        }

        cells.Add(sb.ToString());
        return [.. cells];
    }

    public static bool HasBom(byte[] bytes) => bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    // ------------------------------------------------------------------------------------------- JSON

    /// <summary>Every object in the tree (depth first).</summary>
    public static IEnumerable<JsonObject> Objects(JsonNode? n) => R3Fix.Objects(n);

    public static string? S(JsonNode? o, string key) => Rpt.S(o, key);

    public static string Text(JsonNode? n) => n?.ToJsonString() ?? string.Empty;
}
