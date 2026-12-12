using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 round R1a QA helpers (calculation registry PEN-06, PEN-08-AC4, PEN-09 recompute), written red first before the round exists: routes
/// are JSON over HTTP, the new tables are SQL text, the Worker job is found by name. Synthetic data only. QA seams assumed (each lives here once;
/// the Developer honours them or raises them):
/// C1. Time: the entries' dates are 2027 (PEN-09-AC6 "the calculation endpoint on 2027-04-10"); an occurred_at in 2027 is in the future of the
///     real clock, so the API host and the job services of these classes read IClock from ONE clock pinned at <see cref="Now"/>
///     (2027-04-10T15:00:00Z = 10:00 in the America/Chicago site zone). Users sign in on that host with a TOTP of the pinned time. The runner's
///     future-time bound (occurred_at not later than IClock.UtcNow plus the clock-skew rule) therefore reads the pinned clock. "Recorded"
///     (created_at) of every run is that same instant; the PEN-09 ordering is asserted by occurred_at and by audit sequence, never by created_at.
/// C2. Routes (all /api/v1): GET /calculations; GET|POST /calculations/parameter-sets; POST /calculations/parameter-sets/{id}/approve|withdraw;
///     POST /calculations/runs (X-Client-Operation-Id required); POST /calculations/runs/{id}/supersede {inputs, reason};
///     GET /calculations/runs?seriesKey=; GET /calculations/runs/{id}; POST /calculations/runs/{id}/replay; GET /calculations/recompute-requests?state=.
///     Every POST here sends an X-Client-Operation-Id (harmless where not required).
/// C3. Bodies are the contract records in camelCase: run {calculation, version, inputs:{name: "string"}, occurredAt, siteId, subjectKind,
///     subjectId, seriesKey, parameterSetCode}; supersede {inputs (the full corrected input set), reason}; parameter set {code, calculation,
///     calculationVersion, parameters:{name: "string"}, citation, effectiveFrom, effectiveTo, packCode}. Answers are CalcRunView,
///     CalcReplayView, CalcParameterSetView and CalcRecomputeRequestView in camelCase; a list answers a JSON array or {items:[...]}.
/// C4. Refusals carry the code in the body (top-level "code" or the problem type); message texts are matched as substrings of the body.
/// C5. The recompute Worker job is a class named CalculationRecomputeJob (or CalculationRecomputeJobs) in Wrenchwell.Hosting with a static
///     RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken[, bool force]) (the KpiSnapshotJob shape); "two workers" = two concurrent
///     invocations in their own scopes.
/// C6. A forced audit failure is a temporary CHECK on audit.audit_event (as the superuser) refusing one action for one organization, dropped in
///     finally (the PLT22_AC3 pattern); each such test uses its own organization.
/// </summary>
public static class R9Calc
{
    public const string V1 = "/api/v1";
    public const string Calcs = V1 + "/calculations";
    public const string Sets = Calcs + "/parameter-sets";
    public const string Runs = Calcs + "/runs";
    public const string Recompute = Calcs + "/recompute-requests";
    public const string OpHeader = "X-Client-Operation-Id";

    public const string Ratio = "ratio_annualized";
    public const string Total = "running_total";
    public const string LeakCode = "test_pack.leak.default";
    public const string SeriesCode = "test_pack.series.default";

    public const string RunCompleted = "calculations.run.completed";
    public const string RunSuperseded = "calculations.run.superseded";
    public const string SetApproved = "calculations.parameterset.approved";
    public const string RecomputeCompleted = "calculations.recompute.completed";

    /// <summary>The pinned "now" of these tests (C1): 2027-04-10 10:00 in the site zone America/Chicago.</summary>
    public static readonly DateTimeOffset Now = new(2027, 4, 10, 15, 0, 0, TimeSpan.Zero);

    /// <summary>An instant at 15:00 UTC (10:00 Chicago in spring, 09:00 in winter) of a fixed calendar date: the site date is the same date.</summary>
    public static DateTimeOffset On(int year, int month, int day) => new(year, month, day, 15, 0, 0, TimeSpan.Zero);

