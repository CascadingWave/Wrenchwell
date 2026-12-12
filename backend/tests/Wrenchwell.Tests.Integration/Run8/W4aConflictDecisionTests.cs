using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 WIRING ROUND W4a (Developer, red first; ruling K8-96 (3)/(4)): the device side of conflict decisions.
/// (a) "Keep theirs" is recorded on the server: POST /api/v1/mobile/sync/conflicts with <c>decision = "keep_theirs"</c>
///     stores the conflict already resolved_server (the technician decided, their device value kept, a reason recorded);
///     the default decision ("keep_mine") leaves it open for the planner.
/// (b) NEW device-scoped GET /api/v1/mobile/sync/conflicts (bearer only): ONLY the calling device's own conflicts with
///     status, decision and the planner's reason; nothing of another device or another organization; 401 without a bearer.
/// </summary>
public sealed class W4aConflictDecisionTests(TestDatabase fx)
{
    private sealed record Tech(WoQa.Ctx X, R8.MobileSession S, R3bQa.U Web);

    private async Task<Tech> TechAsync(string key, string who = "tec", WoQa.Ctx? x = null)
    {
        x ??= await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, who, WoQa.Roles("TEC"), null);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, s, new R3bQa.U(u.Id, u.Web, "Mo Bile " + who, u.Email));
    }

    private static string Op() => Guid.CreateVersion7().ToString();

    private async Task<Guid> RaiseAsync(Tech t, Guid wo, object body)
    {
        var raise = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/conflicts", body, operationId: Op());
        var text = await raise.Content.ReadAsStringAsync();
        Assert.True(raise.IsSuccessStatusCode, $"the conflict is raised ({(int)raise.StatusCode}: {text})");
        return Guid.Parse((string)JsonNode.Parse(text)!["id"]!);
    }

    private async Task<List<JsonObject>> MineAsync(Tech t)
    {
        var res = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/conflicts");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the device reads its conflicts ({(int)res.StatusCode}: {text})");
        return JsonNode.Parse(text)!["items"]!.AsArray().Select(i => i!.AsObject()).ToList();
    }

    [Fact] // MR8-18-AC2 / K8-96 (4): Keep theirs is recorded server-side as resolved_server with the device value kept
    public async Task W4a_GivenKeepTheirs_WhenRaised_ThenThePlannerListShowsResolvedServerWithTheDeviceValue()
    {
        var t = await TechAsync("r8-w4a-d1");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W4a keep theirs probe");
        var id = await RaiseAsync(t, wo, new { recordType = "work_order", recordId = wo, field = "status", deviceValue = "in_progress", serverValue = "on_hold", decision = "keep_theirs" });

        var planner = await R3bQa.UserAsync(fx, t.X, "PLN", "plan", t.X.O.Org.SiteId);
        var row = (await R2.OkJsonAsync(await planner.Client.GetAsync("/api/v1/sync-conflicts")))["items"]!.AsArray()
            .Select(i => i!.AsObject()).Single(i => (string?)i["id"] == id.ToString());
        Assert.Equal("resolved_server", (string?)row["status"]);
        Assert.Equal("in_progress", (string?)row["deviceValue"]); // nothing discarded
        Assert.Equal(t.Web.Id.ToString(), (string?)row["resolvedBy"]); // the technician decided, not a planner
        Assert.False(string.IsNullOrWhiteSpace((string?)row["resolutionReason"]));

        // a decided conflict cannot be decided again by the planner
        var again = await planner.Client.PostAsync($"/api/v1/sync-conflicts/{id}/resolve", new { choice = "device", reason = "Second thoughts" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact] // the decision vocabulary is closed: anything else is 422 on "decision", nothing stored
    public async Task W4a_GivenAnUnknownDecision_WhenRaised_Then422OnDecision()
    {
        var t = await TechAsync("r8-w4a-d2");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W4a decision vocabulary probe");
        var raise = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/conflicts",
            new { recordType = "work_order", recordId = wo, field = "status", deviceValue = "in_progress", serverValue = "on_hold", decision = "merge_it" },
            operationId: Op());
        var body = await raise.Content.ReadAsStringAsync();
        Assert.True(raise.StatusCode == HttpStatusCode.UnprocessableEntity, $"422 ({(int)raise.StatusCode}: {body})");
        Assert.NotNull(JsonNode.Parse(body)!["errors"]?["decision"]);
        Assert.Equal(0L, await fx.CountAsync(t.X.Org, "SELECT count(*) FROM app.sync_conflict WHERE record_id = @r", ("r", wo)));
    }

    [Fact] // K8-96 (3) happy path: the device reads its own conflict open, then the planner's decision and reason
    public async Task W4a_GivenMyConflict_WhenThePlannerDecides_ThenTheDeviceReadsStatusDecisionAndReason()
    {
        var t = await TechAsync("r8-w4a-d3");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W4a device read probe");
        var id = await RaiseAsync(t, wo, new { recordType = "work_order", recordId = wo, field = "status", deviceValue = "in_progress", serverValue = "on_hold", reason = "Was on site" });

        var open = (await MineAsync(t)).Single(i => (string?)i["id"] == id.ToString());
        Assert.Equal("open", (string?)open["status"]);
        Assert.Null((string?)open["decision"]);
        Assert.Equal("Was on site", (string?)open["deviceReason"]);

        var planner = await R3bQa.UserAsync(fx, t.X, "PLN", "plan", t.X.O.Org.SiteId);
        const string decided = "Office hold stands until the part arrives";
        var res = await planner.Client.PostAsync($"/api/v1/sync-conflicts/{id}/resolve", new { choice = "server", reason = decided });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var after = (await MineAsync(t)).Single(i => (string?)i["id"] == id.ToString());
        Assert.Equal("resolved_server", (string?)after["status"]);
        Assert.Equal("server", (string?)after["decision"]);
        Assert.Equal(decided, (string?)after["resolutionReason"]);
        Assert.NotNull(after["resolvedAt"]);
        Assert.Equal(wo.ToString(), (string?)after["recordId"]);
    }

    [Fact] // negative: another device's conflict (same organization) is never returned
    public async Task W4a_GivenAnotherDevicesConflict_WhenIRead_ThenItIsNotReturned()
    {
        var a = await TechAsync("r8-w4a-d4");
        var b = await TechAsync("r8-w4a-d4", "tec2", a.X);
        Assert.NotEqual(a.S.DeviceId, b.S.DeviceId);
        var wo = await R5aQa.InProgressAsync(fx, a.X, a.Web, title: "W4a other device probe");
        var mine = await RaiseAsync(a, wo, new { recordType = "work_order", recordId = wo, field = "status", deviceValue = "in_progress", serverValue = "on_hold" });
        var theirs = await RaiseAsync(b, wo, new { recordType = "work_order", recordId = wo, field = "status", deviceValue = "completed", serverValue = "on_hold" });

        var aSees = (await MineAsync(a)).Select(i => (string?)i["id"]).ToList();
        Assert.Contains(mine.ToString(), aSees);
        Assert.DoesNotContain(theirs.ToString(), aSees);
        var bSees = (await MineAsync(b)).Select(i => (string?)i["id"]).ToList();
        Assert.Contains(theirs.ToString(), bSees);
        Assert.DoesNotContain(mine.ToString(), bSees);
    }

    [Fact] // negative: another organization's conflict is never returned; and no bearer is 401
    public async Task W4a_GivenAnotherOrgsConflict_WhenIRead_ThenItIsNotReturnedAndNoBearerIs401()
    {
        var a = await TechAsync("r8-w4a-d5a");
        var b = await TechAsync("r8-w4a-d5b");
        var woB = await R5aQa.InProgressAsync(fx, b.X, b.Web, title: "W4a cross tenant probe");
        var foreign = await RaiseAsync(b, woB, new { recordType = "work_order", recordId = woB, field = "status", deviceValue = "in_progress", serverValue = "on_hold" });

        Assert.DoesNotContain((await MineAsync(a)).Select(i => (string?)i["id"]), i => i == foreign.ToString());
        Assert.Contains((await MineAsync(b)).Select(i => (string?)i["id"]), i => i == foreign.ToString()); // positive control

        var anon = await R8.Raw(fx).GetAsync("/api/v1/mobile/sync/conflicts");
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
    }
}
