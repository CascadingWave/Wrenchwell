using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1a: work order header, numbering, assets, derived safety flag, closeout level snapshot, client ids and validation
/// (WOM-02, WOM-03 snapshot, WOM-08 derivation and override, MOB-08 create-id behaviour) through the API.
/// Contract R1a section 4: POST /work-orders -> 201 view; number "WO-" + 6 digits from the organization's work_order
/// sequence; status draft; closeoutLevel copied from the type setting; safetyFlag derived (any asset SafetyCritical, or type
/// safety_critical); qrCode 12-char opaque; audit workorders.workorder.created (+ safety_flagged when derived true).
/// Red until the Work module, M029/M030 and the seeds exist.
/// </summary>
public sealed class WorkOrderCoreTests(TestDatabase fx)
{
    // ============================================================================ create

    [Fact] // WOM-02-AC1: create with title, type, priority, two assets and a location -> next number of the org's sequence, both assets on the order, requester and creator recorded, one created audit event
    public async Task WOM02_AC1_GivenPlannerWithCreate_WhenCreatingWithTwoAssets_Then201NumberAssetsCreatorAndOneAuditEvent()
    {
        var x = await SetupAsync(fx, "r3-core-ac1");
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "planner");
        var second = await SecondRoom1AssetAsync(x);
        var before = DateTimeOffset.UtcNow;

