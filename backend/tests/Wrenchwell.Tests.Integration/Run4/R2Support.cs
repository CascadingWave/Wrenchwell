using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R1b;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R2 QA helpers (PM core: PMS-01, 02, 03, 07, 09, 13, 14, 15; Functional Spec Preventive Maintenance v1 sections 4-7, 9, 14). Route
/// contract: Developer's R2 brief (dev_scratch/briefs/qa_r2.md "Route contract"), all under /api/v1, JSON camelCase of the
/// Scheduling.Contracts records. PM bodies, edits and transitions go through HTTP only; set-up that moves time or links rows the R2 API
/// cannot create yet (an order linked to a PM: the generator is R3) runs as the database superuser with triggers off for that one statement
/// (the R1b A4 pattern), never to assert product behaviour.
/// Assumptions encoded once here (QA; the Developer rules at Gate 4 if they differ):
/// B1. Validation answers 422 with "errors" by field (400 accepted for a malformed body); refusals carry a top-level "code" (R1b A1).
/// B2. PM audit rows carry as entity_id the PM id, or the id of one of its triggers, targets, instances, proposals or versions (spec 8:
///     entity types pmschedule, pmtrigger, pminstance, pmproposal); <see cref="AuditAsync"/> counts an action over that whole family, so the
///     event name alone decides what is counted.
/// B3. Every helper organization has both sites in America/Chicago (set by SQL, A4) so expected local dates are computed in one zone.
/// B4. The job plan pin is a published checklist template (spec 4.1 checklist_template_id); every valid body carries one.
/// B5. A human actor is audited actor_kind 'user' (the audit CHECK has no 'human'; ActorKind.User).
/// </summary>
public static class R2Pm
{
    public const string Pm = "/api/v1/scheduling/pm";
    public const string Proposals = Pm + "/proposals";

    // ------------------------------------------------------------------------------------------- context

    /// <summary>The Run 3 work-order context (org, two sites, rooms, classes, type/priority ids, admin) plus a published job plan and both sites in Chicago.</summary>
    public sealed record Ctx(WoQa.Ctx X, Guid JobPlan)
    {
        public Guid Org => X.Org;

        public ApiClient Admin => X.Admin;

        public Guid Site => X.O.Org.SiteId;

        public Guid Site2 => X.S.Site2;
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Ctx> Cache = [];

