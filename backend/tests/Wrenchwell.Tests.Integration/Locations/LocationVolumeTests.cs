using System.Diagnostics;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Locations;

/// <summary>
/// Standards Guide #5 (volume): a tree of about 5,000 nodes is built (set-based data setup, closure rows included, every
/// row checked by the deferred closure trigger at commit), then a 501-node building is moved to another site through the
/// API (closure rewrite under the lock, one audit event), and the tree and search endpoints are timed at that volume.
/// Timings are written to the test output; the thresholds are generous ceilings, not targets.
/// </summary>
public sealed class LocationVolumeTests(TestDatabase fx)
{
    private const int Buildings = 10;
    private const int FloorsPerBuilding = 10;
    private const int RoomsPerFloor = 49;

    private static void Report(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    [Fact] // AST-01 volume: ~5,000 nodes build and a 500-node subtree move completes, closure consistent, one audit event
    public async Task AST01_Volume_Given5000NodeTree_WhenMoving500NodeBranch_ThenFastAndConsistent()
    {
        var o = await R2.OrgAsync(fx, "loc-volume");
        var admin = await fx.AdminAsync(o);
        var (building, floor, room) = await fx.StandardTypesAsync(o);
        var site2 = R4.Id(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/sites", new
        {
            name = "Volume Depot", addressLine1 = "2 Sample Street", city = "Springfield", country = "US", timeZone = "America/Chicago",
        })));
        var actor = SystemActor.Id;
        var org = o.Org.OrgId;

        const string closureFor = """
            INSERT INTO app.location_closure (org_id, ancestor_id, descendant_id, depth)
            SELECT n.org_id, c.ancestor_id, n.id, c.depth + 1 FROM app.location_node n
            JOIN app.location_closure c ON c.org_id = n.org_id AND c.descendant_id = n.parent_id
            WHERE n.name LIKE @p
            UNION ALL SELECT n.org_id, n.id, n.id, 0 FROM app.location_node n WHERE n.name LIKE @p
            """;
        var build = Stopwatch.StartNew();
        await fx.AsAppAsync(org, async c =>
        {
            await Sql.ExecAsync(c, """
                INSERT INTO app.location_node (org_id, id, name, short_code, node_type_id, parent_id, is_root, created_by, updated_by)
                SELECT @o, uuidv7(), 'Vol building ' || g, 'VB' || g, @t, @site, false, @a, @a FROM generate_series(1, @n) g
                """, ("o", org), ("t", building), ("site", o.Org.SiteId), ("a", actor), ("n", Buildings));
            await Sql.ExecAsync(c, closureFor, ("p", "Vol building %"));
            await Sql.ExecAsync(c, """
                INSERT INTO app.location_node (org_id, id, name, short_code, node_type_id, parent_id, is_root, created_by, updated_by)
                SELECT @o, uuidv7(), 'Vol floor ' || b.short_code || '-' || g, 'F' || g, @t, b.id, false, @a, @a
                FROM app.location_node b CROSS JOIN generate_series(1, @n) g WHERE b.name LIKE 'Vol building %'
                """, ("o", org), ("t", floor), ("a", actor), ("n", FloorsPerBuilding));
            await Sql.ExecAsync(c, closureFor, ("p", "Vol floor %"));
            await Sql.ExecAsync(c, """
                INSERT INTO app.location_node (org_id, id, name, short_code, node_type_id, parent_id, is_root, created_by, updated_by)
                SELECT @o, uuidv7(), 'Vol room ' || f.name || '-' || g, 'R' || g, @t, f.id, false, @a, @a
                FROM app.location_node f CROSS JOIN generate_series(1, @n) g WHERE f.name LIKE 'Vol floor %'
                """, ("o", org), ("t", room), ("a", actor), ("n", RoomsPerFloor));
            await Sql.ExecAsync(c, closureFor, ("p", "Vol room %"));
            return true;
        }, commit: true); // the deferred closure trigger checks every inserted node at this commit
        build.Stop();

        var nodes = await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.location_node"));
        Assert.True(nodes >= 5000, $"expected at least 5,000 nodes, found {nodes}");
        var target = await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.location_node WHERE name = 'Vol building 1'"));
        var branch = await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.location_closure WHERE ancestor_id = @b", ("b", target)));
        Assert.True(branch >= 500, $"the moved branch should hold at least 500 nodes, found {branch}");

        var tree = Stopwatch.StartNew();
        var level2 = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/locations/tree?parentId={o.Org.SiteId}"));
        tree.Stop();
        Assert.Equal(Buildings, level2["items"]!.AsArray().Count);
        var search = Stopwatch.StartNew();
        var hits = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/locations?q=vol%20room&pageSize=25"));
        search.Stop();
        Assert.Equal(Buildings * FloorsPerBuilding * RoomsPerFloor, (int)hits["total"]!);

        var audits = await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event"));
        var move = Stopwatch.StartNew();
        var moved = await R2.OkJsonAsync(await R4.MoveAsync(admin, target, site2, "Volume move"));
        move.Stop();
        Assert.Equal(branch, (long)(int)moved["nodesMoved"]!);
        Assert.Equal(audits + 1, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event")));
        var check = Stopwatch.StartNew();
        Assert.Equal(await fx.ClosureFromParentsAsync(org), await fx.ClosureAsync(org));
        check.Stop();
        Assert.Equal(branch, await fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.location_closure WHERE ancestor_id = @s AND descendant_id IN (SELECT descendant_id FROM app.location_closure WHERE ancestor_id = @b)", ("s", site2), ("b", target))));

        Report($"AST-01 volume: {nodes} nodes built (set-based, closure checked at commit) in {build.ElapsedMilliseconds} ms");
        Report($"AST-01 volume: tree level of {Buildings} buildings in {tree.ElapsedMilliseconds} ms; search over {(int)hits["total"]!} rooms (first page) in {search.ElapsedMilliseconds} ms");
        Report($"AST-01 volume: subtree move of {branch} nodes across sites through the API in {move.ElapsedMilliseconds} ms; closure re-derived and compared in {check.ElapsedMilliseconds} ms");
        Console.WriteLine($"[R4 volume] nodes={nodes} build_ms={build.ElapsedMilliseconds} tree_ms={tree.ElapsedMilliseconds} search_ms={search.ElapsedMilliseconds} move_nodes={branch} move_ms={move.ElapsedMilliseconds}");

        Assert.True(build.Elapsed < TimeSpan.FromSeconds(60), $"building the tree took {build.ElapsedMilliseconds} ms");
        Assert.True(tree.Elapsed < TimeSpan.FromSeconds(3), $"a tree level took {tree.ElapsedMilliseconds} ms");
        Assert.True(search.Elapsed < TimeSpan.FromSeconds(3), $"search took {search.ElapsedMilliseconds} ms");
        Assert.True(move.Elapsed < TimeSpan.FromSeconds(10), $"the 500-node move took {move.ElapsedMilliseconds} ms");
    }
}
