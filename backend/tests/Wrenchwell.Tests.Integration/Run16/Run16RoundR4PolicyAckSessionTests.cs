using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15d;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-27 (Run 15 below-the-bar note 6; ruling RS-R16-27; migration M291, 20261204000291_M291_CredentialRequestAndPolicyAckGuards):
/// app.tg_policy_acknowledgment_stamp() refuses an insert whose session_id is null: SQLSTATE WW001, constraint ck_policy_acknowledgment_session
/// (the same name as the not-own-or-shared session refusal). The column stays nullable; the service always sends the session. World: R15c E1;
/// Gia Mont of the entry is Dana; the policy is R15d.PolicyAsync (esign_policy, revision 1 approved and in force). Inserts at the database layer run
/// as ww_app inside Alpha's tenant context and are rolled back (no row survives a test). Red first: AC1 (the null-session insert is accepted today).
/// AC2 and AC3 are pins of the route.
/// </summary>
public sealed class Run16RoundR4PolicyAckSessionTests(TestDatabase fx)
{
    public const string SessionConstraint = "ck_policy_acknowledgment_session";

    /// <summary>A complete, valid acknowledgment row of revision 1 for the person; only session_id varies (@s, null allowed).</summary>
    private const string InsertSql = """
        INSERT INTO app.policy_acknowledgment (org_id, id, user_id, document_id, revision_id, revision_no, document_kind_code, document_title, file_sha256,
                                               signer_name_printed, session_id, acknowledged_at, created_by, updated_by)
        SELECT @o, @i, @u, d.id, r.id, r.revision_no, 'esign_policy', d.title, f.sha256, u.full_name, @s::uuid, now(), @u, @u
        FROM app.document d JOIN app.document_revision r ON r.document_id = d.id AND r.revision_no = 1 JOIN app.file_object f ON f.id = r.file_object_id
        JOIN app.app_user u ON u.id = @u
        WHERE d.id = @d
        """;

    private static (string, object?)[] Args(Guid org, Guid user, Guid doc, Guid? session) =>
        [("o", org), ("i", Guid.CreateVersion7()), ("u", user), ("d", doc), ("s", session)];

