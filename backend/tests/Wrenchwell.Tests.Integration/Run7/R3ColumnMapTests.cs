using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R3, ONB-R7-5 interactive column mapping, red first. Gate 3: the ORIGINAL bytes are stored and hashed; the map is saved on
/// app.import_batch.column_map (header-name pairs, never values) and audited in the import_batch.uploaded payload; one function applies it
/// before redaction in upload, dry run, commit, redaction and the error file. Seams: R3Q3 (the upload's "columnMap"; an ignored column is
/// absent from the map and raises no "Unknown column" warning); 422 column_map_invalid for a bad map; one imports.batch.mapped event per
/// mapped upload. Synthetic data only.
/// </summary>
public sealed class R3ColumnMapTests(TestDatabase fx)
{
    private const string Mapped = "imports.batch.mapped";

    private static Task<HttpResponseMessage> UploadAsync(ApiClient c, string kind, byte[] content, Dictionary<string, string>? map, string fileName = "mapped.csv") =>
        c.PostAsync(ImportsPath, map is null
            ? (object)new { kind, fileName, contentBase64 = Convert.ToBase64String(content) }
            : new { kind, fileName, contentBase64 = Convert.ToBase64String(content), columnMap = map });

    private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

    private Task<string?> ColumnMapAsync(Guid org, Guid batch) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, "SELECT column_map::text FROM app.import_batch WHERE id = @b", ("b", batch)));

    private static async Task<string> OutcomesAsync(ApiClient c, Guid batch) =>
        string.Join(";", (await R5Imports.RowsAsync(c, batch)).OrderBy(r => (int)r["rowNumber"]!).Select(r => $"{(int)r["rowNumber"]!}:{S(r, "outcome")}"));

    private async Task<(ApprovalOrg O, ApiClient Admin)> LocationsOrgAsync(string key)
    {
        var (o, admin) = await OrgAsync(fx, key);
        await fx.LocationAsync(o.Org.OrgId, o.Org.SiteId, "Type seed " + Hex(4)); // the "Area" node type exists
        return (o, admin);
    }

    private static string LocationsFile(string headerLine, string tag) =>
        Csv(headerLine, $"Room one {tag},CM1-{tag},Area,C1{tag[..3]},MP,first room", $"Room two {tag},CM2-{tag},Area,C2{tag[..3]},MP,second room");

    private const string OwnHeader = "Site Name,Code,Kind,Short,Parent Path,Notes";
    private const string TemplateOrder = "name,external_key,node_type,short_code,parent_path,description";

    private static Dictionary<string, string> LocationsMap() => new()
    {
        ["Site Name"] = "name", ["Code"] = "external_key", ["Kind"] = "node_type", ["Short"] = "short_code", ["Parent Path"] = "parent_path",
    };

    // ================================================================================================ AC1

    [Fact] // ONB-R7-5-AC1 (red): a locations file with its own headers and a map: the stored source is byte-identical (hash equal), column_map holds the pairs, the dry run gives the same outcomes as the template-headed file, no "Unknown column Notes" warning, one imports.batch.mapped and the uploaded payload names the pairs (never values); the commit creates the rows
    public async Task ONB_R7_5_AC1_GivenOwnHeadersAndMap_WhenUploadedRunAndCommitted_ThenMappedLikeTemplate()
    {
        var (o, admin) = await LocationsOrgAsync("r3cm-ac1");
        var org = o.Org.OrgId;
        var tag = Hex(6);
        var mappedBytes = Bytes(LocationsFile(OwnHeader, tag));
        var seq = await SeqAsync(fx, org);

        var upload = await UploadAsync(admin, "locations", mappedBytes, LocationsMap());
        var staged = await R3.CreatedJsonAsync(upload);
        var batch = R5Imports.Id(staged);
        Assert.DoesNotContain("Unknown column", Text(staged["warnings"]), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(mappedBytes)), ((string?)staged["fileHash"] ?? string.Empty).ToUpperInvariant());
        var source = await admin.GetAsync($"{ImportsPath}/{batch}/source-file");
        Assert.True((await source.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(mappedBytes), "the stored source file is the file as chosen");

        var map = JsonNode.Parse(await ColumnMapAsync(org, batch) ?? "null") as JsonObject;
        Assert.True(map is not null, "column_map stored");
        Assert.Equal(5, map!.Count);
        Assert.Equal("name", (string?)map["Site Name"]);
        Assert.Equal(1L, await AuditSinceAsync(fx, org, Mapped, seq));
        var uploaded = Assert.Single(await PayloadsSinceAsync(fx, org, "import_batch.uploaded", seq));
        Assert.Contains("Site Name", uploaded, StringComparison.Ordinal);
        Assert.DoesNotContain("Room one", uploaded, StringComparison.Ordinal); // never cell values

        // the same rows with the template's own headers (another tag, same shape): the same outcomes
        var plain = R5Imports.Id(await R3.CreatedJsonAsync(await UploadAsync(admin, "locations", Bytes(LocationsFile(TemplateOrder, tag + "p")), null)));
        await R5Imports.DryRunAsync(admin, batch);
        await R5Imports.DryRunAsync(admin, plain);
        Assert.Equal(await OutcomesAsync(admin, plain), await OutcomesAsync(admin, batch));

        var done = await R5Imports.CommitAsync(admin, batch);
        Assert.Equal("committed", (string?)done["status"]);
        Assert.Equal(2L, await fx.CountAsync(org, "SELECT count(*) FROM app.location_node WHERE external_key = ANY(@k)", ("k", new[] { $"CM1-{tag}", $"CM2-{tag}" })));
    }

    // ================================================================================================ AC2

    [Fact] // ONB-R7-5-AC2 (regression net): a template-headed file uploaded without a map keeps column_map null and writes no imports.batch.mapped
    public async Task ONB_R7_5_AC2_GivenTemplateHeaders_WhenUploadedWithoutMap_ThenNoMapStored()
    {
        var (o, admin) = await LocationsOrgAsync("r3cm-ac2");
        var seq = await SeqAsync(fx, o.Org.OrgId);
        var batch = R5Imports.Id(await R3.CreatedJsonAsync(await UploadAsync(admin, "locations", Bytes(LocationsFile(TemplateOrder, Hex(6))), null)));
        Assert.Null(await ColumnMapAsync(o.Org.OrgId, batch));
        Assert.Equal(0L, await AuditSinceAsync(fx, o.Org.OrgId, Mapped, seq));
    }

    // ================================================================================================ AC3

    [Fact] // ONB-R7-5-AC3 (red): a vendors file whose tax id column is headed "TaxID" and mapped to tax_id: every non-empty tax id shows (hidden) in the staged rows and in the error file, never the value
    public async Task ONB_R7_5_AC3_GivenMappedRedactedColumn_WhenStagedAndErrorFileRead_ThenMasked()
    {
        var (_, admin) = await OrgAsync(fx, "r3cm-ac3");
        var tag = Hex(6);
        var csv = Csv("vendor_name,TaxID,notes", $"Valley Supply {tag},12-34{tag[..4]},good row", $"X,98-76{tag[..4]},name too short");
        var map = new Dictionary<string, string> { ["TaxID"] = "tax_id" };

        var batch = R5Imports.Id(await R3.CreatedJsonAsync(await UploadAsync(admin, "vendors", Bytes(csv), map)));
        var staged = string.Join("\n", (await R5Imports.RowsAsync(admin, batch)).Select(r => Text(r["rawValues"])));
        Assert.DoesNotContain($"12-34{tag[..4]}", staged, StringComparison.Ordinal);
        Assert.DoesNotContain($"98-76{tag[..4]}", staged, StringComparison.Ordinal);
        Assert.Contains("(hidden)", staged, StringComparison.Ordinal);

        await R5Imports.CommitAsync(admin, batch, skip: true);
        var error = await admin.GetAsync($"{ImportsPath}/{batch}/error-file");
        var text = await BodyAsync(error);
        Assert.True(error.StatusCode == HttpStatusCode.OK, $"error file: {(int)error.StatusCode} {text}");
        Assert.DoesNotContain($"98-76{tag[..4]}", text, StringComparison.Ordinal);
        Assert.Contains("(hidden)", text, StringComparison.Ordinal);
    }

    // ================================================================================================ AC4

    public static TheoryData<string> BadMaps() => new("two-to-one", "not-a-column", "101-pairs", "required-uncovered");

    [Theory] // ONB-R7-5-AC4 (red): two sources to one target, a target that is not a template column, 101 pairs and a map leaving a required column uncovered each answer 422 column_map_invalid naming the problem; nothing is stored
    [MemberData(nameof(BadMaps))]
    public async Task ONB_R7_5_AC4_GivenInvalidMap_WhenUploaded_Then422ColumnMapInvalid(string which)
    {
        var (o, admin) = await LocationsOrgAsync("r3cm-ac4-" + which);
        var map = LocationsMap();
        switch (which)
        {
            case "two-to-one": map["Notes"] = "name"; break;
            case "not-a-column": map["Notes"] = "no_such_column"; break;
            case "101-pairs":
                for (var i = 0; map.Count < 101; i++) map[$"Extra {i}"] = "description";
                break;
            default: map.Remove("Site Name"); break;
        }

        var before = await BatchesOfKindAsync(fx, o.Org.OrgId, "locations");
        var body = await RefusedAsync(await UploadAsync(admin, "locations", Bytes(LocationsFile(OwnHeader, Hex(6))), map), 422, "column_map_invalid", "map " + which);
        Assert.Contains("\"detail\"", body, StringComparison.Ordinal);
        Assert.Equal(before, await BatchesOfKindAsync(fx, o.Org.OrgId, "locations"));
    }

    // ================================================================================================ AC5

    [Fact] // ONB-R7-5-AC5 (red): a mapped draft re-runs on the stored map: a second dry run and the commit give the same results (no header error on re-read)
    public async Task ONB_R7_5_AC5_GivenMappedDraft_WhenRunAgain_ThenStoredMapReapplied()
    {
        var (o, admin) = await LocationsOrgAsync("r3cm-ac5");
        var tag = Hex(6);
        var batch = R5Imports.Id(await R3.CreatedJsonAsync(await UploadAsync(admin, "locations", Bytes(LocationsFile(OwnHeader, tag)), LocationsMap())));
        var first = await R5Imports.DryRunAsync(admin, batch);
        var firstOutcomes = await OutcomesAsync(admin, batch);
        var second = await R5Imports.DryRunAsync(admin, batch);
        Assert.Equal(Text(first["counts"]), Text(second["counts"]));
        Assert.Equal(firstOutcomes, await OutcomesAsync(admin, batch));
        Assert.Equal(2, R5Imports.Count(await R5Imports.CommitAsync(admin, batch), "created"));
        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.location_node WHERE external_key = ANY(@k)", ("k", new[] { $"CM1-{tag}", $"CM2-{tag}" })));
    }

    // ================================================================================================ AC6

    [Fact] // ONB-R7-5-AC6 (red): a mapped batch with two bad rows: the error file holds the person's own headers in the original order plus row_number and error, the two rows only
    public async Task ONB_R7_5_AC6_GivenMappedBatchWithBadRows_WhenErrorFileRead_ThenOwnHeadersKept()
    {
        var (_, admin) = await LocationsOrgAsync("r3cm-ac6");
        var tag = Hex(6);
        var csv = Csv(OwnHeader,
            $"Room ok {tag},CM1-{tag},Area,C1{tag[..3]},MP,fine",
            $"Room bad {tag},CM2-{tag},No such type,C2{tag[..3]},MP,bad type",
            $"Room bad two {tag},CM3-{tag},Area,C3{tag[..3]},NOWHERE-{tag},bad parent");
        var batch = R5Imports.Id(await R3.CreatedJsonAsync(await UploadAsync(admin, "locations", Bytes(csv), LocationsMap())));
        await R5Imports.CommitAsync(admin, batch, skip: true);

        var error = await admin.GetAsync($"{ImportsPath}/{batch}/error-file");
        var lines = Lines(await BodyAsync(error));
        Assert.Equal(OwnHeader + ",row_number,error", lines[0]);
        Assert.Equal(3, lines.Length);
    }

    // ================================================================================================ AC7

    [Fact] // ONB-R7-5-AC7 (red): organization B reading A's mapped batch gets 404 and no column_map
    public async Task ONB_R7_5_AC7_GivenOtherOrganization_WhenReadingMappedBatch_Then404()
    {
        var (_, adminA) = await LocationsOrgAsync("r3cm-ac7-a");
        var (_, adminB) = await OrgAsync(fx, "r3cm-ac7-b");
        var batch = R5Imports.Id(await R3.CreatedJsonAsync(await UploadAsync(adminA, "locations", Bytes(LocationsFile(OwnHeader, Hex(6))), LocationsMap())));
        var res = await adminB.GetAsync($"{ImportsPath}/{batch}");
        await StatusAsync(res, HttpStatusCode.NotFound, "B reads A's mapped batch");
        Assert.DoesNotContain("Site Name", await BodyAsync(res), StringComparison.Ordinal);
    }

    [Fact] // NC1_ (negative control for AC7): A reads its own mapped batch (200) and the detail answers columnMap
    public async Task NC1_ONB_R7_5_AC7_GivenOwnOrganization_WhenReadingMappedBatch_ThenColumnMapShown()
    {
        var (_, adminA) = await LocationsOrgAsync("r3cm-nc1");
        var batch = R5Imports.Id(await R3.CreatedJsonAsync(await UploadAsync(adminA, "locations", Bytes(LocationsFile(OwnHeader, Hex(6))), LocationsMap())));
        var detail = await R5Imports.DetailAsync(adminA, batch);
        Assert.Equal("name", (string?)detail["columnMap"]?["Site Name"]);
    }

    [Fact] // ONB-R7-5-AC7 (red): for EVERY framework kind (users included), the template's example file with every header renamed and mapped back stages and dry-runs to the same outcomes as the template-headed file (one function for all kinds)
    public async Task ONB_R7_5_AC7_GivenEveryKind_WhenRenamedAndMapped_ThenSameOutcomesAsTemplate()
    {
        var (_, admin) = await OrgAsync(fx, "r3cm-ac7k");
        var kinds = (await R2.OkArrayAsync(await admin.GetAsync($"{ImportsPath}/templates"))).Select(t => (string)t!["kind"]!).ToList();
        Assert.Contains("users", kinds);
        var failures = new List<string>();
        foreach (var kind in kinds)
        {
            var template = await BodyAsync(await admin.GetAsync($"{ImportsPath}/templates/{kind}/csv"));
            var lines = Lines(template);
            var header = Cells(lines[0]);
            var renamed = header.Select(h => "Src " + h).ToArray();
            var map = header.ToDictionary(h => "Src " + h, h => h);
            var body = string.Join("\n", lines.Skip(1)) + "\n";
            var plainRes = await UploadAsync(admin, kind, Bytes(lines[0] + "\n" + body), null, kind + "-plain.csv");
            var mappedRes = await UploadAsync(admin, kind, Bytes(string.Join(",", renamed) + "\n" + body), map, kind + "-mapped.csv");
            if (mappedRes.StatusCode != HttpStatusCode.Created)
            {
                failures.Add($"{kind}: mapped upload {(int)mappedRes.StatusCode} {await BodyAsync(mappedRes)}");
                continue;
            }

            if (plainRes.StatusCode != HttpStatusCode.Created)
            {
                failures.Add($"{kind}: plain upload {(int)plainRes.StatusCode}");
                continue;
            }

            var plain = R5Imports.Id((JsonNode.Parse(await BodyAsync(plainRes)) as JsonObject)!);
            var mapped = R5Imports.Id((JsonNode.Parse(await BodyAsync(mappedRes)) as JsonObject)!);
            await R5Imports.RunAsync(admin, plain, "dry-run");
            await R5Imports.RunAsync(admin, mapped, "dry-run");
            var (p, m) = (await OutcomesAsync(admin, plain), await OutcomesAsync(admin, mapped));
            if (p != m) failures.Add($"{kind}: outcomes differ (template {p}, mapped {m})");
        }

        Assert.True(failures.Count == 0, "mapping by kind:\n" + string.Join("\n", failures));
    }
}
