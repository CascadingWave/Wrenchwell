using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R1 QA helpers (reporting foundation: RPT-05, RPT-06, RPT-07, RPT-08, RPT-13, RPT-14). Contract:
/// Runs/Run6/work/dev_scratch/r1_contract.md (binding; it wins over the entries' AC text where they disagree). Written before the Reporting
/// module exists: routes are JSON over HTTP, tables are SQL text, the snapshot job is found by reflection BY NAME, error and event names are
/// string literals here (no Reporting type is referenced), so the project compiles before the round exists (red). Synthetic data only.
/// QA assumptions where the contract names no field (each lives here once):
/// RQ1. Views are camelCase. GET /kpis answers a bare array or {items}; GET /kpis/{code} answers the definition object with "code" and
///      "versions"; a version view (also the 201 body of a draft) carries versionNo, status (draft|approved|superseded, compared
///      case-insensitively), parameters, formulaText, effectiveFrom, effectiveTo, rowVersion, actions, disabledReason, supersededReason.
/// RQ2. Every write (draft, approve, reject, withdraw, target set, recompute) sends X-Client-Operation-Id (.RequiresOperationId()); the
///      preview is a read (no header needed, one is sent anyway, harmless).
/// RQ3. Parameter names follow the digest R1.4 / R2.2: wo.overdue_count {grace_days, overdue_basis}, wo.schedule_compliance {basis},
///      cost.downtime {rate_source, flat_usd_per_hour}, inv.slow_movers {no_issue_days}. A draft resends the full parameter object of the
///      version in force with one key changed.
/// RQ4. A trend point carries "rag" (on|near|off|null) when a target is in force at its period end (contract 6 says "returned by the
///      server as rag" without naming the object; the trend point is the only per-period result in R1).
/// RQ5. GET /kpis/{code}/live answers an object with "value" (and numerator/denominator); a KPI without a calculator is refused (not 200).
/// RQ6. The snapshot job class is KpiSnapshotJob(s) in Wrenchwell.Hosting or Wrenchwell.Modules.Reporting with
///      RunForOrganizationAsync(Guid[, bool force], CancellationToken) (the Run 5 R4 job shape), else a static
///      RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken[, bool force]); tests always force.
/// RQ7. Test setup that the product forbids (back-dating a target or a version's effective date, planting snapshot rows, simulating a
///      pre-Run-6 organization) is done as the superuser with triggers off (R2.SuperExecWithoutTriggersAsync); never used to assert product
///      behaviour.
/// </summary>
public static class Rpt
{
    public const string Base = "/api/v1/reports";
    public const string Access = Base + "/access";
    public const string Kpis = Base + "/kpis";
    public const string Settings = Base + "/settings";
    public const string Targets = Base + "/targets";
    public const string OpHeader = "X-Client-Operation-Id";

    // ------------------------------------------------------------------------------------------- KPI codes (digest R1.4, R2.2)

    public const string Backlog = "wo.backlog_open";
    public const string Overdue = "wo.overdue_count";
    public const string Compliance = "wo.schedule_compliance";
    public const string Downtime = "cost.downtime";
    public const string SlowMovers = "inv.slow_movers";
    public const string PmCompliance = "pm.compliance";

    /// <summary>The two KPIs whose calculators proved the snapshot pipeline in R1 (contract 5); since R2 every non-deferred KPI computes (K308).</summary>
    public static readonly string[] Computed = [Backlog, Overdue];

    /// <summary>Run 6 K308: the 13 deferred spec KPIs (change set section 6) stay "Definition only, not yet computed"; every other seeded code computes (R2).</summary>
    public static readonly string[] Deferred =
    [
        "wo.backlog_weeks", "wo.cycle_time", "wo.response_met", "wo.request_volume", "wo.labor_utilization",
        "asset.out_of_service_hours", "pm.effectiveness", "pm.coverage_critical",
        "inv.parts_available_at_start", "inv.stock_pct_of_rav", "inv.count_accuracy", "po.cycle_time", "vendor.lead_time_performance",
    ];