    public static async Task<Ctx> SetupAsync(TestDatabase fx, string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await Gate.WaitAsync();
        try
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
            await R1b.SetSiteZoneSqlAsync(fx, x.O.Org.SiteId, Chicago);
            await R1b.SetSiteZoneSqlAsync(fx, x.S.Site2, Chicago);
            var (plan, _) = await R4aQa.PublishedAsync(x.Admin, R4aQa.Unique("PM job plan"), [R4aQa.Step("check", "Belt tension ok"), R4aQa.Step("check", "Guard in place")]);
            var c = new Ctx(x, plan);
            Cache[key] = c;
            return c;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static DateOnly Today => R1b.LocalToday(Chicago);

    public static string Unique(string prefix = "QA PM") => $"{prefix} {Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>A user of a baseline role (ADM, PLN, SUP, TEC, AUD), optionally limited to sites.</summary>
    public static Task<R3bQa.U> UserAsync(TestDatabase fx, Ctx c, string role, string who, params Guid[] sites) => R1b.UserAsync(fx, c.X.O, role, who, sites);

    /// <summary>The second administrator of the org (a different person than the default admin, for separation of duties).</summary>
    public static Task<ApiClient> Admin2Async(TestDatabase fx, Ctx c) => fx.Admin2Async(c.X.O);

    public static Guid Admin2Id(Ctx c) => c.X.O.Admin2Id;

    public static Guid AdminId(Ctx c) => c.X.O.Org.AdminId;

    // ------------------------------------------------------------------------------------------- assets and classes (data set-up)

    public static Task<Guid> AssetAsync(Ctx c, Guid cls, Guid location, string? name = null) =>
        R4Assets.CreateAssetAsync(c.Admin, R4Assets.NewAsset(cls, location, name ?? Unique("PM asset"), WoQa.Tag("PM")));

    /// <summary>A new asset class with <paramref name="n"/> live assets at <paramref name="location"/>.</summary>
    public static async Task<(Guid Class, Guid[] Assets)> ClassWithAssetsAsync(TestDatabase fx, Ctx c, int n, Guid location)
    {
        var cls = await fx.ClassAsync(c.Org, Unique("PM class"));
        var assets = new List<Guid>();
        for (var i = 0; i < n; i++) assets.Add(await AssetAsync(c, cls, location, $"Class member {i + 1} {Guid.NewGuid().ToString("N")[..4]}"));
        return (cls, assets.ToArray());
    }

    /// <summary>Makes <paramref name="child"/> a subclass of <paramref name="parent"/> (set-up, A4).</summary>
    public static Task<int> SubclassAsync(TestDatabase fx, Guid child, Guid parent) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.asset_class SET parent_class_id = @p WHERE id = @c", ("p", parent), ("c", child));

    /// <summary>Sets an asset's status (set-up, A4): retired assets are not live and get no instance.</summary>
    public static Task<int> AssetStatusAsync(TestDatabase fx, Guid asset, string status) =>
        fx.SuperExecWithoutTriggersAsync( // Developer fix: ck_asset_retired_stamped needs retired_at with a retired status
            "UPDATE app.asset SET status = @s, retired_at = CASE WHEN @s IN ('retired','disposed') THEN now() ELSE NULL END WHERE id = @a", ("s", status), ("a", asset));

    // ------------------------------------------------------------------------------------------- bodies (camelCase of PmScheduleInput)

    public static Dictionary<string, object?> Cal(int n, string unit, string mode, DateOnly? anchor, int? anchorDay = null, int[]? weekdays = null, int? nth = null,
        int? nthDay = null, int? windowMin = null, int? windowMax = null) => new()
    {
        ["intervalN"] = n, ["intervalUnit"] = unit, ["mode"] = mode, ["anchorDate"] = anchor is { } a ? R1b.Day(a) : null, ["anchorDayOfMonth"] = anchorDay,
        ["weekdays"] = weekdays, ["nthWeekday"] = nth, ["nthWeekdayDay"] = nthDay, ["windowMinDays"] = windowMin, ["windowMaxDays"] = windowMax,
    };

    public static Dictionary<string, object?> Monthly(DateOnly anchor) => Cal(1, "months", "fixed", anchor);

    public static Dictionary<string, object?> Trigger(Dictionary<string, object?> calendar, Guid? id = null, bool? active = true) => new()
    {
        ["id"] = id, ["kind"] = "calendar", ["calendar"] = calendar, ["params"] = null, ["active"] = active,
    };

    public static Dictionary<string, object?> AssetTarget(Guid asset, Guid site) => new()
    {
        ["targetType"] = "asset", ["assetId"] = asset, ["assetClassId"] = null, ["locationId"] = null, ["siteId"] = site,
    };

    public static Dictionary<string, object?> ClassTarget(Guid cls, Guid site) => new()
    {
        ["targetType"] = "asset_class", ["assetId"] = null, ["assetClassId"] = cls, ["locationId"] = null, ["siteId"] = site,
    };

    public static Dictionary<string, object?> LocationTarget(Guid location, Guid site) => new()
    {
        ["targetType"] = "location", ["assetId"] = null, ["assetClassId"] = null, ["locationId"] = location, ["siteId"] = site,
    };

    /// <summary>
    /// A valid non-regulated PM definition: type routine PM, routine priority, the context's job plan, one target (default: the plain asset in
    /// Room 1 at the main site) and one trigger (default: monthly fixed anchored today + 5 days). Lead time omitted (rule data default).
    /// </summary>
    public static Dictionary<string, object?> Input(Ctx c, string? name = null, IEnumerable<Dictionary<string, object?>>? targets = null,
        IEnumerable<Dictionary<string, object?>>? triggers = null) => new()
    {
        ["name"] = name ?? Unique(), ["description"] = "QA preventive maintenance (synthetic)", ["kind"] = "maintenance",
        ["workOrderTypeId"] = c.X.TypeRoutinePm, ["priorityId"] = c.X.PrioRoutine, ["checklistTemplateId"] = c.JobPlan, ["workOrderTemplateId"] = null,
        ["procedureRevision"] = "Rev A", ["estimatedHours"] = 1.5m, ["assigneeTeamId"] = null, ["leadTimeDays"] = null, ["autoApprove"] = null,
        ["openOrderPolicy"] = null, ["seasonMonths"] = null, ["activeFrom"] = null, ["activeTo"] = null,
        ["regulated"] = false, ["hardMaxValue"] = null, ["hardMaxUnit"] = null, ["earliestAllowedValue"] = null, ["earliestAllowedUnit"] = null,
        ["sourceCitation"] = null, ["intervalEffectiveDate"] = null, ["hardMaxAction"] = null, ["earlyCompletionRule"] = null,
        ["targets"] = (targets ?? new[] { AssetTarget(c.X.PlainAsset, c.Site) }).ToList(),
        ["triggers"] = (triggers ?? new[] { Trigger(Monthly(Today.AddDays(5))) }).ToList(),
    };

    /// <summary>Turns a body into a regulated one: hard maximum (default 12 months), synthetic citation, interval effective date today.</summary>
    public static Dictionary<string, object?> Regulated(Dictionary<string, object?> input, int maxValue = 12, string maxUnit = "months")
    {
        input["regulated"] = true;
        input["hardMaxValue"] = maxValue;
        input["hardMaxUnit"] = maxUnit;
        input["sourceCitation"] = "QA synthetic rule 4.2.1 (not a real authority)";
        input["intervalEffectiveDate"] = R1b.Day(Today);
        return input;
    }

    /// <summary>The editable definition of a PM view as a body (every PmScheduleInput field; targets and triggers with their ids) for PUT or a proposal.</summary>
    public static Dictionary<string, object?> InputOf(JsonObject view)
    {
        string[] fields =
        [
            "name", "description", "kind", "workOrderTypeId", "priorityId", "checklistTemplateId", "workOrderTemplateId", "procedureRevision", "estimatedHours",
            "assigneeTeamId", "leadTimeDays", "autoApprove", "openOrderPolicy", "seasonMonths", "activeFrom", "activeTo", "regulated", "hardMaxValue", "hardMaxUnit",
            "earliestAllowedValue", "earliestAllowedUnit", "sourceCitation", "intervalEffectiveDate", "hardMaxAction", "earlyCompletionRule",
        ];
        var d = fields.ToDictionary(f => f, f => (object?)view[f]?.DeepClone());
        d["targets"] = R1b.Items(view, "targets").Select(t => new Dictionary<string, object?>
        {
            ["targetType"] = t["targetType"]?.DeepClone(), ["assetId"] = t["assetId"]?.DeepClone(), ["assetClassId"] = t["assetClassId"]?.DeepClone(),
            ["locationId"] = t["locationId"]?.DeepClone(), ["siteId"] = t["siteId"]?.DeepClone(),
        }).ToList();
        d["triggers"] = R1b.Items(view, "triggers").Select(t => new Dictionary<string, object?>
        {
            ["id"] = t["id"]?.DeepClone(), ["kind"] = t["kind"]?.DeepClone(),
            ["calendar"] = t["calendar"] is JsonObject cal ? cal.ToDictionary(kv => kv.Key, kv => (object?)kv.Value?.DeepClone()) : null,
            ["params"] = t["params"]?.DeepClone(), ["active"] = t["active"]?.DeepClone(),
        }).ToList();
        return d;
    }

    public static List<Dictionary<string, object?>> Triggers(Dictionary<string, object?> input) => (List<Dictionary<string, object?>>)input["triggers"]!;

    public static Dictionary<string, object?> CalendarOf(Dictionary<string, object?> trigger) => (Dictionary<string, object?>)trigger["calendar"]!;

    // ------------------------------------------------------------------------------------------- calls

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, Dictionary<string, object?> input, Guid? id = null) =>
        c.PostAsync(Pm, new Dictionary<string, object?> { ["id"] = id ?? R3.NewId(), ["schedule"] = input });

