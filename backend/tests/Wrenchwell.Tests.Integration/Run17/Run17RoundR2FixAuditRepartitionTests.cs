using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R2 fix round (orchestrator review, QA red first; tests only, grounded at c337c588): AuditDefaultRepartition (FX17-20, ruling F1912).
/// (1) LOCK FIRST: the command's transaction must take LOCK TABLE audit.audit_event IN ACCESS EXCLUSIVE MODE as its first statement, before it counts
///     and lists the default's months (else a row can be inserted into the default between the count and the DETACH). BEHAVIOURAL test: a separate
///     superuser transaction holds an UNCOMMITTED insert into the default (a copy of a planted row with a fresh id and seq, replica role, never
///     committed: rolled back at the end, so no chain is touched); an APPLY (a dry run until Gate 4 round 2, OR-2) must wait on that insert's ROW EXCLUSIVE lock (observed as the command's
///     backend, application_name wrenchwell-audit-repartition, waiting on a Lock in pg_stat_activity) and finish normally once it ends. Today the
///     dry run only reads (ACCESS SHARE does not conflict with ROW EXCLUSIVE), so it completes at once (red). Deterministic: the wait is observed in
///     the catalog, not inferred from a timer.
/// (2) CHAIN CHECK (security review, F1912): inside the transaction the command verifies the audit chain of each organization (the per-organization
///     recompute IAuditChain.VerifyAsync performs) and refuses with RefusalCode "chain_broken" (rollback, nothing changed) when it is not intact.
///     Set-up: a chain break planted in the default (superuser, replica role: the reject trigger off; the product never does this).
/// Isolation: the same park/restore of the default partition as Run17RoundR2AuditRepartitionTests (same collection, never parallel), with its own
/// park name. Months 2088 and 2089 are used by no other test's audit row.
/// NOTE for the Developer: other test classes leave organizations with deliberately broken chains in the shared test database; if the check covers
/// EVERY organization (not only those with rows in the default) the existing repartition tests would be refused chain_broken there.
/// </summary>
[Collection(Run17AuditRepartitionCollection.Name)]
public sealed class Run17RoundR2FixAuditRepartitionTests(TestDatabase fx) : IAsyncLifetime
{
    private const string Park = "audit_event_default_r17fixpark";
    private const string AppName = "wrenchwell-audit-repartition";

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private static string Hex(int n) => Convert.ToHexString(Guid.NewGuid().ToByteArray())[..n].ToLowerInvariant();

    private static DateTimeOffset Mid(int y, int m, int day = 15) => new(y, m, day, 12, 0, 0, TimeSpan.Zero);

    private static string Key(string month) => month.Replace('_', '-')[..7];

