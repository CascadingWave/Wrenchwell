using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1 (RS isolation; spec 2.2 and 8; the Run 6 isolation-coverage scan reads the Run14 folder by the disclosed amendment F1311): the one
/// new tenant table app.refrigerant_transaction (M226) at the database floor, and a cross-organization and out-of-site 404 pair per new route
/// group (appliances, advisory, summary, transactions, adopt preview and adopt; the provisional group needs the port and lives in
/// RefrigerantR1ProvisionalPortTests). As ww_app with organization A's context, B's rows cannot be read, inserted (42501 by the policy WITH
/// CHECK), updated or deleted; every check is paired with a negative control NC1_ (read) or NC2_ (write) proving the same statement succeeds in
/// the owner's context. Rows are seeded as ww_app in the owner's context on an asset made through the API. Synthetic data; probes rolled back.
/// </summary>
public sealed class RefrigerantR1IsolationTests(TestDatabase fx)
{
    private const string Table = "refrigerant_transaction";

    private sealed record Seed(R9Calc.Ctx X, Guid Asset, Guid Row);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    // F1373 (disclosed edit, R2 M227 CHECK ck_refrigerant_transaction_reason): an add row carries reason_code leak_service
    private const string Insert = """
        INSERT INTO app.refrigerant_transaction (org_id, id, site_id, appliance_asset_id, direction, occurred_at, service_date, site_time_zone, refrigerant_type, quantity_lb,
            appliance_snapshot, performer_user_id, created_by, updated_by, reason_code)
        VALUES (@o, @id, @s, @a, 'add', now(), current_date, 'America/Chicago', 'R-404A', 2.5000, '{"tag":"QA-1"}'::jsonb, @u, @u, @u, 'leak_service')
        """;

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await CtxAsync(fx, "r14i-" + key, At(3, 1, 9));
            var cls = await fx.ClassAsync(x.Org, "Chiller " + Hex(4));
            var loc = await fx.LocationAsync(x.Org, x.South, "Plant room " + Hex(4));
            var asset = await R4Assets.CreateAssetAsync(x.AdminA, R4Assets.NewAsset(cls, loc, "Chiller " + key, "CH-" + Hex(4).ToUpperInvariant()));
            var id = Guid.CreateVersion7();
            await fx.AsAppAsync(x.Org, async c =>
            {
                await Sql.ExecAsync(c, Insert, ("o", x.Org), ("id", id), ("s", x.South), ("a", asset), ("u", x.AdminAId));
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

    [Fact] // RS isolation: A's context reads none of B's transaction rows; no context reads nothing
    public async Task ISO_RefrigerantTransaction_GivenContextA_WhenReadingOrgBRows_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table}")));
    }

    [Fact] // NC1 negative control: from B's own context the same read finds B's row (so a missing policy would leak it to A)
    public async Task NC1_RefrigerantTransaction_GivenOwnerContextB_WhenReadingOwnRows_ThenVisible()
    {
        Assert.Equal("refrigerant_transaction", Table); // names the table for the Run 6 isolation-coverage scan (NC1_ and NC2_ both)
        var (_, b) = await OrgsAsync();
        Assert.Equal(1L, await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE id = @r", ("r", b.Row))));
    }

    [Fact] // RS isolation: a row of B inserted under A's context raises 42501 (policy WITH CHECK)
    public async Task ISO_RefrigerantTransaction_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501()
    {
        var (a, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, Insert, ("o", b.X.Org), ("id", Guid.CreateVersion7()), ("s", b.X.South), ("a", b.Asset), ("u", b.X.AdminAId)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control: the identical insert under B's own context succeeds (rolled back), so the 42501 above is the policy
    public async Task NC2_RefrigerantTransaction_GivenOwnerContextB_WhenInsertingOwnRow_ThenInserted()
    {
        Assert.Equal("refrigerant_transaction", Table); // names the table for the Run 6 isolation-coverage scan (NC1_ and NC2_ both)
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, Insert, ("o", b.X.Org), ("id", Guid.CreateVersion7()), ("s", b.X.South), ("a", b.Asset), ("u", b.X.AdminAId)));
        Assert.True(ex is null, $"the owner's insert succeeds: {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // RS retention and audit: ww_app can neither update nor delete a transaction (append-only), even in the owner's context; the stamp trigger set recorded_at from the database clock
    public async Task ISO_RefrigerantTransaction_GivenOwnerContext_WhenUpdatingOrDeleting_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        Assert.NotNull(await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"UPDATE app.{Table} SET quantity_lb = 9 WHERE id = @r", ("r", b.Row))));
        Assert.NotNull(await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{Table} WHERE id = @r", ("r", b.Row))));
        Assert.Equal("2.5000", await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<string>(c, $"SELECT quantity_lb::text FROM app.{Table} WHERE id = @r", ("r", b.Row))));
    }

