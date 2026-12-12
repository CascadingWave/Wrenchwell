using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round D, C-01 SAML, migration M027 (Database Engineer). app.saml_assertion_seen at the database floor: as ww_app
/// with organization A's context, organization B's rows cannot be read, inserted or deleted (PLT-10, Stack Rules section 2),
/// each refusal paired with a negative control proving the same probe reaches the row from B's own context (and an
/// un-isolated copy of the table leaks, as in RowLevelSecurityTests NC-2). Also: (org, provider, kind, value) is unique,
/// ww_app holds no UPDATE and the table rejects an UPDATE even from a role that bypasses RLS, and the M027 columns and
/// ck_identity_provider_saml_fields on app.identity_provider behave. Each test seeds its own disabled provider and rows in
/// organizations of its own (synthetic data only), so Alpha and Bravo are never touched.
/// </summary>
public sealed class SamlAssertionSeenIsolationTests(TestDatabase fx)
{
    private const string InsertProvider = """
        INSERT INTO app.identity_provider (org_id, id, name, protocol, issuer, authorization_endpoint, client_id, client_secret_enc,
                                           saml_idp_certificates, saml_name_id_format, created_by, updated_by)
        VALUES (@o, uuidv7(), 'M027 probe IdP', 'saml2', @issuer, 'https://idp.example.test/sso', 'https://sp.example.test/saml/probe',
                '\x00'::bytea, '-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----',
                'urn:oasis:names:tc:SAML:2.0:nameid-format:persistent', @a, @a)
        RETURNING id
        """;

    private const string InsertSeen = """
        INSERT INTO app.saml_assertion_seen (org_id, id, identity_provider_id, kind, value, expires_at, seen_at, created_by, updated_by)
        VALUES (@o, uuidv7(), @p, @k, @v, now() + interval '10 minutes', now(), @a, @a)
        """;

    private sealed record Seeded(Guid OrgId, Guid ProviderId, Guid RowId, string Value);

    private async Task<(Guid A, Guid B)> OrgsAsync() =>
        ((await R2.OrgAsync(fx, "m027-iso-a")).Org.OrgId, (await R2.OrgAsync(fx, "m027-iso-b")).Org.OrgId);

    private static string NewValue() => "_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>A fresh disabled saml2 provider in the organization with one consumed assertion ID (committed, from the organization's own context).</summary>
    private async Task<Seeded> SeedAsync(Guid org)
    {
        var value = NewValue();
        var (provider, row) = await fx.AsAppAsync(org, async c =>
        {
            var p = await Sql.ScalarAsync<Guid>(c, InsertProvider, ("o", org), ("issuer", "https://idp.example.test/" + value), ("a", SystemActor.Id));
            var r = await Sql.ScalarAsync<Guid>(c, InsertSeen + " RETURNING id",
                ("o", org), ("p", p), ("k", "assertion"), ("v", value), ("a", SystemActor.Id));
            return (p, r);
        }, commit: true);
        return new Seeded(org, provider, row, value);
    }

