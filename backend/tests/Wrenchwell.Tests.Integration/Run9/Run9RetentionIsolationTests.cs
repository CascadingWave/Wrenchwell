using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R2Pack;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R2, PEN-15-AC5 and PEN-16-AC10 (RS isolation): the new tenant table "retention_acknowledgment" (schema rules) at the database floor
/// and through the API, and the pending-anchors list (the R1 Run9CalculationsIsolationTests pattern). As ww_app with organization A's context,
/// B's rows cannot be read, inserted (a copy of a B row: 42501 by the policy WITH CHECK) or changed; DELETE is refused (no grant); the catalog
/// facts hold (FORCE RLS, key (org_id, id), UUIDv7 CHECK, no DELETE privilege). Through the API an administrator of the other organization
/// lists no A acknowledgment and no A pending record, and gets the same 404 body as an unknown id for A's acknowledgment
/// (GET /records/retention/acknowledgments/{id}) and for pending-anchors?recordId=&lt;A record&gt;. Every positive check is paired with an
/// owner-context negative control NC1_ (read) or NC2_ (write). Both organizations have test_pack on (PEN-15-AC5 "Bravo with the same pack on").
/// Rows are seeded through the API on the mutable-clock host. Synthetic data; probes rolled back. Red until R2.
/// </summary>
public sealed class Run9RetentionIsolationTests(TestDatabase fx)
{
    private const string Table = "retention_acknowledgment";
    private const string AckReason = "Records are also kept in the customer's archive system";

