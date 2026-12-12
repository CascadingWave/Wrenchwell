using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>Round R5a helpers: upload, dry run, commit and read import batches through the API; build synthetic CSV files.</summary>
public static class R5Imports
{
    // Run 9 R4 (disclosed amendment, register K624, extended): D40 imports never set the safety-critical flag; the fixture writes the current assets template (no safety_critical column)
    public const string AssetHeader = "external_key,name,class,location,tag,serial_number,manufacturer,model,description,criticality,install_date,purchase_date,purchase_cost,replacement_value,supplier_name,parent_external_key,catch_all";

    public static Task<HttpResponseMessage> UploadAsync(ApiClient c, string kind, string csv, string fileName = "import.csv") =>
        UploadBytesAsync(c, kind, Encoding.UTF8.GetBytes(csv), fileName);

    public static Task<HttpResponseMessage> UploadBytesAsync(ApiClient c, string kind, byte[] content, string fileName = "import.csv") =>
        c.PostAsync("/api/v1/imports", new { kind, fileName, contentBase64 = Convert.ToBase64String(content) });

    public static async Task<JsonObject> StageAsync(ApiClient c, string kind, string csv, string fileName = "import.csv") =>
        await R3.CreatedJsonAsync(await UploadAsync(c, kind, csv, fileName));

    public static Task<HttpResponseMessage> RunAsync(ApiClient c, Guid id, string step, string mode = "create_only", bool skipBadRows = false, int rowVersion = -1) =>
        RunWithVersionAsync(c, id, step, mode, skipBadRows, rowVersion);

    private static async Task<HttpResponseMessage> RunWithVersionAsync(ApiClient c, Guid id, string step, string mode, bool skip, int rowVersion)
    {
        if (rowVersion < 0) rowVersion = (int)(await DetailAsync(c, id))["rowVersion"]!;
        return await c.PostAsync($"/api/v1/imports/{id}/{step}", new { mode, skipBadRows = skip, rowVersion });
    }

    public static async Task<JsonObject> DryRunAsync(ApiClient c, Guid id, string mode = "create_only", bool skip = false) =>
        await R2.OkJsonAsync(await RunAsync(c, id, "dry-run", mode, skip));

    public static async Task<JsonObject> CommitAsync(ApiClient c, Guid id, string mode = "create_only", bool skip = false) =>
        await R2.OkJsonAsync(await RunAsync(c, id, "commit", mode, skip));

    public static async Task<JsonObject> DetailAsync(ApiClient c, Guid id) => await R2.OkJsonAsync(await c.GetAsync($"/api/v1/imports/{id}"));

    public static async Task<List<JsonObject>> RowsAsync(ApiClient c, Guid id, string? outcome = null)
    {
        var all = new List<JsonObject>();
        for (var page = 1; ; page++)
        {
            var res = await R2.OkJsonAsync(await c.GetAsync($"/api/v1/imports/{id}/rows?page={page}&pageSize=200{(outcome is null ? string.Empty : "&outcome=" + outcome)}"));
            var items = res["items"]!.AsArray().Select(i => (JsonObject)i!).ToList();
            all.AddRange(items);
            if (all.Count >= (int)res["total"]! || items.Count == 0) return all;
        }
    }

    public static Guid Id(JsonObject o) => Guid.Parse((string)o["id"]!);

    public static int Count(JsonObject detail, string outcome) => (int)detail["counts"]![outcome]!;

    /// <summary>An "Area" location type plus locations with external keys and short codes under the org's main site (code MP), through a committed import.</summary>
    public static async Task<(Guid Room1, Guid Room2)> LocationsAsync(this TestDatabase fx, ApprovalOrg o, ApiClient admin, string suffix)
    {
        await fx.LocationAsync(o.Org.OrgId, o.Org.SiteId, "Type seed " + suffix); // makes sure the "Area" node type exists
        var csv = $"external_key,name,node_type,short_code,parent_external_key,parent_path,description\nLOC-{suffix}-1,Room one {suffix},Area,R1{suffix},,MP,\nLOC-{suffix}-2,Room two {suffix},Area,R2{suffix},,MP,\n";
        var batch = await StageAsync(admin, "locations", csv);
        var done = await CommitAsync(admin, Id(batch));
        if ((string)done["status"]! != "committed") throw new InvalidOperationException("setup: location import did not commit");
        var ids = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT id FROM app.location_node WHERE external_key = ANY(@k) ORDER BY external_key",
            ("k", new[] { $"LOC-{suffix}-1", $"LOC-{suffix}-2" })));
        return (Guid.Parse(ids[0]), Guid.Parse(ids[1]));
    }

    /// <summary>An assets file with <paramref name="rows"/> rows in one location and class; rows listed in <paramref name="bad"/> (1-based data row index) are broken in different ways.</summary>
    public static string AssetsCsv(string prefix, string className, string location, int rows, params int[] bad)
    {
        var sb = new StringBuilder(AssetHeader).Append('\n');
        for (var i = 1; i <= rows; i++)
        {
            var cls = className;
            var tag = $"{prefix}-T{i:D5}";
            var install = "2024-01-15";
            if (bad.Contains(i))
            {
                switch (Array.IndexOf(bad, i) % 3)
                {
                    case 0: cls = "No such class"; break;
                    case 1: install = "15/01/2024"; break;
                    default: tag = string.Empty; break;
                }
            }

            sb.Append($"{prefix}-{i:D5},Imported pump {prefix} {i},{cls},{location},{tag},SN-{prefix}-{i:D5},Northfield Pumps,NF-200,,,{install},2024-01-01,1250.00,,,,no\n");
        }

        return sb.ToString();
    }

    public static Task<long> AssetsWithPrefixAsync(this TestDatabase fx, Guid org, string prefix) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset WHERE external_key LIKE @p", ("p", prefix + "-%"));

    public static Task<long> AuditCountAsync(this TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event");

    public static async Task AssertProblemAsync(HttpResponseMessage res, HttpStatusCode status, string contains)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == status, $"expected {(int)status}, got {(int)res.StatusCode}: {body}");
        Assert.Contains(contains, body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The application id of an imported asset by its external key.</summary>
    public static Task<Guid> AssetIdAsync(this TestDatabase fx, Guid org, string externalKey) =>
        fx.RunAsync(org, sp => Task.FromResult(sp.GetRequiredService<AppDbContext>().Set<Asset>().Where(a => a.ExternalKey == externalKey).Select(a => a.Id).Single()));

    public static Guid NewId() => Ids.New();
}