        var view = await CreateOkAsync(planner.Client, NewWo(x, title: "Replace seal on transfer pump 2", assets: [x.PlainAsset, second],
            description: "Seal leaking at drive end.", estimatedHours: 3.0m, estimatedCost: 250m, dueDate: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3))));

        var id = Id(view);
        Assert.Equal(7, id.Version);
        Assert.Matches(@"^WO-\d{6}$", (string?)view["number"]);
        Assert.Equal("Replace seal on transfer pump 2", (string?)view["title"]);
        Assert.Equal("Seal leaking at drive end.", (string?)view["description"]);
        Assert.Equal("draft", (string?)view["status"]);
        Assert.Equal(x.TypeCorrective, Guid.Parse((string)view["typeId"]!));
        Assert.False(string.IsNullOrWhiteSpace((string?)view["typeLabel"]));
        Assert.Equal(x.PrioRoutine, Guid.Parse((string)view["priorityId"]!));
        Assert.False(string.IsNullOrWhiteSpace((string?)view["priorityLabel"]));
        Assert.Equal(x.O.Org.SiteId, Guid.Parse((string)view["siteId"]!)); // site derived from the location
        Assert.Equal("Main Plant", (string?)view["siteName"]);
        Assert.Equal(x.S.Room1, Guid.Parse((string)view["locationId"]!));
        Assert.StartsWith("Room 1", (string?)view["locationName"]);
        var assets = view["assets"]!.AsArray().Select(a => a!.AsObject()).ToList();
        Assert.Equal(2, assets.Count);
        Assert.Contains(assets, a => Guid.Parse((string)a["assetId"]!) == x.PlainAsset && (string?)a["name"] == "Transfer pump 2" && a["tag"] is not null && a["lineId"] is not null);
        Assert.Equal(planner.Id, Guid.Parse((string)view["createdBy"]!));
        Assert.Equal(planner.Name, (string?)view["createdByName"]);
        Assert.InRange((DateTimeOffset)view["createdAt"]!, before - Slack, DateTimeOffset.UtcNow + Slack);
        Assert.Equal(3.0m, (decimal)view["estimatedHours"]!);
        Assert.Equal(250m, (decimal)view["estimatedCost"]!); // the planner holds work_orders.view_costs (spec 8)
        Assert.Equal("manual", (string?)view["source"]);
        Assert.False((bool)view["generated"]!);
        Assert.False((bool)view["imported"]!);
        var qr = (string?)view["qrCode"];
        Assert.Equal(12, qr?.Length);
        Assert.DoesNotContain((string)view["number"]!, qr!, StringComparison.Ordinal);
        Assert.True(Rv(view) >= 1);

        // the requester and the creator are recorded (manual create: the requester is the creating user)
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w AND created_by = @u AND requester_user_id = @u", ("w", id), ("u", planner.Id)));
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_asset WHERE work_order_id = @w", ("w", id)));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.created", id));
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "workorders.workorder.safety_flagged", id)); // neither asset nor the type is safety-critical
        Assert.Equal("work_order", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT entity_type FROM audit.audit_event WHERE action = 'workorders.workorder.created' AND entity_id = @e", ("e", id))));

        // GET answers the same order
        var got = await ViewAsync(planner.Client, id);
        Assert.Equal((string?)view["number"], (string?)got["number"]);
        Assert.Equal(Rv(view), Rv(got));
    }

    private async Task<Guid> SecondRoom1AssetAsync(Ctx x) =>
        await R4Assets.CreateAssetAsync(x.Admin, R4Assets.NewAsset(x.S.PumpClass, x.S.Room1, "Transfer pump 3", Tag("P")));

    [Fact] // WOM-02-AC1 numbering: a fresh organization's first orders are WO-000001 then WO-000002 (default prefix "WO-", 6 digits); WOM-02-AC2: organization B's first order is also WO-000001 from B's own sequence
    public async Task WOM02_AC1_AC2_GivenFreshOrganizations_WhenCreatingOrders_ThenNumbersFollowEachOrganizationsOwnSequence()
    {
        var a = await SetupAsync(fx, "r3-num-a");
        var b = await SetupAsync(fx, "r3-num-b");

        var a1 = await CreateOkAsync(a.Admin, NewWo(a));
        var a2 = await CreateOkAsync(a.Admin, NewWo(a));
        var b1 = await CreateOkAsync(b.Admin, NewWo(b));

        Assert.Equal("WO-000001", (string?)a1["number"]);
        Assert.Equal("WO-000002", (string?)a2["number"]);
        Assert.Equal("WO-000001", (string?)b1["number"]);
        // B's admin searching A's number finds only B's own order
        var list = await OkAsync(await b.Admin.GetAsync($"{Base}?q=WO-000002"), "B search");
        Assert.Equal(0, (int)list["total"]!);
    }

    [Fact] // WOM-02-AC3: no title / no location refused with a field error and no number consumed (the next good create gets the next number)
    public async Task WOM02_AC3_GivenMissingTitleOrLocation_WhenSaving_Then422FieldErrorAndNoNumberConsumed()
    {
        var x = await SetupAsync(fx, "r3-ac3");
        var first = await CreateOkAsync(x.Admin, NewWo(x));
        var n = int.Parse(((string)first["number"]!)[3..], System.Globalization.CultureInfo.InvariantCulture);
        var orders = await fx.OrdersAsync(x.Org);

        await FieldErrorAsync(await CreateAsync(x.Admin, NewWo(x, title: null)), "title", "no title");
        await FieldErrorAsync(await CreateAsync(x.Admin, NewWo(x, title: "   ")), "title", "whitespace title");
        var noLocation = NewWo(x);
        noLocation["locationId"] = null;
        await FieldErrorAsync(await CreateAsync(x.Admin, noLocation), "locationId", "no location");

        Assert.Equal(orders, await fx.OrdersAsync(x.Org));
        var next = await CreateOkAsync(x.Admin, NewWo(x));
        Assert.Equal($"WO-{n + 1:000000}", (string?)next["number"]);
    }

    [Theory] // WOM-02 validation checklist (spec 4.1): title 3 to 200, description <= 4000, type and priority required; boundaries accepted
    [InlineData("title", 2, false)]
    [InlineData("title", 3, true)]
    [InlineData("title", 200, true)]
    [InlineData("title", 201, false)]
    [InlineData("description", 4000, true)]
    [InlineData("description", 4001, false)]
    public async Task WOM02_Validation_GivenTextLength_WhenCreating_ThenBoundsEnforced(string field, int length, bool ok)
    {
        var x = await SetupAsync(fx, "r3-len");
        var body = NewWo(x);
        body[field] = new string('a', length);
        var res = await CreateAsync(x.Admin, body);
        if (ok) await RefusedAsync(res, HttpStatusCode.Created, null, $"{field} {length}");
        else await FieldErrorAsync(res, field, $"{field} {length}");
    }

    [Theory] // WOM-02 validation: type and priority are required (field errors typeId, priorityId); estimated hours and cost may not be negative
    [InlineData("typeId", null)]
    [InlineData("priorityId", null)]
    [InlineData("estimatedHours", -1)]
    [InlineData("estimatedCost", -1)]
    public async Task WOM02_Validation_GivenMissingOrNegativeField_WhenCreating_Then422FieldError(string field, int? value)
    {
        var x = await SetupAsync(fx, "r3-req");
        var body = NewWo(x);
        body[field] = value is null ? null : (decimal)value.Value;
        await FieldErrorAsync(await CreateAsync(x.Admin, body), field, field);
    }

    [Fact] // spec WO1 guard: at least one asset OR a location (contract: assetIds 0..n, location required) -> an order with a location and no asset is accepted, with no asset line
    public async Task WOM02_GivenLocationAndNoAsset_WhenCreating_Then201WithoutAssetLines()
    {
        var x = await SetupAsync(fx, "r3-noasset");
        var view = await CreateOkAsync(x.Admin, NewWo(x, assets: []));
        Assert.Empty(view["assets"]!.AsArray());
        Assert.False((bool)view["safetyFlag"]!);
    }

    [Fact] // negative checklist: malformed JSON -> 400; unauthenticated -> 401; a type id of the priority list -> 422 typeId; another organization's type id -> 422 typeId
    public async Task WOM02_Negative_GivenMalformedOrUnauthenticatedOrForeignIds_WhenCreating_ThenRefusedAndNothingWritten()
    {
        var x = await SetupAsync(fx, "r3-neg");
        var b = await SetupAsync(fx, "r3-neg-b");
        var orders = await fx.OrdersAsync(x.Org);

        var malformed = await x.Admin.SendAsync(HttpMethod.Post, Base, new StringContent("{\"title\": ", System.Text.Encoding.UTF8, "application/json"));
        Assert.Contains(malformed.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity }); // platform ProblemMiddleware maps malformed JSON to 422 (Developer ruling R1a, disclosed test edit)

        var anon = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateAsync(anon, NewWo(x))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(Base)).StatusCode);

        await FieldErrorAsync(await CreateAsync(x.Admin, NewWo(x, type: x.PrioRoutine)), "typeId", "a priority value as type");
        await FieldErrorAsync(await CreateAsync(x.Admin, NewWo(x, type: b.TypeCorrective)), "typeId", "org B's type");
        await FieldErrorAsync(await CreateAsync(x.Admin, NewWo(x, priority: b.PrioRoutine)), "priorityId", "org B's priority");
        Assert.Equal(orders, await fx.OrdersAsync(x.Org));
    }

    [Fact] // contract 4: a location or asset outside the caller's scope -> 404 (another organization's location and asset; a site-scoped planner using the other site's location)
    public async Task WOM02_AC2_GivenLocationOrAssetOutsideScope_WhenCreating_Then404AndNothingWritten()
    {
        var x = await SetupAsync(fx, "r3-scope-c");
        var b = await SetupAsync(fx, "r3-scope-cb");
        var site1Planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "plnsite1", x.O.Org.SiteId);
        var orders = await fx.OrdersAsync(x.Org);

        await RefusedAsync(await CreateAsync(x.Admin, NewWo(x, location: b.S.Room1, assets: [])), HttpStatusCode.NotFound, null, "org B location");
        await RefusedAsync(await CreateAsync(x.Admin, NewWo(x, assets: [b.PlainAsset])), HttpStatusCode.NotFound, null, "org B asset");
        await RefusedAsync(await CreateAsync(site1Planner.Client, NewWo(x, location: x.S.Site2Room, assets: [])), HttpStatusCode.NotFound, null, "site 2 location for a site 1 planner");
        await RefusedAsync(await CreateAsync(site1Planner.Client, NewWo(x, assets: [x.Site2Asset])), HttpStatusCode.NotFound, null, "site 2 asset for a site 1 planner");

        Assert.Equal(orders, await fx.OrdersAsync(x.Org));

        // control: the same callers create in scope (so the 404s above are the scope rule, not a missing route)
        await CreateOkAsync(site1Planner.Client, NewWo(x));
        await CreateOkAsync(x.Admin, NewWo(x, location: x.S.Site2Room, assets: [x.Site2Asset]));
        Assert.Equal(orders + 2, await fx.OrdersAsync(x.Org));
    }

    // ============================================================================ read, list, scope

    [Fact] // WOM-02-AC2: a user of organization B and a user of A without the order's site both get 404 by id and do not find it by number; the body gives no hint
    public async Task WOM02_AC2_GivenOrgBUserAndOutOfSiteUser_WhenOpeningOrSearching_Then404AndNotListed()
    {
        var x = await SetupAsync(fx, "r3-iso");
        var b = await SetupAsync(fx, "r3-iso-b");
        var view = await CreateOkAsync(x.Admin, NewWo(x, title: "Isolation probe order"));
        var id = Id(view);
        var number = (string)view["number"]!;
        var site2Planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "plnsite2", x.S.Site2);

        var never = await GetAsync(b.Admin, Guid.CreateVersion7());
        var other = await GetAsync(b.Admin, id);
        var otherBody = await RefusedAsync(other, HttpStatusCode.NotFound, null, "org B by id");
        var neverBody = await RefusedAsync(never, HttpStatusCode.NotFound, null, "never-existing id");
        Assert.Equal((string?)neverBody?["detail"], (string?)otherBody?["detail"]); // no hint it exists
        Assert.DoesNotContain("Isolation probe", otherBody?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        await RefusedAsync(await GetAsync(site2Planner.Client, id), HttpStatusCode.NotFound, null, "out-of-site planner by id");
        await RefusedAsync(await b.Admin.GetAsync($"{Base}/{id}/history"), HttpStatusCode.NotFound, null, "org B history");
        await RefusedAsync(await PatchAsync(b.Admin, id, new { rowVersion = Rv(view), title = "Hijack" }), HttpStatusCode.NotFound, null, "org B patch");
        await RefusedAsync(await MoveAsync(b.Admin, id, Transition("approve", Rv(view))), HttpStatusCode.NotFound, null, "org B transition");
        await RefusedAsync(await PatchAsync(site2Planner.Client, id, new { rowVersion = Rv(view), title = "Out of site" }), HttpStatusCode.NotFound, null, "out-of-site patch");
        await RefusedAsync(await MoveAsync(site2Planner.Client, id, Transition("approve", Rv(view))), HttpStatusCode.NotFound, null, "out-of-site transition");

        foreach (var c in new[] { b.Admin, site2Planner.Client })
        {
            var list = await OkAsync(await c.GetAsync($"{Base}?q={number}"), "search by number");
            Assert.DoesNotContain(list["items"]!.AsArray(), i => (string?)i!["id"] == id.ToString());
        }

        var after = await ViewAsync(x.Admin, id);
        Assert.Equal("Isolation probe order", (string?)after["title"]);
        Assert.Equal("draft", (string?)after["status"]);
        Assert.Equal(1L, await fx.WoAuditTotalAsync(x.Org, id)); // only the created event
    }

    [Fact] // contract 4 list: GET /work-orders?status=&siteId=&q=&page=&pageSize= -> { items: [{id, number, title, status, priorityLabel, siteName, assetName, dueDate, safetyFlag}], total }; q finds by number and title; status and site filters
    public async Task WOM02_List_GivenOrders_WhenSearchingAndFiltering_ThenItemsAndTotalMatch()
    {
        var x = await SetupAsync(fx, "r3-list");
        var word = "Zq" + Guid.NewGuid().ToString("N")[..6];
        var draft = await CreateOkAsync(x.Admin, NewWo(x, title: $"Grease bearings {word}"));
        var (approvedId, approved) = await OrderInAsync(fx, x, "approved", NewWo(x, title: $"Check guard {word}", type: x.TypeRoutinePm, assets: [x.SafetyAsset]));
        var depot = await CreateOkAsync(x.Admin, NewWo(x, title: $"Depot compressor {word}", location: x.S.Site2Room, assets: [x.Site2Asset]));

        var all = await OkAsync(await x.Admin.GetAsync($"{Base}?q={word}"), "search title");
        Assert.Equal(3, (int)all["total"]!);
        var row = all["items"]!.AsArray().Select(i => i!.AsObject()).Single(i => (string?)i["id"] == approvedId.ToString());
        Assert.Equal((string?)approved["number"], (string?)row["number"]);
        Assert.Equal("approved", (string?)row["status"]);
        Assert.Equal("Main Plant", (string?)row["siteName"]);
        Assert.Equal("Boiler feed pump", (string?)row["assetName"]);
        Assert.True((bool)row["safetyFlag"]!);
        Assert.False(string.IsNullOrEmpty((string?)row["priorityLabel"]));

        var byNumber = await OkAsync(await x.Admin.GetAsync($"{Base}?q={(string)draft["number"]!}"), "search number");
        Assert.Contains(byNumber["items"]!.AsArray(), i => (string?)i!["id"] == Id(draft).ToString());

        var approvedOnly = await OkAsync(await x.Admin.GetAsync($"{Base}?q={word}&status=approved"), "status filter");
        Assert.Equal(new string?[] { approvedId.ToString() }, approvedOnly["items"]!.AsArray().Select(i => (string?)i!["id"]));

        var site2 = await OkAsync(await x.Admin.GetAsync($"{Base}?q={word}&siteId={x.S.Site2}"), "site filter");
        Assert.Equal(new string?[] { Id(depot).ToString() }, site2["items"]!.AsArray().Select(i => (string?)i!["id"]));

        var paged = await OkAsync(await x.Admin.GetAsync($"{Base}?q={word}&page=1&pageSize=2"), "paging");
        Assert.Equal(3, (int)paged["total"]!);
        Assert.Equal(2, paged["items"]!.AsArray().Count);

        // a planner limited to the main site lists only the main site's orders
        var site1Planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "plnlist", x.O.Org.SiteId);
        var scoped = await OkAsync(await site1Planner.Client.GetAsync($"{Base}?q={word}"), "scoped list");
        Assert.Equal(2, (int)scoped["total"]!);
        Assert.DoesNotContain(scoped["items"]!.AsArray(), i => (string?)i!["id"] == Id(depot).ToString());
    }

    [Fact] // QA performance floor: the list of 60 orders answers within 2 seconds (stated threshold, not load testing)
    public async Task WOM02_List_GivenSixtyOrders_WhenListing_ThenAnswersWithinTwoSeconds()
    {
        var x = await SetupAsync(fx, "r3-perf");
        var word = "Pf" + Guid.NewGuid().ToString("N")[..6];
        for (var i = 0; i < 60; i++) await CreateOkAsync(x.Admin, NewWo(x, title: $"Perf order {word} {i}"));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var list = await OkAsync(await x.Admin.GetAsync($"{Base}?q={word}&pageSize=50"), "perf list");
        sw.Stop();
        Assert.Equal(60, (int)list["total"]!);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"list took {sw.Elapsed.TotalMilliseconds} ms");
    }

    // ============================================================================ closeout level snapshot (WOM-03)

    [Fact] // WOM-03 / spec 4.1: closeout_level is copied from the type setting at creation (corrective -> breakdown, routine PM -> routine, inspection -> regulated_inspection, safety-critical -> safety_critical); a later type change keeps existing snapshots
    public async Task WOM03_GivenTypeSettings_WhenCreating_ThenCloseoutLevelSnapshotAndLaterTypeChangeKeepsIt()
    {
        var x = await SetupAsync(fx, "r3-level");
        Assert.Equal("breakdown", (string?)(await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeCorrective)))["closeoutLevel"]);
        Assert.Equal("routine", (string?)(await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeRoutinePm)))["closeoutLevel"]);
        Assert.Equal("routine", (string?)(await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeProject)))["closeoutLevel"]);
        Assert.Equal("regulated_inspection", (string?)(await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeInspection)))["closeoutLevel"]);
        var old = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeCorrective));

        await SetTypeAsync(x.Admin, x.TypeCorrective, closeoutLevel: "routine");

        Assert.Equal("breakdown", (string?)(await ViewAsync(x.Admin, Id(old)))["closeoutLevel"]);
        Assert.Equal("routine", (string?)(await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeCorrective)))["closeoutLevel"]);
    }

    // ============================================================================ safety flag (WOM-08)

    [Fact] // WOM-08-AC1: an order on a safety-flagged asset is flagged from the asset; the view shows it; safety_flagged is audited naming the source asset
    public async Task WOM08_AC1_GivenSafetyFlaggedAsset_WhenCreating_ThenOrderFlaggedAndSafetyFlaggedAudited()
    {
        var x = await SetupAsync(fx, "r3-safe1");
        var view = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeCorrective, assets: [x.SafetyAsset]));
        var id = Id(view);

        Assert.True((bool)view["safetyFlag"]!);
        Assert.False((bool)view["safetyFlagOverridden"]!);
        Assert.True((bool)view["assets"]![0]!["safetyCritical"]!);
        Assert.True((bool)(await ViewAsync(x.Admin, id))["safetyFlag"]!);
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.safety_flagged", id));
        Assert.Contains(x.SafetyAsset.ToString(), await fx.AuditTextAsync(x.Org, "workorders.workorder.safety_flagged", id), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.created", id));
    }

    [Fact] // WOM-08-AC3: two assets, one flagged -> the order is flagged (most restrictive wins); A9 rank 2: type safety_critical flags an order on a plain asset
    public async Task WOM08_AC3_GivenOneFlaggedAssetOfTwoOrSafetyCriticalType_WhenCreating_ThenOrderFlagged()
    {
        var x = await SetupAsync(fx, "r3-safe3");
        var both = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeCorrective, assets: [x.PlainAsset, x.SafetyAsset]));
        Assert.True((bool)both["safetyFlag"]!);
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.safety_flagged", Id(both)));

        var byType = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeSafety, assets: [x.PlainAsset]));
        Assert.True((bool)byType["safetyFlag"]!);
        Assert.Equal("safety_critical", (string?)byType["closeoutLevel"]);

        var plain = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeCorrective, assets: [x.PlainAsset]));
        Assert.False((bool)plain["safetyFlag"]!);
    }

    [Fact] // WOM-08-AC2: clearing the flag: a user without work_orders.override gets 403; a permitted user without a reason gets 422 reason_required; with a reason the flag clears and safety_override records who, why and the old value
    public async Task WOM08_AC2_GivenFlaggedOrder_WhenOverriding_ThenPermissionAndReasonRequiredAndAudited()
    {
        var x = await SetupAsync(fx, "r3-safe2");
        var view = await CreateOkAsync(x.Admin, NewWo(x, assets: [x.SafetyAsset]));
        var id = Id(view);
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "plnover"); // PLN override = no (spec 8)
        var sup = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "supover");

        await RefusedAsync(await planner.Client.PostAsync($"{Base}/{id}/safety-flag", new { flag = false, reason = "Guard refitted", rowVersion = Rv(view) }), HttpStatusCode.Forbidden, null, "planner override");
        await RefusedAsync(await sup.Client.PostAsync($"{Base}/{id}/safety-flag", new { flag = false, reason = (string?)null, rowVersion = Rv(view) }), (HttpStatusCode)422, "reason_required", "no reason");
        await RefusedAsync(await sup.Client.PostAsync($"{Base}/{id}/safety-flag", new { flag = false, reason = "   ", rowVersion = Rv(view) }), (HttpStatusCode)422, "reason_required", "blank reason");
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "workorders.workorder.safety_override", id));
        Assert.True((bool)(await ViewAsync(x.Admin, id))["safetyFlag"]!);

        var cleared = await OkAsync(await sup.Client.PostAsync($"{Base}/{id}/safety-flag", new { flag = false, reason = "Asset flag set in error; guard verified", rowVersion = Rv(view) }), "override");
        Assert.False((bool)cleared["safetyFlag"]!);
        Assert.True((bool)cleared["safetyFlagOverridden"]!);
        Assert.Equal("Asset flag set in error; guard verified", (string?)cleared["safetyFlagOverrideReason"]);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.workorder.safety_override' AND entity_id = @e AND actor_id = @u", ("e", id), ("u", sup.Id)));
        var text = await fx.AuditTextAsync(x.Org, "workorders.workorder.safety_override", id);
        Assert.Contains("guard verified", text, StringComparison.Ordinal);
        Assert.Contains("true", text, StringComparison.Ordinal); // the old value

        // stale row version -> 412, nothing written
        await RefusedAsync(await sup.Client.PostAsync($"{Base}/{id}/safety-flag", new { flag = true, reason = "Re-flag", rowVersion = Rv(view) }), HttpStatusCode.PreconditionFailed, null, "stale override");
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.safety_override", id));
    }

    [Fact] // WOM-08-AC4 / contract: the order's requester (here the supervisor who created it) may not clear its flag even holding override: 403 safety_override_self; the flag stays and no override is audited
    public async Task WOM08_AC4_GivenRequesterHoldingOverride_WhenClearingOwnOrdersFlag_Then403SafetyOverrideSelf()
    {
        var x = await SetupAsync(fx, "r3-safe4");
        var sup = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "supself");
        var view = await CreateOkAsync(sup.Client, NewWo(x, assets: [x.SafetyAsset]));
        var id = Id(view);

        await RefusedAsync(await sup.Client.PostAsync($"{Base}/{id}/safety-flag", new { flag = false, reason = "My own report was wrong", rowVersion = Rv(view) }),
            HttpStatusCode.Forbidden, "safety_override_self", "self override");

        Assert.True((bool)(await ViewAsync(x.Admin, id))["safetyFlag"]!);
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "workorders.workorder.safety_override", id));
    }

    [Fact] // WOM-08-AC5 (API half): organization B gets 404 on a flagged order's safety-flag route
    public async Task WOM08_AC5_GivenOrgBUser_WhenOverridingAnotherOrgsFlag_Then404()
    {
        var x = await SetupAsync(fx, "r3-safe5");
        var b = await SetupAsync(fx, "r3-safe5-b");
        var view = await CreateOkAsync(x.Admin, NewWo(x, assets: [x.SafetyAsset]));

        await RefusedAsync(await b.Admin.PostAsync($"{Base}/{Id(view)}/safety-flag", new { flag = false, reason = "Org B", rowVersion = Rv(view) }), HttpStatusCode.NotFound, null, "org B override");
        Assert.True((bool)(await ViewAsync(x.Admin, Id(view)))["safetyFlag"]!);
    }

    // ============================================================================ client ids (MOB-08 create-id behaviour, spec 2.5)

    [Fact] // spec 2.5: same client UUIDv7 + same payload -> 200 with the original view and Idempotent-Replayed: true; one row, one number, one audit event
    public async Task MOB08_GivenSameClientIdAndPayload_WhenPostedTwice_Then200ReplayWithOriginal()
    {
        var x = await SetupAsync(fx, "r3-idem");
        var clientId = Guid.CreateVersion7();
        var body = NewWo(x, id: clientId, title: "Client id order");

        var first = await CreateOkAsync(x.Admin, body);
        var again = await CreateAsync(x.Admin, body);

        var replay = await OkAsync(again, "replay");
        Assert.True(again.Headers.TryGetValues("Idempotent-Replayed", out var h) && h.Single().Equals("true", StringComparison.OrdinalIgnoreCase), "Idempotent-Replayed: true");
        Assert.Equal(clientId, Id(first));
        Assert.Equal((string?)first["number"], (string?)replay["number"]);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", clientId)));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.created", clientId));
    }

    [Fact] // spec 2.5: same client id + different payload -> 422 client_id_conflict; nothing changes
    public async Task MOB08_GivenSameClientIdDifferentPayload_WhenPosted_Then422ClientIdConflict()
    {
        var x = await SetupAsync(fx, "r3-idem2");
        var clientId = Guid.CreateVersion7();
        await CreateOkAsync(x.Admin, NewWo(x, id: clientId, title: "Original title"));

        await RefusedAsync(await CreateAsync(x.Admin, NewWo(x, id: clientId, title: "Different title")), (HttpStatusCode)422, "client_id_conflict", "conflict");

        Assert.Equal("Original title", (string?)(await ViewAsync(x.Admin, clientId))["title"]);
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.created", clientId));
    }

    [Fact] // spec 2.5: an id that is not UUIDv7 -> 422 invalid_id, nothing written
    public async Task MOB08_GivenNonV7ClientId_WhenPosted_Then422InvalidId()
    {
        var x = await SetupAsync(fx, "r3-idem3");
        var orders = await fx.OrdersAsync(x.Org);
        await RefusedAsync(await CreateAsync(x.Admin, NewWo(x, id: Guid.NewGuid())), (HttpStatusCode)422, "invalid_id", "v4 id");
        Assert.Equal(orders, await fx.OrdersAsync(x.Org));
    }

    [Fact] // spec 2.5: the same client id from another organization is a distinct record (uniqueness is per organization; the id never authorizes)
    public async Task MOB08_GivenSameClientIdInTwoOrganizations_WhenPosted_ThenTwoDistinctRecords()
    {
        var a = await SetupAsync(fx, "r3-idem4a");
        var b = await SetupAsync(fx, "r3-idem4b");
        var clientId = Guid.CreateVersion7();

        var inA = await CreateOkAsync(a.Admin, NewWo(a, id: clientId, title: "Org A order"));
        var inB = await CreateOkAsync(b.Admin, NewWo(b, id: clientId, title: "Org B order"));

        Assert.Equal("Org A order", (string?)(await ViewAsync(a.Admin, clientId))["title"]);
        Assert.Equal("Org B order", (string?)(await ViewAsync(b.Admin, clientId))["title"]);
        Assert.Equal("WO-000001", (string?)inB["number"]);
        Assert.NotNull(inA["number"]);
    }

    // ============================================================================ PATCH (office fields)

    [Fact] // contract PATCH: title and priority changed -> 200; one field_changed per changed field with old and new value; unchanged fields write nothing
    public async Task WOM02_Patch_GivenTwoChangedFields_WhenPatching_ThenTwoFieldChangedEventsWithOldAndNew()
    {
        var x = await SetupAsync(fx, "r3-patch");
        var view = await CreateOkAsync(x.Admin, NewWo(x, title: "Old title here", priority: x.PrioRoutine));
        var id = Id(view);

        var patched = await OkAsync(await PatchAsync(x.Admin, id, new { rowVersion = Rv(view), title = "New title here", priorityId = x.PrioUrgent, description = (string?)null }), "patch");

        Assert.Equal("New title here", (string?)patched["title"]);
        Assert.Equal(x.PrioUrgent, Guid.Parse((string)patched["priorityId"]!));
        Assert.True(Rv(patched) > Rv(view));
        Assert.Equal(2L, await fx.AuditAsync(x.Org, "workorders.workorder.field_changed", id));
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.workorder.field_changed' AND entity_id = @e
            AND (coalesce(old_value::text, '') || coalesce(new_value::text, '') || coalesce(field_name, '')) LIKE '%Old title here%'
            AND (coalesce(old_value::text, '') || coalesce(new_value::text, '')) LIKE '%New title here%'
            """, ("e", id)));

        // the same values again: nothing changes, no event
        await OkAsync(await PatchAsync(x.Admin, id, new { rowVersion = Rv(patched), title = "New title here" }), "no-op patch");
        Assert.Equal(2L, await fx.AuditAsync(x.Org, "workorders.workorder.field_changed", id));
    }

    [Fact] // spec 2.6: a stale rowVersion on PATCH -> 412 with the current values; no silent last-write-wins
    public async Task WOM02_Patch_GivenStaleRowVersion_WhenPatching_Then412WithCurrentValues()
    {
        var x = await SetupAsync(fx, "r3-patch412");
        var view = await CreateOkAsync(x.Admin, NewWo(x, title: "First title"));
        var id = Id(view);
        await OkAsync(await PatchAsync(x.Admin, id, new { rowVersion = Rv(view), title = "Second title" }), "first patch");

        var stale = await RefusedAsync(await PatchAsync(x.Admin, id, new { rowVersion = Rv(view), title = "Third title" }), HttpStatusCode.PreconditionFailed, null, "stale patch");

        Assert.Contains("Second title", stale!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("Second title", (string?)(await ViewAsync(x.Admin, id))["title"]);
    }

    [Theory] // contract PATCH: closed/cancelled/declined -> 409 wo_sealed (cancelled reachable in R1a); title validation applies on PATCH
    [InlineData("cancelled")]
    public async Task WOM02_Patch_GivenSealedOrder_WhenPatching_Then409WoSealed(string status)
    {
        var x = await SetupAsync(fx, "r3-patchseal");
        var (id, view) = await OrderInAsync(fx, x, status);
        await RefusedAsync(await PatchAsync(x.Admin, id, new { rowVersion = Rv(view), title = "Edit a sealed order" }), HttpStatusCode.Conflict, "wo_sealed", status);
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "workorders.workorder.field_changed", id));

        var open = await CreateOkAsync(x.Admin, NewWo(x));
        await FieldErrorAsync(await PatchAsync(x.Admin, Id(open), new { rowVersion = Rv(open), title = "ab" }), "title", "short title on patch");
    }

    [Fact] // spec 8: cost fields are omitted for roles without work_orders.view_costs (Storeroom) and present for the Auditor (spec 8: AUD view_costs yes)
    public async Task WOM41_Costs_GivenRolesWithAndWithoutViewCosts_WhenReading_ThenEstimatedCostOmittedOrShown()
    {
        var x = await SetupAsync(fx, "r3-costs");
        var view = await CreateOkAsync(x.Admin, NewWo(x, estimatedCost: 1234.5m));
        var str = await fx.WoUserAsync(x.O, BaselineRoles.Storeroom, "store");
        var aud = await fx.WoUserAsync(x.O, BaselineRoles.Auditor, "audit");

        var asStore = await ViewAsync(str.Client, Id(view));
        Assert.True(asStore["estimatedCost"] is null, $"Storeroom must not receive estimatedCost: {asStore.ToJsonString()}");
        Assert.Equal(1234.5m, (decimal)(await ViewAsync(aud.Client, Id(view)))["estimatedCost"]!);
        Assert.Equal(1234.5m, (decimal)(await ViewAsync(x.Admin, Id(view)))["estimatedCost"]!);
    }
}