    private sealed record Seed(R9Calc.Ctx X, Guid Ack, Guid Pending, Guid Truck);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    /// <summary>One organization with an acknowledged 6-month override (proposed 2027-02-01, approved 2027-03-01) and a vehicle record pending its disposal anchor.</summary>
    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await OrgAsync(fx, "r2iso-" + key);
            var type = await TypeIdAsync(fx, x.Org, CorrectiveAction);
            R9Clk.Now = R9Clk.Utc(2027, 2, 1);
            var proposal = R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(x.AdminA, ProposalBody(type, 6, "month", AckReason)), "propose with acknowledgment"));
            R9Clk.Now = R9Clk.Utc(2027, 3, 1);
            await R9Calc.OkAsync(await ApproveProposalAsync(x.AdminB, proposal), "approve");
            var ack = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM rules.retention_acknowledgment WHERE record_type_id = @t", ("t", type)));
            Assert.NotEqual(Guid.Empty, ack); // seed: the acknowledgment row exists

            var truck = await AssetAsync(fx, x, x.South, "Truck 14", "TRK-14");
            R9Clk.Now = R9Clk.Utc(2027, 3, 2);
            var record = R9Calc.Id(await CreateOkAsync(x.AdminA, RecordBody(VehicleService, x.South, "VS-0007", new Dictionary<string, object?> { ["service"] = "Brake service" }, truck)));
            await StatusOkAsync(x.AdminA, record, "closed");
            await PassAsync(x.AdminA, R9Clk.Utc(2027, 3, 3));
            var s = new Seed(x, ack, record, truck);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("a"), await SeedAsync("b"));

    private Task<string> CopyAsync(Guid org) => RowCopyAsync(fx, org, "rules", Table, o =>
    {
        o["policy_id"] = Guid.CreateVersion7().ToString(); // a fresh policy reference so the unique (org_id, policy_id) is not what refuses the insert
    });

    // ================================================================================================ database floor ("retention_acknowledgment")

    [Fact] // PEN-15-AC5: A's context reads none of B's "retention_acknowledgment" rows; no context reads nothing
    public async Task PEN15_AC5_GivenContextA_WhenReadingOrgBAcknowledgments_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM rules.retention_acknowledgment WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM rules.retention_acknowledgment")));
    }

    [Fact] // NC1 negative control: from B's own context the same read finds B's acknowledgment
    public async Task NC1_PEN15_AC5_GivenOwnerContextB_WhenReadingOwnAcknowledgment_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.Equal(1L, await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM rules.retention_acknowledgment WHERE id = @i", ("i", b.Ack))));
    }

    [Fact] // PEN-15-AC5: a copy of a B "retention_acknowledgment" row inserted under A's context raises 42501 (policy WITH CHECK)
    public async Task PEN15_AC5_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501()
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertCopySqlAsync(fx, "rules", Table);
        var json = await CopyAsync(b.X.Org);
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    public async Task NC2_PEN15_AC5_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy()
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertCopySqlAsync(fx, "rules", Table);
        var json = await CopyAsync(b.X.Org);
        var control = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Fact] // PEN-15-AC5: A's UPDATE aimed at B's acknowledgments changes nothing (append-only: refused 42501 or by trigger, or 0 rows); B's row is unchanged
    public async Task PEN15_AC5_GivenContextA_WhenUpdatingOrgBRows_ThenNothingChanges()
    {
        var (a, b) = await OrgsAsync();
        var (rows, ex) = await fx.AsAppAsync(a.X.Org, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, "UPDATE rules.retention_acknowledgment SET reason = 'Changed by a stranger organization' WHERE org_id = @b", ("b", b.X.Org)), (PostgresException?)null);
            }
            catch (PostgresException e)
            {
                return (-1, e);
            }
        });
        Assert.True(ex is not null || rows == 0, $"no B row updated: {rows} {ex?.SqlState}");
        Assert.Equal(1L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM rules.retention_acknowledgment WHERE id = @i AND reason = @r", ("i", b.Ack), ("r", AckReason)));
    }

    [Fact] // PEN-15-AC5: ww_app holds no DELETE on "retention_acknowledgment": a DELETE of the owner's own rows is refused 42501
    public async Task PEN15_AC5_GivenOwnerContext_WhenDeleting_ThenRefused42501()
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, "DELETE FROM rules.retention_acknowledgment WHERE org_id = @b", ("b", b.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // PEN-15-AC5 catalog facts of "retention_acknowledgment": FORCE ROW LEVEL SECURITY, primary key (org_id, id), uuid_extract_version(id) = 7, policy ww_tenant_isolation, no DELETE privilege, SELECT and INSERT for ww_app
    public async Task PEN15_AC5_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, "SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'rules.retention_acknowledgment'::regclass"), "RLS enabled and forced");
        Assert.Equal("PRIMARY KEY (org_id, id)", await Sql.ScalarAsync<string>(owner, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'rules.retention_acknowledgment'::regclass AND contype = 'p'"));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_constraint WHERE conrelid = 'rules.retention_acknowledgment'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'
            """));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_policy WHERE polrelid = 'rules.retention_acknowledgment'::regclass AND polname = 'ww_tenant_isolation'"));
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'rules.retention_acknowledgment', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'rules.retention_acknowledgment', 'SELECT') AND has_table_privilege('ww_app', 'rules.retention_acknowledgment', 'INSERT')"));
    }

    // ================================================================================================ API (PEN-15-AC5)

    private static async Task<string> UnknownAckBodyAsync(ApiClient c)
    {
        var body = await Inv.NotFoundBodyAsync(await c.GetAsync($"{Acknowledgments}/{Guid.CreateVersion7()}"), "unknown acknowledgment id");
        Assert.Contains(Problem404, body, StringComparison.Ordinal);
        return body;
    }

    [Fact] // PEN-15-AC5: B's administrator lists acknowledgments (only B's own) and requests A's acknowledgment id (404, the unknown-id body); A's stamps are unchanged by B's own shorter override
    public async Task PEN15_AC5_GivenOtherOrganization_WhenListingAndReadingAcknowledgments_ThenOwnOnlyAnd404()
    {
        var (a, b) = await OrgsAsync();
        var c = b.X.AdminA;
        var list = await R9Calc.ListAsync(c, Acknowledgments);
        Assert.DoesNotContain(list, r => R9Calc.G(r, "id") == a.Ack);
        Assert.Contains(list, r => R9Calc.G(r, "id") == b.Ack); // control: B's list is real
        Assert.Equal(await UnknownAckBodyAsync(c), await Inv.NotFoundBodyAsync(await c.GetAsync($"{Acknowledgments}/{a.Ack}"), "B reads A's acknowledgment"));
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM rules.retention_acknowledgment WHERE id = @i", ("i", a.Ack)));
        Assert.Equal(0L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM rules.retention_stamp WHERE record_id = @r", ("r", a.Pending))); // A's pending record still has no stamp
    }

    [Fact] // NC1 negative control (API): B reads its own acknowledgment by id (200, the reason shown); A's administrator lists A's
    public async Task NC1_PEN15_AC5_GivenOwnerAdministrator_WhenReadingOwnAcknowledgment_Then200()
    {
        var (a, b) = await OrgsAsync();
        var own = await R9Calc.OkAsync(await b.X.AdminA.GetAsync($"{Acknowledgments}/{b.Ack}"), "B reads its own acknowledgment");
        Assert.Equal(AckReason, (string?)own["reason"]);
        Assert.Contains(await R9Calc.ListAsync(a.X.AdminA, Acknowledgments), r => R9Calc.G(r, "id") == a.Ack);
    }

    // ================================================================================================ API (PEN-16-AC10)

    [Fact] // PEN-16-AC10: B's administrator lists pending anchors (none of A's rows) and asks for A's VS-0007 by recordId (404, same body as an unknown record id)
    public async Task PEN16_AC10_GivenOtherOrganization_WhenListingPendingAnchors_ThenNoARowAnd404()
    {
        var (a, b) = await OrgsAsync();
        var c = b.X.AdminA;
        var list = await R9Calc.ListAsync(c, PendingAnchors);
        Assert.DoesNotContain(list, r => R9Calc.G(r, "recordId") == a.Pending);
        Assert.Contains(list, r => R9Calc.G(r, "recordId") == b.Pending); // control: B's own pending record is listed
        var unknown = await Inv.NotFoundBodyAsync(await c.GetAsync($"{PendingAnchors}?recordId={Guid.CreateVersion7()}"), "unknown record id");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await c.GetAsync($"{PendingAnchors}?recordId={a.Pending}"), "B asks for A's pending record"));
    }

    [Fact] // PEN-16-AC10: A's administrator limited to Main Plant (VS-0007 is at South) sees no South pending row and gets the unknown-id 404 for it
    public async Task PEN16_AC10_GivenOutOfSiteAdministrator_WhenListingPendingAnchors_ThenNoRowAnd404()
    {
        var (a, _) = await OrgsAsync();
        var c = a.X.OutOfSite;
        Assert.DoesNotContain(await R9Calc.ListAsync(c, PendingAnchors), r => R9Calc.G(r, "recordId") == a.Pending);
        var unknown = await Inv.NotFoundBodyAsync(await c.GetAsync($"{PendingAnchors}?recordId={Guid.CreateVersion7()}"), "unknown record id");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await c.GetAsync($"{PendingAnchors}?recordId={a.Pending}"), "out-of-site pending record"));
    }

    [Fact] // NC1 negative control (PEN-16-AC10): A's administrator reads the same list (VS-0007 present, missing anchor asset.disposed) and the recordId filter answers one row
    public async Task NC1_PEN16_AC10_GivenOwnerAdministrator_WhenListingPendingAnchors_ThenOneRow()
    {
        var (a, _) = await OrgsAsync();
        Assert.Contains(await R9Calc.ListAsync(a.X.AdminA, PendingAnchors), r => R9Calc.G(r, "recordId") == a.Pending && (string?)r["missingAnchor"] == "asset.disposed");
        var one = await R9Calc.ListAsync(a.X.AdminA, $"{PendingAnchors}?recordId={a.Pending}");
        Assert.Equal(a.Pending, R9Calc.G(Assert.Single(one), "recordId"));
    }

    [Fact] // NC2 negative control (PEN-16-AC10): a stamp for A's record written in A's own context is not refused by the policy (rolled back); the same insert under B's context is refused 42501
    public async Task NC2_PEN16_AC10_GivenOwnerContext_WhenWritingStamp_ThenNotRefusedAndStrangerRefused()
    {
        var (a, b) = await OrgsAsync();
        var type = await TypeIdAsync(fx, a.X.Org, VehicleService);
        var policy = await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM rules.retention_policy WHERE record_type_id = @t AND scope = 'pack_default'", ("t", type)));
        const string insert = """
            INSERT INTO rules.retention_stamp (org_id, id, record_type_id, record_id, trigger_occurred_at, policy_id, policy_version, retain_until, status, created_by, updated_by)
            VALUES (@o, uuidv7(), @t, @r, now(), @p, 1, DATE '2028-01-01', 'running', @u, @u)
            """;
        (string, object?)[] args = [("o", a.X.Org), ("t", type), ("r", a.Pending), ("p", policy), ("u", a.X.AdminAId)];
        var own = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, insert, args));
        Assert.True(own?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"the owner's stamp is not refused by the policy: {own?.MessageText}");
        var stranger = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, insert, args));
        Assert.True(stranger?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"B writing A's stamp: expected 42501, got {stranger?.SqlState}");
        Assert.Equal(0L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM rules.retention_stamp WHERE record_id = @r", ("r", a.Pending)));
    }

    [Fact] // PEN-16-AC10: the pending-anchors route needs records.view: the South technician (no records area) is refused 403
    public async Task PEN16_AC10_GivenTechnician_WhenListingPendingAnchors_Then403()
    {
        var (a, _) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await a.X.SouthTech.GetAsync(PendingAnchors)).StatusCode);
    }
}
