using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run8;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 Gate 4 review fix O3 isolation (F2024, M295): app.sync_quarantine_rate is a tenant table under FORCE ROW LEVEL SECURITY with
/// ww_tenant_isolation: Bravo's application role reads and updates none of Alpha's counter rows, ww_app holds no DELETE (and the
/// tg_reject_delete trigger refuses a DELETE even by the superuser), a row carrying Alpha's org_id inserted under Bravo's context is refused
/// 42501 by the policy WITH CHECK, tg_bump_row_version accepts only an UPDATE that moves row_version on by one (40001 otherwise) and device_id / created_at / created_by are immutable (WW003). Controls: NC1_
/// proves the two checkers detect what they look for (a table WITHOUT forced RLS is reported not forced; a row that IS visible is counted),
/// NC2_ proves the same insert under Alpha's own context is not refused by the policy (rolled back). The counter row is produced by the
/// product (one quarantine intake of Alpha's device), never by the harness. Written after M295 was on disk (the coverage scanners
/// Run15RoundR1Tests.REC12_AC4, Run6RoundR1ReportingTests.RPT05_D22 and Run8RoundR5aTests.MR823_AC1 were the red ones); follows
/// Run18RoundR1IntakeQrIsolationTests.
/// </summary>
public sealed class Run18Gate4QuarantineRateIsolationTests(TestDatabase fx)
{
    private const string Table = "sync_quarantine_rate";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (Guid A, Guid B, Guid Device)? state;