    public static string Hex(int n = 6) => Guid.NewGuid().ToString("N")[..n];

    // ------------------------------------------------------------------------------------------- time (C1)

    private sealed class PinnedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private static readonly PinnedClock Clock = new();
    private static readonly object Gate = new();
    private static WebApplicationFactory<Program>? _host;
    private static ServiceProvider? _jobs;

    public static WebApplicationFactory<Program> Host(TestDatabase fx)
    {
        lock (Gate)
        {
            _ = fx.Api;
            return _host ??= fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IClock>(Clock)));
        }
    }

    public static ServiceProvider JobServices
    {
        get
        {
            lock (Gate)
            {
                if (_jobs is not null) return _jobs;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-run9-calc");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(Clock);
                _jobs = services.BuildServiceProvider();
                return _jobs;
            }
        }
    }

    /// <summary>The first sign-in with authenticator enrolment (ApiClient.SignInWithEnrolmentAsync) on the pinned host, the code taken at the pinned time.</summary>
    public static async Task<ApiClient> SignInAsync(TestDatabase fx, string org, string email)
    {
        var client = new ApiClient(Host(fx));
        var res = await client.PostAsync("/api/v1/auth/sign-in", new { organization = org, email, password = fx.Password });
        var body = await ApiClient.JsonAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK && (string?)body["status"] == "mfa_enrolment_required", $"sign-in {email}: {(int)res.StatusCode} {body.ToJsonString()}");
        var ticket = (string)body["ticket"]!;
        res = await client.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var start = await ApiClient.JsonAsync(res);
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var code = Totp.Code(secret, Totp.StepAt(Now));
        res = await client.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code });
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"enrol/confirm {email}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.True(client.HasSession, "enrol/confirm sets the session cookie");
        return client;
    }

    // ------------------------------------------------------------------------------------------- organizations

    /// <summary>
    /// A fresh organization (R2.OrgAsync: Main Plant "MP", Ada Admin = administrator A, Bea Approver = administrator B) plus a site "South"
    /// (America/Chicago), a technician limited to South, and an administrator limited to Main Plant (the out-of-site user: holds every
    /// calculations verb, but not at South). All signed in on the pinned host.
    /// </summary>
    public sealed record Ctx(ApprovalOrg O, Guid South, ApiClient AdminA, ApiClient AdminB, ApiClient SouthTech, ApiClient OutOfSite)
    {
        public Guid Org => O.Org.OrgId;

        public Guid Main => O.Org.SiteId;

        public Guid AdminAId => O.Org.AdminId;
    }

    public static async Task<Ctx> CtxAsync(TestDatabase fx, string key)
    {
        var o = await R2.OrgAsync(fx, "r9-" + key + "-" + Hex());
        var org = o.Org.OrgId;
        var south = await fx.CreateSiteAsync(org, "South", "SO");
        var southEmail = $"south.{Hex(8)}@{o.Org.Code}.test";
        await fx.CreateUserAsync(org, "Sol South", southEmail, BaselineRoles.Technician, [south]);
        var mainEmail = $"mainonly.{Hex(8)}@{o.Org.Code}.test";
        await fx.CreateUserAsync(org, "Olga Main", mainEmail, BaselineRoles.Administrator, [o.Org.SiteId]);
        return new Ctx(o, south,
            await SignInAsync(fx, o.Org.Code, o.Org.AdminEmail),
            await SignInAsync(fx, o.Org.Code, o.Admin2Email),
            await SignInAsync(fx, o.Org.Code, southEmail),
            await SignInAsync(fx, o.Org.Code, mainEmail));
    }

    // ------------------------------------------------------------------------------------------- HTTP

    public static Task<HttpResponseMessage> OpPostAsync(ApiClient c, string path, object? body, string? op = null) =>
        c.PostAsync(path, body ?? new { }, new Dictionary<string, string> { [OpHeader] = op ?? Guid.NewGuid().ToString() }); // R6 (REF53_AC8): per request, race safe

    public static async Task<JsonObject> OkAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{what}: expected 2xx, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject) ?? [];
    }

    /// <summary>A refusal with <paramref name="status"/>, the <paramref name="code"/> (when given) and the <paramref name="text"/> (when given) in the body.</summary>
    public static async Task<string> RefusedAsync(HttpResponseMessage res, int status, string? code, string? text, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status, $"{what}: expected {status}, got {(int)res.StatusCode}: {body}");
        if (code is not null) Assert.True(body.Contains(code, StringComparison.Ordinal) || body.Contains(code.Replace('_', '-'), StringComparison.Ordinal), $"{what}: code {code}: {body}");
        if (text is not null) Assert.True(body.Contains(text, StringComparison.Ordinal), $"{what}: message \"{text}\": {body}");
        return body;
    }

    public static JsonObject[] Items(JsonNode? node) => Inv.Items(node);

    public static async Task<JsonObject[]> ListAsync(ApiClient c, string path)
    {
        var res = await c.GetAsync(path);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET {path}: expected 200, got {(int)res.StatusCode}: {text}");
        return Items(JsonNode.Parse(text));
    }

    public static Guid Id(JsonNode? o) => Guid.Parse((string)o!["id"]!);

    public static string? S(JsonNode? o, string key) => o?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : o?[key]?.ToJsonString();

    /// <summary>A result string of a run view ("results": {name: "value"}).</summary>
    public static string? Result(JsonObject run, string name) => S(run["results"], name);

    public static Guid? G(JsonNode? o, string key) => S(o, key) is { } s && Guid.TryParse(s, out var g) ? g : null;

    public static List<Guid> Guids(JsonNode? array) => array is JsonArray a ? [.. a.Select(x => Guid.Parse((string)x!))] : [];

    // ------------------------------------------------------------------------------------------- parameter sets

    public static Dictionary<string, object?> SetBody(string code, string calculation, int version, Dictionary<string, object?> parameters, string effectiveFrom,
        string? effectiveTo = null, string citation = "fixture") => new()
    {
        ["code"] = code, ["calculation"] = calculation, ["calculationVersion"] = version, ["parameters"] = parameters, ["citation"] = citation,
        // Run 13b FX13b-1 (disclosed fixture alignment, the entry's own design, AC3/AC4): the fixture sets are the organization's OWN sets (packCode
        // empty). The helper used to name "test_pack" for every set, but most calculation worlds never load that pack, and FX13b-1-AC1 refuses a
        // pack that does not exist (422 packCode). No calculation test asserts a set's packCode; a test that needs a pack set names it explicitly.
        ["effectiveFrom"] = effectiveFrom, ["effectiveTo"] = effectiveTo, ["packCode"] = null,
    };

    public static Dictionary<string, object?> LeakParams(string limit = "20.00", string mode = "half_away_from_zero", string scale = "2") =>
        new() { ["limit"] = limit, ["rounding_mode"] = mode, ["rounding_scale"] = scale };

    public static Dictionary<string, object?> SeriesParams() =>
        new() { ["window_days"] = "365", ["limit"] = "10.000", ["rounding_mode"] = "half_away_from_zero", ["rounding_scale"] = "3" };

    public static Task<HttpResponseMessage> DraftAsync(ApiClient c, Dictionary<string, object?> body) => OpPostAsync(c, Sets, body);

    public static Task<HttpResponseMessage> ApproveAsync(ApiClient c, Guid set) => OpPostAsync(c, $"{Sets}/{set}/approve", new { });

    /// <summary>A parameter set drafted by administrator A and approved by administrator B (two people, D2); returns its id.</summary>
    public static async Task<Guid> ApprovedSetAsync(Ctx x, Dictionary<string, object?> body)
    {
        var id = Id(await OkAsync(await DraftAsync(x.AdminA, body), $"draft parameter set {body["code"]}"));
        await OkAsync(await ApproveAsync(x.AdminB, id), $"approve parameter set {body["code"]} (other administrator)");
        return id;
    }

    public static Task<Guid> LeakSetAsync(Ctx x, Dictionary<string, object?>? parameters = null, string from = "2027-01-01") =>
        ApprovedSetAsync(x, SetBody(LeakCode, Ratio, 1, parameters ?? LeakParams(), from));

    public static Task<Guid> SeriesSetAsync(Ctx x) => ApprovedSetAsync(x, SetBody(SeriesCode, Total, 1, SeriesParams(), "2027-01-01"));

    // ------------------------------------------------------------------------------------------- runs

    public static Dictionary<string, object?> LeakInputs(string charge = "120.000", string added = "6.000") => new()
    {
        ["quantity_added"] = added, ["charge"] = charge, ["period_start"] = "2027-01-01", ["period_end"] = "2027-03-15",
    };

    public static Dictionary<string, object?> RunBody(string calculation, Dictionary<string, object?> inputs, DateTimeOffset occurredAt, Guid site, string setCode,
        string? seriesKey = null, int? version = 1) => new()
    {
        ["calculation"] = calculation, ["version"] = version, ["inputs"] = inputs, ["occurredAt"] = occurredAt, ["siteId"] = site, ["subjectKind"] = null,
        ["subjectId"] = null, ["seriesKey"] = seriesKey, ["parameterSetCode"] = setCode,
    };

    public static Task<HttpResponseMessage> PostRunAsync(ApiClient c, object body, string? op = null) => OpPostAsync(c, Runs, body, op);

    public static async Task<JsonObject> RunOkAsync(ApiClient c, object body, string what) => await OkAsync(await PostRunAsync(c, body), what);

    /// <summary>The PEN-06-AC1 run: ratio_annualized v1 on 6.000 / 120.000 over 2027-01-01..2027-03-15 at South, occurred 2027-03-16.</summary>
    public static Task<JsonObject> LeakRunAsync(Ctx x, ApiClient? as_ = null, string charge = "120.000") =>
        RunOkAsync(as_ ?? x.AdminA, RunBody(Ratio, LeakInputs(charge), On(2027, 3, 16), x.South, LeakCode), "store the leak run");

    public static Task<JsonObject> SeriesRunAsync(Ctx x, string quantity, DateTimeOffset occurred, string series = "unit-12") =>
        RunOkAsync(x.AdminA, RunBody(Total, new Dictionary<string, object?> { ["quantity"] = quantity }, occurred, x.South, SeriesCode, series), $"series run {quantity} on {occurred:yyyy-MM-dd}");

    public static Task<HttpResponseMessage> SupersedeAsync(ApiClient c, Guid run, Dictionary<string, object?> inputs, string reason) =>
        OpPostAsync(c, $"{Runs}/{run}/supersede", new Dictionary<string, object?> { ["inputs"] = inputs, ["reason"] = reason });

    public static async Task<JsonObject> GetRunAsync(ApiClient c, Guid run) => await OkAsync(await c.GetAsync($"{Runs}/{run}"), $"GET run {run}");

    // ------------------------------------------------------------------------------------------- database

    public static Task<long> CountAsync(TestDatabase fx, Guid org, string sql, params (string Name, object? Value)[] p) => fx.CountAsync(org, sql, p);

    public static Task<long> RunRowsAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.calc_run");

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) =>
        entity is { } e
            ? fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", e))
            : fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    public static Task<List<string>> AuditPayloadsAsync(TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a AND entity_id = @e ORDER BY seq", ("a", action), ("e", entity)));

    /// <summary>The first audit sequence number of any row about <paramref name="entity"/> (the order things were written).</summary>
    public static Task<long> FirstSeqAsync(TestDatabase fx, Guid org, Guid entity) =>
        fx.CountAsync(org, "SELECT coalesce(min(seq), 0) FROM audit.audit_event WHERE entity_id = @e", ("e", entity));

    /// <summary>C6: <paramref name="work"/> runs while audit rows of <paramref name="action"/> in <paramref name="org"/> cannot be written.</summary>
    public static async Task<T> WithAuditRefusedAsync<T>(TestDatabase fx, Guid org, string action, Func<Task<T>> work)
    {
        var name = "qa_r9_audit_fail_" + Hex(8);
        await fx.SuperExecAsync($"ALTER TABLE audit.audit_event ADD CONSTRAINT {name} CHECK (NOT (org_id = '{org}'::uuid AND action = '{action}')) NOT VALID"); // K553: new rows only (earlier rows of the action may exist)
        try
        {
            return await work();
        }
        finally
        {
            await fx.SuperExecAsync($"ALTER TABLE audit.audit_event DROP CONSTRAINT IF EXISTS {name}");
        }
    }

    /// <summary>An INSERT of every non-generated column of app.<paramref name="table"/> from a jsonb row (@j), the R3ReportExportRequestIsolationTests pattern.</summary>
    public static async Task<string> InsertCopySqlAsync(TestDatabase fx, string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """, ("t", table));
        Assert.NotEmpty(cols);
        var list = string.Join(", ", cols.Select(x => x.Trim('"')));
        return $"INSERT INTO app.{table} ({list}) SELECT {list} FROM jsonb_populate_record(NULL::app.{table}, @j::jsonb)";
    }

    /// <summary>A copy (new UUIDv7 id, then <paramref name="change"/>) of one row of app.<paramref name="table"/> of <paramref name="org"/> matching <paramref name="where"/>, read as the superuser.</summary>
    public static async Task<string> RowCopyAsync(TestDatabase fx, Guid org, string table, Action<JsonObject>? change = null, string where = "true", params (string Name, object? Value)[] p)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE org_id = @o AND ({where}) LIMIT 1", [("o", org), .. p]);
        Assert.False(string.IsNullOrEmpty(text), $"a seeded row in app.{table}"); // detector control
        var o = (JsonNode.Parse(text) as JsonObject)!;
        o["id"] = Guid.CreateVersion7().ToString();
        change?.Invoke(o);
        return o.ToJsonString();
    }

    /// <summary>Runs <paramref name="sql"/> inside a savepoint; returns the error (the transaction stays usable) or null.</summary>
    public static async Task<PostgresException?> TryAsync(NpgsqlConnection c, string sql, params (string, object?)[] args)
    {
        await using (var sp = new NpgsqlCommand("SAVEPOINT qa_r9", c)) await sp.ExecuteNonQueryAsync();
        try
        {
            await Sql.ExecAsync(c, sql, args);
            await using var rel = new NpgsqlCommand("RELEASE SAVEPOINT qa_r9", c);
            await rel.ExecuteNonQueryAsync();
            return null;
        }
        catch (PostgresException ex)
        {
            await using var rb = new NpgsqlCommand("ROLLBACK TO SAVEPOINT qa_r9", c);
            await rb.ExecuteNonQueryAsync();
            return ex;
        }
    }

    // ------------------------------------------------------------------------------------------- Worker job (C5)

    public static Type? RecomputeJobType() =>
        typeof(OrganizationJobs).Assembly.GetTypes().FirstOrDefault(t => t.IsClass && t.Name is "CalculationRecomputeJob" or "CalculationRecomputeJobs");

    /// <summary>The recompute job for one organization, <paramref name="times"/> concurrent invocations (two Worker instances), on the pinned clock.</summary>
    public static async Task RecomputeAsync(Guid org, int times = 1)
    {
        var type = RecomputeJobType();
        Assert.True(type is not null, "the Worker job CalculationRecomputeJob does not exist yet (PEN-09, spec 4: Hosting, registered in OrganizationJobs)");
        var scopes = JobServices.GetRequiredService<IServiceScopeFactory>();
        var forced = type!.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken), typeof(bool)]);
        var plain = type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]);
        Assert.True(forced is not null || plain is not null, "CalculationRecomputeJob has a static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken[, bool])");
        object[] args = forced is not null ? [scopes, org, CancellationToken.None, true] : [scopes, org, CancellationToken.None];
        await Task.WhenAll(Enumerable.Range(0, times).Select(_ => Task.Run(() => (Task)(forced ?? plain)!.Invoke(null, args)!)));
    }

    /// <summary>The recompute job is registered in the per-organization Worker loop (OrganizationJobs.RunCycleAsync calls it).</summary>
    public static string OrganizationJobsSource()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "backend", "src", "Wrenchwell.Hosting", "OrganizationJobs.cs");
            if (File.Exists(p)) return File.ReadAllText(p);
        }

        throw new InvalidOperationException("backend/src/Wrenchwell.Hosting/OrganizationJobs.cs not found above the test output");
    }
}
