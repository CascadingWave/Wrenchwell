using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Modules.Locations;
using Wrenchwell.Modules.Locations.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Locations;

/// <summary>The location tree (AST-01, PLT-11 AC5, amendment A23, PDM section 5): add, edit, move, close, search, scope.</summary>
public sealed class LocationTreeTests(TestDatabase fx)
{
    private static object Site(string name, string? zone = "America/Chicago") => new
    {
        name, shortCode = (string?)null, addressLine1 = "1 Sample Street", city = "Springfield", region = "IL", country = "US", timeZone = zone,
        contactName = (string?)null, contactDetails = (string?)null, latitude = 39.78m, longitude = -89.65m,
    };

    private static Task<long> CountAsync(TestDatabase fx, Guid org, string sql, params (string, object?)[] p) => fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, sql, p));

    [Fact] // AST-01 AC1 + AC2: a site with address, coordinates and time zone and no contact is created as the root node with one audit event; no time zone is refused at the field and nothing is written
    public async Task AST01_AC1_AC2_GivenAdministrator_WhenAddingSite_ThenRootNodeWithZoneAndOneAuditEvent_AndNoZoneRefused()
    {
        var o = await R2.OrgAsync(fx, "loc-site");
        var admin = await fx.AdminAsync(o);
        var site = R4.Id(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/sites", Site("Lakeside Works"))));
        var node = await R4.GetNodeAsync(admin, site);
        Assert.True((bool)node["isRoot"]!);
        Assert.Equal("America/Chicago", (string?)node["siteTimeZone"]);
        Assert.Equal("Site", (string?)node["nodeTypeName"]);
        Assert.Equal(1, (int)node["level"]!);
        Assert.Null((await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/sites/{site}")))["contactName"]);
        Assert.Equal(1L, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @id", ("id", site)));

        var before = await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.location_node");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/sites", Site("No Zone Works", null)), "timeZone");
        Assert.Equal(before, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.location_node"));
    }

    [Fact] // AST-01 AC3: licensee node types building, floor, room; the chain is built to four levels; each node shows its parent; a type added later is usable without a code change
    public async Task AST01_AC3_GivenLicenseeNodeTypes_WhenBuildingChain_ThenFourLevelsAndLaterTypeUsable()
    {
        var o = await R2.OrgAsync(fx, "loc-chain");
        var admin = await fx.AdminAsync(o);
        var (building, floor, room) = await fx.StandardTypesAsync(o);
        var site = o.Org.SiteId;
        var b = await R4.NodeAsync(admin, "Building A", building, site, "BLDA");
        var f = await R4.NodeAsync(admin, "Floor 1", floor, b, "F1");
        var r = await R4.NodeAsync(admin, "Pump room", room, f, "PR");

        var roomNode = await R4.GetNodeAsync(admin, r);
        Assert.Equal(f.ToString(), (string?)roomNode["parentId"]);
        Assert.Equal("Main Plant / Building A / Floor 1", (string?)roomNode["parentPath"]);
        Assert.Equal(4, (int)roomNode["level"]!);
        Assert.Equal(["Main Plant", "Building A", "Floor 1", "Pump room"], roomNode["path"]!.AsArray().Select(p => (string)p!["name"]!).ToList());

        var roots = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/locations/tree"));
        Assert.Equal(4, (int)roots["treeLevels"]!);
        var siteRow = roots["items"]!.AsArray().Single(i => (string?)i!["id"] == site.ToString())!;
        Assert.Equal(1, (int)siteRow["childCount"]!);
        var level2 = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/locations/tree?parentId={site}"));
        Assert.Equal("Building A", (string?)level2["items"]![0]!["name"]);
        Assert.Equal(2, (int)level2["items"]![0]!["level"]!);

        // a type the licensee adds later works without a code change
        var mezz = await R4.TypeAsync(admin, "Mezzanine", building);
        var m = await R4.NodeAsync(admin, "North mezzanine", mezz, b, "MZ1");
        Assert.Equal("Mezzanine", (string?)(await R4.GetNodeAsync(admin, m))["nodeTypeName"]);

        // each add is audited once, with the path
        Assert.Equal(1L, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'location.created' AND entity_id = @id", ("id", r)));
        Assert.Equal(await fx.ClosureFromParentsAsync(o.Org.OrgId), await fx.ClosureAsync(o.Org.OrgId));
    }

    [Fact] // AST-01 add rules: required fields, allowed parent types, Site type sends to Add site, short code unique among siblings (any case), same code elsewhere allowed
    public async Task AST01_GivenAddLocation_WhenRulesBroken_ThenFieldErrorsAndNothingWritten()
    {
        var o = await R2.OrgAsync(fx, "loc-rules");
        var admin = await fx.AdminAsync(o);
        var (building, floor, room) = await fx.StandardTypesAsync(o);
        var root = await fx.RootTypeAsync(o.Org.OrgId);
        var site = o.Org.SiteId;
        var b = await R4.NodeAsync(admin, "Building A", building, site, "BLDA");
        var before = await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.location_node");

        var missing = await admin.PostAsync("/api/v1/locations", new { name = " ", shortCode = "", nodeTypeId = (Guid?)null, parentId = (Guid?)null });
        await R2.AssertStatusAsync((HttpStatusCode)422, missing);
        var errs = (await ApiClient.JsonAsync(missing))["errors"]!.AsObject();
        Assert.True(errs.ContainsKey("name") && errs.ContainsKey("shortCode") && errs.ContainsKey("nodeTypeId") && errs.ContainsKey("parentId"));
        await R4.AssertProblemFieldAsync(await R4.AddNodeAsync(admin, new string('x', 201), building, site, "X1"), "name");
        await R4.AssertProblemFieldAsync(await R4.AddNodeAsync(admin, "Too long code", building, site, new string('C', 41)), "shortCode");
        await R4.AssertProblemFieldAsync(await R4.AddNodeAsync(admin, "Floor on site", floor, site, "FX"), "nodeTypeId"); // floor only under building
        await R4.AssertProblemFieldAsync(await R4.AddNodeAsync(admin, "Another site", root, site, "S2"), "nodeTypeId"); // Site type: use Add site
        await R4.AssertProblemFieldAsync(await R4.AddNodeAsync(admin, "Building A2", building, site, "blda"), "shortCode"); // sibling code, any case
        Assert.Equal(before, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.location_node"));

        await R4.NodeAsync(admin, "Room BLDA", room, b, "BLDA"); // the same code under another parent is allowed
        Assert.Equal(HttpStatusCode.NotFound, (await R4.AddNodeAsync(admin, "Orphan", building, Guid.CreateVersion7(), "ORP")).StatusCode);
        // a technician cannot add locations; a planner can
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await R4.AddNodeAsync(await fx.TechAsync(o), "Tech shed", building, site, "TS"));
        await fx.PlannerAsync(o, "planner@qa-loc-rules.test");
        var planner = await fx.SessionAsync(o.Org.Code, "planner@qa-loc-rules.test");
        await R4.NodeAsync(planner, "Planner shed", building, site, "PS");
        // ... but cannot close one (close is an administrator action) or maintain node types
        var shed = await R4.GetNodeAsync(admin, b);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.PostAsync($"/api/v1/locations/{b}/close", new { reason = "x", rowVersion = (int)shed["rowVersion"]! }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.PostAsync("/api/v1/location-types", new { name = "Planner type" }));
    }

    [Fact] // AST-01 AC4: moving a building to another site moves its subtree, keeps the event's location at the time, writes one audit event on the building and one move record
    public async Task AST01_AC4_GivenBuildingWithHistory_WhenMovedToAnotherSite_ThenSubtreeMovesHistoryKeptOneAuditEvent()
    {
        var o = await R2.OrgAsync(fx, "loc-move");
        var admin = await fx.AdminAsync(o);
        var (building, floor, room) = await fx.StandardTypesAsync(o);
        var site2 = R4.Id(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/sites", Site("Riverside Depot"))));
        var b = await R4.NodeAsync(admin, "Building A", building, o.Org.SiteId, "BLDA");
        var f = await R4.NodeAsync(admin, "Floor 1", floor, b, "F1");
        var r = await R4.NodeAsync(admin, "Pump room", room, f, "PR");
        var r2 = await R4.NodeAsync(admin, "Store room", room, f, "SR");
        var cls = await R4.ClassAsync(admin, "Move test pumps");
        var asset = await fx.AssetAsync(o.Org.OrgId, cls, r, "AST-MOVE-1", withEvent: true);
        var auditBefore = await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM audit.audit_event");

        var moved = await R2.OkJsonAsync(await R4.MoveAsync(admin, b, site2, "Plant layout change"));
        Assert.Equal(4, (int)moved["nodesMoved"]!);
        Assert.Equal(1, (int)moved["assetsAffected"]!);
        foreach (var id in new[] { b, f, r, r2 }) Assert.Equal(site2.ToString(), (string?)(await R4.GetNodeAsync(admin, id))["siteId"]);
        Assert.Equal("Riverside Depot / Building A / Floor 1", (string?)(await R4.GetNodeAsync(admin, r))["parentPath"]);
        Assert.Equal(await fx.ClosureFromParentsAsync(o.Org.OrgId), await fx.ClosureAsync(o.Org.OrgId));

        // history is not rewritten: the asset is still at the room and its event still names the room it happened at
        Assert.Equal(r, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id_at_time FROM app.asset_status_event WHERE asset_id = @a", ("a", asset))));
        Assert.Equal(r, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id FROM app.asset WHERE id = @a", ("a", asset))));

        // exactly one audit event, on the building (none per descendant), and one move record with old/new parent and the reason
        Assert.Equal(auditBefore + 1, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM audit.audit_event"));
        var ev = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT action, entity_id::text, reason FROM audit.audit_event ORDER BY seq DESC LIMIT 1"));
        Assert.Equal($"location.moved|{b}|Plant layout change", ev.Single());
        var moves = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT location_node_id::text, previous_parent_id::text, new_parent_id::text, reason, assets_affected_count FROM app.location_move"));
        Assert.Equal($"{b}|{o.Org.SiteId}|{site2}|Plant layout change|1", moves.Single());
        var history = (await R4.GetNodeAsync(admin, b))["moves"]!.AsArray().Single()!;
        Assert.Equal("Main Plant", (string?)history["previousParentPath"]);
        Assert.Equal("Ada Admin", (string?)history["byName"]);

        // a node that is already under the target is refused, a site cannot be moved
        await R4.AssertProblemFieldAsync(await R4.MoveAsync(admin, b, site2), "newParentId");
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await R4.MoveAsync(admin, o.Org.SiteId, site2));
        // a move without a reason is refused at the field
        await R4.AssertProblemFieldAsync(await admin.PostAsync($"/api/v1/locations/{f}/move", new { newParentId = o.Org.SiteId, reason = " ", rowVersion = 1 }), "reason");
    }

    [Fact] // AST-01 AC5: moving a node under its own child (direct), under a deep descendant, or under itself is refused as a cycle and the tree is unchanged
    public async Task AST01_AC5_GivenBuildingWithDescendants_WhenMovedUnderOwnDescendant_ThenRefusedAsCycleAndTreeUnchanged()
    {
        var o = await R2.OrgAsync(fx, "loc-cycle");
        var admin = await fx.AdminAsync(o);
        var zone = await R4.TypeAsync(admin, "Zone"); // no allowed-parent limit: only the cycle rule can refuse
        var a = await R4.NodeAsync(admin, "Zone A", zone, o.Org.SiteId, "ZA");
        var child = await R4.NodeAsync(admin, "Zone A1", zone, a, "ZA1");
        var deep = await R4.NodeAsync(admin, "Zone A1x", zone, await R4.NodeAsync(admin, "Zone A1a", zone, child, "ZA1A"), "ZA1X");
        var closure = await fx.ClosureAsync(o.Org.OrgId);
        var audits = await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM audit.audit_event");

        foreach (var target in new[] { child, deep, a })
        {
            var res = await R4.MoveAsync(admin, a, target);
            await R4.AssertProblemFieldAsync(res, "newParentId");
            Assert.Contains("cycle", (string)(await ApiClient.JsonAsync(res))["errors"]!["newParentId"]![0]!, StringComparison.Ordinal);
        }

        Assert.Equal(closure, await fx.ClosureAsync(o.Org.OrgId));
        Assert.Equal(0L, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.location_move"));
        Assert.Equal(audits, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action <> 'security.access_denied'"));
    }

    [Fact] // PDM section 5 H5/H7: the database itself refuses a parent change without the closure rewrite, and a reverse ancestor pair (a cycle) cannot be stored
    public async Task A23_GivenDirectSql_WhenClosureInconsistentOrCyclic_ThenDatabaseRefuses()
    {
        var o = await R2.OrgAsync(fx, "loc-db");
        var admin = await fx.AdminAsync(o);
        var zone = await R4.TypeAsync(admin, "Zone");
        var a = await R4.NodeAsync(admin, "Zone A", zone, o.Org.SiteId, "ZA");
        var b = await R4.NodeAsync(admin, "Zone B", zone, o.Org.SiteId, "ZB");
        var a1 = await R4.NodeAsync(admin, "Zone A1", zone, a, "ZA1");

        // control: a parent change WITH the closure rewrite passes the deferred check
        var ok = await fx.AsAppAsync(o.Org.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "DELETE FROM app.location_closure WHERE descendant_id = @n AND ancestor_id = @p", ("n", a1), ("p", a));
            await Sql.ExecAsync(c, "INSERT INTO app.location_closure (org_id, ancestor_id, descendant_id, depth) VALUES (@o, @p, @n, 1)", ("o", o.Org.OrgId), ("p", b), ("n", a1));
            await Sql.ExecAsync(c, "UPDATE app.location_node SET parent_id = @p, row_version = row_version + 1 WHERE id = @n", ("p", b), ("n", a1));
            await Sql.ExecAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
            return true;
        });
        Assert.True(ok);

        // a parent change without the rewrite: ctrg_location_closure_matches_parent refuses (checked at commit; forced here)
        var err = await fx.AsAppAsync(o.Org.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "UPDATE app.location_node SET parent_id = @p, row_version = row_version + 1 WHERE id = @n", ("p", b), ("n", a1));
            return await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        });
        Assert.Equal("23514", err.SqlState);

        // the reverse pair (a1 above a) would close a cycle: the closure unique index refuses it
        err = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "INSERT INTO app.location_closure (org_id, ancestor_id, descendant_id, depth) VALUES (@o, @a1, @a, 1)",
            ("o", o.Org.OrgId), ("a1", a1), ("a", a)));
        Assert.Equal("23505", err.SqlState);
        // and a self parent is refused by its check constraint
        err = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.location_node SET parent_id = id, row_version = row_version + 1 WHERE id = @a", ("a", a)));
        Assert.Equal("23514", err.SqlState);
        Assert.Equal(await fx.ClosureFromParentsAsync(o.Org.OrgId), await fx.ClosureAsync(o.Org.OrgId));
    }

    [Fact] // fn-ast-hierarchy-integrity: moves serialize under the organization lock; two crossing moves (X under Y, Y under X) never both succeed
    public async Task A23_GivenConcurrentCrossingMoves_WhenRunTogether_ThenSerializedOneRefusedAndClosureConsistent()
    {
        var o = await R2.OrgAsync(fx, "loc-concurrent");
        var admin = await fx.AdminAsync(o);
        var zone = await R4.TypeAsync(admin, "Zone");
        var x = await R4.NodeAsync(admin, "Zone X", zone, o.Org.SiteId, "ZX");
        var y = await R4.NodeAsync(admin, "Zone Y", zone, o.Org.SiteId, "ZY");
        var w = await R4.NodeAsync(admin, "Zone W", zone, o.Org.SiteId, "ZW");

        // 1) the lock blocks: while another session holds it, a move waits; it completes once the lock is released
        await using (var holder = await fx.OpenAsync(DbRole.App))
        {
            await using var tx = await holder.BeginTransactionAsync();
            await Sql.ExecAsync(holder, "SELECT set_config('app.org_id', @o, true)", ("o", o.Org.OrgId.ToString()));
            await Sql.ExecAsync(holder, "SELECT pg_advisory_xact_lock(hashtextextended(@k, 0))", ("k", "wrenchwell.location_move." + o.Org.OrgId.ToString("N")));
            var rv = (int)(await R4.GetNodeAsync(admin, w))["rowVersion"]!;
            var waiting = fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<LocationService>().MoveAsync(w, new MoveLocation(x, "Waits for the lock", rv)));
            await Task.Delay(750);
            Assert.False(waiting.IsCompleted, "the move must wait while the organization's move lock is held");
            await tx.RollbackAsync();
            var done = await waiting;
            Assert.Equal(x, done.Location.ParentId);
        }

        // 2) crossing moves started together: exactly one wins, the other is refused as a cycle
        var rvx = (int)(await R4.GetNodeAsync(admin, x))["rowVersion"]!;
        var rvy = (int)(await R4.GetNodeAsync(admin, y))["rowVersion"]!;
        async Task<string> Run(Guid node, Guid parent, int rv)
        {
            try
            {
                await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<LocationService>().MoveAsync(node, new MoveLocation(parent, "Crossing move", rv)));
                return "ok";
            }
            catch (ValidationException v) when (v.Errors.ContainsKey("newParentId"))
            {
                return "cycle";
            }
        }

        var results = await Task.WhenAll(Run(x, y, rvx), Run(y, x, rvy));
        Assert.Equal(["cycle", "ok"], results.Order().ToList());
        Assert.Equal(await fx.ClosureFromParentsAsync(o.Org.OrgId), await fx.ClosureAsync(o.Org.OrgId));
    }

    [Fact] // PLT-11 AC5 + FS close: a closed site or node refuses new children (its whole subtree); existing records stay readable; no delete; reopen needs the parent open
    public async Task PLT11_AC5_GivenClosedSiteOrNode_WhenAddingBelow_ThenRefusedAndRecordsStayReadable()
    {
        var o = await R2.OrgAsync(fx, "loc-close");
        var admin = await fx.AdminAsync(o);
        var (building, floor, room) = await fx.StandardTypesAsync(o);
        var b = await R4.NodeAsync(admin, "Building A", building, o.Org.SiteId, "BLDA");
        var f = await R4.NodeAsync(admin, "Floor 1", floor, b, "F1");
        var r = await R4.NodeAsync(admin, "Pump room", room, f, "PR");
        var cls = await R4.ClassAsync(admin, "Close test pumps");
        await fx.AssetAsync(o.Org.OrgId, cls, r, "AST-CLOSE-1");

        // close the building (it has children and an asset: allowed, they remain)
        var bn = await R4.GetNodeAsync(admin, b);
        await R4.AssertProblemFieldAsync(await admin.PostAsync($"/api/v1/locations/{b}/close", new { reason = "", rowVersion = (int)bn["rowVersion"]! }), "reason");
        var closed = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/locations/{b}/close", new { reason = "Building vacated", rowVersion = (int)bn["rowVersion"]! }));
        Assert.Equal("closed", (string?)closed["status"]);
        var roomNode = await R4.GetNodeAsync(admin, r); // still readable, and says why it is closed for placement
        Assert.Equal("active", (string?)roomNode["status"]);
        Assert.Equal("Building A", (string?)roomNode["closedAncestorName"]);
        Assert.Equal(1, (int)roomNode["assetCount"]!);
        await R4.AssertProblemFieldAsync(await R4.AddNodeAsync(admin, "New room", room, f, "NR"), "parentId");
        Assert.False(await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<ILocationDirectory>().IsOpenForNewAssetsAsync(r)));
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PutAsync($"/api/v1/locations/{b}", new { name = "Renamed", nodeTypeId = building, shortCode = "BLDA", rowVersion = (int)closed["rowVersion"]! }));
        // reopening the room is refused while the building above it is closed
        var floorNode = await R4.GetNodeAsync(admin, f);
        var fClosed = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/locations/{f}/close", new { reason = "Floor shut", rowVersion = (int)floorNode["rowVersion"]! }));
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/locations/{f}/reopen", new { reason = "Back", rowVersion = (int)fClosed["rowVersion"]! }));
        var reopened = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/locations/{b}/reopen", new { reason = "Tenant found", rowVersion = (int)closed["rowVersion"]! }));
        Assert.Equal("active", (string?)reopened["status"]);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/locations/{f}/reopen", new { reason = "Back", rowVersion = (int)fClosed["rowVersion"]! }));
        Assert.True(await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<ILocationDirectory>().IsOpenForNewAssetsAsync(r)));
        var actions = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT action || '|' || coalesce(reason, '') FROM audit.audit_event WHERE entity_id = @b AND action IN ('location.closed', 'location.reopened') ORDER BY seq", ("b", b)));
        Assert.Equal(["location.closed|Building vacated", "location.reopened|Tenant found"], actions);

        // a closed SITE refuses new nodes anywhere below it (PLT-11 AC5); its records stay readable
        var site = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/sites/{o.Org.SiteId}"));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/sites/{o.Org.SiteId}/close", new { reason = "Site sold", rowVersion = (int)site["rowVersion"]! }));
        await R4.AssertProblemFieldAsync(await R4.AddNodeAsync(admin, "Shed", building, o.Org.SiteId, "SHED"), "parentId");
        await R4.AssertProblemFieldAsync(await R4.AddNodeAsync(admin, "Late room", room, f, "LR"), "parentId");
        Assert.False(await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<ILocationDirectory>().IsOpenForNewAssetsAsync(r)));
        await R4.GetNodeAsync(admin, r);
        // the root node is closed on the site screen, not here; there is no delete route; the database refuses a delete
        var siteNode = await R4.GetNodeAsync(admin, o.Org.SiteId);
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/locations/{o.Org.SiteId}/reopen", new { reason = "x", rowVersion = (int)siteNode["rowVersion"]! }));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await admin.SendAsync(HttpMethod.Delete, $"/api/v1/locations/{r}", null)).StatusCode);
        Assert.Equal("42501", (await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.location_node WHERE id = @id", ("id", r)))).SqlState);
        var siteNow = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/sites/{o.Org.SiteId}"));
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/sites/{o.Org.SiteId}/reopen", new { reason = "Sale fell through", rowVersion = (int)siteNow["rowVersion"]! }));
    }

    [Fact] // AST-01 edit: rename and type change audited with old and new values; a stale version is refused (412); a site is edited on the site screen
    public async Task AST01_GivenLocation_WhenEdited_ThenAuditedAndVersionChecked()
    {
        var o = await R2.OrgAsync(fx, "loc-edit");
        var admin = await fx.AdminAsync(o);
        var (building, floor, room) = await fx.StandardTypesAsync(o);
        var b = await R4.NodeAsync(admin, "Building A", building, o.Org.SiteId, "BLDA");
        var r = await R4.NodeAsync(admin, "Store", room, b, "ST");
        var n = await R4.GetNodeAsync(admin, r);
        var edited = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/locations/{r}", new { name = "Mezzanine floor", nodeTypeId = floor, shortCode = "MF", description = "Upper level", rowVersion = (int)n["rowVersion"]! }));
        Assert.Equal("Floor", (string?)edited["nodeTypeName"]);
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await admin.PutAsync($"/api/v1/locations/{r}", new { name = "Stale", nodeTypeId = floor, shortCode = "MF", rowVersion = (int)n["rowVersion"]! }));
        var ev = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT old_value::text, new_value::text FROM audit.audit_event WHERE action = 'location.updated' AND entity_id = @r", ("r", r)));
        Assert.Contains("Store", ev.Single(), StringComparison.Ordinal);
        Assert.Contains("Mezzanine floor", ev.Single(), StringComparison.Ordinal);
        var site = await R4.GetNodeAsync(admin, o.Org.SiteId);
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PutAsync($"/api/v1/locations/{o.Org.SiteId}", new { name = "X", nodeTypeId = building, shortCode = "X", rowVersion = (int)site["rowVersion"]! }));
    }

    [Fact] // scr-ast-location-list: search by name or short code (prefix, tsvector) shows the full path; closed nodes only when asked; node type filter
    public async Task AST01_GivenTree_WhenSearching_ThenMatchesWithFullPath()
    {
        var o = await R2.OrgAsync(fx, "loc-search");
        var admin = await fx.AdminAsync(o);
        var (building, floor, room) = await fx.StandardTypesAsync(o);
        var b = await R4.NodeAsync(admin, "Building A", building, o.Org.SiteId, "BLDA");
        var f = await R4.NodeAsync(admin, "Floor 1", floor, b, "F1");
        var p = await R4.NodeAsync(admin, "Pump room", room, f, "PR");
        var old = await R4.NodeAsync(admin, "Old pump house", building, o.Org.SiteId, "OPH");
        var on = await R4.GetNodeAsync(admin, old);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/locations/{old}/close", new { reason = "Demolished", rowVersion = (int)on["rowVersion"]! }));

        var hits = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/locations?q=pum"));
        var row = hits["items"]!.AsArray().Single()!;
        Assert.Equal(p.ToString(), (string?)row["id"]);
        Assert.Equal("Main Plant / Building A / Floor 1 / Pump room", (string?)row["path"]);
        Assert.Equal(room.ToString(), (string?)row["nodeTypeId"]);
        Assert.Equal(2, (int)(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/locations?q=pump&includeClosed=true")))["total"]!);
        Assert.Equal(1, (int)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/locations?q=blda")))["total"]!);
        Assert.Equal(0, (int)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/locations?q=pump&nodeTypeId={building}")))["total"]!);
        Assert.Equal(0, (int)(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/locations?q=zzzz")))["total"]!);
        Assert.Equal(0, (int)(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/locations?q=%25%25")))["total"]!);
    }

    [Fact] // PLT-11 AC1/AC3 on locations (FS scr-ast-location-list): a user scoped to one site sees only that site's subtree; another site's node is 404 (denial audited), also for add and move
    public async Task PLT11_GivenSiteScopedPlanner_WhenBrowsingSearchingAndWriting_ThenOnlyOwnSiteSubtree()
    {
        var o = await R2.OrgAsync(fx, "loc-scope");
        var admin = await fx.AdminAsync(o);
        var (building, _, room) = await fx.StandardTypesAsync(o);
        var site2 = R4.Id(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/sites", Site("Far Depot"))));
        var own = await R4.NodeAsync(admin, "Workshop north", building, o.Org.SiteId, "WN");
        var far = await R4.NodeAsync(admin, "Workshop far", building, site2, "WF");
        var farRoom = await R4.NodeAsync(admin, "Workshop far store", room, far, "WFS");
        var email = "planner@qa-loc-scope.test";
        var plannerId = await fx.PlannerAsync(o, email, [o.Org.SiteId]);
        var planner = await fx.SessionAsync(o.Org.Code, email);

        var roots = (await R2.OkJsonAsync(await planner.GetAsync("/api/v1/locations/tree")))["items"]!.AsArray();
        Assert.Equal([o.Org.SiteId.ToString()], roots.Select(x => (string)x!["id"]!).ToList());
        var hits = (await R2.OkJsonAsync(await planner.GetAsync("/api/v1/locations?q=workshop")))["items"]!.AsArray();
        Assert.Equal([own.ToString()], hits.Select(x => (string)x!["id"]!).ToList());
        Assert.Equal(3, (int)(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/locations?q=workshop")))["total"]!); // control: the administrator sees all

        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await planner.GetAsync($"/api/v1/locations/{far}"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await planner.GetAsync($"/api/v1/locations/tree?parentId={site2}"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await R4.AddNodeAsync(planner, "Sneaky", room, far, "SN"));
        var ownNode = await R4.GetNodeAsync(planner, own);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await planner.PostAsync($"/api/v1/locations/{own}/move", new { newParentId = far, reason = "x", rowVersion = (int)ownNode["rowVersion"]! }));
        Assert.True(await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @u AND new_value::text LIKE @p",
            ("u", plannerId), ("p", $"%{far}%")) >= 1);
        Assert.Equal(far.ToString(), (string?)(await R4.GetNodeAsync(admin, farRoom))["parentId"]);
    }

    [Fact] // AST-01 SME lens: depth is unlimited with a soft warning above the rule's number of levels (rule data, not code); creation is never blocked
    public async Task AST01_GivenDeepChain_WhenAboveRuleLevels_ThenSoftWarningFromRuleData()
    {
        var o = await R2.OrgAsync(fx, "loc-depth");
        var admin = await fx.AdminAsync(o);
        var warnAbove = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<int>(c, """
            SELECT v.value_number::int FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
            WHERE s.name = 'platform.location_defaults' AND v.rule_key = 'location.depth_warning_levels'
            """));
        var zone = await R4.TypeAsync(admin, "Zone");
        var parent = o.Org.SiteId;
        JsonObject? node = null;
        for (var level = 2; level <= warnAbove + 1; level++)
        {
            parent = await R4.NodeAsync(admin, $"Zone level {level}", zone, parent, $"Z{level}");
            node = await R4.GetNodeAsync(admin, parent);
            Assert.Equal(level > warnAbove, (bool)node["guidance"]!["exceeded"]!);
        }

        Assert.Equal(warnAbove, (int)node!["guidance"]!["warnAboveLevels"]!);
        Assert.False(string.IsNullOrEmpty((string?)node["guidance"]!["citation"]));
        var tree = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/locations/tree"));
        Assert.Equal(warnAbove + 1, (int)tree["treeLevels"]!);
        Assert.True((bool)tree["guidance"]!["exceeded"]!);
    }

    [Fact] // ref-ast-location-types: rename, allowed parents, make inactive (stays on nodes, not offered for new ones); the site type is the only root and cannot be made inactive
    public async Task AST01_GivenLocationTypes_WhenMaintained_ThenInUseTypeInactiveNotDeleted()
    {
        var o = await R2.OrgAsync(fx, "loc-types");
        var admin = await fx.AdminAsync(o);
        var root = await fx.RootTypeAsync(o.Org.OrgId);
        var shed = await R4.TypeAsync(admin, "Shed", root);
        var n = await R4.NodeAsync(admin, "Garden shed", shed, o.Org.SiteId, "GS");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/location-types", new { name = "shed" }), "name");
        var t = (await R2.OkArrayAsync(await admin.GetAsync("/api/v1/location-types"))).Single(x => (string?)x!["id"] == shed.ToString())!;
        Assert.Equal(1, (int)t["nodeCount"]!);
        var renamed = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/location-types/{shed}", new { name = "Outbuilding", levelGuidance = "Small buildings", allowedParentTypeIds = new[] { root }, rowVersion = (int)t["rowVersion"]! }));
        Assert.Equal("Outbuilding", (string?)renamed["name"]);
        Assert.Equal("Outbuilding", (string?)(await R4.GetNodeAsync(admin, n))["nodeTypeName"]);
        await R4.AssertProblemFieldAsync(await admin.PostAsync($"/api/v1/location-types/{shed}/deactivate", new { reason = "" }), "reason");
        var inactive = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/location-types/{shed}/deactivate", new { reason = "Not used any more" }));
        Assert.False((bool)inactive["active"]!);
        Assert.Equal("Outbuilding", (string?)(await R4.GetNodeAsync(admin, n))["nodeTypeName"]);
        await R4.AssertProblemFieldAsync(await R4.AddNodeAsync(admin, "Another shed", shed, o.Org.SiteId, "AS"), "nodeTypeId");
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/location-types/{root}/deactivate", new { reason = "x" }));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await admin.SendAsync(HttpMethod.Delete, $"/api/v1/location-types/{shed}", null)).StatusCode);
        Assert.Equal(1L, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.location_node_type WHERE is_root_type"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await (await fx.TechAsync(o)).PostAsync("/api/v1/location-types", new { name = "Tech type" }));
    }

    [Fact] // ILocationDirectory (contract for the asset module): site, path, open state, descendants for roll-ups
    public async Task AST01_GivenTree_WhenAskingTheDirectory_ThenSitePathOpenAndDescendants()
    {
        var o = await R2.OrgAsync(fx, "loc-directory");
        var admin = await fx.AdminAsync(o);
        var (building, floor, room) = await fx.StandardTypesAsync(o);
        var b = await R4.NodeAsync(admin, "Building A", building, o.Org.SiteId, "BLDA");
        var f = await R4.NodeAsync(admin, "Floor 1", floor, b, "F1");
        var r = await R4.NodeAsync(admin, "Pump room", room, f, "PR");
        var result = await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var d = sp.GetRequiredService<ILocationDirectory>();
            return (Ref: await d.FindAsync(r), Site: await d.SiteOfAsync(r), Path: await d.AncestorPathAsync(r), Open: await d.IsOpenForNewAssetsAsync(r),
                Below: await d.DescendantIdsAsync(b), BelowOnly: await d.DescendantIdsAsync(b, includeSelf: false), Texts: await d.PathTextsAsync([r, f]),
                Missing: await d.FindAsync(Guid.CreateVersion7()), MissingOpen: await d.IsOpenForNewAssetsAsync(Guid.CreateVersion7()));
        });
        Assert.Equal(4, result.Ref!.Level);
        Assert.Equal(o.Org.SiteId, result.Site);
        Assert.Equal(o.Org.SiteId, result.Ref.SiteId);
        Assert.Equal(["Main Plant", "Building A", "Floor 1", "Pump room"], result.Path.Select(p => p.Name).ToList());
        Assert.True(result.Open);
        Assert.Equal(new[] { b, f, r }.Order().ToList(), result.Below.Order().ToList());
        Assert.Equal(new[] { f, r }.Order().ToList(), result.BelowOnly.Order().ToList());
        Assert.Equal("Main Plant / Building A / Floor 1 / Pump room", result.Texts[r]);
        Assert.Null(result.Missing);
        Assert.False(result.MissingOpen);
    }
}
