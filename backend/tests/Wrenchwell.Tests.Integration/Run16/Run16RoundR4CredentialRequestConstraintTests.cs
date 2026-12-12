using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-26 (ruling RS-R16-26; migration M291, 20261204000291_M291_CredentialRequestAndPolicyAckGuards): the database backstop of the
/// two-person floor. app.credential_reset_request carries ck_credential_reset_request_unlock_signer CHECK (kind &lt;&gt; 'signing_unlock' OR
/// target_is_signer) NOT VALID: every new row (and every later update) is checked, existing rows are not re-scanned (pg_constraint.convalidated
/// false). M267's ck_credential_reset_request_second_admin is unchanged. Inserts run as ww_app inside the organization's tenant context and are rolled
/// back. Red first: AC2 (the signing_unlock insert with target_is_signer false is accepted today; the constraint does not exist).
/// </summary>
public sealed class Run16RoundR4CredentialRequestConstraintTests(TestDatabase fx)
{
    public const string Constraint = "ck_credential_reset_request_unlock_signer";

    private const string InsertSql = """
        INSERT INTO app.credential_reset_request (org_id, id, target_user_id, kind, reason, requested_by, target_is_signer, expires_at, created_by, updated_by)
        VALUES (@o, @i, @t, @k, 'Signing disabled after five failed attempts (QA)', @b, @s, now() + interval '72 hours', @b, @b)
        """;

    private static (string, object?)[] Args(Guid org, Guid target, Guid by, string kind, bool signer) =>
        [("o", org), ("i", Guid.CreateVersion7()), ("t", target), ("k", kind), ("b", by), ("s", signer)];

    [Fact] // FX16-26-AC2 (negative, red first: accepted today): a signing_unlock row with target_is_signer false is refused by the database (23514 ck_credential_reset_request_unlock_signer)
    public async Task FX16_26_AC2_GivenSigningUnlockAsNonSigner_WhenInserted_Then23514()
    {
        var w = await Part11Async(fx, "r16-r4-cc2");
        var ex = await fx.AsAppAsync(w.X.Org, c => R9Calc.TryAsync(c, InsertSql, Args(w.X.Org, w.Dana.Id, w.X.AdminAId, "signing_unlock", false)));
        Assert.True(ex is not null, "a signing unlock stored as non-signer is refused");
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex!.SqlState);
        Assert.Equal(Constraint, ex.ConstraintName);
        Assert.Equal(0L, await ReqRowsAsync(fx, w.X.Org, w.Dana.Id));
    }

    [Fact] // FX16-26-AC2 (owner too): the CHECK binds the owner's insert as well (not a grant)
    public async Task FX16_26_AC2_GivenSigningUnlockAsNonSignerByOwner_WhenInserted_Then23514()
    {
        var w = await Part11Async(fx, "r16-r4-cc2o");
        var ex = await Record.ExceptionAsync(() => fx.SuperExecAsync(InsertSql, Args(w.X.Org, w.Dana.Id, w.X.AdminAId, "signing_unlock", false)));
        Assert.True(ex is PostgresException { SqlState: PostgresErrorCodes.CheckViolation } p && p.ConstraintName == Constraint,
            $"expected 23514 {Constraint}, got {(ex as PostgresException)?.SqlState} {(ex as PostgresException)?.ConstraintName} {ex?.Message}");
        Assert.Equal(0L, await ReqRowsAsync(fx, w.X.Org, w.Dana.Id));
    }

    [Fact] // FX16-26-AC2 (control): the legal signing_unlock insert (target_is_signer true) and a non-signer second_factor_reset (false) both pass the CHECK
    public async Task FX16_26_AC2_GivenLegalRows_WhenInserted_ThenAccepted()
    {
        var w = await Part11Async(fx, "r16-r4-cc2c");
        var unlock = await fx.AsAppAsync(w.X.Org, c => R9Calc.TryAsync(c, InsertSql, Args(w.X.Org, w.Dana.Id, w.X.AdminAId, "signing_unlock", true)));
        Assert.True(unlock is null, $"signing_unlock with target_is_signer true: {unlock?.SqlState} {unlock?.ConstraintName} {unlock?.MessageText}");
        var other = await fx.AsAppAsync(w.X.Org, c => R9Calc.TryAsync(c, InsertSql, Args(w.X.Org, w.Marcus.Id, w.X.AdminAId, SecondFactorReset, false)));
        Assert.True(other is null, $"another kind stored as non-signer is not this CHECK's business: {other?.SqlState} {other?.ConstraintName} {other?.MessageText}");
    }

    [Fact] // FX16-26 migration (red first): the constraint exists on app.credential_reset_request, is NOT VALID (convalidated false, M291 does not scan old rows) and its definition is the signing_unlock rule; M267's second_admin CHECK is still there
    public async Task FX16_26_Migration_GivenM291_WhenCatalogRead_ThenNotValidCheckExists()
    {
        var rows = await fx.AsAppAsync(null, c => Sql.RowsAsync(c, """
            SELECT conname, contype::text, convalidated::text, pg_get_constraintdef(oid)
            FROM pg_constraint WHERE conrelid = 'app.credential_reset_request'::regclass AND conname IN (@a, 'ck_credential_reset_request_second_admin') ORDER BY conname
            """, ("a", Constraint)));
        var mine = rows.SingleOrDefault(r => r.StartsWith(Constraint + "|", StringComparison.Ordinal));
        Assert.True(mine is not null, "M291 adds " + Constraint + ": " + string.Join(" || ", rows));
        var parts = mine!.Split('|');
        Assert.Equal("c", parts[1]);
        Assert.Equal("False", parts[2], ignoreCase: true);
        Assert.Contains("signing_unlock", parts[3], StringComparison.Ordinal);
        Assert.Contains("target_is_signer", parts[3], StringComparison.Ordinal);
        Assert.Contains("NOT VALID", parts[3], StringComparison.Ordinal);
        Assert.Contains(rows, r => r.StartsWith("ck_credential_reset_request_second_admin|", StringComparison.Ordinal));
    }

    [Fact] // FX16-26-AC4 (isolation): Alpha's legal signing_unlock row copied under Bravo's tenant context is refused by the policy (42501) or the composite keys; Bravo's application role sees none of Alpha's rows
    public async Task FX16_26_AC4_GivenBravoContext_WhenInsertingAlphaRequest_ThenRefused()
    {
        var a = await Part11Async(fx, "r16-r4-cc4");
        var b = await Part11Async(fx, "r16-r4-cc4b");
        var id = await InsertRequestAsync(fx, a.X.Org, a.Dana.Id, a.X.AdminAId);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(b.X.Org, c => Sql.ExecAsync(c, InsertSql, Args(a.X.Org, a.Marcus.Id, a.X.AdminAId, "signing_unlock", true)), commit: true));
        Assert.True(ex is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege or PostgresErrorCodes.ForeignKeyViolation },
            $"Bravo cannot write Alpha's request: {(ex as PostgresException)?.SqlState} {ex?.Message}");
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.credential_reset_request WHERE id = @i", ("i", id)));
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.credential_reset_request WHERE id = @i", ("i", id)));
    }
}
