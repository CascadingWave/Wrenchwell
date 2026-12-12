using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Audit;

/// <summary>
/// Run 15 R7 triage (QA, red first; F1704): audit partition maintenance must not break at a month boundary. audit.ensure_partitions
/// (M005) creates the monthly partitions up to now + months_ahead; an audit row whose occurred_at lies in a month without a partition
/// lands in audit_event_default (a pinned test clock, a server clock jump, or a maintenance lapse longer than the horizon in production).
/// Before the fix, creating that month later raised 23514 "updated partition constraint for default partition audit_event_default would
/// be violated by some row" and the whole call failed, so every later upgrade (Wrenchwell.Tools migrate runs it) and every test fixture
/// bootstrap failed from the first UTC day of the month the horizon reached (seen 2026-12-01, structural Run7RoundR4RegistrationTests).
/// Fix (M282): the month whose rows sit in the default partition is skipped (warning), the audit rows stay exactly where they are
/// (append-only: never moved, updated or deleted), and every other month is still created. Date-independent: the month is derived from
/// the database clock (current UTC month + 4, one past the fixture's horizon of 3).
/// </summary>
public sealed class AuditPartitionMaintenanceTests(TestDatabase fx)
{
    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private static string Hex(int n) => Convert.ToHexString(Guid.NewGuid().ToByteArray())[..n].ToLowerInvariant();

    [Fact] // F1704 (red first): a row in the default partition for a month past the horizon does not make the partition job fail
    public async Task Partition_GivenDefaultHoldsRowOfUncreatedMonth_WhenEnsurePartitionsReachesThatMonth_ThenNoErrorAndRowKept()
    {
        DateTime month;
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            month = await Sql.ScalarAsync<DateTime>(super, "SELECT (date_trunc('month', now() AT TIME ZONE 'UTC') + interval '4 months')::timestamp");
        }

        var part = "audit_event_" + month.ToString("yyyy_MM", System.Globalization.CultureInfo.InvariantCulture);
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            var exists = await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = @p", ("p", part));
            Assert.True(exists == 0, $"precondition: {part} (UTC month + 4) is past the fixture horizon of 3 months and does not exist yet");
        }

        // Given: an audit row dated inside that month (written through the real writer, chain intact) lands in the default partition
        var orgId = await fx.CreateOrganizationAsync("fxpart" + Hex(6), "QA partition month");
        var at = new DateTimeOffset(DateTime.SpecifyKind(month, DateTimeKind.Utc).AddDays(14).AddHours(12));
        var written = await fx.RunAsync(orgId, sp =>
            new AuditWriter(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<IActorContext>(), new FixedClock(at))
                .WriteAsync(new AuditEntry("qa.partition_probe", "qa_probe", Ids.New())));
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            var where = await Sql.ScalarAsync<string>(super, "SELECT tableoid::regclass::text FROM audit.audit_event WHERE org_id = @o AND id = @i", ("o", orgId), ("i", written.Id));
            Assert.Equal("audit.audit_event_default", where);
        }

        // When: the partition job runs with a horizon that reaches that month (before M282: 23514 and the call fails)
        var ex = await Record.ExceptionAsync(() => DatabaseSetup.EnsureAuditPartitionsAsync(fx.Db, 4));
        Assert.True(ex is null, $"the partition job must not fail on a month whose rows sit in the default partition: {ex?.Message}");

        // Then: the row is untouched and still in the default partition (never moved or deleted); the month is skipped, not half-made
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            var row = await Sql.RowsAsync(super, "SELECT tableoid::regclass::text, seq, encode(row_hash, 'hex') FROM audit.audit_event WHERE org_id = @o AND id = @i", ("o", orgId), ("i", written.Id));
            Assert.Single(row);
            Assert.StartsWith("audit.audit_event_default|" + written.Seq + "|", row[0], StringComparison.Ordinal);
            var exists = await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = @p", ("p", part));
            Assert.True(exists == 0, $"{part} is skipped while the default partition holds its rows");
        }

        // and a second run is still clean (the job stays runnable on every later upgrade)
        Assert.Null(await Record.ExceptionAsync(() => DatabaseSetup.EnsureAuditPartitionsAsync(fx.Db, 4)));
    }
}