    public static async Task<JsonObject> CreateOkAsync(ApiClient c, Dictionary<string, object?> input, Guid? id = null) =>
        await R1b.CreatedAsync(await CreateAsync(c, input, id), "create PM");

    public static Task<HttpResponseMessage> GetAsync(ApiClient c, Guid id) => c.GetAsync($"{Pm}/{id}");

    public static async Task<JsonObject> ViewAsync(ApiClient c, Guid id) => await R1b.OkAsync(await GetAsync(c, id), "GET PM");

    public static int Rv(JsonObject view) => (int)view["rowVersion"]!;

    public static Task<HttpResponseMessage> PutAsync(ApiClient c, Guid id, Dictionary<string, object?> input, int rowVersion, string? reason = null) =>
        c.PutAsync($"{Pm}/{id}", new Dictionary<string, object?> { ["schedule"] = input, ["rowVersion"] = rowVersion, ["reason"] = reason });

    /// <summary>Reads the PM as <paramref name="reader"/> (default the caller), applies <paramref name="change"/> to its definition and PUTs it as <paramref name="c"/>.</summary>
    public static async Task<HttpResponseMessage> EditAsync(ApiClient c, Guid id, Action<Dictionary<string, object?>> change, ApiClient? reader = null, string? reason = "QA edit")
    {
        var view = await ViewAsync(reader ?? c, id);
        var input = InputOf(view);
        change(input);
        return await PutAsync(c, id, input, Rv(view), reason);
    }

