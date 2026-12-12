// K8-124 (disclosed): DELETE route replaced by POST .../retire|unregister (PLT-23 AC2) (offline-mark/retire).
using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R2, the M201 and M202 tenant tables at the database floor (MR8-12-AC4, MR8-23; D28, D33, D35): "mobile_sync_state",
/// "mobile_sync_run" (append-only: no UPDATE, no DELETE), "sync_quarantine_item", "sync_conflict", "offline_document_mark",
/// in the Run8IsolationR1Tests idiom: as ww_app in organization A's context B's rows are invisible, a copy-insert of a B row
/// raises 42501, an UPDATE reaches nothing (or 42501), DELETE is refused; every positive check pairs with an owner-context
/// NC1_/NC2_ control. Rows are seeded through the R2 endpoints (assumptions A9-A15 in <see cref="R8"/>). Plus one
/// cross-organization probe per new endpoint. RED until M201/M202 and the R2 routes exist (missing tables, 404 seeds).
/// </summary>
public sealed class Run8IsolationR2Tests(TestDatabase fx)
{
    public static TheoryData<string> Tables() => new("mobile_sync_state", "mobile_sync_run", "sync_quarantine_item", "sync_conflict", "offline_document_mark");

    /// <summary>Retained tables carry the reject-delete guard (D35); the purgeable ones leave only by a SECURITY DEFINER purge.</summary>
    private static readonly string[] Retained = ["sync_quarantine_item", "sync_conflict", "offline_document_mark"];