    [Fact] // catalog facts: FORCE RLS, policy ww_tenant_isolation, primary key (org_id, id), a UUIDv7 CHECK on id, SELECT and INSERT only for ww_app
    public async Task ISO_RefrigerantTransaction_GivenCatalog_WhenRead_ThenForceRlsPolicyKeysAndGrants()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, "SELECT relforcerowsecurity AND relrowsecurity FROM pg_class WHERE oid = 'app.refrigerant_transaction'::regclass"), "FORCE RLS");
        Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_policies WHERE schemaname = 'app' AND tablename = @t AND policyname = 'ww_tenant_isolation'", ("t", Table)));
        Assert.Equal("org_id,id", await Sql.ScalarAsync<string>(owner, """
            SELECT string_agg(a.attname, ',' ORDER BY k.ord) FROM pg_constraint c CROSS JOIN LATERAL unnest(c.conkey) WITH ORDINALITY k(attnum, ord)
            JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum WHERE c.conrelid = 'app.refrigerant_transaction'::regclass AND c.contype = 'p'
            """));
        Assert.True(await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.refrigerant_transaction'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%uuid_extract_version(id)%'
            """) >= 1, "a UUIDv7 CHECK on id");
        foreach (var verb in new[] { "UPDATE", "DELETE", "TRUNCATE" })
            Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.refrigerant_transaction', '{verb}')"), $"no {verb} for ww_app");
        Assert.True(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'app.refrigerant_transaction', 'INSERT')"), "INSERT for ww_app");
    }

    // ================================================================================================ routes: cross-organization and out of site

    private sealed record Routes(W W, Guid Appliance, Guid Tx, R9Calc.Ctx Bravo);

    private async Task<Routes> RoutesAsync(string key)
    {
        var w = await WorldAsync(fx, "i" + key, At(3, 1, 16));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        var tx = TxId(await PostedAsync(w.Dana, TxBody(a, TypeChoice("404A"), pounds: "2", occurredAt: At(3, 1, 15)), "Dana posts"));
        return new Routes(w, a, tx, await BravoAsync(fx, "i" + key));
    }

    private static IEnumerable<(ApiClient C, string Who)> Outsiders(Routes r) => [(r.Bravo.AdminA, "Bravo"), (r.W.Lena, "Plant 2 administrator")];

    [Fact] // spec 4.2 / 8: the appliance list with Plant 1's site filter, the summary and the advisory answer the unknown-id 404 to Bravo and to the Plant 2 administrator
    public async Task ISO_ApplianceRoutes_GivenOtherOrgOrOutOfSite_WhenRead_ThenSame404()
    {
        var r = await RoutesAsync("ap");
        foreach (var (c, who) in Outsiders(r))
        {
            await SameNotFoundAsync(() => c.GetAsync($"{Appliances}?siteId={Guid.CreateVersion7()}"), () => c.GetAsync($"{Appliances}?siteId={r.W.Plant1}"), who + " lists Plant 1");
            await SameNotFoundAsync(() => SummaryAsync(c, Guid.CreateVersion7()), () => SummaryAsync(c, r.Appliance), who + " summary");
            await SameNotFoundAsync(() => AdvisoryAsync(c, Guid.CreateVersion7()), () => AdvisoryAsync(c, r.Appliance), who + " advisory");
        }
    }

    [Fact] // NC1 for the appliance routes: Dana lists Plant 1, reads the summary and the advisory (200)
    public async Task NC1_ApplianceRoutes_GivenDana_WhenRead_ThenServed()
    {
        var r = await RoutesAsync("apn");
        Assert.NotNull(RowOf(await AppliancesAsync(r.W.Dana, $"?siteId={r.W.Plant1}"), r.Appliance));
        await SummaryOkAsync(r.W.Dana, r.Appliance);
        await AdvisoryOkAsync(r.W.Dana, r.Appliance);
    }

    [Fact] // spec 4.2 / 8: the transaction read and a post naming the Alpha appliance answer the unknown-id 404 to Bravo and to the Plant 2 administrator; nothing is written
    public async Task ISO_TransactionRoutes_GivenOtherOrgOrOutOfSite_WhenReadOrPosted_ThenSame404()
    {
        var r = await RoutesAsync("tx");
        var type = TypeChoice("404A");
        foreach (var (c, who) in Outsiders(r))
        {
            await SameNotFoundAsync(() => TxGetAsync(c, Guid.CreateVersion7()), () => TxGetAsync(c, r.Tx), who + " reads the transaction");
            await SameNotFoundAsync(() => PostAsync(c, TxBody(Guid.CreateVersion7(), type, pounds: "1", occurredAt: At(3, 1, 15))),
                () => PostAsync(c, TxBody(r.Appliance, type, pounds: "1", occurredAt: At(3, 1, 15))), who + " posts to the Alpha appliance");
            var list = await TextAsync(await c.GetAsync($"{Transactions}?applianceId={r.Appliance}"));
            Assert.DoesNotContain(r.Tx.ToString(), list, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(1L, await TxCountAsync(fx, r.W.Org, r.Appliance));
    }

    [Fact] // NC2 for the transaction routes: Dana reads her transaction and posts another (201)
    public async Task NC2_TransactionRoutes_GivenDana_WhenReadAndPosted_ThenServed()
    {
        var r = await RoutesAsync("txn");
        await R9Calc.OkAsync(await TxGetAsync(r.W.Dana, r.Tx), "NC1: Dana reads");
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(r.W.Dana, TxBody(r.Appliance, TypeChoice("404A"), pounds: "1", occurredAt: At(3, 1, 15)))).StatusCode);
    }

    [Fact] // spec 4.2 / 8: the adopt preview and the adopt answer the unknown 404 to Bravo for Alpha's site; the Plant 2 administrator's preview of Plant 1 is the same 404; no adopt is written
    public async Task ISO_AdoptRoutes_GivenOtherOrgOrOutOfSite_WhenPreviewOrAdopt_ThenSame404()
    {
        var (w, code) = await CopyWorldAsync(fx, "iad", At(3, 1, 9));
        var v2 = await NewerCopyAsync(fx, code, "1.0.2", Dy(6, 20));
        Now = At(6, 21, 9);
        var bravo = await BravoAsync(fx, "iad");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (w.Lena, "Plant 2 administrator") })
        {
            await SameNotFoundAsync(() => PreviewAsync(c, w.PackId, Guid.CreateVersion7(), v2), () => PreviewAsync(c, w.PackId, w.Plant1, v2), who + " previews Plant 1");
            await SameNotFoundAsync(() => AdoptAsync(c, w.PackId, AdoptBody(Guid.CreateVersion7(), v2, "0000")), () => AdoptAsync(c, w.PackId, AdoptBody(w.Plant1, v2, "0000")), who + " adopts at Plant 1");
        }

        Assert.Equal(0L, await AuditAsync(fx, w.Org, Adopted));
    }

    [Fact] // NC1 for the adopt routes: Dana previews Plant 1 (200)
    public async Task NC1_AdoptRoutes_GivenDana_WhenPreview_ThenServed()
    {
        var (w, code) = await CopyWorldAsync(fx, "iadn", At(3, 1, 9));
        var v2 = await NewerCopyAsync(fx, code, "1.0.2", Dy(6, 20));
        Now = At(6, 21, 9);
        await R9Calc.OkAsync(await PreviewAsync(w.Dana, w.PackId, w.Plant1, v2), "NC1: Dana previews");
    }
}
