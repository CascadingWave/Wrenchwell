using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R5a, A3 DOWNLOAD PLUMBING, server side (QA Engineer, tests first, RED; decision register K8-67 (1), (2), K8-39).
/// The nine technician screens read nested fields off the downloaded records (mobile/src/app/wo/[id]/*.tsx, request-new.tsx,
/// scan.tsx, countsheet/[id].tsx); today the change feed serves the work_order SUMMARY only (MobileSyncService.Rows) and
/// FetchAsync ignores the collection. Every value below is checked against the server's OWN existing source for a seeded
/// record (the existing GET routes), never against a literal the test invents.
///
/// CONTRACT PINNED HERE (QA; the Developer builds to it and rules at round time on any name - this header is the one place it lives):
/// F1. work_order rows (GET /mobile/sync/changes?collection=work_order and POST /mobile/sync/fetch) keep the existing
///     SyncRecordRow fields and gain an additive object `detail`:
///       steps        [{id, title, required, safety, stepType, rowVersion, result}]  - GET /work-orders/{id}/steps groups[].steps[]
///                    (title = label; K8-68 #1: safety = the step type is a safety type of ChecklistStepTypes - none
///                    exists, so false for every step)
///       meters       [{id, name, unit, min, max, decimals, lastValue, cumulative}] - GET /assets/{a}/meters of the order's
///                    assets (unit = unitLabel, min/max = plausibleMin/Max, lastValue = current.value, cumulative = kind
///                    "cumulative"; decimals has NO source on MeterSummary, so it is absent or null - never invented)
///       partLines    [{id, part, code, binId, bin, onHand, asOf}] - GET /work-orders/{id}/part-lines (part = description,
///                    code = partNumber, binId = the BIN ID the issue route takes (the line's binId, else the bin of the
///                    line's storeroom holding the part), bin = that bin's display code (K8-68 S2, never a GUID), onHand = on hand of the part in that storeroom (the catalogue's
///                    own figure), asOf = ISO-8601 time the figure was read)
///       allowedTransitions [string] and rowVersion        - GET /work-orders/{id} AS THE CALLER
///       permitRequired bool, permit {number, validTo}|null - the view's safety panel (a "permit" item) and its current
///                    permit (permitNumber, expiresAt)
///       closeoutRules {failureCodeRequired, selfCertReason, whatWasDoneRequired} - GET /work-orders/{id}/closeout
///                    (failureRequired; verificationMode == "self_certify"; level != "routine")
///       priority, asset, location - the view's priorityLabel, assets[0].name, locationName
///       safety       {acknowledged, items [{id, kind, text, required}]} - the view's safety panel (WorkOrderSafetyView,
///                    K8-70: the ORDER-level acknowledgement, since no step type is a safety type)
/// F2. The new collections answer FLAT rows {id, rowVersion, updatedAt, ...fields} (the app's pull stores the row as the
///     record value, mobile/src/sync/pull.ts, and the screens read value.code / value.permissions directly):
///       lookup: id "auth_me" {permissions}            - GET /auth/me permissions of the SAME caller
///               id "signature_settings" {part11, workstation} - rule workorders.signature part11; workstation = the
///                    calling device's mode is "workstation"
///               id "wo_lookups" {types, priorities, locations} - GET /work-orders/lookups of the SAME caller (shapes
///                    LookupType, LookupPriority, LookupLocation)
///       asset:  {code, name, siteId, locationId}      - GET /assets/{id} shortCode, name, siteId, locationId
///       count:  {code, storeroom, lines [{id, part, bin}]} - GET /inventory/counts/{id} number, storeroomCode,
///                    lines (part = description, bin = binCode); NEVER a system quantity; only to inventory.count holders
/// F4. K8-71: the row's top-level rowVersion moves STRICTLY up whenever any detail source moves (step results, safety
///     acknowledgement, permits, ...) and the row is re-sent from an idle cursor; detail.rowVersion stays the order's own
///     row_version; lookup rowVersions never collide within one second.
/// F3. Every new collection pages by the existing keyset cursor: distinct rows per page, pages advance, the 2-minute
///     overlap re-delivers recent rows ONCE with the same rowVersion, and an idle device then gets an empty page.
/// Red reason today: FetchAsync answers work orders for any collection; Rows() carries no detail; ChangesAsync serves rows
/// for work_order only (asset and lookup answer empty pages); "count" is not a valid collection (422).
/// </summary>
public sealed class R5aFeedTests(TestDatabase fx)
{
    private sealed record Tech(WoQa.Ctx X, R8.MobileUser U, R3bQa.U Web, R8.MobileSession S);

