using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R6b QA helpers (planning: backlog PLN-05, readiness PLN-06, My day PLN-07, print and CSV PLN-11, crafts PLN-15, digests K124 and the
/// R6a gaps K125; Functional Spec Planning v1 sections 2, 5, 7.3, 7.6, 7.8-7.10, 7.12, 8, 13; forks K118-K126 in dev_scratch\briefs\r6b_forks.md).
/// The new routes have no C# DTOs yet: requests are dictionaries, responses JsonNode, tables SQL text (M054 was NOT on disk when these tests
/// were written: names follow K119 and the spec; the Database Engineer's report rules). Assumptions encoded once here (QA; the Developer rules
/// at Gate 4 if they differ), on top of P1-P10 (R6aSupport), G1-G6 (R3Support), B1-B5 (R2Support):
/// Q1. Backlog (K120): GET /scheduling/backlog?tab=&amp;site=&amp;... answers {items, total, counts{ready, planned, onHold}}; an item's id is
///     workOrderId; readiness is {overall, reasons[]}; agingBucket is a text naming the bucket's bounds in days (spec 5 "0-7, 8-14, 15-30,
///     over 30"), so with the organization's own buckets [2, 5, 9] an item aged 4 days names 5 and never a default bound (7, 14, 30). The
///     age is today minus plannedLocalDate (site-local days, never negative). The Ready tab lists exactly the Ready orders; the Planned tab
///     lists every not-ready open order (spec 7.3 "Planned (not yet ready)"; the entry's AC1 "Planned lists all 10" conflicts: reported, the
///     tests assert only the not-ready ones are in Planned); On hold lists on-hold orders. The site filter is "site" (K120).
/// Q2. Readiness (K121): GET /scheduling/work-orders/{id}/readiness answers {overall ready|not_ready|unknown, forced, components[{key, state,
///     reason}]}. An order on an active asset, with a checklist template attached, no required permit, no required qualification, no
///     closed site day: every component ok or not_applicable except parts (unknown, "Parts not checked"). POST .../readiness/force {reason}
///     (scheduling.edit) answers 200 (201 accepted); a missing reason is 422 on "reason". Board cards carry readiness as a text or as an
///     object with "overall" (<see cref="Overall"/> reads both); the schedule preview names the not-ready reason somewhere in its body.
/// Q3. A required permit = a legally required permit template on a safety item of the order's checklist template (Run 3 WOM-27). Its
///     lapse = the permit cancelled (PUT .../permits/{id} status cancelled). "Expires before the scheduled date" = expiresAt the day before.
/// Q4. My day (K122): GET /scheduling/my-day?order=time|location answers {items} (or {groups[{..., items}]}, flattened in order by
///     <see cref="MyDayIds"/>); an explicit order is remembered (person_preference key containing "myday") and a later call without order
///     uses it. A single order of My day is read at GET /scheduling/my-day/{id} (K122 "another person's order id -> 404" names no route:
///     contract gap, QA pick). PM orders assigned to the caller appear when due within lookahead_days_pm even if not scheduled today.
/// Q5. Print CSV (K123): GET /scheduling/print.csv takes the board query (view, date, siteId) plus the backlog filters (site, assignee,
///     ...) and includeCosts=true; the header names a zone column and a UTC column; cost columns have "cost" in their header. The cap notice
///     is a line of the file or a response header mentioning the cap ("cap", "limit", "truncat", "more").
/// Q6. Crafts (K126): a person's primary craft is app.qualification.is_primary (K119), set here by SQL (set-up). Capacity by craft is a
///     top-level array of the board whose key contains "craft"; an entry names the craft (name/label/craft/typeName or the type id) and
///     carries "capacity" in the P7 shapes. Editing crafts (scheduling.availability, PLN-15 AC4) has no route in the forks: QA pick
///     PUT /scheduling/availability/people/{userId}/crafts {primaryQualificationId} and GET of the same path {items[{qualificationId,
///     typeName, primary, retired}]} (contract gap reported).
/// Q7. Digests (K124): the reminder job (R3Pm.RemindAsync, shifted clock) sends schedule_digest_planner / schedule_digest_technician as
///     notifications whose body names the order numbers and "and n more" past digest_max_items; the run time is at least 06:30 site-local.
/// Q8. Organization rule values (set-up) are an approved organization version of the set holding only the overridden keys (RuleLookup
///     answers per key, organization first: <see cref="OrgRulesAsync"/>).
/// Q9. Crew preview (K125): GET .../schedule-preview?start=&amp;team={teamId} carries capacity with the summed hours of the members.
/// </summary>
public static class R6b
{
    public const string Sched = R6a.Sched;
    public const string Backlog = Sched + "/backlog";
    public const string MyDay = Sched + "/my-day";
    public const string PrintCsv = Sched + "/print.csv";
    public const string Crafts = Sched + "/availability/people"; // Q6 QA pick
    public const string Chicago = R6a.Chicago;

    public const string ReadyOverall = "ready";
    public const string NotReadyOverall = "not_ready";
    public const string GQualification = "qualification_warned";

    public const string NNotReady = "schedule_not_ready";
    public const string NDigestPlanner = "schedule_digest_planner";
    public const string NDigestTechnician = "schedule_digest_technician";

    // rule sets (K119)
    public const string RsBacklog = "scheduling.backlog";
    public const string RsMyDay = "scheduling.myday";
    public const string RsExport = "scheduling.export";
    public const string RsDigest = "scheduling.digest";
    public const string RsBoard = "scheduling.board";

    // ------------------------------------------------------------------------------------------- orders

    /// <summary>
    /// A new Approved order (Room 1 plain asset unless given; corrective unless <paramref name="type"/>) carrying the checklist template
    /// <paramref name="template"/> when given (checklist attached, Q2); returns its id.
    /// </summary>
    public static async Task<Guid> OrderAsync(R2Pm.Ctx c, Guid? template = null, decimal? hours = 2m, Guid? asset = null, Guid? location = null, string? title = null,
        bool site2 = false, Guid? type = null, Guid? priority = null)
    {
        Guid[]? assets = site2 ? new[] { c.X.Site2Asset } : asset is { } a ? new[] { a } : null;
        var body = WoQa.NewWo(c.X, title: title ?? "Replace seal on transfer pump 2 (QA R6b)", type: type ?? c.X.TypeCorrective, priority: priority,
            location: site2 ? c.X.S.Site2Room : location, assets: assets, estimatedHours: hours);
        if (template is { } t) R4aQa.With(body, t);
        var id = WoQa.Id(await WoQa.CreateOkAsync(c.Admin, body));
        await R6a.ApprovedAsync(c.Admin, id);
        return id;
    }

    /// <summary>A published checklist template with one step; with <paramref name="permitTemplate"/> it carries a permit safety item (Q3).</summary>
    public static async Task<Guid> ChecklistAsync(R2Pm.Ctx c, string name = "R6b ready check", (Guid Id, string Name)? permitTemplate = null)
    {
        var safety = permitTemplate is { } p
            ? new[] { R4aQa.Safety("hazard", "Rotating parts"), R4aQa.Safety("permit", p.Name, permitTemplate: p.Id) }
            : new[] { R4aQa.Safety("hazard", "Rotating parts") };
        var (t, _) = await R4bQa.TemplateAsync(c.X, name, [R4aQa.Step("check", "Seal seated")], safety);
        return t;
    }

    /// <summary>A legally required permit template (hard, Q3).</summary>
    public static Task<(Guid Id, string Name)> LegalPermitAsync(R2Pm.Ctx c, string name = "Hot work permit") => R4bQa.PermitTemplateAsync(c.Admin, name, legallyRequired: true);

    /// <summary>An order whose checklist requires the legal permit <paramref name="permit"/> (Q3).</summary>
    public static async Task<Guid> PermitOrderAsync(R2Pm.Ctx c, (Guid Id, string Name) permit, decimal hours = 2m) =>
        await OrderAsync(c, await ChecklistAsync(c, "R6b permit check", permit), hours);

    /// <summary>Adds a current permit of the template to the order, valid until <paramref name="expiresAt"/>; returns its id.</summary>
    public static async Task<Guid> AddPermitAsync(TestDatabase fx, Guid org, ApiClient c, Guid wo, Guid permitTemplate, DateTimeOffset expiresAt, string number = "HW-6001")
    {
        var id = WoQa.Id(await R3.CreatedJsonAsync(await R4bQa.AddPermitAsync(c, wo, R4bQa.PermitBody(permitTemplate, number, issuedAt: DateTimeOffset.UtcNow.AddMinutes(-5), expiresAt: expiresAt))));
        // Run 9 Gate 4 K765 (disclosed): H1 ignores the client times (database clock, expiry = issue + the template's validity hours), so the
        // planning scenario's expiry is set by set-up SQL (was: sent as the client expiresAt)
        await fx.AsAppAsync(org, conn => Sql.ExecAsync(conn,
            "UPDATE app.work_order_permit SET issued_at = clock_timestamp() - interval '5 minutes', expires_at = @e, row_version = row_version + 1 WHERE id = @p",
            ("e", expiresAt.UtcDateTime), ("p", id)), commit: true);
        return id;
    }

    public static async Task<string> NumberAsync(TestDatabase fx, Guid org, Guid wo) => R6a.S(await R6a.OrderRowAsync(fx, org, wo), "number")!;

    /// <summary>Moves the order's creation back so a start in the past is accepted (A4 set-up).</summary>
    public static Task<int> BackdateAsync(TestDatabase fx, Guid wo, int days) => R1b.BackdateOrderAsync(fx, wo, days);

    // ------------------------------------------------------------------------------------------- rule values (Q8)

    /// <summary>The organization's own approved version of <paramref name="set"/> holding the given keys (number, bool, json text), in force since yesterday.</summary>
    public static async Task OrgRulesAsync(TestDatabase fx, R2Pm.Ctx c, string set, params (string Key, object Value)[] values)
    {
        var setId = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, @n, 1, 'QA organization planning rule (synthetic)', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", c.Org), ("id", setId), ("n", set), ("a", c.X.O.Admin2Id), ("c", c.X.O.Org.AdminId));
        foreach (var (key, value) in values)
        {
            var (kind, column, param) = value switch
            {
                bool b => ("bool", "value_bool", (object)b),
                int or decimal or double or long => ("number", "value_number", (object)Convert.ToDecimal(value, CultureInfo.InvariantCulture)),
                _ => ("json", "value_json", (object)JsonSerializer.Serialize(value)),
            };
            var cast = kind == "json" ? "@v::jsonb" : "@v";
            await fx.SuperExecAsync($"""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, {column}, citation, effective_from, created_by, updated_by)
                VALUES (@o, uuidv7(), @s, @k, '{kind}', {cast}, 'QA organization planning rule (synthetic)', current_date - 1, @c, @c)
                """, ("o", c.Org), ("s", setId), ("k", key), ("v", param), ("c", c.X.O.Org.AdminId));
        }
    }

    // ------------------------------------------------------------------------------------------- backlog (K120, Q1)

    public static Task<HttpResponseMessage> BacklogAsync(ApiClient c, string tab, string? query = null) =>
        c.GetAsync($"{Backlog}?tab={tab}" + (string.IsNullOrEmpty(query) ? string.Empty : "&" + query));

    public static async Task<JsonObject> BacklogOkAsync(ApiClient c, string tab, string? query = null) =>
        await R1b.OkAsync(await BacklogAsync(c, tab, query), $"GET backlog {tab} {query}");

    public static JsonObject[] Items(JsonObject page) => R1b.Items(page);

    public static Guid[] Ids(JsonObject page) => [.. Items(page).Select(IdOf)];

    public static Guid IdOf(JsonObject item) => Guid.Parse((string?)item["workOrderId"] ?? (string)item["id"]!);

    public static JsonObject? ItemOf(JsonObject page, Guid wo) => Items(page).FirstOrDefault(i => IdOf(i) == wo);

    public static int Count(JsonObject page, string key) => (int?)page["counts"]?[key] ?? -1;

    public static int Total(JsonObject page) => (int?)page["total"] ?? -1;

    /// <summary>Q1: the bucket text for an age (days) and the rule buckets: its upper bound, or "over" the last bound (returned as the bound).</summary>
    public static int BucketBound(int ageDays, int[] buckets) => buckets.FirstOrDefault(b => ageDays <= b, buckets[^1]);

    // ------------------------------------------------------------------------------------------- readiness (K121, Q2)

    public static string ReadinessPath(Guid wo) => $"{R6a.WoBase}/{wo}/readiness";

    public static Task<HttpResponseMessage> ReadinessAsync(ApiClient c, Guid wo) => c.GetAsync(ReadinessPath(wo));

    public static async Task<JsonObject> ReadinessOkAsync(ApiClient c, Guid wo) => await R1b.OkAsync(await ReadinessAsync(c, wo), "GET readiness");

    public static Task<HttpResponseMessage> ForceAsync(ApiClient c, Guid wo, string? reason = "Parts confirmed by phone with the storeroom (synthetic)") =>
        c.PostAsync(ReadinessPath(wo) + "/force", new Dictionary<string, object?> { ["reason"] = reason });

    public static async Task<JsonObject> ForceOkAsync(ApiClient c, Guid wo, string? reason = "Parts confirmed by phone with the storeroom (synthetic)") =>
        await R6a.OkAsync(await ForceAsync(c, wo, reason), "force ready");

    public static JsonObject[] Components(JsonObject readiness) => R1b.Items(readiness, "components");

    public static JsonObject Component(JsonObject readiness, string key)
    {
        var found = Components(readiness).FirstOrDefault(x => R6a.S(x, "key") == key);
        Assert.True(found is not null, $"readiness lists the component {key}: {readiness.ToJsonString()}");
        return found!;
    }

    /// <summary>The overall readiness of a readiness object, a backlog item's readiness, or a board card's readiness (text or object).</summary>
    public static string? Overall(JsonNode? n) => n switch
    {
        JsonObject o when o["overall"] is not null => (string?)o["overall"],
        JsonObject o when o["readiness"] is not null => Overall(o["readiness"]),
        JsonValue v => (string?)v,
        _ => null,
    };

    // ------------------------------------------------------------------------------------------- My day (K122, Q4)

    public static Task<HttpResponseMessage> MyDayAsync(ApiClient c, string? order = null) => c.GetAsync(MyDay + (order is null ? string.Empty : $"?order={order}"));

    public static async Task<JsonObject> MyDayOkAsync(ApiClient c, string? order = null)
    {
        var res = await MyDayAsync(c, order);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET my day {order}: expected 200, got {(int)res.StatusCode}: {text}");
        var node = JsonNode.Parse(text);
        return node as JsonObject ?? new JsonObject { ["items"] = node };
    }

    /// <summary>Q4: the item objects in answer order (groups flattened in order).</summary>
    public static JsonObject[] MyDayItems(JsonObject page) =>
        page["groups"] is JsonArray g ? [.. g.OfType<JsonObject>().SelectMany(x => R1b.Items(x))] : R5Ins.ItemsOf(page);

    public static Guid[] MyDayIds(JsonObject page) => [.. MyDayItems(page).Select(IdOf)];

    public static Task<HttpResponseMessage> MyDayOneAsync(ApiClient c, Guid wo) => c.GetAsync($"{MyDay}/{wo}");

    // ------------------------------------------------------------------------------------------- print CSV (K123, Q5)

    public static Task<HttpResponseMessage> PrintCsvAsync(ApiClient c, Guid site, DateOnly date, string? extra = null) =>
        c.GetAsync($"{PrintCsv}?view=week&date={R6a.Day(date)}&rows=people&siteId={site}&site={site}" + (string.IsNullOrEmpty(extra) ? string.Empty : "&" + extra));

    public static string[] Lines(string csv) => [.. csv.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(l => l.Length > 0)];

    public static string Header(string csv) => Lines(csv).FirstOrDefault() ?? string.Empty;

    public static Task<string> OrgAuditTextAsync(TestDatabase fx, Guid org, string action) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(entity_type, '') || ' ' || coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action = @a
            """, ("a", action)));

    // ------------------------------------------------------------------------------------------- crafts (K126, Q6)

    /// <summary>A qualification type (craft) and the person's qualification of it (expiring in a year); returns (type id, type name, qualification id).</summary>
    public static async Task<(Guid Type, string Name, Guid Qualification)> CraftAsync(R2Pm.Ctx c, Guid user, string craft)
    {
        var name = $"{craft} {Guid.NewGuid().ToString("N")[..4]}";
        var type = await R3bQa.QualTypeAsync(c.Admin, name);
        // R6b builder edit (data error): R3bQa.QualTypeAsync makes a type that requires an expiry, so the qualification gets one (a year ahead)
        var q = await R3bQa.AddQualAsync(c.Admin, user, type, R6a.Today().AddYears(1));
        return (type, name, q);
    }

    /// <summary>Q6: marks the qualification as the person's primary craft (set-up).</summary>
    public static Task<int> PrimaryAsync(TestDatabase fx, Guid qualification) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.qualification SET is_primary = true WHERE id = @q", ("q", qualification));

    public static Task<HttpResponseMessage> CraftsAsync(ApiClient c, Guid user) => c.GetAsync($"{Crafts}/{user}/crafts");

    public static Task<HttpResponseMessage> SetPrimaryAsync(ApiClient c, Guid user, Guid qualification) =>
        c.PutAsync($"{Crafts}/{user}/crafts", new Dictionary<string, object?> { ["primaryQualificationId"] = qualification });

    public static Task<bool?> IsPrimaryAsync(TestDatabase fx, Guid org, Guid qualification) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<bool?>(c, "SELECT is_primary FROM app.qualification WHERE id = @q", ("q", qualification)));

    /// <summary>Q6: the capacity-by-craft entry of the board naming <paramref name="craft"/> (name or type id); null when none.</summary>
    public static JsonObject? CraftEntry(JsonObject board, string craft, Guid type)
    {
        var list = board.FirstOrDefault(kv => kv.Key.Contains("craft", StringComparison.OrdinalIgnoreCase) && kv.Value is JsonArray).Value as JsonArray;
        return list?.OfType<JsonObject>().FirstOrDefault(e => e.Any(kv => kv.Value is JsonValue v && v.TryGetValue<string>(out var s)
            && (s == craft || s == type.ToString())));
    }

    public static bool HasCraftCapacity(JsonObject board) => board.Any(kv => kv.Key.Contains("craft", StringComparison.OrdinalIgnoreCase) && kv.Value is JsonArray);

    // ------------------------------------------------------------------------------------------- preview (K125, Q9)

    public static Task<HttpResponseMessage> CrewPreviewAsync(ApiClient c, Guid wo, DateTimeOffset start, Guid team) =>
        c.GetAsync($"{R6a.WoBase}/{wo}/schedule-preview?start={Uri.EscapeDataString(start.ToString("O", CultureInfo.InvariantCulture))}&team={team}");

    public static JsonObject? GuardOf(JsonObject preview, string name) =>
        R1b.Items(preview, "guards").FirstOrDefault(g => R6a.S(g, "name") == name);

    // ------------------------------------------------------------------------------------------- digests (K124, Q7)

    /// <summary>Q7: a run instant on the local day <paramref name="day"/> after the digest time (06:30) and after now.</summary>
    public static DateTimeOffset DigestAt(DateOnly day, string zone = Chicago)
    {
        var at = R6a.At(day, 6, 30, zone);
        var soon = DateTimeOffset.UtcNow.AddMinutes(2);
        return at > soon ? at : soon;
    }

    public static string Bodies(IEnumerable<JsonObject> notices) => string.Join(" | ", notices.Select(n => $"{R6a.S(n, "subject")} {R6a.S(n, "body")}"));
}
