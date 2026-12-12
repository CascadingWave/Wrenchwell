using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run18;

/// <summary>
/// Run 18 R1 FX18-2 isolation (F1955 amended, M294): app.intake_link_qr_once is a tenant table under FORCE ROW LEVEL SECURITY with
/// ww_tenant_isolation: Bravo's application role reads and updates none of Alpha's rows, ww_app holds no DELETE, and a row carrying Alpha's
/// org_id inserted under Bravo's context is refused 42501 by the policy WITH CHECK. Controls: NC1_ proves the two checkers detect what they look
/// for (a table WITHOUT forced RLS is reported not forced; a row that IS visible is counted), NC2_ proves the same insert under Alpha's own
/// context is not refused by the policy (rolled back). Rows are produced by the product (creating a link), never by the harness.
/// Red reason today: the table does not exist (42P01).
/// </summary>
public sealed class Run18RoundR1IntakeQrIsolationTests(TestDatabase fx)
{
    private const string Table = "intake_link_qr_once";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (ApprovalOrg A, ApprovalOrg B, Guid Link)? state;

    private async Task<(ApprovalOrg A, ApprovalOrg B, Guid Link)> StateAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (state is { } hit) return hit;
            var a = await R2.OrgAsync(fx, "r18r1-qiso-a");
            var b = await R2.OrgAsync(fx, "r18r1-qiso-b");
            var link = await RqQa.CreateLinkAsync(await fx.AdminAsync(a), R18.LinkBody(a));
            state = (a, b, link.Id);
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

    [Fact] // FX18-2 isolation: Bravo (and no organization) sees none of Alpha's rows; the table forces RLS and carries ww_tenant_isolation; ww_app holds no DELETE
    public async Task ISO_GivenAlphaQrRow_WhenReadUnderBravo_ThenHiddenForcedAndNoDelete()
    {
        var (a, b, _) = await StateAsync();
        Assert.Equal(0L, await VisibleAsync(b.Org.OrgId, a.Org.OrgId));
        Assert.Equal(0L, await VisibleAsync(null, a.Org.OrgId));
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.True(await ForcedAsync(super, $"app.{Table}"), "app.intake_link_qr_once FORCE ROW LEVEL SECURITY");
        Assert.Equal(1L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_policies WHERE schemaname = 'app' AND tablename = @t AND policyname = 'ww_tenant_isolation'", ("t", Table)));
        Assert.False(await Sql.ScalarAsync<bool>(super, $"SELECT has_table_privilege('ww_app', 'app.{Table}', 'DELETE')"), "ww_app holds no DELETE");
    }

    [Fact] // FX18-2 isolation: Bravo's application role cannot update Alpha's row (0 rows or 42501); Alpha's row is unchanged
    public async Task ISO_GivenBravoContext_WhenUpdatingAlphaRow_ThenNothingTouched()
    {
        var (a, b, link) = await StateAsync();
        var before = await fx.SuperScalarAsync<string>($"SELECT row_version::text || '|' || coalesce(taken_at::text, '-') FROM app.{Table} WHERE link_id = @l", ("l", link));
        var touched = await fx.AsAppAsync(b.Org.OrgId, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, $"UPDATE app.{Table} SET taken_at = now(), qr_token_sealed = NULL WHERE org_id = @o", ("o", a.Org.OrgId))).ToString(System.Globalization.CultureInfo.InvariantCulture) + " rows";
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
        }, commit: true);
        Assert.True(touched is "0 rows" or PostgresErrorCodes.InsufficientPrivilege, touched);
        Assert.Equal(before, await fx.SuperScalarAsync<string>($"SELECT row_version::text || '|' || coalesce(taken_at::text, '-') FROM app.{Table} WHERE link_id = @l", ("l", link)));
    }

    [Fact] // NC1_ (control of checker 1): a table WITHOUT forced RLS (a temporary table, rolled back; nothing is left in the shared database) is reported not forced
    public async Task NC1_GivenTableWithoutForcedRls_WhenChecked_ThenReportedNotForced()
    {
        Assert.Equal("intake_link_qr_once", Table); // names the table for an isolation-coverage scan (NC1_ and NC2_ both)
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "CREATE TEMP TABLE r18_nc_unforced (org_id uuid, id uuid) ON COMMIT DROP");
        await Sql.ExecAsync(super, "ALTER TABLE r18_nc_unforced ENABLE ROW LEVEL SECURITY");
        Assert.False(await ForcedAsync(super, "pg_temp.r18_nc_unforced"), "the checker reports an unforced table");
        Assert.True(await ForcedAsync(super, $"app.{Table}"), "and the real table as forced");
        await tx.RollbackAsync();
    }

    [Fact] // NC1_ (control of checker 2): Alpha's own context counts its row, so a wrong-org read would be detected by the same count
    public async Task NC1_GivenAlphaQrRow_WhenReadUnderAlpha_ThenCounted()
    {
        Assert.Equal("intake_link_qr_once", Table);
        var (a, _, _) = await StateAsync();
        Assert.True(await VisibleAsync(a.Org.OrgId, a.Org.OrgId) >= 1, "Alpha reads its own QR row");
    }

    private async Task<PostgresException?> InsertCopyAsync(Guid context, Guid owner, Guid link)
    {
        var json = await R9Calc.RowCopyAsync(fx, owner, Table, null, "link_id = @l", ("l", link));
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(context, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false)); // rolled back
        Assert.True(ex is null or PostgresException, $"a database answer: {ex}");
        return ex as PostgresException;
    }

    [Fact] // FX18-2 isolation: a copy of Alpha's row (Alpha's org_id) inserted under Bravo's context is refused 42501 by the policy WITH CHECK
    public async Task ISO_GivenBravoContext_WhenInsertingAlphaRow_ThenRefused42501()
    {
        var (a, b, link) = await StateAsync();
        var ex = await InsertCopyAsync(b.Org.OrgId, a.Org.OrgId, link);
        Assert.True(ex is { SqlState: PostgresErrorCodes.InsufficientPrivilege }, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2_ (control): the same copy under Alpha's own context is not refused by the policy (no error, or a later unique/foreign-key answer 23505/23503, which the policy check precedes); rolled back
    public async Task NC2_GivenAlphaContext_WhenInsertingOwnRow_ThenNotRefusedByPolicy()
    {
        Assert.Equal("intake_link_qr_once", Table);
        var (a, _, link) = await StateAsync();
        var ex = await InsertCopyAsync(a.Org.OrgId, a.Org.OrgId, link);
        Assert.True(ex is null || ex.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation,
            $"own insert passes the policy: {ex?.SqlState} {ex?.MessageText}");
    }
}