    private async Task<long> SuperCountAsync(Guid id)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.saml_assertion_seen WHERE id = @id", ("id", id));
    }

    // ---------------------------------------------------------------- read

    [Fact] // PLT-10 AC1: A cannot read B's row (by id, by value, by org); no context sees nothing; control: B's own context reads it
    public async Task GivenContextA_WhenReadingOrgBRow_ThenNoRow_AndContextBSeesIt()
    {
        var (a, bOrg) = await OrgsAsync();
        var b = await SeedAsync(bOrg);
        const string ById = "SELECT count(*) FROM app.saml_assertion_seen WHERE id = @id";
        const string ByValue = "SELECT count(*) FROM app.saml_assertion_seen WHERE value = @v";

        var (aById, aByValue, aByOrg) = await fx.AsAppAsync(a, async c => (
            await Sql.ScalarAsync<long>(c, ById, ("id", b.RowId)),
            await Sql.ScalarAsync<long>(c, ByValue, ("v", b.Value)),
            await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.saml_assertion_seen WHERE org_id = @b", ("b", bOrg))));
        Assert.Equal(0, aById);
        Assert.Equal(0, aByValue);
        Assert.Equal(0, aByOrg);
        Assert.Equal(0, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.saml_assertion_seen")));

        // negative control: the identical probes find the row from B's own context (the zeros above are RLS, not a bad probe)
        var (bById, bByValue) = await fx.AsAppAsync(bOrg, async c => (
            await Sql.ScalarAsync<long>(c, ById, ("id", b.RowId)),
            await Sql.ScalarAsync<long>(c, ByValue, ("v", b.Value))));
        Assert.Equal(1, bById);
        Assert.Equal(1, bByValue);
    }

    /// <summary>NC-2 pattern: a copy of the table without RLS LEAKS B's row to context A (the test requires the leak), the real table does not.</summary>
    [Fact]
    public async Task GivenCopyWithoutRls_WhenReadWithContextA_ThenCopyLeaksOrgBRow_ButRealTableDoesNot()
    {
        var (a, bOrg) = await OrgsAsync();
        var b = await SeedAsync(bOrg);
        await SeedAsync(a);
        const string Copy = "test_support.saml_assertion_seen_m027_copy";
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            await Sql.ExecAsync(owner, "CREATE SCHEMA IF NOT EXISTS test_support");
            await Sql.ExecAsync(owner, "GRANT USAGE ON SCHEMA test_support TO ww_app");
            await Sql.ExecAsync(owner, $"DROP TABLE IF EXISTS {Copy}");
            await Sql.ExecAsync(owner, $"CREATE TABLE {Copy} AS SELECT * FROM app.saml_assertion_seen WITH NO DATA");
            await Sql.ExecAsync(owner, $"GRANT SELECT, INSERT ON {Copy} TO ww_app");
        }

        try
        {
            foreach (var org in new[] { a, bOrg })
            {
                await fx.AsAppAsync(org, c => Sql.ExecAsync(c, $"INSERT INTO {Copy} SELECT * FROM app.saml_assertion_seen"), commit: true);
            }

            var (copyB, realB, realOwn) = await fx.AsAppAsync(a, async c => (
                await Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM {Copy} WHERE id = @id", ("id", b.RowId)),
                await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.saml_assertion_seen WHERE id = @id", ("id", b.RowId)),
                await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.saml_assertion_seen")));

            Assert.True(copyB == 1, "negative control: the copy without RLS must leak B's row; if it does not, the probe proves nothing.");
            Assert.Equal(0, realB);
            Assert.True(realOwn > 0, "context A must see A's own rows in the real table");
        }
        finally
        {
            await using var owner = await fx.OpenAsync(DbRole.Owner);
            await Sql.ExecAsync(owner, $"DROP TABLE IF EXISTS {Copy}");
        }
    }

    // ---------------------------------------------------------------- insert

    [Fact] // PLT-10 AC1: inserting a row for B under A's context raises 42501; control: the identical insert under B's context succeeds (rolled back)
    public async Task GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501_AndContextBCanInsertIt()
    {
        var (a, bOrg) = await OrgsAsync();
        var b = await SeedAsync(bOrg);
        var value = NewValue();
        (string, object?)[] args = [("o", bOrg), ("p", b.ProviderId), ("k", "request"), ("v", value), ("a", SystemActor.Id)];

        var ex = await fx.AsAppAsync(a, c => Sql.RaisesAsync(c, InsertSeen, args));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        Assert.Equal(1, await fx.AsAppAsync(bOrg, c => Sql.ExecAsync(c, InsertSeen, args)));

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.saml_assertion_seen WHERE value = @v", ("v", value)));
    }

    // ---------------------------------------------------------------- delete (the purge)

    [Fact] // PLT-10 AC1: A's DELETE aimed at B's row removes nothing; control: the same DELETE from B's context removes it (rolled back)
    public async Task GivenContextA_WhenDeletingOrgBRow_ThenNothingRemoved_AndContextBCanDeleteIt()
    {
        var (a, bOrg) = await OrgsAsync();
        var b = await SeedAsync(bOrg);
        const string Delete = "DELETE FROM app.saml_assertion_seen WHERE id = @id";
        const string Purge = "DELETE FROM app.saml_assertion_seen WHERE org_id = @b AND expires_at > now() - interval '1 day'";

        Assert.Equal(0, await fx.AsAppAsync(a, c => Sql.ExecAsync(c, Delete, ("id", b.RowId)), commit: true));
        Assert.Equal(0, await fx.AsAppAsync(a, c => Sql.ExecAsync(c, Purge, ("b", bOrg)), commit: true));
        Assert.Equal(1, await SuperCountAsync(b.RowId));

        // negative control: B's own context deletes the row (DELETE is granted by design: the purge after expires_at)
        Assert.Equal(1, await fx.AsAppAsync(bOrg, c => Sql.ExecAsync(c, Delete, ("id", b.RowId))));
        Assert.Equal(1, await SuperCountAsync(b.RowId)); // rolled back
    }

    // ---------------------------------------------------------------- uniqueness (replay)

    [Fact] // M027: a second use of (org, provider, kind, value) raises 23505 uq_saml_assertion_seen; controls: the other kind, another provider and another organization insert
    public async Task GivenConsumedId_WhenTheSameIdIsInsertedAgain_ThenRaises23505_AndOtherKeysInsert()
    {
        var (a, bOrg) = await OrgsAsync();
        var b = await SeedAsync(bOrg);
        var otherOrg = await SeedAsync(a);
        (string, object?)[] Args(Guid org, Guid provider, string kind) => [("o", org), ("p", provider), ("k", kind), ("v", b.Value), ("a", SystemActor.Id)];

        var ex = await fx.AsAppAsync(bOrg, c => Sql.RaisesAsync(c, InsertSeen, Args(bOrg, b.ProviderId, "assertion")));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("uq_saml_assertion_seen", ex.ConstraintName);

        // controls: the same value as a request ID, under a second provider of B, and in organization A all insert (rolled back)
        Assert.Equal(1, await fx.AsAppAsync(bOrg, c => Sql.ExecAsync(c, InsertSeen, Args(bOrg, b.ProviderId, "request"))));
        var secondProvider = await fx.AsAppAsync(bOrg, async c =>
        {
            var p = await Sql.ScalarAsync<Guid>(c, InsertProvider, ("o", bOrg), ("issuer", "https://idp2.example.test/" + b.Value), ("a", SystemActor.Id));
            return await Sql.ExecAsync(c, InsertSeen, Args(bOrg, p, "assertion"));
        });
        Assert.Equal(1, secondProvider);
        Assert.Equal(1, await fx.AsAppAsync(a, c => Sql.ExecAsync(c, InsertSeen, Args(a, otherOrg.ProviderId, "assertion"))));

        // the kind is limited to assertion and request
        var badKind = await fx.AsAppAsync(bOrg, c => Sql.RaisesAsync(c, InsertSeen, [("o", bOrg), ("p", b.ProviderId), ("k", "response"), ("v", NewValue()), ("a", SystemActor.Id)]));
        Assert.Equal(PostgresErrorCodes.CheckViolation, badKind.SqlState);
    }

    // ---------------------------------------------------------------- no UPDATE

    [Fact] // M027: ww_app cannot UPDATE even its own row (42501); a role that bypasses RLS is stopped by tg_reject_update (WW001); control: the row is visible to the same context
    public async Task GivenOwnRow_WhenUpdated_ThenRefusedForWwApp_AndRejectedByTrigger()
    {
        var (_, bOrg) = await OrgsAsync();
        var b = await SeedAsync(bOrg);

        Assert.Equal(1, await fx.AsAppAsync(bOrg, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.saml_assertion_seen WHERE id = @id", ("id", b.RowId))));
        var ex = await fx.AsAppAsync(bOrg, c => Sql.RaisesAsync(c, "UPDATE app.saml_assertion_seen SET expires_at = now() + interval '1 year' WHERE id = @id", ("id", b.RowId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        await using var super = await fx.OpenAsync(DbRole.Super);
        var trig = await Sql.RaisesAsync(super, "UPDATE app.saml_assertion_seen SET expires_at = now() + interval '1 year' WHERE id = @id", ("id", b.RowId));
        Assert.Equal("WW001", trig.SqlState);
    }

    // ---------------------------------------------------------------- catalog

    [Fact] // M027: ENABLE + FORCE, ww_tenant_isolation, ww_app SELECT/INSERT/DELETE and no UPDATE/TRUNCATE; reject-update and reject-truncate triggers, no reject-delete
    public async Task GivenM027_WhenReadingTheCatalog_ThenRlsGrantsAndTriggersAreAsDesigned()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = (await Sql.RowsAsync(owner, """
            SELECT c.relrowsecurity, c.relforcerowsecurity,
                   (SELECT string_agg(polname, ',' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid),
                   has_table_privilege('ww_app', c.oid, 'SELECT'), has_table_privilege('ww_app', c.oid, 'INSERT'),
                   has_table_privilege('ww_app', c.oid, 'UPDATE'), has_table_privilege('ww_app', c.oid, 'DELETE'),
                   has_table_privilege('ww_app', c.oid, 'TRUNCATE'),
                   (SELECT string_agg(tgname, ',' ORDER BY tgname) FROM pg_trigger WHERE tgrelid = c.oid AND NOT tgisinternal),
                   (SELECT count(*) FROM pg_constraint WHERE conrelid = c.oid AND conname = 'uq_saml_assertion_seen' AND contype = 'u')
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'app' AND c.relname = 'saml_assertion_seen'
            """)).Single();
        Assert.Equal("True|True|ww_tenant_isolation|True|True|False|True|False|tg_immutable_keys,tg_reject_truncate,tg_reject_update|1", row);
    }

    // ---------------------------------------------------------------- identity_provider columns and check

    [Fact] // M027: a saml2 provider needs certificates, NameID format and SSO URL (23514 ck_identity_provider_saml_fields); defaults 120 s and off; skew bounded 0..300; oidc rows unaffected
    public async Task GivenSaml2Provider_WhenRequiredFieldsMissing_ThenCheckRefuses_AndDefaultsApply()
    {
        var (_, bOrg) = await OrgsAsync();
        var b = await SeedAsync(bOrg);

        var stored = await fx.AsAppAsync(bOrg, c => Sql.RowsAsync(c,
            "SELECT saml_clock_skew_seconds, saml_sign_authn_requests, saml_metadata_xml IS NULL, token_endpoint IS NULL FROM app.identity_provider WHERE id = @id",
            ("id", b.ProviderId)));
        Assert.Equal("120|False|True|True", stored.Single());

        foreach (var column in new[] { "saml_idp_certificates", "saml_name_id_format", "authorization_endpoint" })
        {
            var ex = await fx.AsAppAsync(bOrg, c => Sql.RaisesAsync(c, $"UPDATE app.identity_provider SET {column} = NULL, row_version = row_version + 1 WHERE id = @id", ("id", b.ProviderId)));
            Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
            Assert.Equal("ck_identity_provider_saml_fields", ex.ConstraintName);
        }

        foreach (var skew in new[] { -1, 301 })
        {
            var ex = await fx.AsAppAsync(bOrg, c => Sql.RaisesAsync(c, "UPDATE app.identity_provider SET saml_clock_skew_seconds = @s, row_version = row_version + 1 WHERE id = @id", ("s", skew), ("id", b.ProviderId)));
            Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        }

        // controls: the bounds themselves are accepted, and an oidc provider without any SAML column inserts (rolled back)
        Assert.Equal(1, await fx.AsAppAsync(bOrg, c => Sql.ExecAsync(c, "UPDATE app.identity_provider SET saml_clock_skew_seconds = 300, row_version = row_version + 1 WHERE id = @id", ("id", b.ProviderId))));
        Assert.Equal(1, await fx.AsAppAsync(bOrg, c => Sql.ExecAsync(c, """
            INSERT INTO app.identity_provider (org_id, id, name, protocol, issuer, authorization_endpoint, token_endpoint, jwks_uri, client_id, client_secret_enc, created_by, updated_by)
            VALUES (@o, uuidv7(), 'M027 oidc control', 'oidc', 'https://oidc.example.test', 'https://oidc.example.test/a', 'https://oidc.example.test/t',
                    'https://oidc.example.test/j', 'client', '\x00'::bytea, @a, @a)
            """, ("o", bOrg), ("a", SystemActor.Id))));
    }

    // ---------------------------------------------------------------- EF mapping

    [Fact] // M027: SamlAssertionSeen and the IdentityProvider SAML columns round-trip through the EF mapping; A's scope sees none of B's rows
    public async Task GivenEfScope_WhenWritingAndReadingSamlRows_ThenTheyRoundTrip_AndScopeAIsBlind()
    {
        var (a, bOrg) = await OrgsAsync();
        var b = await SeedAsync(bOrg);
        var value = NewValue();
        var expires = DateTimeOffset.UtcNow.AddMinutes(12);

        await fx.RunAsync(bOrg, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Set<SamlAssertionSeen>().Add(new SamlAssertionSeen
            {
                OrgId = bOrg, Id = Guid.CreateVersion7(), IdentityProviderId = b.ProviderId, Kind = SamlAssertionSeen.KindRequest,
                Value = value, ExpiresAt = expires, SeenAt = DateTimeOffset.UtcNow,
            });
            var provider = await db.Set<IdentityProvider>().SingleAsync(x => x.Id == b.ProviderId);
            provider.SamlMetadataXml = "<EntityDescriptor entityID=\"https://idp.example.test\"/>";
            provider.SamlClockSkewSeconds = 60;
            provider.SamlSignAuthnRequests = true;
            await db.SaveChangesAsync();
            return true;
        });

        var (seen, provider) = await fx.RunAsync(bOrg, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return (await db.Set<SamlAssertionSeen>().AsNoTracking().SingleAsync(x => x.Value == value),
                    await db.Set<IdentityProvider>().AsNoTracking().SingleAsync(x => x.Id == b.ProviderId));
        });
        Assert.Equal("request", seen.Kind);
        Assert.Equal(b.ProviderId, seen.IdentityProviderId);
        Assert.Equal(expires.ToUnixTimeMilliseconds(), seen.ExpiresAt.ToUnixTimeMilliseconds());
        Assert.StartsWith("-----BEGIN CERTIFICATE-----", provider.SamlIdpCertificates, StringComparison.Ordinal);
        Assert.Equal("urn:oasis:names:tc:SAML:2.0:nameid-format:persistent", provider.SamlNameIdFormat);
        Assert.Equal(60, provider.SamlClockSkewSeconds);
        Assert.True(provider.SamlSignAuthnRequests);
        Assert.NotNull(provider.SamlMetadataXml);

        var fromA = await fx.RunAsync(a, sp => sp.GetRequiredService<AppDbContext>().Set<SamlAssertionSeen>().AsNoTracking().CountAsync(x => x.Value == value || x.Id == b.RowId));
        Assert.Equal(0, fromA);
    }
}
