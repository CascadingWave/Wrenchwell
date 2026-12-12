using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R1a (work order core: WOM-02, 03, 04, 05, 08, 41, 42) helpers shared by the Run3 integration classes.
/// Contract: Runs/Run3/work/dev_scratch/briefs/R1a_contract.md (routes, JSON names, codes, event names) and
/// FunctionalSpec_Wrenchwell_WorkOrders_v1 sections 2, 4, 5, 6.1, 8.
/// Everything new is reached through HTTP or SQL text, so this project compiles before the Work module exists and the
/// tests fail at run time (red). Data setup: organizations, sites, classes and assets through the existing helpers
/// (R2.OrgAsync, StructureAsync, the assets API); work orders, transitions and settings only through the new API.
/// Seeded ids (list values) are read by list name and code, the way the custody tests read the Out-of-service reasons.
/// </summary>
public static class WoQa
{
    public const string Base = "/api/v1/work-orders";

    public const string ListType = "Work order type";
    public const string ListPriority = "Work order priority";
    public const string ListHold = "Hold reason";
    public const string ListCancel = "Cancel reason";
    public const string ListDecline = "Decline reason";

    public static readonly TimeSpan Slack = TimeSpan.FromMinutes(2);

    public static string Tag(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..14].ToUpperInvariant();

    /// <summary>
    /// One organization (cached per key) with structure (Room 1, Room 2 at Main Plant; Second Depot with Garage), its
    /// administrator, a plain asset and a safety-critical asset in Room 1, and the seeded type and priority value ids.
    /// </summary>
    public sealed record Ctx(ApprovalOrg O, R4Assets.Structure S, ApiClient Admin, Guid PlainAsset, Guid SafetyAsset, Guid Site2Asset,
        Guid TypeRoutinePm, Guid TypeCorrective, Guid TypeInspection, Guid TypeProject, Guid TypeSafety, Guid PrioEmergency, Guid PrioUrgent, Guid PrioRoutine, Guid PrioLow)
    {
        public Guid Org => O.Org.OrgId;
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Ctx> Cache = [];

    public static async Task<Ctx> SetupAsync(TestDatabase fx, string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
            var o = await R2.OrgAsync(fx, key);
            var suffix = " " + Guid.NewGuid().ToString("N")[..4];
            var s = await fx.StructureAsync(o, suffix);
            var admin = await fx.AdminAsync(o);
            var plain = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Transfer pump 2", Tag("P")));
            var safety = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Boiler feed pump", Tag("S"), safety: true));
            var site2 = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Site2Room, "Depot compressor", Tag("D")));
            var org = o.Org.OrgId;
            var ctx = new Ctx(o, s, admin, plain, safety, site2,
                await fx.R4ListValueAsync(org, ListType, "routine_pm"), await fx.R4ListValueAsync(org, ListType, "corrective"),
                await fx.R4ListValueAsync(org, ListType, "inspection"), await fx.R4ListValueAsync(org, ListType, "project"),
                await fx.R4ListValueAsync(org, ListType, "safety_critical"),
                await fx.R4ListValueAsync(org, ListPriority, "emergency"), await fx.R4ListValueAsync(org, ListPriority, "urgent"),
                await fx.R4ListValueAsync(org, ListPriority, "routine"), await fx.R4ListValueAsync(org, ListPriority, "low"));
            Cache[key] = ctx;
            return ctx;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static Task<Guid> R4ListValueAsync(this TestDatabase fx, Guid org, string list, string code) => R4Assets.ListValueAsync(fx, org, list, code);

    /// <summary>A user of a baseline role (optionally limited to sites) with a signed-in client.</summary>
    public static async Task<(Guid Id, ApiClient Client, string Name)> WoUserAsync(this TestDatabase fx, ApprovalOrg o, string role, string who, params Guid[] sites)
    {
        var email = $"{who}.{Guid.NewGuid():N}"[..24] + $"@{o.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserAsync(o.Org.OrgId, name, email, role, sites.Length == 0 ? null : sites);
        return (id, await fx.SessionAsync(o.Org.Code, email), name);
    }

    // ------------------------------------------------------------------------------------------- bodies

    /// <summary>POST /work-orders body (contract section 4). Omitted optionals are sent as null.</summary>
    public static Dictionary<string, object?> NewWo(Ctx x, string? title = "Replace seal on transfer pump 2", Guid? type = null, Guid? priority = null,
        Guid? location = null, Guid[]? assets = null, Guid? id = null, string? description = null, decimal? estimatedCost = null, decimal? estimatedHours = null,
        DateOnly? dueDate = null) => new()
    {
        ["id"] = id,
        ["title"] = title,
        ["description"] = description,
        ["typeId"] = type ?? x.TypeCorrective,
        ["priorityId"] = priority ?? x.PrioRoutine,
        ["locationId"] = location ?? x.S.Room1,
        ["assetIds"] = assets ?? [x.PlainAsset],
        ["dueDate"] = dueDate,
        ["estimatedHours"] = estimatedHours,
        ["estimatedCost"] = estimatedCost,
        ["contactUserId"] = null,
        ["plannedWork"] = null,
        ["occurredAt"] = null,
        ["lateReason"] = null,
    };

