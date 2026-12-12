using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R1a QA helpers (parts, storerooms, ledger, negative stock, scan/labels, BOM criticality; INV-01, 06-12, CO-R5-1). The Inventory module
/// did NOT exist when these tests were written: routes are JSON over HTTP (dictionaries in, JsonNode out), tables are SQL text, audit names
/// are strings. Synthetic data only. The contract is Runs/Run5/work/dev_scratch/r1_design.md (binding) plus the coordinator's ruling of
/// 2026-11-07 on settings (draft + second-person approval). QA assumptions where the contract names no JSON field (each lives here once):
/// Q1. Views are camelCase and carry "id"; a part view has partNumber, description, baseUnitId, status (active|retired), shortCode,
///     criticality (effective), criticalityDerived, rowVersion and (only with work_orders.view_costs) averageUnitCostUsd.
/// Q2. A location view has id, kind (storeroom|bin), siteId, parentId, code, status (active|closed), isDefault and (bins) shortCode.
///     GET /inventory/locations answers a bare array or {items}/{rows}.
/// Q3. A stock post answers 201 {transaction:{id,...}, balance}; balance is read from the database (app.stock_balance), not the body.
/// Q4. The reason code of adjust/scrap/reverse is a value of the organization's baseline configuration list with owning_area 'inventory'
///     and kind 'reason' (seeded by baseline-config.json); the first by code is used.
/// Q5. Settings (coordinator ruling): PUT /inventory/settings -> 202 {draftId, status:"draft"}; POST /inventory/settings/drafts/{id}/approve
///     by a different administrator -> 200; the drafter -> 403.
/// Q6. Refusals carry a top-level "code" (Problems.WriteAsync); 409 insufficient_stock carries binOnHand and otherBins at the top level.
/// Q7. Every stock post (receive, adjust, scrap, reverse) sends X-Client-Operation-Id (a fresh one unless the test fixes it).
/// </summary>
public static partial class Inv
{
    public const string Api = "/api/v1";
    public const string Parts = Api + "/parts";
    public const string Units = Api + "/inventory/units";
    public const string Locations = Api + "/inventory/locations";
    public const string Stock = Api + "/inventory/stock";
    public const string Transactions = Api + "/inventory/transactions";
    public const string Settings = Api + "/inventory/settings";
    public const string Scan = Api + "/inventory/scan/resolve";
    public const string Labels = Api + "/inventory/labels";
    public const string OverrideReport = Api + "/inventory/reports/negative-overrides";
    public const string OpHeader = "X-Client-Operation-Id";

    // ------------------------------------------------------------------------------------------- audit names (contract 6 + ruling)

    public const string PartCreated = "inventory.part.created";
    public const string PartUpdated = "inventory.part.updated";
    public const string PartRetired = "inventory.part.retired";
    public const string PartReactivated = "inventory.part.reactivated";
    public const string CriticalityOverridden = "inventory.part.criticality_overridden";
    public const string ConversionAdded = "inventory.conversion.added";
    public const string LocationCreated = "inventory.location.created";
    public const string LocationClosed = "inventory.location.closed";
    public const string Received = "inventory.stock.received";
    public const string Adjusted = "inventory.stock.adjusted";
    public const string Scrapped = "inventory.stock.scrapped";
    public const string Reversed = "inventory.stock.reversed";
    public const string Override = "inventory.stock.override";
    public const string ExportCreated = "inventory.export.created";
    public const string SettingsDrafted = "inventory.settings.drafted";
    public const string SettingsApproved = "inventory.settings.approved";

    // ------------------------------------------------------------------------------------------- context

    public sealed record U(Guid Id, ApiClient Client, string Name, string Email);

    /// <summary>One organization for a test class: sites A (seeded Main Plant) and B, two administrators, three own units (each, lb, case).</summary>
    public sealed class Ctx
    {
        private readonly Dictionary<string, U> _users = [];
        private readonly SemaphoreSlim _gate = new(1, 1);

        public required ApprovalOrg O { get; init; }
        public required Guid SiteA { get; init; }
        public required Guid SiteB { get; init; }
        public required ApiClient Admin { get; init; }
        public required ApiClient Admin2 { get; init; }
        public required Guid Each { get; init; }
        public required Guid Lb { get; init; }
        public required Guid Case { get; init; }