    public static async Task<HttpResponseMessage> ActivateAsync(ApiClient c, Guid id, ApiClient? reader = null) =>
        await c.PostAsync($"{Pm}/{id}/activate", new Dictionary<string, object?> { ["rowVersion"] = Rv(await ViewAsync(reader ?? c, id)) });

    public static async Task<JsonObject> ActivateOkAsync(ApiClient c, Guid id, ApiClient? reader = null) => await R1b.OkAsync(await ActivateAsync(c, id, reader), "activate PM");

    /// <summary>Creates a non-regulated PM as the admin and activates it; returns the active view.</summary>
    public static async Task<JsonObject> ActiveAsync(Ctx c, Dictionary<string, object?>? input = null)
    {
        var id = R1b.Id(await CreateOkAsync(c.Admin, input ?? Input(c)));
        return await ActivateOkAsync(c.Admin, id);
    }

    /// <summary>Creates a regulated PM as the admin and has the second administrator (a different person) activate it; returns the active view.</summary>
    public static async Task<JsonObject> ActiveRegulatedAsync(TestDatabase fx, Ctx c, Dictionary<string, object?>? input = null)
    {
        var id = R1b.Id(await CreateOkAsync(c.Admin, input ?? Regulated(Input(c, triggers: [Trigger(Monthly(Today.AddDays(5)))]))));
        return await ActivateOkAsync(await Admin2Async(fx, c), id);
    }

    public static async Task<HttpResponseMessage> ProposeAsync(ApiClient c, Guid id, Action<Dictionary<string, object?>> change, string? reason, DateOnly? effectiveDate = null,
        ApiClient? reader = null)
    {
        var view = await ViewAsync(reader ?? c, id);
        var input = InputOf(view);
        change(input);
        return await c.PostAsync($"{Pm}/{id}/proposals", new Dictionary<string, object?>
        {
            ["schedule"] = input, ["reason"] = reason, ["effectiveDate"] = effectiveDate is { } e ? R1b.Day(e) : null, ["rowVersion"] = Rv(view),
        });
    }