    // ------------------------------------------------------------------------------------------- isolation of the default partition (as Run17RoundR2AuditRepartitionTests)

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
            await tx.CommitAsync();
        }

        await using var check = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("audit_event_default", await DefaultPartitionAsync(check));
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

    private Task<Guid> OrgAsync(string key) => fx.CreateOrganizationAsync("r17rf" + key + Hex(6), "QA repartition fix " + key);

    private async Task<(Guid Id, long Seq)> PlantAsync(Guid org, DateTimeOffset at)
    {
        var written = await fx.RunAsync(org, sp =>
            new AuditWriter(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<IActorContext>(), new FixedClock(at))
                .WriteAsync(new AuditEntry("qa.repartition_probe", "qa_probe", Ids.New())));
        return (written.Id, written.Seq);
    }

    private async Task<Dictionary<Guid, string>> ImageAsync(IEnumerable<Guid> ids)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(super, "SET TIME ZONE 'UTC'");
        var rows = await Sql.RowsAsync(super, """
            SELECT id, org_id, seq, encode(prev_hash, 'hex'), encode(row_hash, 'hex'), to_char(occurred_at, 'YYYY-MM-DD"T"HH24:MI:SS.US'), action, entity_id, coalesce(reason, '')
            FROM audit.audit_event WHERE id = ANY(@i)
            """, ("i", ids.ToArray()));
        return rows.ToDictionary(r => Guid.Parse(r.Split('|')[0]), r => r);
    }

    private async Task<Dictionary<Guid, string>> WhereAsync(IEnumerable<Guid> ids)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var rows = await Sql.RowsAsync(super, "SELECT id, tableoid::regclass::text FROM audit.audit_event WHERE id = ANY(@i)", ("i", ids.ToArray()));
        return rows.ToDictionary(r => Guid.Parse(r.Split('|')[0]), r => r.Split('|')[1]);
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

    private async Task<long> CommandWaitingOnLockAsync()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super,
            "SELECT count(*) FROM pg_stat_activity WHERE application_name = @a AND wait_event_type = 'Lock'", ("a", AppName));
    }

    // ------------------------------------------------------------------------------------------- tests

    // Expected red (c337c588): the dry run never waits (its reads take ACCESS SHARE only), so it completes while the insert is still open and no
    // lock wait of the command is ever observed.
    // Run 17 Gate 4 round 2 (OR-2 ruling, DISCLOSED EDIT by QA): the dry run is now read-only (no lock), so the lock-first wait is asserted for an
    // APPLY (was apply:false, name ..._WhenDryRun_...). The wait assertions are unchanged; the end-state assertions follow the apply: Applied true
    // and the planted row moved to audit_event_2089_01 (was: Applied false and the row still in the default). Months and the count of 1 are as before.
    [Fact] // R2 fix / FX17-20 (lock first, rescoped to apply in Gate 4 round 2): an uncommitted insert into the default is open on another connection: an APPLY WAITS on it (the ACCESS EXCLUSIVE lock is taken before counting) and, once the insert ends, moves the default's one committed row normally
    public async Task FX17_20_GivenUncommittedInsertIntoDefault_WhenApplied_ThenCommandWaitsForItBeforeCounting()
    {
        var org = await OrgAsync("lk");
        var planted = await PlantAsync(org, Mid(2089, 1, 10));

        await using var holder = await fx.OpenAsync(DbRole.Super);
        var holderTx = await holder.BeginTransactionAsync();
        Task<AuditRepartitionResult>? run = null;
        var waited = false;
        try
        {
            await Sql.ExecAsync(holder, "SET LOCAL session_replication_role = replica");
            // an uncommitted INSERT into the default (a copy of the planted row under a fresh id and a seq far ahead; never committed)
            await Sql.ExecAsync(holder, """
                INSERT INTO audit.audit_event
                SELECT (jsonb_populate_record(e, jsonb_build_object('id', uuidv7(), 'seq', e.seq + 100000))).* FROM audit.audit_event e WHERE e.id = @i
                """, ("i", planted.Id));

            run = Task.Run(() => AuditDefaultRepartition.RunAsync(fx.Db, apply: true));
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline && !run.IsCompleted)
            {
                if (await CommandWaitingOnLockAsync() > 0)
                {
                    waited = true;
                    break;
                }

                await Task.Delay(100);
            }

            Assert.True(waited && !run.IsCompleted,
                $"the command must wait on the open insert before counting (waiting observed {waited}, completed {run.IsCompleted})");
        }
        finally
        {
            await holderTx.RollbackAsync();
            await holderTx.DisposeAsync();
        }

        var r = await run!.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(r.Applied, $"the apply completes once the insert ends (refusal {r.RefusalCode})");
        Assert.Null(r.RefusalCode);
        Assert.Equal(new[] { "2089-01" }, r.Months.Select(Key).ToArray());
        Assert.Equal(1L, r.DefaultRowsBefore); // the rolled-back insert never counted
        Assert.Equal(0L, r.DefaultRowsAfter);
        Assert.Equal("audit.audit_event_2089_01", (await WhereAsync([planted.Id]))[planted.Id]);
    }

    [Fact] // R2 fix / FX17-20 (control, green today): with no open insert the dry run completes without waiting and reports the month
    public async Task FX17_20_GivenNoOpenInsert_WhenDryRun_ThenCompletesAndReports()
    {
        var org = await OrgAsync("lc");
        await PlantAsync(org, Mid(2089, 2, 10));

        var r = await AuditDefaultRepartition.RunAsync(fx.Db, apply: false).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.False(r.Applied);
        Assert.Null(r.RefusalCode);
        Assert.Equal(new[] { "2089-02" }, r.Months.Select(Key).ToArray());
        Assert.Equal(1L, r.DefaultRowsBefore);
    }

    // Expected red (c337c588): the command does not verify the chain; it applies (Applied true, the rows moved to audit_event_2088_03).
    [Fact] // R2 fix / FX17-20 / F1912 (red first, RS tamper resistance): an organization's chain is broken in the default (a row's reason changed under the replica role): apply is refused chain_broken; the default relation, the rows (tampered content kept as found) and the partition list are unchanged
    public async Task FX17_20_GivenChainBreakInDefault_WhenApplied_ThenRefusedChainBrokenAndNothingChanged()
    {
        var org = await OrgAsync("cb");
        var a = await PlantAsync(org, Mid(2088, 3, 5));
        var b = await PlantAsync(org, Mid(2088, 3, 20));
        var other = await OrgAsync("ci");
        var c = await PlantAsync(other, Mid(2088, 3, 12)); // an intact organization's row in the same month
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            await Sql.ExecAsync(super, "UPDATE audit.audit_event_default SET reason = 'tampered (QA R17 fix)' WHERE id = @i", ("i", b.Id));
            await tx.CommitAsync();
        }

        var premise = await fx.RunAsync(org, sp => sp.GetRequiredService<IAuditChain>().VerifyAsync());
        Assert.True(premise.Result != "intact", $"premise: the planted break is found by the chain recompute ({premise.Result})");
        var ids = new[] { a.Id, b.Id, c.Id };
        var image = await ImageAsync(ids);
        var oid = await DefaultOidAsync();

        // F1930 (disclosed same-round adaptation): the chain verifier is passed as the Tools command passes it (IAuditChain.VerifyAsync per org)
        var r = await AuditDefaultRepartition.RunAsync(fx.Db, apply: true, default,
            async (o, _) => (await fx.RunAsync(o, sp => sp.GetRequiredService<IAuditChain>().VerifyAsync())).Result == "intact");

        Assert.False(r.Applied, "a broken chain must refuse the move");
        Assert.Equal("chain_broken", r.RefusalCode);
        Assert.Equal(oid, await DefaultOidAsync());
        Assert.All((await WhereAsync(ids)).Values, w => Assert.Equal("audit.audit_event_default", w));
        Assert.Equal(0L, await PartitionsLikeAsync("audit_event_2088"));
        Assert.Equal(image, await ImageAsync(ids));
    }
}