        public Guid Org => O.Org.OrgId;
        public string Code => O.Org.Code;

        /// <summary>A user of a baseline role (cached by key), limited to <paramref name="sites"/> (none = all sites).</summary>
        public async Task<U> UserAsync(TestDatabase fx, string key, string role, params Guid[] sites)
        {
            await _gate.WaitAsync();
            try
            {
                if (_users.TryGetValue(key, out var u)) return u;
                var email = $"{key}.{Guid.NewGuid():N}"[..20].ToLowerInvariant() + $"@{Code}.test";
                var name = $"{key} {Guid.NewGuid().ToString("N")[..4]}";
                var id = await fx.CreateUserAsync(Org, name, email, role, sites.Length == 0 ? null : sites);
                u = new U(id, await fx.SessionAsync(Code, email), name, email);
                _users[key] = u;
                return u;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>A user with a custom role holding exactly <paramref name="permissions"/> (all sites), cached by key.</summary>
        public async Task<U> RoleUserAsync(TestDatabase fx, string key, params string[] permissions)
        {
            await _gate.WaitAsync();
            try
            {
                if (_users.TryGetValue(key, out var u)) return u;
                var res = await Admin.PostAsync($"{Api}/roles",
                    new { name = $"QA R5 {key} {Guid.NewGuid():N}"[..28], description = "R5 QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null });
                var role = await OkAsync(res, "create role");
                var email = $"{key}.{Guid.NewGuid():N}"[..20].ToLowerInvariant() + $"@{Code}.test";
                var name = $"{key} {Guid.NewGuid().ToString("N")[..4]}";
                var id = await fx.CreateUserWithRoleAsync(Org, name, email, Id(role));
                u = new U(id, await fx.SessionAsync(Code, email), name, email);
                _users[key] = u;
                return u;
            }
            finally
            {
                _gate.Release();
            }
        }

        public Task<U> StoreroomAAsync(TestDatabase fx) => UserAsync(fx, "storeroom", BaselineRoles.Storeroom, SiteA);
        public Task<U> SupervisorAsync(TestDatabase fx) => UserAsync(fx, "supervisor", BaselineRoles.Supervisor);
        public Task<U> TechnicianAsync(TestDatabase fx) => UserAsync(fx, "technician", BaselineRoles.Technician);
        public Task<U> AuditorAsync(TestDatabase fx) => UserAsync(fx, "auditor", BaselineRoles.Auditor);
        public Task<U> PlannerAsync(TestDatabase fx) => UserAsync(fx, "planner", BaselineRoles.Planner);
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Ctx> Ctxs = [];

    public static async Task<Ctx> CtxAsync(TestDatabase fx, string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Ctxs.TryGetValue(key, out var hit)) return hit;
            var o = await R2.OrgAsync(fx, "r5-" + key);
            var siteB = await fx.CreateSiteAsync(o.Org.OrgId, "North Depot", "ND");
            var admin = await fx.AdminAsync(o);
            var admin2 = await fx.Admin2Async(o);
            var each = await UnitAsync(admin, "Each (QA)", "count", 0);
            var lb = await UnitAsync(admin, "Pound (QA)", "weight", 4);
            var cs = await UnitAsync(admin, "Case (QA)", "count", 0);
            var c = new Ctx { O = o, SiteA = o.Org.SiteId, SiteB = siteB, Admin = admin, Admin2 = admin2, Each = each, Lb = lb, Case = cs };
            Ctxs[key] = c;
            return c;
        }
        finally
        {
            Gate.Release();
        }
    }

    // ------------------------------------------------------------------------------------------- answers

    public static Guid Id(JsonNode? o) => Guid.Parse((string)o!["id"]!);

    public static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";

    public static async Task<JsonObject> OkAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{what}: expected 2xx, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject) ?? [];
    }

    public static async Task<JsonObject> StatusAsync(HttpResponseMessage res, HttpStatusCode expected, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == expected, $"{what}: expected {(int)expected}, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject) ?? [];
    }