    public static object Transition(string transition, int rowVersion, Guid? reasonId = null, string? reasonText = null, DateTimeOffset? occurredAt = null,
        string? lateReason = null, DateTimeOffset? scheduledStart = null) =>
        new { transition, rowVersion, reasonId, reasonText, occurredAt, lateReason, scheduledStart };

    // ------------------------------------------------------------------------------------------- calls

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, object body) => c.PostAsync(Base, body);

    public static async Task<JsonObject> CreateOkAsync(ApiClient c, object body)
    {
        var res = await c.PostAsync(Base, body);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"create work order: expected 201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static Task<HttpResponseMessage> GetAsync(ApiClient c, Guid id) => c.GetAsync($"{Base}/{id}");

    public static async Task<JsonObject> ViewAsync(ApiClient c, Guid id) => await OkAsync(await c.GetAsync($"{Base}/{id}"), "GET work order");

    public static Task<HttpResponseMessage> PatchAsync(ApiClient c, Guid id, object body) => c.SendAsync(HttpMethod.Patch, $"{Base}/{id}", body);

    public static Task<HttpResponseMessage> MoveAsync(ApiClient c, Guid id, object body) => c.PostAsync($"{Base}/{id}/transitions", body);

    public static async Task<JsonObject> MoveOkAsync(ApiClient c, Guid id, object body, string what) => await OkAsync(await MoveAsync(c, id, body), what);

    /// <summary>Takes one transition with the order's current row version; returns the view.</summary>
    public static async Task<JsonObject> StepAsync(ApiClient c, Guid id, string transition, Guid? reasonId = null, string? reasonText = null,
        DateTimeOffset? occurredAt = null, string? lateReason = null, DateTimeOffset? scheduledStart = null)
    {
        var rv = Rv(await ViewAsync(c, id));
        if (transition == "schedule") scheduledStart ??= DateTimeOffset.UtcNow.AddDays(1);
        return await MoveOkAsync(c, id, Transition(transition, rv, reasonId, reasonText, occurredAt, lateReason, scheduledStart), transition);
    }

    /// <summary>Creates a work order as the administrator and drives it to a status along the matrix (draft, approved, planned, scheduled, in_progress, on_hold, completed, cancelled).</summary>
    public static async Task<(Guid Id, JsonObject View)> OrderInAsync(TestDatabase fx, Ctx x, string status, Dictionary<string, object?>? body = null, ApiClient? as_ = null)
    {
        var c = as_ ?? x.Admin;
        var view = await CreateOkAsync(c, body ?? NewWo(x, type: x.TypeRoutinePm));
        var id = Id(view);
        string[] path = status switch
        {
            "draft" => [],
            "approved" => ["approve"],
            "planned" => ["approve", "plan"],
            "scheduled" => ["approve", "schedule"],
            "in_progress" => ["approve", "start"],
            "on_hold" => ["approve", "start", "hold"],
            "completed" => ["approve", "start", "complete"],
            "cancelled" => ["cancel"],
            _ => throw new ArgumentOutOfRangeException(nameof(status)),
        };
        foreach (var t in path)
        {
            Guid? reason = t switch
            {
                "hold" => await fx.R4ListValueAsync(x.Org, ListHold, "parts"),
                "cancel" => await fx.R4ListValueAsync(x.Org, ListCancel, "duplicate"),
                _ => null,
            };
            // R6a F103 (disclosed edit): completion goes through POST /closeout (the transition answers 409 use_closeout)
            if (t == "complete")
            {
                await OkAsync(await R6aQa.CompleteViaCloseoutAsync(c, id), "complete (closeout)");
                view = await ViewAsync(c, id);
                continue;
            }

            view = await StepAsync(c, id, t, reasonId: reason);
        }

        Assert.Equal(status, (string?)view["status"]);
        return (id, view);
    }

    // ------------------------------------------------------------------------------------------- responses

    public static async Task<JsonObject> OkAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static async Task<JsonArray> OkArrayAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200, got {(int)res.StatusCode}: {text}");
        return JsonNode.Parse(text)!.AsArray();
    }

    /// <summary>A refusal with the given status and (when given) the stable top-level "code" of the problem body.</summary>
    public static async Task<JsonObject?> RefusedAsync(HttpResponseMessage res, HttpStatusCode status, string? code, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == status, $"{what}: expected {(int)status} {code}, got {(int)res.StatusCode}: {text}");
        var json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
        if (code is not null) Assert.True((string?)json?["code"] == code, $"{what}: expected code {code}: {text}");
        return json;
    }

    /// <summary>422 with a field error on <paramref name="field"/> (the existing ValidationException "errors" shape).</summary>
    public static async Task FieldErrorAsync(HttpResponseMessage res, string field, string what)
    {
        var json = await RefusedAsync(res, (HttpStatusCode)422, null, what);
        Assert.True(json?["errors"]?[field] is not null, $"{what}: expected a field error on {field}: {json?.ToJsonString()}");
    }

    public static Guid Id(JsonObject o) => Guid.Parse((string)o["id"]!);

    public static int Rv(JsonObject o) => (int)o["rowVersion"]!;

    public static string[] Allowed(JsonObject view) => view["allowedTransitions"]?.AsArray().Select(n => (string)n!).ToArray() ?? [];

    // ------------------------------------------------------------------------------------------- database reads (as ww_app in the org's scope)

    public static Task<long> AuditAsync(this TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", entity));

    /// <summary>All audit events on an entity whose action starts with workorders. (any change).</summary>
    public static Task<long> WoAuditTotalAsync(this TestDatabase fx, Guid org, Guid entity) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'workorders.%' AND entity_id = @e", ("e", entity));

    /// <summary>old_value and new_value of the latest audit event of an action on an entity, as one text (value checks without fixing key names).</summary>
    public static Task<string> AuditTextAsync(this TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') FROM audit.audit_event WHERE action = @a AND entity_id = @e ORDER BY seq DESC LIMIT 1",
            ("a", action), ("e", entity)));

    public static Task<long> StatusEventsAsync(this TestDatabase fx, Guid org, Guid wo, string? transition = null) =>
        transition is null
            ? fx.CountAsync(org, "SELECT count(*) FROM app.work_order_status_event WHERE work_order_id = @w", ("w", wo))
            : fx.CountAsync(org, "SELECT count(*) FROM app.work_order_status_event WHERE work_order_id = @w AND transition = @t", ("w", wo), ("t", transition));

    public static Task<long> OrdersAsync(this TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.work_order");

    public static Task<string> DbStatusAsync(this TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order WHERE id = @w", ("w", wo)));

    /// <summary>The latest status event's fields of one transition as "occurred_at|recorded_at|late_entry|late_reason|reason_id|reason_text" (UTC ISO).</summary>
    public static async Task<(DateTimeOffset Occurred, DateTimeOffset Recorded, bool Late, string? LateReason, Guid? ReasonId, string? ReasonText)> LastEventAsync(
        this TestDatabase fx, Guid org, Guid wo, string transition)
    {
        var row = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT to_char(occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"') || '|' || to_char(recorded_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"')
                   || '|' || late_entry::text || '|' || coalesce(late_reason, '') || '|' || coalesce(reason_id::text, '') || '|' || coalesce(reason_text, '')
            FROM app.work_order_status_event WHERE work_order_id = @w AND transition = @t ORDER BY recorded_at DESC, id DESC LIMIT 1
            """, ("w", wo), ("t", transition)));
        var p = row.Split('|');
        return (DateTimeOffset.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture),
            p[2] == "true", p[3].Length == 0 ? null : p[3], p[4].Length == 0 ? null : Guid.Parse(p[4]), p[5].Length == 0 ? null : p[5]);
    }

    /// <summary>Settings reasons of a kind through the API (GET /work-orders/settings/reasons?kind=).</summary>
    public static async Task<JsonObject[]> ReasonsAsync(ApiClient c, string kind) =>
        [.. (await OkArrayAsync(await c.GetAsync($"{Base}/settings/reasons?kind={kind}"), $"reasons {kind}")).Select(n => n!.AsObject())];

    public static async Task<JsonObject[]> TypesAsync(ApiClient c) =>
        [.. (await OkArrayAsync(await c.GetAsync($"{Base}/settings/types"), "types")).Select(n => n!.AsObject())];

    public static async Task<JsonObject[]> StatusesAsync(ApiClient c) =>
        [.. (await OkArrayAsync(await c.GetAsync($"{Base}/settings/statuses"), "statuses")).Select(n => n!.AsObject())];

    /// <summary>PUT the type setting of a seeded type with only the given changes (the rest copied from GET).</summary>
    public static async Task<JsonObject> SetTypeAsync(ApiClient admin, Guid valueId, string? closeoutLevel = null, bool? approvalRequired = null, bool? verificationRequired = null, bool? active = null)
    {
        var t = (await TypesAsync(admin)).Single(v => Guid.Parse((string)v["valueId"]!) == valueId);
        var body = new
        {
            label = (string?)t["label"],
            closeoutLevel = closeoutLevel ?? (string?)t["closeoutLevel"],
            verificationRequired = verificationRequired ?? (bool)t["verificationRequired"]!,
            approvalRequired = approvalRequired ?? (bool)t["approvalRequired"]!,
            plannedDefault = (bool)t["plannedDefault"]!,
            regulated = (bool)t["regulated"]!,
            active = active ?? (bool)t["active"]!,
            rowVersion = (int)t["rowVersion"]!,
        };
        return await OkAsync(await admin.PutAsync($"{Base}/settings/types/{valueId}", body), "PUT type");
    }

    public static string Roles(string role) => role switch
    {
        "ADM" => BaselineRoles.Administrator,
        "PLN" => BaselineRoles.Planner,
        "SUP" => BaselineRoles.Supervisor,
        "TEC" => BaselineRoles.Technician,
        "STR" => BaselineRoles.Storeroom,
        "REQ" => BaselineRoles.Requester,
        "OPR" => BaselineRoles.OperatorDriver,
        "AUD" => BaselineRoles.Auditor,
        _ => throw new ArgumentOutOfRangeException(nameof(role)),
    };
}
