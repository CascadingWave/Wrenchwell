using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>The repartition tests change the global structure of audit.audit_event (its default partition), so they run alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class Run17AuditRepartitionCollection
{
    public const string Name = "Run17 audit default repartition (global audit structure)";
}

/// <summary>
/// Run 17 R2, FX17-20 (F1704 follow-on; rulings F1906 and F1912; RS tamper resistance) (QA, red first: the operator command does not exist at
/// 2fcf0ee9, so this file is red by compile until the Developer adds it). CONTRACT (from the Developer's design, F1912):
/// Wrenchwell.Data.Setup.AuditDefaultRepartition.RunAsync(DatabaseOptions db, bool apply, CancellationToken ct) answers
/// AuditRepartitionResult(Applied, RefusalCode, Months, DefaultRowsBefore, DefaultRowsAfter, TotalRowsBefore, TotalRowsAfter). Dry run (apply
/// false) changes nothing and reports. Apply: DETACH the default partition, create a fresh secured default (audit.secure_partition), rename the
/// detached table audit_event_YYYY_MM and ATTACH it for that month (or the contiguous range); no row trigger fires; id, seq, prev_hash, row_hash
/// unchanged. Refusals (nothing changed): "nothing_to_move" (the default is empty), "non_contiguous_months" (the default's months have a gap),
/// "partition_exists_in_range" (an existing partition's bounds overlap the range to attach).
/// Guards that must hold afterwards on the moved partition AND the new default, exactly as on a partition audit.ensure_partitions made (the
/// current UTC month's, the reference): the BEFORE UPDATE/DELETE reject trigger (WW001), the hash-chain BEFORE INSERT check (23514 on a wrong
/// prev_hash), TRUNCATE refused, ww_app and ww_operator with no privilege on the partition (access only through the parent: SELECT and INSERT),
/// FORCE RLS with ww_tenant_isolation and ww_owner_guard (WITH CHECK false), owner ww_owner.
/// Isolation of the shared test database (set-up only, superuser, the product never does this): other test classes leave rows in
/// audit_event_default (pinned 2027 clocks, AuditPartitionMaintenanceTests' month + 4), so before each test the existing default is DETACHED and
/// parked as audit.audit_event_default_r17park and a fresh secured default is created (as ww_owner), so the command sees only this test's rows;
/// after each test the current default is detached, its rows copied unchanged into the parked table (superuser, replica role: no trigger), it
/// is dropped, and the parked table is renamed back and re-attached as the DEFAULT (the database is left with one secured default). The test
/// months (2091-2097) are far from every other test's dates, so no parked row ever falls into a partition made here.
/// Months are compared as "yyyy-MM" (a reported "yyyy_MM" is accepted).
/// </summary>
[Collection(Run17AuditRepartitionCollection.Name)]
public sealed class Run17RoundR2AuditRepartitionTests(TestDatabase fx) : IAsyncLifetime
{
    private const string Park = "audit_event_default_r17park";

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private static string Hex(int n) => Convert.ToHexString(Guid.NewGuid().ToByteArray())[..n].ToLowerInvariant();

    private static DateTimeOffset Mid(int y, int m, int day = 15) => new(y, m, day, 12, 0, 0, TimeSpan.Zero);

    private static string Key(string month) => month.Replace('_', '-')[..7];

    // ------------------------------------------------------------------------------------------- isolation of the default partition