    /// <summary>A refusal with <paramref name="status"/> and top-level code <paramref name="code"/>; returns the body.</summary>
    public static async Task<JsonObject> RefusedAsync(HttpResponseMessage res, int status, string code, string what)
    {
        var body = await StatusAsync(res, (HttpStatusCode)status, what);
        Assert.True((string?)body["code"] == code, $"{what}: expected code {code}: {body.ToJsonString()}");
        return body;
    }

    /// <summary>A 404 body without its trace id, to compare "missing" and "other organization / out of site" answers.</summary>
    public static async Task<string> NotFoundBodyAsync(HttpResponseMessage res, string what)
    {
        var body = await StatusAsync(res, HttpStatusCode.NotFound, what);
        body.Remove("traceId");
        return body.ToJsonString();
    }

    public static JsonObject[] Items(JsonNode? node) => node switch
    {
        JsonArray a => [.. a.OfType<JsonObject>()],
        JsonObject o when o["items"] is JsonArray a => [.. a.OfType<JsonObject>()],
        JsonObject o when o["rows"] is JsonArray a => [.. a.OfType<JsonObject>()],
        _ => [],
    };

    public static async Task<JsonObject[]> ListAsync(ApiClient c, string path)
    {
        var res = await c.GetAsync(path);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET {path}: expected 200, got {(int)res.StatusCode}: {text}");
        return Items(JsonNode.Parse(text));
    }

