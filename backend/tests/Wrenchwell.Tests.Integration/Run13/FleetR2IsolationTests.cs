using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2 (RS isolation; Functional Spec Fleet R2 sections 2 and 8; contract 11; the Run 6 isolation-coverage scan reads the Run13 folder by
/// the disclosed amendment F1230): the one new tenant table app.pack_site_setting at the database floor, and a cross-organization and
/// out-of-site 404 for every new route of the round (the five driver routes under /fleet/dvir, the shop list, certifications, the settings
/// list, draft, approve and withdraw, and POST /requests/{id}/convert-to-record). As ww_app with organization A's context, B's rows cannot be
/// read, inserted (42501 by the policy WITH CHECK) or deleted; every check is paired with a negative control NC1_ (read) or NC2_ (write) proving the
/// same statement succeeds in the owner's context. Synthetic data; probes rolled back.
/// </summary>
public sealed class FleetR2IsolationTests(TestDatabase fx)
{
    private const string Table = "pack_site_setting";

    private sealed record Seed(R9Calc.Ctx X, Guid Setting);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private const string Insert = """
        INSERT INTO app.pack_site_setting (org_id, id, site_id, pack_code, setting_key, value, reason, effective_from, status, drafted_by, drafted_at, approved_by, approved_at,
                                           created_by, updated_by)
        VALUES (@o, @id, @s, 'fleet', 'fleet.dvir.no_defect_check', 'false'::jsonb, 'Drivers report only defects; customer decision', DATE '2027-03-15', 'approved', @u, now(), @v, now(), @u, @u)
        """;

    private const string DraftInsert = """
        INSERT INTO app.pack_site_setting (org_id, id, site_id, pack_code, setting_key, value, reason, effective_from, status, drafted_by, drafted_at, created_by, updated_by)
        VALUES (@o, @id, @s, 'fleet', 'fleet.dvir.no_defect_check', 'true'::jsonb, 'Drivers confirm every check; customer decision', DATE '2027-04-15', 'draft', @u, now(), @u, @u)
        """;

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await CtxAsync(fx, "f13r2i-" + key, At(3, 1, 9));
            var id = Guid.CreateVersion7();
            await fx.AsAppAsync(x.Org, async c =>
            {
                await Sql.ExecAsync(c, Insert, ("o", x.Org), ("id", id), ("s", x.South), ("u", x.AdminAId), ("v", x.O.Admin2Id));
                return 0;
            }, commit: true);
            var s = new Seed(x, id);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("a"), await SeedAsync("b"));

    private static (string, object?)[] Args(Seed s, Guid id) => [("o", s.X.Org), ("id", id), ("s", s.X.South), ("u", s.X.AdminAId), ("v", s.X.O.Admin2Id)];

    // ================================================================================================ database floor

    [Fact] // RS isolation: A's context reads none of B's pack_site_setting rows; no context reads nothing
    public async Task ISO_PackSiteSetting_GivenContextA_WhenReadingOrgBRows_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table}")));
    }

    [Fact] // NC1 negative control: from B's own context the same read finds B's "pack_site_setting" row (so a missing policy would leak it to A)
    public async Task NC1_PackSiteSetting_GivenOwnerContextB_WhenReadingOwnRows_ThenVisible()
    {
        Assert.Equal("pack_site_setting", Table); // Developer: names the table for the Run 8 MR8-23 isolation scan (NC1_ and NC2_ both)
        var (_, b) = await OrgsAsync();
        Assert.Equal(1L, await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE id = @d", ("d", b.Setting))));
    }

    [Fact] // RS isolation: a row of B inserted under A's context raises 42501 (policy WITH CHECK)
    public async Task ISO_PackSiteSetting_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501()
    {
        var (a, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, Insert, Args(b, Guid.CreateVersion7())));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control: the identical "pack_site_setting" insert under B's own context succeeds (rolled back), so the 42501 above is the policy
    public async Task NC2_PackSiteSetting_GivenOwnerContextB_WhenInsertingOwnRow_ThenInserted()
    {
        Assert.Equal("pack_site_setting", Table); // Developer: names the table for the Run 8 MR8-23 isolation scan (NC1_ and NC2_ both)
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, DraftInsert, ("o", b.X.Org), ("id", Guid.CreateVersion7()), ("s", b.X.South), ("u", b.X.AdminAId)));
        Assert.True(ex is null, $"the owner's insert succeeds: {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // RS audit and retention: ww_app can neither change an approved row's value (freeze) nor delete a row, even in the owner's context
    public async Task ISO_PackSiteSetting_GivenOwnerContext_WhenUpdatingApprovedOrDeleting_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        Assert.NotNull(await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"UPDATE app.{Table} SET value = 'true'::jsonb WHERE id = @d", ("d", b.Setting))));
        Assert.NotNull(await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{Table} WHERE id = @d", ("d", b.Setting))));
        Assert.Equal("false", await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<string>(c, $"SELECT value::text FROM app.{Table} WHERE id = @d", ("d", b.Setting))));
    }

    [Fact] // catalog facts: FORCE RLS, policy ww_tenant_isolation, primary key (org_id, id), a UUIDv7 CHECK on id, no DELETE grant, a partial unique index over approved rows, a reason CHECK of 3 to 500
    public async Task ISO_PackSiteSetting_GivenCatalog_WhenRead_ThenForceRlsPolicyKeysAndGrants()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, "SELECT relforcerowsecurity AND relrowsecurity FROM pg_class WHERE oid = 'app.pack_site_setting'::regclass"), "FORCE RLS");
        Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_policies WHERE schemaname = 'app' AND tablename = @t AND policyname = 'ww_tenant_isolation'", ("t", Table)));
        Assert.Equal("org_id,id", await Sql.ScalarAsync<string>(owner, """
            SELECT string_agg(a.attname, ',' ORDER BY k.ord) FROM pg_constraint c CROSS JOIN LATERAL unnest(c.conkey) WITH ORDINALITY k(attnum, ord)
            JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum WHERE c.conrelid = 'app.pack_site_setting'::regclass AND c.contype = 'p'
            """));
        Assert.True(await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.pack_site_setting'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%uuid_extract_version(id)%'
            """) >= 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'app.pack_site_setting', 'DELETE')"), "no DELETE for ww_app");
        Assert.True(await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE i.indrelid = 'app.pack_site_setting'::regclass AND i.indisunique
            AND pg_get_expr(i.indpred, i.indrelid) LIKE '%approved%'
            """) >= 1, "one approved row per organization, site and key (partial unique)");
        Assert.True(await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.pack_site_setting'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%reason%' AND pg_get_constraintdef(oid) LIKE '%500%'
            """) >= 1, "a reason CHECK of 3 to 500 characters");
    }

    // ================================================================================================ routes: cross-organization and out of site

    private sealed record Rw(Dv D, Guid Report, Guid Defect, Guid Draft, Guid Request, R9Calc.Ctx Bravo, Driver Colin, Driver South);

    private async Task<Rw> RoutesAsync(string key)
    {
        var d = await DvirWorldAsync(fx, key, alsoSouth: true);
        await MoveAsync(fx, d.W, At(3, 8, 11, 15));
        var priya = await R4P.BaselineAsync(fx, d.W.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.OperatorDriver, "Priya", d.North);
        var request = R9Calc.Id(await R12Rec.CreatedAsync(await RequestAsync(fx, priya.Client, d.Org, d.North, d.T114, "Fifth wheel lock looks cracked", defectReport: false), "a request"));
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var report = IdOf(await DefectReportAsync(d.Jamal, d.T114, MarkerLamp));
        var defect = (await DefectIdsAsync(fx, d.Org, report)).Single();
        var draft = await DraftedAsync(d.Dana, NoDefectCheck, d.North, false, "Drivers report only defects; customer decision", D(3, 15));
        var bravo = await BravoFleetAsync(fx, d.W, key);
        var colin = await BadgeDriverAsync(fx, bravo, bravo.AdminA, "Colin", bravo.South, "1357");
        var south = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Southie", d.South, "2468");
        return new Rw(d, report, defect, draft, request, bravo, colin, south);
    }

    [Fact] // spec 8: the five driver routes (start, post, mine, report, reviews) answer the unknown-id (or unknown-site) 404 body to Bravo's badge driver and to an Alpha driver of Depot South only; nothing is written
    public async Task ISO_DriverRoutes_GivenOtherOrgOrOutOfSite_WhenCalled_ThenSame404()
    {
        var r = await RoutesAsync("i-drv");
        foreach (var who in new[] { r.Colin, r.South })
        {
            var c = who.Client;
            await SameNotFoundAsync(() => c.GetAsync(StartPath(Guid.CreateVersion7())), () => c.GetAsync(StartPath(r.D.T114)), who.Name + " start");
            await SameNotFoundAsync(() => PostAsync(c, DvirBody(Guid.CreateVersion7(), Now, [TireBulge], who.Pin)), () => PostAsync(c, DvirBody(r.D.T114, Now, [TireBulge], who.Pin)), who.Name + " post");
            await SameNotFoundAsync(() => c.GetAsync(MinePath(Guid.CreateVersion7(), D(3, 8))), () => c.GetAsync(MinePath(r.D.North, D(3, 8))), who.Name + " mine");
            await SameNotFoundAsync(() => c.GetAsync(ReportPath(Guid.CreateVersion7())), () => c.GetAsync(ReportPath(r.Report)), who.Name + " report");
            await SameNotFoundAsync(() => ReviewAsync(c, Guid.CreateVersion7(), ReviewBody("acknowledged", null, who.Pin)), () => ReviewAsync(c, r.Report, ReviewBody("acknowledged", null, who.Pin)),
                who.Name + " review");
        }

        Assert.Equal(1L, await DvirCountAsync(fx, r.D.Org));
        Assert.Equal(0L, await EntriesAsync(fx, r.D.Org, r.Report, "driver_review"));
    }

    [Fact] // NC1/NC2 for the driver routes: Jamal starts, lists, reads (200) and posts and reviews (201)
    public async Task NC2_DriverRoutes_GivenJamal_WhenCalled_ThenServed()
    {
        var r = await RoutesAsync("i-drvn");
        var c = r.D.Jamal.Client;
        await StartAsync(c, r.D.T114); // NC1
        await MineAsync(c, r.D.North, D(3, 8));
        await R9Calc.OkAsync(await c.GetAsync(ReportPath(r.Report)), "NC1: report");
        await NoDefectReportAsync(r.D.Jamal, await TruckAsync(fx, r.D.W, "T-120", company: "AF-120")); // NC2 (T-114 is held)
        await R12Rec.CreatedAsync(await ReviewAsync(c, r.Report, ReviewBody("acknowledged", null, r.D.Jamal.Pin)), "NC2: review");
    }

    [Fact] // spec 8: the shop and admin routes (shop list, certifications, settings list, draft, approve, withdraw, convert-to-record) answer the unknown 404 body to Bravo's administrator and to the Alpha administrator limited to Depot South; nothing is written
    public async Task ISO_ShopRoutes_GivenOtherOrgOrOutOfSite_WhenCalled_ThenSame404()
    {
        var r = await RoutesAsync("i-shop");
        foreach (var (c, who) in new[] { (r.Bravo.AdminA, "Bravo"), (r.D.W.X.OutOfSite, "out of site") })
        {
            await SameNotFoundAsync(() => c.GetAsync(ShopListPath(Guid.CreateVersion7())), () => c.GetAsync(ShopListPath(r.D.North)), who + " shop list");
            await SameNotFoundAsync(() => CertifyAsync(c, Guid.CreateVersion7(), CertBody("repair_unnecessary", [r.Defect], "Lamp works after reseating")),
                () => CertifyAsync(c, r.Report, CertBody("repair_unnecessary", [r.Defect], "Lamp works after reseating")), who + " certify");
            await SameNotFoundAsync(() => c.GetAsync(SettingsPath(Guid.CreateVersion7())), () => c.GetAsync(SettingsPath(r.D.North)), who + " settings list");
            await SameNotFoundAsync(() => DraftAsync(c, NoDefectCheck, Guid.CreateVersion7(), false, "Drivers report only defects", D(3, 20)),
                () => DraftAsync(c, NoDefectCheck, r.D.North, false, "Drivers report only defects", D(3, 20)), who + " draft");
            await SameNotFoundAsync(() => ApproveSettingAsync(c, Guid.CreateVersion7()), () => ApproveSettingAsync(c, r.Draft), who + " approve");
            await SameNotFoundAsync(() => WithdrawSettingAsync(c, Guid.CreateVersion7(), "Not wanted"), () => WithdrawSettingAsync(c, r.Draft, "Not wanted"), who + " withdraw");
            await SameNotFoundAsync(() => ConvertAsync(c, Guid.CreateVersion7(), ConvertBody(FifthWheel)), () => ConvertAsync(c, r.Request, ConvertBody(FifthWheel)), who + " convert");
        }

        Assert.Equal(0L, await CertCountAsync(fx, r.D.Org));
        Assert.Equal(["draft"], (await SettingRowsAsync(fx, r.D.Org, NoDefectCheck)).Select(x => x.Split('|')[0]).ToList());
        Assert.NotEqual("converted_to_record", (await RequestRowAsync(fx, r.D.Org, r.Request)).Split('|')[0]);
        Assert.Equal(0L, await SettingCountAsync(fx, r.Bravo.Org));
    }

    [Fact] // NC1/NC2 for the shop routes: Dana lists and reads (200); administrator B approves the draft, Dana certifies through the template and a reviewer converts (2xx)
    public async Task NC1_ShopRoutes_GivenAlphaPeople_WhenCalled_ThenServed()
    {
        var r = await RoutesAsync("i-shopn");
        await R9Calc.OkAsync(await r.D.Dana.GetAsync(ShopListPath(r.D.North)), "NC1: shop list");
        await R9Calc.OkAsync(await r.D.Dana.GetAsync(SettingsPath(r.D.North)), "NC1: settings");
        await R9Calc.OkAsync(await ApproveSettingAsync(r.D.W.X.AdminB, r.Draft), "NC2: approve");
        var sofia = await SofiaAsync(fx, r.D.W, "requests.view", "requests.triage", "pack_records.create"); // Run 13 R5 (H20, disclosed; F1289): conversion needs pack_records.create
        await CertifiedAsync(sofia.Client, r.Report, CertBody("repair_unnecessary", [r.Defect], "Lamp works after reseating"), "NC2: certify");
        await R12Rec.CreatedAsync(await ConvertAsync(sofia.Client, r.Request, ConvertBody(FifthWheel)), "NC2: convert");
    }
}
