using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Assets;

/// <summary>
/// Organization isolation for every table the asset module writes (PLT-09 AC1, the "Another organization gets 404"
/// scenario of AST-02/03/05/06/07/11/12/15/16/17/18/25/26/29): organization A cannot read or change B's rows by id
/// through the API (404 with a body identical to a never-existing id, denial audited in A, nothing written in B), and
/// at the database floor RLS refuses a cross-organization read, update and insert, with a negative control.
/// </summary>
public sealed class AssetIsolationTests(TestDatabase fx)
{
    public static readonly TheoryData<string> Tables = new()
    {
        "asset", "asset_closure", "asset_pack_flag", "asset_status_event", "asset_transfer", "asset_tag_history", "asset_edit_restriction",
        "asset_edit_restriction_role", "downtime_cost_rate", "data_quality_item",
    };

    private sealed record BData(ApprovalOrg A, ApprovalOrg B, Guid Parent, Guid Child, Guid Transfer, Guid Dq, Guid Restriction, Guid Location, string Tag);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static BData? _data;

    /// <summary>Organization B holds at least one row in every asset table, created through B's own API.</summary>
    private async Task<BData> DataAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_data is not null) return _data;
            var a = await R2.OrgAsync(fx, "ast-iso-a");
            var b = await R2.OrgAsync(fx, "ast-iso-b");
            await fx.StructureAsync(a);
            var s = await fx.StructureAsync(b);
            await fx.EnsurePackFlagAsync("safety", "qa_lockout_required", "Lockout required");
            var admin = await fx.AdminAsync(b);
            await R4Assets.SwitchPackAsync(admin, "safety", "on");
            var parent = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Isolated pump", "ISO-B-1", catchAll: true));
            var child = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Room1, "Isolated motor", "ISO-B-2", parent: parent));
            await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{parent}/flags", new { code = "qa_lockout_required" }));
            await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{parent}/downtime-rate", new { ratePerHour = 90m }));
            var oos = await fx.ListValueAsync(b.Org.OrgId, "Out-of-service reason", "breakdown");
            await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{child}/status", new { status = "out_of_service", reasonValueId = oos, rowVersion = await R4Assets.RowVersionAsync(admin, child) }));
            var reason = await fx.ListValueAsync(b.Org.OrgId, "Transfer reason", "relocation");
            var transfer = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/transfers", new { assetId = parent, toLocationId = s.Room2, reasonValueId = reason, childrenFollow = true }));
            var role = await fx.RoleIdAsync(b.Org.OrgId, BaselineRoles.Administrator);
            var restriction = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/asset-restrictions", new { appliesTo = "asset", targetId = child, roleIds = new[] { role }, reason = "Isolation test" }));
            var dq = await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.data_quality_item WHERE subject_id = @p LIMIT 1", ("p", parent)));
            _data = new BData(a, b, parent, child, Guid.Parse((string)transfer["id"]!), dq, Guid.Parse((string)restriction["id"]!), s.Room1, "ISO-B-1");
            return _data;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<string> BodyWithoutTrace(HttpResponseMessage res)
    {
        var json = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
        json.Remove("traceId");
        return json.ToJsonString();
    }

    // AST-02 S6, AST-05 S6, AST-07 S5 (catch-all), AST-12 S5 (pack flags), AST-15 S8 (status), AST-17 S6 (transfer): 404 identical, nothing written in B, not listed
    // AST-25 S6 and AST-03 S6 (asset and location timelines), AST-06 S5 (data-quality items by id and in the list): 404 identical, not listed
    [Fact] // PLT-09 AC1 via the asset API: every read and write of B's ids from A is a 404 identical to a never-existing id; B is unchanged; the denial is audited in A
    public async Task PLT09_AC1_GivenOrgBRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten()
    {
        var d = await DataAsync();
        var adminA = await fx.AdminAsync(d.A);
        var adminB = await fx.AdminAsync(d.B);
        var before = await R4Assets.DetailAsync(adminB, d.Parent);
        var deniedBefore = await fx.CountAsync(d.A.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied'");

        var requests = new List<(HttpMethod Method, string Path, object? Body)>
        {
            (HttpMethod.Get, "/api/v1/assets/{asset}", null),
            (HttpMethod.Put, "/api/v1/assets/{asset}", new { name = "Hijack", classId = Guid.NewGuid(), safetyCritical = false, rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/assets/{asset}/tag", new { tag = "HIJACK", reason = "x", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/assets/{asset}/status", new { status = "standby", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/assets/{asset}/retire", new { reasonText = "x", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/assets/{asset}/reactivate", new { reason = "x", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/assets/{asset}/dispose", new { disposalDate = "2026-01-01", reasonText = "x", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/assets/{asset}/flags", new { code = "qa_lockout_required" }),
            (HttpMethod.Post, "/api/v1/assets/{asset}/flags/qa_lockout_required/clear", null),
            (HttpMethod.Post, "/api/v1/assets/{asset}/downtime-rate", new { ratePerHour = 1m }),
            (HttpMethod.Get, "/api/v1/timeline/assets/{asset}", null),
            (HttpMethod.Get, "/api/v1/timeline/locations/{location}", null),
            (HttpMethod.Get, "/api/v1/assets/browse/locations?parentId={location}", null),
            (HttpMethod.Get, "/api/v1/transfers/{transfer}", null),
            (HttpMethod.Post, "/api/v1/transfers/{transfer}/approve", new { rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/transfers/{transfer}/cancel", new { rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/data-quality/{dq}/acknowledge", new { reason = "x", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/data-quality/{dq}/resolve", new { reason = "x", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/asset-restrictions/{restriction}/deactivate", new { reason = "x", rowVersion = 1 }),
            (HttpMethod.Put, "/api/v1/asset-restrictions/{restriction}/roles", new { roleIds = new[] { Guid.NewGuid() }, rowVersion = 1 }),
        };

        foreach (var (method, path, body) in requests)
        {
            string Fill(Guid asset, Guid location, Guid transfer, Guid dq, Guid restriction) => path.Replace("{asset}", asset.ToString()).Replace("{location}", location.ToString())
                .Replace("{transfer}", transfer.ToString()).Replace("{dq}", dq.ToString()).Replace("{restriction}", restriction.ToString());
            var cross = await adminA.SendAsync(method, Fill(d.Parent, d.Location, d.Transfer, d.Dq, d.Restriction), body);
            var never = await adminA.SendAsync(method, Fill(Ids.New(), Ids.New(), Ids.New(), Ids.New(), Ids.New()), body);
            Assert.True(cross.StatusCode == HttpStatusCode.NotFound, $"{method} {path}: expected 404 across organizations, got {(int)cross.StatusCode}: {await cross.Content.ReadAsStringAsync()}");
            Assert.Equal(HttpStatusCode.NotFound, never.StatusCode);
            Assert.Equal(await BodyWithoutTrace(never), await BodyWithoutTrace(cross));
        }

        // nothing was written in B; the denials were audited in A
        var after = await R4Assets.DetailAsync(adminB, d.Parent);
        Assert.Equal((int)before["rowVersion"]!, (int)after["rowVersion"]!);
        Assert.Equal("requested", (string)(await R2.OkJsonAsync(await adminB.GetAsync($"/api/v1/transfers/{d.Transfer}")))["status"]!);
        Assert.True(await fx.CountAsync(d.A.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied'") >= deniedBefore + 2 * requests.Count);

        // lists, search, transfers and data quality of A never include B's records (negative control: B sees its own)
        Assert.Empty((await R2.OkJsonAsync(await adminA.GetAsync($"/api/v1/assets?search={d.Tag}")))["items"]!.AsArray());
        Assert.Single((await R2.OkJsonAsync(await adminB.GetAsync($"/api/v1/assets?search={d.Tag}")))["items"]!.AsArray());
        Assert.DoesNotContain((await R2.OkJsonAsync(await adminA.GetAsync("/api/v1/transfers")))["items"]!.AsArray(), t => (string)t!["id"]! == d.Transfer.ToString());
        Assert.DoesNotContain((await R2.OkJsonAsync(await adminA.GetAsync("/api/v1/data-quality")))["items"]!.AsArray(), t => (string)t!["id"]! == d.Dq.ToString());
        Assert.DoesNotContain(await R2.OkArrayAsync(await adminA.GetAsync("/api/v1/asset-restrictions")), r => (string)r!["id"]! == d.Restriction.ToString());
        Assert.Contains((await R2.OkJsonAsync(await adminB.GetAsync("/api/v1/data-quality")))["items"]!.AsArray(), t => (string)t!["id"]! == d.Dq.ToString());

        // a single-record export of B's asset from A is refused like a missing record
        var export = await adminA.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "asset", entityId = d.Parent, formats = new[] { "readable" } });
        Assert.True(export.StatusCode is HttpStatusCode.NotFound or (HttpStatusCode)422, $"export answered {(int)export.StatusCode}");
    }

    [Theory] // PLT-09 AC1/AC2 at the database floor, for every asset table: context A reads and updates none of B's rows and cannot insert a row for B; control: context B sees its rows
    [MemberData(nameof(Tables))]
    public async Task PLT09_GivenAssetTable_WhenContextAReadsUpdatesOrInsertsBRows_ThenRlsRefuses(string table)
    {
        var d = await DataAsync();
        var a = d.A.Org.OrgId;
        var b = d.B.Org.OrgId;
        string json;
        string cols;
        await using (var su = await fx.OpenAsync(DbRole.Super))
        {
            json = await Sql.ScalarAsync<string>(su, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE org_id = @b LIMIT 1", ("b", b));
            cols = await Sql.ScalarAsync<string>(su, """
                SELECT string_agg(quote_ident(column_name), ', ' ORDER BY ordinal_position) FROM information_schema.columns
                WHERE table_schema = 'app' AND table_name = @t AND is_generated = 'NEVER'
                """, ("t", table));
        }

        Assert.False(string.IsNullOrEmpty(json), $"setup: organization B has no row in app.{table}");
        var touch = table == "asset_closure" ? "depth = depth" : "row_version = row_version + 1";

        var control = await fx.AsAppAsync(b, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b)));
        Assert.True(control > 0, $"negative control: context B must see its own app.{table} rows");

        var read = await fx.AsAppAsync(a, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b)));
        Assert.Equal(0, read);
        if (table == "asset_status_event")
        {
            // append-only: ww_app holds no UPDATE at all, for any organization
            var denied = await fx.AsAppAsync(a, c => Sql.RaisesAsync(c, $"UPDATE app.{table} SET {touch} WHERE org_id = @b", ("b", b)));
            Assert.Equal("42501", denied.SqlState);
        }
        else
        {
            Assert.Equal(0, await fx.AsAppAsync(a, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET {touch} WHERE org_id = @b", ("b", b))));
        }

        var withNewId = table == "asset_closure" ? "@j::jsonb" : "jsonb_set(@j::jsonb, '{id}', to_jsonb(uuidv7()))";
        var ex = await fx.AsAppAsync(a, c => Sql.RaisesAsync(c,
            $"INSERT INTO app.{table} ({cols}) SELECT {cols} FROM jsonb_populate_record(NULL::app.{table}, {withNewId})", ("j", json)));
        Assert.Equal("42501", ex.SqlState);
    }

    [Fact] // AST-11 S5: a safety-critical asset of B is a 404 for A on read and write (including clearing the flag); the flag and the row are unchanged in B; never listed or exported for A
    public async Task AST11_S5_GivenSafetyCriticalAssetOfB_WhenOrgAReadsOrWrites_Then404AndFlagUnchanged()
    {
        var d = await DataAsync();
        var adminB = await fx.AdminAsync(d.B);
        var (classId, locationId) = await ParentPlacementAsync(adminB, d);
        var asset = await R4Assets.CreateAssetAsync(adminB, R4Assets.NewAsset(classId, locationId, "Safety hoist", "ISOS-B-SAFE", safety: true));

        await AssertOtherOrganizationGets404Async(d, asset, "ISOS-B-SAFE");
        Assert.True((bool)(await R4Assets.DetailAsync(adminB, asset))["safetyCritical"]!);
    }

    [Fact] // AST-16 S6: a retired asset of B is a 404 for A on read and write (including reactivate); it stays retired in B; never listed (retired included) or exported for A
    public async Task AST16_S6_GivenRetiredAssetOfB_WhenOrgAReadsOrReactivates_Then404AndStillRetired()
    {
        var d = await DataAsync();
        var adminB = await fx.AdminAsync(d.B);
        var (classId, locationId) = await ParentPlacementAsync(adminB, d);
        var asset = await R4Assets.CreateAssetAsync(adminB, R4Assets.NewAsset(classId, locationId, "Retired fan", "ISOR-B-RET"));
        var reason = await fx.ListValueAsync(d.B.Org.OrgId, "Retirement reason", "end_of_life");
        await R2.OkJsonAsync(await adminB.PostAsync($"/api/v1/assets/{asset}/retire", new { reasonValueId = reason, rowVersion = await R4Assets.RowVersionAsync(adminB, asset) }));

        await AssertOtherOrganizationGets404Async(d, asset, "ISOR-B-RET");
        Assert.Equal("retired", (string)(await R4Assets.DetailAsync(adminB, asset))["status"]!);
    }

    [Fact] // AST-18 S5: an asset of B with commercial values is a 404 for A on read, write and its cost view; the values are unchanged in B; never listed or exported for A
    public async Task AST18_S5_GivenAssetOfBWithCommercialValues_WhenOrgAReadsOrWrites_Then404AndValuesUnchanged()
    {
        var d = await DataAsync();
        var adminB = await fx.AdminAsync(d.B);
        var (classId, locationId) = await ParentPlacementAsync(adminB, d);
        var asset = await R4Assets.CreateAssetAsync(adminB, R4Assets.NewAsset(classId, locationId, "Costed compressor", "ISOC-B-COM",
            purchaseCost: 4200m, install: new DateOnly(2026, 3, 1), purchase: new DateOnly(2026, 2, 1)));

        await AssertOtherOrganizationGets404Async(d, asset, "ISOC-B-COM");
        Assert.Equal(4200m, (decimal)(await R4Assets.DetailAsync(adminB, asset))["purchaseCost"]!);
    }

    [Fact] // AST-26 S6: B's restricted asset (edit restricted to a named role) is a 404 for A on read and write; unchanged in B; never listed or exported for A
    public async Task AST26_S6_GivenRestrictedAssetOfB_WhenOrgAReadsOrWrites_Then404AndNothingWritten()
    {
        var d = await DataAsync();
        var adminB = await fx.AdminAsync(d.B);
        // control: the child really is restricted in B (the restriction is listed for B and targets it)
        Assert.Contains(await R2.OkArrayAsync(await adminB.GetAsync("/api/v1/asset-restrictions")), r => (string)r!["id"]! == d.Restriction.ToString());
        Assert.Equal(1L, await fx.CountAsync(d.B.Org.OrgId, "SELECT count(*) FROM app.asset_edit_restriction WHERE id = @r AND applies_to = 'asset' AND asset_id = @a AND active", ("r", d.Restriction), ("a", d.Child)));

        await AssertOtherOrganizationGets404Async(d, d.Child, "ISO-B-2");
    }

    private static async Task<(Guid ClassId, Guid LocationId)> ParentPlacementAsync(ApiClient adminB, BData d)
    {
        var parent = await R4Assets.DetailAsync(adminB, d.Parent);
        return (Guid.Parse((string)parent["classId"]!), Guid.Parse((string)parent["locationId"]!));
    }

    /// <summary>
    /// The "Another organization gets 404" check for one asset of B: from A every read and write by id is a 404 identical to a
    /// never-existing id and is audited as a denial in A; nothing is written in B (no audit event on the asset, same row version
    /// and status); A's search (retired included) and a single-record export never include it, while B finds it (negative control).
    /// </summary>
    private async Task AssertOtherOrganizationGets404Async(BData d, Guid asset, string tag)
    {
        var adminA = await fx.AdminAsync(d.A);
        var adminB = await fx.AdminAsync(d.B);
        var before = await R4Assets.DetailAsync(adminB, asset);
        const string writtenInB = "SELECT count(*) FROM audit.audit_event WHERE entity_id = @id";
        const string denied = "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied'";
        var auditBefore = await fx.CountAsync(d.B.Org.OrgId, writtenInB, ("id", asset));
        var deniedBefore = await fx.CountAsync(d.A.Org.OrgId, denied);

        var requests = new List<(HttpMethod Method, string Path, object? Body)>
        {
            (HttpMethod.Get, "/api/v1/assets/{asset}", null),
            (HttpMethod.Put, "/api/v1/assets/{asset}", new { name = "Hijack", classId = Guid.NewGuid(), safetyCritical = false, purchaseCost = 1m, rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/assets/{asset}/status", new { status = "standby", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/assets/{asset}/retire", new { reasonText = "x", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/assets/{asset}/reactivate", new { reason = "x", rowVersion = 1 }),
            (HttpMethod.Get, "/api/v1/assets/{asset}/cost", null),
            (HttpMethod.Get, "/api/v1/timeline/assets/{asset}", null),
        };

        foreach (var (method, path, body) in requests)
        {
            var cross = await adminA.SendAsync(method, path.Replace("{asset}", asset.ToString()), body);
            var never = await adminA.SendAsync(method, path.Replace("{asset}", Ids.New().ToString()), body);
            Assert.True(cross.StatusCode == HttpStatusCode.NotFound, $"{method} {path}: expected 404 across organizations, got {(int)cross.StatusCode}: {await cross.Content.ReadAsStringAsync()}");
            Assert.Equal(HttpStatusCode.NotFound, never.StatusCode);
            Assert.Equal(await BodyWithoutTrace(never), await BodyWithoutTrace(cross));
        }

        // nothing was written in B; the denials were audited in A
        Assert.Equal(auditBefore, await fx.CountAsync(d.B.Org.OrgId, writtenInB, ("id", asset)));
        Assert.True(await fx.CountAsync(d.A.Org.OrgId, denied) >= deniedBefore + 2 * requests.Count);
        var after = await R4Assets.DetailAsync(adminB, asset);
        Assert.Equal((int)before["rowVersion"]!, (int)after["rowVersion"]!);
        Assert.Equal((string)before["status"]!, (string)after["status"]!);

        // A's search never includes it, retired or not (negative control: B finds it); a single-record export from A is refused like a missing record
        Assert.Empty((await R2.OkJsonAsync(await adminA.GetAsync($"/api/v1/assets?search={tag}&showRetired=true")))["items"]!.AsArray());
        Assert.Single((await R2.OkJsonAsync(await adminB.GetAsync($"/api/v1/assets?search={tag}&showRetired=true")))["items"]!.AsArray());
        var export = await adminA.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "asset", entityId = asset, formats = new[] { "readable" } });
        Assert.True(export.StatusCode is HttpStatusCode.NotFound or (HttpStatusCode)422, $"export answered {(int)export.StatusCode}");
    }
}
