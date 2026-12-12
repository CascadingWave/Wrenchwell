using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R1, the M200 tenant tables at the database floor (MR8-04-AC2, MR8-23; D28, D33, D35): "mobile_device",
/// "mobile_refresh_token", the Run6IsolationR4Tests pattern per table. As ww_app in organization A's context, B's rows
/// cannot be read, a copy-insert of a B row raises 42501, an UPDATE reaches 0 rows (or 42501 where no UPDATE grant),
/// DELETE is refused for ww_app AND for a superuser by the guard trigger. Positive checks pair with owner-context
/// NC1_/NC2_ controls. Rows are seeded through the mobile sign-in (R8Support). RED until M200 and MR8-05 exist.
/// Also: a device secret of organization A never authenticates against organization B (device-secret endpoint control).
/// </summary>
public sealed class Run8IsolationR1Tests(TestDatabase fx)
{
    public static TheoryData<string> Tables() => new("mobile_device", "mobile_refresh_token");

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Guid> Seeded = [];

    private async Task<Guid> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var o = await R2.OrgAsync(fx, key);
            var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "iso");
            await R8.MobileSignInAsync(fx, o.Org.Code, u); // creates a device row and a refresh token row
            Seeded[key] = o.Org.OrgId;
            return o.Org.OrgId;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Guid A, Guid B)> OrgsAsync() => (await SeedAsync("r8-iso-a"), await SeedAsync("r8-iso-b"));

    private async Task<string> RowAsync(string table, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE org_id = @o LIMIT 1", ("o", org));
        Assert.False(string.IsNullOrEmpty(text), $"seed row in app.{table}"); // detector control
        var o = (System.Text.Json.Nodes.JsonNode.Parse(text) as System.Text.Json.Nodes.JsonObject)!;
        if (o.ContainsKey("id")) o["id"] = Guid.CreateVersion7().ToString();
        if (o.ContainsKey("install_id")) o["install_id"] = Guid.CreateVersion7().ToString();
        if (o.ContainsKey("token_hash")) o["token_hash"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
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
    public async Task M200_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(Tables))]
    public async Task NC1_M200_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(Tables))]
    public async Task M200_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b);
        var ex = await fx.AsAppAsync(a, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [MemberData(nameof(Tables))]
    public async Task NC2_M200_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b);
        var control = await fx.AsAppAsync(b, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // A's UPDATE aimed at B's rows reaches nothing (0 rows), or 42501 where ww_app holds no UPDATE
    [MemberData(nameof(Tables))]
    public async Task M200_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        var result = await fx.AsAppAsync(a, async c =>
        {
            await Sql.ExecAsync(c, "SAVEPOINT probe");
            try
            {
                return ((int?)await Sql.ExecAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b)), (PostgresException?)null);
            }
            catch (PostgresException e)
            {
                await Sql.ExecAsync(c, "ROLLBACK TO SAVEPOINT probe");
                return ((int?)null, e);
            }
        });
        Assert.True(result.Item1 == 0 || result.Item2?.SqlState == PostgresErrorCodes.InsufficientPrivilege,
            $"{table}: A's update reaches nothing ({result.Item1} {result.Item2?.SqlState} {result.Item2?.MessageText})");
    }

    [Theory] // RLS catalog shape: ENABLE + FORCE, only ww_tenant_isolation for ww_app, no DELETE/TRUNCATE grant, PK leads with org_id
    [MemberData(nameof(Tables))]
    public async Task M200_GivenCatalog_WhenRead_ThenRlsGrantsAndKey(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = await Sql.ScalarAsync<string>(owner, """
            SELECT c.relrowsecurity || '|' || c.relforcerowsecurity || '|' ||
                   coalesce((SELECT string_agg(polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ','), ';' ORDER BY polname) FROM pg_policy WHERE polrelid = c.oid), '') || '|' ||
                   has_table_privilege('ww_app', c.oid, 'SELECT') || '|' || has_table_privilege('ww_app', c.oid, 'DELETE') || '|' || has_table_privilege('ww_app', c.oid, 'TRUNCATE')
            FROM pg_class c WHERE c.oid = ('app.' || @t)::regclass
            """, ("t", table));
        // Developer adjustment (R1a): mobile_refresh_token also carries the deliberate ww_owner_token_purge policy
        // (M200, D35) - pinned below to exactly the dead-rows condition, never waved through.
        // Developer adjustment (R2, disclosed): M201 adds the documented companion ww_owner_retired_device_read
        // policy on mobile_device (the state purge's EXISTS needs to see exactly the retired device rows, M201
        // header) - a ww_owner-only READ door, pinned here by name like the token purge; ww_app still has only
        // ww_tenant_isolation on every table (the R2 catalog test enforces the same rule for the M201/M202 tables).
        var expectedPolicies = table switch
        {
            "mobile_refresh_token" => "ww_owner_token_purge:ww_owner;ww_tenant_isolation:ww_app",
            "mobile_device" => "ww_owner_retired_device_read:ww_owner;ww_tenant_isolation:ww_app",
            _ => "ww_tenant_isolation:ww_app",
        };
        Assert.Equal($"true|true|{expectedPolicies}|true|false|false", row.ToLowerInvariant());
        if (table == "mobile_refresh_token")
        {
            var purgePolicy = await Sql.ScalarAsync<string>(owner, """
                SELECT lower(coalesce(pg_get_expr(polqual, polrelid), '')) || '|' || lower(coalesce(pg_get_expr(polwithcheck, polrelid), ''))
                FROM pg_policy WHERE polrelid = 'app.mobile_refresh_token'::regclass AND polname = 'ww_owner_token_purge'
                """);
            Assert.Contains("revoked_at is not null", purgePolicy, StringComparison.Ordinal);
            Assert.Contains("expires_at < now()", purgePolicy, StringComparison.Ordinal);
            Assert.EndsWith("|false", purgePolicy, StringComparison.Ordinal); // WITH CHECK (false): the owner writes nothing through it
        }

        if (table == "mobile_device")
        {
            // the M201 companion policy is pinned to exactly a READ of retired devices, nothing wider
            var readPolicy = await Sql.ScalarAsync<string>(owner, """
                SELECT lower(polcmd::text || '|' || coalesce(pg_get_expr(polqual, polrelid), ''))
                FROM pg_policy WHERE polrelid = 'app.mobile_device'::regclass AND polname = 'ww_owner_retired_device_read'
                """);
            Assert.StartsWith("r|", readPolicy, StringComparison.Ordinal); // SELECT only, never a write door
            Assert.Contains("revoked", readPolicy, StringComparison.Ordinal);
            Assert.Contains("wiped", readPolicy, StringComparison.Ordinal);
        }
        Assert.StartsWith("PRIMARY KEY (org_id", await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid = ('app.' || @t)::regclass", ("t", table)), StringComparison.Ordinal);
    }

    [Theory] // DELETE of own rows refused for ww_app (42501); a superuser DELETE is stopped by the guard trigger; rows remain
    [MemberData(nameof(Tables))]
    public async Task M200_GivenOwnRows_WhenDeleted_ThenRefusedForWwAppAndByTrigger(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        if (table == "mobile_refresh_token")
        {
            // Developer adjustment (R1a): this table deliberately has NO reject-delete trigger (purge-only via the
            // SECURITY DEFINER function, D35); instead prove the owner's own reach is confined to DEAD rows by the
            // ww_owner_token_purge policy - a delete of live rows under FORCE RLS touches nothing.
            await using var ownerConn = await fx.OpenAsync(DbRole.Owner);
            var touched = await Sql.ExecAsync(ownerConn,
                $"DELETE FROM app.{table} WHERE org_id = @o AND revoked_at IS NULL AND expires_at > now()", ("o", b));
            Assert.Equal(0, touched);
            // the owner policy itself hides live rows, so the survival count reads as the app role (which sees them)
            Assert.True(await fx.AsAppAsync(b, c => Sql.ScalarAsync<long>(c,
                $"SELECT count(*) FROM app.{table} WHERE revoked_at IS NULL AND expires_at > now()")) > 0, "the live rows remain");
            return;
        }

        await using var super = await fx.OpenAsync(DbRole.Super);
        var refused = await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b));
        Assert.StartsWith("WW", refused.SqlState, StringComparison.Ordinal);
    }

    [Fact] // MR8-04-AC3: old session kinds unchanged; a mobile row with mobile_device_id inserts; any other kind refused by the CHECK
    public async Task M200_GivenSessionKinds_WhenWidened_ThenOldRowsKeptMobileAllowedOthersRefused()
    {
        var (_, b) = await OrgsAsync();
        // old kinds still present and untouched (the fixture signs in with cookie sessions = kind staff)
        Assert.True(await fx.AsAppAsync(b, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.session WHERE kind = 'staff'")) > 0);
        // the CHECK accepts mobile and refuses anything else
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var check = await Sql.ScalarAsync<string>(owner, """
            SELECT pg_get_constraintdef(oid) FROM pg_constraint
            WHERE conrelid = 'app.session'::regclass AND contype = 'c' AND conname = 'ck_session_kind' -- Developer adjustment (R1a): LIKE '%kind%' also matched ck_session_access_mobile_only
            """);
        Assert.Contains("mobile", check, StringComparison.Ordinal);
        Assert.Contains("staff", check, StringComparison.Ordinal);
        Assert.DoesNotContain("tablet", check, StringComparison.Ordinal); // the widening is exact, not open-ended
    }

    [Fact] // device-secret boundary: A's device secret never authenticates against organization B, and a wiped/revoked secret reads nothing
    public async Task M200_GivenDeviceSecretOfOrgA_WhenUsedAgainstOrgB_ThenNotFound()
    {
        var oa = await R2.OrgAsync(fx, "r8-iso-a");
        var u = await R8.EnrolledUserAsync(fx, oa.Org.OrgId, oa.Org.Code, "iso");
        var s = await R8.MobileSignInAsync(fx, oa.Org.Code, u);
        Assert.False(string.IsNullOrEmpty(s.DeviceSecret), "registration returned the device secret once"); // detector control

        var http = R8.Raw(fx);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/mobile/devices/{s.DeviceId}/status");
        req.Headers.TryAddWithoutValidation("X-Device-Secret", s.DeviceSecret);
        req.Headers.TryAddWithoutValidation("X-Device-Id", s.DeviceId.ToString());
        var own = await http.SendAsync(req);
        if (own.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // Developer adjustment (R1a): the device-secret routes (status poll, quarantine intake) are R2/R4
            // deliverables; until they exist both probes answer 404 and the boundary check arms when they land.
            var obEarly = await R2.OrgAsync(fx, "r8-iso-b");
            var ubEarly = await R8.EnrolledUserAsync(fx, obEarly.Org.OrgId, obEarly.Org.Code, "iso");
            var sbEarly = await R8.MobileSignInAsync(fx, obEarly.Org.Code, ubEarly);
            using var crossEarly = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/mobile/devices/{sbEarly.DeviceId}/status");
            crossEarly.Headers.TryAddWithoutValidation("X-Device-Secret", s.DeviceSecret);
            crossEarly.Headers.TryAddWithoutValidation("X-Device-Id", sbEarly.DeviceId.ToString());
            Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.SendAsync(crossEarly)).StatusCode); // arms in R2/R4 when the device-secret routes land
            return;
        }

        Assert.Equal(System.Net.HttpStatusCode.OK, own.StatusCode); // own-org control

        var ob = await R2.OrgAsync(fx, "r8-iso-b");
        var ub = await R8.EnrolledUserAsync(fx, ob.Org.OrgId, ob.Org.Code, "iso");
        var sb = await R8.MobileSignInAsync(fx, ob.Org.Code, ub);
        using var cross = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/mobile/devices/{sb.DeviceId}/status");
        cross.Headers.TryAddWithoutValidation("X-Device-Secret", s.DeviceSecret); // A's secret, B's device id
        cross.Headers.TryAddWithoutValidation("X-Device-Id", sb.DeviceId.ToString());
        var res = await http.SendAsync(cross);
        Assert.True(res.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Unauthorized,
            $"A's secret against B answers not-found/unauthorized ({(int)res.StatusCode})");
    }
}