    public const int SeededKpis = 51; // Run 6 K302/K308: inv.scrap_cost is the 51st definition
    public const string Citation = "orchestrator default 2026-11-09, to confirm";

    // ------------------------------------------------------------------------------------------- audit names (contract 1, ReportingEvents)

    public const string VersionDrafted = "reporting.kpi.version_drafted";
    public const string VersionApproved = "reporting.kpi.version_approved";
    public const string VersionSuperseded = "reporting.kpi.version_superseded";
    public const string TargetSet = "reporting.kpi.target_set";
    public const string SnapshotRecomputed = "reporting.snapshot.recomputed";

    // ------------------------------------------------------------------------------------------- error codes (contract 9)

    public const string SourceForbidden = "report_source_forbidden";
    public const string ParameterInvalid = "kpi_parameter_invalid";
    public const string DraftExists = "kpi_draft_exists";
    public const string EffectivePast = "kpi_effective_date_past";
    public const string EffectivePassed = "kpi_effective_date_passed";
    public const string ChangeReasonRequired = "kpi_change_reason_required";
    public const string NoChange = "kpi_no_change";
    public const string SelfApproval = "kpi_self_approval";
    public const string NotDraft = "kpi_version_not_draft";
    public const string NoDirection = "kpi_no_direction";
    public const string ScopeNotSupported = "scope_not_supported";
    public const string TargetValueInvalid = "target_value_invalid";
    public const string TargetEffectivePast = "target_effective_date_past";
    public const string PeriodOpen = "snapshot_period_open";

    // ------------------------------------------------------------------------------------------- context

    /// <summary>One work order organization (sites A = Main Plant, B = Second Depot, both America/Chicago) with two administrators.</summary>
    public sealed class Ctx
    {
        private readonly Dictionary<string, Inv.U> _users = [];
        private readonly SemaphoreSlim _gate = new(1, 1);

        public required Inv.Wo W { get; init; }

        public Guid Org => W.Org;
        public WoQa.Ctx X => W.X;
        public Inv.Ctx I => W.I;
        public Guid SiteA => W.I.SiteA;
        public Guid SiteB => W.I.SiteB;
        public ApiClient Admin => W.Admin;
        public ApiClient Admin2 => W.I.Admin2;
        public Guid AdminId => W.X.O.Org.AdminId;
        public Guid Admin2Id => W.X.O.Admin2Id;

        /// <summary>A user of a baseline role (cached by key), limited to <paramref name="sites"/> (none = all sites).</summary>
        public Task<Inv.U> BaselineAsync(TestDatabase fx, string key, string role, params Guid[] sites) => W.I.UserAsync(fx, key, role, sites);

