using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 FINAL W6 pass W6-E (Developer, red first; ruling K8-116 (3)/(4)):
/// (3) MR8-19-AC3: an op refused 403 at apply that the device hands to the quarantine intake carries
///     <c>applyStatus = 403</c> on its envelope and is held with reasonCode <c>forbidden</c> - but only while the user and the
///     device are still active: user_deactivated and device_revoked are checked by the SERVER and keep precedence (the device
///     is never trusted for a reason the server can check itself). An envelope without applyStatus stays auth_lost.
/// (4) MR8-18-AC3: NEW GET /api/v1/mobile/sync/quarantine (mobile bearer only, 401 without): ONLY the calling device's own
///     held and decided items in its organization {id, opId, kind, status, reasonCode, decisionReason, decidedAt, createdAt},
///     newest first, bounded; the administrator's accept / reject and reason show there once made.
/// </summary>
public sealed class W6eQuarantineTests(TestDatabase fx)
{
    private const string Route = "/api/v1/mobile/sync/quarantine";

    private sealed record Tech(WoQa.Ctx X, R8.MobileUser U, R3bQa.U Web, R8.MobileSession S);

    private async Task<Tech> TechAsync(string key, string who = "tec", WoQa.Ctx? x = null)
    {
        x ??= await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, who, WoQa.Roles("TEC"), null);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, u, new R3bQa.U(u.Id, u.Web, "Mo Bile " + who, u.Email), s);
    }

    /// <summary>A12 envelope plus the device-reported apply refusal (K8-116 (3)).</summary>
    private static object Refused(Guid opId, string kind, string path, object body, int? applyStatus) => new
    {
        opId, kind, method = "POST", path, body,
        occurredAt = DateTimeOffset.UtcNow.AddHours(-1).ToString("O"),
        clientTime = DateTimeOffset.UtcNow.ToString("O"),
        applyStatus,
    };

    private async Task HandAsync(Tech t, params object[] envelopes)
    {
        var res = await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, t.S.DeviceSecret, envelopes);
        Assert.True(res.IsSuccessStatusCode, $"intake accepts ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
    }

    private Task<string> ReasonOfAsync(Tech t, Guid op) => fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<string>(c,
        "SELECT reason_code FROM app.sync_quarantine_item WHERE client_operation_id = @o", ("o", op.ToString())));

    private async Task<List<JsonObject>> MineAsync(Tech t)
    {
        var res = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, Route);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the device reads its quarantine items ({(int)res.StatusCode}: {text})");
        return JsonNode.Parse(text)!["items"]!.AsArray().Select(i => i!.AsObject()).ToList();
    }

    // ============================================================================ (3) forbidden at apply

    [Fact] // MR8-19-AC3: a 403 at apply with the user and device active is held as forbidden; no applyStatus stays auth_lost
    public async Task W6e_GivenA403AtApply_WhenHandedToIntake_ThenHeldAsForbidden()
    {
        var t = await TechAsync("r8-w6e-q1");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W6e forbidden probe");
        var forbidden = Guid.CreateVersion7();
        var lost = Guid.CreateVersion7();
        await HandAsync(t,
            Refused(forbidden, "time_entry", $"/api/v1/work-orders/{wo}/time", new { id = forbidden, hours = 1.0m, note = "W6e forbidden" }, 403),
            Refused(lost, "time_entry", $"/api/v1/work-orders/{wo}/time", new { id = lost, hours = 1.0m, note = "W6e lost" }, null));

        Assert.Equal("forbidden", await ReasonOfAsync(t, forbidden));
        Assert.Equal("auth_lost", await ReasonOfAsync(t, lost));
    }

    [Fact] // the server-checked reasons keep precedence: a deactivated user's 403 envelope is user_deactivated, a revoked device's device_revoked
    public async Task W6e_GivenDeactivatedUserOrRevokedDevice_WhenA403IsHanded_ThenTheServerReasonWins()
    {
        var a = await TechAsync("r8-w6e-q2");
        var woA = await R5aQa.InProgressAsync(fx, a.X, a.Web, title: "W6e precedence probe");
        await R8.DeactivateAsync(fx, a.X.O, a.U.Id, "QA W6e precedence");
        var opA = Guid.CreateVersion7();
        await HandAsync(a, Refused(opA, "time_entry", $"/api/v1/work-orders/{woA}/time", new { id = opA, hours = 1.0m, note = "W6e deactivated" }, 403));
        Assert.Equal("user_deactivated", await ReasonOfAsync(a, opA));

        var b = await TechAsync("r8-w6e-q2", "tec2", a.X);
        await R8.DeviceRevokeAsync(fx, b.X.Admin, b.S.DeviceId, "QA W6e precedence revoke");
        var opB = Guid.CreateVersion7();
        await HandAsync(b, Refused(opB, "note", "/api/v1/work-orders/x/comments", new { body = "W6e revoked" }, 403));
        Assert.Equal("device_revoked", await ReasonOfAsync(b, opB));
    }

    [Fact] // any other device-reported status is not a reason the device can set: it stays auth_lost (and an absurd value is not a 500)
    public async Task W6e_GivenAnotherApplyStatus_WhenHanded_ThenAuthLost()
    {
        var t = await TechAsync("r8-w6e-q3");
        var op = Guid.CreateVersion7();
        await HandAsync(t, Refused(op, "note", "/api/v1/work-orders/x/comments", new { body = "W6e 500" }, 500));
        Assert.Equal("auth_lost", await ReasonOfAsync(t, op));
    }

    // ============================================================================ (4) the device read

    [Fact] // MR8-18-AC3 happy path: the device reads its own held items, then the administrator's accept and reject with their reasons
    public async Task W6e_GivenMyHeldItems_WhenTheAdministratorDecides_ThenTheDeviceReadsStatusReasonAndDecision()
    {
        var t = await TechAsync("r8-w6e-r1");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W6e device read probe");
        var signOp = Guid.CreateVersion7();
        var timeOp = Guid.CreateVersion7();
        await HandAsync(t,
            Refused(signOp, "signature", "/api/v1/signatures", new { id = signOp, subjectType = "work_order", subjectId = wo, meaning = "Completed" }, 403),
            Refused(timeOp, "time_entry", $"/api/v1/work-orders/{wo}/time", new { id = timeOp, hours = 1.0m, note = "W6e read time" }, null));

        var held = await MineAsync(t);
        var sign = held.Single(i => (string?)i["opId"] == signOp.ToString());
        Assert.Equal("held", (string?)sign["status"]);
        Assert.Equal("forbidden", (string?)sign["reasonCode"]);
        Assert.Equal("signature", (string?)sign["kind"]);
        Assert.Null((string?)sign["decisionReason"]);
        Assert.Null((string?)sign["decidedAt"]);
        Assert.Equal("auth_lost", (string?)held.Single(i => (string?)i["opId"] == timeOp.ToString())["reasonCode"]);
        Assert.DoesNotContain("body", sign.Select(p => p.Key)); // metadata only - the envelope body never comes back
        Assert.DoesNotContain("path", sign.Select(p => p.Key));

        var signId = (string)sign["id"]!;
        var timeId = (string)held.Single(i => (string?)i["opId"] == timeOp.ToString())["id"]!;
        Assert.True((await t.X.Admin.PostAsync($"/api/v1/devices/quarantine/{signId}/accept", new { reason = "Signed again at the desk" })).IsSuccessStatusCode);
        Assert.True((await t.X.Admin.PostAsync($"/api/v1/devices/quarantine/{timeId}/reject", new { reason = "Hours were already booked" })).IsSuccessStatusCode);

        var after = await MineAsync(t);
        var accepted = after.Single(i => (string?)i["id"] == signId);
        Assert.Equal("accepted", (string?)accepted["status"]);
        Assert.StartsWith("Signed again at the desk", (string?)accepted["decisionReason"], StringComparison.Ordinal);
        Assert.NotNull(accepted["decidedAt"]);
        // K8-136 F2 (added assertion): a signature is never replayed - the accept is reviewed only, so the device is told so
        Assert.False((bool?)accepted["replayed"] ?? true, "K8-136 F2: an accepted signature is not replayed (re-entered at the office)");
        var rejected = after.Single(i => (string?)i["id"] == timeId);
        Assert.False((bool?)rejected["replayed"] ?? true, "K8-136 F2: a rejected envelope is never replayed");
        Assert.Equal("rejected", (string?)rejected["status"]);
        Assert.Equal("Hours were already booked", (string?)rejected["decisionReason"]);
        Assert.NotNull(rejected["decidedAt"]);

        // newest first
        var created = after.Select(i => DateTimeOffset.Parse((string)i["createdAt"]!)).ToList();
        Assert.Equal(created.OrderByDescending(c => c).ToList(), created);
    }

    [Fact] // negative: another device's items (same organization) are never returned
    public async Task W6e_GivenAnotherDevicesItem_WhenIRead_ThenItIsNotReturned()
    {
        var a = await TechAsync("r8-w6e-r2");
        var b = await TechAsync("r8-w6e-r2", "tec2", a.X);
        Assert.NotEqual(a.S.DeviceId, b.S.DeviceId);
        var mine = Guid.CreateVersion7();
        var theirs = Guid.CreateVersion7();
        await HandAsync(a, Refused(mine, "note", "/api/v1/work-orders/x/comments", new { body = "W6e mine" }, 403));
        await HandAsync(b, Refused(theirs, "note", "/api/v1/work-orders/x/comments", new { body = "W6e theirs" }, 403));

        var aSees = (await MineAsync(a)).Select(i => (string?)i["opId"]).ToList();
        Assert.Contains(mine.ToString(), aSees);
        Assert.DoesNotContain(theirs.ToString(), aSees);
        var bSees = (await MineAsync(b)).Select(i => (string?)i["opId"]).ToList();
        Assert.Contains(theirs.ToString(), bSees);
        Assert.DoesNotContain(mine.ToString(), bSees);
    }

    [Fact] // negative: another organization's items are never returned; no bearer is 401 and a web cookie session is 401
    public async Task W6e_GivenAnotherOrgsItem_WhenIRead_ThenItIsNotReturnedAndNoBearerIs401()
    {
        var a = await TechAsync("r8-w6e-r3a");
        var b = await TechAsync("r8-w6e-r3b");
        var foreign = Guid.CreateVersion7();
        await HandAsync(b, Refused(foreign, "note", "/api/v1/work-orders/x/comments", new { body = "W6e foreign" }, 403));

        Assert.DoesNotContain((await MineAsync(a)).Select(i => (string?)i["opId"]), i => i == foreign.ToString());
        Assert.Contains((await MineAsync(b)).Select(i => (string?)i["opId"]), i => i == foreign.ToString()); // positive control

        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.Raw(fx).GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await a.Web.Client.GetAsync(Route)).StatusCode); // cookie never reaches /mobile/*
    }
}
