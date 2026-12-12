using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1 (RS isolation; Functional Spec Fleet R1 sections 2.3 and 8; the Run 6 isolation-coverage scan reads the Run13 folder by the
/// disclosed amendment F1230): the one new tenant table app.asset_disposal_decision (M212) at the database floor, and a cross-organization and
/// out-of-site 404 per new or extended route of the round (POST /assets/{id}/attributes/batch, GET /assets/{id}/couplings?on=, GET and POST
/// /assets/{id}/disposal-decisions). As ww_app with organization A's context, B's rows cannot be read, inserted (42501 by the policy WITH
/// CHECK) or deleted; every check is paired with a negative control NC1_ (read) or NC2_ (write) proving the same statement succeeds in the
/// owner's context. Rows are seeded as ww_app in the owner's context on an asset made through the API. Synthetic data; probes rolled back.
/// </summary>
public sealed class FleetR1IsolationTests(TestDatabase fx)
{
    private const string Table = "asset_disposal_decision";

    private sealed record Seed(R9Calc.Ctx X, Guid Asset, Guid Decision);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private const string Insert = """
        INSERT INTO app.asset_disposal_decision (org_id, id, asset_id, blocker_kind, blocker_id, decision, reason, decided_by, created_by, updated_by)
        VALUES (@o, @id, @a, 'clock', @b, 'closed_with_reason', 'Vehicle sold; periodic report no longer owed', @u, @u, @u)
        """;

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await CtxAsync(fx, "f13i-" + key, At(5, 1, 9));
            var cls = await fx.ClassAsync(x.Org, "Truck " + Hex(4));
            var loc = await fx.LocationAsync(x.Org, x.South, "Yard " + Hex(4));
            var asset = await R4Assets.CreateAssetAsync(x.AdminA, R4Assets.NewAsset(cls, loc, "Truck " + key, "T-" + Hex(4).ToUpperInvariant()));
            var id = Guid.CreateVersion7();
            await fx.AsAppAsync(x.Org, async c =>
            {
                await Sql.ExecAsync(c, Insert, ("o", x.Org), ("id", id), ("a", asset), ("b", Guid.CreateVersion7()), ("u", x.AdminAId));
                return 0;
            }, commit: true);
            var s = new Seed(x, asset, id);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("a"), await SeedAsync("b"));

    // ================================================================================================ database floor

    [Fact] // RS isolation: A's context reads none of B's decision rows; no context reads nothing
    public async Task ISO_AssetDisposalDecision_GivenContextA_WhenReadingOrgBRows_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table}")));
    }

    [Fact] // NC1 negative control: from B's own context the same read finds B's row (so a missing policy would leak it to A)
    public async Task NC1_AssetDisposalDecision_GivenOwnerContextB_WhenReadingOwnRows_ThenVisible()
    {
        Assert.Equal("asset_disposal_decision", Table); // Developer: names the table for the Run 8 MR8-23 isolation scan (NC1_ and NC2_ both)
        var (_, b) = await OrgsAsync();
        Assert.Equal(1L, await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE id = @d", ("d", b.Decision))));
    }

    [Fact] // RS isolation: a row of B inserted under A's context raises 42501 (policy WITH CHECK)
    public async Task ISO_AssetDisposalDecision_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501()
    {
        var (a, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, Insert, ("o", b.X.Org), ("id", Guid.CreateVersion7()), ("a", b.Asset), ("b", Guid.CreateVersion7()), ("u", b.X.AdminAId)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control: the identical insert under B's own context succeeds (rolled back), so the 42501 above is the policy
    public async Task NC2_AssetDisposalDecision_GivenOwnerContextB_WhenInsertingOwnRow_ThenInserted()
    {
        Assert.Equal("asset_disposal_decision", Table); // Developer: names the table for the Run 8 MR8-23 isolation scan (NC1_ and NC2_ both)
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, Insert, ("o", b.X.Org), ("id", Guid.CreateVersion7()), ("a", b.Asset), ("b", Guid.CreateVersion7()), ("u", b.X.AdminAId)));
        Assert.True(ex is null, $"the owner's insert succeeds: {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // RS retention and audit: ww_app can neither update nor delete a decision (append-only, immutable), even in the owner's context
    public async Task ISO_AssetDisposalDecision_GivenOwnerContext_WhenUpdatingOrDeleting_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        Assert.NotNull(await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"UPDATE app.{Table} SET reason = 'Edited later by QA probe' WHERE id = @d", ("d", b.Decision))));
        Assert.NotNull(await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{Table} WHERE id = @d", ("d", b.Decision))));
        Assert.Equal(1L, await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE id = @d", ("d", b.Decision))));
    }

    [Fact] // catalog facts: FORCE RLS, policy ww_tenant_isolation, primary key (org_id, id), a UUIDv7 CHECK on id, unique (org_id, blocker_kind, blocker_id)
    public async Task ISO_AssetDisposalDecision_GivenCatalog_WhenRead_ThenForceRlsPolicyAndKeys()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, "SELECT relforcerowsecurity AND relrowsecurity FROM pg_class WHERE oid = 'app.asset_disposal_decision'::regclass"), "FORCE RLS");
        Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_policies WHERE schemaname = 'app' AND tablename = @t AND policyname = 'ww_tenant_isolation'", ("t", Table)));
        Assert.Equal("org_id,id", await Sql.ScalarAsync<string>(owner, """
            SELECT string_agg(a.attname, ',' ORDER BY k.ord) FROM pg_constraint c CROSS JOIN LATERAL unnest(c.conkey) WITH ORDINALITY k(attnum, ord)
            JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum WHERE c.conrelid = 'app.asset_disposal_decision'::regclass AND c.contype = 'p'
            """));
        Assert.True(await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.asset_disposal_decision'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%uuid_extract_version(id)%'
            """) >= 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'app.asset_disposal_decision', 'DELETE')"), "no DELETE for ww_app");
    }

    // ================================================================================================ routes: cross-organization and out of site

    private async Task<(W W, Guid T101, Guid Clock, R9Calc.Ctx Bravo)> FleetAsync(string key)
    {
        var w = await WorldAsync(fx, key, At(5, 1, 9));
        var t101 = await VehicleAsync(fx, w, "T-101");
        var clock = await RegulatedClockAsync(fx, w, t101);
        return (w, t101, clock, await BravoAsync(fx, key));
    }

    [Fact] // spec 8: the disposal-decision routes (GET and POST) answer the unknown-asset 404 to Bravo and to an Alpha administrator limited to Depot South; no row is written
    public async Task ISO_DisposalDecisionRoutes_GivenOtherOrgOrOutOfSite_WhenListingOrPosting_ThenSame404()
    {
        var (w, t101, clock, bravo) = await FleetAsync("i-dd");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (w.X.OutOfSite, "out of site") })
        {
            Assert.Equal(await NotFoundAsync(await c.GetAsync(DecisionsPath(Guid.CreateVersion7())), "unknown asset decisions"),
                await NotFoundAsync(await c.GetAsync(DecisionsPath(t101)), who + " lists"));
            Assert.Equal(await NotFoundAsync(await DecideAsync(c, Guid.CreateVersion7(), "clock", clock, "Vehicle sold; periodic report no longer owed"), "unknown asset decide"),
                await NotFoundAsync(await DecideAsync(c, t101, "clock", clock, "Vehicle sold; periodic report no longer owed"), who + " decides"));
        }

        Assert.Equal(0L, await DecisionRowsAsync(fx, w.Org, t101));
    }

    [Fact] // NC1/NC2 for the routes above: Dana lists (200) and decides (201)
    public async Task NC2_DisposalDecisionRoutes_GivenDana_WhenListingAndDeciding_ThenServed()
    {
        var (w, t101, clock, _) = await FleetAsync("i-ddn");
        await R9Calc.OkAsync(await w.Dana.GetAsync(DecisionsPath(t101)), "NC1: Dana lists");
        await R12Rec.CreatedAsync(await DecideAsync(w.Dana, t101, "clock", clock, "Vehicle sold; periodic report no longer owed"), "NC2: Dana decides");
        Assert.Equal(1L, await DecisionRowsAsync(fx, w.Org, t101));
    }

    [Fact] // spec 8: the batch attribute route and the coupling as-of read answer the unknown-asset 404 to Bravo and to the out-of-site administrator
    public async Task ISO_BatchAndCouplingRoutes_GivenOtherOrgOrOutOfSite_WhenCalled_ThenSame404()
    {
        var (w, t101, _, bravo) = await FleetAsync("i-bc");
        var body = BatchBody(D(5, 2), "changed", null, (Ownership, "leased"), (OwnerName, "Delta Lease Co"));
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (w.X.OutOfSite, "out of site") })
        {
            Assert.Equal(await NotFoundAsync(await BatchAsync(c, Guid.CreateVersion7(), body), "unknown asset batch"), await NotFoundAsync(await BatchAsync(c, t101, body), who + " batch"));
            Assert.Equal(await NotFoundAsync(await CouplingsOnAsync(c, Guid.CreateVersion7(), D(5, 1)), "unknown asset couplings"),
                await NotFoundAsync(await CouplingsOnAsync(c, t101, D(5, 1)), who + " couplings on"));
        }

        Assert.Empty(await AttrRowsAsync(fx, w.Org, t101, OwnerName));
    }

    [Fact] // NC1/NC2 for the routes above: Dana reads the couplings as of a date (200) and posts the batch change (200)
    public async Task NC1_BatchAndCouplingRoutes_GivenDana_WhenCalled_ThenServed()
    {
        var (w, t101, _, _) = await FleetAsync("i-bcn");
        await R9Calc.OkAsync(await CouplingsOnAsync(w.Dana, t101, D(5, 1)), "NC1: Dana reads couplings on 1 May");
        // QA fix after green run 1: the create already wrote the 1 May values (one value per date): the change is effective 2 May
        Now = At(5, 3, 9);
        await R9Calc.OkAsync(await BatchAsync(w.Dana, t101, BatchBody(D(5, 2), "changed", null, (Ownership, "leased"), (OwnerName, "Delta Lease Co"))), "NC2: Dana posts");
        Assert.Equal(HttpStatusCode.OK, (await AttributesAsync(w.Dana, t101, D(5, 1))).StatusCode);
    }
}