        /// <summary>A user (cached by key) with one custom role holding <paramref name="perms"/> at <paramref name="sites"/> (empty = all).</summary>
        public async Task<Inv.U> PermsAsync(TestDatabase fx, string key, Guid[] sites, params string[] perms)
        {
            await _gate.WaitAsync();
            try
            {
                if (_users.TryGetValue(key, out var u)) return u;
                u = await Inv.SiteRoleUserAsync(fx, W.I, key, sites, perms);
                _users[key] = u;
                return u;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// A user (cached by key) holding <paramref name="everywhere"/> on all sites through one role and <paramref name="atA"/> at Site A
        /// only through a second role assignment (assigned before the first sign-in).
        /// </summary>
        public async Task<Inv.U> MixedAsync(TestDatabase fx, string key, string[] everywhere, string[] atA)
        {
            await _gate.WaitAsync();
            try
            {
                if (_users.TryGetValue(key, out var u)) return u;
                var roleAll = await RoleAsync(Admin, key + "-all", everywhere);
                var roleA = await RoleAsync(Admin, key + "-a", atA);
                var email = $"{key}.{Guid.NewGuid():N}"[..20].ToLowerInvariant() + $"@{W.I.Code}.test";
                var name = $"{key} {Guid.NewGuid().ToString("N")[..4]}";
                var id = await fx.CreateUserWithRoleAsync(Org, name, email, roleAll);
                await Inv.OkAsync(await Admin.PostAsync($"/api/v1/users/{id}/role-assignments",
                    new { roleId = roleA, allSites = false, siteIds = new[] { SiteA }, reason = "Site A cost reader (QA R6)" }), "assign the Site A role");
                u = new Inv.U(id, await fx.SessionAsync(W.I.Code, email), name, email);
                _users[key] = u;
                return u;
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Ctx> Ctxs = [];

    public static async Task<Ctx> CtxAsync(TestDatabase fx, string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Ctxs.TryGetValue(key, out var hit)) return hit;
            var c = new Ctx { W = await Inv.WoAsync(fx, "r6r1-" + key) };
            Ctxs[key] = c;
            return c;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<Guid> RoleAsync(ApiClient admin, string key, params string[] permissions) =>
        Inv.Id(await Inv.OkAsync(await admin.PostAsync("/api/v1/roles",
            new { name = $"QA R6 {key} {Guid.NewGuid():N}"[..28], description = "R6 R1 QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role"));

    // ------------------------------------------------------------------------------------------- JSON

    public static string? S(JsonNode? o, string key) => o is JsonObject j && j[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static int? I(JsonNode? o, string key) => o is JsonObject j && j[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

    public static bool? B(JsonNode? o, string key) => o is JsonObject j && j[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    public static decimal? N(JsonNode? o, string key) => o is JsonObject j ? Inv.Num(j, key) : null;

    public static bool Is(string? actual, string expected) => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static JsonObject Clone(JsonNode? o) => (JsonNode.Parse(o?.ToJsonString() ?? "{}") as JsonObject) ?? [];

    public static Task<DateOnly> TodayAsync(TestDatabase fx, Guid org) => fx.TodayAsync(org);

    // ------------------------------------------------------------------------------------------- calls

    /// <summary>POST with a fresh X-Client-Operation-Id (RQ2).</summary>
    public static Task<HttpResponseMessage> WriteAsync(ApiClient c, string path, object body) => Inv.OpPostAsync(c, path, body);

    public static Task<HttpResponseMessage> AccessAsync(ApiClient c) => c.GetAsync(Access);

    public static async Task<JsonObject> AccessOkAsync(ApiClient c) => await Inv.StatusAsync(await AccessAsync(c), HttpStatusCode.OK, "GET /reports/access");

    public static async Task<JsonObject[]> KpiListAsync(ApiClient c, string query = "") => await Inv.ListAsync(c, Kpis + query);

    public static Task<HttpResponseMessage> KpiAsync(ApiClient c, string code) => c.GetAsync($"{Kpis}/{code}");

    public static async Task<JsonObject> KpiOkAsync(ApiClient c, string code) => await Inv.StatusAsync(await KpiAsync(c, code), HttpStatusCode.OK, $"GET /reports/kpis/{code}");

    public static JsonObject[] Versions(JsonObject kpi) => Inv.Items(kpi["versions"]);

    public static JsonObject VersionOf(JsonObject kpi, int no) =>
        Versions(kpi).SingleOrDefault(v => I(v, "versionNo") == no) ?? throw new Xunit.Sdk.XunitException($"version {no} is listed: {kpi.ToJsonString()}");

    /// <summary>The parameters of version 1 (the seeded version) of <paramref name="code"/>.</summary>
    public static async Task<JsonObject> ParamsAsync(ApiClient c, string code, int versionNo = 1) => Clone(VersionOf(await KpiOkAsync(c, code), versionNo)["parameters"]);

    /// <summary>The parameters of version 1 with <paramref name="key"/> set to <paramref name="value"/> (RQ3).</summary>
    public static async Task<JsonObject> ParamsWithAsync(ApiClient c, string code, string key, JsonNode? value)
    {
        var p = await ParamsAsync(c, code);
        p[key] = value;
        return p;
    }

    public static Task<HttpResponseMessage> PreviewAsync(ApiClient c, string code, JsonObject parameters) =>
        WriteAsync(c, $"{Kpis}/{code}/preview", new Dictionary<string, object?> { ["parameters"] = parameters });

    public static Task<HttpResponseMessage> DraftAsync(ApiClient c, string code, JsonObject parameters, DateOnly effectiveFrom, string? changeReason = "Practitioner review of the rule (QA)",
        string? citation = null) =>
        WriteAsync(c, $"{Kpis}/{code}/versions", new Dictionary<string, object?>
        {
            ["parameters"] = parameters, ["effectiveFrom"] = Day(effectiveFrom), ["changeReason"] = changeReason, ["citation"] = citation,
        });

    public static async Task<JsonObject> DraftOkAsync(ApiClient c, string code, JsonObject parameters, DateOnly effectiveFrom) =>
        await Inv.StatusAsync(await DraftAsync(c, code, parameters, effectiveFrom), HttpStatusCode.Created, $"draft {code}");

    public static async Task<int> RowVersionAsync(ApiClient c, string code, int no) => I(VersionOf(await KpiOkAsync(c, code), no), "rowVersion") ?? 1;

    public static async Task<HttpResponseMessage> ApproveAsync(ApiClient c, string code, int no, int? rowVersion = null) =>
        await WriteAsync(c, $"{Kpis}/{code}/versions/{no}/approve", new { rowVersion = rowVersion ?? await RowVersionAsync(c, code, no) });

    public static Task<HttpResponseMessage> RejectAsync(ApiClient c, string code, int no, string? reason = "Grace window not agreed with the planners (QA)") =>
        WriteAsync(c, $"{Kpis}/{code}/versions/{no}/reject", new { reason });

    public static Task<HttpResponseMessage> WithdrawAsync(ApiClient c, string code, int no, string? reason = "Drafted against the wrong KPI (QA)") =>
        WriteAsync(c, $"{Kpis}/{code}/versions/{no}/withdraw", new { reason });

    /// <summary>Drafts <paramref name="key"/>=<paramref name="value"/> by the first administrator and approves it by the second; returns the version number.</summary>
    public static async Task<int> DraftAndApproveAsync(Ctx c, string code, string key, JsonNode? value, DateOnly effectiveFrom)
    {
        var draft = await DraftOkAsync(c.Admin, code, await ParamsWithAsync(c.Admin, code, key, value), effectiveFrom);
        var no = I(draft, "versionNo") ?? throw new Xunit.Sdk.XunitException("the draft answers its versionNo");
        await Inv.OkAsync(await ApproveAsync(c.Admin2, code, no), $"approve {code} v{no}");
        return no;
    }

    public static async Task<JsonObject[]> SettingsAsync(ApiClient c) => await Inv.ListAsync(c, Settings);

    public static JsonObject Setting(JsonObject[] all, string key) =>
        all.SingleOrDefault(s => S(s, "key") == key) ?? throw new Xunit.Sdk.XunitException($"setting {key} is listed: {string.Join(", ", all.Select(s => S(s, "key")))}");

    public static Task<HttpResponseMessage> SetTargetAsync(ApiClient c, string code, Guid? site, decimal value, DateOnly effectiveFrom, string? note = "Plant goal for the quarter (QA)",
        Guid? assetClassId = null) =>
        WriteAsync(c, Targets, new Dictionary<string, object?>
        {
            ["kpiCode"] = code, ["siteId"] = site, ["assetClassId"] = assetClassId, ["value"] = value, ["effectiveFrom"] = Day(effectiveFrom), ["note"] = note,
        });

    public static string TrendPath(string code, Guid? site = null, string periodKind = "day", int? periods = null) =>
        $"{Kpis}/{code}/trend?periodKind={periodKind}" + (site is { } s ? $"&siteId={s}" : string.Empty) + (periods is { } p ? $"&periods={p}" : string.Empty);

    public static Task<HttpResponseMessage> TrendAsync(ApiClient c, string code, Guid? site = null, string periodKind = "day", int? periods = null) =>
        c.GetAsync(TrendPath(code, site, periodKind, periods));

    public static async Task<JsonObject> TrendOkAsync(ApiClient c, string code, Guid? site = null, string periodKind = "day", int? periods = 31) =>
        await Inv.StatusAsync(await TrendAsync(c, code, site, periodKind, periods), HttpStatusCode.OK, $"trend {code}");

    public static JsonObject? Point(JsonObject trend, DateOnly periodStart) => Inv.Items(trend["points"]).SingleOrDefault(p => S(p, "periodStart") == Day(periodStart));

    public static Task<HttpResponseMessage> LiveAsync(ApiClient c, string code, Guid? site = null) =>
        c.GetAsync($"{Kpis}/{code}/live" + (site is { } s ? $"?siteId={s}" : string.Empty));

    public static Task<HttpResponseMessage> RecomputeAsync(ApiClient c, string code, Guid? site, DateOnly periodStart, string? reason = "Late closeout entered (QA)", string periodKind = "day") =>
        WriteAsync(c, $"{Kpis}/{code}/snapshots/recompute", new Dictionary<string, object?>
        {
            ["siteId"] = site, ["periodKind"] = periodKind, ["periodStart"] = Day(periodStart), ["reason"] = reason,
        });

    // ------------------------------------------------------------------------------------------- work orders (live and job data)

    /// <summary>An order at <paramref name="site"/> (A: Room 1 and the plain asset; B: the depot garage and compressor) in <paramref name="status"/>.</summary>
    public static async Task<Guid> OrderAtAsync(TestDatabase fx, Ctx c, bool siteB, string status = "approved")
    {
        var body = WoQa.NewWo(c.X, title: "Inspect coupling guard (R6 R1)", type: c.X.TypeCorrective,
            location: siteB ? c.X.S.Site2Room : c.X.S.Room1, assets: [siteB ? c.X.Site2Asset : c.X.PlainAsset]);
        var (id, _) = await WoQa.OrderInAsync(fx, c.X, status, body);
        return id;
    }

    // ------------------------------------------------------------------------------------------- database (ww_app in the org's scope)

    public static Task<Guid> DefinitionIdAsync(TestDatabase fx, Guid org, string code) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.kpi_definition WHERE code = @c", ("c", code)));

    public static Task<Guid> VersionIdAsync(TestDatabase fx, Guid org, string code, int no) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT v.id FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.org_id = v.org_id AND d.id = v.kpi_definition_id
            WHERE d.code = @c AND v.version_no = @n
            """, ("c", code), ("n", no)));

    /// <summary>version_no|status|effective_from|effective_to|superseded_reason of every version of <paramref name="code"/>, by number.</summary>
    public static Task<List<string>> VersionRowsAsync(TestDatabase fx, Guid org, string code) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT v.version_no::text, v.status, v.effective_from::text, coalesce(v.effective_to::text, 'null'), coalesce(v.superseded_reason, 'null')
            FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.org_id = v.org_id AND d.id = v.kpi_definition_id
            WHERE d.code = @c ORDER BY v.version_no
            """, ("c", code)));

    public static Task<long> VersionCountAsync(TestDatabase fx, Guid org, string code) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.org_id = v.org_id AND d.id = v.kpi_definition_id WHERE d.code = @c
            """, ("c", code));

    public static Task<long> SnapshotCountAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.kpi_snapshot");

    /// <summary>Every snapshot row of <paramref name="code"/> as JSON text (id order), to prove a later run or version changed nothing.</summary>
    public static Task<string> SnapshotJsonAsync(TestDatabase fx, Guid org, string code) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(jsonb_agg(to_jsonb(s) ORDER BY s.id)::text, '[]') FROM app.kpi_snapshot s
            JOIN app.kpi_definition d ON d.org_id = s.org_id AND d.id = s.kpi_definition_id WHERE d.code = @c
            """, ("c", code)));

    /// <summary>
    /// Plants one snapshot row as the superuser with triggers off (RQ7; for read-path tests that must not depend on the job's values).
    /// <paramref name="site"/> null = the tenant roll-up row (scope all). Returns the row id.
    /// </summary>
    public static async Task<Guid> PlantSnapshotAsync(TestDatabase fx, Guid org, string code, Guid? site, DateOnly periodStart, decimal? value, decimal? numerator = null,
        decimal? denominator = null, string periodKind = "day", string? reasonCode = null, Guid? supersedes = null, string? computeReason = null)
    {
        var def = await DefinitionIdAsync(fx, org, code);
        var ver = await VersionIdAsync(fx, org, code, 1);
        Assert.NotEqual(Guid.Empty, def);
        var id = Guid.CreateVersion7();
        var end = periodKind switch { "week" => periodStart.AddDays(6), "month" => periodStart.AddMonths(1).AddDays(-1), _ => periodStart };
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.kpi_snapshot (org_id, id, kpi_definition_id, kpi_definition_version_id, scope_kind, site_id, period_kind, period_start, period_end,
                numerator, denominator, value, reason_code, excluded, excluded_count, not_available_count, computed_at, compute_reason, supersedes_id, created_by)
            VALUES (@o, @id, @d, @v, @k, @s, @pk, @ps, @pe, @num, @den, @val, @rc, '{}'::jsonb, 0, 0, now() - interval '1 hour', @cr, @sup, @by)
            """, ("o", org), ("id", id), ("d", def), ("v", ver), ("k", site is null ? "all" : "site"), ("s", site), ("pk", periodKind), ("ps", periodStart), ("pe", end),
            ("num", numerator ?? value), ("den", denominator), ("val", value), ("rc", value is null ? reasonCode ?? "no_data" : null), ("cr", computeReason), ("sup", supersedes),
            ("by", SystemActor.Id));
        return id;
    }

    public static Task<long> AuditSinceAsync(TestDatabase fx, Guid org, string action, long seq) => Inv.AuditSinceAsync(fx, org, action, seq);

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, long seq) => Inv.AuditTextSinceAsync(fx, org, action, seq);

    public static Task<long> SeqAsync(TestDatabase fx, Guid org) => Inv.MaxSeqAsync(fx, org);

    // ------------------------------------------------------------------------------------------- the snapshot job (RQ6)

    public static Type? FindSnapshotJob()
    {
        _ = typeof(Wrenchwell.Hosting.OrganizationJobs);
        foreach (var asm in new[] { "Wrenchwell.Hosting", "Wrenchwell.Modules.Reporting" })
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.IsClass && x.Name is "KpiSnapshotJob" or "KpiSnapshotJobs");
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

    public static Type SnapshotJob => FindSnapshotJob() ?? throw new Xunit.Sdk.XunitException("KpiSnapshotJob does not exist yet (contract 7)");

    /// <summary><paramref name="times"/> concurrent forced runs of the snapshot job for <paramref name="org"/> (times 2 = two workers).</summary>
    public static async Task RunSnapshotJobAsync(TestDatabase fx, Guid org, int times = 1)
    {
        var type = SnapshotJob;
        var instance = type.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(bool), typeof(CancellationToken)]);
        if (instance is not null || type.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]) is not null)
        {
            await Inv.RunJobsAsync(fx, type, org, null, times);
            return;
        }

        var scopes = fx.Services.GetRequiredService<IServiceScopeFactory>();
        var forced = type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken), typeof(bool)]);
        var plain = type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]);
        Assert.True(forced is not null || plain is not null, $"{type.Name} has RunForOrganizationAsync(Guid[, bool], CancellationToken) or a static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken[, bool])");
        object[] args = forced is not null ? [scopes, org, CancellationToken.None, true] : [scopes, org, CancellationToken.None];
        await Task.WhenAll(Enumerable.Range(0, times).Select(_ => (Task)(forced ?? plain)!.Invoke(null, args)!));
    }
}
