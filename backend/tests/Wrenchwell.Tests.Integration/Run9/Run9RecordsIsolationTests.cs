using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R2, PEN-13-AC8 and PEN-14-AC5 (RS isolation): the four new tenant tables "pack_record", "pack_record_addendum", "record_signature" and
/// "record_type_signature_level" at the database floor and through the API (the Run9CalculationsIsolationTests pattern; the Run6 coverage scan
/// reads the Run9 folder, D28 / K546). As ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row: 42501 by
/// the policy WITH CHECK) or updated (0 rows, or 42501 where the table is append-only); DELETE is refused (no grant); the catalog facts hold
/// (FORCE RLS, primary key (org_id, id), a UUIDv7 CHECK on id, no DELETE privilege for ww_app; pack_record_addendum and record_signature refuse
/// an UPDATE of their own rows by grant or trigger). Through the API an administrator of B (test_pack on), an administrator of an organization
/// with test_pack off, and an administrator of A limited to Main Plant (the records are at South = Plant 1) get the same 404 body as an unknown
/// id, see no A row in lists or counts, and cannot approve A's level row. Every positive check is paired with an owner-context negative control
/// NC1_ (read) or NC2_ (write). Rows are seeded through the API on the mutable-clock host (R2Rec.LifeAsync). Synthetic data; probes rolled back.
/// </summary>
public sealed class Run9RecordsIsolationTests(TestDatabase fx)
{
    private sealed record Seed(R2Rec.Life L, Guid Level);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var l = await R2Rec.LifeAsync(fx, key);
            Now = Utc(2027, 3, 20);
            var level = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(l.X.AdminA, R2Pack.CorrectiveAction, "part11", "2027-04-01"), "seed level row"));
            var s = new Seed(l, level);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("rec-iso-a"), await SeedAsync("rec-iso-b"));

    /// <summary>A copy of one of <paramref name="org"/>'s rows, made insertable apart from the policy (unique keys moved).</summary>
    private Task<string> CopyAsync(string table, Guid org) => table switch
    {
        "pack_record" => R2Pack.RowCopyAsync(fx, org, "app", table, o => o["title"] = "CA-COPY-" + Hex(4)),
        "pack_record_addendum" => R2Pack.RowCopyAsync(fx, org, "app", table, o => o["seq"] = 999),
        "record_type_signature_level" => R2Pack.RowCopyAsync(fx, org, "app", table, o => o["effective_from"] = "2031-01-01"),
        _ => R2Pack.RowCopyAsync(fx, org, "app", table),
    };

    // ================================================================================================ database floor

    [Theory] // PEN-13-AC8 / PEN-14-AC5: A's context reads none of B's rows; no context reads nothing
    [InlineData("pack_record")]
    [InlineData("pack_record_addendum")]
    [InlineData("record_signature")]
    [InlineData("record_type_signature_level")]
    public async Task PEN13_AC8_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.L.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.L.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [InlineData("pack_record")]
    [InlineData("pack_record_addendum")]
    [InlineData("record_signature")]
    [InlineData("record_type_signature_level")]
    public async Task NC1_PEN13_AC8_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.L.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.L.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // PEN-13-AC8: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [InlineData("pack_record")]
    [InlineData("pack_record_addendum")]
    [InlineData("record_signature")]
    [InlineData("record_type_signature_level")]
    public async Task PEN13_AC8_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await R2Pack.InsertCopySqlAsync(fx, "app", table);
        var json = await CopyAsync(table, b.L.X.Org);
        var ex = await fx.AsAppAsync(a.L.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [InlineData("pack_record")]
    [InlineData("pack_record_addendum")]
    [InlineData("record_signature")]
    [InlineData("record_type_signature_level")]
    public async Task NC2_PEN13_AC8_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await R2Pack.InsertCopySqlAsync(fx, "app", table);
        var json = await CopyAsync(table, b.L.X.Org);
        var control = await fx.AsAppAsync(b.L.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // PEN-13-AC8: A's UPDATE aimed at B's rows reaches nothing (0 rows); the append-only tables may refuse the statement outright (42501, no UPDATE grant)
    [InlineData("pack_record", false)]
    [InlineData("pack_record_addendum", true)]
    [InlineData("record_signature", true)]
    [InlineData("record_type_signature_level", false)]
    public async Task PEN13_AC8_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRowsOrNoGrant(string table, bool appendOnly)
    {
        var (a, b) = await OrgsAsync();
        var (rows, ex) = await fx.AsAppAsync(a.L.X.Org, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, $"UPDATE app.{table} SET created_at = created_at WHERE org_id = @b", ("b", b.L.X.Org)), (PostgresException?)null);
            }
            catch (PostgresException e)
            {
                return (-1, e);
            }
        });

        if (appendOnly) Assert.True((ex is null && rows == 0) || ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: 0 rows or 42501, got {rows} {ex?.SqlState}");
        else Assert.True(ex is null && rows == 0, $"{table}: 0 rows, got {rows} {ex?.SqlState} {ex?.MessageText}");
        Assert.True(await fx.AsAppAsync(b.L.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")) > 0, "B's rows are still there");
    }

    [Theory] // RS records: pack_record_addendum and record_signature are append-only and immutable: an UPDATE of the owner's own row is refused (grant 42501 or the refusing trigger)
    [InlineData("pack_record_addendum")]
    [InlineData("record_signature")]
    public async Task PEN13_GivenOwnerContext_WhenUpdatingAppendOnlyRow_ThenRefused(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.L.X.Org, c => R9Calc.TryAsync(c, $"UPDATE app.{table} SET {(table == "record_signature" ? "meaning = meaning" : "reason = reason")} WHERE org_id = @b", ("b", b.L.X.Org)));
        Assert.True(ex is not null, $"{table}: an UPDATE of an own row is refused");
    }

    [Theory] // PEN-13-AC8: ww_app holds no DELETE on the table: a DELETE of the owner's own rows is refused 42501
    [InlineData("pack_record")]
    [InlineData("pack_record_addendum")]
    [InlineData("record_signature")]
    [InlineData("record_type_signature_level")]
    public async Task PEN13_AC8_GivenOwnerContext_WhenDeleting_ThenRefused42501(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.L.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.L.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // catalog facts: FORCE ROW LEVEL SECURITY, primary key (org_id, id), a uuid_extract_version(id) = 7 CHECK, policy ww_tenant_isolation, no DELETE privilege for ww_app
    [InlineData("pack_record")]
    [InlineData("pack_record_addendum")]
    [InlineData("record_signature")]
    [InlineData("record_type_signature_level")]
    public async Task PEN13_AC8_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = to_regclass('app.{table}')), false)"), "RLS enabled and forced");
        var pk = await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'p'");
        Assert.Equal("PRIMARY KEY (org_id, id)", pk);
        Assert.True(await Sql.ScalarAsync<long>(owner, $"""
            SELECT count(*) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'
            """) == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_policy WHERE polrelid = to_regclass('app.{table}') AND polname = 'ww_tenant_isolation'") == 1, "policy ww_tenant_isolation");
    }

    // ================================================================================================ API

    [Fact] // PEN-13-AC8: an administrator of B (test_pack on) reads A's record, its effective view, edits, signs and adds an addendum: 404 with the unknown-id body; B's list holds no A row; nothing changed in A
    public async Task PEN13_AC8_GivenOtherOrganizationWithPack_WhenUsingRecord_Then404AndNoListRow()
    {
        var (a, b) = await OrgsAsync();
        var c = b.L.X.AdminA;
        var unknown = await R2Pack.UnknownRecordBodyAsync(c);
        var id = a.L.Record;
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await c.GetAsync($"{R2Pack.PackRecords}/{id}"), "B reads A's record"));
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await c.GetAsync($"{R2Pack.PackRecords}/{id}/effective"), "B reads A's effective view"));
        Assert.Equal(HttpStatusCode.NotFound, (await R2Pack.PatchAsync(c, id, R2Pack.CaFields("Stranger"), 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R2Pack.AddendumAsync(c, id, "due", "2027-05-01", "Stranger correction")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R2Pack.SignAsync(c, id, "approved", fx.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R2Pack.StatusAsync(c, id, "closed")).StatusCode);

        var list = await R9Calc.ListAsync(c, R2Pack.PackRecords);
        Assert.DoesNotContain(list, r => R9Calc.G(r, "id") == id);
        Assert.Contains(list, r => R9Calc.G(r, "id") == b.L.Record); // control: B's list is real
        Assert.DoesNotContain(await R9Calc.ListAsync(c, R2Pack.LevelsPath(R2Pack.CorrectiveAction)), r => R9Calc.G(r, "id") == a.Level);
        Assert.Equal(1L, await fx.CountAsync(a.L.X.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", id)));
        Assert.Equal(1L, await R2Rec.SignaturesAsync(fx, a.L.X.Org, id));
    }

    [Fact] // PEN-13-AC8: an administrator of A limited to Main Plant: 404 with the unknown-id body on read and effective; the record is not in their list or a filtered list of South
    public async Task PEN13_AC8_GivenOutOfSiteUser_WhenUsingRecord_Then404AndNoListRow()
    {
        var (a, _) = await OrgsAsync();
        var c = a.L.X.OutOfSite;
        var unknown = await R2Pack.UnknownRecordBodyAsync(c);
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await c.GetAsync($"{R2Pack.PackRecords}/{a.L.Record}"), "out-of-site read"));
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await c.GetAsync($"{R2Pack.PackRecords}/{a.L.Record}/effective"), "out-of-site effective"));
        Assert.DoesNotContain(await R9Calc.ListAsync(c, R2Pack.PackRecords), r => R9Calc.G(r, "id") == a.L.Record);
        Assert.DoesNotContain(await R9Calc.ListAsync(c, $"{R2Pack.PackRecords}?siteId={a.L.X.South}&type={R2Pack.CorrectiveAction}"), r => R9Calc.G(r, "id") == a.L.Record);
    }

    [Fact] // PEN-13-AC8 (pack off): an administrator of an organization with test_pack off reads A's record: 404 with the unknown-id body; its type list does not offer the pack type
    public async Task PEN13_AC8_GivenPackOffOrganization_WhenReadingRecord_Then404UnknownBody()
    {
        var (a, _) = await OrgsAsync();
        var off = await R2Pack.OrgAsync(fx, "rec-iso-off", packOn: false);
        var c = off.AdminA;
        Assert.Equal(await R2Pack.UnknownRecordBodyAsync(c), await Inv.NotFoundBodyAsync(await c.GetAsync($"{R2Pack.PackRecords}/{a.L.Record}"), "pack-off read"));
        Assert.DoesNotContain(await R9Calc.ListAsync(c, R2Pack.PackTypes), t => (string?)t["code"] == R2Pack.CorrectiveAction);
        Assert.Empty(await R9Calc.ListAsync(c, R2Pack.PackRecords));
    }

    [Fact] // PEN-14-AC5: B's second administrator approves A's level row: 404 with the body of an unknown level id; A's row is unchanged
    public async Task PEN14_AC5_GivenOtherOrganization_WhenApprovingLevelRow_Then404()
    {
        var (a, b) = await OrgsAsync();
        var unknown = await Inv.NotFoundBodyAsync(await R2Pack.ApproveLevelAsync(b.L.X.AdminB, R2Pack.CorrectiveAction, Guid.CreateVersion7()), "unknown level id");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await R2Pack.ApproveLevelAsync(b.L.X.AdminB, R2Pack.CorrectiveAction, a.Level), "B approves A's row"));
        Assert.Equal(1L, await fx.CountAsync(a.L.X.Org, "SELECT count(*) FROM app.record_type_signature_level WHERE id = @l AND approved_by = @u", ("l", a.Level), ("u", a.L.X.AdminAId)));
    }

    [Fact] // NC1 negative control (API): A's Plant 1 clerk reads the record (200) and lists it; A's administrator lists A's level row
    public async Task NC1_PEN13_AC8_GivenOwnSiteClerk_WhenReading_Then200()
    {
        var (a, _) = await OrgsAsync();
        Assert.Equal(a.L.Record, R9Calc.Id(await R2Pack.GetAsync(a.L.Clerk.Client, a.L.Record)));
        Assert.Contains(await R9Calc.ListAsync(a.L.Clerk.Client, R2Pack.PackRecords), r => R9Calc.G(r, "id") == a.L.Record);
        Assert.Contains(await R9Calc.ListAsync(a.L.X.AdminA, R2Pack.LevelsPath(R2Pack.CorrectiveAction)), r => R9Calc.G(r, "id") == a.Level);
    }

    [Fact] // NC2 negative control (API): A's Plant 1 clerk creates a corrective action (201) at the same site the strangers were refused
    public async Task NC2_PEN13_AC8_GivenOwnSiteClerk_WhenCreating_Then201()
    {
        var (a, _) = await OrgsAsync();
        Now = Utc(2027, 3, 25);
        var res = await R2Pack.CreateAsync(a.L.Clerk.Client, R2Pack.RecordBody(R2Pack.CorrectiveAction, a.L.X.South, "CA-NC2-" + Hex(4), R2Pack.CaFields("Valve stuck")));
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"create: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }
}
