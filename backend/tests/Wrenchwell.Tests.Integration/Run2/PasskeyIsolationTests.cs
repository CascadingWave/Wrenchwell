using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round C, C-02 passkeys, migration M026 (Database Engineer). app.passkey at the database floor: as ww_app with
/// organization A's context, organization B's passkey cannot be read, updated or inserted (PLT-10, Stack Rules section 2),
/// each refusal paired with a negative control proving the same probe reaches the row when RLS does not stand in the way
/// (B's own context, and an un-isolated copy of the table as in RowLevelSecurityTests NC-2). Also: the M026 columns take
/// their defaults, round-trip through the EF mapping, and a credential id is unique across organizations
/// (ux_passkey_credential_global). Each test seeds its own user, factor and passkey (synthetic data only).
/// </summary>
public sealed class PasskeyIsolationTests(TestDatabase fx)
{
    private Guid A => fx.Alpha.OrgId;

    private Guid B => fx.Bravo.OrgId;

    private const string InsertFactor = """
        INSERT INTO app.mfa_factor (org_id, id, user_id, kind, label, enrolled_at, verified_at, active, created_by, updated_by)
        VALUES (@o, uuidv7(), @u, 'passkey', 'M026 isolation probe', now(), now(), true, @a, @a) RETURNING id
        """;

    private const string InsertPasskey = """
        INSERT INTO app.passkey (org_id, id, mfa_factor_id, credential_id, public_key, registered_at, created_by, updated_by)
        VALUES (@o, uuidv7(), @f, @cred, @pk, now(), @a, @a)
        """;

    private sealed record SeededPasskey(Guid OrgId, Guid UserId, Guid FactorId, Guid PasskeyId, byte[] CredentialId);

    private static byte[] NewCredentialId() => RandomNumberGenerator.GetBytes(32);

    /// <summary>A fresh user in the organization with one passkey factor and its passkey row (committed, inserted from the organization's own context).</summary>
    private async Task<SeededPasskey> SeedAsync(Guid org)
    {
        var tag = Guid.NewGuid().ToString("N")[..10];
        var user = await fx.CreateUserAsync(org, "Passkey Probe " + tag, $"passkey.{tag}@example.test", BaselineRoles.Technician);
        var cred = NewCredentialId();
        var (factor, passkey) = await fx.AsAppAsync(org, async c =>
        {
            var f = await Sql.ScalarAsync<Guid>(c, InsertFactor, ("o", org), ("u", user), ("a", SystemActor.Id));
            var p = await Sql.ScalarAsync<Guid>(c, InsertPasskey + " RETURNING id",
                ("o", org), ("f", f), ("cred", cred), ("pk", RandomNumberGenerator.GetBytes(77)), ("a", SystemActor.Id));
            return (f, p);
        }, commit: true);
        return new SeededPasskey(org, user, factor, passkey, cred);
    }

    // ---------------------------------------------------------------- read

