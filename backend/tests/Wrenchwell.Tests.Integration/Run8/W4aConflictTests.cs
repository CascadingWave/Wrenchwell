using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 WIRING ROUND W4a (QA Engineer, tests first, RED): the SERVER half of "Keep mine" (MR8-18-AC1, MOB-09-R8-AC2; K8-85
/// audit item 7 "the Keep mine reason has no server field"). When the technician keeps their value, the app raises the
/// conflict with BOTH values AND the technician's reason (POST /api/v1/mobile/sync/conflicts), and the planner's list
/// (GET /api/v1/sync-conflicts, work_orders.edit) shows that reason so the planner decides knowing why.
/// Contract pinned here (ruling owed on the name): the raise body gains <c>reason</c> (the technician's words, trimmed, at
/// most 500 characters - the same cap as the planner's resolution reason); the list row gains <c>deviceReason</c>.
/// Fields are reached by JSON name, so this compiles before the DTOs change.
/// Red reason today: RaiseConflictRequest (MobileSyncContracts.cs) has no Reason, so the reason is dropped on the floor, and
/// SyncConflictRow has no DeviceReason - the field is absent from the JSON; an over-long reason is not refused.
/// </summary>
public sealed class W4aConflictTests(TestDatabase fx)
{
    private sealed record Tech(WoQa.Ctx X, R8.MobileSession S, R3bQa.U Web);

    private async Task<Tech> TechAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "tec", WoQa.Roles("TEC"), null);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, s, new R3bQa.U(u.Id, u.Web, "Mo Bile tec", u.Email));
    }

    private static string Op() => Guid.CreateVersion7().ToString();

    [Fact] // MR8-18-AC1 / MOB-09-R8-AC2: the Keep mine reason is kept with the conflict and shown to the planner
    public async Task W4a_GivenKeepMineWithAReason_WhenRaised_ThenThePlannerListShowsTheReason()
    {
        var t = await TechAsync("r8-w4a-c1");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W4a keep mine reason probe");
        const string reason = "Started on site at 07:40 before the office changed it";
        var raise = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/conflicts",
            new { recordType = "work_order", recordId = wo, field = "status", deviceValue = "in_progress", serverValue = "on_hold", reason = "  " + reason + "  " },
            operationId: Op());
        Assert.True(raise.IsSuccessStatusCode, $"the conflict is raised ({(int)raise.StatusCode}: {await raise.Content.ReadAsStringAsync()})");

        var planner = await R3bQa.UserAsync(fx, t.X, "PLN", "plan", t.X.O.Org.SiteId);
        var row = (await R2.OkJsonAsync(await planner.Client.GetAsync("/api/v1/sync-conflicts")))["items"]!.AsArray()
            .Select(i => i!.AsObject()).Single(i => (string?)i["recordId"] == wo.ToString());
        Assert.Equal("open", (string?)row["status"]);
        Assert.True(row.ContainsKey("deviceReason"), "the row carries deviceReason (the technician's Keep mine reason)");
        Assert.Equal(reason, (string?)row["deviceReason"]); // trimmed, never altered
    }

    [Fact] // the reason field's boundary (QA checklist: max length + 1): 501 characters is refused 422 on "reason", nothing raised
    public async Task W4a_GivenAKeepMineReasonOver500Characters_WhenRaised_Then422OnReasonAndNothingStored()
    {
        var t = await TechAsync("r8-w4a-c2");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W4a keep mine reason cap probe");
        var raise = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/conflicts",
            new { recordType = "work_order", recordId = wo, field = "status", deviceValue = "in_progress", serverValue = "on_hold", reason = new string('r', 501) },
            operationId: Op());
        var body = await raise.Content.ReadAsStringAsync();
        Assert.True(raise.StatusCode == HttpStatusCode.UnprocessableEntity, $"an over-long reason is refused 422 ({(int)raise.StatusCode}: {body})");
        Assert.NotNull(JsonNode.Parse(body)!["errors"]?["reason"]); // the field error names "reason"
        Assert.Equal(0L, await fx.CountAsync(t.X.Org, "SELECT count(*) FROM app.sync_conflict WHERE record_id = @r", ("r", wo)));
    }
}
