// K8-124 (disclosed): DELETE route replaced by POST .../retire|unregister (PLT-23 AC2) (offline-mark/retire).
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R2 offline core, server side (QA Engineer, tests first, RED): MR8-12 sync runs + reconcile, MR8-13 download
/// scope (manifest, changes, fetch, catalogue), MR8-14 offline document marks, MR8-15 quarantine intake and decisions,
/// MOB-09-R8 ownership map + conflict raise/resolve, MOB-08-R8 / MOB-28-AC2 server half (client-id replay after the
/// idempotency key is gone). Every new route is reached by URL (assumptions A9-A15 in <see cref="R8"/>), so this compiles
/// before the Mobile sync endpoints exist and fails at runtime (404 / missing table) until R2 lands.
/// Red reason today: /api/v1/mobile/sync/*, /api/v1/devices/quarantine*, /api/v1/sync-conflicts* and
/// /api/v1/documents/*/offline-mark answer 404; app.mobile_sync_run / sync_quarantine_item / sync_conflict /
/// offline_document_mark do not exist (M201, M202).
/// </summary>
public sealed class R2SyncServerTests(TestDatabase fx)
{
    private sealed record Tech(WoQa.Ctx X, R8.MobileUser U, R3bQa.U Web, R8.MobileSession S);