    [Fact] // PLT-10 AC1: A cannot read B's passkey (by id or by credential id); control: B's own context reads the same row
    public async Task GivenContextA_WhenReadingOrgBPasskey_ThenNoRow_AndContextBSeesIt()
    {
        var b = await SeedAsync(B);
        const string ById = "SELECT count(*) FROM app.passkey WHERE id = @id";
        const string ByCredential = "SELECT count(*) FROM app.passkey WHERE credential_id = @cred";

        var (asAById, asAByCred, asAOrgB) = await fx.AsAppAsync(A, async c => (
            await Sql.ScalarAsync<long>(c, ById, ("id", b.PasskeyId)),
            await Sql.ScalarAsync<long>(c, ByCredential, ("cred", b.CredentialId)),
            await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.passkey WHERE org_id = @b", ("b", B))));
        Assert.Equal(0, asAById);
        Assert.Equal(0, asAByCred);
        Assert.Equal(0, asAOrgB);

        // negative control: the identical probes find the row from B's own context (the zeros above are RLS, not a bad probe)
        var (asBById, asBByCred) = await fx.AsAppAsync(B, async c => (
            await Sql.ScalarAsync<long>(c, ById, ("id", b.PasskeyId)),
            await Sql.ScalarAsync<long>(c, ByCredential, ("cred", b.CredentialId))));
        Assert.Equal(1, asBById);
        Assert.Equal(1, asBByCred);
    }

    /// <summary>
    /// NC-2 pattern: a copy of app.passkey without RLS holds A's and B's rows. As ww_app with context A the copy LEAKS
    /// B's passkey (the test requires that leak to be seen), while the real table shows none of it.
    /// </summary>
    [Fact]
    public async Task GivenCopyWithoutRls_WhenReadWithContextA_ThenCopyLeaksOrgBPasskey_ButRealTableDoesNot()
    {
        var b = await SeedAsync(B);
        await SeedAsync(A);
        const string Copy = "test_support.passkey_m026_copy";
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            await Sql.ExecAsync(owner, "CREATE SCHEMA IF NOT EXISTS test_support");
            await Sql.ExecAsync(owner, "GRANT USAGE ON SCHEMA test_support TO ww_app");
            await Sql.ExecAsync(owner, $"DROP TABLE IF EXISTS {Copy}");
            await Sql.ExecAsync(owner, $"CREATE TABLE {Copy} AS SELECT * FROM app.passkey WITH NO DATA");
            await Sql.ExecAsync(owner, $"GRANT SELECT, INSERT ON {Copy} TO ww_app");
        }

        try
        {
            foreach (var org in new[] { A, B })
            {
                await fx.AsAppAsync(org, c => Sql.ExecAsync(c, $"INSERT INTO {Copy} SELECT * FROM app.passkey"), commit: true);
            }

            var (copyB, realB, realOwn) = await fx.AsAppAsync(A, async c => (
                await Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM {Copy} WHERE id = @id", ("id", b.PasskeyId)),
                await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.passkey WHERE id = @id", ("id", b.PasskeyId)),
                await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.passkey")));

            Assert.True(copyB == 1, "negative control: the copy without RLS must leak B's passkey; if it does not, the probe proves nothing.");
            Assert.Equal(0, realB);
            Assert.True(realOwn > 0, "context A must see A's own passkeys in the real table");
        }
        finally
        {
            await using var owner = await fx.OpenAsync(DbRole.Owner);
            await Sql.ExecAsync(owner, $"DROP TABLE IF EXISTS {Copy}");
        }
    }

    // ---------------------------------------------------------------- update

    [Fact] // PLT-10 AC1: A's UPDATE aimed at B's passkey changes nothing; control: the same UPDATE from B's context changes the row (rolled back)
    public async Task GivenContextA_WhenUpdatingOrgBPasskey_ThenNothingChanges_AndContextBCanUpdateIt()
    {
        var b = await SeedAsync(B);
        const string Update = "UPDATE app.passkey SET sign_count = sign_count + 1, backed_up = true, updated_by = @a, row_version = row_version + 1 WHERE id = @id";

        var fromA = await fx.AsAppAsync(A, c => Sql.ExecAsync(c, Update, ("a", SystemActor.Id), ("id", b.PasskeyId)), commit: true);
        Assert.Equal(0, fromA);

        var fromB = await fx.AsAppAsync(B, c => Sql.ExecAsync(c, Update, ("a", SystemActor.Id), ("id", b.PasskeyId)));
        Assert.Equal(1, fromB);

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("0|False", (await Sql.RowsAsync(super, "SELECT sign_count, backed_up FROM app.passkey WHERE id = @id", ("id", b.PasskeyId))).Single());
    }

    // ---------------------------------------------------------------- insert

    [Fact] // PLT-10 AC1: inserting a passkey for B under A's context raises 42501; control: the identical insert under B's context succeeds (rolled back)
    public async Task GivenContextA_WhenInsertingPasskeyForOrgB_ThenRaises42501_AndContextBCanInsertIt()
    {
        var b = await SeedAsync(B);

        // a second factor of B's user, so that the control insert does not collide with uq_passkey_factor
        var spareFactor = await fx.AsAppAsync(B, c => Sql.ScalarAsync<Guid>(c, InsertFactor, ("o", B), ("u", b.UserId), ("a", SystemActor.Id)), commit: true);

        var cred = NewCredentialId();
        (string, object?)[] args = [("o", B), ("f", spareFactor), ("cred", cred), ("pk", RandomNumberGenerator.GetBytes(77)), ("a", SystemActor.Id)];

        var ex = await fx.AsAppAsync(A, c => Sql.RaisesAsync(c, InsertPasskey, args));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        var fromB = await fx.AsAppAsync(B, c => Sql.ExecAsync(c, InsertPasskey, args));
        Assert.Equal(1, fromB);

        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.passkey WHERE credential_id = @cred", ("cred", cred)));
    }

    // ---------------------------------------------------------------- M026: global credential uniqueness

    [Fact] // M026: a credential id is unique across organizations (ux_passkey_credential_global); control: a new credential id inserts (rolled back)
    public async Task GivenOrgBCredential_WhenOrgAInsertsTheSameCredentialId_ThenRaises23505_AndANewIdInserts()
    {
        var b = await SeedAsync(B);
        var a = await SeedAsync(A);
        var spareFactor = await fx.AsAppAsync(A, c => Sql.ScalarAsync<Guid>(c, InsertFactor, ("o", A), ("u", a.UserId), ("a", SystemActor.Id)), commit: true);

        (string, object?)[] Args(byte[] cred) => [("o", A), ("f", spareFactor), ("cred", cred), ("pk", RandomNumberGenerator.GetBytes(77)), ("a", SystemActor.Id)];

        var ex = await fx.AsAppAsync(A, c => Sql.RaisesAsync(c, InsertPasskey, Args(b.CredentialId)));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal("ux_passkey_credential_global", ex.ConstraintName);

        Assert.Equal(1, await fx.AsAppAsync(A, c => Sql.ExecAsync(c, InsertPasskey, Args(NewCredentialId()))));
    }

    // ---------------------------------------------------------------- M026: columns, defaults and EF mapping

    [Fact] // M026: a row inserted without the new columns takes their defaults; the EF mapping reads and writes all five
    public async Task GivenSeededPasskey_WhenReadAndWrittenThroughEf_ThenM026ColumnsRoundTrip()
    {
        var b = await SeedAsync(B);

        var before = await fx.RunAsync(B, sp => sp.GetRequiredService<AppDbContext>().Set<Passkey>().AsNoTracking().SingleAsync(x => x.Id == b.PasskeyId));
        Assert.Empty(before.Transports);
        Assert.Null(before.Aaguid);
        Assert.False(before.BackupEligible);
        Assert.False(before.BackedUp);
        Assert.False(before.UvInitialized);

        var aaguid = Guid.NewGuid();
        await fx.RunAsync(B, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var row = await db.Set<Passkey>().SingleAsync(x => x.Id == b.PasskeyId);
            row.Transports = ["usb", "nfc", "hybrid"];
            row.Aaguid = aaguid;
            row.BackupEligible = true;
            row.BackedUp = true;
            row.UvInitialized = true;
            await db.SaveChangesAsync();
            return true;
        });

        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            var stored = (await Sql.RowsAsync(super,
                "SELECT array_to_string(transports, ','), aaguid::text, backup_eligible, backed_up, uv_initialized FROM app.passkey WHERE id = @id",
                ("id", b.PasskeyId))).Single();
            Assert.Equal($"usb,nfc,hybrid|{aaguid}|True|True|True", stored);
        }

        // the EF read from A's scope does not see B's passkey (application filter and RLS together)
        var fromA = await fx.RunAsync(A, sp => sp.GetRequiredService<AppDbContext>().Set<Passkey>().AsNoTracking().CountAsync(x => x.Id == b.PasskeyId));
        Assert.Equal(0, fromA);
    }

    // ---------------------------------------------------------------- M026: catalog unchanged where it must be

    [Fact] // M026 adds no grant and leaves RLS as it was: ENABLE + FORCE, ww_tenant_isolation, no DELETE for ww_app; the global index is unique
    public async Task GivenM026_WhenReadingTheCatalog_ThenRlsAndGrantsAreUnchanged_AndTheGlobalIndexIsUnique()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = (await Sql.RowsAsync(owner, """
            SELECT c.relrowsecurity, c.relforcerowsecurity,
                   (SELECT string_agg(polname, ',' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid),
                   has_table_privilege('ww_app', c.oid, 'SELECT'), has_table_privilege('ww_app', c.oid, 'INSERT'),
                   has_table_privilege('ww_app', c.oid, 'UPDATE'), has_table_privilege('ww_app', c.oid, 'DELETE'),
                   has_table_privilege('ww_app', c.oid, 'TRUNCATE'),
                   (SELECT i.indisunique FROM pg_index i JOIN pg_class ic ON ic.oid = i.indexrelid
                     WHERE i.indrelid = c.oid AND ic.relname = 'ux_passkey_credential_global'),
                   (SELECT count(*) FROM pg_constraint WHERE conrelid = c.oid AND conname = 'uq_passkey_credential')
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'app' AND c.relname = 'passkey'
            """)).Single();
        Assert.Equal("True|True|ww_tenant_isolation|True|True|True|False|False|True|1", row);
    }
}
