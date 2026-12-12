using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R4a QA helpers (RPT-03, RPT-21, RPT-17, RPT-24, PLT-29, PLT-30, PLT-32, PLT-54, CO-R6-7). Contract:
/// Runs/Run6/work/dev_scratch/r4_contract.md (section 0 = orchestrator rulings, binding; the entries' Given/When/Then numbers win over defaults).
/// Written before R4 exists: routes are JSON over HTTP, tables are SQL text, jobs and seams are found by reflection BY NAME, so the project
/// compiles today and the tests fail at run time (red). Synthetic data only. QA decisions where the documents disagree or name no field
/// (each lives here once; the Developer may answer any of them at Gate 4):
/// R4Q1. Routes (all under /api/v1): report schedules /reports/schedules (+ /{id}/pause|resume|retire {reason,rowVersion}); deliveries
///       /reports/deliveries and /reports/deliveries/{id}/file; executive summary GET /reports/executive-summary?month=YYYY-MM; key reads of
///       RPT-24 GET /reports/{code}/rows, /reports/{code}/export.csv, /kpis, /kpis/{code}/values, /kpis/{code}/definition (entry RPT-24 Part A);
///       events GET /events?after=&amp;limit= and webhooks /webhooks (+ /event-types, /{id}/pause|resume|revoke); OpenAPI GET /openapi.json;
///       sandboxes /operator/sandboxes (+ /{id}/reset); onboarding /onboarding (+ /steps/{id}/skip, /complete); audit packet POST /exports
///       {kind:"record_packet", entityType, entityId, formats} (E-25), status GET /exports/{id}, file /exports/{id}/file (E-27) else the existing
///       /exports/{id}/download.
/// R4Q2. A schedule body is { name, kind (report_delivery | executive_summary), savedReportId, dashboardId, frequency, dayOfWeek, dayOfMonth,
///       lastDay, timeOfDay "HH:mm", format (csv | print_link), recipients: [userId] }. A schedule is made due by setting next_run_local to the
///       past as ww_app (with row_version + 1); the job is ReportScheduleJob(s) (RunInScopeAsync or RunForOrganizationAsync, found by name).
/// R4Q3. Delivery status values as built in M072: delivered | skipped_inactive | skipped_no_access | failed, with reason_code when not delivered;
///       report_delivery may hold one row per recipient per method (csv_file, in_app, email_enqueued): assertions count rows per recipient.
/// R4Q4. Webhook secret: 201 { id, secret }; the signature v1 = hex HMAC-SHA256 over "&lt;t&gt;.&lt;payloadSha256&gt;.&lt;seq&gt;" with the UTF-8 bytes
///       of the shown secret as key (the base32 body after "whsec_" is also tried). Event types are compared without "_" and "." (open item 17:
///       work_order.closed and workorder.closed are the same type to the test).
/// R4Q5. Errors: the code is in the body (top-level "code" or problem type), compared with R3Fix.HasCode; where the documents name two codes
///       for one refusal, both are accepted (named at the call).
/// R4Q6. Sandbox fixtures: the API create path is tested once; behaviour tests (suppression, prefix, header, key kind) use a seeded
///       organization switched to org_kind 'sandbox' by the superuser with triggers off (setup only, RQ7 pattern).
/// R4Q7. The audit packet job runs through OrganizationJobs.RunQueuedAsync (background_job_record) or a job type named RecordPacketJob(s) /
///       AuditPacketJob(s); the test runs both when found and polls GET /exports/{id} for a ready state.
/// R4Q8. A deprecated endpoint is found through endpoint metadata whose type name contains "Deprecat" (DeprecatedEndpoint / Deprecated); the
///       metadata exposes its since/sunset dates as properties (DateOnly, DateTime, DateTimeOffset or string).
/// </summary>
public static class R4Fix
{
    // ------------------------------------------------------------------------------------------- routes (R4Q1)

