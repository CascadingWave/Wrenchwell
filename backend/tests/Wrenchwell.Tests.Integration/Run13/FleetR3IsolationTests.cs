using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3 (RS isolation; Functional Spec Fleet R3 sections 2 and 8; contract 13; the Run 6 isolation-coverage scan reads the Run13 folder by
/// the disclosed amendment F1230): the one new tenant table of the round, rules.retention_anchor_stamp (the spec's default design, seam P6),
/// at the database floor, and the two new routes of the round (GET /pack-records/{id}/print and /summary) plus the extended reads
/// (return-readiness, validity, the work order retention) across organizations. As ww_app with organization A's context, B's rows cannot be
/// read, inserted (42501 by the policy WITH CHECK) or deleted; every check is paired with a negative control NC1_ (read) or NC2_ (write)
/// proving the same statement succeeds in the owner's context. Synthetic data; probes rolled back.
/// </summary>
public sealed class FleetR3IsolationTests(TestDatabase fx)
{
    private const string Table = "retention_anchor_stamp";

    private sealed record Seed(R9Calc.Ctx X, Guid Stamp, Guid RecordType);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private const string Insert = """
        INSERT INTO rules.retention_anchor_stamp (org_id, id, record_type_id, record_id, clock_slot, anchor_event, anchor_date, created_by, updated_by)
        VALUES (@o, @id, @t, @r, 1, 'closed', DATE '2027-03-10', @u, @u)
        """;

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await CtxAsync(fx, "f13r3i-" + key, At(3, 1, 9));
            var type = await R12Pack.OwnerAsync<Guid>(fx, "SELECT id FROM rules.record_type WHERE code = 'work_order'");
            var id = Guid.CreateVersion7();
            await fx.AsAppAsync(x.Org, async c =>
            {
                await Sql.ExecAsync(c, Insert, ("o", x.Org), ("id", id), ("t", type), ("r", Guid.CreateVersion7()), ("u", x.AdminAId));
                return 0;
            }, commit: true);
            var s = new Seed(x, id, type);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("a"), await SeedAsync("b"));

    private static (string, object?)[] Args(Seed s, Guid id) => [("o", s.X.Org), ("id", id), ("t", s.RecordType), ("r", Guid.CreateVersion7()), ("u", s.X.AdminAId)];

    // ================================================================================================ database floor

    [Fact] // RS isolation: A's context reads none of B's retention_anchor_stamp rows; no context reads nothing
    public async Task ISO_RetentionAnchorStamp_GivenContextA_WhenReadingOrgBRows_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM rules.{Table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM rules.{Table}")));
    }

    [Fact] // NC1 negative control: from B's own context the same read finds B's retention_anchor_stamp row (so a missing policy would leak it to A)
    public async Task NC1_RetentionAnchorStamp_GivenOwnerContextB_WhenReadingOwnRows_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.Equal(1L, await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM rules.{Table} WHERE id = @d", ("d", b.Stamp))));
    }

    [Fact] // RS isolation: a row of B inserted under A's context raises 42501 (policy WITH CHECK)
    public async Task ISO_RetentionAnchorStamp_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501()
    {
        var (a, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, Insert, Args(b, Guid.CreateVersion7())));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control: the identical retention_anchor_stamp insert under B's own context succeeds (rolled back), so the 42501 above is the policy
    public async Task NC2_RetentionAnchorStamp_GivenOwnerContextB_WhenInsertingOwnRow_ThenInserted()
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, Insert, Args(b, Guid.CreateVersion7())));
        Assert.True(ex is null, $"the owner's insert succeeds: {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // RS retention: ww_app can neither delete a stamp nor insert a second stamp of the same record and slot, even in the owner's context
    public async Task ISO_RetentionAnchorStamp_GivenOwnerContext_WhenDeletingOrDuplicating_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        Assert.NotNull(await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM rules.{Table} WHERE id = @d", ("d", b.Stamp))));
        var record = await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<Guid>(c, $"SELECT record_id FROM rules.{Table} WHERE id = @d", ("d", b.Stamp)));
        var dup = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, Insert, ("o", b.X.Org), ("id", Guid.CreateVersion7()), ("t", b.RecordType), ("r", record), ("u", b.X.AdminAId)));
        Assert.True(dup?.SqlState == PostgresErrorCodes.UniqueViolation, $"one stamp per (record type, record, slot): {dup?.SqlState} {dup?.MessageText}");
        Assert.Equal(1L, await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM rules.{Table} WHERE id = @d", ("d", b.Stamp))));
    }

    [Fact] // catalog facts: FORCE RLS, policy ww_tenant_isolation, primary key (org_id, id), a UUIDv7 CHECK on id, no DELETE grant, UNIQUE (org_id, record_type_id, record_id, clock_slot), clock_slot CHECK 1 to 2
    public async Task ISO_RetentionAnchorStamp_GivenCatalog_WhenRead_ThenForceRlsPolicyKeysAndGrants()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, "SELECT relforcerowsecurity AND relrowsecurity FROM pg_class WHERE oid = 'rules.retention_anchor_stamp'::regclass"), "FORCE RLS");
        Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_policies WHERE schemaname = 'rules' AND tablename = @t AND policyname = 'ww_tenant_isolation'", ("t", Table)));
        Assert.Equal("org_id,id", await Sql.ScalarAsync<string>(owner, """
            SELECT string_agg(a.attname, ',' ORDER BY k.ord) FROM pg_constraint c CROSS JOIN LATERAL unnest(c.conkey) WITH ORDINALITY k(attnum, ord)
            JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum WHERE c.conrelid = 'rules.retention_anchor_stamp'::regclass AND c.contype = 'p'
            """));
        Assert.True(await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'rules.retention_anchor_stamp'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%uuid_extract_version(id)%'
            """) >= 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'rules.retention_anchor_stamp', 'DELETE')"), "no DELETE for ww_app");
        Assert.True(await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_index i WHERE i.indrelid = 'rules.retention_anchor_stamp'::regclass AND i.indisunique AND pg_get_indexdef(i.indexrelid) LIKE '%clock_slot%'
            AND pg_get_indexdef(i.indexrelid) LIKE '%record_id%'
            """) >= 1, "UNIQUE (org_id, record_type_id, record_id, clock_slot)");
        Assert.True(await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'rules.retention_anchor_stamp'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%clock_slot%'
            """) >= 1, "a clock_slot CHECK (1 to 2)");
    }

    // ================================================================================================ routes: cross-organization and out of site

    private sealed record Rw(Pi P, Guid Report, Guid Wo, R9Calc.Ctx Bravo);

    private async Task<Rw> RoutesAsync(string key)
    {
        var p = await InspectionWorldAsync(fx, key, alsoSouth: true);
        var rec = await SignedReportAsync(fx, p, Date(3, 2), FourPass);
        var wo = await OrderAsync(fx, p.W, p.Trk101, await TypeAsync(fx, p.Org, "corrective"), "Isolation order");
        var bravo = await F2.BravoFleetAsync(fx, p.W, key);
        return new Rw(p, rec, wo, bravo);
    }

    [Fact] // spec 8: print, summary, return-readiness, validity and the work order retention answer the unknown-id 404 body to Bravo's administrator and to the Alpha administrator limited to Depot South; no print is audited
    public async Task ISO_R3Routes_GivenOtherOrgOrOutOfSite_WhenCalled_ThenSame404()
    {
        var r = await RoutesAsync("i-r3");
        foreach (var (c, who) in new[] { (r.Bravo.AdminA, "Bravo"), (r.P.X.OutOfSite, "out of site") })
        {
            await SameNotFoundAsync(() => c.GetAsync(PrintPath(Guid.CreateVersion7())), () => c.GetAsync(PrintPath(r.Report)), who + " print");
            await SameNotFoundAsync(() => c.GetAsync(SummaryPath(Guid.CreateVersion7())), () => c.GetAsync(SummaryPath(r.Report)), who + " summary");
            await SameNotFoundAsync(() => c.GetAsync(ReadinessPath(Guid.CreateVersion7())), () => c.GetAsync(ReadinessPath(r.P.Trk101)), who + " readiness");
            await SameNotFoundAsync(() => c.GetAsync(ValidityPath(Guid.CreateVersion7())), () => c.GetAsync(ValidityPath(r.P.Trk101)), who + " validity");
            await SameNotFoundAsync(() => c.GetAsync(WoRetentionPath(Guid.CreateVersion7())), () => c.GetAsync(WoRetentionPath(r.Wo)), who + " retention");
        }

        Assert.Equal(0L, await AuditAboutAsync(fx, r.P.Org, Printed, r.Report));
    }

    [Fact] // NC1/NC2 for the R3 routes: the Alpha inspector prints (200, audited) and the Alpha administrator reads readiness, validity and retention (200)
    public async Task NC1_R3Routes_GivenAlphaUsers_WhenCalled_ThenServed()
    {
        var r = await RoutesAsync("i-r3n");
        await R9Calc.OkAsync(await r.P.Luis.Client.GetAsync(PrintPath(r.Report)), "NC1 print");
        await R9Calc.OkAsync(await r.P.Luis.Client.GetAsync(SummaryPath(r.Report)), "NC1 summary");
        await R9Calc.OkAsync(await r.P.Dana.GetAsync(ReadinessPath(r.P.Trk101)), "NC1 readiness");
        await R9Calc.OkAsync(await r.P.Dana.GetAsync(ValidityPath(r.P.Trk101)), "NC1 validity");
        await R9Calc.OkAsync(await r.P.Dana.GetAsync(WoRetentionPath(r.Wo)), "NC1 retention");
        Assert.Equal(2L, await AuditAboutAsync(fx, r.P.Org, Printed, r.Report));
    }
}
