using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-14 (Run 15 final review C7; ruling RS-R16-14; spec R4 section 4; extends the Audit/AuditPartitionMaintenanceTests fixture): a
/// month whose audit rows already sit in audit.audit_event_default is skipped by audit.ensure_partitions (M282, frozen) with a database WARNING
/// only; the operator must see it where they look. QA contract (names the Developer builds to; found by NAME so the project compiles first):
/// P1. DatabaseSetup.EnsureAuditPartitionsAsync(DatabaseOptions, int monthsAhead, CancellationToken) returns a result object (today an int) with
///     Created (int) and DefaultMonths (a list of items with Month "yyyy-MM" and Rows, a long or int): every month of audit.audit_event_default
///     with its row count, all organizations, read on the owner connection after the ensure call, ordered by month.
/// P2. The result has WarningLines() (IEnumerable&lt;string&gt;): one line per default month, exactly
///     "partitions WARNING: audit_event_default holds {Rows} rows of {Month} (partition skipped; rows stay, append-only)"; none when there is
///     none. The Tools commands migrate and partitions print them after "partitions ok: {Created} created" (structural, Run16RoundR4Tests).
/// P3. InstallSelfChecksR3 appends the check audit_partitions (tenant scope, RLS): outcome warn with the detail
///     "{N} audit rows of {Month} are in the default partition (the month's partition was skipped)" per month of the organization's rows in the
///     default partition, pass otherwise; never fail (the roll-up is warn at most because of it).
/// Rows are never moved, updated or deleted (append-only; the F1704 follow-on stays open). The shared test database already holds default rows
/// of other tests (pinned 2027 clocks past the horizon), so the command case compares the whole list with the database's own grouping, and the
/// organization case writes its rows in a month no other organization of the test reads (UTC month + 8, past every horizon used here).
/// Red first: AC1 (no DefaultMonths, no lines) and AC2 (no audit_partitions check). AC3 is the "nothing to say" side of both; AC4 the rows stay.
/// </summary>
public sealed class Run16RoundR4AuditPartitionSurfaceTests(TestDatabase fx)
{
    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private const string Check = "audit_partitions";

