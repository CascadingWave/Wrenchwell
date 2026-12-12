using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R8 QA helpers (projects WOM-61, WOM-62, WOM-63; Functional Spec Projects v1 sections 3, 5, 6.1, 7.1-7.4, 8, 9, 13; forks K147-K151 in
/// dev_scratch\briefs\r8_forks.md). The Projects feature did NOT exist when these tests were written and M056 was not on disk: routes are JSON over
/// HTTP (dictionaries in, JsonNode out), tables are SQL text (app.project, app.work_order.project_id), audit names are strings. Synthetic data only.
/// THE CONTRACT (QA proposal; the spec names no routes; the Developer rules at Gate 4 if it differs), on top of G1-G6 (R3Support), B1-B5 (R2Support):
/// J1. Routes under /api/v1/projects, JSON camelCase, every route site-scoped (out-of-site and other organization answer 404, never 403):
///       GET  /projects                         projects.view    list {items} (or a bare array) of project views
///       POST /projects                         projects.create  create (Draft); 201 (200 accepted) with the view
///       GET  /projects/{id}                    projects.view    the view
///       PUT  /projects/{id}                    projects.edit    edit with rowVersion; 412 on a stale rowVersion
///       POST /projects/{id}/transition         projects.edit    {to, reason, rowVersion}; to = active | on_hold | closed | cancelled (resume = active
///                                                               from on_hold). The route carries projects.edit; hold, resume, close and cancel
///                                                               check projects.administer in the handler (spec 6.1 PJ4-PJ7) and answer 403.
///       POST /projects/{id}/orders             projects.edit    link {workOrderIds: uuid[]}
///       POST /projects/{id}/orders/remove      projects.edit    unlink {workOrderIds: uuid[], reason} (no DELETE route anywhere under /projects)
///       GET  /projects/{id}/rollup             projects.view    WOM-62 read-time totals
///       GET  /projects/{id}/progress           projects.view    WOM-63 progress counts
/// J2. Project body (spec 5.1): id (client UUIDv7, idempotent create), name, description, ownerUserId, siteIds (uuid[], at least one), plannedStart,
///     plannedEnd (yyyy-MM-dd), plannedBudgetCost, plannedHours, budgetRef; rowVersion on PUT. View: id, code (PRJ-nnnn), name, state
///     (draft | active | on_hold | closed | cancelled), ownerUserId, siteIds, rowVersion. Validation answers 422 with "errors" by field (400 accepted).
/// J3. Link refusals: a single-order link that is refused answers 422 with a top-level "code" and changes nothing (K147: cross-project parent;
///     WOM-63 AC4: project Closed). An order already in another project answers 409 or 422 (spec E5 says 409). Bulk evaluation and its
///     per-order refusal list are the Developer's; only single-order refusals are asserted.
/// J4. Transition refusals outside the state table answer 409 (422 accepted) and change nothing; a missing hold or cancel reason answers 422.
/// J5. Rollup (K148, K154): { costsVisible, laborCost?, laborHours, partsCost?, otherCost?, totalCost?, downtimeHours, plannedHours, rateMissing,
///     partialView, asOf } (numbers read at the top level or under "totals"). Money keys are ABSENT (not null, not 0) without
///     work_orders.view_costs (spec 3.7). Totals are read at read time over member orders the caller can see. K154 (supersedes the K148/K149
///     "n orders not visible" wording; spec 7.3 / R-J3): a partial view carries partialView only, NEVER a count of hidden orders.
/// J6. Progress (K149, K154): { total, open, completed, closed, cancelled, overdue, percent, partialView } over visible orders only (counts are
///     also read under "byStatus" / "counts" if the Developer nests them).
/// J9. Members come back inside GET /projects/{id} as orders[] (K154); the work order view gains projectId, projectCode, projectName.
/// J7. Membership audit rows are written against the PROJECT (entity_id = project id; spec 6.1), one per order.
/// J8. Close stores open_orders_at_close on app.project (spec 5.1) and the closed audit row carries the count (spec 9).
/// Set-up (persisted edge state, DBE-style, SQL as the superuser with triggers off): cost lines, time entries with a rate snapshot, part lines,
/// parent links and status moves; orders and projects themselves are made through the API.
/// </summary>
public static class R8
{
    public const string Projects = "/api/v1/projects";
    public const string Chicago = R1b.Chicago;

    // ------------------------------------------------------------------------------------------- spec 9 audit names (strings: the constants class does not exist yet)

    public const string Created = "projects.project.created";
    public const string Edited = "projects.project.edited";
    public const string Activated = "projects.project.activated";
    public const string Held = "projects.project.held";
    public const string Closed = "projects.project.closed";
    public const string Cancelled = "projects.project.cancelled";
    public const string MemberAdded = "projects.membership.added";
    public const string MemberRemoved = "projects.membership.removed";
    public const string ExportCreated = "projects.export.created";

    public static readonly string[] Spec9 = [Created, Edited, Activated, Held, Closed, Cancelled, MemberAdded, MemberRemoved, ExportCreated];

    public static readonly string[] Verbs = ["projects.view", "projects.create", "projects.edit", "projects.administer"];

    // ------------------------------------------------------------------------------------------- context and users

    /// <summary>The R2 PM context (WoQa context: two sites in America/Chicago, rooms, plain/safety/site-2 assets, type and priority ids, two admins).</summary>
    public static Task<R2Pm.Ctx> CtxAsync(TestDatabase fx, string key) => R2Pm.SetupAsync(fx, "r8-" + key);

    public static Task<R3bQa.U> UserAsync(TestDatabase fx, R2Pm.Ctx c, string role, string who, params Guid[] sites) => R2Pm.UserAsync(fx, c, role, who, sites);

    /// <summary>A user with a custom role holding exactly <paramref name="permissions"/>, limited to <paramref name="sites"/> (empty = all sites).</summary>
    public static async Task<R3bQa.U> RoleUserAsync(TestDatabase fx, R2Pm.Ctx c, string who, Guid[] sites, params string[] permissions)
    {
        var role = await Rb.CreatedAsync(await c.Admin.PostAsync("/api/v1/roles",
            new { name = $"QA R8 {who} {Guid.NewGuid():N}"[..28], description = "R8 QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role");
        var email = $"{who}.{Guid.NewGuid():N}"[..24].ToLowerInvariant() + $"@{c.X.O.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserWithRoleAsync(c.Org, name, email, R1b.Id(role), sites.Length == 0 ? null : sites);
        return new R3bQa.U(id, await fx.SessionAsync(c.X.O.Org.Code, email), name, email);
    }

    public static Guid AdminId(R2Pm.Ctx c) => c.X.O.Org.AdminId;

    public static string Unique(string prefix = "QA project") => $"{prefix} {Guid.NewGuid().ToString("N")[..8]}";

    // ------------------------------------------------------------------------------------------- bodies (J2)

    public static Dictionary<string, object?> Body(R2Pm.Ctx c, string? name = null, Guid[]? siteIds = null, Guid? owner = null, DateOnly? plannedStart = null,
        DateOnly? plannedEnd = null, decimal? plannedBudgetCost = null, decimal? plannedHours = null, string? budgetRef = null, Guid? id = null,
        string? description = "Synthetic QA project (R8)", bool noOwner = false) => new()
    {
        ["id"] = id,
        ["name"] = name ?? Unique(),
        ["description"] = description,
        ["ownerUserId"] = noOwner ? null : owner ?? AdminId(c),
        ["siteIds"] = siteIds ?? new[] { c.Site },
        ["plannedStart"] = plannedStart is { } s ? R1b.Day(s) : null,
        ["plannedEnd"] = plannedEnd is { } e ? R1b.Day(e) : null,
        ["plannedBudgetCost"] = plannedBudgetCost,
        ["plannedHours"] = plannedHours,
        ["budgetRef"] = budgetRef,
    };

    // ------------------------------------------------------------------------------------------- project calls (J1)

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, Dictionary<string, object?> body) => c.PostAsync(Projects, body);

    /// <summary>201 (200 accepted) with the view.</summary>
    public static async Task<JsonObject> CreateOkAsync(ApiClient c, Dictionary<string, object?> body) => await R6a.OkAsync(await CreateAsync(c, body), "create project");

    public static Task<HttpResponseMessage> GetAsync(ApiClient c, Guid id) => c.GetAsync($"{Projects}/{id}");

    public static async Task<JsonObject> ViewAsync(ApiClient c, Guid id) => await R1b.OkAsync(await GetAsync(c, id), "GET project");

    public static Task<HttpResponseMessage> ListAsync(ApiClient c, string? query = null) => c.GetAsync(Projects + (string.IsNullOrEmpty(query) ? string.Empty : "?" + query));

    public static async Task<JsonObject[]> ListOkAsync(ApiClient c, string? query = null)
    {
        var res = await ListAsync(c, query);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET projects: expected 200, got {(int)res.StatusCode}: {text}");
        return R5Ins.ItemsOf(JsonNode.Parse(text));
    }

    public static int Rv(JsonObject view) => (int?)view["rowVersion"] ?? 0;

    public static string? State(JsonObject view) => (string?)view["state"];

    public static Task<HttpResponseMessage> PutAsync(ApiClient c, Guid id, Dictionary<string, object?> body, int rowVersion) =>
        c.PutAsync($"{Projects}/{id}", new Dictionary<string, object?>(body) { ["rowVersion"] = rowVersion });

    /// <summary>A transition; the row version is read through <paramref name="reader"/> (default <paramref name="c"/>) unless given.</summary>
    public static async Task<HttpResponseMessage> TransitionAsync(ApiClient c, Guid id, string to, string? reason = "QA project change (synthetic)", int? rowVersion = null,
        ApiClient? reader = null)
    {
        var rv = rowVersion ?? Rv(await ViewAsync(reader ?? c, id));
        return await c.PostAsync($"{Projects}/{id}/transition", new Dictionary<string, object?> { ["to"] = to, ["reason"] = reason, ["rowVersion"] = rv });
    }

    /// <summary>A 2xx transition; returns the response body text (the close warning lists the open orders) - the view is re-read by the caller.</summary>
    public static async Task<string> TransitionOkAsync(ApiClient c, Guid id, string to, string? reason = "QA project change (synthetic)")
    {
        var res = await TransitionAsync(c, id, to, reason);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"transition to {to}: expected 2xx, got {(int)res.StatusCode}: {text}");
        return text;
    }

    /// <summary>A project made by <paramref name="as_"/> (default the administrator); Active unless <paramref name="activate"/> is false.</summary>
    public static async Task<Guid> ProjectAsync(R2Pm.Ctx c, Guid[]? siteIds = null, bool activate = true, string? name = null, ApiClient? as_ = null,
        decimal? plannedBudgetCost = null, decimal? plannedHours = null)
    {
        var client = as_ ?? c.Admin;
        var id = R1b.Id(await CreateOkAsync(client, Body(c, name: name, siteIds: siteIds, plannedBudgetCost: plannedBudgetCost, plannedHours: plannedHours)));
        if (activate) await TransitionOkAsync(client, id, "active");
        return id;
    }

    public static Task<HttpResponseMessage> LinkAsync(ApiClient c, Guid project, params Guid[] orders) =>
        c.PostAsync($"{Projects}/{project}/orders", new Dictionary<string, object?> { ["workOrderIds"] = orders });

    public static async Task LinkOkAsync(ApiClient c, Guid project, params Guid[] orders)
    {
        var res = await LinkAsync(c, project, orders);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"link {orders.Length} order(s): expected 2xx, got {(int)res.StatusCode}: {text}");
    }

    public static Task<HttpResponseMessage> UnlinkAsync(ApiClient c, Guid project, string? reason, params Guid[] orders) =>
        c.PostAsync($"{Projects}/{project}/orders/remove", new Dictionary<string, object?> { ["workOrderIds"] = orders, ["reason"] = reason });

    public static Task<HttpResponseMessage> RollupAsync(ApiClient c, Guid project) => c.GetAsync($"{Projects}/{project}/rollup");

    public static async Task<JsonObject> RollupOkAsync(ApiClient c, Guid project) => await R1b.OkAsync(await RollupAsync(c, project), "GET rollup");

    public static Task<HttpResponseMessage> ProgressAsync(ApiClient c, Guid project) => c.GetAsync($"{Projects}/{project}/progress");

    public static async Task<JsonObject> ProgressOkAsync(ApiClient c, Guid project) => await R1b.OkAsync(await ProgressAsync(c, project), "GET progress");

    /// <summary>J3/J4: a refusal with one of <paramref name="statuses"/> and a non-empty top-level "code"; returns the body text.</summary>
    public static async Task<string> RefusedAsync(HttpResponseMessage res, string what, params HttpStatusCode[] statuses)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(statuses.Contains(res.StatusCode), $"{what}: expected {string.Join(" or ", statuses.Select(s => (int)s))}, got {(int)res.StatusCode}: {text}");
        var code = string.IsNullOrWhiteSpace(text) ? null : (string?)(JsonNode.Parse(text) as JsonObject)?["code"];
        Assert.False(string.IsNullOrWhiteSpace(code), $"{what}: the refusal carries a top-level code: {text}");
        return text;
    }

    // ------------------------------------------------------------------------------------------- orders (Run 3 routes)

    /// <summary>A Draft order (corrective, routine) created by the administrator: Room 1 with <paramref name="asset"/> (default the plain asset), or the site-2 garage.</summary>
    public static async Task<Guid> OrderAsync(R2Pm.Ctx c, bool site2 = false, Guid? type = null, Guid? asset = null, string? title = null)
    {
        Guid[] assets = site2 ? [c.X.Site2Asset] : [asset ?? c.X.PlainAsset];
        var body = WoQa.NewWo(c.X, title: title ?? "Replace seal on transfer pump 2 (QA R8)", type: type ?? c.X.TypeCorrective,
            location: site2 ? c.X.S.Site2Room : null, assets: assets);
        return WoQa.Id(await WoQa.CreateOkAsync(c.Admin, body));
    }

    /// <summary>An Approved order (open, in the backlog).</summary>
    public static async Task<Guid> ApprovedAsync(R2Pm.Ctx c, bool site2 = false)
    {
        var wo = await OrderAsync(c, site2);
        await R6a.ApprovedAsync(c.Admin, wo);
        return wo;
    }

    /// <summary>An order driven by the administrator to <paramref name="status"/> (WoQa matrix: approved, in_progress, on_hold, completed, cancelled ...).</summary>
    public static async Task<Guid> OrderInAsync(TestDatabase fx, R2Pm.Ctx c, string status, Guid? type = null, Guid? asset = null) =>
        (await WoQa.OrderInAsync(fx, c.X, status, WoQa.NewWo(c.X, title: $"QA R8 order {status}", type: type ?? c.X.TypeCorrective, assets: [asset ?? c.X.PlainAsset]))).Id;

    public static async Task<string> NumberAsync(ApiClient c, Guid wo) => (string)(await WoQa.ViewAsync(c, wo))["number"]!;

    // ------------------------------------------------------------------------------------------- set-up in SQL (persisted edge state, as the superuser with triggers off)

    /// <summary>Set-up only: the order's parent (parent_work_order_id is untouched by the product; a follow-up link stands in).</summary>
    public static Task<int> ParentAsync(TestDatabase fx, Guid child, Guid parent) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET parent_work_order_id = @p WHERE id = @c", ("p", parent), ("c", child));

    /// <summary>Set-up only: the order's due date.</summary>
    public static Task<int> DueAsync(TestDatabase fx, Guid wo, DateOnly due) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET due_date = @d WHERE id = @w", ("d", due), ("w", wo));

    /// <summary>Set-up only: Closed as Run 3 FailedStepFollowUpTests does (R5aQa.CloseInDbAsync), after the order was linked.</summary>
    public static Task CloseOrderInDbAsync(TestDatabase fx, R2Pm.Ctx c, Guid wo) => R5aQa.CloseInDbAsync(fx, c.Org, wo);

    private static async Task<Guid> OtherCategoryAsync(TestDatabase fx, Guid org) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.name_normalized = 'other cost category' ORDER BY v.code LIMIT 1
            """));

    /// <summary>Set-up only: one other cost line of <paramref name="amountUsd"/> on the order.</summary>
    public static async Task OtherCostAsync(TestDatabase fx, R2Pm.Ctx c, Guid wo, decimal amountUsd, string description = "Contractor visit (synthetic)")
    {
        var category = await OtherCategoryAsync(fx, c.Org);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.work_order_other_cost (org_id, id, work_order_id, description, category_id, amount_usd, occurred_at, entered_by, created_by, updated_by)
            VALUES (@o, uuidv7(), @w, @d, @cat, @amt, now(), @a, @a, @a)
            """, ("o", c.Org), ("w", wo), ("d", description), ("cat", category), ("amt", amountUsd), ("a", AdminId(c)));
    }

    /// <summary>Set-up only: one stopped manual time entry of <paramref name="hours"/> by the administrator, with a rate snapshot (null = "Rate missing").</summary>
    // Developer edit (R8 build, data error): M039 ck_time_entry_rate needs labor_rate_id exactly with rate_snapshot_usd, so a priced entry
    // gets its own inactive synthetic labour rate row (inactive: the one-active-rate-per-role index is untouched).
    public static Task<int> TimeAsync(TestDatabase fx, R2Pm.Ctx c, Guid wo, decimal hours, decimal? rateUsd = 40m) =>
        fx.SuperExecWithoutTriggersAsync("""
            WITH r AS (
              INSERT INTO app.labor_rate (org_id, id, role_id, rate_per_hour_usd, effective_from, active, created_by, updated_by)
              SELECT @o, uuidv7(), (SELECT id FROM app.role WHERE org_id = @o ORDER BY id LIMIT 1), @r::numeric, DATE '2000-01-01', false, @a, @a
              WHERE @r::numeric IS NOT NULL
              RETURNING id)
            INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, entry_kind, state, duration_minutes, occurred_at, labor_rate_id, rate_snapshot_usd, entered_by, created_by, updated_by)
            VALUES (@o, uuidv7(), @w, @a, 'manual', 'stopped', @m, now() - interval '1 hour', (SELECT id FROM r), @r::numeric, @a, @a, @a)
            """, ("o", c.Org), ("w", wo), ("a", AdminId(c)), ("m", (int)Math.Round(hours * 60m)), ("r", rateUsd));

    /// <summary>Set-up only: one placeholder part line (quantity x unit cost).</summary>
    public static Task<int> PartLineAsync(TestDatabase fx, R2Pm.Ctx c, Guid wo, decimal quantity, decimal? unitCostUsd) =>
        fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.work_order_part_line (org_id, id, work_order_id, description, quantity, unit, unit_cost_usd, entered_by, created_by, updated_by)
            VALUES (@o, uuidv7(), @w, 'Mechanical seal 35 mm (synthetic)', @q, 'each', @u, @a, @a, @a)
            """, ("o", c.Org), ("w", wo), ("q", quantity), ("u", unitCostUsd), ("a", AdminId(c)));

    // ------------------------------------------------------------------------------------------- readers (J5, J6)

    /// <summary>The first present number among <paramref name="names"/>, at the top level or under "totals" / "cost" / "time".</summary>
    public static decimal? Num(JsonObject o, params string[] names)
    {
        foreach (var scope in new[] { o, o["totals"] as JsonObject, o["cost"] as JsonObject, o["time"] as JsonObject })
        {
            if (scope is null) continue;
            var n = R6aQa.Num(scope, names);
            if (n is not null) return n;
        }

        return null;
    }

    public static readonly string[] MoneyKeys =
        ["laborCost", "laborCostUsd", "otherCost", "otherCostUsd", "partsCost", "partsCostUsd", "totalCost", "totalCostUsd", "plannedBudgetCost", "plannedBudgetCostUsd"];

    public static decimal? LaborHours(JsonObject r) => Num(r, "laborHours", "hours", "totalHours", "actualHours");

    public static decimal? LaborCost(JsonObject r) => Num(r, "laborCost", "laborCostUsd");

    public static decimal? OtherCost(JsonObject r) => Num(r, "otherCost", "otherCostUsd");

    public static decimal? TotalCost(JsonObject r) => Num(r, "totalCost", "totalCostUsd");

    public static decimal? Downtime(JsonObject r) => Num(r, "downtimeHours", "downtime");

    public static bool? Partial(JsonObject r) => (r["partialView"] ?? r["partial"]) is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    public static decimal? NotVisible(JsonObject r) => Num(r, "notVisibleCount", "ordersNotVisible", "hiddenCount", "notVisible", "hiddenOrderCount");

    /// <summary>K154: a key that would disclose how many orders the caller cannot see (none may exist in a project body).</summary>
    public static bool HiddenCountKey(string key) =>
        key.Contains("hidden", StringComparison.OrdinalIgnoreCase) || key.Contains("notVisible", StringComparison.OrdinalIgnoreCase)
        || key.Contains("invisible", StringComparison.OrdinalIgnoreCase) || key.Contains("excluded", StringComparison.OrdinalIgnoreCase);

    /// <summary>Every key anywhere in the body (depth-first), to assert a money key is absent.</summary>
    public static IEnumerable<string> AllKeys(JsonNode? n)
    {
        switch (n)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    yield return k;
                    foreach (var inner in AllKeys(v)) yield return inner;
                }

                break;
            case JsonArray a:
                foreach (var item in a)
                foreach (var inner in AllKeys(item))
                    yield return inner;
                break;
        }
    }

    /// <summary>A progress count by status (J6): under "byStatus" or "counts" (an object keyed by status, or [{status, count}]), else the top level.</summary>
    public static decimal? CountOf(JsonObject p, string status)
    {
        foreach (var key in new[] { "byStatus", "counts", "statusCounts" })
        {
            switch (p[key])
            {
                case JsonObject o when o[status] is JsonValue v && v.TryGetValue<decimal>(out var d):
                    return d;
                case JsonArray a:
                    var row = a.OfType<JsonObject>().FirstOrDefault(x => (string?)x["status"] == status);
                    if (row is not null) return R6aQa.Num(row, "count", "n");
                    break;
            }
        }

        return R6aQa.Num(p, status, status + "Count");
    }

    public static decimal? Percent(JsonObject p) => Num(p, "percentComplete", "percent", "progressPercent");

    public static decimal? Overdue(JsonObject p) => Num(p, "overdueCount", "overdue");

    // ------------------------------------------------------------------------------------------- database reads (as ww_app in the org's scope)

    public static async Task<JsonObject> ProjectRowAsync(TestDatabase fx, Guid org, Guid project) =>
        (JsonNode.Parse(await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(p)::text FROM app.project p WHERE id = @id", ("id", project)))) as JsonObject)!;

    public static Task<string> DbStateAsync(TestDatabase fx, Guid org, Guid project) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.project WHERE id = @id", ("id", project)));

    public static Task<long> MembersAsync(TestDatabase fx, Guid org, Guid project) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order WHERE project_id = @p", ("p", project));

    public static Task<Guid?> ProjectOfAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid?>(c, "SELECT project_id FROM app.work_order WHERE id = @w", ("w", wo)));

    /// <summary>The order's row as text minus project_id (to prove a project action changed nothing else on the order).</summary>
    public static Task<string> OrderTextAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT (to_jsonb(w) - 'project_id')::text FROM app.work_order w WHERE id = @w", ("w", wo)));

    public static Task<long> ProjectCountAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.project");

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", entity));

    public static Task<long> OrgAuditAsync(TestDatabase fx, Guid org, string action) => R5Ins.OrgAuditAsync(fx, org, action);

    /// <summary>old_value, new_value and reason of every audit row of an action on an entity, as one text.</summary>
    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action = @a AND entity_id = @e
            """, ("a", action), ("e", entity)));

    /// <summary>Every workorders.* audit row and status event of the order (a project action writes none of them).</summary>
    public static async Task<long> OrderTrailAsync(TestDatabase fx, Guid org, Guid wo) =>
        await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @w AND action LIKE 'workorders.%'", ("w", wo))
        + await fx.CountAsync(org, "SELECT count(*) FROM app.work_order_status_event WHERE work_order_id = @w", ("w", wo));

    public static DateOnly Today(string zone = Chicago) => R1b.LocalToday(zone);
}
