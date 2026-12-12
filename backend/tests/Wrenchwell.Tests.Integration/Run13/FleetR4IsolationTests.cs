using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R4 (RS isolation; Functional Spec Fleet R4 sections 2 and 8; contract 11). R4 adds no table (spec 2): the round widens
/// app.pack_record_link (link kind qualification), app.asset_status_event (source official_order) and app.qualification_type (basis_schema,
/// ends_on_deactivation), and writes the four new record types into app.pack_record. The database floor is proven on app.pack_record_link
/// and app.pack_record with the new values (as ww_app in organization A's context B's rows cannot be read or inserted, 42501 by the policy
/// WITH CHECK), each paired with a negative control NC1_ (owner-context read) or NC2_ (owner-context write, rolled back) naming its table.
/// The route checks cover the reads the round extends: GET /records/stamps?assetId=, the vehicle packet request, the work order
/// qualification requirements and the pending anchors of a record, for Bravo's administrator and the Alpha administrator limited to Depot
/// South. Synthetic data; probes rolled back.
/// </summary>
public sealed class FleetR4IsolationTests(TestDatabase fx)
{
    private sealed record Seed(Pi P, Guid Evidence);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var p = await R4WorldAsync(fx, "iso" + key, alsoSouth: true);
            await MoveAsync(fx, p.W, At(2, 8, 9));
            var doc = await DocAsync(fx, p.W, p.Trk101);
            var rec = await RecordAsync(p.Dana, PeriodicEvidence, p.North, "PIE-ISO-" + key.ToUpperInvariant(),
                EvidenceFields("outside", null, "Ana Pellegrin", "Gulf Coast Truck Repair", "program_or_certificate", doc));
            var s = new Seed(p, rec);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("a"), await SeedAsync("b"));

    private const string LinkInsert = """
        INSERT INTO app.pack_record_link (org_id, id, pack_record_id, link_kind, target_id, created_by, updated_by)
        VALUES (@o, uuidv7(), @r, 'qualification', uuidv7(), @u, @u)
        """;

    // ================================================================================================ database floor: app.pack_record

    [Fact] // RS isolation: A's context reads none of B's pack_record rows of the R4 record types; no context reads nothing
    public async Task ISO_PackRecord_GivenContextA_WhenReadingOrgBEvidence_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.P.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.pack_record WHERE id = @r", ("r", b.Evidence))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.pack_record WHERE id = @r", ("r", b.Evidence))));
    }

    [Fact] // NC1 negative control: in B's own context the same read finds B's pack_record evidence row (so a missing policy would leak it to A)
    public async Task NC1_PackRecord_GivenOwnerContextB_WhenReadingOwnEvidence_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.Equal(1L, await fx.AsAppAsync(b.P.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.pack_record WHERE id = @r", ("r", b.Evidence))));
    }

    // ================================================================================================ database floor: app.pack_record_link (kind qualification)

    [Fact] // RS isolation: a pack_record_link row of kind qualification for B's record inserted under A's context raises 42501 (policy WITH CHECK)
    public async Task ISO_PackRecordLink_GivenContextA_WhenInsertingQualificationLinkForOrgB_ThenRaises42501()
    {
        var (a, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a.P.Org, c => R9Calc.TryAsync(c, LinkInsert, ("o", b.P.Org), ("r", b.Evidence), ("u", b.P.X.AdminAId)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control (red until R4 widens the link kind CHECK): the identical pack_record_link insert of kind qualification under B's own context succeeds (rolled back)
    public async Task NC2_PackRecordLink_GivenOwnerContextB_WhenInsertingQualificationLink_ThenInserted()
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.P.Org, c => R9Calc.TryAsync(c, LinkInsert, ("o", b.P.Org), ("r", b.Evidence), ("u", b.P.X.AdminAId)));
        Assert.True(ex is null, $"the owner's insert of a qualification link succeeds: {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC1 negative control: in B's own context the pack_record_link rows of B's record are readable (count query served, no error)
    public async Task NC1_PackRecordLink_GivenOwnerContextB_WhenReadingOwnLinks_ThenServed()
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.P.Org, c => R9Calc.TryAsync(c, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r", ("r", b.Evidence)));
        Assert.Null(ex);
    }

    // ================================================================================================ catalog facts of the widened tables

    [Fact] // spec 2: the widened CHECKs and the new qualification_type columns exist (link kind qualification; status event source official_order; basis_schema jsonb; ends_on_deactivation NOT NULL DEFAULT false)
    public async Task ISO_Catalog_GivenWidenedTables_WhenRead_ThenChecksAndColumns()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.pack_record_link'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%''qualification''%'
            """) >= 1, "app.pack_record_link link kind CHECK names qualification");
        Assert.True(await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.asset_status_event'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%''official_order''%'
            """) >= 1, "app.asset_status_event source CHECK names official_order");
        Assert.Equal("jsonb", await Sql.ScalarAsync<string>(owner, """
            SELECT coalesce((SELECT data_type FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'qualification_type' AND column_name = 'basis_schema'), '')
            """));
        Assert.Equal("NO|false", await Sql.ScalarAsync<string>(owner, """
            SELECT coalesce((SELECT is_nullable || '|' || coalesce(column_default, '') FROM information_schema.columns
                             WHERE table_schema = 'app' AND table_name = 'qualification_type' AND column_name = 'ends_on_deactivation'), '')
            """));
        Assert.True(await Sql.ScalarAsync<bool>(owner, "SELECT relforcerowsecurity AND relrowsecurity FROM pg_class WHERE oid = 'app.qualification_type'::regclass"), "FORCE RLS kept");
    }

    // ================================================================================================ routes: cross-organization and out of site

    [Fact] // spec 8: the stamps read with assetId answers an empty page, and the packet request, the pending anchors and the qualification requirements answer the unknown-id 404 body, to Bravo's administrator and to the Alpha administrator limited to Depot South
    public async Task ISO_R4Routes_GivenOtherOrgOrOutOfSite_WhenCalled_ThenEmptyOrSame404()
    {
        var (a, _) = await OrgsAsync();
        var bravo = await F2.BravoFleetAsync(fx, a.P.W, "iso-r4");
        var wo = await ApprovedOrderAsync(fx, a.P.W, a.P.Trk101, "WO-ISO Brake");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (a.P.X.OutOfSite, "Depot South only") })
        {
            Assert.Empty(await R9Calc.ListAsync(c, StampsOfAsset(a.P.Trk101)));
            await SameNotFoundAsync(() => RequestPacketAsync(c, Guid.CreateVersion7()), () => RequestPacketAsync(c, a.P.Trk101), who + " packet");
            await SameNotFoundAsync(() => c.GetAsync(PendingPath(Guid.CreateVersion7())), () => c.GetAsync(PendingPath(a.Evidence)), who + " pending anchors");
            await SameNotFoundAsync(() => c.GetAsync(WoQualPath(Guid.CreateVersion7())), () => c.GetAsync(WoQualPath(wo)), who + " requirements");
        }
    }

    [Fact] // NC1/NC2 for the R4 routes: the Alpha administrator at Depot North reads the stamps of the vehicle and the requirements (200) and requests the vehicle packet (2xx)
    public async Task NC1_R4Routes_GivenAlphaAdministrator_WhenCalled_ThenServed()
    {
        var (a, _) = await OrgsAsync();
        var wo = await ApprovedOrderAsync(fx, a.P.W, a.P.Trk101, "WO-ISO-NC Brake");
        await R9Calc.ListAsync(a.P.Dana, StampsOfAsset(a.P.Trk101));
        await R9Calc.OkAsync(await a.P.Dana.GetAsync(WoQualPath(wo)), "NC1 requirements");
        Assert.True((await RequestPacketAsync(a.P.Dana, a.P.Trk101)).IsSuccessStatusCode, "NC2 the vehicle packet request");
    }
}