    public const string V1 = "/api/v1";
    public const string Schedules = Base + "/schedules";
    public const string Deliveries = Base + "/deliveries";
    public const string ExecSummary = Base + "/executive-summary";
    public const string Events = V1 + "/events";
    public const string Webhooks = V1 + "/webhooks";
    public const string OpenApi = V1 + "/openapi.json";
    public const string Sandboxes = V1 + "/operator/sandboxes";
    public const string Onboarding = V1 + "/onboarding";
    public const string Exports = V1 + "/exports";
    public const string KpisApi = V1 + "/kpis";

    public static string RowsPath(string code, string? query = null) => $"{Base}/{code}/rows" + (query is null ? string.Empty : "?" + query);

    public static string CsvPath(string code, string? query = null) => $"{Base}/{code}/export.csv" + (query is null ? string.Empty : "?" + query);

    // ------------------------------------------------------------------------------------------- names (digest (a))

    public const string ScheduleCreated = "reporting.schedule.created";
    public const string SchedulePaused = "reporting.schedule.paused";
    public const string ScheduleResumed = "reporting.schedule.resumed";
    public const string ScheduleRetired = "reporting.schedule.retired";
    public const string DeliveryRecorded = "reporting.delivery.recorded";
    public const string PacketCreated = "reporting.packet.created";
    public const string WebhookSubscribed = "reporting.webhook.subscribed";
    public const string WebhookRevoked = "reporting.webhook.revoked";
    public const string SandboxCreated = "reporting.sandbox.created";
    public const string OnboardingUpdated = "imports.onboarding.updated";
    public const string OnboardingDone = "imports.onboarding.done";

    // ------------------------------------------------------------------------------------------- JSON and answers

    public static async Task<JsonNode?> JsonOfAsync(HttpResponseMessage res) => R3Fix.Parse(await res.Content.ReadAsStringAsync());