    private async Task<Tech> TechAsync(string key, string who = "tec", string role = "TEC", params Guid[] sites)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, who, WoQa.Roles(role), sites.Length == 0 ? null : sites);
        var web = new R3bQa.U(u.Id, u.Web, "Mo Bile " + who, u.Email);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, u, web, s);
    }

    private sealed record Page(HttpStatusCode Status, JsonObject[] Items, string? Cursor, string Text);

    private async Task<Page> ChangesAsync(string access, string collection, string? cursor = null)
    {
        var url = $"/api/v1/mobile/sync/changes?collection={collection}" + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor));
        var res = await R8.BearerAsync(fx, access, HttpMethod.Get, url);
        var text = await res.Content.ReadAsStringAsync();
        if (res.StatusCode != HttpStatusCode.OK) return new Page(res.StatusCode, [], null, text);
        var body = (JsonNode.Parse(text) as JsonObject)!;
        var items = body["items"] is JsonArray a ? a.Select(n => n!.AsObject()).ToArray() : [];
        return new Page(res.StatusCode, items, (string?)body["cursor"], text);
    }

    /// <summary>Drains a collection from a fresh cursor (at most 20 pages) and answers every row seen (last version wins).</summary>
    private async Task<List<JsonObject>> AllAsync(string access, string collection)
    {
        var seen = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        string? cursor = null;
        for (var i = 0; i < 20; i++)
        {
            var page = await ChangesAsync(access, collection, cursor);
            Assert.True(page.Status == HttpStatusCode.OK, $"changes {collection} answers 200 ({(int)page.Status}: {page.Text})");
            foreach (var item in page.Items) seen[(string)item["id"]!] = item;
            if (page.Items.Length == 0 || page.Cursor == cursor) break;
            cursor = page.Cursor;
            if (page.Items.Length < 500) break;
        }

        return [.. seen.Values];
    }

    private async Task<JsonObject> WoRowAsync(Tech t, Guid wo)
    {
        var rows = await AllAsync(t.S.AccessToken, "work_order");
        var row = rows.SingleOrDefault(r => (string?)r["id"] == wo.ToString());
        Assert.True(row is not null, $"the work order {wo} is in the caller's change feed");
        return row!;
    }

    private static JsonObject Detail(JsonObject row)
    {
        Assert.True(row["detail"] is JsonObject, $"K8-67 (1): the work_order sync row carries a 'detail' object: {row.ToJsonString()}");
        return row["detail"]!.AsObject();
    }

    private static JsonObject[] Arr(JsonObject o, string key)
    {
        Assert.True(o[key] is JsonArray, $"'{key}' is an array: {o.ToJsonString()}");
        return [.. o[key]!.AsArray().Select(n => n!.AsObject())];
    }

    private static JsonObject Lookup(List<JsonObject> rows, string id)
    {
        var row = rows.SingleOrDefault(r => (string?)r["id"] == id);
        Assert.True(row is not null, $"K8-67 (2): the lookup collection serves the record '{id}' (got: {string.Join(", ", rows.Select(r => (string?)r["id"]))})");
        return row!;
    }

    private static HashSet<string> Ids(IEnumerable<JsonNode?> nodes, string key = "id") =>
        [.. nodes.Select(n => (string?)n?[key] ?? string.Empty)];

    private static void SameSet(IEnumerable<string> expected, IEnumerable<string> actual, string what)
    {
        var e = expected.ToHashSet(StringComparer.Ordinal);
        var a = actual.ToHashSet(StringComparer.Ordinal);
        Assert.True(e.SetEquals(a), $"{what}: expected [{string.Join(", ", e.Order())}] got [{string.Join(", ", a.Order())}]");
    }

    private async Task SetSyncPageSizeAsync(ApprovalOrg o, int pageSize)
    {
        var admin = await fx.AdminAsync(o);
        var res = await admin.PostAsync("/api/v1/rules/drafts", new
        {
            name = "mobile.sync",
            effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.Date).ToString("yyyy-MM-dd"),
            sourceCitation = "QA R5a: per-collection cursor paging probe",
            values = new[] { new { key = "page_size", number = pageSize } },
        });
        var draft = await ApiClient.JsonAsync(res);
        Assert.True((int)res.StatusCode < 300, $"draft the sync page-size rule ({(int)res.StatusCode}: {draft.ToJsonString()})");
        var versionId = (string?)draft["id"] ?? (string?)draft["versionId"];
        var approve = await (await fx.Admin2Async(o)).PostAsync($"/api/v1/rules/versions/{versionId}/approve", new { reason = "QA approve" });
        Assert.True((int)approve.StatusCode < 300, $"approve the sync page-size rule ({(int)approve.StatusCode})");
    }

    // ============================================================================ K8-67 (1): FetchAsync defect first

    [Fact] // K8-67 (1) FetchAsync defect: fetching collection 'asset' or 'lookup' never returns a work order (today the collection is ignored)
    public async Task K867_1_GivenWorkOrderId_WhenFetchedAsAssetOrLookup_ThenNeverAWorkOrder()
    {
        var t = await TechAsync("r8-r5a-fetch");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5a fetch collection probe");

        async Task<(HttpStatusCode Status, string Text)> FetchAsync(string collection, params Guid[] ids)
        {
            var res = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/fetch", new { collection, ids });
            return (res.StatusCode, await res.Content.ReadAsStringAsync());
        }

        // control: the same id IS a work order in the work_order collection
        var control = await FetchAsync("work_order", wo);
        Assert.Equal(HttpStatusCode.OK, control.Status);
        Assert.Contains(wo.ToString(), control.Text, StringComparison.Ordinal);

        // RED today: FetchAsync discards req.Collection and answers the work order for any collection
        var asAsset = await FetchAsync("asset", wo);
        Assert.Equal(HttpStatusCode.NotFound, asAsset.Status); // a single unknown id of THAT collection answers like a missing one (R8-16)
        Assert.DoesNotContain(wo.ToString(), asAsset.Text, StringComparison.Ordinal);
        var asLookup = await FetchAsync("lookup", wo);
        Assert.Equal(HttpStatusCode.NotFound, asLookup.Status);
        Assert.DoesNotContain(wo.ToString(), asLookup.Text, StringComparison.Ordinal);

        // a bulk ask omits it (never a work order inside another collection's answer)
        var bulk = await FetchAsync("asset", wo, t.X.PlainAsset);
        Assert.True(bulk.Status is HttpStatusCode.OK or HttpStatusCode.NotFound, $"bulk asset fetch ({(int)bulk.Status}: {bulk.Text})");
        Assert.DoesNotContain(wo.ToString(), bulk.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("R5a fetch collection probe", bulk.Text, StringComparison.Ordinal);
    }

    // ============================================================================ K8-67 (1): the work_order detail

    /// <summary>An order on a fresh metered asset with a 2-step checklist, assigned to and started by the technician.</summary>
    private async Task<(Guid Wo, Guid Asset, Guid Meter)> DetailOrderAsync(Tech t, string title)
    {
        var x = t.X;
        var (asset, _) = await R4aQa.AssetAsync(x, "R5a metered pump");
        var bar = await R4aQa.BarAsync(fx, x);
        var meter = await R5Meters.CreateMeterAsync(x.Admin, asset, new
        {
            name = "Discharge pressure", kind = "gauge", unitValueId = bar, source = "manual", rolloverValue = (decimal?)null, plausibleMin = 0m, plausibleMax = 200m,
        });
        await R5Meters.ReadAsync(x.Admin, meter, 71.5m, DateTimeOffset.UtcNow.AddHours(-1));
        var (template, _) = await R4bQa.TemplateAsync(x, "R5a feed checklist",
            [R4aQa.Step("check", "Inspect the seal"), R4aQa.Step("number", "Record discharge pressure", required: false, unit: bar, min: 0m, max: 200m)]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved",
            R4aQa.With(WoQa.NewWo(x, title: title, type: x.TypeRoutinePm, assets: [asset]), template));
        await R3bQa.AssignOkAsync(x.Admin, wo, [t.U.Id], ack: true, reason: "QA R5a set-up");
        await WoQa.OkAsync(await R4bQa.StartAsync(t.Web.Client, wo), "start as the technician");
        return (wo, asset, meter);
    }

    [Fact] // K8-67 (1): steps, meters, allowedTransitions, rowVersion, closeout rules and the priority/asset/location names equal the server's own sources
    public async Task K867_2_GivenSeededOrder_WhenChangesRead_ThenDetailEqualsServerSources()
    {
        var t = await TechAsync("r8-r5a-detail");
        var (wo, asset, meter) = await DetailOrderAsync(t, "R5a detail probe order");

        // the server's own sources, read BEFORE the feed (nothing changes in between)
        var view = await WoQa.ViewAsync(t.Web.Client, wo); // as the caller: allowedTransitions are the caller's
        var steps = R4aQa.Flatten(await R4aQa.StepsViewAsync(t.Web.Client, wo));
        var summary = await R5Meters.SummaryAsync(t.X.Admin, meter);
        var closeout = await WoQa.OkAsync(await t.X.Admin.GetAsync($"{WoQa.Base}/{wo}/closeout"), "GET closeout");
        Assert.Equal(2, steps.Length); // detector control: the seed produced two steps

        var detail = Detail(await WoRowAsync(t, wo));

        // steps (Label -> title)
        var dSteps = Arr(detail, "steps");
        SameSet(Ids(steps), Ids(dSteps), "step ids");
        foreach (var s in steps)
        {
            var d = dSteps.Single(x => (string?)x["id"] == (string?)s["id"]);
            Assert.Equal((string?)s["label"], (string?)d["title"]);
            Assert.Equal((bool?)s["required"], (bool?)d["required"]);
            Assert.Equal((string?)s["stepType"], (string?)d["stepType"]);
            Assert.Equal((int?)s["rowVersion"], (int?)d["rowVersion"]);
            // K8-68 (#1): safety is true only for a step whose TYPE is a safety type in ChecklistStepTypes; that vocabulary
            // (check, number, text, photo, signature, pick_list) has NONE, so every step is false - no invented flag
            Assert.Equal(false, (bool?)d["safety"]);
        }

        // meters of the order's assets
        var dMeters = Arr(detail, "meters");
        var m = Assert.Single(dMeters, x => (string?)x["id"] == meter.ToString());
        Assert.Equal((string?)summary["name"], (string?)m["name"]);
        Assert.Equal((string?)summary["unitLabel"], (string?)m["unit"]);
        Assert.Equal((decimal?)summary["plausibleMin"], (decimal?)m["min"]);
        Assert.Equal((decimal?)summary["plausibleMax"], (decimal?)m["max"]);
        Assert.Equal((decimal?)summary["current"]?["value"], (decimal?)m["lastValue"]);
        Assert.Equal(71.5m, (decimal?)m["lastValue"]); // the seeded reading
        Assert.Equal((string?)summary["kind"] == "cumulative", (bool?)m["cumulative"]);
        Assert.True(m["decimals"] is null, $"no source carries 'decimals' (MeterSummary), so none is invented: {m.ToJsonString()}");
        _ = asset;

        // transitions and version as the caller sees them
        SameSet(WoQa.Allowed(view), Arr2(detail, "allowedTransitions"), "allowedTransitions as the caller");
        Assert.Equal(WoQa.Rv(view), (int?)detail["rowVersion"]);

        // closeout rules from GET /work-orders/{id}/closeout (no domain text invented, K8-67 (1))
        Assert.True(detail["closeoutRules"] is JsonObject, $"closeoutRules object: {detail.ToJsonString()}");
        var rules = detail["closeoutRules"]!.AsObject();
        Assert.Equal((bool?)closeout["failureRequired"], (bool?)rules["failureCodeRequired"]);
        Assert.Equal((string?)closeout["verificationMode"] == "self_certify", (bool?)rules["selfCertReason"]);
        Assert.Equal((string?)closeout["level"] != "routine", (bool?)rules["whatWasDoneRequired"]);

        // names
        Assert.Equal((string?)view["priorityLabel"], (string?)detail["priority"]);
        Assert.Equal((string?)view["assets"]![0]!["name"], (string?)detail["asset"]);
        Assert.Equal((string?)view["locationName"], (string?)detail["location"]);

        // no permit item on this order's panel
        Assert.Equal(false, (bool?)detail["permitRequired"]);
        Assert.True(detail["permit"] is null, $"no permit on an order without one: {detail.ToJsonString()}");
    }

    private static string[] Arr2(JsonObject o, string key)
    {
        Assert.True(o[key] is JsonArray, $"'{key}' is an array: {o.ToJsonString()}");
        return [.. o[key]!.AsArray().Select(n => (string)n!)];
    }

    [Fact] // K8-67 (1): whatWasDoneRequired follows the closeout level of a corrective order too (source: GET .../closeout level)
    public async Task K867_2_GivenCorrectiveOrder_WhenChangesRead_ThenCloseoutRulesEqualCloseoutView()
    {
        var t = await TechAsync("r8-r5a-rules");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5a corrective rules probe");
        var closeout = await WoQa.OkAsync(await t.X.Admin.GetAsync($"{WoQa.Base}/{wo}/closeout"), "GET closeout");
        var rules = Detail(await WoRowAsync(t, wo))["closeoutRules"] as JsonObject;
        Assert.True(rules is not null, "closeoutRules object");
        Assert.Equal((bool?)closeout["failureRequired"], (bool?)rules!["failureCodeRequired"]);
        Assert.Equal((string?)closeout["verificationMode"] == "self_certify", (bool?)rules["selfCertReason"]);
        Assert.Equal((string?)closeout["level"] != "routine", (bool?)rules["whatWasDoneRequired"]);
    }

    [Fact] // K8-67 (1): part lines carry part, code, the issue route's bin id, the storeroom on-hand figure and an as-of time
    public async Task K867_2_GivenCatalogueLine_WhenChangesRead_ThenPartLinesEqualPartLineViewAndStock()
    {
        var x0 = await WoQa.SetupAsync(fx, "r8-r5a-parts");
        var t = await TechAsync("r8-r5a-parts", "tecp", "TEC", x0.O.Org.SiteId);
        var ic = await Inv.ForWoAsync(fx, t.X);
        var (part, room, main) = await Inv.StockedAsync(fx, ic, t.X.O.Org.SiteId, onHand: 4m);
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5a part line probe");
        var line = await Inv.CatalogueLineAsync(t.X.Admin, wo, part, 1m, room);

        var source = Inv.Items(await Inv.LinesNodeAsync(t.X.Admin, wo)).Single(l => Inv.Id(l) == line);
        var catalogue = await R8.JsonAsync(await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, $"/api/v1/mobile/sync/catalogue?storeroomId={room}"));
        var stocked = catalogue["items"]!.AsArray().Single(i => (string?)i!["partId"] == part.ToString())!;
        var before = DateTimeOffset.UtcNow.AddMinutes(-5);

        var d = Assert.Single(Arr(Detail(await WoRowAsync(t, wo)), "partLines"), l => (string?)l["id"] == line.ToString());
        Assert.Equal((string?)source["description"], (string?)d["part"]);
        Assert.Equal((string?)source["partNumber"], (string?)d["code"]);
        // K8-68 (S2): binId = the id the issue route takes; bin = that bin's display CODE (app.stock_location.code), never a GUID
        var binId = ((string?)source["binId"]) ?? main.ToString();
        Assert.Equal(binId, (string?)d["binId"]);
        var binCode = await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT code FROM app.stock_location WHERE id = @b", ("b", Guid.Parse(binId))));
        Assert.Equal(binCode, (string?)d["bin"]);
        Assert.False(Guid.TryParse((string?)d["bin"], out _), $"bin is a display code, never a GUID: {d.ToJsonString()}");
        Assert.Equal((decimal?)stocked["onHand"], (decimal?)d["onHand"]);
        Assert.Equal(4m, (decimal?)d["onHand"]);
        Assert.True(d["asOf"] is JsonValue && DateTimeOffset.TryParse((string?)d["asOf"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var asOf)
            && asOf >= before && asOf <= DateTimeOffset.UtcNow.AddMinutes(1), $"asOf is the time the figure was read (R8-29 'as of'): {d.ToJsonString()}");
        Assert.DoesNotContain("unitCost", d.ToJsonString(), StringComparison.OrdinalIgnoreCase); // no cost for a technician without view_costs
    }

    [Fact] // K8-67 (1): permitRequired and the current permit {number, validTo} equal the view's safety panel (MOB-05 start gate needs them)
    public async Task K867_2_GivenPermitOrder_WhenChangesRead_ThenPermitEqualsSafetyPanel()
    {
        var t = await TechAsync("r8-r5a-permit");
        var (pt, name) = await R4bQa.PermitTemplateAsync(t.X.Admin, "Hot work permit", legallyRequired: true);
        var (template, _) = await R4bQa.TemplateAsync(t.X, "R5a permit checklist", [R4aQa.Step("check", "Seal seated")],
            [R4aQa.Safety("hazard", "Hot surface"), R4aQa.Safety("permit", name, permitTemplate: pt)]);
        var wo = await R4bQa.AssignedOrderAsync(fx, t.X, template, t.U.Id, title: "R5a permit probe order");
        var expires = DateTimeOffset.UtcNow.AddHours(6);
        await R4bQa.PermitAsync(t.Web.Client, wo, pt, "HW-R5A-01", expires);

        var view = await WoQa.ViewAsync(t.Web.Client, wo);
        var current = R4bQa.Permits(view).Single(p => (bool?)p["current"] == true);
        Assert.Contains(R4bQa.SafetyItems(view), i => (string?)i["kind"] == "permit"); // detector control: the panel names the permit

        var detail = Detail(await WoRowAsync(t, wo));
        Assert.Equal(true, (bool?)detail["permitRequired"]);
        Assert.True(detail["permit"] is JsonObject, $"the current permit is carried: {detail.ToJsonString()}");
        Assert.Equal((string?)current["permitNumber"], (string?)detail["permit"]!["number"]);
        Assert.Equal((DateTimeOffset)current["expiresAt"]!, (DateTimeOffset)detail["permit"]!["validTo"]!);
    }

    private static void SafetyEqualsPanel(JsonObject view, JsonObject detail)
    {
        var panel = R4bQa.Safety(view);
        Assert.True(detail["safety"] is JsonObject, $"K8-70: detail carries a 'safety' object: {detail.ToJsonString()}");
        var safety = detail["safety"]!.AsObject();
        Assert.Equal((bool?)panel["acknowledged"], (bool?)safety["acknowledged"]);
        var src = R4bQa.SafetyItems(view);
        var items = Arr(safety, "items");
        SameSet(Ids(src), Ids(items), "safety panel item ids");
        foreach (var i in items)
        {
            var p = src.Single(z => (string?)z["id"] == (string?)i["id"]);
            Assert.Equal((string?)p["kind"], (string?)i["kind"]);
            Assert.Equal((string?)p["text"], (string?)i["text"]); // no item text invented (K8-70)
            Assert.Equal((bool?)p["required"], (bool?)i["required"]);
        }
    }

    [Fact] // K8-70 (MOB-05-AC3 on the real feed): detail.safety {acknowledged, items[{id, kind, text, required}]} equals the order's safety panel, before and after POST safety-ack
    public async Task K870_GivenPanelItems_WhenChangesReadBeforeAndAfterAck_ThenSafetyEqualsPanel()
    {
        var t = await TechAsync("r8-r5a-safety");
        var (template, _) = await R4bQa.TemplateAsync(t.X, "R5a safety panel checklist", [R4aQa.Step("check", "Seal seated")],
            [R4aQa.Safety("hazard", "Hot surface"), R4aQa.Safety("hazard", "Rotating parts", required: false)]);
        var wo = await R4bQa.AssignedOrderAsync(fx, t.X, template, t.U.Id, title: "R5a safety panel probe");

        var view = await WoQa.ViewAsync(t.Web.Client, wo);
        Assert.Equal(2, R4bQa.SafetyItems(view).Length); // detector control: the panel has items
        Assert.Equal(false, (bool?)R4bQa.Safety(view)["acknowledged"]); // and is not yet acknowledged
        var before = Detail(await WoRowAsync(t, wo));
        SafetyEqualsPanel(view, before);
        Assert.Equal(false, (bool?)before["safety"]!["acknowledged"]);

        await R4bQa.AckOkAsync(t.Web.Client, wo);
        var acked = await WoQa.ViewAsync(t.Web.Client, wo);
        Assert.Equal(true, (bool?)R4bQa.Safety(acked)["acknowledged"]); // source control
        var after = Detail(await WoRowAsync(t, wo));
        SafetyEqualsPanel(acked, after);
        Assert.Equal(true, (bool?)after["safety"]!["acknowledged"]);

        // an empty panel offers nothing (K8-70)
        var plain = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5a empty panel probe");
        var plainDetail = Detail(await WoRowAsync(t, plain));
        SafetyEqualsPanel(await WoQa.ViewAsync(t.Web.Client, plain), plainDetail);
        Assert.Empty(Arr(plainDetail["safety"]!.AsObject(), "items"));
    }

    [Fact] // K8-67 (1): POST /mobile/sync/fetch carries the SAME detail as the change feed for the same order
    public async Task K867_2_GivenOrder_WhenFetched_ThenSameDetailAsChanges()
    {
        var t = await TechAsync("r8-r5a-fetchd");
        var (wo, _, _) = await DetailOrderAsync(t, "R5a fetch detail probe");
        var fromChanges = Detail(await WoRowAsync(t, wo));
        var res = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/fetch", new { collection = "work_order", ids = new[] { wo } });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var row = (await R8.JsonAsync(res))["items"]!.AsArray().Single(i => (string?)i!["id"] == wo.ToString())!.AsObject();
        Assert.True(JsonNode.DeepEquals(fromChanges, Detail(row)), $"fetch detail equals changes detail:\n{fromChanges.ToJsonString()}\n{Detail(row).ToJsonString()}");
    }

    [Fact] // K8-67 (1) negative: another site's and another organization's orders never appear in any collection (existing D28 scope rules)
    public async Task K867_2_GivenOutOfScopeOrders_WhenAnyCollectionRead_ThenNeverPresent()
    {
        var x0 = await WoQa.SetupAsync(fx, "r8-r5a-scope");
        var t = await TechAsync("r8-r5a-scope", "tecs", "TEC", x0.O.Org.SiteId);
        var mine = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5a in scope order");
        var (site2, _) = await WoQa.OrderInAsync(fx, t.X, "approved",
            WoQa.NewWo(t.X, title: "R5a site 2 secret order", assets: [t.X.Site2Asset], location: t.X.S.Site2Room));
        var b = await TechAsync("r8-r5a-scope-b");
        var orgB = await R5aQa.InProgressAsync(fx, b.X, b.Web, title: "R5a org B secret order");

        var orders = await AllAsync(t.S.AccessToken, "work_order");
        Assert.Contains(orders, r => (string?)r["id"] == mine.ToString()); // control
        Assert.DoesNotContain(orders, r => (string?)r["id"] == site2.ToString());
        Assert.DoesNotContain(orders, r => (string?)r["id"] == orgB.ToString());
        Assert.True(Detail(orders.Single(r => (string?)r["id"] == mine.ToString())) is not null);

        foreach (var collection in new[] { "asset", "lookup" })
        {
            var text = string.Join("\n", (await AllAsync(t.S.AccessToken, collection)).Select(r => r.ToJsonString()));
            Assert.DoesNotContain(site2.ToString(), text, StringComparison.Ordinal);
            Assert.DoesNotContain(orgB.ToString(), text, StringComparison.Ordinal);
            Assert.DoesNotContain("secret order", text, StringComparison.Ordinal);
            Assert.DoesNotContain(mine.ToString(), text, StringComparison.Ordinal); // a work order never rides in another collection
        }
    }

    // ============================================================================ K8-67 (2): the lookup collection

    [Fact] // K8-67 (2): lookup id auth_me carries exactly the caller's permissions (GET /auth/me of the same bearer)
    public async Task K867_3_GivenTechnician_WhenLookupRead_ThenAuthMeEqualsCallersPermissions()
    {
        var t = await TechAsync("r8-r5a-me");
        var me = await R8.JsonAsync(await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/auth/me"));
        var expected = me["permissions"]!.AsArray().Select(n => (string)n!).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(expected); // detector control

        var authMe = Lookup(await AllAsync(t.S.AccessToken, "lookup"), "auth_me");
        Assert.Equal(expected, Arr2(authMe, "permissions").OrderBy(s => s, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("work_orders.view_costs", Arr2(authMe, "permissions")); // a technician's set, not a wider one

        // a different caller gets their own set (Storeroom holds inventory.count; the technician does not)
        var store = await TechAsync("r8-r5a-me", "str", "STR");
        var storeMe = Lookup(await AllAsync(store.S.AccessToken, "lookup"), "auth_me");
        Assert.Contains("inventory.count", Arr2(storeMe, "permissions"));
        Assert.DoesNotContain("inventory.count", Arr2(authMe, "permissions"));
    }

    [Fact] // K8-67 (2): signature_settings.part11 follows rule workorders.signature; workstation is true only for a workstation-mode device
    public async Task K867_3_GivenPart11AndDeviceMode_WhenLookupRead_ThenSignatureSettingsFollowRuleAndMode()
    {
        var plain = await TechAsync("r8-r5a-sig0");
        var s0 = Lookup(await AllAsync(plain.S.AccessToken, "lookup"), "signature_settings");
        Assert.Equal(false, (bool?)s0["part11"]); // no part11 rule in this organization
        Assert.Equal(false, (bool?)s0["workstation"]); // a personal device

        var t = await TechAsync("r8-r5a-sig1");
        await R4bQa.SignatureRulesAsync(fx, t.X, part11: true);
        var s1 = Lookup(await AllAsync(t.S.AccessToken, "lookup"), "signature_settings");
        Assert.Equal(true, (bool?)s1["part11"]);
        Assert.Equal(false, (bool?)s1["workstation"]);

        var mode = await t.X.Admin.PutAsync($"/api/v1/devices/{t.S.DeviceId}/mode", new { mode = "workstation" });
        Assert.True((int)mode.StatusCode < 300, $"the administrator sets workstation mode ({(int)mode.StatusCode})");
        var s2 = Lookup(await AllAsync(t.S.AccessToken, "lookup"), "signature_settings");
        Assert.Equal(true, (bool?)s2["workstation"]);

        // the OTHER device of the same organization is unaffected (the flag is the calling device's mode)
        var other = await TechAsync("r8-r5a-sig1", "tec2");
        Assert.Equal(false, (bool?)Lookup(await AllAsync(other.S.AccessToken, "lookup"), "signature_settings")["workstation"]);
    }

    [Fact] // K8-67 (2): wo_lookups carries types, priorities and the locations of in-scope sites (GET /work-orders/lookups of the same caller)
    public async Task K867_3_GivenSiteLimitedTech_WhenLookupRead_ThenWoLookupsEqualCallersLookups()
    {
        var x0 = await WoQa.SetupAsync(fx, "r8-r5a-wol");
        var t = await TechAsync("r8-r5a-wol", "tecl", "TEC", x0.O.Org.SiteId);
        var source = await WoQa.OkAsync(await t.Web.Client.GetAsync($"{WoQa.Base}/lookups"), "GET work order lookups");

        var wol = Lookup(await AllAsync(t.S.AccessToken, "lookup"), "wo_lookups");
        SameSet(Ids(source["types"]!.AsArray(), "valueId"), Ids(Arr(wol, "types"), "valueId"), "types");
        SameSet(Ids(source["priorities"]!.AsArray(), "valueId"), Ids(Arr(wol, "priorities"), "valueId"), "priorities");
        var locations = Ids(Arr(wol, "locations"));
        SameSet(Ids(source["locations"]!.AsArray()), locations, "locations of the caller's sites");
        Assert.Contains(t.X.S.Room1.ToString(), locations); // control: the caller's own site
        Assert.DoesNotContain(t.X.S.Site2Room.ToString(), locations); // never a location of a site the caller lacks
        foreach (var l in Arr(wol, "locations")) Assert.Equal(t.X.O.Org.SiteId.ToString(), (string?)l["siteId"]);
        Assert.Contains(t.X.TypeCorrective.ToString(), Ids(Arr(wol, "types"), "valueId"));
        Assert.Contains(t.X.PrioRoutine.ToString(), Ids(Arr(wol, "priorities"), "valueId"));
    }

    // ============================================================================ K8-67 (2): the asset collection

    [Fact] // K8-67 (2): the asset collection serves in-scope assets {code, name, siteId, locationId}; never another site's or organization's
    public async Task K867_4_GivenSiteLimitedTech_WhenAssetCollectionRead_ThenInScopeAssetsOnly()
    {
        var x0 = await WoQa.SetupAsync(fx, "r8-r5a-asset");
        var t = await TechAsync("r8-r5a-asset", "teca", "TEC", x0.O.Org.SiteId);
        _ = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5a asset scope order"); // the plain asset is on downloaded work
        var b = await WoQa.SetupAsync(fx, "r8-r5a-asset-b");

        var rows = await AllAsync(t.S.AccessToken, "asset");
        var row = rows.SingleOrDefault(r => (string?)r["id"] == t.X.PlainAsset.ToString());
        Assert.True(row is not null, $"the in-scope asset is served (got {rows.Count} rows)");
        var detail = await R4Assets.DetailAsync(t.X.Admin, t.X.PlainAsset);
        Assert.Equal((string?)detail["shortCode"], (string?)row!["code"]); // the code a printed label carries (scan/parse.ts "/a/<code>")
        Assert.Equal((string?)detail["name"], (string?)row["name"]);
        Assert.Equal((string?)detail["siteId"], (string?)row["siteId"]);
        Assert.Equal((string?)detail["locationId"], (string?)row["locationId"]);
        Assert.True(row["rowVersion"] is JsonValue, "the row carries a rowVersion for idempotent apply");

        var ids = Ids(rows);
        Assert.DoesNotContain(t.X.Site2Asset.ToString(), ids); // another site
        Assert.DoesNotContain(b.PlainAsset.ToString(), ids); // another organization
        Assert.DoesNotContain(b.Site2Asset.ToString(), ids);
        Assert.All(rows, r => Assert.Equal(t.X.O.Org.SiteId.ToString(), (string?)r["siteId"]));
        Assert.All(rows, r => Assert.Null(r["number"])); // no work order row rides in the asset collection
    }

    // ============================================================================ K8-67 (2): the count collection

    [Fact] // K8-67 (2): count sheets {code, storeroom, lines [{id, part, bin}]} go only to an inventory.count holder, never with a system quantity; a technician gets none
    public async Task K867_5_GivenStartedSheets_WhenCountCollectionRead_ThenCounterOnlyNoSystemQuantity()
    {
        var x = await WoQa.SetupAsync(fx, "r8-r5a-count");
        var ic = await Inv.ForWoAsync(fx, x);
        var (part, room, _) = await Inv.StockedAsync(fx, ic, x.O.Org.SiteId, onHand: 7m);
        var (partB, roomB, _) = await Inv.StockedAsync(fx, ic, x.S.Site2, onHand: 3m);
        var sheet = await Inv.PlannedCountAsync(x.Admin, room, part);
        await Inv.OkAsync(await Inv.CountActionAsync(x.Admin, sheet, "start"), "start count");
        var sheetB = await Inv.PlannedCountAsync(x.Admin, roomB, partB);
        await Inv.OkAsync(await Inv.CountActionAsync(x.Admin, sheetB, "start"), "start site 2 count");
        var source = await Inv.CountViewAsync(x.Admin, sheet);

        var counter = await TechAsync("r8-r5a-count", "strc", "STR", x.O.Org.SiteId);
        var page = await ChangesAsync(counter.S.AccessToken, "count");
        Assert.True(page.Status == HttpStatusCode.OK, $"RED today: 'count' is not a sync collection ({(int)page.Status}: {page.Text})");
        var rows = await AllAsync(counter.S.AccessToken, "count");
        var row = rows.SingleOrDefault(r => (string?)r["id"] == sheet.ToString());
        Assert.True(row is not null, "the started sheet of the counter's site is served");
        Assert.Equal((string?)source["number"], (string?)row!["code"]);
        Assert.Equal((string?)source["storeroomCode"], (string?)row["storeroom"]);
        var lines = Arr(row, "lines");
        var srcLines = Inv.Items(source["lines"]);
        SameSet(Ids(srcLines), Ids(lines), "count line ids");
        foreach (var l in lines)
        {
            var s = srcLines.Single(z => (string?)z["id"] == (string?)l["id"]);
            Assert.Equal((string?)s["description"], (string?)l["part"]);
            Assert.Equal((string?)s["binCode"], (string?)l["bin"]);
        }

        Assert.DoesNotContain(sheetB.ToString(), Ids(rows)); // another site's sheet
        var all = new JsonArray(rows.Select(r => (JsonNode)r.DeepClone()).ToArray());
        Assert.Empty(Inv.SystemQuantityKeys(all)); // K230: never a snapshot, expected or variance figure
        Assert.DoesNotContain("onHand", all.ToJsonString(), StringComparison.OrdinalIgnoreCase);

        // a technician (inventory.view only) gets no sheet
        var tech = await TechAsync("r8-r5a-count", "tecc", "TEC", x.O.Org.SiteId);
        var techPage = await ChangesAsync(tech.S.AccessToken, "count");
        Assert.True(techPage.Status is HttpStatusCode.OK or HttpStatusCode.Forbidden, $"technician count pull ({(int)techPage.Status}: {techPage.Text})");
        Assert.Empty(techPage.Items);
        Assert.DoesNotContain(sheet.ToString(), techPage.Text, StringComparison.Ordinal);
    }

    // ============================================================================ K8-67 (2) + MR8-13-AC4: the keyset cursor per new collection

    /// <summary>Pages a collection with page size <paramref name="size"/> and checks F3; answers the ids delivered.</summary>
    private async Task<HashSet<string>> PageThroughAsync(string access, string collection, int size)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var previous = new List<string>();
        string? cursor = null;
        var finished = false;
        for (var i = 0; i < 30 && !finished; i++)
        {
            var page = await ChangesAsync(access, collection, cursor);
            Assert.True(page.Status == HttpStatusCode.OK, $"{collection} page {i} answers 200 ({(int)page.Status}: {page.Text})");
            var ids = page.Items.Select(r => (string)r["id"]!).ToList();
            Assert.True(ids.Count <= size, $"{collection}: a page holds at most the page size");
            Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
            if (previous.Count > 0 && ids.Count > 0) Assert.False(ids.SequenceEqual(previous), $"{collection}: each page advances (a repeated page is the stuck cursor)");
            foreach (var r in page.Items)
            {
                var id = (string)r["id"]!;
                var rv = (int)r["rowVersion"]!;
                if (seen.TryGetValue(id, out var prior)) Assert.Equal(prior, rv);
                seen[id] = rv;
            }

            Assert.False(string.IsNullOrEmpty(page.Cursor), $"{collection}: every page answers a cursor");
            previous = ids;
            cursor = page.Cursor;
            finished = ids.Count < size;
        }

        Assert.True(finished, $"{collection}: the drain ends with a short page");

        // the 2-minute overlap: the next pull re-delivers the recent rows ONCE with the same rowVersion ...
        var overlap = await ChangesAsync(access, collection, cursor);
        Assert.Equal(HttpStatusCode.OK, overlap.Status);
        Assert.True(overlap.Items.Length >= 1, $"{collection}: rows changed seconds ago are inside the 2-minute overlap");
        foreach (var r in overlap.Items) Assert.Equal(seen[(string)r["id"]!], (int)r["rowVersion"]!);

        // ... and an idle device is not re-sent the window forever
        var idle = await ChangesAsync(access, collection, overlap.Cursor);
        Assert.Equal(HttpStatusCode.OK, idle.Status);
        Assert.Empty(idle.Items);
        return [.. seen.Keys];
    }

    [Fact] // K8-67 (2) / MR8-13-AC4: the asset and lookup collections page by the existing keyset cursor (page size 2), overlap unchanged
    public async Task K867_6_GivenPageSizeTwo_WhenAssetAndLookupPaged_ThenKeysetCursorRules()
    {
        var t = await TechAsync("r8-r5a-page");
        await SetSyncPageSizeAsync(t.X.O, 2);
        var assets = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var (asset, _) = await R4aQa.AssetAsync(t.X, $"R5a paging pump {i}");
            assets.Add(asset);
            _ = await R5aQa.InProgressAsync(fx, t.X, t.Web, assets: [asset], title: $"R5a paging order {i}");
        }

        var assetIds = await PageThroughAsync(t.S.AccessToken, "asset", 2);
        foreach (var a in assets) Assert.Contains(a.ToString(), assetIds);

        var lookupIds = await PageThroughAsync(t.S.AccessToken, "lookup", 2);
        Assert.Contains("auth_me", lookupIds);
        Assert.Contains("signature_settings", lookupIds);
        Assert.Contains("wo_lookups", lookupIds);
    }

    [Fact] // K8-67 (2) / MR8-13-AC4: the count collection pages by the same keyset cursor (three started sheets, page size 2)
    public async Task K867_6_GivenThreeSheetsAndPageSizeTwo_WhenCountPaged_ThenKeysetCursorRules()
    {
        var x = await WoQa.SetupAsync(fx, "r8-r5a-cpage");
        await SetSyncPageSizeAsync(x.O, 2);
        var ic = await Inv.ForWoAsync(fx, x);
        var sheets = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var (part, room, _) = await Inv.StockedAsync(fx, ic, x.O.Org.SiteId, onHand: 2m);
            var sheet = await Inv.PlannedCountAsync(x.Admin, room, part);
            await Inv.OkAsync(await Inv.CountActionAsync(x.Admin, sheet, "start"), "start count");
            sheets.Add(sheet);
        }

        var counter = await TechAsync("r8-r5a-cpage", "strp", "STR");
        var ids = await PageThroughAsync(counter.S.AccessToken, "count", 2);
        foreach (var s in sheets) Assert.Contains(s.ToString(), ids);
    }

    // ============================================================================ K8-71: the row version moves with EVERY detail source

    /// <summary>Drains a collection to the idle state (short page, overlap pass, then an empty page) and answers the cursor.</summary>
    private async Task<string> IdleCursorAsync(string access, string collection)
    {
        string? cursor = null;
        for (var i = 0; i < 40; i++)
        {
            var page = await ChangesAsync(access, collection, cursor);
            Assert.True(page.Status == HttpStatusCode.OK, $"changes {collection} ({(int)page.Status}: {page.Text})");
            cursor = page.Cursor;
            if (page.Items.Length == 0) return cursor!;
        }

        throw new Xunit.Sdk.XunitException($"{collection}: the feed never went idle (an idle device must get an empty page)");
    }

    private Task<int> DbRowVersionAsync(Tech t, Guid wo) =>
        fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.work_order WHERE id = @w", ("w", wo)));

    /// <summary>The order's row from the next pull after <paramref name="cursor"/>; fails when the change was not re-sent.</summary>
    private async Task<JsonObject> ResentAsync(Tech t, string cursor, Guid wo, string what)
    {
        var page = await ChangesAsync(t.S.AccessToken, "work_order", cursor);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        var row = page.Items.SingleOrDefault(r => (string?)r["id"] == wo.ToString());
        Assert.True(row is not null, $"K8-71: {what} re-sends the order's row on the next pull from the stored cursor (got {page.Items.Length} rows)");
        return row!;
    }

    [Fact] // K8-71: a step recorded ONLINE after the device went idle re-sends the row with a strictly higher rowVersion and the new result; detail.rowVersion stays the order's own
    public async Task K871_GivenIdleCursor_WhenStepRecordedOnline_ThenRowResentWithHigherVersionAndResult()
    {
        var t = await TechAsync("r8-r5a-k871s");
        var (wo, _, _) = await DetailOrderAsync(t, "R5a K8-71 step probe"); // In progress: the step route accepts results
        var v0 = (int)(await WoRowAsync(t, wo))["rowVersion"]!;
        var cursor = await IdleCursorAsync(t.S.AccessToken, "work_order");

        var step = await R4aQa.StepIdAsync(t.Web.Client, wo, "Inspect the seal");
        await R4aQa.RecordOkAsync(t.Web.Client, wo, step, "passed"); // the existing cookie route; nothing else touches the order
        var source = (await R4aQa.StepsAsync(t.Web.Client, wo)).Single(s => WoQa.Id(s) == step);

        var row = await ResentAsync(t, cursor, wo, "an online step result");
        var v1 = (int)row["rowVersion"]!;
        Assert.True(v1 > v0, $"top-level rowVersion strictly higher ({v0} -> {v1}) - the device applies only a higher one");
        var detail = Detail(row);
        Assert.Equal(await DbRowVersionAsync(t, wo), (int?)detail["rowVersion"]); // the order's own version, for transitions and step ops
        var d = Arr(detail, "steps").Single(x => (string?)x["id"] == step.ToString());
        Assert.Equal((int?)source["rowVersion"], (int?)d["rowVersion"]);
        Assert.Equal((string?)source["result"], (string?)d["result"]); // K8-71 pin: the step's recorded result rides in detail
        Assert.Equal("passed", (string?)d["result"]);
    }

    [Fact] // K8-71: a safety acknowledgement, then a new permit, each re-send the row with a strictly higher rowVersion and the new state
    public async Task K871_GivenIdleCursor_WhenPanelAcknowledgedThenPermitAdded_ThenEachResentHigher()
    {
        var t = await TechAsync("r8-r5a-k871p");
        var (pt, name) = await R4bQa.PermitTemplateAsync(t.X.Admin, "Hot work permit", legallyRequired: true);
        var (template, _) = await R4bQa.TemplateAsync(t.X, "R5a K8-71 permit checklist", [R4aQa.Step("check", "Seal seated")],
            [R4aQa.Safety("hazard", "Hot surface"), R4aQa.Safety("permit", name, permitTemplate: pt)]);
        var wo = await R4bQa.AssignedOrderAsync(fx, t.X, template, t.U.Id, title: "R5a K8-71 permit probe");
        var v0 = (int)(await WoRowAsync(t, wo))["rowVersion"]!;

        // (a) the safety acknowledgement
        var cursor = await IdleCursorAsync(t.S.AccessToken, "work_order");
        await R4bQa.AckOkAsync(t.Web.Client, wo);
        var acked = await ResentAsync(t, cursor, wo, "a safety acknowledgement");
        var v1 = (int)acked["rowVersion"]!;
        Assert.True(v1 > v0, $"rowVersion strictly higher after the acknowledgement ({v0} -> {v1})");
        Assert.Equal(true, (bool?)Detail(acked)["safety"]?["acknowledged"]);
        Assert.Equal(await DbRowVersionAsync(t, wo), (int?)Detail(acked)["rowVersion"]);

        // (b) a new permit
        cursor = await IdleCursorAsync(t.S.AccessToken, "work_order");
        await R4bQa.PermitAsync(t.Web.Client, wo, pt, "HW-K871-01", DateTimeOffset.UtcNow.AddHours(6));
        var permitted = await ResentAsync(t, cursor, wo, "a new permit");
        var v2 = (int)permitted["rowVersion"]!;
        Assert.True(v2 > v1, $"rowVersion strictly higher after the permit ({v1} -> {v2})");
        Assert.Equal("HW-K871-01", (string?)Detail(permitted)["permit"]?["number"]);
        Assert.Equal(await DbRowVersionAsync(t, wo), (int?)Detail(permitted)["rowVersion"]);
    }

    [Fact] // K8-71: two permission changes in the same second both move the auth_me rowVersion (no seconds-stamp collision)
    public async Task K871_GivenTwoPermissionChangesInOneSecond_WhenLookupRead_ThenAuthMeVersionMovesTwice()
    {
        var t = await TechAsync("r8-r5a-k871l");

        async Task<(int Version, string[] Permissions)> AuthMeAsync()
        {
            var row = Lookup(await AllAsync(t.S.AccessToken, "lookup"), "auth_me");
            return ((int)row["rowVersion"]!, Arr2(row, "permissions"));
        }

        async Task<Guid> RoleAsync(string permission)
        {
            var res = await t.X.Admin.PostAsync("/api/v1/roles", new
            {
                name = $"QA K871 {Guid.NewGuid():N}"[..24], description = "R5a K8-71 role", sessionTimeoutOverrideMinutes = (int?)null,
                permissions = new[] { permission }, rowVersion = (int?)null,
            });
            return Guid.Parse((string)(await R2.OkJsonAsync(res))["id"]!);
        }

        async Task GrantCoreAsync(Guid role)
        {
            var res = await t.X.Admin.PostAsync($"/api/v1/users/{t.U.Id}/role-assignments",
                new { roleId = role, allSites = true, siteIds = (Guid[]?)null, reason = "QA K8-71 grant" });
            Assert.True((int)res.StatusCode < 300, $"role assignment ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
        }

        var roleA = await RoleAsync("work_orders.export");
        var roleB = await RoleAsync("assets.export");
        var (v0, p0) = await AuthMeAsync();
        Assert.DoesNotContain("work_orders.export", p0); // detector control: a technician holds neither
        Assert.DoesNotContain("assets.export", p0);

        await GrantCoreAsync(roleA);
        var (v1, p1) = await AuthMeAsync();
        Assert.Contains("work_orders.export", p1);
        Assert.True(v1 > v0, $"the first change moves auth_me's rowVersion ({v0} -> {v1})");

        // the second grant, and both assignment rows then forced into the SAME second (the case a seconds stamp cannot tell apart)
        await GrantCoreAsync(roleB);
        await fx.SuperExecAsync(
            "SET session_replication_role = replica; UPDATE app.role_assignment SET updated_at = date_trunc('second', now()) WHERE user_id = @u; SET session_replication_role = DEFAULT",
            ("u", t.U.Id));
        var (v2, p2) = await AuthMeAsync();
        Assert.Contains("assets.export", p2);
        Assert.True(v2 > v1, $"the second change in the same second moves auth_me's rowVersion again ({v1} -> {v2})");
    }
}