    /// <summary>The person's newest live personal (staff, not declared shared) session id.</summary>
    private Task<Guid> PersonalSessionAsync(Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT id FROM app.session WHERE user_id = @u AND ended_at IS NULL AND kind = 'staff' AND NOT coalesce(shared_device_declared, false)
            ORDER BY started_at DESC LIMIT 1
            """, ("u", user)));

    [Fact] // FX16-27-AC1 (red first: accepted today): a complete row with session_id null inserted through the data layer (ww_app, Alpha) is refused WW001 ck_policy_acknowledgment_session; no row exists
    public async Task FX16_27_AC1_GivenNullSession_WhenInserted_ThenRefusedWW001()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-ps1");
        var doc = await PolicyAsync(fx, w.X);
        var ex = await fx.AsAppAsync(w.X.Org, c => R9Calc.TryAsync(c, InsertSql, Args(w.X.Org, w.Dana.Id, doc, null)));
        Assert.True(ex is not null, "an acknowledgment without a session is refused by the database");
        Assert.Equal("WW001", ex!.SqlState);
        Assert.Equal(SessionConstraint, ex.ConstraintName);
        Assert.Empty(await AckRowsAsync(fx, w.X.Org, w.Dana.Id, doc));
    }

    [Fact] // FX16-27-AC1 (owner too, red first): the trigger also refuses the owner's insert with a null session (the check lives in the trigger, not in a grant)
    public async Task FX16_27_AC1_GivenNullSessionAsOwner_WhenInserted_ThenRefused()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-ps1o");
        var doc = await PolicyAsync(fx, w.X);
        var ex = await Record.ExceptionAsync(() => fx.SuperExecAsync(InsertSql, Args(w.X.Org, w.Dana.Id, doc, null)));
        Assert.True(ex is PostgresException { SqlState: "WW001" } p && p.ConstraintName == SessionConstraint, $"expected WW001 {SessionConstraint}, got {(ex as PostgresException)?.SqlState} {(ex as PostgresException)?.ConstraintName} {ex?.Message}");
        Assert.Empty(await AckRowsAsync(fx, w.X.Org, w.Dana.Id, doc));
    }

    [Fact] // FX16-27-AC1 (control): the same row with Gia's own personal session passes the trigger (rolled back)
    public async Task FX16_27_AC1_GivenPersonalSession_WhenInserted_ThenAccepted()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-ps1c");
        var doc = await PolicyAsync(fx, w.X);
        var session = await PersonalSessionAsync(w.X.Org, w.Dana.Id);
        var ex = await fx.AsAppAsync(w.X.Org, c => R9Calc.TryAsync(c, InsertSql, Args(w.X.Org, w.Dana.Id, doc, session)));
        Assert.True(ex is null, $"a personal session is accepted: {ex?.SqlState} {ex?.ConstraintName} {ex?.MessageText}");
    }

    [Fact] // FX16-27-AC2 (control, pin): Gia acknowledges through the route from two devices at once: one row carrying the session id, the other 409 already_acknowledged
    public async Task FX16_27_AC2_GivenPersonalSession_WhenAcknowledgedTwiceAtOnce_ThenOneRowWithSession()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-ps2");
        var doc = await PolicyAsync(fx, w.X);
        var second = await SignInAgainAsync(fx, w.X, w.Dana);
        var hash = await FileHashAsync(fx, w.X.Org, doc, 1);
        var results = await Task.WhenAll(AckAsync(w.Dana.Client, doc, 1, hash), AckAsync(second, doc, 1, hash));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(results.Single(r => !r.IsSuccessStatusCode), 409, AlreadyAcked, null, "the second device at once");
        var rows = await AckRowsAsync(fx, w.X.Org, w.Dana.Id, doc);
        Assert.Single(rows);
        Assert.True(rows[0].Split('|')[3].Length > 0, "the row names the session: " + rows[0]);
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.policy_acknowledgment WHERE session_id IS NULL"));
    }

    [Fact] // FX16-27-AC3 (negative, pin): a session declared shared: 403 policy_ack_shared_device, one identity.policyack.refused row, no acknowledgment row
    public async Task FX16_27_AC3_GivenSharedSession_WhenAcknowledged_Then403AndOneRefusal()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-ps3");
        var doc = await PolicyAsync(fx, w.X);
        var shared = await SignInAgainAsync(fx, w.X, w.Dana, shared: true);
        var before = await R9Calc.AuditAsync(fx, w.X.Org, AckRefused);
        await R9Calc.RefusedAsync(await AckAsync(shared, doc, 1, await FileHashAsync(fx, w.X.Org, doc, 1)), 403, SharedDevice, null, "shared-device session");
        Assert.Equal(before + 1, await R9Calc.AuditAsync(fx, w.X.Org, AckRefused));
        Assert.Empty(await AckRowsAsync(fx, w.X.Org, w.Dana.Id, doc));
    }

    [Fact] // FX16-27-AC4 (isolation): Bravo's context inserting a row naming Alpha's document and person is refused (WW001 from the trigger under RLS, or 42501/23503), Bravo's route acknowledgment of Alpha's document is the unknown-id 404; nothing is written in either organization
    public async Task FX16_27_AC4_GivenBravo_WhenInsertingOrAcknowledgingAlphaDocument_ThenRefused()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-ps4");
        var doc = await PolicyAsync(fx, w.X);
        var b = await R15c.WorldAsync(fx, "r16-r4-ps4b");
        var bravoSession = await PersonalSessionAsync(b.X.Org, b.Dana.Id);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(b.X.Org, c => Sql.ExecAsync(c, """
            INSERT INTO app.policy_acknowledgment (org_id, id, user_id, document_id, revision_id, revision_no, document_kind_code, document_title, file_sha256,
                                                   signer_name_printed, session_id, acknowledged_at, created_by, updated_by)
            VALUES (@o, @i, @u, @d, @r, 1, 'esign_policy', 'E-signature policy', repeat('a', 64), 'Bravo Dana', @s, now(), @u, @u)
            """, ("o", b.X.Org), ("i", Guid.CreateVersion7()), ("u", b.Dana.Id), ("d", doc), ("r", Guid.CreateVersion7()), ("s", bravoSession)), commit: true));
        Assert.True(ex is PostgresException { SqlState: "WW001" or PostgresErrorCodes.InsufficientPrivilege or PostgresErrorCodes.ForeignKeyViolation },
            $"Bravo cannot acknowledge Alpha's document: {(ex as PostgresException)?.SqlState} {ex?.Message}");
        var hash = await FileHashAsync(fx, w.X.Org, doc, 1);
        var random = await R15.NotFoundAsync(await AckAsync(b.X.AdminA, Guid.CreateVersion7(), 1, hash), "random document");
        Assert.Equal(random, await R15.NotFoundAsync(await AckAsync(b.X.AdminA, doc, 1, hash), "Bravo acknowledges Alpha's policy"));
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.policy_acknowledgment"));
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.policy_acknowledgment"));
        Assert.Equal(HttpStatusCode.OK, (await w.Dana.Client.GetAsync(Pending)).StatusCode); // control: Alpha's own read works
    }
}
