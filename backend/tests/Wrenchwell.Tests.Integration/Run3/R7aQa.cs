using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R7a helpers (lists, print and CSV, QR links, seams, import, hardening: WOM-37, WOM-38, WOM-39, WOM-07, WOM-45, WOM-44,
/// WOM-21 AC2, WOM-02 AC4, WOM-40 list/CSV, WRQ-12 AC4, WOM-06 hardening, CO-A). Contract: Runs/Run3/work/dev_scratch/briefs/R7a_contract.md
/// (F121-F131, "API", "Tests") and FunctionalSpec_Wrenchwell_WorkOrders_v1 sections 4.1, 6.5, 7.1, 7.4, 7.9, 7.10, 7.11, 10.2, 10.4;
/// Requests spec 13. Builds on WoQa, R3bQa, R4bQa, R5aQa, R6aQa and R6bQa. Everything new is reached through HTTP or SQL text, so this
/// project compiles before the round exists (red). Plain static methods.
///
/// Assumptions encoded (QA; the contract fixes routes, codes and events but not every JSON name - the Developer rules at Gate 3 if they
/// differ; each assumption lives here once):
/// H1. List query (GET /work-orders, F122): q, status (comma list), typeId, priorityId, siteId, locationId, assetId, assigneeId, teamId,
///     unassigned, safety, planned, generated, imported (true|false), dueFrom, dueTo, createdFrom, createdTo (yyyy-MM-dd, inclusive), view,
///     customFieldId with customValue (text: contains, case-insensitive; choice and boolean: equals) or customMin/customMax (number) or
///     customFrom/customTo (date), columns (comma list of custom field definition ids), sort (number|priority|due|created|updated), dir
///     (asc|desc), page, pageSize. Unknown sort -> 422 field "sort"; unknown dir -> 422 field "dir"; a custom value without customFieldId
///     -> 422 field "customFieldId"; a customFieldId of another organization or another record type -> 422 field "customFieldId" (the same
///     answer as an unknown id). Defaults unchanged: created desc, page size 25 (max 200). Nulls sort last in both directions.
/// H2. Search (F122, WOM-02 AC4): q matches number, title, description, provisional_alias, an asset's tag, name or short code and the
///     location name (contains, case-insensitive). The alias is set by fixture (nothing sets it in this release, spec 4.1).
/// H3. List item (WorkOrderListItem) keeps its fields and gains typeId, plannedWork, generated, imported, provisionalAlias,
///     brokeIntoSchedule, updatedAt; with columns= it carries the custom values as "customValues": {"&lt;definitionId&gt;": value} (or an
///     array "customFields" of {definitionId, value}; the helper reads either). The order view gains brokeIntoSchedule and
///     provisionalAlias (F128).
/// H4. Saved views (F121): person preference key "filters.work-orders" with [{name, filters: {status, sort, dir, q, columns, ...}}]
///     (all values text) through PUT /api/v1/me/preferences/{key}. No new server route.
/// H5. CO-A: a first save racing another first save of the same key answers 412 (never 500); a recents first write racing another
///     answers 204 and the request's transaction still commits (the savepoint keeps it usable). The race is forced deterministically: a
///     superuser connection inserts the same key in an open transaction, the HTTP request blocks on the unique index, the blocker commits.
/// H6. Bulk (F123, spec 7.9, 10.2): POST /work-orders/bulk {operation, ids, params, clientId}. Operations assign {userIds, teamId,
///     acknowledgeWarnings, reason}, reprioritize {priorityId}, hold {reasonId, reasonText}, release {}, cancel {reasonId, reasonText},
///     submit {}, plan {}. 200 {bulkOperationId, results: [{id, outcome "applied"|"refused", code, reason}]}, one result per id. An
///     operation outside that list (approve, start, complete, verify, close, reopen, sign, anything else) -> 422 code bulk_not_allowed and
///     nothing changes; more ids than rule workorders.bulk_max_selection (100) -> 422 code bulk_too_many; no ids -> 422 (any code). An id of
///     another organization or outside the caller's view sites is refused with code "not_found" and the same reason text for both (no
///     hint). The caller needs work_orders.edit (else 403 on the whole call); assign needs work_orders.assign at each order's site (else that
///     order is refused with a reason). Each applied order writes its own events with "bulk_operation_id" in audit new_value. Repeating a
///     clientId answers the same bulkOperationId and applies nothing twice.
/// H7. Priority change (F126a): PATCH priorityId (and bulk reprioritize) on a running or paused clock sets the clock's target to the new
///     priority's target, keeps the counted time, and writes workorders.clock.retargeted (on the order or the clock) whose values carry
///     the old and the new target minutes; a breached or stopped clock is unchanged and gets no retargeted event.
/// H8. Approve (F126b): an order reaching Approved with no clock row gets its clock started then (one workorders.clock.started).
/// H9. Export (F124): GET /work-orders/export.csv takes the list query (H1) and answers 200 text/csv (attachment, *.csv), UTF-8 with
///     BOM, header first; columns as on screen with headers containing Number, Title, Status, Priority, Due; a custom column (columns=)
///     has the field's label as its header; a header containing "cost" appears only for work_orders.view_costs holders. Without
///     work_orders.export -> 403 (code export_forbidden when a body is sent). One audit workorders.workorder.exported per export whose
///     new_value carries the filter summary (the q text appears) and the row count, never row titles. GET /requests/export.csv takes the
///     request list query (q, tab, status, ...) and needs requests.export (Administrator, Supervisor/Approver, Auditor; not Planner,
///     Technician, Requester, Operator); audited requests.request.exported likewise.
/// H10. Print (F125): POST /work-orders/{id}/printed answers 200 or 204 and writes one workorders.workorder.printed on the order; needs
///     work_orders.view; another organization or an out-of-site order 404.
/// H11. QR (F127): GET /work-orders/by-code/{code} answers 200 with at least {id, status}; an unknown, malformed, other-organization or
///     out-of-site code answers 404 code qr_not_found with the same body; a signed-in caller without work_orders.view gets 403 and a
///     workorders.workorder.access_refused audit event is written; no session 401.
/// H12. Seams (F128): POST /work-orders/{id}/broke-in {value, reason, rowVersion} answers 200 with the order view (brokeIntoSchedule =
///     value); needs work_orders.override (else 403; the entry's "edit" is overruled by the contract - finding); a blank reason 422 field
///     "reason"; another organization 404; audited workorders.workorder.broke_in_overridden with old, new and reason; columns
///     broke_in_override_reason and broke_in_overridden_by hold why and who. PATCH plannedWork=false on a generated or PM-linked order is
///     refused (422 field plannedWork, or 409); a create body's "generated"/"pmScheduleId" are ignored (or 422) - never stored. The API
///     keeps accepting plannedWork null (type default): the "required, no default" rule is the add form's (existing tests post null).
/// H13. Cancel (F129): every planned part line becomes not_used in the cancel's transaction, one workorders.partline.released per
///     released line (entity the line or the order); used lines untouched; a Closed order is not cancellable (nothing changes).
/// H14. Import (F130, spec 7.11): import kind "work_orders" through /api/v1/imports; columns legacy_number, title, description, assets
///     (asset short codes, ";" list), location (blank = the first asset's location), type, priority (config value codes), final_status
///     (closed|cancelled), requested_at, completed_at, closed_at (yyyy-MM-dd), total_cost. Upload needs imports.create AND
///     work_orders.import (else 403). A legacy_number already imported -> a warning at staging and the row skipped (not created). Imported
///     orders: status closed (or cancelled), imported = true, kpi_excluded = true, source 'import', no signature row, a status event with
///     actor_kind 'import'; one workorders.import.completed per commit carrying the counts and the file name. Text such as "=1+1" is
///     stored as written (plain text) and neutralised only in files handed back.
/// H15. Audit events of the round are counted on the order id OR any part line, clock, closeout or signature of it (R7a OnOrder).
/// </summary>
public static class R7aQa
{
    private const string B = WoQa.Base;
    public const string Requests = "/api/v1/requests";
    public const string Bulk = B + "/bulk";
    public const string Export = B + "/export.csv";
    public const string RequestExport = Requests + "/export.csv";
    public const string SavedViewKey = "filters.work-orders";
    public const string ImportKind = "work_orders";
    public const string ImportHeader = "legacy_number,title,description,assets,location,type,priority,final_status,requested_at,completed_at,closed_at,total_cost";

    public const string BulkNotAllowed = "bulk_not_allowed";
    public const string BulkTooMany = "bulk_too_many";
    public const string QrNotFound = "qr_not_found";
    public const string ExportForbidden = "export_forbidden";

    public const string Exported = "workorders.workorder.exported";
    public const string RequestExported = "requests.request.exported";
    public const string Printed = "workorders.workorder.printed";
    public const string AccessRefused = "workorders.workorder.access_refused";
    public const string Retargeted = "workorders.clock.retargeted";
    public const string BrokeInOverridden = "workorders.workorder.broke_in_overridden";
    public const string PartReleased = "workorders.partline.released";
    public const string ImportCompleted = "workorders.import.completed";
    public const string FieldChanged = "workorders.workorder.field_changed";
    public const string Assigned = "workorders.assignment.assigned";
    public const string Held = "workorders.workorder.held";

    public const string NotEvaluated = "Not evaluated";
    public const string FormulaTitle = "=1+1";

    public static string Op() => Guid.CreateVersion7().ToString();

    public static string Stamp() => Guid.NewGuid().ToString("N")[..8];

    // ------------------------------------------------------------------------------------------- list (H1-H3)

    public static string Qs(params (string Key, object? Value)[] p) =>
        string.Join("&", p.Where(x => x.Value is not null && !(x.Value is string s && s.Length == 0))
            .Select(x => $"{x.Key}={Uri.EscapeDataString(x.Value switch { bool b => b ? "true" : "false", DateOnly d => d.ToString("yyyy-MM-dd"), _ => x.Value!.ToString()! })}"));

    public static Task<HttpResponseMessage> ListAsync(ApiClient c, params (string Key, object? Value)[] p) => c.GetAsync($"{B}?{Qs(p)}");

    public static async Task<JsonObject> ListOkAsync(ApiClient c, params (string Key, object? Value)[] p) => await WoQa.OkAsync(await ListAsync(c, p), "GET work orders " + Qs(p));

    public static JsonObject[] Items(JsonObject page) => page["items"] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];

    public static Guid[] Ids(JsonObject page) => [.. Items(page).Select(WoQa.Id)];

    /// <summary>All ids of a filtered list (page size 200).</summary>
    public static async Task<Guid[]> IdsAsync(ApiClient c, params (string Key, object? Value)[] p) =>
        Ids(await ListOkAsync(c, [.. p, ("pageSize", 200)]));

    /// <summary>A custom value of a list item (H3: customValues object or customFields array) as text, or null.</summary>
    public static string? CustomValue(JsonObject item, Guid definition)
    {
        if (item["customValues"] is JsonObject o && o[definition.ToString()] is { } v) return v.ToString();
        if (item["customFields"] is JsonArray a)
        {
            var hit = a.Select(n => n as JsonObject).FirstOrDefault(n => (string?)n?["definitionId"] == definition.ToString());
            return hit?["value"]?.ToString();
        }

        return null;
    }

    /// <summary>Sets the provisional alias of an order (fixture: nothing sets it in this release, spec 4.1; superuser, one statement).
    /// R7a disclosed QA edit: every fixture UPDATE of app.work_order bumps row_version (tg_bump_row_version raises 40001 otherwise; R4aQa pattern).</summary>
    public static async Task SetAliasAsync(TestDatabase fx, Guid wo, string alias)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(c, "UPDATE app.work_order SET provisional_alias = @a, row_version = row_version + 1 WHERE id = @w", ("a", alias), ("w", wo));
    }

    /// <summary>Marks an order generated from a PM schedule (fixture, WOM-45: Module B absent). source is an immutable key, so it is left as created.</summary>
    public static async Task SetGeneratedAsync(TestDatabase fx, Guid wo, Guid pmSchedule)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        // Run 4 R2 (disclosed edit): M047 adds the real FK work_order.pm_schedule_id -> pm_schedule (Addendum D3), so the fixture first
        // creates the minimal Draft PM schedule it points at (same org, the order's own type and priority); nothing else changes
        await Sql.ExecAsync(c, """
            INSERT INTO app.pm_schedule (org_id, id, number, name, state, kind, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
            SELECT w.org_id, @p, 'PM-FX' || substr(replace(@p::text, '-', ''), 21, 12), 'Fixture PM ' || @p::text, 'draft', 'maintenance', w.type_id, w.priority_id, 14,
                   'reset_from_completion', w.created_by, w.created_by
            FROM app.work_order w WHERE w.id = @w
            ON CONFLICT DO NOTHING
            """, ("p", pmSchedule), ("w", wo));
        await Sql.ExecAsync(c, "UPDATE app.work_order SET generated = true, pm_schedule_id = @p, planned_work = true, row_version = row_version + 1 WHERE id = @w", ("p", pmSchedule), ("w", wo));
    }

    /// <summary>Sets broke_into_schedule (fixture: the freeze point arrives with Module B).</summary>
    public static async Task SetBrokeInAsync(TestDatabase fx, Guid wo, bool? value)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(c, "UPDATE app.work_order SET broke_into_schedule = @v, row_version = row_version + 1 WHERE id = @w", ("v", value), ("w", wo));
    }

    /// <summary>Sets the due date of an order (superuser; the list sort tests need known dates on any status).</summary>
    public static async Task SetDueAsync(TestDatabase fx, Guid wo, DateOnly? due)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(c, "UPDATE app.work_order SET due_date = @d, row_version = row_version + 1 WHERE id = @w", ("d", due), ("w", wo));
    }

    public static Dictionary<string, object?> CustomValues(params (Guid Definition, object? Value)[] values) =>
        values.ToDictionary(v => v.Definition.ToString(), v => v.Value);

    // ------------------------------------------------------------------------------------------- users

    /// <summary>A baseline-role user limited to <paramref name="sites"/> plus a second baseline role on other sites (POST /users/{id}/role-assignments).</summary>
    public static async Task<R3bQa.U> TwoRoleUserAsync(TestDatabase fx, WoQa.Ctx x, string role, Guid[] roleSites, string otherRole, Guid[] otherSites, string who)
    {
        var u = await R3bQa.UserAsync(fx, x, role, who, roleSites);
        var other = await fx.RoleIdAsync(x.Org, WoQa.Roles(otherRole));
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/users/{u.Id}/role-assignments",
            new { roleId = other, allSites = otherSites.Length == 0, siteIds = otherSites.Length == 0 ? null : otherSites, reason = "R7a QA second role" }));
        return u with { Client = await fx.SessionAsync(x.O.Org.Code, u.Email) };
    }

    /// <summary>A custom role holding exactly <paramref name="permissions"/>, limited to <paramref name="sites"/> (none = all sites).</summary>
    public static async Task<R3bQa.U> PermUserAsync(TestDatabase fx, WoQa.Ctx x, string who, string[] permissions, params Guid[] sites)
    {
        var role = await Rb.CreatedAsync(await x.Admin.PostAsync("/api/v1/roles",
            new { name = $"QA7 {who} {Guid.NewGuid():N}"[..28], description = "R7a QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role");
        var email = $"{who}.{Guid.NewGuid():N}"[..24].ToLowerInvariant() + $"@{x.O.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserWithRoleAsync(x.Org, name, email, WoQa.Id(role), sites.Length == 0 ? null : sites);
        return new R3bQa.U(id, await fx.SessionAsync(x.O.Org.Code, email), name, email);
    }

    // ------------------------------------------------------------------------------------------- saved views and preferences (H4, H5)

    public static JsonArray View(string name, params (string Key, string Value)[] filters)
    {
        var f = new JsonObject();
        foreach (var (k, v) in filters) f[k] = v;
        return [new JsonObject { ["name"] = name, ["filters"] = f }];
    }

    public static Task<HttpResponseMessage> PutPrefAsync(ApiClient c, string key, JsonNode value, long? version) =>
        c.PutAsync($"/api/v1/me/preferences/{key}", new JsonObject { ["value"] = value, ["version"] = version is null ? null : JsonValue.Create(version.Value) });

    public static async Task<JsonObject?> PrefAsync(ApiClient c, string key) =>
        (await R2.OkJsonAsync(await c.GetAsync("/api/v1/me/preferences")))["items"]!.AsArray().Select(n => n!.AsObject()).SingleOrDefault(i => (string?)i["key"] == key);

    /// <summary>
    /// Opens a superuser transaction that inserts a preference row for (user, key) and stays open, so a request writing the same key
    /// blocks on the unique index until <see cref="Blocker.CommitAsync"/> (H5).
    /// </summary>
    public sealed class Blocker : IAsyncDisposable
    {
        private readonly Npgsql.NpgsqlConnection _c;
        private readonly Npgsql.NpgsqlTransaction _tx;

        private Blocker(Npgsql.NpgsqlConnection c, Npgsql.NpgsqlTransaction tx)
        {
            _c = c;
            _tx = tx;
        }

        public static async Task<Blocker> OpenAsync(TestDatabase fx, Guid org, Guid user, string key, string valueJson)
        {
            var c = await fx.OpenAsync(DbRole.Super);
            var tx = await c.BeginTransactionAsync();
            await Sql.ExecAsync(c, """
                INSERT INTO app.person_preference (org_id, id, user_id, pref_key, value, created_by, updated_by)
                VALUES (@o, @id, @u, @k, @v::jsonb, @u, @u)
                """, ("o", org), ("id", Guid.CreateVersion7()), ("u", user), ("k", key), ("v", valueJson));
            return new Blocker(c, tx);
        }

        public Task CommitAsync() => _tx.CommitAsync();

        public async ValueTask DisposeAsync()
        {
            await _tx.DisposeAsync();
            await _c.DisposeAsync();
        }
    }

    /// <summary>Waits until a session is blocked on a lock while writing app.person_preference (at most 15 s).</summary>
    public static async Task<bool> WaitBlockedAsync(TestDatabase fx)
    {
        for (var i = 0; i < 150; i++)
        {
            await using (var c = await fx.OpenAsync(DbRole.Super))
            {
                var n = await Sql.ScalarAsync<long>(c,
                    "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%person_preference%' AND pid <> pg_backend_pid()");
                if (n > 0) return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    public static async Task<long> PrefRowsAsync(TestDatabase fx, Guid user, string key)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.person_preference WHERE user_id = @u AND pref_key = @k", ("u", user), ("k", key));
    }

    // ------------------------------------------------------------------------------------------- bulk (H6)

    public static object BulkBody(string operation, IEnumerable<Guid> ids, object? @params = null, string? clientId = null) =>
        new { operation, ids = ids.ToArray(), @params = @params ?? new { }, clientId = clientId ?? Op() };

    public static Task<HttpResponseMessage> BulkAsync(ApiClient c, string operation, IEnumerable<Guid> ids, object? @params = null, string? clientId = null) =>
        c.PostAsync(Bulk, BulkBody(operation, ids, @params, clientId));

    public static async Task<JsonObject> BulkOkAsync(ApiClient c, string operation, IEnumerable<Guid> ids, object? @params = null, string? clientId = null) =>
        await WoQa.OkAsync(await BulkAsync(c, operation, ids, @params, clientId), "bulk " + operation);

    public static JsonObject[] Results(JsonObject bulk) => bulk["results"] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];

    public static JsonObject ResultOf(JsonObject bulk, Guid id) => Results(bulk).Single(r => (string?)r["id"] == id.ToString());

    public static string Outcome(JsonObject bulk, Guid id) => (string)ResultOf(bulk, id)["outcome"]!;

    public static Guid[] Applied(JsonObject bulk) => [.. Results(bulk).Where(r => (string?)r["outcome"] == "applied").Select(r => Guid.Parse((string)r["id"]!))];

    public static Guid[] RefusedIds(JsonObject bulk) => [.. Results(bulk).Where(r => (string?)r["outcome"] == "refused").Select(r => Guid.Parse((string)r["id"]!))];

    /// <summary>Audit events of an action on the order carrying the bulk operation id in new_value.</summary>
    public static Task<long> BulkAuditAsync(TestDatabase fx, Guid org, string action, Guid wo, string bulkOperationId) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND ({OnOrder}) AND new_value::text LIKE '%' || @b || '%'",
            ("a", action), ("w", wo), ("b", bulkOperationId));

    public static Task<Guid> HoldReasonAsync(TestDatabase fx, Guid org) => R4Assets.ListValueAsync(fx, org, WoQa.ListHold, "parts");

    public static Task<Guid> CancelReasonAsync(TestDatabase fx, Guid org) => R4Assets.ListValueAsync(fx, org, WoQa.ListCancel, "duplicate");

    /// <summary>Priority rank by value id (GET /work-orders/settings/priorities: rank).</summary>
    public static async Task<Dictionary<Guid, int>> RanksAsync(ApiClient admin) =>
        (await R1bQa.PrioritiesAsync(admin)).ToDictionary(p => Guid.Parse((string)p["valueId"]!), p => (int)p["rank"]!);

    // ------------------------------------------------------------------------------------------- export (H9)

    public static Task<HttpResponseMessage> ExportAsync(ApiClient c, params (string Key, object? Value)[] p) => c.GetAsync($"{Export}?{Qs(p)}");

    public static Task<HttpResponseMessage> RequestExportAsync(ApiClient c, params (string Key, object? Value)[] p) => c.GetAsync($"{RequestExport}?{Qs(p)}");

    public sealed record Sheet(byte[] Bytes, string Text, IReadOnlyList<string> Header, IReadOnlyList<IReadOnlyList<string>> Rows)
    {
        public int Col(string headerPart) => Header.ToList().FindIndex(h => h.Contains(headerPart, StringComparison.OrdinalIgnoreCase));

        public IReadOnlyList<string> RowWith(string cellContains) => Rows.Single(r => r.Any(c => c.Contains(cellContains, StringComparison.Ordinal)));
    }

    /// <summary>A 200 text/csv answer as a sheet (BOM checked by the caller through Bytes).</summary>
    public static async Task<Sheet> SheetAsync(HttpResponseMessage res, string what)
    {
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200, got {(int)res.StatusCode}: {Encoding.UTF8.GetString(bytes)}");
        Assert.True(res.Content.Headers.ContentType?.MediaType == "text/csv", $"{what}: text/csv, got {res.Content.Headers.ContentType}");
        var doc = Wrenchwell.Modules.Imports.Csv.Parse(bytes);
        return new Sheet(bytes, Encoding.UTF8.GetString(bytes), doc.Header, [.. doc.Rows.Select(r => r.Cells)]);
    }

    public static bool HasBom(byte[] b) => b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;

    public static Task<long> OrgAuditAsync(TestDatabase fx, Guid org, string action) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    public static Task<string> LastOrgAuditTextAsync(TestDatabase fx, Guid org, string action) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') FROM audit.audit_event WHERE action = @a ORDER BY seq DESC LIMIT 1",
            ("a", action)));

    // ------------------------------------------------------------------------------------------- print and QR (H10, H11)

    public static Task<HttpResponseMessage> PrintedAsync(ApiClient c, Guid wo) => c.PostAsync($"{B}/{wo}/printed", new { });

    public static Task<HttpResponseMessage> ByCodeAsync(ApiClient c, string code) => c.GetAsync($"{B}/by-code/{Uri.EscapeDataString(code)}");

    public static async Task<string> QrCodeAsync(ApiClient c, Guid wo) => (string)(await WoQa.ViewAsync(c, wo))["qrCode"]!;

    // ------------------------------------------------------------------------------------------- seams (H12)

    public static async Task<HttpResponseMessage> BrokeInAsync(ApiClient c, Guid wo, bool? value, string? reason, ApiClient? rvFrom = null) =>
        await c.PostAsync($"{B}/{wo}/broke-in", new { value, reason, rowVersion = await R3bQa.RvAsync(rvFrom ?? c, wo) });

    // ------------------------------------------------------------------------------------------- import (H14)

    public sealed record ImportRow(string LegacyNumber, string Title, string Description, string Assets, string Type, string Priority,
        string FinalStatus = "closed", string RequestedAt = "2025-03-01", string CompletedAt = "2025-03-02", string ClosedAt = "2025-03-03",
        string TotalCost = "125.50", string Location = "")
    {
        public string Line => string.Join(",", new[] { LegacyNumber, Title, Description, Assets, Location, Type, Priority, FinalStatus, RequestedAt, CompletedAt, ClosedAt, TotalCost }
            .Select(Wrenchwell.Modules.Imports.Csv.Quote));
    }

    public static string ImportCsv(IEnumerable<ImportRow> rows) => ImportHeader + "\n" + string.Join("\n", rows.Select(r => r.Line)) + "\n";

    public static Task<HttpResponseMessage> UploadAsync(ApiClient c, string csv, string fileName = "history.csv") =>
        R5Imports.UploadAsync(c, ImportKind, csv, fileName);

    public static async Task<string> ShortCodeAsync(ApiClient c, Guid asset) => (string)(await R4Assets.DetailAsync(c, asset))["shortCode"]!;

    public static Task<long> LegacyAsync(TestDatabase fx, Guid org, string legacyPrefix) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order WHERE legacy_number LIKE @p || '%'", ("p", legacyPrefix));

    public static Task<Guid> LegacyIdAsync(TestDatabase fx, Guid org, string legacy) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.work_order WHERE legacy_number = @l", ("l", legacy)));

    // ------------------------------------------------------------------------------------------- parts (H13)

    public static Task<string> PartStatesAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(description || '=' || state, ',' ORDER BY description), '') FROM app.work_order_part_line WHERE work_order_id = @w", ("w", wo)));

    // ------------------------------------------------------------------------------------------- audit (H15)

    private const string OnOrder = """
        entity_id = @w
        OR entity_id IN (SELECT id FROM app.work_order_part_line WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.work_order_clock WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.work_order_assignment WHERE work_order_id = @w)
        """;

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND ({OnOrder})", ("a", action), ("w", wo));

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"""
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action = @a AND ({OnOrder})
            """, ("a", action), ("w", wo)));

    public static Task<string> OrderColumnAsync(TestDatabase fx, Guid org, Guid wo, string column) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT coalesce({column}::text, '') FROM app.work_order WHERE id = @w", ("w", wo)));

    public static async Task<string> BodyAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    public static string Role(string code) => WoQa.Roles(code);

    public static string Admin => BaselineRoles.Administrator;
}
