using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R6a QA helpers (planning: schedule command PLN-01/PLN-02, board read PLN-01, availability and capacity PLN-03, frozen week PLN-04,
/// closes of PLN-14 AC3 and PLN-10 AC4; Functional Spec Planning v1 sections 2, 4, 6, 7.4-7.7, 7.11, 7.12, 8, 10, 13; forks K100-K106 in
/// dev_scratch\briefs\r6a_forks.md). The new routes have no C# DTOs yet: requests are dictionaries (camelCase of the K102-K105 field names),
/// responses JsonNode, tables SQL text with the spec 4.1-4.3 column names (M053 was NOT on disk when these tests were written: names follow the
/// forks and the spec; the Database Engineer's report rules). Assumptions encoded once here (QA; the Developer rules at Gate 4 if they differ),
/// on top of G1-G6 (R3Support), B1-B5 (R2Support), R1-R5 (R4Support):
/// P1. Schedule command body (K102): clientOperationId, assigneeUserId, assigneeTeamId, start, durationHours, reasonCode, reasonText, confirm
///     (guard names), notifyAssignee, rowVersion, moveKind. The brief's "reason code?" is sent as <c>reasonCode</c> (a code of the config list
///     Reschedule reason) and the free text as <c>reasonText</c>. Success answers 200 (201 accepted). Refusals carry a top-level "code";
///     a missing reason answers 422 with a field error on reason, reasonCode or reasonText.
/// P2. A missing confirm answers 409 schedule_confirm_required and the body names the unconfirmed guard(s) somewhere in its text (a "guards"
///     list per K102; the test searches the body text so the exact key is the Developer's).
/// P3. Decision rows are read from app.schedule_change (spec 4.1 columns: outcome, from_start, to_start, from_end, to_end, move_kind, guards
///     text[], guard_result, later_than_original, reason_code, reason_text, break_in, override, actor_user_id, actor_kind). Audit rows of the
///     scheduling.schedulechange.* and scheduling.schedulefreeze.breakin events are counted "about the order": entity_id is the order, one of
///     its schedule_change rows, or the payload names the order id (<see cref="OrderAuditAsync"/>), so the entity choice is the Developer's.
/// P4. The hard maximum a move is checked against is the PM instance's latest allowed date: set-up writes pm_instance.hard_max_due_local_date
///     and the order's pm_cycle.hard_max_local_date as the database superuser with triggers off (the R1b A4 pattern). Warn mode is the
///     existing pm_schedule.hard_max_action (ruling K109; set through the PM input field hardMaxAction, <see cref="SetHardMaxModeAsync"/>
///     re-asserts it). The cycle's frozen flag is the existing pm_cycle.frozen_flag (K109).
/// P5. Rule and import moves (SC10) have no HTTP route: they are driven through the Scheduling service by reflection (a public method
///     ScheduleAsync(Guid workOrderId, &lt;command&gt;, CancellationToken) in Wrenchwell.Modules.Scheduling, the command built from the same JSON body)
///     in a scope whose ActorContext is the rule actor (<see cref="ScheduleAsActorAsync"/>).
/// P6. Availability body (K104): userId, kind (working_hours | leave), siteId, effectiveFrom, effectiveTo (working hours only; null for leave,
///     ck_person_availability_kind), weeklyPattern (a JSON object - M053 requires an object - keyed by lower-case weekday name, each a list of
///     {start, end} HH:mm periods), leaveType (a code of Leave type), startsLocal / endsLocal (local date-times without zone, leave only),
///     reasonText. Create answers 201 (200 accepted). Decision rows carry actor_kind human | system | rule | import (M053).
/// P7. Board (K103): capacity per column is either an array aligned with "columns" or an object keyed by the column's local date; both are read
///     by <see cref="CapacityOn"/>. A card flagged by leave over booked work carries a boolean property whose name contains "leave" (K104 does
///     not name it: contract gap reported).
/// P8. Freeze rule storage (M053, ruling K109): one app.site_freeze_rule row per site (enabled, freeze_weekday, freeze_local_time,
///     lead_weeks, week_start_day, effective_from), written by SQL until a route exists (<see cref="EnableFreezeAsync"/>). The values
///     written are the scheduling.freeze / scheduling.board defaults (thursday, 15:00, 1 week, monday).
/// P9. The freeze moment of the week starting Monday W is the rule weekday of the week before at the local time: W - 4 days at 15:00 site-local
///     (<see cref="FreezeAt"/>), resolved DST-correct with SiteDateMath. The freeze job is driven with the shared shifted clock: the PM sweep
///     (K105 "the PM sweep's org loop") and every job type whose name contains "Freeze" with a RunForOrganizationAsync method
///     (<see cref="FreezeJobAsync"/>), so either placement satisfies the tests. Every freezing test owns its organization (G1).
/// P10. Freeze routes take the week as yyyy-MM-dd; thaw body {reason, rowVersion}; freeze now body {clientOperationId}. IScheduleFreezePoint's
///     week argument is the week's first local date.
/// </summary>
public static class R6a
{
    public const string Sched = "/api/v1/scheduling";
    public const string WoBase = Sched + "/work-orders";
    public const string Board = Sched + "/board";
    public const string Availability = Sched + "/availability";
    public const string Freeze = Sched + "/freeze";
    public const string Chicago = R1b.Chicago;
    public const string Auckland = R1b.Auckland;

    // codes (K102)
    public const string NotSchedulable = "wo_not_schedulable";
    public const string HardMaxBlockedCode = "schedule_hard_max_blocked";
    public const string ConfirmRequired = "schedule_confirm_required";

    // guards (spec 4.1)
    public const string GHardMaxBlocked = "hard_max_blocked";
    public const string GHardMaxWarned = "hard_max_warned";
    public const string GFrozen = "frozen_week_confirmed";
    public const string GCapacity = "capacity_warned";
    public const string GLeave = "leave_overlap_confirmed";

    // notification types (K100)
    public const string NChanged = "schedule_changed";
    public const string NBreakIn = "schedule_break_in";
    public const string NLeaveOverlap = "schedule_leave_overlap";

    // existing events
    public const string WoScheduled = "workorders.workorder.scheduled";
    public const string WoUnscheduled = "workorders.workorder.unscheduled";
    public const string ExportCreated = SchedulingEvents.ExportCreated;

    public const string Citation = "QA synthetic rule 4.2.1 (not a real authority)";

    // ------------------------------------------------------------------------------------------- context and users

    /// <summary>The R2 PM context (WoQa context, a job plan, both sites in America/Chicago).</summary>
    public static Task<R2Pm.Ctx> CtxAsync(TestDatabase fx, string key) => R2Pm.SetupAsync(fx, key);

    public static Task<R3bQa.U> UserAsync(TestDatabase fx, R2Pm.Ctx c, string role, string who, params Guid[] sites) => R2Pm.UserAsync(fx, c, role, who, sites);

    public static Task<R3bQa.U> RoleUserAsync(TestDatabase fx, R2Pm.Ctx c, string who, params string[] permissions) => R3bQa.RoleUserAsync(fx, c.X, who, permissions);

    /// <summary>An integer value of a rule set as the application reads it (RuleLookup, as of today).</summary>
    public static Task<int> RuleIntAsync(TestDatabase fx, Guid org, string set, string key) =>
        fx.RunAsync(org, async sp => await sp.GetRequiredService<RuleLookup>().IntAsync(set, key));

    // ------------------------------------------------------------------------------------------- dates

    public static DateOnly Today(string zone = Chicago) => R1b.LocalToday(zone);

    public static string Day(DateOnly d) => R1b.Day(d);

    public static DateTimeOffset At(DateOnly date, int hour, int minute = 0, string zone = Chicago) => R3Pm.At(zone, date, hour, minute);

    public static DateOnly LocalDate(DateTimeOffset instant, string zone = Chicago) => Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(instant, zone);

    public static DateOnly NextWeekday(DateOnly from, DayOfWeek day) => R3Pm.NextWeekday(from, day);

    /// <summary>The Monday on or before <paramref name="d"/>.</summary>
    public static DateOnly MondayOf(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    /// <summary>The first Monday at least <paramref name="days"/> days after today (Chicago).</summary>
    public static DateOnly FutureMonday(int days = 21, string zone = Chicago) => NextWeekday(Today(zone).AddDays(days), DayOfWeek.Monday);

    /// <summary>P9: the freeze moment of the week starting <paramref name="weekStart"/> (Thursday before, 15:00 site-local).</summary>
    public static DateTimeOffset FreezeAt(DateOnly weekStart, string zone = Chicago) => At(weekStart.AddDays(-4), 15, 0, zone);

    public static DateTimeOffset Instant(JsonNode? n) => DateTimeOffset.Parse((string)n!, CultureInfo.InvariantCulture);

    public static DateTimeOffset? InstantN(JsonNode? n) => n is null ? null : Instant(n);

    // ------------------------------------------------------------------------------------------- orders (Run 3 routes)

    /// <summary>
    /// A new order (corrective, routine priority, Room 1 plain asset unless given) driven to Approved (unscheduled: it sits in the tray) as the
    /// administrator; <paramref name="hours"/> is estimated_hours (null = no estimate). Returns its id.
    /// </summary>
    public static async Task<Guid> OrderAsync(R2Pm.Ctx c, decimal? hours = 3m, Guid? type = null, Guid? priority = null, bool? planned = null, string? title = null,
        bool site2 = false)
    {
        var body = WoQa.NewWo(c.X, title: title ?? "Replace seal on transfer pump 2 (QA R6a)", type: type ?? c.X.TypeCorrective, priority: priority,
            location: site2 ? c.X.S.Site2Room : null, assets: site2 ? new[] { c.X.Site2Asset } : null, estimatedHours: hours);
        body["plannedWork"] = planned;
        var id = WoQa.Id(await WoQa.CreateOkAsync(c.Admin, body));
        var status = (string?)(await WoQa.ViewAsync(c.Admin, id))["status"];
        if (status is "draft" or "pending_approval") await WoQa.StepAsync(c.Admin, id, "approve");
        return id;
    }

    /// <summary>Approves a (generated) order when it is Draft or Pending approval so it can be scheduled.</summary>
    public static async Task ApprovedAsync(ApiClient admin, Guid wo)
    {
        var status = (string?)(await WoQa.ViewAsync(admin, wo))["status"];
        if (status is "draft" or "pending_approval") await WoQa.StepAsync(admin, wo, "approve");
    }

    public static Task<JsonObject> OrderRowAsync(TestDatabase fx, Guid org, Guid wo) => R6aQa.OrderRowAsync(fx, org, wo);

    public static Task<int> RvAsync(ApiClient c, Guid wo) => R3bQa.RvAsync(c, wo);

    // ------------------------------------------------------------------------------------------- schedule command (K102)

    public static Dictionary<string, object?> Body(DateTimeOffset start, int rowVersion, Guid? assignee = null, Guid? team = null, decimal? duration = null, string? reasonCode = null,
        string? reasonText = null, string[]? confirm = null, bool notify = true, string moveKind = "dialog", Guid? op = null) => new()
    {
        ["clientOperationId"] = op ?? Guid.CreateVersion7(), ["assigneeUserId"] = assignee, ["assigneeTeamId"] = team, ["start"] = start, ["durationHours"] = duration,
        ["reasonCode"] = reasonCode, ["reasonText"] = reasonText, ["confirm"] = confirm ?? Array.Empty<string>(), ["notifyAssignee"] = notify, ["rowVersion"] = rowVersion, ["moveKind"] = moveKind,
    };

    public static Task<HttpResponseMessage> ScheduleAsync(ApiClient c, Guid wo, Dictionary<string, object?> body) => c.PostAsync($"{WoBase}/{wo}/schedule", body);

    /// <summary>Schedules with the order's current row version read by <paramref name="reader"/> (default the caller; the administrator when the caller cannot read it).</summary>
    public static async Task<HttpResponseMessage> ScheduleAtAsync(ApiClient c, Guid wo, DateTimeOffset start, Guid? assignee = null, Guid? team = null, decimal? duration = null,
        string? reasonCode = null, string? reasonText = null, string[]? confirm = null, string moveKind = "dialog", ApiClient? reader = null) =>
        await ScheduleAsync(c, wo, Body(start, await RvAsync(reader ?? c, wo), assignee, team, duration, reasonCode, reasonText, confirm, moveKind: moveKind));

    public static async Task<JsonObject> ScheduleOkAsync(ApiClient c, Guid wo, DateTimeOffset start, Guid? assignee = null, Guid? team = null, decimal? duration = null,
        string? reasonCode = null, string? reasonText = null, string[]? confirm = null, string moveKind = "dialog", ApiClient? reader = null) =>
        await OkAsync(await ScheduleAtAsync(c, wo, start, assignee, team, duration, reasonCode, reasonText, confirm, moveKind, reader), "schedule command");

    public static async Task<HttpResponseMessage> UnscheduleAsync(ApiClient c, Guid wo, string? reasonText = null, Guid? op = null, int? rowVersion = null) =>
        await c.PostAsync($"{WoBase}/{wo}/unschedule", new Dictionary<string, object?>
        {
            ["clientOperationId"] = op ?? Guid.CreateVersion7(), ["reasonCode"] = null, ["reasonText"] = reasonText, ["rowVersion"] = rowVersion ?? await RvAsync(c, wo),
        });

    public static Task<HttpResponseMessage> PreviewAsync(ApiClient c, Guid wo, DateTimeOffset start, Guid? assignee = null, decimal? duration = null)
    {
        var q = $"start={Uri.EscapeDataString(start.ToString("O", CultureInfo.InvariantCulture))}";
        if (assignee is { } a) q += $"&assignee={a}";
        if (duration is { } d) q += $"&duration={d.ToString(CultureInfo.InvariantCulture)}";
        return c.GetAsync($"{WoBase}/{wo}/schedule-preview?{q}");
    }

    public static Task<HttpResponseMessage> HistoryAsync(ApiClient c, Guid wo) => c.GetAsync($"{WoBase}/{wo}/schedule-history");

    public static async Task<JsonObject[]> HistoryOkAsync(ApiClient c, Guid wo)
    {
        var res = await HistoryAsync(c, wo);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET schedule history: expected 200, got {(int)res.StatusCode}: {text}");
        return R5Ins.ItemsOf(JsonNode.Parse(text));
    }

    /// <summary>200 (201 accepted) with a JSON object body (or an empty object for an empty body).</summary>
    public static async Task<JsonObject> OkAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"{what}: expected 200/201, got {(int)res.StatusCode}: {text}");
        return string.IsNullOrWhiteSpace(text) ? [] : JsonNode.Parse(text) as JsonObject ?? new JsonObject { ["items"] = JsonNode.Parse(text) };
    }

    /// <summary>P2: 409 schedule_confirm_required whose body names every guard in <paramref name="guards"/>.</summary>
    public static async Task ConfirmRequiredAsync(HttpResponseMessage res, string what, params string[] guards)
    {
        var json = await R1b.CodeAsync(res, HttpStatusCode.Conflict, ConfirmRequired, what);
        var text = json.ToJsonString();
        foreach (var g in guards) Assert.True(text.Contains(g, StringComparison.Ordinal), $"{what}: the refusal names the guard {g}: {text}");
    }

    /// <summary>P1: 422 (400 accepted) with a field error on the reason (reason, reasonCode or reasonText).</summary>
    public static Task<string> ReasonErrorAsync(HttpResponseMessage res, string what) => R1b.FieldErrorAsync(res, what, "reason", "reasonCode", "reasonText");

    /// <summary>A code of the config list Reschedule reason other than "other" (K100 seeds the list).</summary>
    public static async Task<string> ReasonCodeAsync(TestDatabase fx, Guid org)
    {
        var code = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, """
            SELECT v.code FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.name_normalized = 'reschedule reason' AND v.code <> 'other' ORDER BY v.code LIMIT 1
            """));
        Assert.True(code is not null, "the config list Reschedule reason is seeded (K100)");
        return code!;
    }

    /// <summary>The code "vacation" of the config list Leave type (K100), or the first code when the seed names it differently.</summary>
    public static async Task<string> LeaveTypeAsync(TestDatabase fx, Guid org)
    {
        var code = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, """
            SELECT v.code FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.name_normalized = 'leave type' ORDER BY (v.code = 'vacation') DESC, v.code LIMIT 1
            """));
        Assert.True(code is not null, "the config list Leave type is seeded (K100)");
        return code!;
    }

    // ------------------------------------------------------------------------------------------- P5 rule and import moves (reflection)

    /// <summary>Runs the K102 schedule command as <paramref name="kind"/> (rule) through the Scheduling service (P5); returns the result object.</summary>
    public static async Task<object?> ScheduleAsActorAsync(TestDatabase fx, Guid org, Guid wo, Dictionary<string, object?> body, ActorKind kind)
    {
        Type? svcType = null;
        MethodInfo? method = null;
        try
        {
            foreach (var t in Assembly.Load("Wrenchwell.Modules.Scheduling").GetTypes().Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true }))
            {
                method = t.GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(m => m.Name == "ScheduleAsync" && m.GetParameters() is { Length: 3 } p
                    && p[0].ParameterType == typeof(Guid) && p[1].ParameterType.IsClass && p[1].ParameterType != typeof(string) && p[2].ParameterType == typeof(CancellationToken)
                    // Developer fix (R6a build): InspectionService.ScheduleAsync(Guid, ScheduleInspection, CancellationToken) has the same shape; the K102 command carries moveKind
                    && p[1].ParameterType.GetProperty("MoveKind") is not null);
                if (method is null) continue;
                svcType = t;
                break;
            }
        }
        catch (ReflectionTypeLoadException)
        {
        }

        Assert.True(svcType is not null && method is not null, "Wrenchwell.Modules.Scheduling has no public ScheduleAsync(Guid, <command>, CancellationToken) (K102 schedule command; P5 rule/import seam)");
        var type = svcType!;
        var mi = method!;
        var cmd = JsonSerializer.Deserialize(JsonSerializer.Serialize(body), mi.GetParameters()[1].ParameterType, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return await fx.RunAsync<object?>(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorId = SystemActor.Id;
            actor.ActorKind = kind;
            actor.ActorName = $"{SystemActor.Name} (qa {kind})";
            actor.Source = "job";
            var svc = sp.GetService(type) ?? ActivatorUtilities.CreateInstance(sp, type);
            var task = (Task)mi.Invoke(svc, [wo, cmd, CancellationToken.None])!;
            await task;
            return task.GetType().IsGenericType ? task.GetType().GetProperty("Result")?.GetValue(task) : null;
        });
    }

    // ------------------------------------------------------------------------------------------- decision rows and audit (P3)

    private static async Task<JsonObject[]> RowsAsync(TestDatabase fx, Guid org, string sql, params (string Name, object? Value)[] p) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, sql, p))).Select(t => (JsonNode.Parse(t) as JsonObject)!)];

    public static Task<JsonObject[]> ChangesAsync(TestDatabase fx, Guid org, Guid wo) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.schedule_change x WHERE work_order_id = @w ORDER BY created_at, id", ("w", wo));

    public static async Task<long> ChangeCountAsync(TestDatabase fx, Guid org, Guid wo, string? outcome = null) =>
        outcome is null
            ? await fx.CountAsync(org, "SELECT count(*) FROM app.schedule_change WHERE work_order_id = @w", ("w", wo))
            : await fx.CountAsync(org, "SELECT count(*) FROM app.schedule_change WHERE work_order_id = @w AND outcome = @o", ("w", wo), ("o", outcome));

    public static string[] Guards(JsonObject change) => change["guards"] is JsonArray a ? [.. a.Select(g => (string)g!)] : [];

    public static string? S(JsonObject o, string key) => (string?)o[key];

    public static bool B(JsonObject o, string key) => (bool?)o[key] ?? false;

    public static bool? Bn(JsonObject o, string key) => (bool?)o[key];

    private const string AboutOrder = """
        (entity_id = @w
         OR entity_id IN (SELECT id FROM app.schedule_change WHERE work_order_id = @w)
         OR coalesce(new_value::text, '') LIKE '%' || @ws || '%')
        """;

    /// <summary>Audit rows of <paramref name="action"/> about one order (P3).</summary>
    public static Task<long> OrderAuditAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND {AboutOrder}", ("a", action), ("w", wo), ("ws", wo.ToString()));

    public static Task<long> OrderAuditByKindAsync(TestDatabase fx, Guid org, string action, Guid wo, string kind) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_kind = @k AND {AboutOrder}", ("a", action), ("k", kind), ("w", wo),
            ("ws", wo.ToString()));

    public static Task<string> OrderAuditTextAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"""
            SELECT coalesce(string_agg(coalesce(entity_type, '') || ' ' || coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || actor_kind, ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action = @a AND {AboutOrder}
            """, ("a", action), ("w", wo), ("ws", wo.ToString())));

    /// <summary>Every audit row of the organization whose action starts with "scheduling.schedulechange." or is a work order (un)schedule, about the order.</summary>
    public static Task<long> AnyScheduleAuditAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, $"""
            SELECT count(*) FROM audit.audit_event
            WHERE (action LIKE 'scheduling.schedulechange.%' OR action LIKE 'scheduling.schedulefreeze.%' OR action IN ('{WoScheduled}', '{WoUnscheduled}')) AND {AboutOrder}
            """, ("w", wo), ("ws", wo.ToString()));

    public static Task<long> OrgAuditAsync(TestDatabase fx, Guid org, string action) => R5Ins.OrgAuditAsync(fx, org, action);

    public static Task<JsonObject[]> NoticesAsync(TestDatabase fx, Guid org, Guid user, string type) => R3Pm.NotificationsAsync(fx, org, user, type);

    /// <summary>Notification rows of a type in the organization, grouped per recipient.</summary>
    public static async Task<Dictionary<Guid, long>> NoticesPerRecipientAsync(TestDatabase fx, Guid org, string type) =>
        (await RowsAsync(fx, org, """
            SELECT jsonb_build_object('r', n.recipient_user_id)::text FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t
            """, ("t", type))).GroupBy(r => Guid.Parse((string)r["r"]!)).ToDictionary(g => g.Key, g => (long)g.Count());

    // ------------------------------------------------------------------------------------------- PM orders (sweep) and the hard maximum (P4)

    /// <summary>
    /// A regulated PM (hard maximum 12 months, synthetic citation, monthly due today + 5, lead 14) on a new asset, activated by the second
    /// administrator and swept now; <paramref name="warn"/> sets hardMaxAction warn. Returns (pm, order, view name). The order is approved.
    /// </summary>
    public static async Task<(Guid Pm, Guid Wo, string Name)> PmOrderAsync(TestDatabase fx, R2Pm.Ctx c, bool warn = false, bool regulated = true, int dueIn = 5)
    {
        var asset = await R3Pm.NewAssetAsync(c);
        var body = R3Pm.Body(c, asset, R2Pm.Monthly(R2Pm.Today.AddDays(dueIn)), lead: 14, regulated: regulated);
        if (warn) body["hardMaxAction"] = "warn";
        var name = (string)body["name"]!;
        var view = await R3Pm.ActivateAsync(fx, c, body);
        var pm = R1b.Id(view);
        if (warn) await SetHardMaxModeAsync(fx, pm, "warn");
        await R4Pm.SweepAsync(c.Org);
        var orders = await R3Pm.OrdersAsync(fx, c.Org, pm);
        Assert.True(orders.Length > 0, "the sweep generated the PM's order");
        var wo = Guid.Parse((string)orders[0]["id"]!);
        await ApprovedAsync(c.Admin, wo);
        return (pm, wo, name);
    }

    /// <summary>P4: pm_schedule.hard_max_action (K109; set-up only).</summary>
    public static Task<int> SetHardMaxModeAsync(TestDatabase fx, Guid pm, string mode) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_schedule SET hard_max_action = @m WHERE id = @p", ("m", mode), ("p", pm));

    /// <summary>P4: the latest allowed date of the order's PM instance and cycle (set-up only).</summary>
    public static async Task SetHardMaxAsync(TestDatabase fx, Guid org, Guid wo, DateOnly hardMax)
    {
        var row = await OrderRowAsync(fx, org, wo);
        var cycle = Guid.Parse((string)row["pm_cycle_id"]!);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_cycle SET hard_max_local_date = @d WHERE id = @c", ("d", hardMax), ("c", cycle));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_instance SET hard_max_due_local_date = @d WHERE id = (SELECT instance_id FROM app.pm_cycle WHERE id = @c)",
            ("d", hardMax), ("c", cycle));
    }

    public static async Task<DateOnly?> InstanceHardMaxAsync(TestDatabase fx, Guid org, Guid pm)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, "SELECT hard_max_due_local_date::text FROM app.pm_instance WHERE pm_schedule_id = @p ORDER BY created_at LIMIT 1", ("p", pm)));
        return text is null ? null : DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------------------------------- board (K103)

    public static Task<HttpResponseMessage> BoardAsync(ApiClient c, string view, DateOnly date, string rows, Guid site) =>
        c.GetAsync($"{Board}?view={view}&date={Day(date)}&rows={rows}&siteId={site}");

    public static async Task<JsonObject> BoardOkAsync(ApiClient c, string view, DateOnly date, string rows, Guid site) =>
        await R1b.OkAsync(await BoardAsync(c, view, date, rows, site), $"GET board {view} {rows}");

    public static JsonObject[] Cards(JsonObject board) => R1b.Items(board, "cards");

    public static JsonObject[] Tray(JsonObject board) => R1b.Items(board, "tray");

    public static JsonObject[] Rows(JsonObject board) => R1b.Items(board, "rows");

    public static string[] ColumnKeys(JsonObject board) =>
        board["columns"] is JsonArray a
            ? [.. a.Select(n => n is JsonObject o ? (string?)(o["date"] ?? o["key"] ?? o["label"]) ?? o.ToJsonString() : n!.ToJsonString().Trim('"'))]
            : [];

    public static JsonObject? CardOf(JsonObject board, Guid wo) => Cards(board).FirstOrDefault(x => S(x, "workOrderId") == wo.ToString());

    public static JsonObject? TrayCardOf(JsonObject board, Guid wo) => Tray(board).FirstOrDefault(x => S(x, "workOrderId") == wo.ToString());

    public static JsonObject? RowOf(JsonObject board, Guid key) => Rows(board).FirstOrDefault(r => S(r, "key") == key.ToString());

    /// <summary>P7: the capacity cell of <paramref name="row"/> on the local date <paramref name="day"/>.</summary>
    public static JsonObject? CapacityOn(JsonObject board, JsonObject row, DateOnly day)
    {
        var key = Day(day);
        switch (row["capacity"])
        {
            case JsonObject o:
                return o[key] as JsonObject ?? o.FirstOrDefault(kv => kv.Key.StartsWith(key, StringComparison.Ordinal)).Value as JsonObject;
            case JsonArray a:
                var tagged = a.OfType<JsonObject>().FirstOrDefault(x => ((string?)(x["date"] ?? x["column"] ?? x["key"]))?.StartsWith(key, StringComparison.Ordinal) == true);
                if (tagged is not null) return tagged;
                var i = Array.FindIndex(ColumnKeys(board), k => k.StartsWith(key, StringComparison.Ordinal));
                return i >= 0 && i < a.Count ? a[i] as JsonObject : null;
            default:
                return null;
        }
    }

    public static decimal Hours(JsonObject cell, string key) => R4Pm.Dec(cell[key]);

    // ------------------------------------------------------------------------------------------- availability (K104, P6)

    /// <summary>A working-hours template: Monday to Friday 08:00-16:00 (8 h a day) unless <paramref name="days"/> is given.</summary>
    public static Dictionary<string, object?> WorkingHours(Guid user, Guid? site, DateOnly from, DateOnly? to = null, IEnumerable<DayOfWeek>? days = null, string start = "08:00",
        string end = "16:00") => new()
    {
        ["userId"] = user, ["kind"] = "working_hours", ["siteId"] = site, ["effectiveFrom"] = Day(from), ["effectiveTo"] = to is { } t ? Day(t) : null,
        ["weeklyPattern"] = (days ?? new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
            .ToDictionary(d => d.ToString().ToLowerInvariant(), d => (object?)new[] { new Dictionary<string, object?> { ["start"] = start, ["end"] = end } }),
        ["leaveType"] = null, ["startsLocal"] = null, ["endsLocal"] = null, ["reasonText"] = null,
    };

    /// <summary>A whole-day leave entry on <paramref name="day"/> (00:00 to 00:00 of the next day, local).</summary>
    public static Dictionary<string, object?> Leave(Guid user, Guid? site, DateOnly day, string leaveType, string? reason = "Dentist appointment (synthetic)", int days = 1) => new()
    {
        ["userId"] = user, ["kind"] = "leave", ["siteId"] = site, ["effectiveFrom"] = null, ["effectiveTo"] = null, ["weeklyPattern"] = null,
        ["leaveType"] = leaveType, ["startsLocal"] = Day(day) + "T00:00:00", ["endsLocal"] = Day(day.AddDays(days)) + "T00:00:00", ["reasonText"] = reason,
    };

    public static Task<HttpResponseMessage> AddAvailabilityAsync(ApiClient c, Dictionary<string, object?> body) => c.PostAsync(Availability, body);

    public static async Task<JsonObject> AddAvailabilityOkAsync(ApiClient c, Dictionary<string, object?> body) => await OkAsync(await AddAvailabilityAsync(c, body), "add availability");

    public static async Task<Guid> WorkingHoursOkAsync(ApiClient admin, Guid user, Guid site, DateOnly from) =>
        R1b.Id(await AddAvailabilityOkAsync(admin, WorkingHours(user, site, from)));

    public static Task<HttpResponseMessage> ListAvailabilityAsync(ApiClient c, Guid user, DateOnly from, DateOnly to) =>
        c.GetAsync($"{Availability}?userId={user}&from={Day(from)}&to={Day(to)}&includeRemoved=true");

    public static Task<HttpResponseMessage> EditAvailabilityAsync(ApiClient c, Guid id, Dictionary<string, object?> body, int rowVersion)
    {
        var b = new Dictionary<string, object?>(body) { ["rowVersion"] = rowVersion };
        return c.PutAsync($"{Availability}/{id}", b);
    }

    public static Task<HttpResponseMessage> RemoveAvailabilityAsync(ApiClient c, Guid id, string? reason = "Entered for the wrong person (synthetic)") =>
        c.PostAsync($"{Availability}/{id}/remove", new Dictionary<string, object?> { ["reason"] = reason });

    public static Task<JsonObject> AvailabilityRowAsync(TestDatabase fx, Guid org, Guid id) =>
        R6aQa.RowAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.person_availability x WHERE id = @id", id);

    public static Task<long> AvailabilityCountAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.person_availability WHERE user_id = @u", ("u", user));

    public static Task<long> EntityAuditAsync(TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", entity));

    public static Task<string> EntityAuditTextAsync(TestDatabase fx, Guid org, string action, Guid entity) => R5Ins.InsAuditTextAsync(fx, org, action, entity);

    // ------------------------------------------------------------------------------------------- freeze (K105, P8-P10)

    /// <summary>P8: the site opts in to the freeze (one SQL text to align with M053; set-up only).</summary>
    public static Task<int> EnableFreezeAsync(TestDatabase fx, Guid org, Guid site) =>
        fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.site_freeze_rule (org_id, id, site_id, enabled, freeze_weekday, freeze_local_time, lead_weeks, week_start_day, effective_from, created_by, updated_by)
            VALUES (@o, @id, @s, true, 'thursday', TIME '15:00', 1, 'monday', DATE '2020-01-01', @a, @a)
            """, ("o", org), ("id", Guid.CreateVersion7()), ("s", site), ("a", SystemActor.Id));

    private static readonly object JobGate = new();
    private static ServiceProvider? _jobs;

    private static ServiceProvider Jobs
    {
        get
        {
            lock (JobGate)
            {
                if (_jobs is not null) return _jobs;
                var services = new ServiceCollection();
                services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddFilter("Microsoft", LogLevel.Warning).AddFilter("Npgsql", LogLevel.Warning).AddProvider(R3Pm.Logs));
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-r6a-freeze");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(R1bQa.Shifted);
                services.AddSingleton<IPmPartsEvents>(R4Pm.Parts);
                _jobs = services.BuildServiceProvider();
                return _jobs;
            }
        }
    }

    private static List<Type> JobTypes(Func<Type, bool> match)
    {
        var found = new List<Type>();
        foreach (var asm in new[] { "Wrenchwell.Hosting", "Wrenchwell.Modules.Scheduling" })
        {
            try
            {
                found.AddRange(Assembly.Load(asm).GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && match(t)
                    && t.GetMethods(BindingFlags.Public | BindingFlags.Instance).Any(m => m.Name == "RunForOrganizationAsync")));
            }
            catch (FileNotFoundException)
            {
            }
            catch (ReflectionTypeLoadException)
            {
            }
        }

        return found;
    }

    private static async Task InvokeAsync(Type type, Guid org)
    {
        var m = type.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(bool), typeof(CancellationToken)]);
        object[] args = [org, true, CancellationToken.None];
        if (m is null)
        {
            m = type.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
            args = [org, CancellationToken.None];
        }

        Assert.True(m is not null, $"{type.Name} has no RunForOrganizationAsync(Guid[, bool], CancellationToken)");
        await using var scope = Jobs.CreateAsyncScope();
        var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
        await (Task)m!.Invoke(job, args)!;
    }

    /// <summary>P9: one run of the freeze job(s) for one organization with the clock at <paramref name="at"/>: the PM sweep, then every *Freeze* job type.</summary>
    public static async Task FreezeJobAsync(Guid org, DateTimeOffset at)
    {
        R1bQa.Shifted.Shift = at - DateTimeOffset.UtcNow;
        try
        {
            var sweep = JobTypes(t => t.Name == "PmGenerationJobs");
            Assert.True(sweep.Count > 0, "PmGenerationJobs exists");
            foreach (var t in sweep) await InvokeAsync(t, org);
            foreach (var t in JobTypes(t => t.Name.Contains("Freeze", StringComparison.OrdinalIgnoreCase))) await InvokeAsync(t, org);
        }
        finally
        {
            R1bQa.Shifted.Shift = TimeSpan.Zero;
        }
    }

    public static Task<HttpResponseMessage> FreezeViewAsync(ApiClient c, Guid site) => c.GetAsync($"{Freeze}?siteId={site}");

    public static async Task<JsonObject> FreezeViewOkAsync(ApiClient c, Guid site) => await R1b.OkAsync(await FreezeViewAsync(c, site), "GET freeze");

    public static Task<HttpResponseMessage> FreezeNowAsync(ApiClient c, Guid site, DateOnly weekStart) =>
        c.PostAsync($"{Freeze}/{site}/{Day(weekStart)}/freeze", new Dictionary<string, object?> { ["clientOperationId"] = Guid.CreateVersion7() });

    public static async Task<HttpResponseMessage> ThawAsync(TestDatabase fx, Guid org, ApiClient c, Guid site, DateOnly weekStart, string? reason)
    {
        var row = await FreezeRowAsync(fx, org, site, weekStart);
        return await c.PostAsync($"{Freeze}/{site}/{Day(weekStart)}/thaw", new Dictionary<string, object?>
        {
            ["reason"] = reason, ["rowVersion"] = row.Count > 0 ? (int?)row["row_version"] : null, ["clientOperationId"] = Guid.CreateVersion7(),
        });
    }

    public static Task<HttpResponseMessage> BreakinsCsvAsync(ApiClient c, Guid site) => c.GetAsync($"{Freeze}/breakins.csv?siteId={site}");

    public static Task<JsonObject> FreezeRowAsync(TestDatabase fx, Guid org, Guid site, DateOnly weekStart) =>
        fx.AsAppAsync(org, async c =>
        {
            var t = await Sql.ScalarAsync<string?>(c, "SELECT to_jsonb(f)::text FROM app.schedule_freeze f WHERE site_id = @s AND week_start = @w", ("s", site), ("w", weekStart));
            return t is null ? new JsonObject() : (JsonNode.Parse(t) as JsonObject)!;
        });

    public static Task<long> FreezeRowCountAsync(TestDatabase fx, Guid org, Guid site) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.schedule_freeze WHERE site_id = @s", ("s", site));

    public static async Task<Guid[]> SnapshotAsync(TestDatabase fx, Guid org, Guid freeze) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT work_order_id::text FROM app.schedule_freeze_item WHERE freeze_id = @f", ("f", freeze))))
            .Select(s => Guid.Parse(s.Trim('"')))];

    public static Task<long> FreezeAuditAsync(TestDatabase fx, Guid org, string action, Guid freeze) => EntityAuditAsync(fx, org, action, freeze);

    public static Task<long> FreezeAuditByKindAsync(TestDatabase fx, Guid org, string action, Guid freeze, string kind) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e AND actor_kind = @k", ("a", action), ("e", freeze), ("k", kind));

    /// <summary>IScheduleFreezePoint as the application resolves it (the org's scope).</summary>
    public static Task<DateTimeOffset?> FreezePointAsync(TestDatabase fx, Guid org, Guid site, DateOnly week) =>
        fx.RunAsync(org, sp => sp.GetRequiredService<IScheduleFreezePoint>().FreezePointAsync(site, week));

    /// <summary>
    /// Enables the freeze at <paramref name="site"/> (once per test: the caller owns the organization) and runs the job just after the freeze
    /// moment of <paramref name="weekStart"/> (twice: creating the Open row and freezing it may take two cycles); returns the Frozen row.
    /// </summary>
    public static async Task<JsonObject> FrozenWeekAsync(TestDatabase fx, Guid org, Guid site, DateOnly weekStart, string zone = Chicago, bool enable = true)
    {
        if (enable) await EnableFreezeAsync(fx, org, site);
        var at = FreezeAt(weekStart, zone).AddHours(1);
        await FreezeJobAsync(org, at);
        await FreezeJobAsync(org, at.AddMinutes(1));
        var row = await FreezeRowAsync(fx, org, site, weekStart);
        Assert.True(row.Count > 0, $"the job created the freeze row of week {Day(weekStart)} at the site (K105 FZ1)");
        Assert.Equal("frozen", S(row, "state"));
        return row;
    }

    /// <summary>The emergency corrective order (type corrective: reactive by type, planned false) used by the break-in tests.</summary>
    public static Task<Guid> EmergencyAsync(R2Pm.Ctx c, decimal hours = 2m) =>
        OrderAsync(c, hours, c.X.TypeCorrective, c.X.PrioEmergency, planned: false, title: "Burst pipe in the boiler room (QA R6a)");

    /// <summary>CSV export answered 200 text/csv; returns the text.</summary>
    public static async Task<string> CsvOkAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200, got {(int)res.StatusCode}: {text}");
        Assert.True(res.Content.Headers.ContentType?.MediaType == "text/csv", $"{what}: expected text/csv, got {res.Content.Headers.ContentType}");
        return text;
    }
}
