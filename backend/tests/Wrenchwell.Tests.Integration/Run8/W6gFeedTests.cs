using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 W6-G backend (register K8-114 (4)), written RED FIRST by the implementer. What the mobile pass B screens read off the feed:
/// (a) a work_order sync row carries scheduledStart (the order's scheduled start; null when unscheduled) - My day sorts by it;
/// (b) a meter carries unitCode (the unit's CODE) beside unit (its label) - the reading op carries the code the server validates;
/// (c) a part line's code falls back to the line's itemRef when no catalogue part is linked;
/// (d) the badge operator's My day lists her OWN requests through GET /requests?mine=1 - only hers, never another person's or
///     another organization's (RequestService ScopedAsync: own = requester; site scope = requests.view sites).
/// </summary>
public sealed class W6gFeedTests(TestDatabase fx)
{
    private const string Pin = "258036";

    private sealed record Tech(WoQa.Ctx X, R8.MobileUser U, R3bQa.U Web, R8.MobileSession S);

    private async Task<Tech> TechAsync(string key, string who = "tec")
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, who, WoQa.Roles("TEC"));
        var web = new R3bQa.U(u.Id, u.Web, "Mo Bile " + who, u.Email);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, u, web, s);
    }

    private async Task<List<JsonObject>> WorkOrderRowsAsync(string access)
    {
        var seen = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        string? cursor = null;
        for (var i = 0; i < 20; i++)
        {
            var url = "/api/v1/mobile/sync/changes?collection=work_order" + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor));
            var res = await R8.BearerAsync(fx, access, HttpMethod.Get, url);
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"changes work_order answers 200 ({(int)res.StatusCode}: {text})");
            var body = (JsonNode.Parse(text) as JsonObject)!;
            var items = body["items"] is JsonArray a ? a.Select(n => n!.AsObject()).ToArray() : [];
            foreach (var item in items) seen[(string)item["id"]!] = item;
            var next = (string?)body["cursor"];
            if (items.Length == 0 || next == cursor || items.Length < 500) break;
            cursor = next;
        }

        return [.. seen.Values];
    }

    private async Task<JsonObject> RowAsync(Tech t, Guid wo)
    {
        var row = (await WorkOrderRowsAsync(t.S.AccessToken)).SingleOrDefault(r => (string?)r["id"] == wo.ToString());
        Assert.True(row is not null, $"the work order {wo} is in the caller's change feed");
        return row!;
    }

    private static JsonObject[] Arr(JsonNode? o, string key)
    {
        Assert.True(o?[key] is JsonArray, $"'{key}' is an array: {o?.ToJsonString()}");
        return [.. o![key]!.AsArray().Select(n => n!.AsObject())];
    }

    [Fact] // K8-114 (4a): a scheduled order's row carries scheduledStart = the order's own scheduled start; an unscheduled order's is null
    public async Task W6g_K8114a_GivenScheduledAndUnscheduledOrders_WhenChangesRead_ThenRowCarriesScheduledStart()
    {
        var t = await TechAsync("r8-w6g-sched");
        var (scheduled, _) = await WoQa.OrderInAsync(fx, t.X, "scheduled", WoQa.NewWo(t.X, title: "W6g scheduled probe"));
        await R3bQa.AssignOkAsync(t.X.Admin, scheduled, [t.U.Id], ack: true, reason: "QA W6g set-up");
        var unscheduled = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W6g unscheduled probe");

        var view = await WoQa.ViewAsync(t.X.Admin, scheduled);
        Assert.True(view["scheduledStart"] is JsonValue, $"detector control: the scheduled order has a scheduled start: {view.ToJsonString()}");
        var expected = DateTimeOffset.Parse((string)view["scheduledStart"]!, CultureInfo.InvariantCulture);

        var row = await RowAsync(t, scheduled);
        Assert.True(row.ContainsKey("scheduledStart") && row["scheduledStart"] is JsonValue, $"the row carries scheduledStart: {row.ToJsonString()}");
        Assert.Equal(expected, DateTimeOffset.Parse((string)row["scheduledStart"]!, CultureInfo.InvariantCulture));

        var plain = await RowAsync(t, unscheduled);
        Assert.True(plain.ContainsKey("scheduledStart"), $"the property is present (null) on an unscheduled order: {plain.ToJsonString()}");
        Assert.Null(plain["scheduledStart"]);
    }

    /// <summary>A Meter unit value whose code and label differ (code "kpa", label "Kilopascal"), added through the config list route once.</summary>
    private async Task<Guid> KilopascalAsync(WoQa.Ctx x)
    {
        var have = await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.name_normalized = 'meter unit' AND v.code = 'kpa'
            """);
        if (have == 0)
        {
            var lists = await R2.OkArrayAsync(await x.Admin.GetAsync("/api/v1/config/lists"));
            var list = lists.Select(l => l!.AsObject()).Single(l => (string?)l["name"] == "Meter unit");
            var res = await x.Admin.PostAsync($"/api/v1/config/lists/{(string)list["id"]!}/values", new { code = "kpa", label = "Kilopascal", sortOrder = (int?)null, note = "QA W6g unit" });
            Assert.True(res.IsSuccessStatusCode || res.StatusCode == HttpStatusCode.Conflict, $"add unit kpa: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }

        return await R4Assets.ListValueAsync(fx, x.Org, "Meter unit", "kpa");
    }

    [Fact] // K8-114 (4b): a meter carries unitCode (the unit's code, MeterSummary.unitCode) beside unit (the label)
    public async Task W6g_K8114b_GivenMeteredOrder_WhenChangesRead_ThenMeterCarriesUnitCodeAndLabel()
    {
        var t = await TechAsync("r8-w6g-unit");
        var (asset, _) = await R4aQa.AssetAsync(t.X, "W6g metered pump");
        var unit = await KilopascalAsync(t.X);
        var meter = await R5Meters.CreateMeterAsync(t.X.Admin, asset, new
        {
            name = "Discharge pressure", kind = "gauge", unitValueId = unit, source = "manual", rolloverValue = (decimal?)null, plausibleMin = 0m, plausibleMax = 200m,
        });
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, assets: [asset], title: "W6g unit code probe");
        var summary = await R5Meters.SummaryAsync(t.X.Admin, meter);
        Assert.False(string.IsNullOrEmpty((string?)summary["unitCode"]), $"detector control: the meter has a unit code: {summary.ToJsonString()}");
        Assert.NotEqual((string?)summary["unitCode"], (string?)summary["unitLabel"]); // the test can tell code from label

        var m = Assert.Single(Arr((await RowAsync(t, wo))["detail"], "meters"), x => (string?)x["id"] == meter.ToString());
        Assert.Equal((string?)summary["unitLabel"], (string?)m["unit"]);
        Assert.Equal((string?)summary["unitCode"], (string?)m["unitCode"]);
    }

    [Fact] // K8-114 (4c): a non-catalogue part line's code is its itemRef (no catalogue part linked)
    public async Task W6g_K8114c_GivenNonCatalogueLineWithItemRef_WhenChangesRead_ThenCodeIsItemRef()
    {
        var t = await TechAsync("r8-w6g-ref");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W6g item ref probe");
        var line = WoQa.Id(await R5aQa.CreatedOrOkAsync(await R5aQa.AddPartAsync(t.X.Admin, wo,
            R5aQa.PartBody("W6g gasket kit", 1m, nonCatalogue: true, itemRef: "GK-77")), "add non-catalogue line"));
        var source = Assert.Single(Arr(await WoQa.OkAsync(await R5aQa.PartsAsync(t.X.Admin, wo), "GET part-lines"), "items"), l => (string?)l["id"] == line.ToString());
        Assert.Null((string?)source["partId"]); // detector control: no catalogue part is linked
        Assert.Equal("GK-77", (string?)source["itemRef"]);

        var d = Assert.Single(Arr((await RowAsync(t, wo))["detail"], "partLines"), l => (string?)l["id"] == line.ToString());
        Assert.Equal("GK-77", (string?)d["code"]);
    }

    [Fact] // K8-114 (4d): the badge operator's GET /requests?mine=1 lists her own requests only - not a colleague's, not another org's
    public async Task W6g_K8114d_GivenBadgeOperator_WhenMineListed_ThenOnlyHerOwnRequests()
    {
        var x = await RqQa.SetupAsync(fx, "r8-w6g-mine");
        var op = await fx.OperatorAsync(x.Org, "Olive Operator w6g", $"op-w6g-{Guid.NewGuid():N}"[..14] + $"@{x.O.Org.Code}.test");
        var code = await R5Labels.IssueBadgeAsync(x.Admin, op, Pin);
        var res = await R8Push.MobileBadgeAsync(R8.Raw(fx), x.O.Org.Code, code, Pin);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"badge sign-in answers 200 ({(int)res.StatusCode}: {text})");
        var access = (string)JsonNode.Parse(text)!["tokens"]!["accessToken"]!;

        var hers = await R8.BearerAsync(fx, access, HttpMethod.Post, "/api/v1/requests", RqQa.StaffRequest(x, description: $"W6g own report {Guid.NewGuid():N}"[..30]));
        var hersText = await hers.Content.ReadAsStringAsync();
        Assert.True(hers.StatusCode == HttpStatusCode.Created, $"the operator submits a request ({(int)hers.StatusCode}: {hersText})");
        var hersId = (string)JsonNode.Parse(hersText)!["id"]!;
        var colleague = WoQa.Id(await RqQa.StaffCreateOkAsync(x.Admin, RqQa.StaffRequest(x, description: $"W6g colleague {Guid.NewGuid():N}"[..30])));
        var other = await RqQa.SetupAsync(fx, "r8-w6g-mine-b");
        var foreign = WoQa.Id(await RqQa.StaffCreateOkAsync(other.Admin, RqQa.StaffRequest(other, description: $"W6g foreign {Guid.NewGuid():N}"[..30])));

        var list = await R8.BearerAsync(fx, access, HttpMethod.Get, "/api/v1/requests?mine=1&pageSize=50");
        var listText = await list.Content.ReadAsStringAsync();
        Assert.True(list.StatusCode == HttpStatusCode.OK, $"GET /requests?mine=1 answers 200 for the badge operator ({(int)list.StatusCode}: {listText})");
        var ids = Arr(JsonNode.Parse(listText), "items").Select(i => (string?)i["id"]).ToList();
        Assert.DoesNotContain(colleague.ToString(), ids);
        Assert.DoesNotContain(foreign.ToString(), ids);
        Assert.Equal([hersId], ids); // a fresh operator: exactly the one request she submitted
    }
}