    public static async Task<JsonObject> ProposeOkAsync(ApiClient c, Guid id, Action<Dictionary<string, object?>> change, string reason = "Authority bulletin QA-7 extends the interval",
        DateOnly? effectiveDate = null) => await R1b.CreatedAsync(await ProposeAsync(c, id, change, reason, effectiveDate), "propose PM change");

    public static Task<HttpResponseMessage> DecideAsync(ApiClient c, Guid proposal, bool? approve, string? reason = "Checked against the authority bulletin") =>
        c.PostAsync($"{Proposals}/{proposal}/decide", new Dictionary<string, object?> { ["approve"] = approve, ["reason"] = reason });

    public static Task<HttpResponseMessage> WithdrawAsync(ApiClient c, Guid proposal) => c.PostAsync($"{Proposals}/{proposal}/withdraw", new Dictionary<string, object?>());

    public static async Task<JsonObject> ProposalAsync(ApiClient c, Guid proposal) => await R1b.OkAsync(await c.GetAsync($"{Proposals}/{proposal}"), "GET proposal");

    public static async Task<HttpResponseMessage> SuspendAsync(ApiClient c, Guid id, string? reason = "Line shut for refit", DateOnly? until = null, ApiClient? reader = null) =>
        await c.PostAsync($"{Pm}/{id}/suspend", new Dictionary<string, object?>
        {
            ["reason"] = reason, ["until"] = until is { } u ? R1b.Day(u) : null, ["rowVersion"] = Rv(await ViewAsync(reader ?? c, id)),
        });

    public static async Task<HttpResponseMessage> ResumeAsync(ApiClient c, Guid id, string? reason = "Refit finished", ApiClient? reader = null) =>
        await c.PostAsync($"{Pm}/{id}/resume", new Dictionary<string, object?> { ["reason"] = reason, ["rowVersion"] = Rv(await ViewAsync(reader ?? c, id)) });

    public static Task<HttpResponseMessage> RetireCheckAsync(ApiClient c, Guid id) => c.GetAsync($"{Pm}/{id}/retire-check");

    public static Dictionary<string, object?> Decision(string itemType, Guid itemId, string decision) => new()
    {
        ["itemType"] = itemType, ["itemId"] = itemId, ["decision"] = decision,
    };

    public static async Task<HttpResponseMessage> RetireAsync(ApiClient c, Guid id, string? reason = "Equipment decommissioned", IEnumerable<Dictionary<string, object?>>? decisions = null,
        ApiClient? reader = null) =>
        await c.PostAsync($"{Pm}/{id}/retire", new Dictionary<string, object?>
        {
            ["reason"] = reason, ["decisions"] = (decisions ?? Enumerable.Empty<Dictionary<string, object?>>()).ToList(), ["rowVersion"] = Rv(await ViewAsync(reader ?? c, id)),
        });

    public static Task<HttpResponseMessage> PreviewAsync(ApiClient c, Guid site, IEnumerable<Dictionary<string, object?>> triggers, DateOnly? from, int? count = null,
        int? hardMaxValue = null, string? hardMaxUnit = null, int[]? season = null) =>
        c.PostAsync($"{Pm}/preview", new Dictionary<string, object?>
        {
            ["siteId"] = site, ["triggers"] = triggers.ToList(), ["hardMaxValue"] = hardMaxValue, ["hardMaxUnit"] = hardMaxUnit, ["seasonMonths"] = season,
            ["from"] = from is { } f ? R1b.Day(f) : null, ["count"] = count,
        });

    public static async Task<JsonObject[]> ListAsync(ApiClient c, string? state = null, string? q = null) =>
        R1b.Items(await R1b.OkAsync(await c.GetAsync($"{Pm}?state={state ?? string.Empty}&q={Uri.EscapeDataString(q ?? string.Empty)}"), "GET PM list"));