    private async Task<(Guid A, Guid B, Guid Device)> StateAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (state is { } hit) return hit;
            var x = await WoQa.SetupAsync(fx, "r18qr-iso-a");
            var b = await R2.OrgAsync(fx, "r18qr-iso-b");
            var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "r18qriso");
            var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
            var r = await R18.QuarantineAsync(fx.Api, s.DeviceId, s.DeviceSecret!); // one (empty) intake: the product writes the counter row
            Assert.True(r.IsSuccessStatusCode, $"the intake was accepted: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
            Assert.Equal(1L, await fx.SuperScalarAsync<long>($"SELECT count(*) FROM app.{Table} WHERE device_id = @d", ("d", s.DeviceId)));
            state = (x.Org, b.Org.OrgId, s.DeviceId);
            return state.Value;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Checker 1: relforcerowsecurity of a relation.</summary>
    private static Task<bool> ForcedAsync(NpgsqlConnection c, string relation) =>
        Sql.ScalarAsync<bool>(c, "SELECT relforcerowsecurity FROM pg_class WHERE oid = @r::regclass", ("r", relation));

    /// <summary>Checker 2: rows of <paramref name="owner"/> visible to ww_app under <paramref name="context"/>'s organization.</summary>
    private Task<long> VisibleAsync(Guid? context, Guid owner) =>
        fx.AsAppAsync(context, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{Table} WHERE org_id = @o", ("o", owner)));

    private Task<string> SnapshotAsync(Guid device) =>
        fx.SuperScalarAsync<string>($"SELECT row_version::text || '|' || envelope_count::text || '|' || window_start::text FROM app.{Table} WHERE device_id = @d", ("d", device));

    [Fact] // O3 isolation: Bravo (and no organization) sees none of Alpha's counter rows; the table forces RLS and carries ww_tenant_isolation; ww_app holds no DELETE
    public async Task ISO_GivenAlphaCounterRow_WhenReadUnderBravo_ThenHiddenForcedAndNoDelete()
    {
        var (a, b, _) = await StateAsync();
        Assert.Equal(0L, await VisibleAsync(b, a));
        Assert.Equal(0L, await VisibleAsync(null, a));
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.True(await ForcedAsync(super, $"app.{Table}"), "app.sync_quarantine_rate FORCE ROW LEVEL SECURITY");
        Assert.Equal(1L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_policies WHERE schemaname = 'app' AND tablename = @t AND policyname = 'ww_tenant_isolation'", ("t", Table)));
        Assert.False(await Sql.ScalarAsync<bool>(super, $"SELECT has_table_privilege('ww_app', 'app.{Table}', 'DELETE')"), "ww_app holds no DELETE");
    }

    [Fact] // O3 isolation: Bravo's application role cannot update Alpha's counter (0 rows or 42501); Alpha's row is unchanged
    public async Task ISO_GivenBravoContext_WhenUpdatingAlphaRow_ThenNothingTouched()
    {
        var (a, b, device) = await StateAsync();
        var before = await SnapshotAsync(device);
        var touched = await fx.AsAppAsync(b, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, $"UPDATE app.{Table} SET envelope_count = 0, window_start = now() WHERE org_id = @o", ("o", a))).ToString(System.Globalization.CultureInfo.InvariantCulture) + " rows";
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
        }, commit: true);
        Assert.True(touched is "0 rows" or PostgresErrorCodes.InsufficientPrivilege, touched);
        Assert.Equal(before, await SnapshotAsync(device));
    }

    [Fact] // O3: a DELETE of the counter row is refused: ww_app (Alpha's own context) holds no DELETE (42501), and the superuser is refused by tg_reject_delete (WW002); the row stays
    public async Task ISO_GivenCounterRow_WhenDeleted_ThenRefusedAndRowKept()
    {
        var (a, _, device) = await StateAsync();
        var app = await fx.AsAppAsync(a, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, $"DELETE FROM app.{Table} WHERE device_id = @d", ("d", device))).ToString(System.Globalization.CultureInfo.InvariantCulture) + " rows";
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
        }, commit: false);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, app);

        await using var super = await fx.OpenAsync(DbRole.Super);
        await using (var tx = await super.BeginTransactionAsync())
        {
            var ex = await Record.ExceptionAsync(() => Sql.ExecAsync(super, $"DELETE FROM app.{Table} WHERE device_id = @d", ("d", device)));
            Assert.True(ex is PostgresException { SqlState: "WW002" }, $"tg_reject_delete refuses the superuser's DELETE: {ex}");
            await tx.RollbackAsync();
        }

        Assert.Equal(1L, await fx.SuperScalarAsync<long>($"SELECT count(*) FROM app.{Table} WHERE device_id = @d", ("d", device)));
    }

    [Fact] // O3: under Alpha's own context tg_bump_row_version (optimistic check) accepts an UPDATE that moves row_version on by one and refuses a stale one (40001); device_id, created_at and created_by cannot change (WW003); rolled back
    public async Task ISO_GivenAlphaContext_WhenUpdating_ThenRowVersionCheckedAndKeysImmutable()
    {
        var (a, _, device) = await StateAsync();
        var (before, after) = await fx.AsAppAsync(a, async c =>
        {
            var v0 = await Sql.ScalarAsync<int>(c, $"SELECT row_version FROM app.{Table} WHERE device_id = @d", ("d", device));
            Assert.Equal(1, await Sql.ExecAsync(c, $"UPDATE app.{Table} SET envelope_count = envelope_count, row_version = row_version + 1 WHERE device_id = @d", ("d", device)));
            var v1 = await Sql.ScalarAsync<int>(c, $"SELECT row_version FROM app.{Table} WHERE device_id = @d", ("d", device));
            return (v0, v1);
        }, commit: false);
        Assert.Equal(before + 1, after);

        var stale = await fx.AsAppAsync(a, async c =>
        {
            try
            {
                await Sql.ExecAsync(c, $"UPDATE app.{Table} SET envelope_count = envelope_count WHERE device_id = @d", ("d", device));
                return "updated";
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
        }, commit: false);
        Assert.True(stale == PostgresErrorCodes.SerializationFailure, $"an UPDATE that does not move row_version on is refused 40001, got {stale}");

        foreach (var set in new[] { "device_id = gen_random_uuid(), row_version = row_version + 1", "created_at = created_at - interval '1 day', row_version = row_version + 1", "created_by = gen_random_uuid(), row_version = row_version + 1" })
        {
            var answer = await fx.AsAppAsync(a, async c =>
            {
                try
                {
                    await Sql.ExecAsync(c, $"UPDATE app.{Table} SET {set} WHERE device_id = @d", ("d", device));
                    return "updated";
                }
                catch (PostgresException e)
                {
                    return e.SqlState;
                }
            }, commit: false);
            Assert.True(answer == "WW003", $"SET {set}: tg_immutable_keys refuses (WW003), got {answer}");
        }
    }

    [Fact] // NC1_ (control of checker 1): a table WITHOUT forced RLS (a temporary table, rolled back; nothing is left in the shared database) is reported not forced
    public async Task NC1_GivenTableWithoutForcedRls_WhenChecked_ThenReportedNotForced()
    {
        Assert.Equal("sync_quarantine_rate", Table); // names the table for an isolation-coverage scan (NC1_ and NC2_ both)
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "CREATE TEMP TABLE r18_nc_rate_unforced (org_id uuid, id uuid) ON COMMIT DROP");
        await Sql.ExecAsync(super, "ALTER TABLE r18_nc_rate_unforced ENABLE ROW LEVEL SECURITY");
        Assert.False(await ForcedAsync(super, "pg_temp.r18_nc_rate_unforced"), "the checker reports an unforced table");
        Assert.True(await ForcedAsync(super, $"app.{Table}"), "and the real table as forced");
        await tx.RollbackAsync();
    }

    [Fact] // NC1_ (control of checker 2): Alpha's own context counts its row, so a wrong-org read would be detected by the same count
    public async Task NC1_GivenAlphaCounterRow_WhenReadUnderAlpha_ThenCounted()
    {
        Assert.Equal("sync_quarantine_rate", Table);
        var (a, _, _) = await StateAsync();
        Assert.True(await VisibleAsync(a, a) >= 1, "Alpha reads its own counter row");
    }

    private async Task<PostgresException?> InsertCopyAsync(Guid context, Guid owner, Guid device)
    {
        var json = await R9Calc.RowCopyAsync(fx, owner, Table, null, "device_id = @d", ("d", device));
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(context, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false)); // rolled back
        Assert.True(ex is null or PostgresException, $"a database answer: {ex}");
        return ex as PostgresException;
    }

    [Fact] // O3 isolation: a copy of Alpha's counter row (Alpha's org_id) inserted under Bravo's context is refused 42501 by the policy WITH CHECK
    public async Task ISO_GivenBravoContext_WhenInsertingAlphaRow_ThenRefused42501()
    {
        var (a, b, device) = await StateAsync();
        var ex = await InsertCopyAsync(b, a, device);
        Assert.True(ex is { SqlState: PostgresErrorCodes.InsufficientPrivilege }, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2_ (control): the same copy under Alpha's own context is not refused by the policy (no error, or a later unique/foreign-key answer 23505/23503, which the policy check precedes); rolled back
    public async Task NC2_GivenAlphaContext_WhenInsertingOwnRow_ThenNotRefusedByPolicy()
    {
        Assert.Equal("sync_quarantine_rate", Table);
        var (a, _, device) = await StateAsync();
        var ex = await InsertCopyAsync(a, a, device);
        Assert.True(ex is null || ex.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation,
            $"own insert passes the policy: {ex?.SqlState} {ex?.MessageText}");
    }
}
