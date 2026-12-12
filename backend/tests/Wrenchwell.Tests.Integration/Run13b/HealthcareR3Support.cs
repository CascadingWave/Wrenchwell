using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R3 QA helpers (Pack B2 Healthcare facilities, round R3 doors, environment readings, life-safety request and guardrails: HCF-30 to
/// HCF-33, HCF-43, HCF-44, HCF-46 to HCF-51; Functional Spec Healthcare R3 sections 2 to 9; Addendum HR1, HR9, HR16 to HR21, HR27 to HR30; the
/// Gate 3 forks F1500, F1509, F1514, F1517 to F1519 and SA-10, SA-17), written red first before the round exists: every new route is JSON over
/// HTTP, every new column is read through to_jsonb(row) (a missing column reads null, never a 42703), every new service is found by name, so the
/// classes compile against R2 (6d6522d2). Synthetic data only, English, USD. Reuses HR1 (worlds, shipped content, assets, reports), HR2
/// (impairment world, settings, named roles, non-person actors), R9Clk (ONE mutable clock), R12Rec (service invocation, audit marks), R4aQa
/// (checklist steps, follow-ups), R6Q (limit sets, orders), R4P (people, location flags), RqQa (public intake).
/// CONTRACT (the Developer builds to these; a difference is raised at Gate 4, never silently changed):
/// K1. Content 1.0.2 of healthcare/healthcare.pack.json. Door class item hcf_door (name "Door", parent none required, pack_config with
///     required_fields [] or absent, protected_fields [flag:hcf_door_corridor, flag:hcf_door_flammable_room], value_checks [one item: code
///     prohibited_hardware, attribute door_hardware_type, rule_set hcf.door.prohibited_hardware, when_flags_any [hcf_door_corridor,
///     hcf_door_flammable_room], finding_label "Prohibited hardware recorded", offer create_work_order]). flag_definitions hcf_door_corridor and
///     hcf_door_flammable_room (applies_to asset, protected true) and hcf_controlled_environment (applies_to location). config_lists item
///     door_hardware_type named "Door hardware type" (kind type, exactly one value roller_latch "Roller latch"). attribute_definitions item
///     door_hardware_type (subject_kind asset, value_type text, NOT protected). ruleSets item named hcf.door.prohibited_hardware with ONE value
///     key "values" of kind json holding ["roller_latch"].
/// K2. Asset save and read: the create (POST /assets, body attributes [{code, value}]), the edit (PUT /assets/{id}) and the detail (GET
///     /assets/{id}) answers carry valueCheckFindings [{code, label, attribute, value, flagCodes, offer}] (empty array when none). Derived on
///     read, never stored (F1517); no work order is created by the save (D5). The licensee widens the set through POST /rules/drafts (name
///     hcf.door.prohibited_hardware, key values, json list) and a second administrator's POST /rules/versions/{id}/approve.
/// K3. Bulk flags: POST /api/v1/assets/pack-flags/bulk {flagCode, set, assetIds?, filter?{siteId, classId, locationId}, reason} with
///     X-Client-Operation-Id; 200 {items:[{assetId, outcome set|unchanged|refused|not_found, code?}], counts:{set, unchanged, refused, notFound}};
///     Run 15 G4 (disclosed amendment, CR1-6): a clear's item outcome is "cleared"; counts.set counts every change (set or cleared).
///     the replay of one operation id answers the first body and writes nothing. 422 errors.assetIds over 200 ids; 422 errors.reason when the
///     reason is missing or outside 3..1000 characters. A non-person caller is 403 regulated_action_person_only with ONE refusal row
///     (records.regulatedaction.refused or assets.packflag.refused). One asset.pack_flag_set (or _cleared) per door changed plus ONE
///     assets.packflag.bulk row whose payload names the counts (set, unchanged, refused, not_found) and the reason. Service PackFlagBulk.BulkSetAsync.
/// K4. Templates: hcf.door_round (kind inspection; steps by code in order positive_latching_hardware_present check required on_fail follow_up,
///     no_roller_latch check required on_fail follow_up, photo photo not required, note text not required, licensee_definition text not required
///     labelled "Your definition of positive latching (typed by your organization)", no help text); hcf.controlled_environment_round (one number
///     step code reading, limit_key hcf_environment_reading, on_out_of_range follow_up_and_notify, note_required_on_range true, no unit, no min,
///     no max). The org template step carries note_required_on_range (M261, column on app.checklist_template_step).
/// K5. Recorder (PUT /work-orders/{id}/steps/{stepId}): a number reading outside its limit on a step with note_required_on_range and an empty or
///     whitespace note is 422 code note_required_on_range with errors.note; nothing stored (result still pending), no follow-up, no audit row.
/// K6. Door exceptions report: code hcf.door_exceptions (source pack_door_exceptions, name contains "(see applicability notice)"), tile
///     hcf.door_exceptions_count; setting hcf.door.check_interval_days (protected, no default). GET /reports/hcf.door_exceptions/rows?siteId=
///     answers items with assetId and exceptionKinds (array of prohibited_hardware, no_check_in_interval, failed_check_open_order); without the
///     setting one row carries the kind interval_not_set (no row hidden). GET /reports/hcf.door_exceptions/export.csv carries the applicability
///     notice in its header lines.
/// K7. Life-safety request: manifest key request_categories with item hcf.life_safety_concern (name "Life-safety concern", sets_safety_flag
///     true, urgency_floor urgent, fields []); app.request_category gains sets_safety_flag, urgency_floor, pack_item_code (M262). The category API
///     body gains setsSafetyFlag and urgencyFloor. Named roles: pack setting hcf.life_safety_request.notify_roles (list of role names) adds the
///     holders at the site to the request_safety_alert recipients. Urgency values are the built low, normal, urgent (the entry's "high" and
///     "critical" read as urgent).
/// K8. Switch-off: kind open_regulated_record in counts and items (recordId the pack record), the message names "open regulated record";
///     record types carry blocks_switch_off (hcf_impairment true).
/// K9. Return and retire: life-safety classes carry retire_guards and return_with_overdue (reason 10..1000); the flag definition
///     healthcare.life_safety carries the same two blocks under class_config_fallback; GET /assets/{id}/return-readiness lists an OPEN regulated
///     impairment clock in overdueRegulated with state "open" (refId the clock id or the impairment id); a return with a reason under 10
///     characters is 409 overdue_regulated_reason_required.
/// </summary>
public static class HR3
{
    // ------------------------------------------------------------------------------------------- content (K1, K4, K6, K7)

    public const string ContentVersionR3 = "1.0.2";
    public const string DoorClass = "hcf_door";
    public const string Corridor = "hcf_door_corridor";
    public const string Flammable = "hcf_door_flammable_room";
    public const string HardwareAttr = "door_hardware_type";
    public const string HardwareList = "door_hardware_type";
    public const string HardwareListName = "Door hardware type";
    public const string RollerLatch = "roller_latch";
    public const string LeverHandle = "lever_handle";
    public const string ProhibitedSet = "hcf.door.prohibited_hardware";
    public const string ProhibitedKey = "values";
    public const string FindingCode = "prohibited_hardware";
    public const string FindingLabel = "Prohibited hardware recorded";
    public const string OfferWorkOrder = "create_work_order";
    public const string DoorRound = "hcf.door_round";
    public const string EnvRound = "hcf.controlled_environment_round";
    public const string EnvFlag = "hcf_controlled_environment";
    public const string EnvLimitKey = "hcf_environment_reading";
    public const string DoorReport = "hcf.door_exceptions";
    public const string DoorSource = "pack_door_exceptions";
    public const string DoorTile = "hcf.door_exceptions_count";
    public const string IntervalKey = "hcf.door.check_interval_days";
    public const string LifeSafetyCategory = "hcf.life_safety_concern";
    public const string NotifyRolesKey = "hcf.life_safety_request.notify_roles";
    public const string NoticeTag = "(see applicability notice)";

    public static readonly string[] DoorSteps = ["positive_latching_hardware_present", "no_roller_latch", "photo", "note", "licensee_definition"];

    public const string KindProhibited = "prohibited_hardware";
    public const string KindNoCheck = "no_check_in_interval";
    public const string KindFailedOpen = "failed_check_open_order";
    public const string KindIntervalNotSet = "interval_not_set";

    // ------------------------------------------------------------------------------------------- routes

    public const string Bulk = HR1.Assets + "/pack-flags/bulk";
    public const string LimitSets = HR1.V1 + "/checklists/limit-sets";
    public const string Requests = HR1.V1 + "/requests";
    public const string Categories = HR1.V1 + "/admin/requests/categories";
    public const string RuleDrafts = HR1.V1 + "/rules/drafts";
    public const string WorkOrders = HR1.V1 + "/work-orders";

    // ------------------------------------------------------------------------------------------- events and codes

    public const string BulkEvent = "assets.packflag.bulk";
    public const string RangeActioned = "workorders.step.range_actioned";
    public const string SafetyFlaggedEvent = "requests.request.safety_flagged";
    public const string SafetyAlert = "request_safety_alert";
    public const string SwitchBlockedEvent = "config.pack_switch.blocked";
    public const string RetireBlockedEvent = "assets.retire.blocked";

    public const string NoteRequired = "note_required_on_range";
    public const string ProtectedPersonOnly = "protected_attribute_person_only";
    public const string SwitchBlocked = "pack_switch_blocked";
    public const string OpenRecordKind = "open_regulated_record";
    public const string OpenClockKind = "open_regulated_clock";
    public const string ReasonRequired = "overdue_regulated_reason_required";
    public const string RetireBlocked = "retire_blocked";
    public const string PackOwnedTemplate = "pack_owned_template";
    public const string CalcActorNotAllowed = "calculation_actor_not_allowed";

    // ------------------------------------------------------------------------------------------- time

    public static string Today() => Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(Now, Chicago).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- doors (K1, K2)

    public static Dictionary<string, object?> DoorBody(Guid cls, Guid location, string name, string? hardware = null, Guid? id = null) => new()
    {
        ["id"] = id, ["name"] = name, ["classId"] = cls, ["locationId"] = location, ["parentAssetId"] = null,
        ["tag"] = name.Replace(' ', '-').ToUpperInvariant() + "-" + Hex(4).ToUpperInvariant(), ["description"] = null, ["manufacturer"] = null, ["model"] = null,
        ["serialNumber"] = null, ["criticalityLevelId"] = null, ["safetyCritical"] = false, ["installDate"] = null, ["purchaseDate"] = null, ["purchaseCost"] = null,
        ["replacementValue"] = null, ["supplierName"] = null, ["catchAll"] = false, ["quickCreate"] = false, ["acknowledgedWarnings"] = F13.AckAll, ["clientTime"] = null,
        ["deviceId"] = null,
        ["attributes"] = hardware is null ? null : new[] { new Dictionary<string, object?> { ["code"] = HardwareAttr, ["value"] = hardware } },
    };

    /// <summary>A door (class hcf_door) named <paramref name="name"/> in a fresh room of <paramref name="site"/> (default Plant 1), created by Dana.</summary>
    public static async Task<(Guid Id, JsonObject Answer)> DoorAsync(TestDatabase fx, W w, string name, string? hardware = null, Guid? site = null, Guid? location = null,
        ApiClient? c = null)
    {
        var cls = await ClassAsync(fx, w, DoorClass);
        var loc = location ?? await RoomAsync(fx, w, "Corridor", site);
        var answer = await R12Rec.CreatedAsync(await CreateAssetAsync(c ?? w.Dana, DoorBody(cls, loc, name, hardware)), "create door " + name);
        return (R9Calc.Id(answer), answer);
    }

    public static async Task<Guid> DoorIdAsync(TestDatabase fx, W w, string name, string? hardware = null, Guid? site = null) => (await DoorAsync(fx, w, name, hardware, site)).Id;

    public static Task<HttpResponseMessage> SetFlagAsync(ApiClient c, Guid asset, string code, string? op = null, string note = "Marked by the life-safety officer from the floor plan") =>
        R9Calc.OpPostAsync(c, $"{HR1.Assets}/{asset}/flags", new { code, note }, op);

    public static async Task FlagOkAsync(ApiClient c, Guid asset, string code) => await R9Calc.OkAsync(await SetFlagAsync(c, asset, code), $"flag {code} on {asset}");

    /// <summary>PUT /assets/{id} with the door's hardware attribute set to <paramref name="hardware"/> (other fields as read by Dana).</summary>
    public static async Task<HttpResponseMessage> SetHardwareAsync(W w, ApiClient c, Guid asset, string hardware) =>
        await F13.PutAsync(c, asset, await F13.UpdateBodyAsync(w.Dana, asset, b => b["attributes"] = new[] { new Dictionary<string, object?> { ["code"] = HardwareAttr, ["value"] = hardware } }));

    public static JsonObject[] Findings(JsonNode? answer) => R9Calc.Items(answer?["valueCheckFindings"] ?? answer?["value_check_findings"]);

    public static async Task<JsonObject[]> DetailFindingsAsync(ApiClient c, Guid asset) => Findings(await F13.DetailAsync(c, asset));

    public static Task<long> LiveFlagAsync(TestDatabase fx, W w, Guid asset, string code) => R4P.LiveAssetFlagsAsync(fx, w.Org, asset, code);

    public static Task<long> OrdersOnAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_asset WHERE asset_id = @a", ("a", asset));

    // ------------------------------------------------------------------------------------------- bulk flags (K3)

    public static Dictionary<string, object?> BulkBody(string flag, bool set, IEnumerable<Guid>? ids, string? reason = "Corridor doors per floor plan rev 3",
        Dictionary<string, object?>? filter = null) => new()
    {
        ["flagCode"] = flag, ["set"] = set, ["assetIds"] = ids?.ToArray(), ["filter"] = filter, ["reason"] = reason,
    };

    public static Task<HttpResponseMessage> BulkAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Bulk, body, op);

    public static string? Outcome(JsonObject answer, Guid asset) =>
        R9Calc.S(R9Calc.Items(answer["items"]).FirstOrDefault(i => R9Calc.S(i, "assetId") == asset.ToString()), "outcome");

    public static int CountOf(JsonObject answer, string key) => answer["counts"]?[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : -1;

    // ------------------------------------------------------------------------------------------- API key (the HCF-17-AC4 pattern of R1)

    public static async Task<HttpClient> KeyClientAsync(TestDatabase fx, W w, params string[] scopes)
    {
        var account = await R6.ServiceAccountAsync(w.Dana, w.DanaId, "QA healthcare gateway " + Hex(4), scopes);
        var key = (string)(await R6.KeyAsync(w.Dana, account, Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(Now, Chicago).AddDays(30), scopes))["key"]!;
        var http = Host(fx).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", key);
        return http;
    }

    public static Task<HttpResponseMessage> KeyPostAsync(HttpClient http, string path, object body, string? op = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        req.Headers.Add(R9Calc.OpHeader, op ?? Guid.NewGuid().ToString());
        return http.SendAsync(req);
    }

    // ------------------------------------------------------------------------------------------- settings (J5 of R2)

    /// <summary>Administrator A drafts <paramref name="key"/> for <paramref name="site"/>, administrator B approves (two people).</summary>
    public static async Task<Guid> SettingOkAsync(W w, string key, object value, Guid? site = null, string reason = "Licensee written procedure")
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await HR2.DraftSettingAsync(w.Dana, key, site ?? w.Plant1, value, reason), $"draft {key}"));
        await R9Calc.OkAsync(await HR2.ApproveSettingAsync(w.Ines, id), $"approve {key}");
        return id;
    }

    // ------------------------------------------------------------------------------------------- checklists and orders (K4, K5)

    public static async Task<Guid> PackTemplateAsync(TestDatabase fx, W w, string code)
    {
        var ids = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.checklist_template WHERE pack_item_code = @c", ("c", code)));
        Assert.True(ids.Count == 1, $"the switch-on provisioned the checklist template {code} once, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    /// <summary>The published steps of the organization's pack template, in sequence order, as to_jsonb rows (missing columns read absent).</summary>
    public static async Task<JsonObject[]> PackStepsAsync(TestDatabase fx, W w, string templateCode)
    {
        var rows = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, """
            SELECT to_jsonb(s)::text FROM app.checklist_template_step s
            JOIN app.checklist_template_version v ON v.org_id = s.org_id AND v.id = s.version_id
            JOIN app.checklist_template t ON t.org_id = v.org_id AND t.id = v.template_id
            WHERE t.pack_item_code = @c AND v.state = 'published' AND (to_jsonb(s)->>'removed_at') IS NULL ORDER BY s.sequence
            """, ("c", templateCode)));
        return [.. rows.Select(r => (JsonNode.Parse(r) as JsonObject)!)];
    }

    /// <summary>A corrective work order on <paramref name="asset"/> at <paramref name="location"/> carrying the checklist <paramref name="template"/>, approved and started by Dana.</summary>
    public static async Task<Guid> OrderWithAsync(TestDatabase fx, W w, Guid asset, Guid location, Guid template, string title = "Door round")
    {
        var body = new Dictionary<string, object?>
        {
            ["id"] = null, ["title"] = title + " " + Hex(3), ["description"] = "Synthetic QA order (Run 13b R3)",
            ["typeId"] = await fx.ListValueAsync(w.Org, "Work order type", "corrective"), ["priorityId"] = await fx.ListValueAsync(w.Org, "Work order priority", "routine"),
            ["locationId"] = location, ["assetIds"] = new[] { asset }, ["dueDate"] = null, ["estimatedHours"] = null, ["estimatedCost"] = null,
            ["contactUserId"] = null, ["plannedWork"] = null, ["occurredAt"] = null, ["lateReason"] = null, ["checklistTemplateIds"] = new[] { template },
        };
        var wo = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Dana, WorkOrders, body), "create the order with the pack template"));
        await R6Q.StartAsync(w.Dana, wo);
        return wo;
    }

    public static async Task<Guid> LocationOfAsync(TestDatabase fx, W w, Guid asset) =>
        await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id FROM app.asset WHERE id = @a", ("a", asset)));

    /// <summary>The order's step whose label equals the pack template step of <paramref name="stepCode"/>.</summary>
    public static async Task<Guid> StepOfAsync(TestDatabase fx, W w, Guid wo, string templateCode, string stepCode)
    {
        var steps = await PackStepsAsync(fx, w, templateCode);
        var label = (string?)steps.FirstOrDefault(s => (string?)s["pack_step_code"] == stepCode)?["label"];
        Assert.True(label is not null, $"the pack template {templateCode} has the step {stepCode}: {string.Join(", ", steps.Select(s => (string?)s["pack_step_code"]))}");
        return await R4aQa.StepIdAsync(w.Dana, wo, label!);
    }

    /// <summary>The order's only number step (the environment round reading).</summary>
    public static async Task<Guid> NumberStepAsync(ApiClient c, Guid wo)
    {
        var numbers = (await R4aQa.StepsAsync(c, wo)).Where(s => (string?)s["stepType"] == "number").ToList();
        Assert.True(numbers.Count == 1, $"the order has one reading step, found {numbers.Count}");
        return Guid.Parse((string)numbers[0]["id"]!);
    }

    public static Task<HttpResponseMessage> ReadingAsync(ApiClient c, Guid wo, Guid step, string value, string? note, string? op = null) =>
        R4aQa.RecordAsync(c, wo, step, "done", value: value, note: note, op: op);

    public static Task<long> FollowUpsAsync(TestDatabase fx, Guid org, Guid step) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_origin_step WHERE parent_step_id = @s", ("s", step));

    public static async Task<JsonObject> StepRowAsync(TestDatabase fx, Guid org, Guid step) => await R6Q.StepDbRowAsync(fx, org, step);

    /// <summary>A pack limit set (source pack healthcare) for <paramref name="key"/> typed by Dana with its source (person only).</summary>
    public static async Task<Guid> PackLimitAsync(W w, string key, decimal? min, decimal? max, string citation = "customer SOP 12") =>
        R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Dana, LimitSets, new Dictionary<string, object?>
        {
            ["sourceKind"] = "pack", ["assetClassId"] = null, ["packCode"] = w.Code, ["limitKey"] = key, ["minValue"] = min, ["maxValue"] = max, ["unitValueId"] = null,
            ["effectiveFrom"] = Today(), ["citation"] = citation,
        }), "create the pack limit set"));

    /// <summary>A plain licensee asset at <paramref name="location"/> (the round's subject for an environment reading).</summary>
    public static async Task<Guid> PlainAssetAsync(TestDatabase fx, W w, Guid location, string name)
    {
        var cls = await fx.ClassAsync(w.Org, "Room equipment " + Hex(4));
        return R9Calc.Id(await R12Rec.CreatedAsync(await CreateAssetAsync(w.Dana, AssetBody(cls, location, name)), "create " + name));
    }

    // ------------------------------------------------------------------------------------------- reports (K6)

    public static async Task<JsonObject[]> DoorRowsAsync(ApiClient c, Guid site) => (await ReportAsync(c, DoorReport, site)).Rows;

    public static JsonObject[] RowsOf(JsonObject[] rows, Guid asset) => [.. rows.Where(r => R9Calc.S(r, "assetId") == asset.ToString())];

    public static string[] Kinds(JsonObject row) =>
        row["exceptionKinds"] is JsonArray a ? [.. a.Select(x => (string?)x ?? string.Empty).OrderBy(x => x, StringComparer.Ordinal)] : [];

    // ------------------------------------------------------------------------------------------- requests (K7)

    public static async Task<Guid> PackCategoryAsync(TestDatabase fx, Guid org, string code = LifeSafetyCategory)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.request_category r WHERE to_jsonb(r)->>'pack_item_code' = @c", ("c", code)));
        Assert.True(ids.Count == 1, $"the switch-on provisioned the request category {code} once, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    public static Dictionary<string, object?> RequestBody(Guid site, Guid location, Guid? category, string urgency = "normal", bool safety = false, string? description = null) => new()
    {
        ["id"] = null, ["siteId"] = site, ["locationId"] = location, ["assetId"] = null,
        ["description"] = description ?? $"Sprinkler head blocked by stacked boxes {Hex(6)}", ["suggestedUrgency"] = urgency, ["safetyConcern"] = safety,
        ["enteredFor"] = null, ["categoryId"] = category, ["customValues"] = null,
    };

    public static Task<HttpResponseMessage> SubmitAsync(ApiClient c, Dictionary<string, object?> body) => R9Calc.OpPostAsync(c, Requests, body);

    public static async Task<Guid> SubmitOkAsync(ApiClient c, Dictionary<string, object?> body) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await SubmitAsync(c, body), "submit the request"));

    /// <summary>"status|safety_flag|suggested_urgency" of a request (owner context).</summary>
    public static async Task<(string Status, bool Safety, string Urgency)> RequestRowAsync(TestDatabase fx, Guid org, Guid id)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT status, safety_flag::text, coalesce(suggested_urgency, '') FROM app.work_request WHERE id = @i", ("i", id)));
        Assert.True(rows.Count == 1, $"request {id} exists");
        var p = rows[0].Split('|');
        return (p[0], p[1] == "true", p[2]);
    }

    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type, Guid recipient) => R3Sig.NoticesAsync(fx, org, type, recipient);

    // ------------------------------------------------------------------------------------------- pack switch (K8)

    public static Task<HttpResponseMessage> SwitchOffAsync(ApiClient c, Guid packId, Guid? site, string reason = "Wing closed for the season") =>
        R12Pack.SwitchAsync(c, packId, "off", site, reason);

    public static async Task<JsonObject> BlockedAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict && text.Contains(SwitchBlocked, StringComparison.Ordinal), $"{what}: 409 {SwitchBlocked}, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static int Count(JsonNode? body, string kind)
    {
        var counts = body?["counts"] ?? body?["extensions"]?["counts"] ?? body?["detail"]?["counts"];
        return counts?[kind] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
    }

    public static JsonObject[] BlockItems(JsonNode? body) => R9Calc.Items(body?["items"] ?? body?["extensions"]?["items"]);

    public static string Message(JsonNode? body) => (string?)body?["message"] ?? (string?)body?["detail"] ?? (string?)body?["title"] ?? string.Empty;

    /// <summary>The latest switch state of the pack at the site ("on", "off" or "" when no row).</summary>
    public static async Task<string> SwitchStateAsync(TestDatabase fx, Guid org, Guid packId, Guid site)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT state FROM app.pack_switch WHERE pack_id = @p AND site_id = @s ORDER BY id DESC LIMIT 1", ("p", packId), ("s", site)));
        return rows.Count == 0 ? string.Empty : rows[0];
    }

    // ------------------------------------------------------------------------------------------- return and retire (K9)

    public static Task<HttpResponseMessage> ReturnAsync(ApiClient c, Guid asset, string? reason) =>
        R5.StatusAsync(c, asset, new() { ["status"] = "in_service", ["overdueRegulatedReason"] = reason, ["confirmations"] = Array.Empty<string>() });

    public static async Task<JsonObject[]> OverdueListAsync(ApiClient c, Guid asset)
    {
        var view = await R9Calc.OkAsync(await c.GetAsync($"{HR1.Assets}/{asset}/return-readiness"), "GET return readiness");
        return R9Calc.Items(view["overdueRegulated"]);
    }

    public static async Task<HttpResponseMessage> RetireAsync(ApiClient c, Guid asset, string reason = "Generator replaced by the new set")
    {
        var rv = (int)(await R9Calc.OkAsync(await c.GetAsync($"{HR1.Assets}/{asset}"), "GET the asset"))["rowVersion"]!;
        return await R9Calc.OpPostAsync(c, $"{HR1.Assets}/{asset}/retire", new Dictionary<string, object?>
        {
            ["reasonText"] = reason, ["children"] = null, ["rowVersion"] = rv, ["effectiveAt"] = null, ["backdateReason"] = null, ["reasonValueId"] = null,
        });
    }

    public static Task<HttpResponseMessage> DecideAsync(ApiClient c, Guid asset, string kind, Guid blocker, string decision = "closed_with_reason",
        string reason = "Closed by the owner at retirement") =>
        R9Calc.OpPostAsync(c, $"{HR1.Assets}/{asset}/disposal-decisions", new Dictionary<string, object?>
        {
            ["blockerKind"] = kind, ["blockerId"] = blocker, ["decision"] = decision, ["reason"] = reason, ["forAction"] = "retire",
        });

    public static Task<string> AssetStatusAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.asset WHERE id = @a", ("a", asset)));
}
