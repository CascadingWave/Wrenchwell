using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
// R17QA-GREEN-ONLY-BEGIN
using Wrenchwell.Data.Setup;
// R17QA-GREEN-ONLY-END
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R2, FX17-20 (M293; rulings F1906, F1912) (QA, red first against 2fcf0ee9): after the former default partition is attached as ONE
/// range partition for two contiguous months (named after the first month, as Wrenchwell.Data.Setup.AuditDefaultRepartition does), calling
/// audit.ensure_partitions(n) as ww_owner with n reaching past that range does not fail with the overlap error (42P17), creates no partition
/// named after the covered second month, and still creates the month after the range. At 2fcf0ee9 the M282 function tries to create the
/// second month and raises 42P17, so every later upgrade would fail.
/// The months: the first two consecutive months after the current UTC month for which no partition of audit.audit_event exists by name or
/// covers any instant of them (plus the month after them, which ensure_partitions must create), so n stays small (never 2098: ~858 months).
/// Two ways the range is made: by hand as the product's command does it (rows planted in the default, the default DETACHED, renamed, ATTACHED
/// for the two months, a new secured default) and by AuditDefaultRepartition.RunAsync(db, apply: true) itself.
/// Isolation (same pattern and collection as Run17RoundR2AuditRepartitionTests, superuser set-up only): before each test the existing default
/// is parked as audit.audit_event_default_r17park and a fresh secured default is made, so only this test's rows are moved. After each test every
/// partition of audit.audit_event that did not exist before the test (the range and what ensure_partitions made) is detached and dropped with
/// the synthetic rows the test planted in it (a throwaway organization of this test), then the default is restored exactly as the
/// repartition tests restore it: one secured default.
/// </summary>
[Collection(Run17AuditRepartitionCollection.Name)]
public sealed class Run17RoundR2EnsurePartitionsTests(TestDatabase fx) : IAsyncLifetime
{
    private const string Park = "audit_event_default_r17park";

    private List<string> before = [];

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private static string Hex(int n) => Convert.ToHexString(Guid.NewGuid().ToByteArray())[..n].ToLowerInvariant();

    private static string Name(DateTime month) => "audit_event_" + month.ToString("yyyy_MM", System.Globalization.CultureInfo.InvariantCulture);

    private static string Bound(DateTime month) => month.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + " 00:00:00+00";

    // ------------------------------------------------------------------------------------------- isolation of the default partition

    public async ValueTask InitializeAsync()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.True(await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = @p", ("p", Park)) == 0,
            "a parked default from an earlier test is still there (a previous clean-up failed)");
        await using (var tx = await super.BeginTransactionAsync())
        {
            await Sql.ExecAsync(super, "SET LOCAL ROLE ww_owner");
            await Sql.ExecAsync(super, "ALTER TABLE audit.audit_event DETACH PARTITION audit.audit_event_default");
            await Sql.ExecAsync(super, $"ALTER TABLE audit.audit_event_default RENAME TO {Park}");
            await Sql.ExecAsync(super, "CREATE TABLE audit.audit_event_default PARTITION OF audit.audit_event DEFAULT");
            await Sql.ExecAsync(super, "SELECT audit.secure_partition('audit_event_default')");
            await tx.CommitAsync();
        }

