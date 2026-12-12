using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1 (RS isolation, Functional Spec Safety R1 sections 2.4 and 8; forks F504, F550): the two new tenant tables "pack_record_link" (M113,
/// S5b) and "pack_record_entry" (M113, S5c, ref_entry_id per F504) at the database floor, written red first by the Database Engineer before
/// M113/M114 exist (the Run9RecordsIsolationTests pattern; the Run 6 coverage scan reads the Run12 folder by the disclosed amendment F524). As
/// ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row: 42501 by the policy WITH CHECK) or updated (0
/// rows); DELETE is refused (no grant); the catalog facts hold (FORCE RLS, policy ww_tenant_isolation, primary key (org_id, id), a UUIDv7 CHECK
/// on id, no DELETE privilege for ww_app, the four standard triggers). Every positive check is paired with an owner-context negative control
/// NC1_ (read) or NC2_ (write) that proves the same statement would leak or succeed without the policy. The table triggers of M113/M114 are
/// probed too: an entry's fields never change, a link ends once, an entry is refused on a closed or locked parent unless its kind is post_lock,
/// and a locked pack record refuses an edit of its title (ck_pack_record_locked, the service's 409 record_locked). There is no API yet (no
/// service or route in this round): rows are seeded as ww_app in the owner's context on a pack record made through the API (R2Rec.LifeAsync,
/// mutable clock). Synthetic data; probes rolled back.
/// </summary>
public sealed class Run12SafetyR1IsolationTests(TestDatabase fx)
{
    private sealed record Seed(R2Rec.Life L, Guid Link, Guid Entry);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private const string InsertLink = """
        INSERT INTO app.pack_record_link (org_id, id, pack_record_id, link_kind, target_id, role, created_by, updated_by)
        VALUES (@o, @id, @r, @kind, @t, 'covered', @u, @u)
        """;

    private const string InsertEntry = """
        INSERT INTO app.pack_record_entry (org_id, id, pack_record_id, entry_kind, seq, fields, status, actor_user_id, actor_kind, occurred_at, post_lock, created_by, updated_by)
        VALUES (@o, @id, @r, 'isolation_point', @seq, '{"code": "IP-1", "location": "Main disconnect"}'::jsonb, 'active', @u, 'human', clock_timestamp(), @post, @u, @u)
        """;

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var l = await R2Rec.LifeAsync(fx, key, close: false);
            var link = Guid.CreateVersion7();
            var entry = Guid.CreateVersion7();
            await fx.AsAppAsync(l.X.Org, async c =>
            {
                await Sql.ExecAsync(c, InsertLink, ("o", l.X.Org), ("id", link), ("r", l.Record), ("kind", "document"), ("t", Guid.CreateVersion7()), ("u", l.X.AdminAId));
                await Sql.ExecAsync(c, InsertEntry, ("o", l.X.Org), ("id", entry), ("r", l.Record), ("seq", 1), ("u", l.X.AdminAId), ("post", false));
                return 0;
            }, commit: true);
            var s = new Seed(l, link, entry);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("r12-iso-a"), await SeedAsync("r12-iso-b"));

    /// <summary>A copy of one of <paramref name="org"/>'s rows, insertable apart from the policy (unique keys moved; the database clock column left to the trigger).</summary>
    private Task<string> CopyAsync(string table, Guid org) => table switch
    {
        "pack_record_link" => R2Pack.RowCopyAsync(fx, org, "app", table, o => o["target_id"] = Guid.CreateVersion7().ToString()),
        "pack_record_entry" => R2Pack.RowCopyAsync(fx, org, "app", table, o =>
        {
            o["seq"] = 900 + Random.Shared.Next(1, 99);
            o["recorded_at"] = null;
            o["status_changed_at"] = null;
            o["status_changed_by"] = null;
            o["status_reason"] = null;
        }),
        _ => throw new ArgumentOutOfRangeException(nameof(table)),
    };

    // ================================================================================================ database floor: isolation

    [Theory] // RS isolation (R1 spec 8): A's context reads none of B's rows; no context reads nothing
    [InlineData("pack_record_link")]
    [InlineData("pack_record_entry")]
    public async Task SAF_R1_ISO_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.L.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.L.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows (so a missing policy would leak them to A)
    [InlineData("pack_record_link")]
    [InlineData("pack_record_entry")]
    public async Task NC1_SAF_R1_ISO_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.L.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.L.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // RS isolation: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [InlineData("pack_record_link")]
    [InlineData("pack_record_entry")]
    public async Task SAF_R1_ISO_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await R2Pack.InsertCopySqlAsync(fx, "app", table);
        var json = await CopyAsync(table, b.L.X.Org);
        var ex = await fx.AsAppAsync(a.L.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context succeeds (rolled back), so the 42501 above is the policy
    [InlineData("pack_record_link")]
    [InlineData("pack_record_entry")]
    public async Task NC2_SAF_R1_ISO_GivenOwnerContextB_WhenInsertingOwnRow_ThenInserted(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await R2Pack.InsertCopySqlAsync(fx, "app", table);
        var json = await CopyAsync(table, b.L.X.Org);
        var control = await fx.AsAppAsync(b.L.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control is null, $"{table}: the owner's insert of the same copy succeeds: {control?.SqlState} {control?.MessageText}");
    }

    [Theory] // RS isolation: A's UPDATE aimed at B's rows reaches nothing (0 rows); B's rows are still there
    [InlineData("pack_record_link")]
    [InlineData("pack_record_entry")]
    public async Task SAF_R1_ISO_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        var (rows, ex) = await fx.AsAppAsync(a.L.X.Org, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, $"UPDATE app.{table} SET updated_at = updated_at WHERE org_id = @b", ("b", b.L.X.Org)), (PostgresException?)null);
            }
            catch (PostgresException e)
            {
                return (-1, e);
            }
        });

        Assert.True(ex is null && rows == 0, $"{table}: 0 rows, got {rows} {ex?.SqlState} {ex?.MessageText}");
        Assert.True(await fx.AsAppAsync(b.L.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")) > 0, "B's rows are still there");
    }

    [Theory] // NC2 negative control (update): the same no-op UPDATE in B's own context reaches B's rows (rolled back)
    [InlineData("pack_record_link")]
    [InlineData("pack_record_entry")]
    public async Task NC2_SAF_R1_ISO_GivenOwnerContextB_WhenUpdatingOwnRows_ThenRowsReached(string table)
    {
        var (_, b) = await OrgsAsync();
        var rows = await fx.AsAppAsync(b.L.X.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b.L.X.Org)));
        Assert.True(rows > 0, $"{table}: the owner's UPDATE reaches its rows ({rows})");
    }

    [Theory] // never deleted: ww_app holds no DELETE on the table, a DELETE of the owner's own rows is refused 42501
    [InlineData("pack_record_link")]
    [InlineData("pack_record_entry")]
    public async Task SAF_R1_ISO_GivenOwnerContext_WhenDeleting_ThenRefused42501(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.L.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.L.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // catalog facts: FORCE ROW LEVEL SECURITY, policy ww_tenant_isolation, primary key (org_id, id), a uuid_extract_version(id) = 7 CHECK, no DELETE privilege, the standard triggers
    [InlineData("pack_record_link")]
    [InlineData("pack_record_entry")]
    public async Task SAF_R1_ISO_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDeleteTriggers(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = to_regclass('app.{table}')), false)"), "RLS enabled and forced");
        var pk = await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'p'");
        Assert.Equal("PRIMARY KEY (org_id, id)", pk);
        Assert.True(await Sql.ScalarAsync<long>(owner, $"""
            SELECT count(*) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'
            """) == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'SELECT') AND has_table_privilege('ww_app', 'app.{table}', 'INSERT') AND has_table_privilege('ww_app', 'app.{table}', 'UPDATE')"), "SELECT, INSERT, UPDATE for ww_app");
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_policy WHERE polrelid = to_regclass('app.{table}') AND polname = 'ww_tenant_isolation'") == 1, "policy ww_tenant_isolation");
        foreach (var trigger in new[] { "tg_bump_row_version", "tg_reject_delete", "tg_reject_truncate", "tg_immutable_keys" })
        {
            Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_trigger WHERE tgrelid = to_regclass('app.{table}') AND tgname = @t AND NOT tgisinternal", ("t", trigger)) == 1, $"{table} carries {trigger}");
        }
    }

    // ================================================================================================ database floor: the table triggers (M113, M114)

    [Fact] // S5c / F504: an entry's fields never change (entry_immutable); control: its status changes with the person and a reason
    public async Task SAF_R1_ENTRY_GivenOwnEntry_WhenFieldsChanged_ThenRefusedAndStatusChangeAllowed()
    {
        var (_, b) = await OrgsAsync();
        var (fieldsEx, statusEx) = await fx.AsAppAsync(b.L.X.Org, async c =>
        {
            var f = await R9Calc.TryAsync(c, """UPDATE app.pack_record_entry SET fields = '{"code": "IP-9"}'::jsonb, row_version = row_version + 1 WHERE id = @e""", ("e", b.Entry));
            var s = await R9Calc.TryAsync(c, """
                UPDATE app.pack_record_entry SET status = 'withdrawn', status_changed_at = clock_timestamp(), status_changed_by = @u, status_reason = 'Point removed from the machine', row_version = row_version + 1
                WHERE id = @e
                """, ("e", b.Entry), ("u", b.L.X.AdminAId));
            return (f, s);
        });
        Assert.True(fieldsEx?.SqlState is "WW001" or "WW003", $"fields change refused WW001/WW003, got {fieldsEx?.SqlState} {fieldsEx?.MessageText}");
        Assert.True(statusEx is null, $"control: a status change with person and reason is allowed: {statusEx?.SqlState} {statusEx?.MessageText}");
    }

    [Fact] // S5b: a link ends once (ended_at, ended_by, ended_reason set together, never again); its target never changes
    public async Task SAF_R1_LINK_GivenOwnLink_WhenEndedTwiceOrRetargeted_ThenRefusedAfterFirstEnd()
    {
        var (_, b) = await OrgsAsync();
        var (first, second, retarget) = await fx.AsAppAsync(b.L.X.Org, async c =>
        {
            const string end = "UPDATE app.pack_record_link SET ended_at = clock_timestamp(), ended_by = @u, ended_reason = @why, row_version = row_version + 1 WHERE id = @l";
            var f = await R9Calc.TryAsync(c, end, ("u", b.L.X.AdminAId), ("why", "Asset retired"), ("l", b.Link));
            var s = await R9Calc.TryAsync(c, end, ("u", b.L.X.AdminAId), ("why", "Ended again"), ("l", b.Link));
            var t = await R9Calc.TryAsync(c, "UPDATE app.pack_record_link SET target_id = @t, row_version = row_version + 1 WHERE id = @l", ("t", Guid.CreateVersion7()), ("l", b.Link));
            return (f, s, t);
        });
        Assert.True(first is null, $"control: the first end is allowed: {first?.SqlState} {first?.MessageText}");
        Assert.True(second?.SqlState == "WW001", $"a second end is refused WW001, got {second?.SqlState} {second?.MessageText}");
        Assert.True(retarget?.SqlState is "WW001" or "WW003", $"a retarget is refused, got {retarget?.SqlState} {retarget?.MessageText}");
    }

    [Fact] // F504: on a closed parent an entry is refused unless its kind is post_lock (the flag copied into the row at insert); control: the post_lock entry is accepted
    public async Task SAF_R1_ENTRY_GivenClosedParent_WhenEntryInserted_ThenRefusedUnlessPostLock()
    {
        var l = await R2Rec.LifeAsync(fx, "r12-entry-closed", close: true, addendum: false);
        var (plain, post) = await fx.AsAppAsync(l.X.Org, async c =>
        {
            var p = await R9Calc.TryAsync(c, InsertEntry, ("o", l.X.Org), ("id", Guid.CreateVersion7()), ("r", l.Record), ("seq", 1), ("u", l.X.AdminAId), ("post", false));
            var q = await R9Calc.TryAsync(c, InsertEntry, ("o", l.X.Org), ("id", Guid.CreateVersion7()), ("r", l.Record), ("seq", 2), ("u", l.X.AdminAId), ("post", true));
            return (p, q);
        });
        Assert.True(plain?.SqlState == "WW001", $"entry on a closed record refused WW001, got {plain?.SqlState} {plain?.MessageText}");
        Assert.True(post is null, $"control: a post_lock entry on the closed record is accepted: {post?.SqlState} {post?.MessageText}");
    }

    [Fact] // S5f / F501 / M114: a locked record refuses an edit of its title (ck_pack_record_locked) and an entry that is not post_lock; controls: the post_lock entry is accepted, an unlocked record's title changes
    public async Task SAF_R1_LOCK_GivenLockedParent_WhenTitleEditedOrEntryInserted_ThenRefusedUnlessPostLock()
    {
        var l = await R2Rec.LifeAsync(fx, "r12-entry-locked", close: false);
        Now = Utc(2027, 3, 2);
        await R2Pack.StatusOkAsync(l.Clerk.Client, l.Record, "in_review");
        Now = Utc(2027, 3, 5);
        await R9Calc.OkAsync(await R2Pack.SignAsync(l.Clerk.Client, l.Record, "approved", fx.Password), "sign before the lock");
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await Sql.ExecAsync(super, """
                UPDATE app.pack_record SET locked_at = clock_timestamp(), row_version = row_version + 1,
                  locked_by_signature_id = (SELECT s.id FROM app.record_signature s WHERE s.org_id = @o AND s.pack_record_id = @r ORDER BY s.signed_at DESC LIMIT 1)
                WHERE org_id = @o AND id = @r
                """, ("o", l.X.Org), ("r", l.Record));
        }

        var (title, plain, post) = await fx.AsAppAsync(l.X.Org, async c =>
        {
            var t = await R9Calc.TryAsync(c, "UPDATE app.pack_record SET title = 'Edited after lock', row_version = row_version + 1 WHERE id = @r", ("r", l.Record));
            var p = await R9Calc.TryAsync(c, InsertEntry, ("o", l.X.Org), ("id", Guid.CreateVersion7()), ("r", l.Record), ("seq", 1), ("u", l.X.AdminAId), ("post", false));
            var q = await R9Calc.TryAsync(c, InsertEntry, ("o", l.X.Org), ("id", Guid.CreateVersion7()), ("r", l.Record), ("seq", 2), ("u", l.X.AdminAId), ("post", true));
            return (t, p, q);
        });
        Assert.True(title is { SqlState: "WW001", ConstraintName: "ck_pack_record_locked" }, $"title edit refused WW001 ck_pack_record_locked, got {title?.SqlState} {title?.ConstraintName} {title?.MessageText}");
        Assert.True(plain?.SqlState == "WW001", $"entry on a locked record refused WW001, got {plain?.SqlState} {plain?.MessageText}");
        Assert.True(post is null, $"control: a post_lock entry on the locked record is accepted: {post?.SqlState} {post?.MessageText}");

        var (_, b) = await OrgsAsync();
        var open = await fx.AsAppAsync(b.L.X.Org, c => R9Calc.TryAsync(c, "UPDATE app.pack_record SET title = 'Edited while open', row_version = row_version + 1 WHERE id = @r", ("r", b.L.Record)));
        Assert.True(open is null, $"control: an unlocked record's title changes: {open?.SqlState} {open?.MessageText}");
    }
}
