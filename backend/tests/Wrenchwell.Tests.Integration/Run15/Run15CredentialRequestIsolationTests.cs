using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R2 isolation (QA; spec R2 3.1 and 8, R3 8; F1601 and F1602: the class name R3 uses, the Run 6 coverage scan reads INT/Run15): the new
/// tenant table app.credential_reset_request (M266) under FORCE RLS, no DELETE, status moving once. Rows are inserted by the harness as the
/// owner (R15b.InsertRequestAsync) so the database layer is proven without the route; the route-level 404 case is the last test (red until the
/// route exists). Every positive check is paired with an owner-context control NC1_ (own rows visible) or NC2_ (own insert not refused by the
/// policy). Synthetic data.
/// </summary>
public sealed class Run15CredentialRequestIsolationTests(TestDatabase fx)
{
    private const string Table = "credential_reset_request";

    private async Task<(R9Calc.Ctx X, Guid Row)> OrgWithRowAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = R3Sig.Day16(8);
        var target = await PlainUserAsync(fx, x, "Marcus");
        return (x, await InsertRequestAsync(fx, x.Org, target, x.AdminAId));
    }

    [Fact] // spec 8: Bravo's application role sees none of Alpha's request rows; the table forces row-level security
    public async Task ISO_GivenAlphaRequest_WhenReadUnderBravo_ThenHidden()
    {
        var (a, _) = await OrgWithRowAsync("r15-cri-a");
        var b = await R2Pack.OrgAsync(fx, "r15-cri-b");
        Assert.Equal(0L, await fx.CountAsync(b.Org, $"SELECT count(*) FROM app.{Table} WHERE org_id = @o", ("o", a.Org)));
        Assert.Equal("true", await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<string>(c, $"SELECT relforcerowsecurity::text FROM pg_class WHERE oid = 'app.{Table}'::regclass")));
    }

    [Fact] // spec 8: a copy of Alpha's request row inserted under Bravo's context raises 42501 (policy WITH CHECK)
    public async Task ISO_GivenBravoContext_WhenInsertingAlphaRow_ThenRaises42501()
    {
        var (a, _) = await OrgWithRowAsync("r15-cri-ins");
        var b = await R2Pack.OrgAsync(fx, "r15-cri-insb");
        var json = await R9Calc.RowCopyAsync(fx, a.Org, Table, o => o["kind"] = PasswordRecall);
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: true));
        Assert.True(ex is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege }, $"expected 42501, got {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // NC1_ (control): Alpha's own context reads its own request row
    public async Task NC1_GivenAlphaRequest_WhenReadUnderAlpha_ThenVisible()
    {
        Assert.Equal("credential_reset_request", Table); // Run 15 G4 (ST-4): names the table for the Run 8 MR8-23 isolation-coverage scan (NC1_ and NC2_ both), the Run 14 idiom
        var (a, row) = await OrgWithRowAsync("r15-cri-nc1");
        Assert.Equal(1L, await fx.CountAsync(a.Org, $"SELECT count(*) FROM app.{Table} WHERE id = @i", ("i", row)));
    }

    [Fact] // NC2_ (control): a copy of Alpha's own row (new id, another kind) inserted under Alpha's context is not refused by the policy
    public async Task NC2_GivenAlphaContext_WhenInsertingOwnRow_ThenNotRefusedByPolicy()
    {
        Assert.Equal("credential_reset_request", Table); // Run 15 G4 (ST-4): names the table for the Run 8 MR8-23 isolation-coverage scan (NC1_ and NC2_ both), the Run 14 idiom
        var (a, _) = await OrgWithRowAsync("r15-cri-nc2");
        var json = await R9Calc.RowCopyAsync(fx, a.Org, Table, o => o["kind"] = PasswordRecall);
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false));
        Assert.True(ex is null, $"own insert passes the policy: {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // spec 3.1: the application role cannot delete a request row (no DELETE grant / tg_reject_delete); a second pending row of the same person and kind is refused by the partial unique index
    public async Task ISO_GivenRequestRow_WhenDeletedOrDuplicated_ThenRefused()
    {
        var (a, row) = await OrgWithRowAsync("r15-cri-del");
        var del = await fx.AsAppAsync(a.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{Table} WHERE id = @i", ("i", row)));
        Assert.True(del is not null, "a delete is refused");
        var dup = await R9Calc.RowCopyAsync(fx, a.Org, Table);
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await fx.AsAppAsync(a.Org, c => R9Calc.TryAsync(c, sql, ("j", dup)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.UniqueViolation, $"one pending per person and kind: {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // spec 8 (route, red until it exists): Bravo's administrator reading Alpha's request id gets the random-id 404 body; Alpha's administrator reads it, 200
    public async Task ISO_GivenAlphaRequest_WhenBravoReadsById_ThenSame404AndAlpha200()
    {
        var (a, row) = await OrgWithRowAsync("r15-cri-api");
        var b = await R2Pack.OrgAsync(fx, "r15-cri-apib");
        Assert.Equal(await R15.NotFoundAsync(await b.AdminA.GetAsync($"{CredReq}/{Guid.CreateVersion7()}"), "random"), await R15.NotFoundAsync(await b.AdminA.GetAsync($"{CredReq}/{row}"), "Nadia"));
        Assert.Equal(HttpStatusCode.OK, (await a.AdminA.GetAsync($"{CredReq}/{row}")).StatusCode);
    }
}
