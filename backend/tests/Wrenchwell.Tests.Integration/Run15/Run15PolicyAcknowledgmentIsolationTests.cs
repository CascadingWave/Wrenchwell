using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15d;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R4 isolation (QA, red first until the Database Engineer's app.policy_acknowledgment exists; spec R4 3.1 and 8, RS-1, F1601): the new
/// append-only tenant table under FORCE RLS, SELECT and INSERT only for ww_app, a frozen row (WW001 on UPDATE and DELETE), one row per person and
/// revision (unique), and the self rule (23514 ck_policy_acknowledgment_self: user_id must equal created_by). Rows are inserted by the harness as
/// the owner (R15d.InsertAckAsync) so the database layer is proven without the route; the route-level 404 case is the last test. Every positive
/// check is paired with a control NC1_ (own rows visible) or NC2_ (own insert not refused by the policy). Synthetic data.
/// </summary>
public sealed class Run15PolicyAcknowledgmentIsolationTests(TestDatabase fx)
{
    private const string Table = "policy_acknowledgment";

    private async Task<(R15c.W W, Guid Doc, Guid Row)> OrgWithRowAsync(string key)
    {
        var w = await R15c.WorldAsync(fx, key);
        var doc = await PolicyAsync(fx, w.X);
        return (w, doc, await InsertAckAsync(fx, w.X.Org, w.Dana.Id, doc));
    }

    [Fact] // spec 8: Bravo's application role sees none of Alpha's rows; the table forces row-level security
    public async Task ISO_GivenAlphaRow_WhenReadUnderBravo_ThenHidden()
    {
        var (a, _, _) = await OrgWithRowAsync("r15-pack-a");
        var b = await R2Pack.OrgAsync(fx, "r15-pack-b");
        Assert.Equal(0L, await fx.CountAsync(b.Org, $"SELECT count(*) FROM app.{Table} WHERE org_id = @o", ("o", a.X.Org)));
        Assert.Equal("true", await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<string>(c, $"SELECT relforcerowsecurity::text FROM pg_class WHERE oid = 'app.{Table}'::regclass")));
    }

    [Fact] // spec 8: a copy of Alpha's row inserted under Bravo's context raises 42501 (policy WITH CHECK)
    public async Task ISO_GivenBravoContext_WhenInsertingAlphaRow_ThenRaises42501()
    {
        var (a, _, _) = await OrgWithRowAsync("r15-pack-ins");
        var b = await R2Pack.OrgAsync(fx, "r15-pack-insb");
        var json = await R9Calc.RowCopyAsync(fx, a.X.Org, Table, o => o["revision_no"] = 7);
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: true));
        // F1668 (Developer): M270's BEFORE INSERT trigger checks the revision under RLS first, so a foreign revision is refused WW001 before the policy WITH CHECK (42501); both are a refusal
        Assert.True(ex is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege or "WW001" }, $"expected 42501 or WW001, got {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // NC1_ (control): Alpha's own context reads its own row
    public async Task NC1_GivenAlphaRow_WhenReadUnderAlpha_ThenVisible()
    {
        Assert.Equal("policy_acknowledgment", Table); // Run 15 G4 (ST-4): names the table for the Run 8 MR8-23 isolation-coverage scan (NC1_ and NC2_ both), the Run 14 idiom
        var (a, _, row) = await OrgWithRowAsync("r15-pack-nc1");
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, $"SELECT count(*) FROM app.{Table} WHERE id = @i", ("i", row)));
    }

    [Fact] // NC2_ (control): Alpha's own row for another person (Rosalie, created_by Rosalie) inserted under Alpha's context is not refused by the policy
    public async Task NC2_GivenAlphaContext_WhenInsertingOwnRow_ThenNotRefusedByPolicy()
    {
        Assert.Equal("policy_acknowledgment", Table); // Run 15 G4 (ST-4): names the table for the Run 8 MR8-23 isolation-coverage scan (NC1_ and NC2_ both), the Run 14 idiom
        var (a, _, _) = await OrgWithRowAsync("r15-pack-nc2");
        var rosalieSession = await OwnSessionAsync(a.X.Org, a.Rosalie.Id); // Run 16 R4 (FX16-27, M291, disclosed F1858): the copy names Rosalie's own session
        var json = await R9Calc.RowCopyAsync(fx, a.X.Org, Table, o =>
        {
            o["session_id"] = rosalieSession.ToString();
            o["user_id"] = a.Rosalie.Id.ToString();
            o["created_by"] = a.Rosalie.Id.ToString();
            o["updated_by"] = a.Rosalie.Id.ToString();
        });
        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(a.X.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false));
        Assert.True(ex is null, $"own insert passes the policy: {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // REC-48-AC3 / spec 3.1 (red first): as ww_app an UPDATE or DELETE of a stored row fails (WW001 frozen, or no grant), a second row for the same person and revision is a unique violation, and a row whose user differs from its creator fails 23514
    public async Task REC48_AC3_GivenStoredRow_WhenChangedDuplicatedOrForAnother_ThenRefused()
    {
        var (a, _, row) = await OrgWithRowAsync("r15-pack-frz");
        var upd = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, $"UPDATE app.{Table} SET revision_no = 9 WHERE id = @i", ("i", row)));
        Assert.True(upd?.SqlState is "WW001" or PostgresErrorCodes.InsufficientPrivilege, $"an update is refused (WW001 or no grant): {upd?.SqlState} {upd?.MessageText}");
        var del = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{Table} WHERE id = @i", ("i", row)));
        Assert.True(del?.SqlState is "WW001" or PostgresErrorCodes.InsufficientPrivilege, $"a delete is refused (WW001 or no grant): {del?.SqlState} {del?.MessageText}");
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, $"SELECT count(*) FROM app.{Table} WHERE id = @i", ("i", row)));

        var sql = await R9Calc.InsertCopySqlAsync(fx, Table);
        var copy = await R9Calc.RowCopyAsync(fx, a.X.Org, Table);
        var dup = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", copy)));
        Assert.True(dup?.SqlState == PostgresErrorCodes.UniqueViolation, $"one acknowledgment per person and revision: {dup?.SqlState} {dup?.MessageText}");
        var rosalieSession = await OwnSessionAsync(a.X.Org, a.Rosalie.Id); // Run 16 R4 (F1858): so the user-versus-creator CHECK is what refuses
        var other = await R9Calc.RowCopyAsync(fx, a.X.Org, Table, o => { o["user_id"] = a.Rosalie.Id.ToString(); o["created_by"] = a.Dana.Id.ToString(); o["session_id"] = rosalieSession.ToString(); });
        var forAnother = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", other)));
        Assert.True(forAnother?.SqlState == PostgresErrorCodes.CheckViolation, $"nobody acknowledges for another person (23514): {forAnother?.SqlState} {forAnother?.MessageText}");
    }

    [Fact] // spec 8 (route, red until it exists): Bravo's administrator listing acknowledgments of Alpha's document gets none; Alpha's administrator (audit.view) lists Dana's row
    public async Task ISO_GivenAlphaRow_WhenBravoLists_ThenEmptyAndAlphaListed()
    {
        var (a, doc, row) = await OrgWithRowAsync("r15-pack-api");
        var b = await R2Pack.OrgAsync(fx, "r15-pack-apib");
        var bravo = await b.AdminA.GetAsync($"{Acks}?documentId={doc}");
        Assert.True(bravo.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound, $"Bravo's list: {(int)bravo.StatusCode}");
        Assert.DoesNotContain(row.ToString(), await bravo.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        var alpha = await R9Calc.ListAsync(a.X.AdminA, $"{Acks}?documentId={doc}");
        Assert.Contains(alpha, r => R9Calc.G(r, "id") == row);
    }

    /// <summary>Run 16 R4 (F1858): the person's own latest personal session (M291: an acknowledgment row needs one).</summary>
    private Task<Guid> OwnSessionAsync(Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.session WHERE user_id = @u AND kind <> 'shared_device' AND NOT shared_device_declared ORDER BY created_at DESC LIMIT 1", ("u", user)));
}
