using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Imports;

namespace Wrenchwell.Tests.Integration.Imports;

/// <summary>
/// AST-08 S7 and PLT-09 AC1 for the import tables: organization A cannot read, run, undo or download B's batch by id
/// (404 identical to a never-existing id, nothing written in B), A's list never shows it; at the database floor RLS
/// refuses a cross-organization read, update and insert on app.import_batch and app.import_row_result, with a negative
/// control; platform.import_template is read-only for the application role.
/// </summary>
public sealed class ImportIsolationTests(TestDatabase fx)
{
    public static readonly TheoryData<string> Tables = new() { "import_batch", "import_row_result" };

    private sealed record BData(ApprovalOrg A, ApprovalOrg B, Guid Committed, Guid Staged);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static BData? _data;

    private async Task<BData> DataAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_data is not null) return _data;
            var a = await R2.OrgAsync(fx, "imp-iso-a");
            var b = await R2.OrgAsync(fx, "imp-iso-b");
            var adminB = await fx.AdminAsync(b);
            await fx.LocationsAsync(b, adminB, "B");
            await fx.ClassAsync(b.Org.OrgId, "Pumps iso");
            var committed = await StageAsync(adminB, "assets", AssetsCsv("ISO", "Pumps iso", "LOC-B-1", 3, 2));
            await CommitAsync(adminB, Id(committed), skip: true);
            var staged = await StageAsync(adminB, "assets", AssetsCsv("ISS", "Pumps iso", "LOC-B-1", 2));
            _data = new BData(a, b, Id(committed), Id(staged));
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

    [Fact] // AST-08 S7: another organization gets 404 for a read and a write attempt (identical to a never-existing id); nothing is written in B; A's list never includes B's batch
    public async Task AST08_S7_GivenOrgBBatch_WhenOrgAReadsOrWritesById_Then404IdenticalAndNothingWritten()
    {
        var d = await DataAsync();
        var adminA = await fx.AdminAsync(d.A);
        var adminB = await fx.AdminAsync(d.B);
        var before = await DetailAsync(adminB, d.Committed);
        var stagedBefore = await DetailAsync(adminB, d.Staged);
        var requests = new List<(HttpMethod Method, string Path, object? Body)>
        {
            (HttpMethod.Get, "/api/v1/imports/{c}", null),
            (HttpMethod.Get, "/api/v1/imports/{c}/rows", null),
            (HttpMethod.Get, "/api/v1/imports/{c}/error-file", null),
            (HttpMethod.Get, "/api/v1/imports/{c}/source-file", null),
            (HttpMethod.Get, "/api/v1/imports/{c}/undo-check", null),
            (HttpMethod.Post, "/api/v1/imports/{c}/undo", new { reason = "x", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/imports/{s}/dry-run", new { mode = "create_only", skipBadRows = false, rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/imports/{s}/commit", new { mode = "create_only", skipBadRows = false, rowVersion = 1 }),
        };

        foreach (var (method, path, body) in requests)
        {
            string Fill(Guid c, Guid s) => path.Replace("{c}", c.ToString()).Replace("{s}", s.ToString());
            var cross = await adminA.SendAsync(method, Fill(d.Committed, d.Staged), body);
            var never = await adminA.SendAsync(method, Fill(Ids.New(), Ids.New()), body);
            Assert.True(cross.StatusCode == HttpStatusCode.NotFound, $"{method} {path}: expected 404 across organizations, got {(int)cross.StatusCode}: {await cross.Content.ReadAsStringAsync()}");
            Assert.Equal(HttpStatusCode.NotFound, never.StatusCode);
            Assert.Equal(await BodyWithoutTrace(never), await BodyWithoutTrace(cross));
        }

        var after = await DetailAsync(adminB, d.Committed);
        Assert.Equal((int)before["rowVersion"]!, (int)after["rowVersion"]!);
        Assert.Equal("committed", (string)after["status"]!);
        Assert.Equal((int)stagedBefore["rowVersion"]!, (int)(await DetailAsync(adminB, d.Staged))["rowVersion"]!);
        Assert.Equal(0, await fx.AssetsWithPrefixAsync(d.B.Org.OrgId, "ISS"));

        // A's list never includes B's batches (negative control: B's list does)
        Assert.DoesNotContain((await R2.OkJsonAsync(await adminA.GetAsync("/api/v1/imports?pageSize=200")))["items"]!.AsArray(), i => (string)i!["id"]! == d.Committed.ToString());
        Assert.Contains((await R2.OkJsonAsync(await adminB.GetAsync("/api/v1/imports?pageSize=200")))["items"]!.AsArray(), i => (string)i!["id"]! == d.Committed.ToString());
    }

    [Theory] // PLT-09 at the database floor for the import tables: context A reads and updates none of B's rows and cannot insert a row for B; control: context B sees its rows
    [MemberData(nameof(Tables))]
    public async Task PLT09_GivenImportTable_WhenContextAReadsUpdatesOrInsertsBRows_ThenRlsRefuses(string table)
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
        var control = await fx.AsAppAsync(b, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b)));
        Assert.True(control > 0, $"negative control: context B must see its own app.{table} rows");
        Assert.Equal(0, await fx.AsAppAsync(a, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b))));
        Assert.Equal(0, await fx.AsAppAsync(a, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b))));
        var ex = await fx.AsAppAsync(a, c => Sql.RaisesAsync(c,
            $"INSERT INTO app.{table} ({cols}) SELECT {cols} FROM jsonb_populate_record(NULL::app.{table}, jsonb_set(@j::jsonb, '{{id}}', to_jsonb(uuidv7())))", ("j", json)));
        Assert.Equal("42501", ex.SqlState);
    }

    [Fact] // the installed templates are platform data: the application role reads them and cannot insert, change or delete them (control: it can read)
    public async Task PLT31_GivenImportTemplateTable_WhenApplicationRoleWrites_ThenRefused()
    {
        var d = await DataAsync();
        var a = d.A.Org.OrgId;
        Assert.True(await fx.AsAppAsync(a, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM platform.import_template")) >= 4);
        Assert.Equal("42501", (await fx.AsAppAsync(a, c => Sql.RaisesAsync(c, "UPDATE platform.import_template SET import_order = 9"))).SqlState);
        Assert.Equal("42501", (await fx.AsAppAsync(a, c => Sql.RaisesAsync(c, "DELETE FROM platform.import_template"))).SqlState);
        Assert.Equal("42501", (await fx.AsAppAsync(a, c => Sql.RaisesAsync(c,
            "INSERT INTO platform.import_template (id, target_kind, version, columns_def, import_order, template_file_ref, created_by, updated_by) VALUES (uuidv7(), 'assets', 99, '[]', 1, 'x', @a, @a)",
            ("a", a)))).SqlState);
    }
}
