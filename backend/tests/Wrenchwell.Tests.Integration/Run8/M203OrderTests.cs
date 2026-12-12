using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Migrations;
using Wrenchwell.Data.Setup;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// K8-43 (R8-15): the push migration keeps the number M203 although M204 landed on run databases first. A database whose
/// history already holds M204 but not M203 must take M203 on the next migrate with no history-order failure. Proven on a
/// SCRATCH database (run name + "_m203order_test", dropped at the end; never the run database or the suite database):
/// migrate to M202, apply M204 and record it in the history exactly as a run database that migrated before M203 existed,
/// then migrate normally. Authored by the Database Engineer in R4a; NOT RUN in R4a (shared Postgres on 5435 held by
/// another run). The R5 fresh-chain test (MR8-29) proves the M200..M204 order from empty.
/// </summary>
public sealed class M203OrderTests(TestDatabase fx)
{
    private const string M202 = "20261201000202_M202_OfflineDocumentMarks";
    private const string M203 = "20261201000203_M203_PushChannel";
    private const string M204 = "20261201000204_M204_OfflineSignatureMethod";

    [Fact]
    public async Task K843_GivenDatabaseAtM204WithoutM203_WhenMigrated_ThenM203AppliesWithoutHistoryOrderFailure()
    {
        _ = fx.Db; // the assembly fixture resolved and validated the run/test names
        var db = TestEnvironment.Configuration().GetSection(DatabaseOptions.Section).Get<DatabaseOptions>()!;
        var name = TestEnvironment.RunDatabaseName + "_m203order" + TestEnvironment.TestSuffix;
        TestEnvironment.AssertDisposableTestDatabase(TestEnvironment.RunDatabaseName, name);
        db.Name = name;
        await DropAsync(db, name);
        List<string> expectedPending = [];
        try
        {
            await DatabaseSetup.BootstrapAsync(db, createDatabase: true);
            await using (var ctx = DatabaseSetup.CreateMigrationContext(db))
            {
                await ctx.GetService<IMigrator>().MigrateAsync(M202);

                // the state of a run database that migrated M204 before M203 existed: M204's SQL applied and recorded
                foreach (var (_, sql) in MigrationSql.ForGroup("M204")) await ctx.Database.ExecuteSqlRawAsync(sql);
                var history = ctx.GetService<IHistoryRepository>();
                await ctx.Database.ExecuteSqlRawAsync(history.GetInsertScript(new HistoryRow(M204, ProductInfo.GetVersion())));

                var applied = (await ctx.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(M204, applied); // detector control: the simulated state is real
                Assert.DoesNotContain(M203, applied);
                // K8-126 (disclosed): M205..M209 landed after this test was written, so they are pending too; the claim is unchanged -
                // M203 is pending although M204 is applied, and every other pending one is newer than M204.
                // Was: Assert.Equal([M203], (await ctx.Database.GetPendingMigrationsAsync()).ToList());
                expectedPending = [M203, .. ctx.Database.GetMigrations().Where(m => string.CompareOrdinal(m, M204) > 0)];
                Assert.Equal(expectedPending, (await ctx.Database.GetPendingMigrationsAsync()).ToList());
            }

            // the ordinary migrate step (what the host and the suite run): applies M203 with no history-order error
            var pending = await DatabaseSetup.MigrateAsync(db);
            Assert.Equal(expectedPending, pending); // K8-126 (disclosed): Was: Assert.Equal([M203], pending);

            await using (var ctx = DatabaseSetup.CreateMigrationContext(db))
            {
                Assert.Empty(await ctx.Database.GetPendingMigrationsAsync());
            }

            await using var conn = new NpgsqlConnection(db.SuperConnectionString(name, "wrenchwell-tests-m203order") + ";Pooling=false");
            await conn.OpenAsync();
            Assert.Equal(1L, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM pg_class WHERE oid = to_regclass('app.push_registration')"));
            Assert.Equal(1L, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM pg_class WHERE oid = to_regclass('app.push_provider_setting')"));
            Assert.Contains("'push'", await Sql.ScalarAsync<string>(conn,
                "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'outbox_message_channel_check'"), StringComparison.Ordinal);
            // M204's own constraint is intact after M203 ran second
            Assert.Equal(1L, await Sql.ScalarAsync<long>(conn, "SELECT count(*) FROM pg_constraint WHERE conname = 'ck_signature_offline_method'"));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await DropAsync(db, name);
        }
    }

    private static async Task DropAsync(DatabaseOptions db, string name)
    {
        await using var conn = new NpgsqlConnection(db.SuperConnectionString("postgres", "wrenchwell-tests-m203order") + ";Pooling=false");
        await conn.OpenAsync();
        // name validated above (lower-case identifier characters, run name prefix, _test suffix)
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