    public static async Task<string> BodyAsync(HttpResponseMessage res, int status, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status, $"{what}: expected {status}, got {(int)res.StatusCode}: {body}");
        return body;
    }

    /// <summary>A refusal with one of <paramref name="codes"/> in the body (R4Q5).</summary>
    public static async Task<string> RefusedAnyAsync(HttpResponseMessage res, int status, string what, params string[] codes)
    {
        var body = await BodyAsync(res, status, what);
        Assert.True(codes.Length == 0 || codes.Any(c => R3Fix.HasCode(body, c)), $"{what}: expected one of [{string.Join(", ", codes)}]: {body}");
        return body;
    }

    /// <summary>2xx answer parsed as an object.</summary>
    public static async Task<JsonObject> Ok2xxAsync(HttpResponseMessage res, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is >= 200 and < 300, $"{what}: expected 2xx, got {(int)res.StatusCode}: {body}");
        return R3Fix.Parse(body) as JsonObject ?? [];
    }

    public static JsonObject[] ItemsOf(JsonNode? n) => n switch
    {
        JsonArray a => [.. a.OfType<JsonObject>()],
        JsonObject o when o["items"] is JsonArray a => [.. a.OfType<JsonObject>()],
        JsonObject o when o["steps"] is JsonArray a => [.. a.OfType<JsonObject>()],
        _ => [],
    };

    /// <summary>Lower case, letters only (event type naming, R4Q4).</summary>
    public static string Letters(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z]", string.Empty);

    public static string Hex(int n) => R2Fix.Hex(n);

    public static string Month(DateOnly d) => d.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- types and jobs (by name)

    private static readonly string[] Assemblies =
    [
        "Wrenchwell.Hosting", "Wrenchwell.Modules.Reporting", "Wrenchwell.Modules.Reporting.Contracts", "Wrenchwell.Modules.Exports", "Wrenchwell.Modules.Imports",
        "Wrenchwell.Modules.Platform", "Wrenchwell.Modules.Notifications", "Wrenchwell.Api", "Wrenchwell.SharedKernel", "Wrenchwell.Worker",
    ];

    public static Type? FindType(params string[] names)
    {
        _ = typeof(Wrenchwell.Hosting.OrganizationJobs);
        foreach (var asm in Assemblies)
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.IsClass && names.Contains(x.Name));
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
            catch (ReflectionTypeLoadException)
            {
            }
        }

        return null;
    }

    /// <summary>
    /// One run of the job named <paramref name="names"/> for <paramref name="org"/>: a static RunInScopeAsync(IServiceScopeFactory, Guid,
    /// CancellationToken[, bool force]) or an instance RunForOrganizationAsync(Guid[, bool], CancellationToken). <paramref name="times"/> 2 =
    /// two workers at once.
    /// </summary>
    public static async Task RunJobAsync(TestDatabase fx, Guid org, int times, params string[] names)
    {
        var type = FindType(names) ?? throw new Xunit.Sdk.XunitException($"no job type named {string.Join(" or ", names)} exists yet");
        var scopes = fx.Services.GetRequiredService<IServiceScopeFactory>();
        var forced = type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken), typeof(bool)]);
        var plain = type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]);
        if (forced is not null || plain is not null)
        {
            object[] args = forced is not null ? [scopes, org, CancellationToken.None, true] : [scopes, org, CancellationToken.None];
            await Task.WhenAll(Enumerable.Range(0, times).Select(_ => (Task)(forced ?? plain)!.Invoke(null, args)!));
            return;
        }

        await Inv.RunJobsAsync(fx, type, org, null, times);
    }

    public static Task RunJobAsync(TestDatabase fx, Guid org, params string[] names) => RunJobAsync(fx, org, 1, names);

    public static Task RunScheduleJobAsync(TestDatabase fx, Guid org, int times = 1) => RunJobAsync(fx, org, times, "ReportScheduleJob", "ReportScheduleJobs");

    public static Task RunWebhookJobAsync(TestDatabase fx, Guid org) => RunJobAsync(fx, org, 1, "WebhookEmitJob", "WebhookEmitJobs", "WebhookEventJob", "WebhookEventJobs");

    /// <summary>The queued background jobs of <paramref name="org"/> (OrganizationJobs.RunQueuedAsync) plus a packet job type if one exists (R4Q7).</summary>
    public static async Task RunQueuedAsync(TestDatabase fx, Guid org)
    {
        await using (var scope = fx.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Wrenchwell.Hosting.OrganizationJobs>().RunQueuedAsync(org, CancellationToken.None);
        }

        if (FindType("RecordPacketJob", "RecordPacketJobs", "AuditPacketJob", "AuditPacketJobs") is not null)
            await RunJobAsync(fx, org, "RecordPacketJob", "RecordPacketJobs", "AuditPacketJob", "AuditPacketJobs");
    }

    // ------------------------------------------------------------------------------------------- database

    public static Task<long> CountAsync(TestDatabase fx, Guid org, string sql, params (string, object?)[] p) => fx.CountAsync(org, sql, p);

    public static Task<int> AppExecAsync(TestDatabase fx, Guid org, string sql, params (string, object?)[] p) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, sql, p), commit: true);

    public static async Task<string> SuperScalarAsync(TestDatabase fx, string sql, params (string, object?)[] p)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<string>(c, sql, p);
    }

    /// <summary>Runs <paramref name="sql"/> inside a savepoint; returns the error (the transaction stays usable) or null.</summary>
    public static async Task<PostgresException?> TryAsync(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        try
        {
            await Sql.ExecAsync(c, sql, args);
            await Sql.ExecAsync(c, "RELEASE SAVEPOINT probe");
            return null;
        }
        catch (PostgresException ex)
        {
            await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
            return ex;
        }
    }

    // ------------------------------------------------------------------------------------------- keys (PLT-20 helpers)

    public static DateOnly InDays(int d) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(d);

    /// <summary>A service account holding <paramref name="scopes"/> and one key with the same scopes; returns (account, key text, key id).</summary>
    public static async Task<(Guid Account, string Key, Guid KeyId)> KeyAsync(ApiClient admin, Guid owner, string name, params string[] scopes)
    {
        var account = await R6.ServiceAccountAsync(admin, owner, name + " " + Hex(6), scopes);
        var key = await R6.KeyAsync(admin, account, InDays(30), scopes);
        return (account, (string)key["key"]!, Guid.Parse((string)key["id"]!));
    }

    public static Task<HttpResponseMessage> ServiceAccountRawAsync(ApiClient admin, Guid owner, string name, params string[] scopes) =>
        admin.PostAsync("/api/v1/service-accounts", new { name = name + " " + Hex(6), purpose = "QA machine client", ownerUserId = owner, scopes });

    // ------------------------------------------------------------------------------------------- schedules (R4Q2)

    public static Dictionary<string, object?> ScheduleBody(string name, Guid? savedReport, Guid[] recipients, string frequency = "weekly", string format = "csv",
        string kind = "report_delivery", Guid? dashboard = null, int? dayOfWeek = 1, int? dayOfMonth = null, bool lastDay = false, string timeOfDay = "06:00") => new()
    {
        ["name"] = name, ["kind"] = kind, ["savedReportId"] = savedReport, ["dashboardId"] = dashboard, ["frequency"] = frequency,
        ["dayOfWeek"] = frequency == "weekly" ? dayOfWeek : null, ["dayOfMonth"] = frequency == "monthly" && !lastDay ? dayOfMonth ?? 1 : null, ["lastDay"] = lastDay,
        ["timeOfDay"] = timeOfDay, ["format"] = format, ["recipients"] = recipients,
    };

    public static Task<HttpResponseMessage> CreateScheduleAsync(ApiClient c, Dictionary<string, object?> body) => WriteAsync(c, Schedules, body);

    public static async Task<Guid> ScheduleOkAsync(ApiClient c, Dictionary<string, object?> body) => Inv.Id(await Ok2xxAsync(await CreateScheduleAsync(c, body), "create schedule"));

    /// <summary>Makes the schedule due now (next_run_local one day in the past, organization zone America/Chicago), as ww_app.</summary>
    public static Task<int> MakeDueAsync(TestDatabase fx, Guid org, Guid schedule) =>
        AppExecAsync(fx, org, """
            UPDATE app.report_schedule SET next_run_local = (now() AT TIME ZONE 'America/Chicago') - interval '1 day', row_version = row_version + 1 WHERE id = @s
            """, ("s", schedule));

    public static Task<long> DeliveriesAsync(TestDatabase fx, Guid org, Guid schedule, Guid? recipient = null, bool? skipped = null) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.report_delivery WHERE schedule_id = @s AND (@r::uuid IS NULL OR recipient_user_id = @r)
              AND (@k::boolean IS NULL OR (status LIKE 'skipped%') = @k)
            """, ("s", schedule), ("r", recipient), ("k", skipped));

    public static async Task<Guid?> CsvDeliveryAsync(TestDatabase fx, Guid org, Guid schedule, Guid recipient) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid?>(c, """
            SELECT id FROM app.report_delivery WHERE schedule_id = @s AND recipient_user_id = @r AND method = 'csv_file' AND status = 'delivered' ORDER BY delivered_at DESC LIMIT 1
            """, ("s", schedule), ("r", recipient)));

    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, Guid user, string typeLike) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE n.recipient_user_id = @u AND t.code LIKE @t
            """, ("u", user), ("t", typeLike));

    public static Task<long> EmailsAsync(TestDatabase fx, Guid org, Guid user, string typeLike) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.outbox_message m JOIN app.notification n ON n.org_id = m.org_id AND n.id = m.notification_id
            JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE n.recipient_user_id = @u AND m.channel = 'email' AND t.code LIKE @t
            """, ("u", user), ("t", typeLike));

    /// <summary>Subject + body of every notification of <paramref name="user"/> whose type is like <paramref name="typeLike"/>.</summary>
    public static Task<string> NoticeTextAsync(TestDatabase fx, Guid org, Guid user, string typeLike) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(n.subject || ' ' || n.body, ' || '), '') FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE n.recipient_user_id = @u AND t.code LIKE @t
            """, ("u", user), ("t", typeLike)));

    public const string ScheduleNoticeLike = "%deliver%";

    // ------------------------------------------------------------------------------------------- webhooks (R4Q4)

    public static Dictionary<string, object?> SubscriptionBody(string name, Guid account, string[] eventTypes, Guid[]? sites = null, string? targetUrl = null) => new()
    {
        ["name"] = name, ["serviceAccountId"] = account, ["eventTypes"] = eventTypes, ["siteIds"] = sites, ["targetUrl"] = targetUrl,
    };

    public static Task<HttpResponseMessage> SubscribeAsync(ApiClient c, Dictionary<string, object?> body) => WriteAsync(c, Webhooks, body);

    /// <summary>The event type codes offered by GET /webhooks/event-types (strings, or objects with code/type/name).</summary>
    public static async Task<string[]> EventTypesAsync(ApiClient c)
    {
        var node = await JsonOfAsync(await c.GetAsync(Webhooks + "/event-types"));
        var list = node is JsonObject o && o["items"] is JsonArray a ? a : node as JsonArray ?? [];
        return [.. list.Select(n => n is JsonValue v ? v.ToString() : S(n, "code") ?? S(n, "type") ?? S(n, "name") ?? string.Empty).Where(s => s.Length > 0)];
    }

    /// <summary>The offered type whose letters equal <paramref name="letters"/> (R4Q4).</summary>
    public static async Task<string> EventTypeAsync(ApiClient c, string letters)
    {
        var all = await EventTypesAsync(c);
        return all.FirstOrDefault(t => Letters(t) == letters) ?? throw new Xunit.Sdk.XunitException($"event type '{letters}' is offered: [{string.Join(", ", all)}]");
    }

    public static string HmacHex(byte[] key, string text) => Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>True when one event item's signature verifies with <paramref name="secret"/> (R4Q4).</summary>
    public static bool Verifies(JsonObject item, string secret)
    {
        var sig = item["signature"];
        var t = sig is JsonObject so ? so["t"]?.ToString() : Regex.Match(sig?.ToString() ?? string.Empty, @"t=(\d+)").Groups[1].Value;
        var v1 = sig is JsonObject so2 ? so2["v1"]?.ToString() : Regex.Match(sig?.ToString() ?? string.Empty, @"v1=([0-9a-fA-F]+)").Groups[1].Value;
        var sha = S(item, "payloadSha256") ?? S(item, "payload_sha256");
        var seq = item["seq"]?.ToString();
        if (string.IsNullOrEmpty(t) || string.IsNullOrEmpty(v1) || sha is null || seq is null) return false;
        var text = $"{t}.{sha}.{seq}";
        var keys = new List<byte[]> { Encoding.UTF8.GetBytes(secret) };
        if (secret.StartsWith("whsec_", StringComparison.Ordinal))
        {
            try
            {
                keys.Add(Base32.Decode(secret["whsec_".Length..]));
            }
            catch (Exception)
            {
                // not base32: only the UTF-8 form is tried
            }
        }

        return keys.Any(k => string.Equals(HmacHex(k, text), v1, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Keys of a payload that would carry cost, names or free text (PLT-30 thin payload).</summary>
    public static string[] FatKeys(JsonNode? payload) =>
        [.. Inv.AllKeys(payload).Where(k => Regex.IsMatch(k, "(?i)cost|price|amount|rate|name|title|description|note|comment|email|text")).Distinct()];

    public static async Task<JsonObject> PullAsync(HttpClient key, long after, int limit = 100)
    {
        var res = await key.GetAsync($"{Events}?after={after}&limit={limit}");
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET /events?after={after}: 200, got {(int)res.StatusCode}: {body}");
        return R3Fix.Parse(body) as JsonObject ?? [];
    }

    public static long Seq(JsonObject item) => long.Parse(item["seq"]!.ToString(), CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- organizations (sandbox, onboarding)

    /// <summary>A fresh organization (baseline, site, administrator) and its administrator's session.</summary>
    public static async Task<(SeededOrg Org, ApiClient Admin)> FreshOrgAsync(TestDatabase fx, string prefix)
    {
        var code = $"{prefix}-{Guid.NewGuid().ToString("N")[..6]}";
        var org = await fx.SeedOrgAsync(code, $"QA {prefix} {code[^6..]}");
        return (org, await fx.SessionAsync(org.Code, org.AdminEmail));
    }

    /// <summary>R4Q6: switches an organization to org_kind sandbox (superuser, triggers off; setup only).</summary>
    public static Task MarkSandboxAsync(TestDatabase fx, Guid org) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE platform.organization SET org_kind = 'sandbox', sandbox_seed_state = 'ready' WHERE id = @o" /* ck_organization_sandbox_fields: a sandbox has a seed state */, ("o", org));

    // ------------------------------------------------------------------------------------------- packets and zips

    public static async Task<Dictionary<string, byte[]>> UnzipAsync(byte[] zip)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        foreach (var e in archive.Entries.Where(e => !e.FullName.EndsWith('/')))
        {
            await using var s = e.Open();
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            entries[e.FullName] = ms.ToArray();
        }

        return entries;
    }

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>A synthetic PDF of about <paramref name="bytes"/> bytes whose text makes it unique.</summary>
    public static byte[] PaddedPdf(string text, int bytes)
    {
        var head = R5Records.Pdf(text);
        var pad = Encoding.ASCII.GetBytes("% " + new string('x', Math.Max(0, bytes - head.Length - 4)) + "\n");
        return [.. head.Take(head.Length - 6), .. pad, .. Encoding.ASCII.GetBytes("%%EOF\n")];
    }

    public static bool IsReady(JsonObject job) =>
        new[] { S(job, "state"), S(job, "status"), S(job, "jobStatus") }.Any(s => s is "ready" or "succeeded" or "Ready" or "Succeeded");

    public static bool IsFailed(JsonObject job) => new[] { S(job, "state"), S(job, "status"), S(job, "jobStatus") }.Any(s => s is "failed" or "Failed");

    public static async Task<byte[]> DownloadPacketAsync(ApiClient c, Guid id)
    {
        var res = await c.GetAsync($"{Exports}/{id}/file");
        if (res.StatusCode == HttpStatusCode.NotFound || res.StatusCode == HttpStatusCode.MethodNotAllowed) res = await c.GetAsync($"{Exports}/{id}/download");
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"packet download: 200, got {(int)res.StatusCode}: {Encoding.UTF8.GetString(bytes.Take(400).ToArray())}");
        return bytes;
    }

    // ------------------------------------------------------------------------------------------- deprecation metadata (R4Q8)

    public static DateOnly? DateProp(object meta, params string[] names)
    {
        foreach (var p in meta.GetType().GetProperties())
        {
            if (!names.Any(n => p.Name.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;
            switch (p.GetValue(meta))
            {
                case DateOnly d: return d;
                case DateTime dt: return DateOnly.FromDateTime(dt);
                case DateTimeOffset dto: return DateOnly.FromDateTime(dto.UtcDateTime);
                case string s when DateOnly.TryParse(s, CultureInfo.InvariantCulture, out var ds): return ds;
            }
        }

        return null;
    }
}
