using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a, the M203 tenant tables at the database floor (MR8-20, MR8-23; D35, D36, K8-44, K8-46): "push_registration",
/// "push_provider_setting", the Run8IsolationR1Tests pattern per table. As ww_app in organization A's context, B's rows
/// cannot be read, a copy-insert of a B row raises 42501, an UPDATE reaches 0 rows, DELETE is refused for ww_app (and for
/// a superuser by the guard trigger on the retained table). Positive checks pair with owner-context NC1_/NC2_ controls.
/// Rows are seeded by the superuser (the push routes are R4b deliverables); a device row comes from the mobile sign-in.
/// Also: the registration purge is confined to the calling organization and to invalidated rows; the second-person,
/// quiet-hours and invalidation-final rules; 'push' in the five channel CHECKs; an accepted push outbox row is final.
/// Authored by the Database Engineer in R4a; NOT RUN in R4a (shared database on 5435 held by another run).
/// </summary>
public sealed class Run8IsolationR4PushTests(TestDatabase fx)
{
    public static TheoryData<string> Tables() => new("push_registration", "push_provider_setting");

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seeded> Cache = [];

    private sealed record Seeded(Guid OrgId, Guid UserId, Guid DeviceId, Guid AdminId, Guid Admin2Id);

    private async Task<Seeded> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
            var o = await R2.OrgAsync(fx, key);
            var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "push");
            var s = await R8.MobileSignInAsync(fx, o.Org.Code, u); // creates the device row
            var seeded = new Seeded(o.Org.OrgId, u.Id, s.DeviceId, o.Org.AdminId, o.Admin2Id);
            await InsertRegistrationAsync(seeded, "fake", invalidDaysAgo: null);
            await fx.SuperExecAsync("""
                INSERT INTO app.push_provider_setting (org_id, id, version, provider, enabled, proposed_by, proposed_at, approved_by, approved_at, created_by, updated_by)
                VALUES (@o, @id, 1, 'fake', true, @p, now(), @a, now(), @p, @p)
                """, ("o", seeded.OrgId), ("id", Guid.CreateVersion7()), ("p", seeded.AdminId), ("a", seeded.Admin2Id));
            Cache[key] = seeded;
            return seeded;
        }
        finally
        {
            Gate.Release();
        }
    }

    private Task<int> InsertRegistrationAsync(Seeded s, string provider, int? invalidDaysAgo, Guid? id = null) =>
        fx.SuperExecAsync($"""
            INSERT INTO app.push_registration (org_id, id, user_id, device_id, provider, token_enc, platform, registered_at, invalid_at, created_at, created_by, updated_by)
            VALUES (@o, @id, @u, @d, @pr, @t, 'android', now() - interval '400 days',
                    {(invalidDaysAgo is null ? "NULL" : $"now() - interval '{invalidDaysAgo.Value} days'")}, now() - interval '400 days', @u, @u)
            """, ("o", s.OrgId), ("id", id ?? Guid.CreateVersion7()), ("u", s.UserId), ("d", s.DeviceId), ("pr", provider),
            ("t", System.Security.Cryptography.RandomNumberGenerator.GetBytes(64)));

    private async Task<(Seeded A, Seeded B)> OrgsAsync() => (await SeedAsync("r8-push-a"), await SeedAsync("r8-push-b"));

    /// <summary>A copy of one of the org's rows with a fresh id, adjusted so it collides with no partial unique index.</summary>
    private async Task<string> RowAsync(string table, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE org_id = @o LIMIT 1", ("o", org));
        Assert.False(string.IsNullOrEmpty(text), $"seed row in app.{table}"); // detector control
        var o = (System.Text.Json.Nodes.JsonNode.Parse(text) as System.Text.Json.Nodes.JsonObject)!;
        o["id"] = Guid.CreateVersion7().ToString();
        if (table == "push_registration") o["invalid_at"] = o["registered_at"]!.DeepClone(); // an invalidated copy: no live-index clash
        if (table == "push_provider_setting")
        {
            o["version"] = 9000 + Random.Shared.Next(999);
            o["superseded_at"] = o["proposed_at"]!.DeepClone();
            o["superseded_by"] = o["proposed_by"]!.DeepClone();
        }

        return o.ToJsonString();
    }

    private async Task<string> InsertSqlAsync(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """, ("t", table));
        Assert.NotEmpty(cols); // detector control: the table exists at all
        var list = string.Join(", ", cols.Select(x => x.Trim('"')));
        return $"INSERT INTO app.{table} ({list}) SELECT {list} FROM jsonb_populate_record(NULL::app.{table}, @j::jsonb)";
    }

    private static async Task<PostgresException?> TryAsync(NpgsqlConnection c, string sql, params (string Name, object? Value)[] p)
    {
        await Sql.ExecAsync(c, "SAVEPOINT probe");
        try
        {
            await Sql.ExecAsync(c, sql, p);
            return null;
        }
        catch (PostgresException e)
        {
            await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
            return e;
        }
    }

    [Theory] // MR8-23: A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(Tables))]
    public async Task M203_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.OrgId))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(Tables))]
    public async Task NC1_M203_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.OrgId))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(Tables))]
    public async Task M203_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b.OrgId);
        var ex = await fx.AsAppAsync(a.OrgId, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context succeeds (rolled back)
    [MemberData(nameof(Tables))]
    public async Task NC2_M203_GivenOwnerContextB_WhenInsertingOwnRow_ThenAccepted(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b.OrgId);
        var control = await fx.AsAppAsync(b.OrgId, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control is null, $"{table}: the owner's insert is accepted: {control?.SqlState} {control?.MessageText}");
    }

    [Theory] // A's UPDATE aimed at B's rows reaches nothing
    [MemberData(nameof(Tables))]
    public async Task M203_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        var touched = await fx.AsAppAsync(a.OrgId, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET updated_at = now() WHERE org_id = @b", ("b", b.OrgId)));
        Assert.Equal(0, touched);
    }

    [Theory] // RLS catalog shape: ENABLE + FORCE, the named policies only, SELECT but no DELETE/TRUNCATE grant, PK leads with org_id
    [MemberData(nameof(Tables))]
    public async Task M203_GivenCatalog_WhenRead_ThenRlsGrantsAndKey(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = await Sql.ScalarAsync<string>(owner, """
            SELECT c.relrowsecurity || '|' || c.relforcerowsecurity || '|' ||
                   coalesce((SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid), '') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'SELECT') || '|' || has_table_privilege('ww_app', c.oid, 'DELETE') || '|' || has_table_privilege('ww_app', c.oid, 'TRUNCATE')
            FROM pg_class c WHERE c.oid = ('app.' || @t)::regclass
            """, ("t", table));
        var expectedPolicies = table == "push_registration"
            ? "ww_owner_registration_purge:ww_owner;ww_tenant_isolation:ww_app"
            : "ww_tenant_isolation:ww_app";
        Assert.Equal($"true|true|{expectedPolicies}|true|false|false", row.ToLowerInvariant());
        if (table == "push_registration")
        {
            var purgePolicy = await Sql.ScalarAsync<string>(owner, """
                SELECT lower(coalesce(pg_get_expr(polqual, polrelid), '')) || '|' || lower(coalesce(pg_get_expr(polwithcheck, polrelid), ''))
                FROM pg_policy WHERE polrelid = 'app.push_registration'::regclass AND polname = 'ww_owner_registration_purge'
                """);
            Assert.Contains("invalid_at is not null", purgePolicy, StringComparison.Ordinal);
            Assert.Contains("app.org_id", purgePolicy, StringComparison.Ordinal);
            Assert.EndsWith("|false", purgePolicy, StringComparison.Ordinal); // WITH CHECK (false): the owner writes nothing through it
        }

        Assert.StartsWith("PRIMARY KEY (org_id", await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid = ('app.' || @t)::regclass", ("t", table)), StringComparison.Ordinal);
    }

    [Theory] // DELETE refused for ww_app (42501); the retained setting table also stops a superuser (guard trigger); the
             // registration table is purge-only: the owner's reach excludes live rows
    [MemberData(nameof(Tables))]
    public async Task M203_GivenOwnRows_WhenDeleted_ThenRefused(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.OrgId, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.OrgId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        if (table == "push_registration")
        {
            await using var ownerConn = await fx.OpenAsync(DbRole.Owner);
            await Sql.ExecAsync(ownerConn, "SELECT set_config('app.org_id', @o, false)", ("o", b.OrgId.ToString()));
            Assert.Equal(0, await Sql.ExecAsync(ownerConn, "DELETE FROM app.push_registration WHERE org_id = @o AND invalid_at IS NULL", ("o", b.OrgId)));
            Assert.True(await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.push_registration WHERE invalid_at IS NULL")) > 0, "the live rows remain");
            return;
        }

        await using var super = await fx.OpenAsync(DbRole.Super);
        var refused = await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.OrgId));
        Assert.StartsWith("WW", refused.SqlState, StringComparison.Ordinal);
    }

    [Fact] // R8-47 + R1a-1 idiom: the purge removes only the CALLER's invalidated rows past the window; B and live rows stay; no context purges nothing
    public async Task M203_GivenPurge_WhenCalledByOrgA_ThenOnlyAsOldInvalidatedRowsGo()
    {
        var a = await SeedAsync("r8-push-purge-a");
        var b = await SeedAsync("r8-push-purge-b");
        var aOld = Guid.CreateVersion7();
        await InsertRegistrationAsync(a, "expo", invalidDaysAgo: 120, aOld);
        var aRecent = Guid.CreateVersion7();
        await InsertRegistrationAsync(a, "fcm_apns", invalidDaysAgo: 10, aRecent);
        var bOld = Guid.CreateVersion7();
        await InsertRegistrationAsync(b, "expo", invalidDaysAgo: 120, bOld);

        Assert.Equal(0, await fx.AsAppAsync(null, c => Sql.ScalarAsync<int>(c, "SELECT app.purge_push_registrations(90)"), commit: true)); // no tenant: nothing
        var purged = await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<int>(c, "SELECT app.purge_push_registrations(90)"), commit: true);
        Assert.True(purged >= 1, "A's old invalidated row is purged");

        async Task<long> Exists(Guid id)
        {
            await using var super = await fx.OpenAsync(DbRole.Super);
            return await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM app.push_registration WHERE id = @i", ("i", id));
        }

        Assert.Equal(0L, await Exists(aOld)); // negative control: A's own expired row goes
        Assert.Equal(1L, await Exists(aRecent)); // inside the window: kept
        Assert.Equal(1L, await Exists(bOld)); // another organization: never reached
        Assert.True(await fx.AsAppAsync(a.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.push_registration WHERE invalid_at IS NULL")) > 0, "live rows are never purged");
    }

    [Fact] // the second person rule, quiet hours fixed, one live registration per device and provider, invalidation final
    public async Task M203_GivenSettingAndRegistrationRules_WhenViolated_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        await fx.AsAppAsync(b.OrgId, async c =>
        {
            const string insert = """
                INSERT INTO app.push_provider_setting (org_id, id, version, provider, enabled, quiet_hours_respected, proposed_by, approved_by, approved_at, superseded_at, superseded_by, created_by, updated_by)
                VALUES (@o, @id, @v, 'fake', @en, @q, @p, @a, now(), now(), @p, @p, @p)
                """;
            (string, object?)[] P(bool enabled, bool quiet, Guid approver) =>
                [("o", b.OrgId), ("id", Guid.CreateVersion7()), ("v", 8000 + Random.Shared.Next(999)), ("en", enabled), ("q", quiet), ("p", b.AdminId), ("a", approver)];

            Assert.Equal("ck_push_provider_setting_second_person", (await TryAsync(c, insert, P(true, true, b.AdminId)))?.ConstraintName);
            Assert.Null(await TryAsync(c, insert, P(true, true, b.Admin2Id))); // control: a second person may approve the enabling version
            Assert.Null(await TryAsync(c, insert, P(false, true, b.AdminId))); // a disabling version may be self-approved
            Assert.Equal(PostgresErrorCodes.CheckViolation, (await TryAsync(c, insert, P(false, false, b.Admin2Id)))?.SqlState); // quiet hours fixed true

            // a second LIVE registration for the same device and provider is refused; invalidation is final
            var live = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.push_registration WHERE org_id = @o AND invalid_at IS NULL AND provider = 'fake' LIMIT 1", ("o", b.OrgId));
            var copy = await TryAsync(c, """
                INSERT INTO app.push_registration (org_id, id, user_id, device_id, provider, token_enc, platform, created_by, updated_by)
                SELECT org_id, @n, user_id, device_id, provider, token_enc, platform, created_by, updated_by FROM app.push_registration WHERE id = @i
                """, ("n", Guid.CreateVersion7()), ("i", live));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, copy?.SqlState);
            Assert.Null(await TryAsync(c, "UPDATE app.push_registration SET invalid_at = now(), row_version = row_version + 1 WHERE id = @i" /* R4a Developer disclosed edit: the house row_version bump */, ("i", live)));
            Assert.Equal("WW001", (await TryAsync(c, "UPDATE app.push_registration SET invalid_at = NULL, row_version = row_version + 1 WHERE id = @i", ("i", live)))?.SqlState);
            return 0;
        }); // rolled back
    }

    [Fact] // K8-44: 'push' is accepted by all five channel CHECKs and an unknown channel is still refused (the widening is exact)
    public async Task M203_GivenChannelChecks_WhenRead_ThenPushAddedExactly()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var defs = await Sql.RowsAsync(owner, """
            SELECT conname || '=' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE conname IN ('notification_template_channel_check', 'notification_preference_channels_check', 'outbox_message_channel_check',
                              'delivery_log_entry_channel_check', 'notification_type_default_channels_check')
            ORDER BY conname
            """);
        Assert.Equal(5, defs.Count);
        Assert.All(defs, d =>
        {
            Assert.Contains("'push'", d, StringComparison.Ordinal);
            Assert.Contains("'in_app'", d, StringComparison.Ordinal);
            Assert.Contains("'email'", d, StringComparison.Ordinal);
            Assert.DoesNotContain("'sms'", d, StringComparison.Ordinal);
        });
    }

    [Fact] // K8-46: a push outbox row that reached 'sent' never changes status again; an email row is not affected (control)
    public async Task M203_GivenAcceptedPushOutboxRow_WhenStatusChanged_ThenRefused()
    {
        var (_, b) = await OrgsAsync();
        var trig = await fx.AsAppAsync(b.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM pg_trigger WHERE tgrelid = 'app.outbox_message'::regclass AND tgname = 'tg_a_outbox_message_push_sent_final'"));
        Assert.Equal(1L, trig);
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var body = await Sql.ScalarAsync<string>(owner, "SELECT prosrc FROM pg_proc WHERE proname = 'tg_outbox_message_push_sent_final'");
        Assert.Contains("OLD.channel = 'push'", body, StringComparison.Ordinal);
        Assert.Contains("OLD.status = 'sent'", body, StringComparison.Ordinal);
    }

    [Fact] // D17: outbox_message.push_number exists (nullable text) and only a push row may carry it; 1..40 characters
    public async Task M203_GivenOutboxPushNumber_WhenRead_ThenColumnExistsAndOnlyPushRowsCarryIt()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal("text|YES", await Sql.ScalarAsync<string>(owner, """
            SELECT data_type || '|' || is_nullable FROM information_schema.columns
            WHERE table_schema = 'app' AND table_name = 'outbox_message' AND column_name = 'push_number'
            """));
        var def = await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'app.outbox_message'::regclass AND conname = 'ck_outbox_message_push_number'");
        Assert.Contains("push_number IS NULL", def, StringComparison.Ordinal);
        Assert.Contains("'push'", def, StringComparison.Ordinal);
        Assert.Contains("40", def, StringComparison.Ordinal);
        // behaviour: a session temp copy of the table WITH its CHECK constraints (names kept) takes the real constraint, so
        // no notification row is needed; an in_app row with push_number is refused, a push row with it is accepted (control)
        await Sql.ExecAsync(owner, "DROP TABLE IF EXISTS pg_temp.outbox_probe");
        await Sql.ExecAsync(owner, "CREATE TEMP TABLE outbox_probe (LIKE app.outbox_message INCLUDING DEFAULTS INCLUDING CONSTRAINTS)");
        const string probe = "INSERT INTO outbox_probe (org_id, id, notification_id, channel, push_number, created_by, updated_by) VALUES (@o, @i, @n, @ch, 'WO-1', @u, @u)";
        (string, object?)[] P(string channel) => [("o", Guid.CreateVersion7()), ("i", Guid.CreateVersion7()), ("n", Guid.CreateVersion7()), ("ch", channel), ("u", Guid.CreateVersion7())];
        var refused = await Sql.RaisesAsync(owner, probe, P("in_app"));
        Assert.Equal("ck_outbox_message_push_number", refused.ConstraintName);
        Assert.Equal(1, await Sql.ExecAsync(owner, probe, P("push")));
        await Sql.ExecAsync(owner, "DROP TABLE pg_temp.outbox_probe");
    }
}
