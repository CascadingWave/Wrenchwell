using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15c;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R3 isolation (QA, red first until M282 app.credential_check exists; spec R3 3.1 and 8, RC20, F1601): the new tenant table app.credential_check under FORCE RLS,
/// no DELETE. Rows are inserted by the harness as the owner (R15c) so the database layer is proven without the route; the route-level 404 case
/// is the last test. Every positive check is paired with a control NC1_ (own rows visible) or NC2_ (own insert not refused by the policy).
/// Synthetic data.
/// </summary>
public sealed class Run15CredentialCheckIsolationTests(TestDatabase fx)
{
    private const string Table = "credential_check";

    private async Task<(R9Calc.Ctx X, Guid Row)> OrgWithRowAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = R3Sig.Day16(8);
        var target = await R15b.PlainUserAsync(fx, x, "Rosalie");
        return (x, await InsertCheckAsync(fx, x.Org, target));
    }

    [Fact] // spec 8: Bravo's application role sees none of Alpha's rows; the table forces row-level security
    public async Task ISO_GivenAlphaRow_WhenReadUnderBravo_ThenHidden()
    {
        var (a, _) = await OrgWithRowAsync("r15-creden-a");
        var b = await R2Pack.OrgAsync(fx, "r15-creden-b");
        Assert.Equal(0L, await fx.CountAsync(b.Org, $"SELECT count(*) FROM app.{Table} WHERE org_id = @o", ("o", a.Org)));
        Assert.Equal("true", await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<string>(c, $"SELECT relforcerowsecurity::text FROM pg_class WHERE oid = 'app.{Table}'::regclass")));
    }

    [Fact] // spec 8: a copy of Alpha's row inserted under Bravo's context raises 42501 (policy WITH CHECK)
    public async Task ISO_GivenBravoContext_WhenInsertingAlphaRow_ThenRaises42501()
    {
        var (a, _) = await OrgWithRowAsync("r15-creden-ins");
        var b = await R2Pack.OrgAsync(fx, "r15-creden-insb");
        var json = await R9Calc.RowCopyAsync(fx, a.Org, Table, o => o["due_on"] = "2027-03-01");
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: true));
        Assert.True(ex is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege }, $"expected 42501, got {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // NC1_ (control): Alpha's own context reads its own row
    public async Task NC1_GivenAlphaRow_WhenReadUnderAlpha_ThenVisible()
    {
        Assert.Equal("credential_check", Table); // Run 15 G4 (ST-4): names the table for the Run 8 MR8-23 isolation-coverage scan (NC1_ and NC2_ both), the Run 14 idiom
        var (a, row) = await OrgWithRowAsync("r15-creden-nc1");
        Assert.Equal(1L, await fx.CountAsync(a.Org, $"SELECT count(*) FROM app.{Table} WHERE id = @i", ("i", row)));
    }

    [Fact] // NC2_ (control): a copy of Alpha's own row for another person inserted under Alpha's context is not refused by the policy
    public async Task NC2_GivenAlphaContext_WhenInsertingOwnRow_ThenNotRefusedByPolicy()
    {
        Assert.Equal("credential_check", Table); // Run 15 G4 (ST-4): names the table for the Run 8 MR8-23 isolation-coverage scan (NC1_ and NC2_ both), the Run 14 idiom
        var (a, _) = await OrgWithRowAsync("r15-creden-nc2");
        var other = await R15b.PlainUserAsync(fx, a, "Imani");
        var json = await R9Calc.RowCopyAsync(fx, a.Org, Table, o => o["user_id"] = other.ToString());
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false));
        Assert.True(ex is null, $"own insert passes the policy: {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // spec 3.1: the application role cannot delete a row (no DELETE grant / tg_reject_delete); a duplicate is refused: one row per person, kind and due date (unique key)
    public async Task ISO_GivenRow_WhenDeletedOrDuplicated_ThenRefused()
    {
        var (a, row) = await OrgWithRowAsync("r15-creden-del");
        var del = await fx.AsAppAsync(a.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{Table} WHERE id = @i", ("i", row)));
        Assert.True(del is not null, "a delete is refused");
        Assert.Equal(1L, await fx.CountAsync(a.Org, $"SELECT count(*) FROM app.{Table} WHERE id = @i", ("i", row)));
        var dup = await R9Calc.RowCopyAsync(fx, a.Org, Table);
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await fx.AsAppAsync(a.Org, c => R9Calc.TryAsync(c, sql, ("j", dup)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.UniqueViolation, $"one row per person, kind and due date (unique key): {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // spec 8 (route, red until it exists): Bravo's administrator reading Alpha's id gets the random-id 404 body; Alpha's administrator reads it, 200
    public async Task ISO_GivenAlphaRow_WhenBravoReadsById_ThenSame404AndAlpha200()
    {
        var (a, row) = await OrgWithRowAsync("r15-creden-api");
        var b = await R2Pack.OrgAsync(fx, "r15-creden-apib");
        Assert.Equal(await R15.NotFoundAsync(await b.AdminA.GetAsync($"{Checks}/{Guid.CreateVersion7()}"), "random"), await R15.NotFoundAsync(await b.AdminA.GetAsync($"{Checks}/{row}"), "Nadia"));
        Assert.Equal(HttpStatusCode.OK, (await a.AdminA.GetAsync($"{Checks}/{row}")).StatusCode);
    }
}
