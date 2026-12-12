using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R1 isolation (QA, red first; spec 3.2 and 8; REC-12-AC4; F1601: the Run 6 coverage scan reads INT/Run15): the new tenant table
/// "signature_verification_run" (M265) under FORCE RLS, append-only. As ww_app with organization A's context, B's rows cannot be read or
/// inserted (a copy of a B row: 42501 by the policy WITH CHECK); rows are written by the bulk verify route of each organization. Every positive
/// check is paired with an owner-context control NC1_ (own rows visible) or NC2_ (own insert not refused by the policy). Synthetic data.
/// </summary>
public sealed class Run15SignatureVerificationRunIsolationTests(TestDatabase fx)
{
    private const string Table = "signature_verification_run";

    private async Task<R9Calc.Ctx> OrgWithRunAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = R3Sig.Day16(8);
        await R9Calc.OkAsync(await VerifyAllAsync(x.AdminA), "a manual signature verification run");
        return x;
    }

    [Fact] // spec 8: Bravo's application role sees none of Alpha's run rows; the table forces row-level security
    public async Task ISO_GivenAlphaRun_WhenReadUnderBravo_ThenHidden()
    {
        var a = await OrgWithRunAsync("r15-iso-a");
        var b = await R2Pack.OrgAsync(fx, "r15-iso-b");
        Assert.Equal(0L, await fx.CountAsync(b.Org, $"SELECT count(*) FROM app.{Table} WHERE org_id = @o", ("o", a.Org)));
        var forced = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<string>(c, $"SELECT relforcerowsecurity::text FROM pg_class WHERE oid = 'app.{Table}'::regclass"));
        Assert.Equal("true", forced);
    }

    [Fact] // spec 8: a copy of Alpha's run row inserted under Bravo's context raises 42501 (policy WITH CHECK)
    public async Task ISO_GivenBravoContext_WhenInsertingAlphaRow_ThenRaises42501()
    {
        var a = await OrgWithRunAsync("r15-iso-ins");
        var b = await R2Pack.OrgAsync(fx, "r15-iso-insb");
        var json = await R9Calc.RowCopyAsync(fx, a.Org, Table);
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: true));
        Assert.True(ex is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege }, $"expected 42501, got {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // NC1_ (control): Alpha's own context reads its own signature_verification_run row
    public async Task NC1_GivenAlphaRun_WhenReadUnderAlpha_ThenVisible()
    {
        Assert.Equal("signature_verification_run", Table); // Run 15 G4 (ST-4): names the table for the Run 8 MR8-23 isolation-coverage scan (NC1_ and NC2_ both), the Run 14 idiom
        var a = await OrgWithRunAsync("r15-iso-nc1");
        Assert.Equal(1L, await fx.CountAsync(a.Org, $"SELECT count(*) FROM app.{Table}"));
    }

    [Fact] // NC2_ (control): a copy of Alpha's own run row (new id) inserted under Alpha's context is not refused by the policy
    public async Task NC2_GivenAlphaContext_WhenInsertingOwnRow_ThenNotRefusedByPolicy()
    {
        Assert.Equal("signature_verification_run", Table); // Run 15 G4 (ST-4): names the table for the Run 8 MR8-23 isolation-coverage scan (NC1_ and NC2_ both), the Run 14 idiom
        var a = await OrgWithRunAsync("r15-iso-nc2");
        var json = await R9Calc.RowCopyAsync(fx, a.Org, Table);
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false));
        Assert.True(ex is null, $"own insert passes the policy: {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // spec 8: the route answers per caller organization: Bravo's administrator gets Bravo's run (its own row), never Alpha's
    public async Task ISO_GivenTwoOrganizations_WhenEachRuns_ThenOwnRowsOnly()
    {
        var a = await OrgWithRunAsync("r15-iso-r1");
        var b = await OrgWithRunAsync("r15-iso-r2");
        Assert.Equal(1L, await fx.CountAsync(a.Org, $"SELECT count(*) FROM app.{Table}"));
        Assert.Equal(1L, await fx.CountAsync(b.Org, $"SELECT count(*) FROM app.{Table}"));
        Assert.Equal(HttpStatusCode.OK, (await VerifyAllAsync(b.AdminA)).StatusCode);
        Assert.Equal(1L, await fx.CountAsync(a.Org, $"SELECT count(*) FROM app.{Table}"));
    }
}
