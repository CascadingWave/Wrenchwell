using System.Security.Cryptography;
using System.Text;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R2b, CO-R7-15 CSE-26a: the contact email hash in audit payloads becomes HMAC-SHA256 keyed by a per-organization
/// key, first 12 hex digits (lower case) of HMAC(key, UTF-8 of the trimmed, lower-cased email). Seams assumed (entry + Gate 3):
/// column platform.organization.identifier_hash_key bytea NOT NULL (32 random bytes, backfilled); SECURITY DEFINER function
/// platform.org_identifier_hash_key() RETURNS bytea answering the key of current_setting('app.org_id') only (owner ww_owner,
/// search_path ending pg_temp, EXECUTE revoked from PUBLIC and granted to ww_app). ww_app has no SELECT on the key column, and
/// (Orchestrator ruling Q1) ww_operator loses table-level SELECT on platform.organization for a column list without the key.
/// Audit rows already written are not rewritten (not asserted: no old row exists in a fresh test database).
/// </summary>
public sealed class R2bAuditHashTests(TestDatabase fx)
{
    private const string KeyFn = "platform.org_identifier_hash_key()";

    private static string Unsalted(string email) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())))[..12];

    private static string Keyed(byte[] key, string email) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())))[..12];

    private async Task<byte[]> KeyAsync(Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var cmd = new Npgsql.NpgsqlCommand("SELECT identifier_hash_key FROM platform.organization WHERE id = @o", super);
        cmd.Parameters.AddWithValue("o", org);
        return (byte[])(await cmd.ExecuteScalarAsync())!;
    }

    private Task<string> SubmittedFieldAsync(Guid org, Guid request, string path) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            $"SELECT coalesce(new_value #>> '{{{path}}}', '<absent>') FROM audit.audit_event WHERE action = 'requests.request.submitted' AND entity_id = @e LIMIT 1", ("e", request)));

    // ================================================================================================================ AC4

    [Fact] // CO-R7-15-AC4 (red): the same contact email submitting a request in organizations A and B: contact_email_hash is 12 hex digits, differs between A and B, is not the unsalted SHA-256 prefix (RED today: it is) and equals HMAC-SHA256(org key, email) prefix; a staff-entered request writes the keyed form in entered_for.email_hash
    public async Task CO_R7_15_AC4_GivenSameEmailInTwoOrganizations_WhenSubmitted_ThenKeyedPerOrganizationHash()
    {
        var a = await Tq.SetupAsync(fx, "r7-2b-hash-a");
        var b = await Tq.SetupAsync(fx, "r7-2b-hash-b");
        var email = $"Same.Contact.{Guid.NewGuid():N}"[..28] + "@example.test";
        await using var sinkA = new SmtpSink();
        var ka = await Tq.PublicRequestAsync(fx, a, sinkA, await Tq.OpenLinkAsync(a, sinkA), email: email, confirm: false);
        await using var sinkB = new SmtpSink();
        var kb = await Tq.PublicRequestAsync(fx, b, sinkB, await Tq.OpenLinkAsync(b, sinkB), email: email, confirm: false);

        var ha = await SubmittedFieldAsync(a.Org, ka.Id, "contact_email_hash");
        var hb = await SubmittedFieldAsync(b.Org, kb.Id, "contact_email_hash");

        Assert.Matches("^[0-9a-f]{12}$", ha);
        Assert.Matches("^[0-9a-f]{12}$", hb);
        Assert.NotEqual(Unsalted(email), ha); // RED today: the unsalted prefix
        Assert.NotEqual(ha, hb);
        Assert.Equal(Keyed(await KeyAsync(a.Org), email), ha);
        Assert.Equal(Keyed(await KeyAsync(b.Org), email), hb);

        var forEmail = $"caller.{Guid.NewGuid():N}"[..20] + "@example.test";
        var staff = WoQa.Id(await RqQa.StaffCreateOkAsync(a.Admin, RqQa.StaffRequest(a.R, enteredFor: new { name = "Cal Caller", email = forEmail })));
        var hs = await SubmittedFieldAsync(a.Org, staff, "entered_for,email_hash");
        Assert.NotEqual(Unsalted(forEmail), hs);
        Assert.Equal(Keyed(await KeyAsync(a.Org), forEmail), hs);
    }

    [Fact] // CO-R7-15-AC4 (key custody, red): identifier_hash_key exists (bytea, NOT NULL, 32 bytes, distinct per organization); ww_app and (ruling Q1) ww_operator cannot SELECT it (42501) and hold no table-level SELECT on platform.organization; ww_operator still reads the other columns
    public async Task CO_R7_15_AC4_GivenKeyColumn_WhenReadByAppOrOperator_ThenPermissionDenied()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("bytea|NO", Assert.Single(await Sql.RowsAsync(super, """
            SELECT data_type || '|' || is_nullable FROM information_schema.columns
            WHERE table_schema = 'platform' AND table_name = 'organization' AND column_name = 'identifier_hash_key'
            """)));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM platform.organization WHERE identifier_hash_key IS NULL OR length(identifier_hash_key) <> 32"));
        Assert.Equal(await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM platform.organization"),
            await Sql.ScalarAsync<long>(super, "SELECT count(DISTINCT identifier_hash_key) FROM platform.organization"));

        foreach (var role in new[] { "ww_app", "ww_operator" })
        {
            Assert.False(await Sql.ScalarAsync<bool>(super, "SELECT has_column_privilege(@r, 'platform.organization', 'identifier_hash_key', 'SELECT')", ("r", role)), $"{role} can read the key column");
            Assert.False(await Sql.ScalarAsync<bool>(super, "SELECT has_table_privilege(@r, 'platform.organization', 'SELECT')", ("r", role)), $"{role} holds table-level SELECT on platform.organization");
        }

        var app = await fx.AsAppAsync(fx.Alpha.OrgId, c => Sql.RaisesAsync(c, "SELECT identifier_hash_key FROM platform.organization"));
        Assert.Equal("42501", app.SqlState);

        await using var op = await fx.OpenAsync(DbRole.Operator);
        Assert.Equal("42501", (await Sql.RaisesAsync(op, "SELECT identifier_hash_key FROM platform.organization")).SqlState);
        await using var op2 = await fx.OpenAsync(DbRole.Operator);
        Assert.True(await Sql.ScalarAsync<long>(op2, "SELECT count(*) FROM (SELECT id, code, name FROM platform.organization) o") >= 2, "the operator still reads the registry columns");
    }

    [Fact] // CO-R7-15-AC4 (definer, red): platform.org_identifier_hash_key() called by ww_app answers the CURRENT organization's key only (A's key in A's context, B's in B's); SECURITY DEFINER owned by ww_owner, search_path ending pg_temp, EXECUTE for ww_app and not for ww_operator (PUBLIC revoked)
    public async Task CO_R7_15_AC4_GivenDefinerFunction_WhenCalledPerOrganization_ThenOnlyThatOrganizationsKey()
    {
        var keyA = await KeyAsync(fx.Alpha.OrgId);
        var keyB = await KeyAsync(fx.Bravo.OrgId);
        Assert.NotEqual(keyA, keyB);

        var gotA = await fx.AsAppAsync(fx.Alpha.OrgId, async c =>
        {
            await using var cmd = new Npgsql.NpgsqlCommand($"SELECT {KeyFn}", c);
            return (byte[])(await cmd.ExecuteScalarAsync())!;
        });
        var gotB = await fx.AsAppAsync(fx.Bravo.OrgId, async c =>
        {
            await using var cmd = new Npgsql.NpgsqlCommand($"SELECT {KeyFn}", c);
            return (byte[])(await cmd.ExecuteScalarAsync())!;
        });
        Assert.Equal(keyA, gotA);
        Assert.Equal(keyB, gotB);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var meta = Assert.Single(await Sql.RowsAsync(super, """
            SELECT p.prosecdef || '|' || pg_get_userbyid(p.proowner) || '|' || array_to_string(p.proconfig, ';') || '|'
                   || has_function_privilege('ww_app', p.oid, 'EXECUTE') || '|' || has_function_privilege('ww_operator', p.oid, 'EXECUTE')
            FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'platform' AND p.proname = 'org_identifier_hash_key'
            """)).Split('|');
        Assert.Equal("true", meta[0], ignoreCase: true); // Developer (disclosed): Postgres ::text gives "true"
        Assert.Equal("ww_owner", meta[1]);
        Assert.Matches(@"search_path=.*pg_temp\s*$", meta[2]);
        Assert.Equal("true", meta[3], ignoreCase: true); // Developer (disclosed): Postgres ::text gives "true"
        Assert.Equal("false", meta[4], ignoreCase: true); // Developer (disclosed): Postgres ::text gives "false"
    }
}