    public async ValueTask InitializeAsync()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.True(await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = @p", ("p", Park)) == 0,
            "a parked default from an earlier test is still there (a previous clean-up failed)");
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "SET LOCAL ROLE ww_owner");
        await Sql.ExecAsync(super, "ALTER TABLE audit.audit_event DETACH PARTITION audit.audit_event_default");
        await Sql.ExecAsync(super, $"ALTER TABLE audit.audit_event_default RENAME TO {Park}");
        await Sql.ExecAsync(super, "CREATE TABLE audit.audit_event_default PARTITION OF audit.audit_event DEFAULT");
        await Sql.ExecAsync(super, "SELECT audit.secure_partition('audit_event_default')");
        await tx.CommitAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            var current = await DefaultPartitionAsync(super);
            if (current is not null)
            {
                await Sql.ExecAsync(super, $"ALTER TABLE audit.audit_event DETACH PARTITION audit.\"{current}\"");
                await Sql.ExecAsync(super, $"INSERT INTO audit.{Park} SELECT * FROM audit.\"{current}\"");
                await Sql.ExecAsync(super, $"DROP TABLE audit.\"{current}\"");
            }

            await Sql.ExecAsync(super, $"ALTER TABLE audit.{Park} RENAME TO audit_event_default");
            await Sql.ExecAsync(super, "ALTER TABLE audit.audit_event ATTACH PARTITION audit.audit_event_default DEFAULT");
            await Sql.ExecAsync(super, "DROP TABLE IF EXISTS audit.audit_event_qa_r17_mid");
            await tx.CommitAsync();
        }

        // the database is left valid: one default partition, secured as audit.secure_partition makes it
        await using var check = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("audit_event_default", await DefaultPartitionAsync(check));
        Assert.Equal("true|true|2", (await Sql.RowsAsync(check, """
            SELECT c.relrowsecurity, c.relforcerowsecurity, (SELECT count(*) FROM pg_policies p WHERE p.schemaname = 'audit' AND p.tablename = c.relname)
            FROM pg_class c WHERE c.oid = 'audit.audit_event_default'::regclass
            """)).Single().ToLowerInvariant());
    }

    private static async Task<string?> DefaultPartitionAsync(NpgsqlConnection conn)
    {
        var rows = await Sql.RowsAsync(conn, """
            SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
            WHERE i.inhparent = 'audit.audit_event'::regclass AND pg_get_expr(c.relpartbound, c.oid) = 'DEFAULT'
            """);
        return rows.SingleOrDefault();
    }

    // ------------------------------------------------------------------------------------------- set-up and reads

    private Task<Guid> OrgAsync(string key) => fx.CreateOrganizationAsync("r17rp" + key + Hex(6), "QA repartition " + key);

    /// <summary>One audit row of <paramref name="org"/> dated <paramref name="at"/>, written through the real writer (chain intact); (id, seq).</summary>
    private async Task<(Guid Id, long Seq)> PlantAsync(Guid org, DateTimeOffset at)
    {
        var written = await fx.RunAsync(org, sp =>
            new AuditWriter(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<IActorContext>(), new FixedClock(at))
                .WriteAsync(new AuditEntry("qa.repartition_probe", "qa_probe", Ids.New())));
        return (written.Id, written.Seq);
    }

    /// <summary>The rows (superuser read): id|seq|prev_hash|row_hash|occurred_at (UTC), keyed by id.</summary>
    private async Task<Dictionary<Guid, string>> ImageAsync(IEnumerable<Guid> ids)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(super, "SET TIME ZONE 'UTC'");
        var rows = await Sql.RowsAsync(super, """
            SELECT id, org_id, seq, encode(prev_hash, 'hex'), encode(row_hash, 'hex'), to_char(occurred_at, 'YYYY-MM-DD"T"HH24:MI:SS.US'), action, entity_id
            FROM audit.audit_event WHERE id = ANY(@i)
            """, ("i", ids.ToArray()));
        return rows.ToDictionary(r => Guid.Parse(r.Split('|')[0]), r => r);
    }

    /// <summary>The partition each row is stored in (superuser read), keyed by id.</summary>
    private async Task<Dictionary<Guid, string>> WhereAsync(IEnumerable<Guid> ids)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var rows = await Sql.RowsAsync(super, "SELECT id, tableoid::regclass::text FROM audit.audit_event WHERE id = ANY(@i)", ("i", ids.ToArray()));
        return rows.ToDictionary(r => Guid.Parse(r.Split('|')[0]), r => r.Split('|')[1]);
    }

    private async Task<long> TotalAsync()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM audit.audit_event");
    }

    private async Task<long> DefaultOidAsync()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, "SELECT 'audit.audit_event_default'::regclass::oid::bigint");
    }

    private async Task<long> PartitionsLikeAsync(string prefix)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, """
            SELECT count(*) FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid WHERE i.inhparent = 'audit.audit_event'::regclass AND c.relname LIKE @p
            """, ("p", prefix + "%"));
    }

    /// <summary>The guard image of a partition (superuser read): RLS flags, owner, policies, non-internal triggers, worker/operator/public privileges.</summary>
    private async Task<string> GuardsAsync(string table)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var t = "audit." + table;
        var flags = (await Sql.RowsAsync(super, "SELECT relrowsecurity, relforcerowsecurity, relowner::regrole::text FROM pg_class WHERE oid = @t::regclass", ("t", t))).Single();
        var policies = await Sql.ScalarAsync<string>(super, """
            SELECT coalesce(string_agg(policyname || ':' || permissive || ':' || cmd || ':' || array_to_string(roles, ',') || ':' || coalesce(qual, '') || ':' || coalesce(with_check, ''), ' ; ' ORDER BY policyname), '')
            FROM pg_policies WHERE schemaname = 'audit' AND tablename = @n
            """, ("n", table));
        var triggers = await Sql.ScalarAsync<string>(super, """
            SELECT coalesce(string_agg(tgname || ':' || tgfoid::regproc::text || ':' || tgtype::text || ':' || tgenabled::text, ' ; ' ORDER BY tgname), '')
            FROM pg_trigger WHERE tgrelid = @t::regclass AND NOT tgisinternal
            """, ("t", t));
        var privileges = await Sql.ScalarAsync<string>(super, """
            SELECT string_agg(r || '.' || p || '=' || has_table_privilege(r, @t, p)::text, ',' ORDER BY r, p)
            FROM unnest(ARRAY['ww_app', 'ww_operator']) r CROSS JOIN unnest(ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE']) p
            """, ("t", t));
        return $"rls={flags} | policies={policies} | triggers={triggers} | privileges={privileges}";
    }

    /// <summary>The partition audit.ensure_partitions made for the current UTC month (the reference for the guard image).</summary>
    private async Task<string> ReferencePartitionAsync()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return "audit_event_" + await Sql.ScalarAsync<string>(super, "SELECT to_char(now() AT TIME ZONE 'UTC', 'YYYY_MM')");
    }

    /// <summary>Runs <paramref name="sql"/> as <paramref name="role"/> (app.org_id set when given) in a transaction that is always rolled back; the SQLSTATE raised, or "ok".</summary>
    private async Task<string> OutcomeAsync(DbRole role, Guid? org, string sql, params (string Name, object? Value)[] p)
    {
        await using var conn = await fx.OpenAsync(role);
        await using var tx = await conn.BeginTransactionAsync();
        if (org is { } o) await Sql.ExecAsync(conn, "SELECT set_config('app.org_id', @o, true)", ("o", o.ToString()));
        try
        {
            await Sql.ExecAsync(conn, sql, p);
            return "ok";
        }
        catch (PostgresException ex)
        {
            return ex.SqlState;
        }
        finally
        {
            try { await tx.RollbackAsync(); } catch (NpgsqlException) { /* already aborted */ }
        }
    }

    private Task<string> ForgedInsertAsync(Guid org, DateTimeOffset at) =>
        OutcomeAsync(DbRole.App, org, """
            INSERT INTO audit.audit_event (org_id, id, seq, actor_id, actor_kind, actor_name, occurred_at, action, entity_type, entity_id, request_id, source, prev_hash, row_hash)
            VALUES (@o, @id, (SELECT last_seq + 1 FROM audit.audit_chain_head WHERE org_id = @o), @a, 'system_job', 'QA forger', @at, 'qa.forged', 'qa_probe', @e, @r, 'job', @prev, @row)
            """, ("o", org), ("id", Ids.New()), ("a", SystemActor.Id), ("at", at), ("e", Ids.New()), ("r", Guid.NewGuid()),
            ("prev", System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)), ("row", System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));

    private static Task<AuditRepartitionResult> RunAsync(TestDatabase fx, bool apply) => AuditDefaultRepartition.RunAsync(fx.Db, apply);

    // ------------------------------------------------------------------------------------------- tests

    [Fact] // FX17-20 / F1912 (red first): a dry run reports the month and the counts and changes nothing (same default relation, rows still in it, no partition made)
    public async Task FX17_20_GivenDefaultHoldsOneMonth_WhenDryRun_ThenReportsAndChangesNothing()
    {
        var org = await OrgAsync("dry");
        var a = await PlantAsync(org, Mid(2091, 1, 10));
        var b = await PlantAsync(org, Mid(2091, 1, 20));
        var ids = new[] { a.Id, b.Id };
        var image = await ImageAsync(ids);
        var oid = await DefaultOidAsync();
        var total = await TotalAsync();

        var r = await RunAsync(fx, apply: false);

        Assert.False(r.Applied);
        Assert.Null(r.RefusalCode);
        Assert.Equal(new[] { "2091-01" }, r.Months.Select(Key).ToArray());
        Assert.Equal(2L, r.DefaultRowsBefore);
        Assert.Equal(2L, r.DefaultRowsAfter);
        Assert.Equal(total, r.TotalRowsBefore);
        Assert.Equal(total, r.TotalRowsAfter);
        Assert.Equal(oid, await DefaultOidAsync());
        Assert.All((await WhereAsync(ids)).Values, w => Assert.Equal("audit.audit_event_default", w));
        Assert.Equal(0L, await PartitionsLikeAsync("audit_event_2091"));
        Assert.Equal(image, await ImageAsync(ids));
    }

    [Fact] // FX17-20 / F1912 (red first): apply with one month moves every row unchanged (id, seq, prev_hash, row_hash, time) into audit_event_YYYY_MM; totals equal; the new default is empty; the chain of the organization still verifies intact; a second apply has nothing to move
    public async Task FX17_20_GivenDefaultHoldsOneMonth_WhenApplied_ThenRowsMovedUnchangedAndChainIntact()
    {
        var orgA = await OrgAsync("ap-a");
        var orgB = await OrgAsync("ap-b");
        var planted = new List<Guid>();
        foreach (var d in new[] { 3, 11, 27 }) planted.Add((await PlantAsync(orgA, Mid(2092, 1, d))).Id);
        planted.Add((await PlantAsync(orgB, Mid(2092, 1, 14))).Id);
        var image = await ImageAsync(planted);
        var total = await TotalAsync();

        var r = await RunAsync(fx, apply: true);

        Assert.True(r.Applied, $"applied (refusal {r.RefusalCode})");
        Assert.Null(r.RefusalCode);
        Assert.Equal(new[] { "2092-01" }, r.Months.Select(Key).ToArray());
        Assert.Equal(4L, r.DefaultRowsBefore);
        Assert.Equal(0L, r.DefaultRowsAfter);
        Assert.Equal(total, r.TotalRowsBefore);
        Assert.Equal(total, r.TotalRowsAfter);
        Assert.Equal(total, await TotalAsync());
        Assert.Equal(image, await ImageAsync(planted)); // id, org, seq, prev_hash, row_hash, occurred_at, action, entity: unchanged
        Assert.All((await WhereAsync(planted)).Values, w => Assert.Equal("audit.audit_event_2092_01", w));
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            Assert.Equal(0L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM audit.audit_event_default"));
            await Sql.ExecAsync(super, "SET TIME ZONE 'UTC'");
            var bound = await Sql.ScalarAsync<string>(super, "SELECT pg_get_expr(relpartbound, oid) FROM pg_class WHERE oid = 'audit.audit_event_2092_01'::regclass");
            Assert.Contains("2092-01-01 00:00:00", bound, StringComparison.Ordinal);
            Assert.Contains("2092-02-01 00:00:00", bound, StringComparison.Ordinal);
        }

        var check = await fx.RunAsync(orgA, sp => sp.GetRequiredService<IAuditChain>().VerifyAsync());
        Assert.True(check.Result == "intact", $"the chain of the organization verifies after the move: {check.Result} at {check.BreakSeq}: {check.Detail}");

        var again = await RunAsync(fx, apply: true);
        Assert.False(again.Applied);
        Assert.Equal("nothing_to_move", again.RefusalCode);
    }

    [Fact] // FX17-20 / F1906 / F1912 (red first, RS): after apply every append-only guard holds on the moved partition AND the new default: same guard image as an ensure_partitions partition; UPDATE/DELETE refused (WW001 for the owner, refused for ww_app); TRUNCATE refused; a forged row with a wrong prev_hash refused (23514); RLS still isolates organization B
    public async Task FX17_20_GivenApplied_WhenTamperingMovedRowsOrNewDefault_ThenEveryGuardHolds()
    {
        var orgA = await OrgAsync("gd-a");
        var orgB = await OrgAsync("gd-b");
        var aRows = new List<Guid>();
        foreach (var d in new[] { 5, 25 }) aRows.Add((await PlantAsync(orgA, Mid(2093, 1, d))).Id);
        var bRow = (await PlantAsync(orgB, Mid(2093, 1, 16))).Id;

        var r = await RunAsync(fx, apply: true);
        Assert.True(r.Applied, $"applied (refusal {r.RefusalCode})");
        const string Moved = "audit_event_2093_01";

        // the guard image equals the one of a partition made by audit.ensure_partitions, on the moved partition and on the new default
        var reference = await GuardsAsync(await ReferencePartitionAsync());
        Assert.Contains("tg_reject_update_delete", reference, StringComparison.Ordinal);
        Assert.Contains("tg_audit_chain_check", reference, StringComparison.Ordinal);
        Assert.Contains("ww_owner_guard", reference, StringComparison.Ordinal);
        Assert.Contains("ww_tenant_isolation", reference, StringComparison.Ordinal);
        Assert.Equal(reference, await GuardsAsync(Moved));
        Assert.Equal(reference, await GuardsAsync("audit_event_default"));

        // UPDATE and DELETE of a moved row: the owner (in the organization's context) reaches the reject trigger (WW001); the worker role is refused
        var id = aRows[0];
        Assert.Equal("WW001", await OutcomeAsync(DbRole.Owner, orgA, "UPDATE audit.audit_event SET reason = 'tampered' WHERE id = @i", ("i", id)));
        Assert.Equal("WW001", await OutcomeAsync(DbRole.Owner, orgA, "DELETE FROM audit.audit_event WHERE id = @i", ("i", id)));
        Assert.Equal("WW001", await OutcomeAsync(DbRole.Owner, orgA, $"UPDATE audit.{Moved} SET reason = 'tampered' WHERE id = @i", ("i", id)));
        Assert.Equal("WW001", await OutcomeAsync(DbRole.Owner, orgA, $"DELETE FROM audit.{Moved} WHERE id = @i", ("i", id)));
        Assert.NotEqual("ok", await OutcomeAsync(DbRole.App, orgA, "UPDATE audit.audit_event SET reason = 'tampered' WHERE id = @i", ("i", id)));
        Assert.NotEqual("ok", await OutcomeAsync(DbRole.App, orgA, "DELETE FROM audit.audit_event WHERE id = @i", ("i", id)));
        Assert.NotEqual("ok", await OutcomeAsync(DbRole.App, orgA, $"UPDATE audit.{Moved} SET reason = 'tampered' WHERE id = @i", ("i", id)));

        // TRUNCATE: refused through the parent for the owner and the worker; on the partitions themselves exactly as on the reference partition
        Assert.Equal("WW001", await OutcomeAsync(DbRole.Owner, null, "TRUNCATE audit.audit_event"));
        Assert.NotEqual("ok", await OutcomeAsync(DbRole.App, orgA, "TRUNCATE audit.audit_event"));
        Assert.NotEqual("ok", await OutcomeAsync(DbRole.App, orgA, $"TRUNCATE audit.{Moved}"));
        Assert.NotEqual("ok", await OutcomeAsync(DbRole.App, orgA, "TRUNCATE audit.audit_event_default"));
        var referenceTruncate = await OutcomeAsync(DbRole.Owner, null, $"TRUNCATE audit.{await ReferencePartitionAsync()}");
        Assert.Equal(referenceTruncate, await OutcomeAsync(DbRole.Owner, null, $"TRUNCATE audit.{Moved}"));
        Assert.Equal(referenceTruncate, await OutcomeAsync(DbRole.Owner, null, "TRUNCATE audit.audit_event_default"));

        // a forged row with a wrong prev_hash: refused by the hash-chain check in the moved month and in the new default's range
        Assert.Equal("23514", await ForgedInsertAsync(orgA, Mid(2093, 1, 28)));
        Assert.Equal("23514", await ForgedInsertAsync(orgA, Mid(2093, 6, 15)));

        // RLS still isolates: B's worker context sees none of A's moved rows and its own; no context sees nothing
        var aIds = aRows.ToArray();
        Assert.Equal(0L, await fx.AsAppAsync(orgB, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE id = ANY(@i)", ("i", aIds))));
        Assert.Equal(1L, await fx.AsAppAsync(orgB, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE id = @i", ("i", bRow))));
        Assert.Equal(2L, await fx.AsAppAsync(orgA, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE id = ANY(@i)", ("i", aIds))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE id = ANY(@i)", ("i", aIds))));

        // the new default keeps catching rows of months with no partition, and the guards hold there too
        var later = await PlantAsync(orgA, Mid(2093, 6, 15));
        Assert.Equal("audit.audit_event_default", (await WhereAsync([later.Id]))[later.Id]);
        Assert.Equal("WW001", await OutcomeAsync(DbRole.Owner, orgA, "UPDATE audit.audit_event SET reason = 'tampered' WHERE id = @i", ("i", later.Id)));
        Assert.Equal("WW001", await OutcomeAsync(DbRole.Owner, orgA, "DELETE FROM audit.audit_event_default WHERE id = @i", ("i", later.Id)));
        Assert.Equal(0L, await fx.AsAppAsync(orgB, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM audit.audit_event WHERE id = @i", ("i", later.Id))));
        var check = await fx.RunAsync(orgA, sp => sp.GetRequiredService<IAuditChain>().VerifyAsync());
        Assert.True(check.Result == "intact", $"the chain verifies: {check.Result} at {check.BreakSeq}: {check.Detail}");
    }

    [Fact] // FX17-20 / F1912 (red first): two contiguous months in the default are moved as one range; rows unchanged; the new partition has the reference guard image
    public async Task FX17_20_GivenDefaultHoldsContiguousRange_WhenApplied_ThenRangeMovedWithGuards()
    {
        var org = await OrgAsync("rg");
        var ids = new[] { (await PlantAsync(org, Mid(2097, 1, 20))).Id, (await PlantAsync(org, Mid(2097, 2, 10))).Id };
        var image = await ImageAsync(ids);

        var r = await RunAsync(fx, apply: true);

        Assert.True(r.Applied, $"applied (refusal {r.RefusalCode})");
        Assert.Equal(new[] { "2097-01", "2097-02" }, r.Months.Select(Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(0L, r.DefaultRowsAfter);
        Assert.Equal(image, await ImageAsync(ids));
        var where = (await WhereAsync(ids)).Values.Distinct().ToList();
        var part = Assert.Single(where);
        Assert.NotEqual("audit.audit_event_default", part);
        Assert.Equal(await GuardsAsync(await ReferencePartitionAsync()), await GuardsAsync(part["audit.".Length..]));
        Assert.Equal("23514", await ForgedInsertAsync(org, Mid(2097, 2, 25)));
    }

    [Fact] // FX17-20 / F1912 (red first): rows of two months with a gap between them: refused non_contiguous_months, nothing changed
    public async Task FX17_20_GivenNonContiguousMonths_WhenApplied_ThenRefusedAndNothingChanged()
    {
        var org = await OrgAsync("nc");
        var ids = new[] { (await PlantAsync(org, Mid(2094, 1))).Id, (await PlantAsync(org, Mid(2094, 3))).Id };
        var image = await ImageAsync(ids);
        var oid = await DefaultOidAsync();
        var total = await TotalAsync();

        var r = await RunAsync(fx, apply: true);

        Assert.False(r.Applied);
        Assert.Equal("non_contiguous_months", r.RefusalCode);
        Assert.Equal(oid, await DefaultOidAsync());
        Assert.All((await WhereAsync(ids)).Values, w => Assert.Equal("audit.audit_event_default", w));
        Assert.Equal(0L, await PartitionsLikeAsync("audit_event_2094"));
        Assert.Equal(image, await ImageAsync(ids));
        Assert.Equal(total, await TotalAsync());
    }

    [Fact] // FX17-20 / F1912 (red first): a partition already exists inside the month to attach (set-up: an odd-bounded partition 2095-01-10..20 made as ww_owner after the rows): refused partition_exists_in_range, nothing changed
    public async Task FX17_20_GivenPartitionInsideTheRange_WhenApplied_ThenRefusedAndNothingChanged()
    {
        var org = await OrgAsync("px");
        var ids = new[] { (await PlantAsync(org, Mid(2095, 1, 5))).Id, (await PlantAsync(org, Mid(2095, 1, 25))).Id };
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL ROLE ww_owner");
            await Sql.ExecAsync(super, "CREATE TABLE audit.audit_event_qa_r17_mid PARTITION OF audit.audit_event FOR VALUES FROM ('2095-01-10 00:00:00+00') TO ('2095-01-20 00:00:00+00')");
            await Sql.ExecAsync(super, "SELECT audit.secure_partition('audit_event_qa_r17_mid')");
            await tx.CommitAsync();
        }

        var image = await ImageAsync(ids);
        var oid = await DefaultOidAsync();

        var r = await RunAsync(fx, apply: true);

        Assert.False(r.Applied);
        Assert.Equal("partition_exists_in_range", r.RefusalCode);
        Assert.Equal(oid, await DefaultOidAsync());
        Assert.All((await WhereAsync(ids)).Values, w => Assert.Equal("audit.audit_event_default", w));
        Assert.Equal(0L, await PartitionsLikeAsync("audit_event_2095"));
        Assert.Equal(image, await ImageAsync(ids));
    }

    [Fact] // FX17-20 / F1912 (red first): rows in 2096-01 and 2096-03 with a monthly partition for 2096-02 already there: refused (partition_exists_in_range or non_contiguous_months), nothing changed
    public async Task FX17_20_GivenPartitionBetweenTwoMonths_WhenApplied_ThenRefusedAndNothingChanged()
    {
        var org = await OrgAsync("pb");
        var ids = new[] { (await PlantAsync(org, Mid(2096, 1))).Id, (await PlantAsync(org, Mid(2096, 3))).Id };
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL ROLE ww_owner");
            await Sql.ExecAsync(super, "CREATE TABLE audit.audit_event_2096_02 PARTITION OF audit.audit_event FOR VALUES FROM ('2096-02-01 00:00:00+00') TO ('2096-03-01 00:00:00+00')");
            await Sql.ExecAsync(super, "SELECT audit.secure_partition('audit_event_2096_02')");
            await tx.CommitAsync();
        }

        var oid = await DefaultOidAsync();
        var r = await RunAsync(fx, apply: true);

        Assert.False(r.Applied);
        Assert.Contains(r.RefusalCode, new[] { "partition_exists_in_range", "non_contiguous_months" });
        Assert.Equal(oid, await DefaultOidAsync());
        Assert.All((await WhereAsync(ids)).Values, w => Assert.Equal("audit.audit_event_default", w));
        Assert.Equal(1L, await PartitionsLikeAsync("audit_event_2096"));
    }

    [Fact] // FX17-20 / F1912 (red first): the default is empty: refused nothing_to_move, dry run and apply alike, nothing changed
    public async Task FX17_20_GivenEmptyDefault_WhenRun_ThenNothingToMove()
    {
        var oid = await DefaultOidAsync();
        var dry = await RunAsync(fx, apply: false);
        var applied = await RunAsync(fx, apply: true);

        foreach (var r in new[] { dry, applied })
        {
            Assert.False(r.Applied);
            Assert.Equal("nothing_to_move", r.RefusalCode);
            Assert.Equal(0L, r.DefaultRowsBefore);
            Assert.Empty(r.Months);
        }

        Assert.Equal(oid, await DefaultOidAsync());
    }
}