    public static decimal? Num(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : null;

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

    // ------------------------------------------------------------------------------------------- units, parts

    public static async Task<Guid> UnitAsync(ApiClient admin, string name, string kind, int scale)
    {
        var code = "Q" + Guid.NewGuid().ToString("N")[..7].ToUpperInvariant();
        return Id(await OkAsync(await admin.PostAsync(Units, new { code, name, kind, scale }), "create unit"));
    }

    public static Dictionary<string, object?> PartBody(Guid baseUnit, string? number = null, string description = "Deep groove ball bearing 6204 (synthetic)",
        bool hazardous = false, int? shelfLifeDays = null) => new()
    {
        ["partNumber"] = number ?? Unique("BRG"),
        ["description"] = description,
        ["manufacturer"] = "QA Bearings Co",
        ["manufacturerPartNumber"] = "QA-6204-2RS",
        ["categoryId"] = null,
        ["baseUnitId"] = baseUnit,
        ["hazardous"] = hazardous,
        ["shelfLifeDays"] = shelfLifeDays,
        ["countTier"] = null,
    };

    public static Task<HttpResponseMessage> CreatePartAsync(ApiClient c, Dictionary<string, object?> body) => c.PostAsync(Parts, body);

    public static async Task<JsonObject> PartOkAsync(ApiClient c, Dictionary<string, object?> body) =>
        await StatusAsync(await CreatePartAsync(c, body), HttpStatusCode.Created, "create part");

    public static async Task<Guid> PartAsync(Ctx x, Guid? unit = null, string? number = null) => Id(await PartOkAsync(x.Admin, PartBody(unit ?? x.Each, number)));

    public static async Task<JsonObject> GetPartAsync(ApiClient c, Guid id) => await StatusAsync(await c.GetAsync($"{Parts}/{id}"), HttpStatusCode.OK, "GET part");

    /// <summary>PUT /parts/{id} with the current view's fields, changed by <paramref name="change"/>, and its row version.</summary>
    public static async Task<HttpResponseMessage> EditPartAsync(ApiClient c, Guid id, Action<Dictionary<string, object?>> change)
    {
        var v = await GetPartAsync(c, id);
        var body = new Dictionary<string, object?>
        {
            ["partNumber"] = (string?)v["partNumber"],
            ["description"] = (string?)v["description"],
            ["manufacturer"] = (string?)v["manufacturer"],
            ["manufacturerPartNumber"] = (string?)v["manufacturerPartNumber"],
            ["categoryId"] = (string?)v["categoryId"],
            ["baseUnitId"] = (string?)v["baseUnitId"],
            ["hazardous"] = (bool?)v["hazardous"] ?? false,
            ["shelfLifeDays"] = (int?)v["shelfLifeDays"],
            ["countTier"] = (string?)v["countTier"],
            ["rowVersion"] = (int?)v["rowVersion"] ?? 1,
        };
        change(body);
        return await c.PutAsync($"{Parts}/{id}", body);
    }

    public static Task<HttpResponseMessage> TransitionAsync(ApiClient c, Guid part, string transition, string? reason = "No longer stocked (QA)") =>
        c.PostAsync($"{Parts}/{part}/transition", new { transition, reason });

    public static Task<HttpResponseMessage> ConversionAsync(ApiClient c, Guid part, Guid unit, decimal factor, bool forPurchase = true, bool forIssue = true) =>
        c.PostAsync($"{Parts}/{part}/conversions", new { unitId = unit, factorToBase = factor, forPurchase, forIssue });

    // ------------------------------------------------------------------------------------------- locations

    public static Task<HttpResponseMessage> CreateStoreroomAsync(ApiClient c, Guid site, string? code = null, string name = "Main store (QA)") =>
        c.PostAsync(Locations, new { kind = "storeroom", siteId = site, parentId = (Guid?)null, code = code ?? Unique("ST"), name, description = (string?)null });

    public static Task<HttpResponseMessage> CreateBinAsync(ApiClient c, Guid storeroom, string? code = null) =>
        c.PostAsync(Locations, new { kind = "bin", siteId = (Guid?)null, parentId = storeroom, code = code ?? Unique("B"), name = (string?)null, description = (string?)null });

    /// <summary>A storeroom at <paramref name="site"/> and its auto-created MAIN bin (read from the database: kind bin, parent the storeroom, code MAIN).</summary>
    public static async Task<(Guid Storeroom, Guid Main)> StoreroomAsync(TestDatabase fx, Ctx x, Guid site, ApiClient? as_ = null)
    {
        var room = Id(await StatusAsync(await CreateStoreroomAsync(as_ ?? x.Admin, site), HttpStatusCode.Created, "create storeroom"));
        var main = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM app.stock_location WHERE kind = 'bin' AND parent_id = @p AND code_key = 'main' AND status = 'active'", ("p", room)));
        Assert.NotEqual(Guid.Empty, main);
        return (room, main);
    }

    public static async Task<Guid> BinAsync(Ctx x, Guid storeroom, string? code = null, ApiClient? as_ = null) =>
        Id(await StatusAsync(await CreateBinAsync(as_ ?? x.Admin, storeroom, code), HttpStatusCode.Created, "create bin"));

    public static Task<HttpResponseMessage> CloseAsync(ApiClient c, Guid location, string reason = "Bin decommissioned (QA)") =>
        c.PostAsync($"{Locations}/{location}/close", new { reason });

    // ------------------------------------------------------------------------------------------- stock posts (Q3, Q4, Q7)

    /// <summary>POST with X-Client-Operation-Id (a fresh id unless given; null with <paramref name="noOp"/> sends none). The header is removed afterwards.</summary>
    public static Task<HttpResponseMessage> OpPostAsync(ApiClient c, string path, object body, string? op = null, bool noOp = false) =>
        noOp ? c.PostAsync(path, body) : c.PostAsync(path, body, new Dictionary<string, string> { [OpHeader] = op ?? Guid.NewGuid().ToString() }); // R6 (REF53_AC8): per request

    public static async Task<Guid?> ReasonAsync(TestDatabase fx, Guid org) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid?>(c, """
            SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.owning_area = 'inventory' AND l.kind = 'reason' ORDER BY l.name_normalized, v.code LIMIT 1
            """));

    public static Dictionary<string, object?> ReceiveBody(Guid part, Guid bin, decimal quantity, Guid unit, decimal? unitCostUsd = null, string? reasonText = "Found stock (QA)",
        Guid? reasonCodeId = null) => new()
    {
        ["partId"] = part, ["binId"] = bin, ["quantity"] = quantity, ["unitId"] = unit, ["unitCostUsd"] = unitCostUsd, ["expiresOn"] = null,
        ["reasonCodeId"] = reasonCodeId, ["reasonText"] = reasonText,
    };

