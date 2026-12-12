using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// MR8-06 request-context headers (X-Device-Id, X-Client-Time, X-Client-Clock-Offset-Ms, X-App-Version,
/// X-Client-Platform) into the audit context (G3, D34, R8-08). RED today: no middleware reads these headers, so the
/// audit row's device fields stay null. Developer adjustment (R1a): the write used is an existing cookie-route TIME
/// ENTRY add (REUSE; the request create needs site and location lookups this fixture does not carry), because the
/// headers must work for any authenticated write, not only bearer ones.
/// </summary>
public sealed class R1aRequestContextAuditTests(TestDatabase fx)
{
    private const string DeviceId = "iphone-4F2A";

    private async Task<(ApiClient Client, Guid Wo)> WriterAsync(string key)
    {
        // Developer adjustment (R1a): a known-good audited write - time add on an in-progress order (the fixture of R1aClientIdRouteTests)
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "ctx", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec, title: "Context header probe order");
        return (tec.Client, wo);
    }

    private async Task<Guid> OrgOfAsync(string key) => (await WoQa.SetupAsync(fx, key)).O.Org.OrgId;

    private static async Task<Guid> RequestIdOfAsync(HttpResponseMessage res)
    {
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"the write succeeds ({(int)res.StatusCode})");
        var body = await ApiClient.JsonAsync(res);
        var id = (string?)body["id"] ?? (string?)body["requestId"];
        Assert.False(string.IsNullOrEmpty(id), "the create answers its id");
        return Guid.Parse(id!);
    }

    private static async Task<string> AuditRowAsync(TestDatabase fx, Guid org, Guid entityId)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT to_jsonb(e)::text FROM audit.audit_event e WHERE entity_id = @id ORDER BY occurred_at DESC LIMIT 1", ("id", entityId)));
        Assert.NotEmpty(rows); // detector control: the write is audited at all
        return rows[0];
    }

    [Fact] // MR8-06-AC1: the headers land in the audit row; recorded_at stays the server clock
    public async Task MR806_AC1_GivenContextHeaders_WhenWriting_ThenAuditRowCarriesThem()
    {
        var (admin, wo) = await WriterAsync("r8-ctx");
        admin.Headers["X-Device-Id"] = DeviceId;
        admin.Headers["X-Client-Time"] = "2026-11-12T07:01:00Z";
        admin.Headers["X-Client-Clock-Offset-Ms"] = "-420000";
        try
        {
            var id = await RequestIdOfAsync(await admin.PostAsync($"/api/v1/work-orders/{wo}/time", new { hours = 1.0m, note = "QA MR8-06 AC1" }));
            var row = await AuditRowAsync(fx, await OrgOfAsync("r8-ctx"), id);
            Assert.Contains(DeviceId, row, StringComparison.Ordinal);
            Assert.Contains("2026-11-12T07:01:00", row, StringComparison.Ordinal);
            Assert.Contains("-420000", row, StringComparison.Ordinal);
        }
        finally
        {
            admin.Headers.Remove("X-Device-Id");
            admin.Headers.Remove("X-Client-Time");
            admin.Headers.Remove("X-Client-Clock-Offset-Ms");
        }
    }

    [Fact] // MR8-06-AC2: a request without the headers behaves exactly as before, null device fields
    public async Task MR806_AC2_GivenNoHeaders_WhenWriting_ThenUnchangedAndNullFields()
    {
        var (admin, wo) = await WriterAsync("r8-ctx");
        var id = await RequestIdOfAsync(await admin.PostAsync($"/api/v1/work-orders/{wo}/time", new { hours = 1.0m, note = "QA MR8-06 AC2" }));
        var row = await AuditRowAsync(fx, await OrgOfAsync("r8-ctx"), id);
        Assert.DoesNotContain(DeviceId, row, StringComparison.Ordinal);
    }

    [Fact] // MR8-06-AC3: malformed headers never fail the write; noted client_context_invalid; bad values not stored
    public async Task MR806_AC3_GivenMalformedHeaders_WhenWriting_ThenWriteSucceedsAndInvalidNoted()
    {
        var (admin, wo) = await WriterAsync("r8-ctx");
        var longDevice = new string('x', 101);
        admin.Headers["X-Client-Time"] = "tomorrow";
        admin.Headers["X-Device-Id"] = longDevice;
        try
        {
            var id = await RequestIdOfAsync(await admin.PostAsync($"/api/v1/work-orders/{wo}/time", new { hours = 1.0m, note = "QA MR8-06 AC3" }));
            var row = await AuditRowAsync(fx, await OrgOfAsync("r8-ctx"), id);
            Assert.Contains("client_context_invalid", row, StringComparison.Ordinal);
            Assert.DoesNotContain(longDevice, row, StringComparison.Ordinal);
            Assert.DoesNotContain("tomorrow", row, StringComparison.Ordinal);
        }
        finally
        {
            admin.Headers.Remove("X-Client-Time");
            admin.Headers.Remove("X-Device-Id");
        }
    }
}
