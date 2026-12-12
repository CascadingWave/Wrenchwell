using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Assets;

/// <summary>
/// Organization isolation for every table round R5c writes (the "Another organization gets 404" scenarios of AST-19
/// S5, AST-20 S5, AST-21 S5, AST-23 S5 and AST-09 S6 for class field values): through the API organization A cannot
/// read or change B's documents, revisions, files, warranties, parts-list lines, cost or class field values by id
/// (404 identical to a never-existing id, nothing written in B, the denial audited in A); at the database floor RLS
/// refuses a cross-organization read, update and insert, with a negative control.
/// </summary>
public sealed class AssetRecordIsolationTests(TestDatabase fx)
{
    public static readonly TheoryData<string> Tables = new()
    {
        "document", "document_revision", "file_object", "warranty", "warranty_document", "asset_bom_line", "custom_field_value",
    };

    private static readonly string[] Counted = ["document", "document_revision", "file_object", "warranty", "warranty_document", "asset_bom_line", "custom_field_value"];

    private sealed record BData(ApprovalOrg A, ApprovalOrg B, Guid Asset, Guid Document, Guid Field);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static BData? _data;

    /// <summary>Organization B holds rows in every R5c table, created through B's own API (class field definitions are data setup).</summary>
    private async Task<BData> DataAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_data is not null) return _data;
            var a = await R2.OrgAsync(fx, "rec-iso-a");
            var b = await R2.OrgAsync(fx, "rec-iso-b");
            await fx.StructureAsync(a);
            var s = await fx.StructureAsync(b);
            var admin = await fx.AdminAsync(b);
            var field = await fx.ClassFieldAsync(b.Org.OrgId, s.PumpClass, "Isolation rating", "text", "\"secret-b\"");
            var asset = await R4Assets.CreateAssetAsync(admin, new
            {
                name = "Isolated chiller", classId = s.PumpClass, locationId = s.Room1, tag = "REC-ISO-B", safetyCritical = false, catchAll = false, quickCreate = false,
                purchaseCost = 9999m,
            });
            var doc = R4.Id(await R5Records.AddDocumentAsync(admin, asset, await fx.CategoryAsync(b.Org.OrgId), "B secret manual", "b secret"));
            await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/assets/{asset}/warranties", R5Records.NewWarranty("B Provider", new DateOnly(2026, 1, 1), new DateOnly(2028, 1, 1), documents: [doc])));
            await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/assets/{asset}/bom", new { partDescription = "B seal", quantity = 1m }));
            _data = new BData(a, b, asset, doc, field);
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

    private async Task<Dictionary<string, long>> CountsAsync(Guid org)
    {
        var counts = new Dictionary<string, long>();
        foreach (var t in Counted) counts[t] = await fx.CountAsync(org, $"SELECT count(*) FROM app.{t}");
        return counts;
    }

    [Fact] // AST-19 S5, AST-20 S5, AST-21 S5, AST-23 S5 via the API: every read and write of B's ids from A is a 404 identical to a never-existing id; B is unchanged; denials audited in A
    public async Task PLT09_AC1_GivenOrgBAssetRecords_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten()
    {
        var d = await DataAsync();
        var adminA = await fx.AdminAsync(d.A);
        var before = await CountsAsync(d.B.Org.OrgId);
        var deniedBefore = await fx.CountAsync(d.A.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied'");
        var categoryA = await fx.CategoryAsync(d.A.Org.OrgId);

        var requests = new List<(HttpMethod Method, string Path, Func<object?> Body)>
        {
            (HttpMethod.Get, "/api/v1/assets/{asset}/documents", () => null),
            (HttpMethod.Post, "/api/v1/assets/{asset}/documents", () => R5Records.Form("x.pdf", "application/pdf", R5Records.Pdf("hijack"),
                new Dictionary<string, string?> { ["title"] = "Hijack", ["categoryValueId"] = categoryA.ToString() })),
            (HttpMethod.Post, "/api/v1/documents/{doc}/revisions", () => R5Records.Form("x.pdf", "application/pdf", R5Records.Pdf("hijack"), new Dictionary<string, string?> { ["rowVersion"] = "1" })),
            (HttpMethod.Post, "/api/v1/documents/{doc}/archive", () => new { reason = "hijack", rowVersion = 1 }),
            (HttpMethod.Get, "/api/v1/documents/{doc}/revisions/1/file", () => null),
            (HttpMethod.Get, "/api/v1/assets/{asset}/warranties", () => null),
            (HttpMethod.Post, "/api/v1/assets/{asset}/warranties", () => R5Records.NewWarranty("Hijack", new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1))),
            (HttpMethod.Get, "/api/v1/assets/{asset}/bom", () => null),
            (HttpMethod.Post, "/api/v1/assets/{asset}/bom", () => new { partDescription = "Hijack", quantity = 1m }),
            (HttpMethod.Get, "/api/v1/assets/{asset}/cost", () => null),
            (HttpMethod.Get, "/api/v1/assets/{asset}/custom-fields", () => null),
            (HttpMethod.Put, "/api/v1/assets/{asset}/custom-fields", () => new { fields = new[] { new { definitionId = d.Field, value = "hijack" } } }),
        };

        foreach (var (method, path, body) in requests)
        {
            string Fill(Guid asset, Guid doc) => path.Replace("{asset}", asset.ToString()).Replace("{doc}", doc.ToString());
            var cross = await adminA.SendAsync(method, Fill(d.Asset, d.Document), body());
            var never = await adminA.SendAsync(method, Fill(Ids.New(), Ids.New()), body());
            Assert.True(cross.StatusCode == HttpStatusCode.NotFound, $"{method} {path}: expected 404 across organizations, got {(int)cross.StatusCode}: {await cross.Content.ReadAsStringAsync()}");
            Assert.Equal(HttpStatusCode.NotFound, never.StatusCode);
            Assert.Equal(await BodyWithoutTrace(never), await BodyWithoutTrace(cross));
        }

        // nothing was written in B; the denials were audited in A
        Assert.Equal(before, await CountsAsync(d.B.Org.OrgId));
        Assert.True(await fx.CountAsync(d.A.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied'") >= deniedBefore + 2 * requests.Count);

        // A's class-field definitions never include B's; negative control: B's own requests succeed
        var adminB = await fx.AdminAsync(d.B);
        Assert.Equal(HttpStatusCode.OK, (await adminB.GetAsync($"/api/v1/documents/{d.Document}/revisions/1/file")).StatusCode);
        Assert.Single((await R2.OkJsonAsync(await adminB.GetAsync($"/api/v1/assets/{d.Asset}/bom")))["items"]!.AsArray());
        Assert.Equal("secret-b", (string)(await R2.OkJsonAsync(await adminB.GetAsync($"/api/v1/assets/{d.Asset}/custom-fields")))["fields"]![0]!["value"]!);
    }

    [Theory] // PLT-09 AC1/AC2 at the database floor, for every R5c table: context A reads and updates none of B's rows and cannot insert a row for B; control: context B sees its rows
    [MemberData(nameof(Tables))]
    public async Task PLT09_GivenAssetRecordTable_WhenContextAReadsUpdatesOrInsertsBRows_ThenRlsRefuses(string table)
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
}
