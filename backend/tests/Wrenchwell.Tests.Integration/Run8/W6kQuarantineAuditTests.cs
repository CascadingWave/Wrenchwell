using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 K8-119 #5 (count half; QA Engineer, tests first, RED): the mobile.quarantine.received audit's <c>forbidden</c> count
/// counts the INSERTED rows only. Today (MobileQuarantineService.IntakeAsync) it counts every de-duplicated envelope with
/// applyStatus 403, so a re-upload of envelopes already held audits <c>held: 0, forbidden: 3</c>.
/// CONTRACT: forbidden = the number of rows this upload inserted with reasonCode forbidden (0 on a pure replay); held and the
/// reason vocabulary are unchanged (K8-116 (3), the reason half of #5 is verified correct and not touched).
/// </summary>
public sealed class W6kQuarantineAuditTests(TestDatabase fx)
{
    private static object Refused(Guid opId, string path, object body) => new
    {
        opId, kind = "time_entry", method = "POST", path, body,
        occurredAt = DateTimeOffset.UtcNow.AddHours(-1).ToString("O"),
        clientTime = DateTimeOffset.UtcNow.ToString("O"),
        applyStatus = 403,
    };

    private Task<string?> LastReceivedAsync(WoQa.Ctx x, Guid deviceId, string field) => fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string?>(c,
        $"SELECT new_value ->> '{field}' FROM audit.audit_event WHERE action = 'mobile.quarantine.received' AND entity_id = @d ORDER BY seq DESC LIMIT 1",
        ("d", deviceId)));

    [Fact] // K8-119 #5: a re-upload of 3 envelopes already held inserts nothing, so its audit reads held 0 AND forbidden 0
    public async Task W6k_GivenHeld403Envelopes_WhenUploadedAgain_ThenTheReceivedAuditCountsNoForbidden()
    {
        var x = await WoQa.SetupAsync(fx, "r8-w6k-q5");
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "tec", WoQa.Roles("TEC"), null);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        var web = new R3bQa.U(u.Id, u.Web, "Mo Bile tec", u.Email);
        var wo = await R5aQa.InProgressAsync(fx, x, web, title: "W6k audit count probe");
        Guid[] ops = [Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7()];
        var batch = ops.Select(o => Refused(o, $"/api/v1/work-orders/{wo}/time", new { id = o, hours = 1.0m, note = "W6k count" })).ToArray();

        var first = await R8.QuarantineIntakeAsync(fx, s.DeviceId, s.DeviceSecret, batch);
        Assert.True(first.IsSuccessStatusCode, $"first upload accepted ({(int)first.StatusCode}: {await first.Content.ReadAsStringAsync()})");
        Assert.Equal("3", await LastReceivedAsync(x, s.DeviceId, "held"));
        Assert.Equal("3", await LastReceivedAsync(x, s.DeviceId, "forbidden")); // control: a first upload counts its 3 inserted forbidden rows

        var again = await R8.QuarantineIntakeAsync(fx, s.DeviceId, s.DeviceSecret, batch);
        Assert.True(again.IsSuccessStatusCode, $"re-upload accepted ({(int)again.StatusCode}: {await again.Content.ReadAsStringAsync()})");
        Assert.Equal("0", await LastReceivedAsync(x, s.DeviceId, "held"));
        Assert.Equal("0", await LastReceivedAsync(x, s.DeviceId, "forbidden")); // RED today: 3 (de-duplicated envelopes, not inserted rows)
    }
}