    /// <summary>A mobile-enrolled technician in a WoQa organization (optionally limited to sites), signed in on the bearer path.</summary>
    private async Task<Tech> TechAsync(string key, string who = "tec", string role = "TEC", params Guid[] sites)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, who, WoQa.Roles(role), sites.Length == 0 ? null : sites);
        var web = new R3bQa.U(u.Id, u.Web, "Mo Bile " + who, u.Email);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, u, web, s);
    }

    private static string Op() => Guid.CreateVersion7().ToString();

    private static async Task<HttpResponseMessage> TimeAddAsync(TestDatabase fx, string access, Guid wo, Guid id, string note, string? op = null) =>
        await R8.BearerAsync(fx, access, HttpMethod.Post, $"/api/v1/work-orders/{wo}/time", new { id, hours = 1.0m, note }, operationId: op ?? id.ToString());

    private static async Task<Dictionary<string, string>> ReconcileStatesAsync(TestDatabase fx, string access, params Guid[] ids)
    {
        var res = await R8.ReconcileAsync(fx, access, ids);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"reconcile answers 200 ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
        var items = (await R8.JsonAsync(res))["items"]!.AsArray();
        return items.ToDictionary(i => (string)i!["opId"]!, i => (string)i!["state"]!);
    }

    // ============================================================================ MR8-12 runs and reconcile

    [Fact] // MR8-12-AC1: applied, quarantined and never-received ids answer applied, quarantined and unknown
    public async Task MR812_AC1_GivenThreeOps_WhenReconciled_ThenAppliedQuarantinedUnknown()
    {
        var t = await TechAsync("r8-r2-rec1");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Reconcile probe order");
        var applied = Guid.CreateVersion7();
        Assert.True((await TimeAddAsync(fx, t.S.AccessToken, wo, applied, "Reconcile applied probe")).IsSuccessStatusCode, "the applied op is accepted");

        var held = Guid.CreateVersion7();
        var intake = await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, t.S.DeviceSecret,
            R8.Envelope(held, "time_entry", "POST", $"/api/v1/work-orders/{wo}/time", new { id = held, hours = 0.5m, note = "Held probe" }));
        Assert.True(intake.IsSuccessStatusCode, $"intake accepts the envelope ({(int)intake.StatusCode}: {await intake.Content.ReadAsStringAsync()})");

        var never = Guid.CreateVersion7();
        var states = await ReconcileStatesAsync(fx, t.S.AccessToken, applied, held, never);
        Assert.Equal("applied", states[applied.ToString()]);
        Assert.Equal("quarantined", states[held.ToString()]);
        Assert.Equal("unknown", states[never.ToString()]);
    }

    [Fact] // MR8-12-AC2: another user's op and another organization's op both answer unknown, nothing disclosed
    public async Task MR812_AC2_GivenForeignOps_WhenReconciled_ThenUnknownAndNothingDisclosed()
    {
        var t = await TechAsync("r8-r2-rec2");
        var other = await TechAsync("r8-r2-rec2", "tec2");
        var wo = await R5aQa.InProgressAsync(fx, other.X, other.Web, title: "Other user's order");
        var othersOp = Guid.CreateVersion7();
        Assert.True((await TimeAddAsync(fx, other.S.AccessToken, wo, othersOp, "Other user's entry")).IsSuccessStatusCode);

        var b = await TechAsync("r8-r2-rec2-b");
        var woB = await R5aQa.InProgressAsync(fx, b.X, b.Web, title: "Org B order");
        var orgBOp = Guid.CreateVersion7();
        Assert.True((await TimeAddAsync(fx, b.S.AccessToken, woB, orgBOp, "Org B entry")).IsSuccessStatusCode);

        var res = await R8.ReconcileAsync(fx, t.S.AccessToken, [othersOp, orgBOp]);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var text = await res.Content.ReadAsStringAsync();
        var states = (await R8.JsonAsync(res))["items"]!.AsArray().ToDictionary(i => (string)i!["opId"]!, i => (string)i!["state"]!);
        Assert.Equal("unknown", states[othersOp.ToString()]);
        Assert.Equal("unknown", states[orgBOp.ToString()]);
        Assert.DoesNotContain("Other user's entry", text, StringComparison.Ordinal); // no content of a foreign op
        Assert.DoesNotContain(wo.ToString(), text, StringComparison.Ordinal);
    }

    [Fact] // R8-15: at most 500 ids per reconcile call; 501 is 422 (boundary: 500 is accepted)
    public async Task MR812_R815_GivenMoreThan500Ids_WhenReconciled_Then422()
    {
        var t = await TechAsync("r8-r2-rec3");
        Assert.Equal(HttpStatusCode.OK, (await R8.ReconcileAsync(fx, t.S.AccessToken, Enumerable.Range(0, 500).Select(_ => Guid.CreateVersion7()))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await R8.ReconcileAsync(fx, t.S.AccessToken, Enumerable.Range(0, 501).Select(_ => Guid.CreateVersion7()))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/reconcile", new { })).StatusCode); // missing ids
    }

    [Fact] // MR8-12-AC3: a run report adds one append-only row, updates the registry, audits counts only
    public async Task MR812_AC3_GivenFinishedSync_WhenReported_ThenRunRowRegistryAndCountsOnlyAudit()
    {
        var t = await TechAsync("r8-r2-run");
        var before = await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.mobile_sync_run WHERE device_id = @d", ("d", t.S.DeviceId)));
        var res = await R8.ReportRunAsync(fx, t.S.AccessToken, applied: 5, conflicts: 1, rejected: 0, quarantined: 0, withdrawn: 0, unsyncedAfter: 2);
        Assert.True(res.IsSuccessStatusCode, $"the run report is accepted ({(int)res.StatusCode})");

        Assert.Equal(before + 1, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.mobile_sync_run WHERE device_id = @d", ("d", t.S.DeviceId))));
        Assert.Equal(2, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<int>(c, "SELECT last_unsynced_count FROM app.mobile_device WHERE id = @d", ("d", t.S.DeviceId))));
        Assert.True(await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<bool>(c, "SELECT last_sync_at IS NOT NULL AND last_sync_at > now() - interval '5 minutes' FROM app.mobile_device WHERE id = @d", ("d", t.S.DeviceId))));

        var payload = await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(new_value::text, '') FROM audit.audit_event WHERE action = 'mobile.sync.completed' ORDER BY seq DESC LIMIT 1"));
        Assert.Contains("5", payload, StringComparison.Ordinal);
        var keys = (JsonNode.Parse(payload) as JsonObject)!.Select(p => p.Key).ToList();
        // counts and the device id only (MR8-07-AC4): every key is a count or an id, never content
        Assert.All(keys, k => Assert.Matches("^(applied|conflicts?|rejected|quarantined|withdrawn|unsynced(_after)?|device(_id)?|app_version|result)$", k));
    }

    [Fact] // MR8-12 negative: a run report without a bearer is 401; malformed counts are 422
    public async Task MR812_GivenNoBearerOrNegativeCounts_WhenReported_Then401Or422()
    {
        var t = await TechAsync("r8-r2-run2");
        var anon = await R8.Raw(fx).PostAsync("/api/v1/mobile/sync/runs", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await R8.ReportRunAsync(fx, t.S.AccessToken, applied: -1, conflicts: 0, rejected: 0, quarantined: 0, withdrawn: 0, unsyncedAfter: 0)).StatusCode);
    }

    // ============================================================================ MR8-13 download scope

    [Fact] // MR8-13-AC1: only the caller's in-scope orders appear; a wider site or horizon ask is narrowed or refused, never widened
    public async Task MR813_AC1_GivenSiteLimitedTech_WhenManifestRead_ThenOnlyInScopeOrders()
    {
        var x0 = await WoQa.SetupAsync(fx, "r8-r2-scope");
        var t = await TechAsync("r8-r2-scope", "tecs1", "TEC", x0.O.Org.SiteId);
        var mine = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "In scope order");
        var (site2Order, _) = await WoQa.OrderInAsync(fx, t.X, "approved",
            WoQa.NewWo(t.X, title: "Site 2 order", assets: [t.X.Site2Asset], location: t.X.S.Site2Room));

        var manifest = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/manifest");
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.True(manifest.Headers.Date is not null, "the answer carries the Date header (R8-16)");
        var text = await manifest.Content.ReadAsStringAsync();
        Assert.Contains(mine.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain(site2Order.ToString(), text, StringComparison.Ordinal);

        // client parameters only narrow (D28): asking for site 2 or a 90-day horizon never adds the site 2 order
        var wider = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, $"/api/v1/mobile/sync/manifest?siteId={t.X.S.Site2}&horizonDays=90");
        Assert.True(wider.StatusCode is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity or HttpStatusCode.NotFound, $"narrowed or refused ({(int)wider.StatusCode})");
        Assert.DoesNotContain(site2Order.ToString(), await wider.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact] // MR8-13-AC2 / R8-16: an other-site id and an other-organization id answer exactly like a random UUID
    public async Task MR813_AC2_GivenOutOfScopeIds_WhenFetched_ThenSame404AsMissing()
    {
        var x0 = await WoQa.SetupAsync(fx, "r8-r2-fetch");
        var t = await TechAsync("r8-r2-fetch", "tecf1", "TEC", x0.O.Org.SiteId);
        var (site2Order, _) = await WoQa.OrderInAsync(fx, t.X, "approved",
            WoQa.NewWo(t.X, title: "Site 2 fetch probe", assets: [t.X.Site2Asset], location: t.X.S.Site2Room));
        var b = await TechAsync("r8-r2-fetch-b");
        var orgBOrder = await R5aQa.InProgressAsync(fx, b.X, b.Web, title: "Org B fetch probe");

        async Task<(HttpStatusCode Status, string? Detail, bool HasDate)> FetchAsync(Guid id)
        {
            var res = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/fetch", new { collection = "work_order", ids = new[] { id } });
            var body = await R8.JsonAsync(res);
            return (res.StatusCode, (string?)body["detail"], res.Headers.Date is not null);
        }

        var random = await FetchAsync(Guid.CreateVersion7());
        var otherSite = await FetchAsync(site2Order);
        var otherOrg = await FetchAsync(orgBOrder);
        Assert.Equal(HttpStatusCode.NotFound, random.Status);
        Assert.Equal(random, otherSite); // identical answer: no existence oracle
        Assert.Equal(random, otherOrg);
        Assert.True(random.HasDate, "the 404 also carries the Date header");
    }

    [Fact] // MR8-13-AC4: the change feed pages by cursor with a 2-minute overlap; a repeated row carries the same rowVersion (idempotent apply)
    public async Task MR813_AC4_GivenChangeFeed_WhenPagedWithCursor_ThenOverlapIsIdempotent()
    {
        var t = await TechAsync("r8-r2-delta");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Delta probe order");

        var first = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/changes?collection=work_order");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var page1 = await R8.JsonAsync(first);
        var cursor = (string?)page1["cursor"];
        Assert.False(string.IsNullOrEmpty(cursor), "the page carries a cursor");
        var rows1 = page1["items"]!.AsArray();
        Assert.Contains(rows1, r => (string?)r!["id"] == wo.ToString());

        // the row changed seconds ago, so it is inside the 2-minute overlap of the next page
        var second = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, $"/api/v1/mobile/sync/changes?collection=work_order&cursor={Uri.EscapeDataString(cursor!)}");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var rows2 = (await R8.JsonAsync(second))["items"]!.AsArray();
        foreach (var r in rows2.Where(r => rows1.Any(p => (string?)p!["id"] == (string?)r!["id"])))
        {
            var prior = rows1.Single(p => (string?)p!["id"] == (string?)r!["id"]);
            Assert.Equal((int?)prior!["rowVersion"], (int?)r!["rowVersion"]); // applying both pages applies the row once
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/changes?collection=work_order&cursor=not-a-cursor")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/changes?collection=no_such_collection")).StatusCode);
    }

    [Fact] // MR8-13-AC3: the catalogue answers the caller's storerooms only, with stock and SDS/hazard refs and no unit cost without view_costs
    public async Task MR813_AC3_GivenOwnAndForeignStorerooms_WhenCatalogueRead_ThenOwnOnlyNoCost()
    {
        var x0 = await WoQa.SetupAsync(fx, "r8-r2-cat");
        var t = await TechAsync("r8-r2-cat", "teccat", "TEC", x0.O.Org.SiteId);
        var ic = await Inv.ForWoAsync(fx, t.X);
        var (part1, room1, _) = await Inv.StockedAsync(fx, ic, t.X.O.Org.SiteId, onHand: 4m, hazardous: true, cost: 7.25m);
        var sds = await Inv.SdsAsync(t.X.Admin, part1);
        var (_, room2, _) = await Inv.StockedAsync(fx, ic, t.X.S.Site2, onHand: 2m);

        var foreign = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, $"/api/v1/mobile/sync/catalogue?storeroomId={room2}");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        var own = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, $"/api/v1/mobile/sync/catalogue?storeroomId={room1}");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        var text = await own.Content.ReadAsStringAsync();
        Assert.Contains(part1.ToString(), text, StringComparison.Ordinal);
        Assert.Contains(sds.ToString(), text, StringComparison.Ordinal); // SDS reference for the hazardous part
        Assert.DoesNotContain("7.25", text, StringComparison.Ordinal); // no unit cost for a technician without view_costs
        Assert.DoesNotContain("unitCost", text, StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ MR8-14 offline document marks

    private async Task<(Tech T, Guid Asset, Guid Document)> DocumentAsync(string key)
    {
        var t = await TechAsync(key);
        var category = await fx.CategoryAsync(t.X.Org);
        var created = await R3.CreatedJsonAsync(await R5Records.PostDocumentAsync(t.X.Admin, t.X.PlainAsset, category, "Pump manual offline", "pump-manual.pdf",
            "application/pdf", R5Records.Pdf("pump manual offline")));
        return (t, t.X.PlainAsset, WoQa.Id(created));
    }

    [Fact] // MR8-14-AC1: a user with documents.edit marks; the technician with the asset in scope lists it; the mark is audited
    public async Task MR814_AC1_GivenManual_WhenMarked_ThenListedForTechAndAudited()
    {
        var (t, _, doc) = await DocumentAsync("r8-r2-mark1");
        _ = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Order on the marked asset"); // the asset enters the tech's scope
        var mark = await t.X.Admin.PostAsync($"/api/v1/documents/{doc}/offline-mark", new { });
        Assert.True(mark.IsSuccessStatusCode, $"the mark is created ({(int)mark.StatusCode})");

        var listed = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/documents/offline-marked");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var items = (await R8.JsonAsync(listed))["items"]!.AsArray();
        var row = Assert.Single(items, i => (string?)i!["documentId"] == doc.ToString());
        Assert.False(string.IsNullOrEmpty((string?)row!["markedBy"]), "who marked");
        Assert.False(string.IsNullOrEmpty((string?)row["markedAt"]), "when");
        Assert.Equal(1L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'mobile.document.marked' AND entity_id = @d", ("d", doc))));
    }

    [Fact] // MR8-14-AC2: unmark retires (retired_at set, row kept); the next manifest drops the document
    public async Task MR814_AC2_GivenMarkedDocument_WhenUnmarked_ThenRetiredRowKeptAndManifestDropsIt()
    {
        var (t, _, doc) = await DocumentAsync("r8-r2-mark2");
        _ = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Order on the unmarked asset");
        Assert.True((await t.X.Admin.PostAsync($"/api/v1/documents/{doc}/offline-mark", new { })).IsSuccessStatusCode);
        // Was: Assert.True((await t.X.Admin.SendAsync(HttpMethod.Delete, $"/api/v1/documents/{doc}/offline-mark", null)).IsSuccessStatusCode, "unmark answers 2xx");
        Assert.True((await t.X.Admin.SendAsync(HttpMethod.Post, $"/api/v1/documents/{doc}/offline-mark/retire", null)).IsSuccessStatusCode, "unmark answers 2xx");

        Assert.Equal(1L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.offline_document_mark WHERE document_id = @d AND retired_at IS NOT NULL", ("d", doc))));
        var manifest = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/manifest");
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.DoesNotContain(doc.ToString(), await manifest.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact] // MR8-14-AC3: a Technician without documents.edit gets 403; organization B gets 404
    public async Task MR814_AC3_GivenTechAndOrgB_WhenMarking_Then403And404()
    {
        var (t, _, doc) = await DocumentAsync("r8-r2-mark3");
        Assert.Equal(HttpStatusCode.Forbidden, (await t.Web.Client.PostAsync($"/api/v1/documents/{doc}/offline-mark", new { })).StatusCode);
        var b = await WoQa.SetupAsync(fx, "r8-r2-mark3-b");
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"/api/v1/documents/{doc}/offline-mark", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await t.X.Admin.PostAsync($"/api/v1/documents/{Guid.CreateVersion7()}/offline-mark", new { })).StatusCode);
    }

    [Fact] // MR8-14-AC4: the SDS of a hazardous part on a job in scope is in the manifest without any mark
    public async Task MR814_AC4_GivenHazardousPartOnJob_WhenManifestBuilt_ThenSdsIncluded()
    {
        var t = await TechAsync("r8-r2-sds");
        var ic = await Inv.ForWoAsync(fx, t.X);
        var (part, room, _) = await Inv.StockedAsync(fx, ic, t.X.O.Org.SiteId, onHand: 3m, hazardous: true);
        var sds = await Inv.SdsAsync(t.X.Admin, part);
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Hazardous part job");
        _ = await Inv.CatalogueLineAsync(t.X.Admin, wo, part, 1m, room);

        var manifest = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/manifest");
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Contains(sds.ToString(), await manifest.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    // ============================================================================ MR8-15 quarantine

    [Fact] // MR8-15-AC1: work queued by a user deactivated meanwhile is held with user_deactivated; nothing applied; received audited
    public async Task MR815_AC1_GivenDeactivatedUser_WhenIntakeDelivers_ThenFourHeldNothingApplied()
    {
        var t = await TechAsync("r8-r2-q1");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Quarantine probe order");
        await R8.DeactivateAsync(fx, t.X.O, t.U.Id, "QA MR8-15 AC1");
        Guid[] ops = [Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7()];
        var res = await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, t.S.DeviceSecret,
            R8.Envelope(ops[0], "time_entry", "POST", $"/api/v1/work-orders/{wo}/time", new { id = ops[0], hours = 1.0m, note = "Held time 1" }),
            R8.Envelope(ops[1], "time_entry", "POST", $"/api/v1/work-orders/{wo}/time", new { id = ops[1], hours = 2.0m, note = "Held time 2" }),
            R8.Envelope(ops[2], "signature", "POST", "/api/v1/signatures", new { id = ops[2], subjectType = "work_order", subjectId = wo, meaning = "Completed" }),
            R8.Envelope(ops[3], "closeout", "POST", $"/api/v1/work-orders/{wo}/closeout", new { }));
        Assert.True(res.IsSuccessStatusCode, $"intake accepts the envelopes ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");

        Assert.Equal(4L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.sync_quarantine_item WHERE device_id = @d AND status = 'held' AND reason_code = 'user_deactivated'", ("d", t.S.DeviceId))));
        Assert.Equal(0L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.time_entry WHERE note LIKE 'Held time %'")));
        Assert.True(await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'mobile.quarantine.received'")) >= 1);
    }

    private async Task<(Tech T, Guid Wo, Guid TimeItem, Guid SignItem)> HeldPairAsync(string key)
    {
        var t = await TechAsync(key);
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Accept probe order");
        await R8.DeactivateAsync(fx, t.X.O, t.U.Id, "QA MR8-15 AC2");
        var timeOp = Guid.CreateVersion7();
        var signOp = Guid.CreateVersion7();
        var res = await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, t.S.DeviceSecret,
            R8.Envelope(timeOp, "time_entry", "POST", $"/api/v1/work-orders/{wo}/time", new { id = timeOp, hours = 1.5m, note = "Accepted time probe" }),
            R8.Envelope(signOp, "signature", "POST", "/api/v1/signatures", new { id = signOp, subjectType = "work_order", subjectId = wo, meaning = "Completed" }));
        Assert.True(res.IsSuccessStatusCode, $"intake accepts the pair ({(int)res.StatusCode})");
        var items = (await R2.OkJsonAsync(await t.X.Admin.GetAsync("/api/v1/devices/quarantine")))["items"]!.AsArray();
        Guid ItemOf(string kind) => Guid.Parse((string)items.Single(i => (string?)i!["kind"] == kind && (string?)i!["status"] == "held")!["id"]!);
        return (t, wo, ItemOf("time_entry"), ItemOf("signature"));
    }

    [Fact] // MR8-15-AC2: accept replays the time entry as the ORIGINAL user with accepted_by; the signature is not created but reviewed
    public async Task MR815_AC2_GivenHeldTimeAndSignature_WhenAccepted_ThenFactReplayedSignatureReviewedOnly()
    {
        var (t, wo, timeItem, signItem) = await HeldPairAsync("r8-r2-q2");
        Assert.True((await t.X.Admin.PostAsync($"/api/v1/devices/quarantine/{timeItem}/accept", new { reason = "Worked hours, confirmed" })).IsSuccessStatusCode);
        Assert.True((await t.X.Admin.PostAsync($"/api/v1/devices/quarantine/{signItem}/accept", new { reason = "Reviewed" })).IsSuccessStatusCode);

        Assert.Equal(t.U.Id, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT user_id FROM app.time_entry WHERE work_order_id = @w AND note = 'Accepted time probe'", ("w", wo)))); // the ORIGINAL user
        var auditText = await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(new_value::text, '') FROM audit.audit_event WHERE action = 'mobile.quarantine.accepted' AND entity_id = @i", ("i", timeItem)));
        Assert.Contains("accepted_by", auditText, StringComparison.Ordinal);

        Assert.Equal(0L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.signature WHERE subject_id = @w", ("w", wo)))); // never replayed (D13)
        var item = (await R2.OkJsonAsync(await t.X.Admin.GetAsync("/api/v1/devices/quarantine")))["items"]!.AsArray()
            .Single(i => (string?)i!["id"] == signItem.ToString());
        Assert.Contains("Reviewed: re-enter by an administrator", item!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // MR8-15-AC3: the item's own author cannot decide it (403); an empty reason is 422; the item stays held
    public async Task MR815_AC3_GivenAuthorOrEmptyReason_WhenDeciding_Then403And422AndStillHeld()
    {
        // the author is an Administrator who queued the work on their own device
        var t = await TechAsync("r8-r2-q3", "admq", "ADM");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Author decides probe");
        await R8.DeviceRevokeAsync(fx, t.X.Admin, t.S.DeviceId, "QA author separation");
        var op = Guid.CreateVersion7();
        Assert.True((await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, t.S.DeviceSecret,
            R8.Envelope(op, "time_entry", "POST", $"/api/v1/work-orders/{wo}/time", new { id = op, hours = 1.0m, note = "Author probe" }))).IsSuccessStatusCode);
        var item = Guid.Parse((string)(await R2.OkJsonAsync(await t.X.Admin.GetAsync("/api/v1/devices/quarantine")))["items"]!.AsArray()
            .Single(i => (string?)i!["status"] == "held")!["id"]!);

        Assert.Equal(HttpStatusCode.Forbidden, (await t.Web.Client.PostAsync($"/api/v1/devices/quarantine/{item}/accept", new { reason = "My own work" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await t.X.Admin.PostAsync($"/api/v1/devices/quarantine/{item}/accept", new { reason = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await t.X.Admin.PostAsync($"/api/v1/devices/quarantine/{item}/reject", new { reason = "  " })).StatusCode);
        Assert.Equal("held", await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.sync_quarantine_item WHERE id = @i", ("i", item))));
    }

    [Fact] // MR8-15-AC4: wrong secret 401 without detail; oversized envelope 413; 21 envelopes in a minute 429 (K8-13: 20/min)
    public async Task MR815_AC4_GivenWrongSecretOversizeAndBurst_WhenIntake_Then401And413And429()
    {
        var t = await TechAsync("r8-r2-q4");
        var wrong = await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, "not-the-secret",
            R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = "n" }));
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        var wrongText = await wrong.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret", wrongText, StringComparison.OrdinalIgnoreCase); // no detail about why
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, null,
            R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = "n" }))).StatusCode); // missing secret
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/quarantine",
            new { items = Array.Empty<object>() })).StatusCode); // a bearer is not the intake credential

        var big = new string('x', 300 * 1024);
        var oversize = await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, t.S.DeviceSecret,
            R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = big }));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversize.StatusCode);

        HttpStatusCode last = HttpStatusCode.OK;
        for (var i = 0; i < 21; i++)
        {
            last = (await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, t.S.DeviceSecret,
                R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = "burst " + i }))).StatusCode;
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact] // MR8-15-AC4 tail: a revoked device's valid secret still delivers envelopes but its bearer reads nothing
    public async Task MR815_AC4_GivenRevokedDevice_WhenSecretDelivers_ThenAcceptedButBearerDead()
    {
        var t = await TechAsync("r8-r2-q5");
        await R8.DeviceRevokeAsync(fx, t.X.Admin, t.S.DeviceId, "QA revoked intake");
        Assert.True((await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, t.S.DeviceSecret,
            R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = "after revoke" }))).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/config")).StatusCode);
        Assert.Equal("device_revoked", await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT reason_code FROM app.sync_quarantine_item WHERE device_id = @d ORDER BY created_at DESC LIMIT 1", ("d", t.S.DeviceId))));
    }

    [Fact] // MR8-15-AC5: organization B neither sees nor decides A's held item (404)
    public async Task MR815_AC5_GivenOrgAItem_WhenOrgBReadsOrDecides_Then404()
    {
        var (t, _, timeItem, _) = await HeldPairAsync("r8-r2-q6");
        var b = await WoQa.SetupAsync(fx, "r8-r2-q6-b");
        var listB = await b.Admin.GetAsync("/api/v1/devices/quarantine");
        Assert.Equal(HttpStatusCode.OK, listB.StatusCode);
        Assert.DoesNotContain(timeItem.ToString(), await listB.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"/api/v1/devices/quarantine/{timeItem}/accept", new { reason = "Cross org" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"/api/v1/devices/quarantine/{timeItem}/reject", new { reason = "Cross org" })).StatusCode);
        // Developer adjustment (R2, disclosed): the held-pair setup DEACTIVATED t's user, and a deactivated session
        // answers 401 (D37) before any permission check - so the "technician has no devices area" 403 probe needs an
        // ACTIVE technician; the deactivated user's 401 is the separately-pinned behaviour (MR8-05).
        var activeTec = await R3bQa.UserAsync(fx, t.X, "TEC", "tecq6", t.X.O.Org.SiteId);
        Assert.Equal(HttpStatusCode.Forbidden, (await activeTec.Client.GetAsync("/api/v1/devices/quarantine")).StatusCode); // a technician has no devices area
    }

    // ============================================================================ MOB-09-R8 ownership and conflicts

    [Fact] // D11: the field-ownership map is rule data served to the app (A13)
    public async Task MOB09_GivenConfig_WhenRead_ThenOwnershipMapServed()
    {
        var t = await TechAsync("r8-r2-own");
        var config = await R8.JsonAsync(await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/config"));
        var map = config["fieldOwnership"] as JsonObject;
        Assert.NotNull(map);
        var tech = map!["technician"]!.AsArray().Select(v => (string)v!).ToList();
        var office = map["office"]!.AsArray().Select(v => (string)v!).ToList();
        Assert.Contains("time", tech);
        Assert.Contains("signatures", tech);
        Assert.Contains("priority", office);
        Assert.Contains("assignment", office);
        Assert.Empty(tech.Intersect(office)); // a field has exactly one owner
    }

    private async Task<(Tech T, Guid Wo, Guid Step)> StepOrderAsync(string key)
    {
        var t = await TechAsync(key);
        var (template, _) = await R4bQa.TemplateAsync(t.X, "R8 conflict checklist " + key, [R4aQa.Step("check", "Belt tension")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, t.X, template, t.U.Id, title: "Conflict probe order");
        await WoQa.OkAsync(await R4bQa.StartAsync(t.Web.Client, wo), "start");
        return (t, wo, await R4aQa.StepIdAsync(t.X.Admin, wo, "Belt tension"));
    }

    [Fact] // MOB-09-R8-AC3: a stale step result is 412 with the current record; the app raises a conflict with both values; nothing overwritten
    public async Task MOB09_AC3_GivenStaleStepResult_WhenApplied_Then412AndConflictRaised()
    {
        var (t, wo, step) = await StepOrderAsync("r8-r2-c1");
        var stale = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Put, $"/api/v1/work-orders/{wo}/steps/{step}",
            new { result = "passed", rowVersion = 0 }, operationId: Op());
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.NotNull((await R8.JsonAsync(stale))["current"]); // REUSE: the 412 carries the server record (SA-1)

        var raise = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/conflicts",
            new { recordType = "work_order_step", recordId = step, field = "result", deviceValue = "passed", serverValue = "pending" }, operationId: Op());
        Assert.True(raise.IsSuccessStatusCode, $"the conflict is raised ({(int)raise.StatusCode})");
        Assert.Equal(1L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.sync_conflict WHERE record_id = @s AND status = 'open'", ("s", step))));
        Assert.Equal(1L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'mobile.conflict.raised'")));
    }

    [Fact] // MOB-09-R8-AC2: the planner resolves with a reason; resolved is audited; a missing reason is 422
    public async Task MOB09_AC2_GivenOpenConflict_WhenPlannerResolves_ThenResolvedAndAudited()
    {
        var (t, _, step) = await StepOrderAsync("r8-r2-c2");
        Assert.True((await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/conflicts",
            new { recordType = "work_order_step", recordId = step, field = "result", deviceValue = "passed", serverValue = "failed" }, operationId: Op())).IsSuccessStatusCode);
        var planner = await R3bQa.UserAsync(fx, t.X, "PLN", "plan", t.X.O.Org.SiteId);
        var list = await R2.OkJsonAsync(await planner.Client.GetAsync("/api/v1/sync-conflicts"));
        var conflict = Guid.Parse((string)list["items"]!.AsArray().Single(i => (string?)i!["recordId"] == step.ToString())!["id"]!);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await planner.Client.PostAsync($"/api/v1/sync-conflicts/{conflict}/resolve", new { choice = "server", reason = "" })).StatusCode);
        Assert.True((await planner.Client.PostAsync($"/api/v1/sync-conflicts/{conflict}/resolve", new { choice = "server", reason = "Belt re-checked: fail stands" })).IsSuccessStatusCode);
        Assert.Equal("resolved_server", await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.sync_conflict WHERE id = @i", ("i", conflict))));
        Assert.Equal(1L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'mobile.conflict.resolved' AND entity_id = @i", ("i", conflict))));
    }

    [Fact] // MOB-09-R8-AC4: a time entry for a closed order answers 409 use_addendum (REUSE); the server creates no addendum on its own
    public async Task MOB09_AC4_GivenClosedOrder_WhenTimeApplied_Then409UseAddendumNoAddendum()
    {
        var t = await TechAsync("r8-r2-c3");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Closed while offline probe");
        await R5aQa.CloseInDbAsync(fx, t.X.Org, wo);
        var res = await TimeAddAsync(fx, t.S.AccessToken, wo, Guid.CreateVersion7(), "Late entry on a closed order");
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("use_addendum", (string?)(await R8.JsonAsync(res))["code"]);
        Assert.Equal(0L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.time_entry WHERE work_order_id = @w AND note = 'Late entry on a closed order'", ("w", wo))));
    }

    [Fact] // MOB-09-R8-AC5: Technician 403, a planner without the record's site 404, organization B 404
    public async Task MOB09_AC5_GivenTechOtherSitePlannerAndOrgB_WhenResolving_Then403And404And404()
    {
        var (t, _, step) = await StepOrderAsync("r8-r2-c4");
        Assert.True((await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/conflicts",
            new { recordType = "work_order_step", recordId = step, field = "result", deviceValue = "passed", serverValue = "failed" }, operationId: Op())).IsSuccessStatusCode);
        var conflict = await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.sync_conflict WHERE record_id = @s", ("s", step)));

        Assert.Equal(HttpStatusCode.Forbidden, (await t.Web.Client.PostAsync($"/api/v1/sync-conflicts/{conflict}/resolve", new { choice = "device", reason = "Mine" })).StatusCode);
        var otherSite = await R3bQa.UserAsync(fx, t.X, "PLN", "plan2", t.X.S.Site2);
        Assert.Equal(HttpStatusCode.NotFound, (await otherSite.Client.PostAsync($"/api/v1/sync-conflicts/{conflict}/resolve", new { choice = "server", reason = "Other site" })).StatusCode);
        var b = await WoQa.SetupAsync(fx, "r8-r2-c4-b");
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"/api/v1/sync-conflicts/{conflict}/resolve", new { choice = "server", reason = "Org B" })).StatusCode);
    }

    [Fact] // MOB-09-R8 negative: a conflict cannot be raised on a record outside the caller's scope (404), nor with missing fields (422)
    public async Task MOB09_GivenForeignRecordOrMissingFields_WhenRaising_Then404Or422()
    {
        var t = await TechAsync("r8-r2-c5");
        var b = await TechAsync("r8-r2-c5-b");
        var woB = await R5aQa.InProgressAsync(fx, b.X, b.Web, title: "Org B conflict target");
        Assert.Equal(HttpStatusCode.NotFound, (await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/conflicts",
            new { recordType = "work_order", recordId = woB, field = "priority", deviceValue = "Low", serverValue = "High" }, operationId: Op())).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/conflicts",
            new { recordType = "work_order" }, operationId: Op())).StatusCode);
    }

    // ============================================================================ MOB-08-R8 / MOB-28-AC2 server half

    [Fact] // MOB-08-R8-AC2: a queued create replayed after its idempotency key is gone resolves by the client id to the same record and number
    public async Task MOB08_AC2_GivenLostResponseAndPurgedKey_WhenCreateReplayed_ThenOneOrderSameNumber()
    {
        var t = await TechAsync("r8-r2-wo");
        var id = Guid.CreateVersion7();
        var body = WoQa.NewWo(t.X, title: "Offline created order", id: id);
        var first = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/work-orders", body, operationId: Op());
        Assert.True(first.IsSuccessStatusCode, $"the offline create applies ({(int)first.StatusCode}: {await first.Content.ReadAsStringAsync()})");
        var number = (string?)(await R8.JsonAsync(first))["number"];
        Assert.False(string.IsNullOrEmpty(number), "the server assigns the number at apply");

        await fx.SuperExecAsync("DELETE FROM app.idempotency_key WHERE principal_id = @u", ("u", t.U.Id)); // the 720 h window ended (MR8-09-AC3)
        var replay = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/work-orders", body, operationId: Op());
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(number, (string?)(await R8.JsonAsync(replay))["number"]);
        Assert.Equal(1L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.work_order WHERE id = @i", ("i", id))));
    }
}
