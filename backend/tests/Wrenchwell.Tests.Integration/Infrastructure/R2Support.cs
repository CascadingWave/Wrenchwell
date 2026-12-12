using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>A throwaway organization with two administrators (creator-cannot-approve, D34, needs a second person).</summary>
public sealed record ApprovalOrg(SeededOrg Org, Guid Admin2Id, string Admin2Email, string Admin2Name);

/// <summary>Round R2 helpers: throwaway organizations, business dates, superuser setup statements, zip reading.</summary>
public static class R2
{
    public const string Admin2Name = "Bea Approver";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, ApprovalOrg> Orgs = [];

    /// <summary>
    /// A fresh organization per key (provisioned once per run, cached): baseline, a site, Ada Admin, Theo Tech and a
    /// second administrator "Bea Approver", created through UserService in a unit of work like the R1 fixture users.
    /// Tests that change retention, purge or chain state use their own key so they never disturb Alpha/Bravo.
    /// </summary>
    public static async Task<ApprovalOrg> OrgAsync(TestDatabase fx, string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Orgs.TryGetValue(key, out var o)) return o;
            var code = $"qa-{key}";
            var org = await fx.SeedOrgAsync(code, $"QA {key} Facilities");
            var email = $"approver@{code}.test";
            var id = await fx.CreateUserAsync(org.OrgId, Admin2Name, email, BaselineRoles.Administrator);
            o = new ApprovalOrg(org, id, email, Admin2Name);
            Orgs[key] = o;
            return o;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static Task<ApiClient> AdminAsync(this TestDatabase fx, ApprovalOrg o) => fx.SessionAsync(o.Org.Code, o.Org.AdminEmail);

    public static Task<ApiClient> Admin2Async(this TestDatabase fx, ApprovalOrg o) => fx.SessionAsync(o.Org.Code, o.Admin2Email);

    public static Task<ApiClient> TechAsync(this TestDatabase fx, ApprovalOrg o) => fx.SessionAsync(o.Org.Code, o.Org.TechEmail);

    /// <summary>The organization's business date today (its default time zone).</summary>
    public static Task<DateOnly> TodayAsync(this TestDatabase fx, Guid org) =>
        fx.RunAsync(org, sp => BusinessDate.TodayAsync(sp.GetRequiredService<AppDbContext>(), default));

    public static Task<T> InScopeAsync<T>(this TestDatabase fx, Guid org, Func<IServiceProvider, Task<T>> work) => fx.RunAsync(org, work);

    /// <summary>
    /// Test-setup statement as the database superuser with triggers off for this session only
    /// (session_replication_role = replica). Used to back-date retention stamps and to simulate tampering inside the
    /// disposable test database; never used to assert product behaviour.
    /// </summary>
    public static async Task<int> SuperExecWithoutTriggersAsync(this TestDatabase fx, string sql, params (string Name, object? Value)[] p)
    {
        await using var conn = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(conn, "SET session_replication_role = replica");
        try
        {
            return await Sql.ExecAsync(conn, sql, p);
        }
        finally
        {
            await Sql.ExecAsync(conn, "SET session_replication_role = origin");
        }
    }

    public static async Task<int> SuperExecAsync(this TestDatabase fx, string sql, params (string Name, object? Value)[] p)
    {
        await using var conn = await fx.OpenAsync(DbRole.Super);
        return await Sql.ExecAsync(conn, sql, p);
    }

    /// <summary>Back-dates one record's retention stamp (superuser, triggers off: the monotonic trigger forbids shortening by design).</summary>
    public static Task<int> BackdateStampAsync(this TestDatabase fx, Guid org, Guid recordId, DateOnly until) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE rules.retention_stamp SET retain_until = @u WHERE org_id = @o AND record_id = @r", ("u", until), ("o", org), ("r", recordId));

    public static Task<string?> StampStatusAsync(this TestDatabase fx, Guid org, Guid recordId) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, "SELECT status FROM rules.retention_stamp WHERE record_id = @r", ("r", recordId)));

    public static Task<DateOnly?> RetainUntilAsync(this TestDatabase fx, Guid org, Guid recordId) =>
        fx.AsAppAsync(org, async c =>
        {
            await using var cmd = new NpgsqlCommand("SELECT retain_until FROM rules.retention_stamp WHERE record_id = @r", c);
            cmd.Parameters.AddWithValue("r", recordId);
            var v = await cmd.ExecuteScalarAsync();
            return v is DateOnly d ? d : v is DateTime dt ? DateOnly.FromDateTime(dt) : (DateOnly?)null;
        });

    public static Task<Guid> RecordTypeIdAsync(this TestDatabase fx, Guid org, string code) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM rules.record_type WHERE code = @c", ("c", code)));

    public static async Task<JsonObject> OkJsonAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"expected 200, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static async Task<JsonArray> OkArrayAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"expected 200, got {(int)res.StatusCode}: {text}");
        return JsonNode.Parse(text)!.AsArray();
    }

    public static async Task AssertStatusAsync(HttpStatusCode expected, HttpResponseMessage res)
    {
        if (res.StatusCode != expected)
        {
            Assert.Fail($"expected {(int)expected}, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        }
    }

    /// <summary>Approves an organization retention override: proposed by Ada, approved by Bea (D33/D34). Returns the policy id.</summary>
    public static async Task<Guid> ApproveRetentionAsync(this TestDatabase fx, ApprovalOrg o, string recordTypeCode, int value, string unit)
    {
        var typeId = await fx.RecordTypeIdAsync(o.Org.OrgId, recordTypeCode);
        var admin = await fx.AdminAsync(o);
        var proposed = await OkJsonAsync(await admin.PostAsync("/api/v1/records/proposals",
            new { recordTypeId = typeId, periodValue = value, periodUnit = unit, basis = "company_policy", sourceCitation = "QA test policy", effectiveFrom = (DateOnly?)null }));
        var proposalId = (string)proposed["id"]!;
        var approver = await fx.Admin2Async(o);
        var approved = await OkJsonAsync(await approver.PostAsync($"/api/v1/records/proposals/{proposalId}/approve", null));
        return Guid.Parse((string)approved["policyId"]!);
    }

    /// <summary>A single-record export (both formats) of a user through the API; returns the manifest id.</summary>
    public static async Task<Guid> ExportUserAsync(ApiClient client, Guid userId)
    {
        var res = await client.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "app_user", entityId = userId, formats = new[] { "readable", "electronic" } });
        return Guid.Parse((string)(await OkJsonAsync(res))["id"]!);
    }

    public static async Task<Dictionary<string, byte[]>> UnzipAsync(byte[] zip)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        foreach (var e in archive.Entries)
        {
            await using var s = e.Open();
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            entries[e.FullName] = ms.ToArray();
        }

        return entries;
    }

    public static async Task<Dictionary<string, byte[]>> DownloadExportAsync(ApiClient client, Guid id)
    {
        var res = await client.GetAsync($"/api/v1/exports/{id}/download");
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"download: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        return await UnzipAsync(await res.Content.ReadAsByteArrayAsync());
    }
}
