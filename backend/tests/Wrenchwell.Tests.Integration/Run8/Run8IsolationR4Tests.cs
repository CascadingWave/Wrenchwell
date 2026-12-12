// K8-124 (disclosed): DELETE route replaced by POST .../retire|unregister (PLT-23 AC2) (registrations/{id}/unregister).
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a, the M203 tenant tables at the database floor and one cross-organization probe per new R4a endpoint (MR8-20-AC4,
/// MR8-23, R8-52; DeviceRegistry spec section 10), in the Run8IsolationR2Tests idiom: as ww_app in organization A's context
/// B's rows of "push_registration" and "push_provider_setting" are invisible, a copy-insert of a B row raises 42501, an
/// UPDATE reaches nothing, DELETE is refused; each positive check pairs with an owner-context NC1_/NC2_ control. Rows are
/// seeded through the R4a routes (contract P1, P3 in <see cref="R8Push"/>). Every new endpoint answers another
/// organization's id exactly like a never-existing one. RED until M203 and the R4a routes exist.
/// </summary>
public sealed class Run8IsolationR4Tests(TestDatabase fx)
{
    public static TheoryData<string> Tables() => new("push_registration", "push_provider_setting");

    private sealed record Seed(ApprovalOrg O, R8.MobileSession S, Guid Registration, string Proposal, string SettingsVersion, string BadgeCode);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    /// <summary>One organization with a row in each M203 table, made through the product's own routes (never raw SQL).</summary>
    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var o = await R2.OrgAsync(fx, key);
            var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "iso4");
            var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
            var reg = await R8Push.RegisterAsync(fx, s, R8Push.Token());
            var admin = await fx.AdminAsync(o);
            var put = await R2.OkJsonAsync(await admin.PutAsync(R8Push.PushSettings, new { provider = "fake", payloadMode = "minimal", enabled = true, hostedExceptionAcknowledged = false }));
            var proposal = R8Push.ProposalId(put)!; // a pending push_provider_setting row
            var settings = await R2.OkJsonAsync(await admin.PutAsync(R8Push.DeviceSettings, new { horizonDays = 10 }));
            var version = ((string?)settings["versionId"] ?? (string?)settings["id"])!;
            var op = await fx.OperatorAsync(o.Org.OrgId, "Iso Operator", $"iso-op@{o.Org.Code}.test");
            var code = await R5Labels.IssueBadgeAsync(admin, op, "2580");
            var seed = new Seed(o, s, reg, proposal, version, code);
            Seeded[key] = seed;
            return seed;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("r8-iso4-a"), await SeedAsync("r8-iso4-b"));

    private async Task<string> RowAsync(string table, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE org_id = @o LIMIT 1", ("o", org));
        Assert.False(string.IsNullOrEmpty(text), $"seed row in app.{table}"); // detector control
        var o = (JsonNode.Parse(text) as JsonObject)!;
        o["id"] = Guid.CreateVersion7().ToString();
        if (o.ContainsKey("version")) o["version"] = 999;
        return o.ToJsonString();
    }

    private async Task<string> InsertSqlAsync(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """, ("t", table));
        Assert.NotEmpty(cols); // detector control: the table exists at all
        var list = string.Join(", ", cols);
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

    // ============================================================================ the database floor

    [Theory] // MR8-23: A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(Tables))]
    public async Task M203_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.O.Org.OrgId, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.O.Org.OrgId))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(Tables))]
    public async Task NC1_M203_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.O.Org.OrgId, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.O.Org.OrgId))) > 0,
            $"B sees its own {table} rows");
    }

    [Theory] // a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(Tables))]
    public async Task M203_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b.O.Org.OrgId);
        var ex = await fx.AsAppAsync(a.O.Org.OrgId, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the POLICY (a unique index may refuse it; rolled back)
    [MemberData(nameof(Tables))]
    public async Task NC2_M203_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b.O.Org.OrgId);
        var control = await fx.AsAppAsync(b.O.Org.OrgId, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // A's UPDATE aimed at B's rows reaches nothing
    [MemberData(nameof(Tables))]
    public async Task M203_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        var result = await fx.AsAppAsync(a.O.Org.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "SAVEPOINT probe");
            try
            {
                return ((int?)await Sql.ExecAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b.O.Org.OrgId)), (PostgresException?)null);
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

    [Theory] // RLS catalog shape: ENABLE + FORCE, ww_tenant_isolation for ww_app (any other policy only for ww_owner), no DELETE/TRUNCATE, PK leads with org_id
    [MemberData(nameof(Tables))]
    public async Task M203_GivenCatalog_WhenRead_ThenRlsGrantsAndKey(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = await Sql.ScalarAsync<string>(owner, """
            SELECT c.relrowsecurity || '|' || c.relforcerowsecurity || '|' ||
                   has_table_privilege('ww_app', c.oid, 'SELECT') || '|' || has_table_privilege('ww_app', c.oid, 'DELETE') || '|' || has_table_privilege('ww_app', c.oid, 'TRUNCATE')
            FROM pg_class c WHERE c.oid = ('app.' || @t)::regclass
            """, ("t", table));
        Assert.Equal("true|true|true|false|false", row.ToLowerInvariant());
        var policies = await Sql.RowsAsync(owner, """
            SELECT polname || ':' || array_to_string(ARRAY(SELECT rolname FROM pg_roles WHERE oid = ANY(polroles) ORDER BY 1), ',')
            FROM pg_policy WHERE polrelid = ('app.' || @t)::regclass ORDER BY 1
            """, ("t", table));
        Assert.Contains("ww_tenant_isolation:ww_app", policies);
        Assert.All(policies.Where(p => p != "ww_tenant_isolation:ww_app"), p => Assert.EndsWith(":ww_owner", p, StringComparison.Ordinal));
        Assert.StartsWith("PRIMARY KEY (org_id", await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid = ('app.' || @t)::regclass", ("t", table)), StringComparison.Ordinal);
    }

    [Theory] // DELETE of own rows refused for ww_app (42501); the RETAINED settings table also stops a superuser DELETE (guard trigger, D35)
    [MemberData(nameof(Tables))]
    public async Task M203_GivenOwnRows_WhenDeleted_ThenRefused(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.O.Org.OrgId, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.O.Org.OrgId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        if (table != "push_provider_setting") return; // registrations leave only through the SECURITY DEFINER purge
        await using var super = await fx.OpenAsync(DbRole.Super);
        var refused = await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.O.Org.OrgId));
        Assert.StartsWith("WW", refused.SqlState, StringComparison.Ordinal);
    }

    // ============================================================================ one cross-organization probe per new endpoint

    [Fact] // P1/P2 (MR8-20-AC4): B cannot register a token for A's device nor unregister A's registration (404 like an unknown id); NC: B's own device works
    public async Task X_PushRegistration_GivenOrgADevice_WhenOrgBRegistersOrDeletes_Then404()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await R8.BearerAsync(fx, b.S.AccessToken, HttpMethod.Post, R8Push.Registrations,
            new { deviceId = a.S.DeviceId, provider = "fake", token = R8Push.Token(), platform = R8.Platform }, operationId: Guid.CreateVersion7().ToString())).StatusCode);
        // Was: Assert.Equal(HttpStatusCode.NotFound, (await R8.BearerAsync(fx, b.S.AccessToken, HttpMethod.Delete, $"{R8Push.Registrations}/{a.Registration}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R8.BearerAsync(fx, b.S.AccessToken, HttpMethod.Post, $"{R8Push.Registrations}/{a.Registration}/unregister")).StatusCode);
        Assert.Equal(1L, await fx.AsAppAsync(a.O.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            $"SELECT count(*) FROM {R8Push.Db.Registration} WHERE id = @i AND {R8Push.Db.InvalidColumn} IS NULL", ("i", a.Registration))));
    }

    [Fact] // P3 (MR8-20-AC4): B's administrator cannot approve A's proposal (404); B's settings read shows none of A's pending change
    public async Task X_PushSettings_GivenOrgAProposal_WhenOrgBApprovesOrReads_Then404AndAbsent()
    {
        var (a, b) = await OrgsAsync();
        var bAdmin2 = await fx.Admin2Async(b.O);
        Assert.Equal(HttpStatusCode.NotFound, (await bAdmin2.PostAsync(R8Push.ApproveUrl(a.Proposal), new { })).StatusCode);
        var bRead = await (await fx.AdminAsync(b.O)).GetAsync(R8Push.PushSettings);
        Assert.Equal(HttpStatusCode.OK, bRead.StatusCode);
        Assert.DoesNotContain(a.Proposal, await bRead.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // P4: B cannot approve A's device-settings draft (404 through the rules route) and A's change never shows in B's settings
    public async Task X_DeviceSettings_GivenOrgADraft_WhenOrgBApproves_Then404()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await (await fx.Admin2Async(b.O)).PostAsync($"/api/v1/rules/versions/{a.SettingsVersion}/approve", new { reason = "cross-org" })).StatusCode);
        Assert.Equal(7, (int?)(await R2.OkJsonAsync(await (await fx.AdminAsync(b.O)).GetAsync(R8Push.DeviceSettings)))["horizonDays"]);
    }

    [Fact] // P5: B's administrator cannot wipe or cancel-wipe A's device (404) and A's device is untouched
    public async Task X_Wipe_GivenOrgADevice_WhenOrgBWipes_Then404()
    {
        var (a, b) = await OrgsAsync();
        var bAdmin = await fx.AdminAsync(b.O);
        Assert.Equal(HttpStatusCode.NotFound, (await bAdmin.PostAsync($"/api/v1/devices/{a.S.DeviceId}/wipe", new { finalSync = true, reason = "cross-org" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bAdmin.PostAsync($"/api/v1/devices/{a.S.DeviceId}/cancel-wipe", new { reason = "cross-org" })).StatusCode);
        Assert.Equal("active", await fx.AsAppAsync(a.O.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.mobile_device WHERE id = @d", ("d", a.S.DeviceId))));
    }

    [Fact] // P6/P7: a device secret of one organization never reads or reports the status of the other's device; NC1: A's own secret on A's device answers
    public async Task X_Status_GivenCrossOrgSecret_WhenPolledOrReported_ThenRefused()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.OK, (await R8Push.StatusPollAsync(fx, a.S.DeviceId, a.S.DeviceSecret)).StatusCode); // NC1 control
        var poll = await R8Push.StatusPollAsync(fx, a.S.DeviceId, b.S.DeviceSecret);
        Assert.True(poll.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound, $"B's secret on A's device refused ({(int)poll.StatusCode})");
        var report = await R8Push.StatusReportAsync(fx, b.S.DeviceId, a.S.DeviceSecret, "wipe_acknowledged", 0);
        Assert.True(report.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound, $"A's secret on B's device refused ({(int)report.StatusCode})");
    }

    [Fact] // P8: A's badge presented at organization B is refused generically; NC: it works at A
    public async Task X_Badge_GivenOrgABadge_WhenPresentedAtOrgB_ThenGenericRefusal()
    {
        var (a, b) = await OrgsAsync();
        var http = R8.Raw(fx);
        Assert.Equal(HttpStatusCode.OK, (await R8Push.MobileBadgeAsync(http, a.O.Org.Code, a.BadgeCode, "2580")).StatusCode); // NC
        var res = await R8Push.MobileBadgeAsync(http, b.O.Org.Code, a.BadgeCode, "2580");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal(R8Push.WebBadgeRefusal, (string?)JsonNode.Parse(await res.Content.ReadAsStringAsync())!["detail"]);
    }
}