    public static Task<HttpResponseMessage> AssetPmAsync(ApiClient c, Guid asset) => c.GetAsync($"/api/v1/scheduling/assets/{asset}/pm");

    // ------------------------------------------------------------------------------------------- view reads

    public static JsonObject[] Instances(JsonObject view) => R1b.Items(view, "instances");

    public static JsonObject InstanceOf(JsonObject view, Guid asset) => Instances(view).Single(i => (string?)i["assetId"] == asset.ToString());

    public static JsonObject[] TriggersOf(JsonObject view) => R1b.Items(view, "triggers");

    public static string[] Allowed(JsonObject view) => view["allowedTransitions"]?.AsArray().Select(n => (string)n!).ToArray() ?? [];

    public static DateOnly? DayOf(JsonNode? n) => n is null ? null : R1b.ParseDay(n);

    /// <summary>First fixed occurrence anchor + k x months on or after <paramref name="from"/> (System.DateOnly; the second calculation).</summary>
    public static DateOnly NextMonthly(DateOnly anchor, DateOnly from)
    {
        for (var k = 0; ; k++)
        {
            var d = anchor.AddMonths(k);
            if (d >= from) return d;
        }
    }

    // ------------------------------------------------------------------------------------------- database reads (ww_app in the org's scope)

    public static Task<JsonObject> PmRowAsync(TestDatabase fx, Guid org, Guid id) =>
        R6aQa.RowAsync(fx, org, "SELECT to_jsonb(p)::text FROM app.pm_schedule p WHERE id = @id", id);

    public static Task<long> PmRowsAsync(TestDatabase fx, Guid org, Guid id) => fx.CountAsync(org, "SELECT count(*) FROM app.pm_schedule WHERE id = @p", ("p", id));

    public static Task<long> PmRowsByNameAsync(TestDatabase fx, Guid org, string name) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pm_schedule WHERE lower(name) = lower(@n)", ("n", name));

    public static Task<long> InstanceRowsAsync(TestDatabase fx, Guid org, Guid pm, string? state = null) =>
        state is null
            ? fx.CountAsync(org, "SELECT count(*) FROM app.pm_instance WHERE pm_schedule_id = @p", ("p", pm))
            : fx.CountAsync(org, "SELECT count(*) FROM app.pm_instance WHERE pm_schedule_id = @p AND state = @s", ("p", pm), ("s", state));

    public static Task<long> TriggerRowsAsync(TestDatabase fx, Guid org, Guid pm, bool? active = null) =>
        active is null
            ? fx.CountAsync(org, "SELECT count(*) FROM app.pm_trigger WHERE pm_schedule_id = @p", ("p", pm))
            : fx.CountAsync(org, "SELECT count(*) FROM app.pm_trigger WHERE pm_schedule_id = @p AND active = @a", ("p", pm), ("a", active.Value));

    public static Task<long> ProposalRowsAsync(TestDatabase fx, Guid org, Guid pm, string? state = null) =>
        state is null
            ? fx.CountAsync(org, "SELECT count(*) FROM app.pm_change_proposal WHERE pm_schedule_id = @p", ("p", pm))
            : fx.CountAsync(org, "SELECT count(*) FROM app.pm_change_proposal WHERE pm_schedule_id = @p AND state = @s", ("p", pm), ("s", state));

    public static Task<long> VersionRowsAsync(TestDatabase fx, Guid org, Guid pm) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pm_schedule_version WHERE pm_schedule_id = @p", ("p", pm));

    public static Task<long> CycleRowsAsync(TestDatabase fx, Guid org, Guid pm) => fx.CountAsync(org, "SELECT count(*) FROM app.pm_cycle WHERE pm_schedule_id = @p", ("p", pm));

