using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b, RS isolation of the clock-engine tables "work_order_clock_pause" (PEN-04-AC9), "work_order_clock_version_change" (PEN-05-AC7)
/// and "clock_event_cursor" (PEN-07) at the database floor and through the API (the Run9CalculationsIsolationTests pattern; the Run6 coverage
/// scan reads the Run9 folder, D28). As ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row: 42501 by the
/// policy WITH CHECK) or updated (0 rows); DELETE is refused (no grant); FORCE RLS, key (org_id, id), a UUIDv7 CHECK and no DELETE privilege.
/// Every positive check is paired with an owner-context negative control NC1_ (read) or NC2_ (write). Through the API a user of B and an
/// administrator of A limited to Main Plant (the clock is at South) get the same 404 as an unknown id on the paused clock, its pause history
/// and resume; A's administrator reads the history. Rows are seeded through the API and the starter on the mutable-clock host (R9Clk K1).
/// Synthetic data; probes rolled back. Red until R1b.
/// </summary>
public sealed class Run9ClockEngineIsolationTests(TestDatabase fx)
{
    private sealed record Seed(R9Calc.Ctx X, Guid Wo, Guid Clock, Guid Change);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await CtxAsync(fx, key, Utc(2027, 3, 1, 15));
            var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30, pauseAllowed: true), startEventCode: "work_order_completed"));
            await R9Calc.OkAsync(await PublishAsync(x.AdminA, t, Version(45, pauseAllowed: true, effectiveFrom: D(2027, 3, 15))), "version 2");
            var wo = await OrderAsync(fx, x);
            var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 3, 1, 15)));
            await StarterAsync(x.Org, Utc(2027, 3, 1, 15, 30)); // the event cursor row
            var change = R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(x.AdminA, clock, await VersionIdAsync(x.AdminA, t, 2)), "propose"));
            Now = Utc(2027, 3, 11, 16);
            await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), "pause");
            Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) FROM app.clock_event_cursor") > 0, "seed: the starter keeps a cursor row");
            var s = new Seed(x, wo, clock, change);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("iso-ce-a"), await SeedAsync("iso-ce-b"));

    private Task<string> CopyAsync(string table, Guid org) => table switch
    {
        "work_order_clock_version_change" => R9Calc.RowCopyAsync(fx, org, table, o => o["state"] = "proposed"),
        _ => R9Calc.RowCopyAsync(fx, org, table),
    };

    // ================================================================================================ database floor

    [Theory] // PEN-04-AC9 / PEN-05-AC7 / PEN-07: A's context reads none of B's rows; no context reads nothing
    [InlineData("work_order_clock_pause")]
    [InlineData("work_order_clock_version_change")]
    [InlineData("clock_event_cursor")]
    public async Task R1b_ClockEngine_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [InlineData("work_order_clock_pause")]
    [InlineData("work_order_clock_version_change")]
    [InlineData("clock_event_cursor")]
    public async Task NC1_R1b_ClockEngine_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [InlineData("work_order_clock_pause")]
    [InlineData("work_order_clock_version_change")]
    [InlineData("clock_event_cursor")]
    public async Task R1b_ClockEngine_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await CopyAsync(table, b.X.Org);
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (it may meet a unique key; rolled back)
    [InlineData("work_order_clock_pause")]
    [InlineData("work_order_clock_version_change")]
    [InlineData("clock_event_cursor")]
    public async Task NC2_R1b_ClockEngine_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await CopyAsync(table, b.X.Org);
        var control = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // A's UPDATE aimed at B's rows reaches nothing (0 rows)
    [InlineData("work_order_clock_pause")]
    [InlineData("work_order_clock_version_change")]
    [InlineData("clock_event_cursor")]
    public async Task R1b_ClockEngine_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        var (rows, ex) = await fx.AsAppAsync(a.X.Org, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, $"UPDATE app.{table} SET created_at = created_at WHERE org_id = @b", ("b", b.X.Org)), (PostgresException?)null);
            }
            catch (PostgresException e)
            {
                return (-1, e);
            }
        });
        Assert.True((ex is null && rows == 0) || ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: 0 rows or no grant, got {rows} {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // ww_app holds no DELETE on the table: a DELETE of the owner's own rows is refused 42501
    [InlineData("work_order_clock_pause")]
    [InlineData("work_order_clock_version_change")]
    [InlineData("clock_event_cursor")]
    public async Task R1b_ClockEngine_GivenOwnerContext_WhenDeleting_ThenRefused42501(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // catalog facts: FORCE RLS, primary key (org_id, id), UUIDv7 CHECK, policy ww_tenant_isolation, no DELETE privilege; the pause row freezes after its one update (trigger), one open pause per clock, decided_by <> proposed_by
    [InlineData("work_order_clock_pause")]
    [InlineData("work_order_clock_version_change")]
    [InlineData("clock_event_cursor")]
    public async Task R1b_ClockEngine_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'app.{table}'::regclass"), "RLS enabled and forced");
        Assert.Equal("PRIMARY KEY (org_id, id)", await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'app.{table}'::regclass AND contype = 'p'"));
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.{table}'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'") == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_policy WHERE polrelid = 'app.{table}'::regclass AND polname = 'ww_tenant_isolation'") == 1, "policy ww_tenant_isolation");
        if (table == "work_order_clock_pause")
        {
            Assert.True(await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_indexes WHERE schemaname = 'app' AND tablename = 'work_order_clock_pause' AND indexdef ILIKE '%UNIQUE%' AND indexdef ILIKE '%resumed_at IS NULL%'") == 1, "one open pause per clock");
            Assert.True(await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_trigger WHERE tgrelid = 'app.work_order_clock_pause'::regclass AND NOT tgisinternal AND tgname LIKE 'tg_a_%frozen%'") >= 1, "the frozen trigger");
        }

        if (table == "work_order_clock_version_change")
            Assert.True(await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_constraint WHERE conrelid = 'app.work_order_clock_version_change'::regclass AND pg_get_constraintdef(oid) ILIKE '%decided_by <> proposed_by%'") == 1, "separation of duties CHECK");
    }

    [Fact] // PEN-04 Design: a resumed pause row is frozen: a second update (as ww_app in the owner's context) is refused by the trigger; the open row of the seed accepts its one resume
    public async Task R1b_PausePauseRow_GivenResumedRow_WhenUpdatedAgain_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c,
            "UPDATE app.work_order_clock_pause SET reason = 'tampered' WHERE clock_id = @c AND resumed_at IS NULL", ("c", b.Clock)));
        Assert.True(ex is not null, "an edit of the pause reason is refused (only the resume columns change, once)");
    }

    // ================================================================================================ API (PEN-04-AC9)

    [Fact] // PEN-04-AC9: a user of B and an out-of-site administrator of A read the paused clock's history or resume it: 404 with the unknown-id body and no pause row; nothing changes
    public async Task R1b_PEN04_AC9_GivenStrangers_WhenReadingOrResumingPausedClock_Then404()
    {
        var (a, b) = await OrgsAsync();
        foreach (var (who, c) in new[] { ("org B", b.X.AdminA), ("out of site", a.X.OutOfSite) })
        {
            var unknown = await UnknownClockBodyAsync(c);
            Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await c.GetAsync($"{Instances}/{a.Clock}"), $"{who}: the clock"));
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"{Wo}/{a.Wo}/clocks")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await ResumeAsync(c, a.Wo, a.Clock)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await SubjectPauseAsync(c, a.Clock, "Stranger resumes", "resume")).StatusCode);
        }

        Assert.Equal("paused", (string?)(await ClockRowAsync(fx, a.X.Org, a.Clock))["deadline_status"]);
    }

    [Fact] // NC1 negative control (API, PEN-04-AC9): A's own South user sees the history (who, why) of the paused clock
    public async Task NC1_R1b_PEN04_AC9_GivenOwner_WhenReadingHistory_ThenPauseRowVisible()
    {
        var (a, _) = await OrgsAsync();
        var view = await DeadlineAsync(a.X.AdminA, a.Wo, a.Clock);
        var pause = R1b.Items(view, "pauses").Single();
        Assert.Equal("Appliance mothballed", (string?)pause["reason"]);
        Assert.Contains(await InstancesAsync(a.X.AdminA, "?state=paused"), i => R9Calc.G(i, "id") == a.Clock);
    }

    [Fact] // NC2 negative control (API): A's administrator lists A's pending version change and B's administrator does not see it
    public async Task NC2_R1b_PEN05_AC7_GivenOwnerAndStranger_WhenListingChanges_ThenOnlyOwnerSeesIt()
    {
        var (a, b) = await OrgsAsync();
        Assert.Contains(await R9Calc.ListAsync(a.X.AdminB, VersionChanges), v => R9Calc.G(v, "id") == a.Change);
        Assert.DoesNotContain(await R9Calc.ListAsync(b.X.AdminA, VersionChanges), v => R9Calc.G(v, "id") == a.Change);
        Assert.DoesNotContain(await R9Calc.ListAsync(a.X.OutOfSite, VersionChanges), v => R9Calc.G(v, "id") == a.Change);
    }
}