        before = await PartitionsAsync(super);
    }

    public async ValueTask DisposeAsync()
    {
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");

            // only what this test made: partitions that were not there before it (the range and the months ensure_partitions created)
            foreach (var made in (await PartitionsAsync(super)).Except(before, StringComparer.Ordinal))
            {
                await Sql.ExecAsync(super, $"ALTER TABLE audit.audit_event DETACH PARTITION audit.\"{made}\"");
                await Sql.ExecAsync(super, $"DROP TABLE audit.\"{made}\"");
            }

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
        Assert.Equal("true|true|2", (await Sql.RowsAsync(check, """
            SELECT c.relrowsecurity, c.relforcerowsecurity, (SELECT count(*) FROM pg_policies p WHERE p.schemaname = 'audit' AND p.tablename = c.relname)
            FROM pg_class c WHERE c.oid = 'audit.audit_event_default'::regclass
            """)).Single().ToLowerInvariant());
        Assert.Equal(before.Order(StringComparer.Ordinal).ToList(), (await PartitionsAsync(check)).Order(StringComparer.Ordinal).ToList());
    }

    private static async Task<string?> DefaultPartitionAsync(NpgsqlConnection conn)
    {
        var rows = await Sql.RowsAsync(conn, """
            SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
            WHERE i.inhparent = 'audit.audit_event'::regclass AND pg_get_expr(c.relpartbound, c.oid) = 'DEFAULT'
            """);
        return rows.SingleOrDefault();
    }

    private static Task<List<string>> PartitionsAsync(NpgsqlConnection conn) => Sql.RowsAsync(conn, """
        SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
        WHERE i.inhparent = 'audit.audit_event'::regclass AND pg_get_expr(c.relpartbound, c.oid) <> 'DEFAULT'
        """);

    // ------------------------------------------------------------------------------------------- set-up and reads

    /// <summary>
    /// The current UTC month (database clock) and the first month m after it such that m, m+1 and m+2 have no partition by name and no
    /// partition's bounds overlap [m, m+3) (searched up to 36 months ahead).
    /// </summary>
    private async Task<(DateTime Current, DateTime First)> FreeMonthsAsync()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var current = DateTime.SpecifyKind(await Sql.ScalarAsync<DateTime>(super, "SELECT date_trunc('month', now() AT TIME ZONE 'UTC')"), DateTimeKind.Unspecified);
        for (var i = 1; i <= 36; i++)
        {
            var m = current.AddMonths(i);
            var names = new[] { Name(m), Name(m.AddMonths(1)), Name(m.AddMonths(2)) };
            var named = await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = ANY(@n)", ("n", names));
            var overlapping = await Sql.ScalarAsync<long>(super, """
                SELECT count(*) FROM (
                  SELECT regexp_match(pg_get_expr(c.relpartbound, c.oid), 'FROM \(''([^'']+)''\) TO \(''([^'']+)''\)') AS b
                  FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid WHERE i.inhparent = 'audit.audit_event'::regclass) x
                WHERE x.b IS NOT NULL AND (x.b[1])::timestamptz < @to::timestamptz AND (x.b[2])::timestamptz > @from::timestamptz
                """, ("from", Bound(m)), ("to", Bound(m.AddMonths(3))));
            if (named == 0 && overlapping == 0) return (current, m);
        }

        throw new InvalidOperationException("no three consecutive free months within 36 months of the current month");
    }

    /// <summary>One audit row of <paramref name="org"/> dated <paramref name="at"/>, written through the real writer (chain intact).</summary>
    private async Task PlantAsync(Guid org, DateTimeOffset at) =>
        await fx.RunAsync(org, sp =>
            new AuditWriter(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<IActorContext>(), new FixedClock(at))
                .WriteAsync(new AuditEntry("qa.ensure_partitions_probe", "qa_probe", Ids.New())));

    private async Task PlantTwoMonthsAsync(DateTime first)
    {
        var org = await fx.CreateOrganizationAsync("r17ep" + Hex(6), "QA ensure partitions " + Hex(6));
        await PlantAsync(org, new DateTimeOffset(first.AddDays(9).AddHours(12), TimeSpan.Zero));
        await PlantAsync(org, new DateTimeOffset(first.AddMonths(1).AddDays(14).AddHours(12), TimeSpan.Zero));
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal(2L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM audit.audit_event_default WHERE org_id = @o", ("o", org)));
    }

    /// <summary>The range made by hand exactly as the operator command makes it: DETACH the default, rename it after the first month, ATTACH it for the two months, a new secured default.</summary>
    private async Task AttachRangeByHandAsync(DateTime first)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "SET LOCAL ROLE ww_owner");
        await Sql.ExecAsync(super, "ALTER TABLE audit.audit_event DETACH PARTITION audit.audit_event_default");
        await Sql.ExecAsync(super, $"ALTER TABLE audit.audit_event_default RENAME TO {Name(first)}");
        await Sql.ExecAsync(super, $"ALTER TABLE audit.audit_event ATTACH PARTITION audit.{Name(first)} FOR VALUES FROM ('{Bound(first)}') TO ('{Bound(first.AddMonths(2))}')");
        await Sql.ExecAsync(super, "CREATE TABLE audit.audit_event_default PARTITION OF audit.audit_event DEFAULT");
        await Sql.ExecAsync(super, "SELECT audit.secure_partition('audit_event_default')");
        await tx.CommitAsync();
    }

    /// <summary>SELECT audit.ensure_partitions(n) as ww_owner, committed when it succeeds; the SQLSTATE raised, or "ok".</summary>
    private async Task<string> EnsureAsync(int monthsAhead)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        try
        {
            await Sql.ExecAsync(super, "SET LOCAL ROLE ww_owner");
            await Sql.ExecAsync(super, "SELECT audit.ensure_partitions(@n)", ("n", monthsAhead));
            await tx.CommitAsync();
            return "ok";
        }
        catch (PostgresException ex)
        {
            try { await tx.RollbackAsync(); } catch (NpgsqlException) { /* already aborted */ }
            return ex.SqlState + " " + ex.MessageText;
        }
    }

    private async Task<long> NamedAsync(string name)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = @p", ("p", name));
    }

    private async Task<string> BoundsOfAsync(string name)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(super, "SET TIME ZONE 'UTC'");
        return await Sql.ScalarAsync<string>(super, "SELECT pg_get_expr(relpartbound, oid) FROM pg_class WHERE oid = @t::regclass", ("t", "audit." + name));
    }

    private static int MonthsBetween(DateTime from, DateTime to) => (to.Year - from.Year) * 12 + to.Month - from.Month;

    private async Task AssertEnsureSkipsTheCoveredMonthAsync(DateTime current, DateTime first)
    {
        var second = first.AddMonths(1);
        var third = first.AddMonths(2);
        Assert.Contains(Bound(first)[..10], await BoundsOfAsync(Name(first)), StringComparison.Ordinal);
        Assert.Contains(Bound(third)[..10], await BoundsOfAsync(Name(first)), StringComparison.Ordinal);

        var outcome = await EnsureAsync(MonthsBetween(current, third));

        Assert.True(outcome == "ok", $"audit.ensure_partitions over a range partition must not fail (42P17 is the overlap error): {outcome}");
        Assert.Equal(0L, await NamedAsync(Name(second)));
        Assert.Equal(1L, await NamedAsync(Name(third)));
        Assert.Contains($"FROM ('{Bound(third)[..10]}", await BoundsOfAsync(Name(third)), StringComparison.Ordinal);

        // a second call is idempotent and still does not fail
        Assert.Equal("ok", await EnsureAsync(MonthsBetween(current, third)));
    }

    // ------------------------------------------------------------------------------------------- tests

    [Fact] // FX17-20 / M293 (red first at 2fcf0ee9: 42P17 from the M282 function): a range partition made by hand for two months; ensure_partitions skips the covered second month and creates the third
    public async Task FX17_20_M293_GivenRangePartitionMadeByHand_WhenEnsurePartitions_ThenCoveredMonthSkippedAndNoOverlapError()
    {
        var (current, first) = await FreeMonthsAsync();
        await PlantTwoMonthsAsync(first);
        await AttachRangeByHandAsync(first);

        await AssertEnsureSkipsTheCoveredMonthAsync(current, first);
    }

    // R17QA-GREEN-ONLY-BEGIN
    [Fact] // FX17-20 / M293: the range made by the operator command AuditDefaultRepartition.RunAsync(apply: true); ensure_partitions skips the covered month and creates the next
    public async Task FX17_20_M293_GivenRangeAttachedByRepartitionCommand_WhenEnsurePartitions_ThenCoveredMonthSkippedAndNoOverlapError()
    {
        var (current, first) = await FreeMonthsAsync();
        await PlantTwoMonthsAsync(first);

        var r = await AuditDefaultRepartition.RunAsync(fx.Db, apply: true);
        Assert.True(r.Applied, $"applied (refusal {r.RefusalCode})");
        Assert.Equal(2, r.Months.Count());
        Assert.Equal(1L, await NamedAsync(Name(first)));

        await AssertEnsureSkipsTheCoveredMonthAsync(current, first);
    }
    // R17QA-GREEN-ONLY-END
}