    private sealed record Seed(Guid Org, string Access, Guid DeviceId, string? Secret, Guid Wo, Guid OpId, Guid Storeroom, Guid Document, Guid Step, ApiClient Admin);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    /// <summary>One organization with a row in every R2 table, made through the product's own routes (never raw SQL).</summary>
    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await WoQa.SetupAsync(fx, key);
            var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "iso2");
            var web = new R3bQa.U(u.Id, u.Web, "Mo Bile iso2", u.Email);
            var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);

            var (template, _) = await R4bQa.TemplateAsync(x, "R8 iso2 checklist " + key, [R4aQa.Step("check", "Iso step")]);
            var wo = await R4bQa.AssignedOrderAsync(fx, x, template, u.Id, title: "Isolation R2 order");
            await WoQa.OkAsync(await R4bQa.StartAsync(web.Client, wo), "start");
            var step = await R4aQa.StepIdAsync(x.Admin, wo, "Iso step");

            // mobile_sync_state + mobile_sync_run
            Assert.True((await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/changes?collection=work_order")).IsSuccessStatusCode, "seed: changes");
            Assert.True((await R8.ReportRunAsync(fx, s.AccessToken, 1, 0, 0, 0, 0, 0)).IsSuccessStatusCode, "seed: sync run");
            // sync_conflict
            Assert.True((await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/conflicts",
                new { recordType = "work_order_step", recordId = step, field = "result", deviceValue = "passed", serverValue = "failed" },
                operationId: Guid.CreateVersion7().ToString())).IsSuccessStatusCode, "seed: conflict");
            // offline_document_mark
            var category = await fx.CategoryAsync(x.Org);
            var doc = WoQa.Id(await R3.CreatedJsonAsync(await R5Records.PostDocumentAsync(x.Admin, x.PlainAsset, category, "Iso manual", "iso.pdf",
                "application/pdf", R5Records.Pdf("iso manual"))));
            Assert.True((await x.Admin.PostAsync($"/api/v1/documents/{doc}/offline-mark", new { })).IsSuccessStatusCode, "seed: mark");
            // storeroom for the catalogue probe
            var ic = await Inv.ForWoAsync(fx, x);
            var (_, room, _) = await Inv.StockedAsync(fx, ic, x.O.Org.SiteId, onHand: 1m);
            // sync_quarantine_item (last: the revoke ends the bearer)
            var op = Guid.CreateVersion7();
            await R8.DeviceRevokeAsync(fx, x.Admin, s.DeviceId, "QA isolation seed");
            Assert.True((await R8.QuarantineIntakeAsync(fx, s.DeviceId, s.DeviceSecret,
                R8.Envelope(op, "time_entry", "POST", $"/api/v1/work-orders/{wo}/time", new { id = op, hours = 1.0m, note = "Iso held" }))).IsSuccessStatusCode, "seed: quarantine");

            // a second device for the cross-org probes that need a live bearer
            var u2 = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "iso2b");
            var s2 = await R8.MobileSignInAsync(fx, x.O.Org.Code, u2);
            var seed = new Seed(x.Org, s2.AccessToken, s2.DeviceId, s2.DeviceSecret, wo, op, room, doc, step, x.Admin);
            Seeded[key] = seed;
            return seed;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("r8-iso2-a"), await SeedAsync("r8-iso2-b"));

    private async Task<string> RowAsync(string table, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var text = await Sql.ScalarAsync<string>(super, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE org_id = @o LIMIT 1", ("o", org));
        Assert.False(string.IsNullOrEmpty(text), $"seed row in app.{table}"); // detector control
        var o = (System.Text.Json.Nodes.JsonNode.Parse(text) as System.Text.Json.Nodes.JsonObject)!;
        if (o.ContainsKey("id")) o["id"] = Guid.CreateVersion7().ToString();
        if (o.ContainsKey("client_operation_id")) o["client_operation_id"] = Guid.CreateVersion7().ToString();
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

    // ============================================================================ the database floor

    [Theory] // MR8-23: A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(Tables))]
    public async Task M201_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(Tables))]
    public async Task NC1_M201_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(Tables))]
    public async Task M201_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b.Org);
        var ex = await fx.AsAppAsync(a.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [MemberData(nameof(Tables))]
    public async Task NC2_M201_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await InsertSqlAsync(table);
        var json = await RowAsync(table, b.Org);
        var control = await fx.AsAppAsync(b.Org, c => TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // A's UPDATE aimed at B's rows reaches nothing (0 rows), or 42501 where ww_app holds no UPDATE
    [MemberData(nameof(Tables))]
    public async Task M201_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        var result = await fx.AsAppAsync(a.Org, async c =>
        {
            await Sql.ExecAsync(c, "SAVEPOINT probe");
            try
            {
                return ((int?)await Sql.ExecAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b.Org)), (PostgresException?)null);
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
    public async Task M201_GivenCatalog_WhenRead_ThenRlsGrantsAndKey(string table)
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
        // any extra policy (a purge reach) is for the owner only, never a second door for ww_app
        Assert.All(policies.Where(p => p != "ww_tenant_isolation:ww_app"), p => Assert.EndsWith(":ww_owner", p, StringComparison.Ordinal));
        Assert.StartsWith("PRIMARY KEY (org_id", await Sql.ScalarAsync<string>(owner,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND conrelid = ('app.' || @t)::regclass", ("t", table)), StringComparison.Ordinal);
    }

    [Fact] // MR8-12-AC4: mobile_sync_run is append-only - ww_app holds neither UPDATE nor DELETE; both are refused 42501
    public async Task M201_GivenSyncRunRow_WhenUpdatedOrDeletedAsApp_Then42501()
    {
        var (_, b) = await OrgsAsync();
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'app.mobile_sync_run'::regclass, 'UPDATE')"));
        var upd = await fx.AsAppAsync(b.Org, c => Sql.RaisesAsync(c, "UPDATE app.mobile_sync_run SET row_version = row_version + 1 WHERE org_id = @o", ("o", b.Org)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, upd.SqlState);
        var del = await fx.AsAppAsync(b.Org, c => Sql.RaisesAsync(c, "DELETE FROM app.mobile_sync_run WHERE org_id = @o", ("o", b.Org)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, del.SqlState);
    }

    [Theory] // DELETE of own rows refused for ww_app (42501); on the RETAINED tables a superuser DELETE is stopped by the guard trigger too
    [MemberData(nameof(Tables))]
    public async Task M201_GivenOwnRows_WhenDeleted_ThenRefused(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.Org, c => Sql.RaisesAsync(c, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.Org)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        if (!Retained.Contains(table)) return; // purgeable (D35): leaves only through the SECURITY DEFINER purge
        await using var super = await fx.OpenAsync(DbRole.Super);
        var refused = await Sql.RaisesAsync(super, $"DELETE FROM app.{table} WHERE org_id = @o", ("o", b.Org));
        Assert.StartsWith("WW", refused.SqlState, StringComparison.Ordinal);
    }

    // ============================================================================ one cross-organization probe per new endpoint

    [Fact] // reconcile: A's op id answers unknown to B (MR8-12-AC2)
    public async Task X_Reconcile_GivenOrgAOp_WhenOrgBReconciles_ThenUnknown()
    {
        var (a, b) = await OrgsAsync();
        var res = await R8.ReconcileAsync(fx, b.Access, [a.OpId]);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("unknown", (string?)(await R8.JsonAsync(res))["items"]!.AsArray().Single()!["state"]);
    }

    [Fact] // NC1 control for the quarantine probe below: A's own administrator does see A's held item
    public async Task NC1_X_Quarantine_GivenOwnItem_WhenOwnAdminLists_ThenVisible()
    {
        var (a, _) = await OrgsAsync();
        var item = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.sync_quarantine_item LIMIT 1"));
        Assert.Contains(item.ToString(), await (await a.Admin.GetAsync("/api/v1/devices/quarantine")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact] // manifest/changes/fetch: A's work order never reaches B; fetch answers 404 like a random id
    public async Task X_Download_GivenOrgAOrder_WhenOrgBReads_ThenAbsentAnd404()
    {
        var (a, b) = await OrgsAsync();
        Assert.DoesNotContain(a.Wo.ToString(), await (await R8.BearerAsync(fx, b.Access, HttpMethod.Get, "/api/v1/mobile/sync/manifest")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain(a.Wo.ToString(), await (await R8.BearerAsync(fx, b.Access, HttpMethod.Get, "/api/v1/mobile/sync/changes?collection=work_order")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await R8.BearerAsync(fx, b.Access, HttpMethod.Post, "/api/v1/mobile/sync/fetch", new { collection = "work_order", ids = new[] { a.Wo } })).StatusCode);
    }

    [Fact] // catalogue: A's storeroom answers 404 to B
    public async Task X_Catalogue_GivenOrgAStoreroom_WhenOrgBReads_Then404()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await R8.BearerAsync(fx, b.Access, HttpMethod.Get, $"/api/v1/mobile/sync/catalogue?storeroomId={a.Storeroom}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await R8.BearerAsync(fx, b.Access, HttpMethod.Get, $"/api/v1/mobile/sync/catalogue?storeroomId={b.Storeroom}")).StatusCode); // NC: own storeroom answers
    }

    [Fact] // runs: B's report never touches A's device row
    public async Task X_Runs_GivenOrgBReport_WhenSent_ThenOrgADeviceUntouched()
    {
        var (a, b) = await OrgsAsync();
        var before = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.mobile_sync_run"));
        Assert.True((await R8.ReportRunAsync(fx, b.Access, 1, 0, 0, 0, 0, 0)).IsSuccessStatusCode);
        Assert.Equal(before, await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.mobile_sync_run")));
    }

    [Fact] // conflicts: B cannot raise on A's step, list A's conflicts, or resolve them
    public async Task X_Conflicts_GivenOrgAConflict_WhenOrgBRaisesListsOrResolves_Then404AndAbsent()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await R8.BearerAsync(fx, b.Access, HttpMethod.Post, "/api/v1/mobile/sync/conflicts",
            new { recordType = "work_order_step", recordId = a.Step, field = "result", deviceValue = "passed", serverValue = "failed" },
            operationId: Guid.CreateVersion7().ToString())).StatusCode);
        var conflict = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.sync_conflict LIMIT 1"));
        Assert.DoesNotContain(conflict.ToString(), await (await b.Admin.GetAsync("/api/v1/sync-conflicts")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"/api/v1/sync-conflicts/{conflict}/resolve", new { choice = "server", reason = "Org B probe" })).StatusCode);
    }

    [Fact] // quarantine: A's device secret never authenticates against B's device id; B's admin cannot decide A's item
    public async Task X_Quarantine_GivenOrgASecret_WhenUsedForOrgBDevice_ThenRefusedAndItemHidden()
    {
        var (a, b) = await OrgsAsync();
        var res = await R8.QuarantineIntakeAsync(fx, b.DeviceId, a.Secret,
            R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = "cross" }));
        Assert.True(res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound, $"A's secret against B refused ({(int)res.StatusCode})");
        var item = await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.sync_quarantine_item LIMIT 1"));
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"/api/v1/devices/quarantine/{item}/reject", new { reason = "Org B probe" })).StatusCode);
    }

    [Fact] // document marks: B cannot mark A's document and does not list A's marks
    public async Task X_Marks_GivenOrgADocument_WhenOrgBMarksOrLists_Then404AndAbsent()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"/api/v1/documents/{a.Document}/offline-mark", new { })).StatusCode);
        // Was: Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.SendAsync(HttpMethod.Delete, $"/api/v1/documents/{a.Document}/offline-mark", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.SendAsync(HttpMethod.Post, $"/api/v1/documents/{a.Document}/offline-mark/retire", null)).StatusCode);
        Assert.DoesNotContain(a.Document.ToString(), await (await R8.BearerAsync(fx, b.Access, HttpMethod.Get, "/api/v1/documents/offline-marked")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
