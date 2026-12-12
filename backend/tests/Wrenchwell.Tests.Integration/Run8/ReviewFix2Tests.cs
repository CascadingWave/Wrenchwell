using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 REVIEW FIX ROUND 2 (head f3f6ad0, verify notes in Runs\Run8\work\reviews\verify_f3f6ad0.md). Written RED
/// FIRST by the QA Engineer. Finding 1: the R1a-10 spoof check compares X-Device-Id to InstallId.ToString("N"), but
/// the real app sends the device ROW id exactly as the token response gave it (session.ts acceptTokensAsync ->
/// client.ts X-Device-Id), so every real request is stamped client_context_invalid - audit noise that cannot
/// separate a spoof from normal traffic. The fix accepts either identity of the AUTHENTICATED device (row id or
/// install id, any Guid format) while still stamping InstallId "N" as the audit device_id. Small helpers are
/// duplicated from R1aReviewFixTests (its own file-local idiom), never referenced across classes.
/// </summary>
public sealed class ReviewFix2Tests(TestDatabase fx)
{
    // ------------------------------------------------------------------------------------------------ helpers (R1aReviewFixTests idiom)

    /// <summary>A bearer request with extra headers (R8.BearerAsync has no free header slot).</summary>
    private async Task<HttpResponseMessage> BearerWithAsync(string token, HttpMethod method, string path, object? body, IDictionary<string, string> extra)
    {
        using var req = new HttpRequestMessage(method, path);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        req.Headers.TryAddWithoutValidation("X-App-Version", R8.AppVersion);
        req.Headers.TryAddWithoutValidation("X-Client-Platform", R8.Platform);
        foreach (var (k, v) in extra) req.Headers.TryAddWithoutValidation(k, v);
        if (body is not null) req.Content = JsonContent.Create(body);
        return await R8.Raw(fx).SendAsync(req);
    }

    private async Task<JsonObject> AuditRowAsync(Guid org, Guid entityId)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT to_jsonb(e)::text FROM audit.audit_event e WHERE entity_id = @id ORDER BY occurred_at DESC LIMIT 1", ("id", entityId)));
        Assert.NotEmpty(rows); // detector control: the write is audited at all
        return (JsonNode.Parse(rows[0]) as JsonObject)!;
    }

    private async Task<(R8.MobileSession S, Guid Wo, Guid Org)> BearerWriterAsync(string key, string userKey)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "fix2", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec, title: "Review fix 2 bearer audit order");
        var u = await R8.EnrolledUserAsync(fx, x.O.Org.OrgId, x.O.Org.Code, userKey); // baseline Technician: execute on every site
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return (s, wo, x.O.Org.OrgId);
    }

    private async Task<JsonObject> BearerTimeAuditAsync(R8.MobileSession s, Guid wo, Guid org, IDictionary<string, string> extra)
    {
        var res = await BearerWithAsync(s.AccessToken, HttpMethod.Post, $"/api/v1/work-orders/{wo}/time", new { hours = 1.0m, note = "QA FR2" }, extra);
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"the bearer write succeeds ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
        var id = Guid.Parse((string)(await ApiClient.JsonAsync(res))["id"]!);
        return await AuditRowAsync(org, id);
    }

    // ------------------------------------------------------------------------------------------------ 1 X-Device-Id vs install id format

    [Fact] // FR2_1a RED today: the app sends the device ROW id from the token response, so the "N"-install compare flags EVERY real request
    public async Task FR2_1a_GivenRealAppDeviceRowIdHeader_WhenAudited_ThenInstallRecordedAndNotFlaggedInvalid()
    {
        var (s, wo, org) = await BearerWriterAsync("r8-fix2-dev", "fr2a");
        var row = await BearerTimeAuditAsync(s, wo, org, new Dictionary<string, string> { ["X-Device-Id"] = s.DeviceId.ToString() });
        Assert.Equal(s.InstallId.ToString("N"), (string?)row["device_id"]);
        Assert.DoesNotContain("client_context_invalid", row.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FR2_1b RED today: the HYPHENATED install id is the same device too; only the "N" spelling escapes the flag
    public async Task FR2_1b_GivenHyphenatedInstallIdHeader_WhenAudited_ThenInstallRecordedAndNotFlaggedInvalid()
    {
        var (s, wo, org) = await BearerWriterAsync("r8-fix2-dev", "fr2b");
        var row = await BearerTimeAuditAsync(s, wo, org, new Dictionary<string, string> { ["X-Device-Id"] = s.InstallId.ToString() });
        Assert.Equal(s.InstallId.ToString("N"), (string?)row["device_id"]);
        Assert.DoesNotContain("client_context_invalid", row.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FR2_1c sibling (green today, must stay green): the "N" install spelling matches and is not flagged
    public async Task FR2_1c_GivenNFormatInstallIdHeader_WhenAudited_ThenInstallRecordedAndNotFlaggedInvalid()
    {
        var (s, wo, org) = await BearerWriterAsync("r8-fix2-dev", "fr2c");
        var row = await BearerTimeAuditAsync(s, wo, org, new Dictionary<string, string> { ["X-Device-Id"] = s.InstallId.ToString("N") });
        Assert.Equal(s.InstallId.ToString("N"), (string?)row["device_id"]);
        Assert.DoesNotContain("client_context_invalid", row.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FR2_1d sibling (green today, must stay green): a Guid of NEITHER identity is a genuine mismatch - flagged, install still recorded
    public async Task FR2_1d_GivenUnrelatedGuidHeader_WhenAudited_ThenInstallRecordedAndFlaggedInvalid()
    {
        var (s, wo, org) = await BearerWriterAsync("r8-fix2-dev", "fr2d");
        var row = await BearerTimeAuditAsync(s, wo, org, new Dictionary<string, string> { ["X-Device-Id"] = Guid.CreateVersion7().ToString() });
        Assert.Equal(s.InstallId.ToString("N"), (string?)row["device_id"]);
        Assert.Contains("client_context_invalid", row.ToJsonString(), StringComparison.Ordinal);
    }
}