    public static Task<string> ProposalStateAsync(TestDatabase fx, Guid org, Guid proposal) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.pm_change_proposal WHERE id = @id", ("id", proposal)));

    private const string Family = """
        (entity_id = @p
         OR entity_id IN (SELECT id FROM app.pm_trigger WHERE pm_schedule_id = @p)
         OR entity_id IN (SELECT id FROM app.pm_target WHERE pm_schedule_id = @p)
         OR entity_id IN (SELECT id FROM app.pm_instance WHERE pm_schedule_id = @p)
         OR entity_id IN (SELECT id FROM app.pm_change_proposal WHERE pm_schedule_id = @p)
         OR entity_id IN (SELECT id FROM app.pm_schedule_version WHERE pm_schedule_id = @p))
        """;

    /// <summary>Audit rows of <paramref name="action"/> on the PM or one of its child rows (B2).</summary>
    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid pm) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND {Family}", ("a", action), ("p", pm));

    /// <summary>Every audit row whose action starts with scheduling. on the PM family.</summary>
    public static Task<long> AuditTotalAsync(TestDatabase fx, Guid org, Guid pm) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action LIKE 'scheduling.%' AND {Family}", ("p", pm));

    /// <summary>Audit rows of an action on the PM family written by one actor with one actor kind.</summary>
    public static Task<long> AuditByAsync(TestDatabase fx, Guid org, string action, Guid pm, Guid actor, string actorKind = "user") =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u AND actor_kind = @k AND {Family}",
            ("a", action), ("p", pm), ("u", actor), ("k", actorKind));

    /// <summary>old_value, new_value, reason and actor kind of every row of an action on the PM family, as one text (value checks without fixing key names).</summary>
    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid pm) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"""
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || actor_kind, ' | '), '')
            FROM audit.audit_event WHERE action = @a AND {Family}
            """, ("a", action), ("p", pm)));

    // ------------------------------------------------------------------------------------------- set-up SQL (A4)

    /// <summary>Links an existing order to the PM the way the R3 generator will (pm_schedule_id set); set-up only.</summary>
    public static Task<int> LinkOrderAsync(TestDatabase fx, Guid wo, Guid pm) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET pm_schedule_id = @p WHERE id = @w", ("p", pm), ("w", wo));

    /// <summary>Moves every instance's due dates of a PM back (the PM "sat suspended" over those dates); set-up only.</summary>
    public static Task<int> BackdateInstancesAsync(TestDatabase fx, Guid pm, DateOnly nextDue) =>
        fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.pm_instance SET next_due_local_date = @d, effective_due_local_date = @d WHERE pm_schedule_id = @p", ("d", nextDue), ("p", pm));

    // ------------------------------------------------------------------------------------------- responses

    /// <summary>The duplicate-name refusal: 409 pm_name_taken or 422 on "name" (the brief accepts either).</summary>
    public static async Task NameTakenAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        if (res.StatusCode == HttpStatusCode.Conflict)
        {
            Assert.True((string?)(JsonNode.Parse(text) as JsonObject)?["code"] == "pm_name_taken", $"{what}: expected code pm_name_taken: {text}");
            return;
        }

        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"{what}: expected 409 pm_name_taken or 422 name, got {(int)res.StatusCode}: {text}");
        Assert.True((JsonNode.Parse(text) as JsonObject)?["errors"]?["name"] is not null, $"{what}: expected a field error on name: {text}");
    }

    /// <summary>A stale row version: 412 (spec 2.6) or 409 (the brief accepts either).</summary>
    public static async Task StaleAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict, $"{what}: expected 412 or 409, got {(int)res.StatusCode}: {text}");
    }

    public static Task<string> NotFoundAsync(HttpResponseMessage res, string what) => R1b.StatusAsync(res, HttpStatusCode.NotFound, what);

    public static Task<string> ForbiddenAsync(HttpResponseMessage res, string what) => R1b.StatusAsync(res, HttpStatusCode.Forbidden, what);
}