    private static string Month(DateTime m) => m.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private async Task<DateTime> UtcMonthPlusAsync(int months)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<DateTime>(super, $"SELECT (date_trunc('month', now() AT TIME ZONE 'UTC') + interval '{months} months')::timestamp");
    }

    private async Task<bool> PartitionExistsAsync(DateTime month)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var part = "audit_event_" + month.ToString("yyyy_MM", CultureInfo.InvariantCulture);
        return await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = @p", ("p", part)) > 0;
    }

    /// <summary>Writes <paramref name="count"/> audit rows of <paramref name="org"/> dated inside <paramref name="month"/> through the real writer (chain intact); they land in the default partition.</summary>
    private async Task<List<Guid>> DefaultRowsAsync(Guid org, DateTime month, int count)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var at = new DateTimeOffset(DateTime.SpecifyKind(month, DateTimeKind.Utc).AddDays(10 + i).AddHours(12));
            var written = await fx.RunAsync(org, sp =>
                new AuditWriter(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<IActorContext>(), new FixedClock(at))
                    .WriteAsync(new AuditEntry("qa.partition_probe", "qa_probe", Ids.New())));
            ids.Add(written.Id);
        }

        await using var super = await fx.OpenAsync(DbRole.Super);
        foreach (var id in ids)
        {
            var where = await Sql.ScalarAsync<string>(super, "SELECT tableoid::regclass::text FROM audit.audit_event WHERE org_id = @o AND id = @i", ("o", org), ("i", id));
            Assert.Equal("audit.audit_event_default", where); // premise: the month has no partition
        }

        return ids;
    }

    /// <summary>"yyyy-MM|rows" of every month of the default partition (all organizations), ordered by month.</summary>
    private async Task<List<string>> DefaultMonthsInDatabaseAsync()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.RowsAsync(super, """
            SELECT to_char(date_trunc('month', occurred_at AT TIME ZONE 'UTC'), 'YYYY-MM'), count(*) FROM audit.audit_event_default GROUP BY 1 ORDER BY 1
            """);
    }

    private async Task<long> DefaultRowsOfAsync(Guid org, DateTime month)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, """
            SELECT count(*) FROM audit.audit_event_default WHERE org_id = @o AND to_char(date_trunc('month', occurred_at AT TIME ZONE 'UTC'), 'YYYY-MM') = @m
            """, ("o", org), ("m", Month(month)));
    }

    /// <summary>"tableoid|seq|row_hash" of the given rows (the append-only proof).</summary>
    private async Task<List<string>> RowStateAsync(Guid org, IReadOnlyCollection<Guid> ids)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.RowsAsync(super, """
            SELECT tableoid::regclass::text, seq, encode(row_hash, 'hex') FROM audit.audit_event WHERE org_id = @o AND id = ANY(@i) ORDER BY seq
            """, ("o", org), ("i", ids.ToArray()));
    }

    // ------------------------------------------------------------------------------------------- the result object (P1, P2), by name

    private static object Prop(object o, string name)
    {
        var p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        Assert.True(p is not null, $"FX16-14 (P1): EnsureAuditPartitionsAsync returns an object with {name}; got {o.GetType().FullName} ({o})");
        return p!.GetValue(o)!;
    }

    private static List<string> DefaultMonthsOf(object result) =>
        [.. ((IEnumerable)Prop(result, "DefaultMonths")).Cast<object>().Select(m => $"{Prop(m, "Month")}|{Convert.ToInt64(Prop(m, "Rows"), CultureInfo.InvariantCulture)}")];

    private static List<string> WarningLinesOf(object result)
    {
        var m = result.GetType().GetMethod("WarningLines", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
        Assert.True(m is not null, $"FX16-14 (P2): the partition result has WarningLines(); got {result.GetType().FullName}");
        return [.. ((IEnumerable<string>)m!.Invoke(result, null)!)];
    }

    public static string WarningLine(string month, long rows) => $"partitions WARNING: audit_event_default holds {rows} rows of {month} (partition skipped; rows stay, append-only)";

    // ------------------------------------------------------------------------------------------- the self-check (P3)

    /// <summary>The R7 set-up (as Run15R3SelfCheckDocumentTests): a release record for the organization, so the manual self-check is allowed.</summary>
    private async Task ReleasedAsync(R9Calc.Ctx x)
    {
        var at = Now;
        await R7.ClockJobAsync(fx, x.Org, 0);
        await R7.WriteReleaseAsync("1.0.0", "2027-01-04", 1, R7.RealMigrationIds(3), "QA R16 R4");
        await R7.ReleaseJobAsync(x.Org);
        Now = at;
    }

    private static async Task<JsonObject> RunCheckAsync(ApiClient admin)
    {
        Now = Now.AddMinutes(2); // one manual run per minute
        return await R9Calc.OkAsync(await admin.PostAsync(R7.InstallCheckRun, new { }), "manual self-check");
    }

    private static JsonObject PartitionCheck(JsonObject result)
    {
        var hit = R7.Check(result, Check);
        Assert.True(hit is not null, $"FX16-14 (P3): the self-check carries {Check}: {result.ToJsonString()}");
        return hit!;
    }

    // ============================================================================ AC1 (red first)

    [Fact] // FX16-14-AC1 (red first): 2 rows of month M (UTC month + 6) in the default partition and a horizon reaching M: the ensure result lists M with its rows (the database's own count, >= 2) and exactly the default partition's months; one warning line per month in the stated words; the call never fails
    public async Task FX16_14_AC1_GivenDefaultRowsOfAMonth_WhenPartitionsRun_ThenMonthAndCountReported()
    {
        var month = await UtcMonthPlusAsync(6);
        Assert.False(await PartitionExistsAsync(month), $"precondition: the partition of {Month(month)} (UTC month + 6) does not exist yet");
        var org = await fx.CreateOrganizationAsync("fxr4p" + Hex(6), "QA R16 R4 partition month");
        await DefaultRowsAsync(org, month, 2);

        object result = await DatabaseSetup.EnsureAuditPartitionsAsync(fx.Db, 6);

        var expected = await DefaultMonthsInDatabaseAsync();
        var reported = DefaultMonthsOf(result);
        Assert.Equal(expected, reported);
        var mine = reported.SingleOrDefault(r => r.StartsWith(Month(month) + "|", StringComparison.Ordinal));
        Assert.True(mine is not null && long.Parse(mine.Split('|')[1], CultureInfo.InvariantCulture) >= 2, $"{Month(month)} is reported with at least the 2 rows: [{string.Join(", ", reported)}]");
        Assert.Equal(expected.Select(e => WarningLine(e.Split('|')[0], long.Parse(e.Split('|')[1], CultureInfo.InvariantCulture))).ToList(), WarningLinesOf(result));
        Assert.Contains(WarningLine(Month(month), long.Parse(mine!.Split('|')[1], CultureInfo.InvariantCulture)), WarningLinesOf(result));
        Assert.False(await PartitionExistsAsync(month), $"{Month(month)} stays skipped (M282 unchanged)");
        Assert.True(Convert.ToInt32(Prop(result, "Created"), CultureInfo.InvariantCulture) >= 0, "Created is a count");
    }

    // ============================================================================ AC2 (red first) and AC3 (pass side)

    [Fact] // FX16-14-AC2 (red first): Alpha has 2 audit rows of month M (UTC month + 8) in the default partition: Alpha's self-check carries audit_partitions warn naming "2 audit rows of M"; Bravo (no default rows) passes; the check never fails
    public async Task FX16_14_AC2_GivenAlphaDefaultRows_WhenSelfChecksRun_ThenAlphaWarnsAndBravoPasses()
    {
        var month = await UtcMonthPlusAsync(8);
        Assert.False(await PartitionExistsAsync(month), $"precondition: the partition of {Month(month)} (UTC month + 8) does not exist");
        Now = R3Sig.Day16(7);
        var a = await R15c.WorldAsync(fx, "r16r4-part-a", rrOn: false);
        await ReleasedAsync(a.X);
        Now = R3Sig.Day16(7);
        var b = await R15c.WorldAsync(fx, "r16r4-part-b", rrOn: false);
        await ReleasedAsync(b.X);
        await DefaultRowsAsync(a.X.Org, month, 2);
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            Assert.True(await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM audit.audit_event_default WHERE org_id = @o", ("o", b.X.Org)) == 0,
                "precondition: Bravo has no row in the default partition");
        }

        var alpha = await RunCheckAsync(a.X.AdminA);
        var check = PartitionCheck(alpha);
        Assert.Equal("warn", R7.S(check, "outcome"));
        var detail = R7.S(check, "detail") ?? string.Empty;
        Assert.Contains($"{await DefaultRowsOfAsync(a.X.Org, month)} audit rows of {Month(month)}", detail, StringComparison.Ordinal);
        Assert.Contains("default partition", detail, StringComparison.Ordinal);
        Assert.NotEqual("fail", R7.S(check, "outcome"));

        var bravo = await RunCheckAsync(b.X.AdminA);
        var bc = PartitionCheck(bravo);
        Assert.Equal("pass", R7.S(bc, "outcome"));
        Assert.DoesNotContain(Month(month), R7.S(bc, "detail") ?? string.Empty, StringComparison.Ordinal); // AC3 (pass side): nothing skipped, nothing named
    }

    [Fact] // FX16-14-AC3: a month with no row in the default partition (the current UTC month) never gets a warning line, and the result's lines name exactly the default months (nothing invented)
    public async Task FX16_14_AC3_GivenMonthWithoutDefaultRows_WhenPartitionsRun_ThenNoLineForIt()
    {
        var current = await UtcMonthPlusAsync(0);
        object result = await DatabaseSetup.EnsureAuditPartitionsAsync(fx.Db, 3);
        var lines = WarningLinesOf(result);
        var months = DefaultMonthsOf(result).Select(r => r.Split('|')[0]).ToList();
        Assert.Equal(months.Count, lines.Count);
        if (!months.Contains(Month(current))) Assert.DoesNotContain(lines, l => l.Contains(" rows of " + Month(current) + " ", StringComparison.Ordinal));
        Assert.All(DefaultMonthsOf(result), r => Assert.True(long.Parse(r.Split('|')[1], CultureInfo.InvariantCulture) > 0, $"a listed month has rows: {r}"));
    }

    // ============================================================================ AC4 (rows untouched)

    [Fact] // FX16-14-AC4: the command and the self-check run twice each: Alpha's two default rows keep their partition, sequence and row hash (never moved or rewritten), and the self-check's audit_chain still passes
    public async Task FX16_14_AC4_GivenDefaultRows_WhenRunTwice_ThenRowsUntouchedAndChainVerifies()
    {
        var month = await UtcMonthPlusAsync(8);
        Assert.False(await PartitionExistsAsync(month), $"precondition: the partition of {Month(month)} (UTC month + 8) does not exist");
        Now = R3Sig.Day16(7);
        var a = await R15c.WorldAsync(fx, "r16r4-part-4", rrOn: false);
        await ReleasedAsync(a.X);
        var ids = await DefaultRowsAsync(a.X.Org, month, 2);
        var before = await RowStateAsync(a.X.Org, ids);
        Assert.Equal(2, before.Count);

        for (var i = 0; i < 2; i++)
        {
            object result = await DatabaseSetup.EnsureAuditPartitionsAsync(fx.Db, 3);
            Assert.Contains(DefaultMonthsOf(result), r => r.StartsWith(Month(month) + "|", StringComparison.Ordinal));
            var run = await RunCheckAsync(a.X.AdminA);
            Assert.Equal("warn", R7.S(PartitionCheck(run), "outcome"));
            Assert.Equal("pass", R7.S(R7.Check(run, "audit_chain"), "outcome"));
        }

        Assert.Equal(before, await RowStateAsync(a.X.Org, ids));
        Assert.All(before, r => Assert.StartsWith("audit.audit_event_default|", r, StringComparison.Ordinal));
    }
}