    public static Dictionary<string, object?> AdjustBody(Guid part, Guid bin, decimal quantity, Guid unit, Guid? reasonCodeId, string? reasonText = "Cycle count correction (QA)",
        string? overrideReason = null, bool withOverride = false) => new()
    {
        ["partId"] = part, ["binId"] = bin, ["quantity"] = quantity, ["unitId"] = unit, ["reasonCodeId"] = reasonCodeId, ["reasonText"] = reasonText,
        ["override"] = withOverride ? new Dictionary<string, object?> { ["reason"] = overrideReason } : null,
    };

    public static Task<HttpResponseMessage> ReceiveAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => OpPostAsync(c, $"{Stock}/receive", body, op);

    public static Task<HttpResponseMessage> AdjustAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => OpPostAsync(c, $"{Stock}/adjust", body, op);

    public static Task<HttpResponseMessage> ScrapAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => OpPostAsync(c, $"{Stock}/scrap", body, op);

    public static Task<HttpResponseMessage> ReverseAsync(ApiClient c, Guid transaction, Guid? reasonCodeId, string? reasonText = "Wrong receipt (QA)", string? op = null) =>
        OpPostAsync(c, $"{Transactions}/{transaction}/reverse", new Dictionary<string, object?> { ["reasonCodeId"] = reasonCodeId, ["reasonText"] = reasonText }, op);

    /// <summary>A 201 receive; returns the transaction id.</summary>
    public static async Task<Guid> ReceiveOkAsync(ApiClient c, Guid part, Guid bin, decimal quantity, Guid unit, decimal? unitCostUsd = null)
    {
        var body = await StatusAsync(await ReceiveAsync(c, ReceiveBody(part, bin, quantity, unit, unitCostUsd)), HttpStatusCode.Created, "receive");
        return TxId(body);
    }

    public static Guid TxId(JsonObject postBody) => Id(postBody["transaction"] ?? postBody);

    // ------------------------------------------------------------------------------------------- settings (Q5)

    /// <summary>allow_negative_stock = <paramref name="allow"/> in force: drafted by the first administrator, approved by the second.</summary>
    public static async Task SetNegativeStockAsync(Ctx x, bool allow)
    {
        var draft = await StatusAsync(await x.Admin.PutAsync(Settings, new { allowNegativeStock = allow, reason = "Emergency repairs need it (QA)" }), HttpStatusCode.Accepted, "draft settings");
        var draftId = Guid.Parse((string)draft["draftId"]!);
        await OkAsync(await x.Admin2.PostAsync($"{Settings}/drafts/{draftId}/approve", new { }), "approve settings draft");
    }

    // ------------------------------------------------------------------------------------------- database reads (ww_app in the org's scope)

    public static Task<decimal> OnHandAsync(TestDatabase fx, Guid org, Guid part, Guid bin) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<decimal>(c, "SELECT coalesce(sum(on_hand), 0) FROM app.stock_balance WHERE part_id = @p AND bin_id = @b", ("p", part), ("b", bin)));

    public static Task<string> OnHandTextAsync(TestDatabase fx, Guid org, Guid part, Guid bin) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT on_hand::text FROM app.stock_balance WHERE part_id = @p AND bin_id = @b", ("p", part), ("b", bin)));

    public static Task<long> LedgerRowsAsync(TestDatabase fx, Guid org, Guid part, string? kind = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.stock_transaction WHERE part_id = @p AND (@k::text IS NULL OR kind = @k::text)", ("p", part), ("k", kind));

    public static Task<long> MaxSeqAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT coalesce(max(seq), 0) FROM audit.audit_event");

    public static Task<long> AuditSinceAsync(TestDatabase fx, Guid org, string action, long seq) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND seq > @s", ("a", action), ("s", seq));

    public static Task<string> AuditTextSinceAsync(TestDatabase fx, Guid org, string action, long seq) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action = @a AND seq > @s
            """, ("a", action), ("s", seq)));

    public static Task<string> PartStatusAsync(TestDatabase fx, Guid org, Guid part) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.part WHERE id = @p", ("p", part)));

    public static bool IsUuidV7(Guid g) => g.ToString()[14] == '7';
}
