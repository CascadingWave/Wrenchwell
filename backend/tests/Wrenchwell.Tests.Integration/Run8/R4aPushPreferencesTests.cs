using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a, push in the person's notification preferences (WOM-33-R8 AC1, AC2; ruling R8-46; K8-44). RED FIRST.
/// Contract (REUSE+ of the existing preferences route, PushAndVersion spec section 4 / scr-mob-push-prefs):
///   GET /api/v1/notifications/preferences - every type row gains a boolean "push"; pushNote is the 1a statement
///     "Push notifications are not available in this version." ONLY while the organization has push disabled.
///   PUT /api/v1/notifications/preferences - each types[] entry may carry "push" (PreferenceInput gains Push).
/// Defaults for a new person (R8-46): push ON for work_order_assigned and work_order_emergency, OFF for
/// work_order_status_changed and work_order_overdue. An emergency type cannot be opted out of push.
/// NOTE (conflict, surfaced, not edited): Notifications/NotificationServiceTests.PLT27_AC6_PLT28_AC6 asserts the row keys
/// exactly, Channels.All == [email, in_app] and a 'push' outbox insert raising 23514; Structural Run3RoundR3bTests (seed
/// channels of the WOM-33 types contain no "push") - both contradict WOM-33-R8 and need the Developer's register-entered
/// amendment (Run 6 K293 precedent).
/// </summary>
public sealed class R4aPushPreferencesTests(TestDatabase fx)
{
    private static JsonObject Row(JsonObject prefs, string type) =>
        ((JsonArray)prefs["types"]!).Select(t => (JsonObject)t!).Single(t => (string?)t["typeCode"] == type);

    [Fact] // R8-46 defaults + WOM-33-R8: push is a channel in preferences; a new person: assignment and emergency ON, status change and overdue OFF
    public async Task WOM33R8_GivenNewPerson_WhenPreferencesRead_ThenPushDefaultsPerRuling()
    {
        var o = await R2.OrgAsync(fx, "r8-pref-def");
        await R8Push.EnablePushAsync(fx, o);
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "pp1");
        var prefs = await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences"));

        Assert.True((bool?)Row(prefs, "work_order_assigned")["push"] == true, "assignment push ON by default");
        Assert.True((bool?)Row(prefs, "work_order_emergency")["push"] == true, "emergency push ON by default");
        Assert.True((bool?)Row(prefs, "work_order_status_changed")["push"] == false, "status change push OFF by default");
        Assert.True((bool?)Row(prefs, "work_order_overdue")["push"] == false, "overdue push OFF by default");
        Assert.DoesNotContain("sms", prefs.ToJsonString(), StringComparison.OrdinalIgnoreCase); // WOM-33-R8-AC3
    }

    [Fact] // WOM-33-R8-AC2: the person turns push off for assignment -> the next assignment creates only the in-app notice; emergency push cannot be opted out
    public async Task WOM33R8_AC2_GivenPushOffForAssignment_WhenAssigned_ThenOnlyInAppAndEmergencyStaysOn()
    {
        var o = await R2.OrgAsync(fx, "r8-pref-off");
        await R8Push.EnablePushAsync(fx, o);
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "pp2");
        var prefs = await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences"));
        var saved = await R2.OkJsonAsync(await u.Web.PutAsync("/api/v1/notifications/preferences", new
        {
            types = new[]
            {
                new { typeCode = "work_order_assigned", inApp = true, email = false, push = false },
                new { typeCode = "work_order_emergency", inApp = true, email = true, push = false },
            },
            quietStart = (string?)null, quietEnd = (string?)null, quietDays = Array.Empty<int>(), digest = "none", version = (int)prefs["version"]!,
        }));
        Assert.True((bool?)Row(saved, "work_order_assigned")["push"] == false, "assignment push saved OFF");
        Assert.True((bool?)Row(saved, "work_order_emergency")["push"] == true, "emergency push cannot be switched off");

        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, "work_order_assigned", u.Id);
        Assert.Empty(await R8Push.PushRowsAsync(fx, o.Org.OrgId, n));
        Assert.Equal(1L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.notification WHERE id = @n AND read_at IS NULL", ("n", n))));
        var e = await R8Push.NotifyAsync(fx, o.Org.OrgId, "work_order_emergency", u.Id);
        Assert.Single(await R8Push.PushRowsAsync(fx, o.Org.OrgId, e));
    }

    [Fact] // PushAndVersion section 8 + InboxService.PushNote: the "not available" note goes away once the organization enables push; stays while disabled
    public async Task WOM33R8_GivenPushEnabled_WhenPreferencesRead_ThenNotAvailableNoteGone()
    {
        var off = await R2.OrgAsync(fx, "r8-pref-note-off");
        var offUser = await R8.EnrolledUserAsync(fx, off.Org.OrgId, off.Org.Code, "pn0");
        var offPrefs = await R2.OkJsonAsync(await offUser.Web.GetAsync("/api/v1/notifications/preferences"));
        Assert.Equal(R8Push.PushNoteUnavailable, (string?)offPrefs["pushNote"]); // control: disabled organization keeps the statement

        var on = await R2.OrgAsync(fx, "r8-pref-note-on");
        await R8Push.EnablePushAsync(fx, on);
        var u = await R8.EnrolledUserAsync(fx, on.Org.OrgId, on.Org.Code, "pn1");
        var prefs = await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences"));
        Assert.NotEqual(R8Push.PushNoteUnavailable, (string?)prefs["pushNote"]);
        Assert.True(Row(prefs, "work_order_assigned").ContainsKey("push"), "the push toggle is offered once enabled");
    }

    [Fact] // negative: a push value of the wrong type is refused; the preference route still needs a session
    public async Task WOM33R8_GivenMalformedPush_WhenSaved_ThenRefusedAndUnauthenticated401()
    {
        var o = await R2.OrgAsync(fx, "r8-pref-bad");
        await R8Push.EnablePushAsync(fx, o);
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "pp3");
        var prefs = await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences"));
        var bad = await u.Web.PutAsync("/api/v1/notifications/preferences", new
        {
            types = new object[] { new { typeCode = "work_order_assigned", inApp = true, email = true, push = "yes please" } },
            quietStart = (string?)null, quietEnd = (string?)null, digest = "none", version = (int)prefs["version"]!,
        });
        Assert.True(bad.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, $"malformed push refused ({(int)bad.StatusCode})");
        Assert.True((bool?)Row(await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences")), "work_order_assigned")["push"] == true,
            "nothing was saved (default ON kept)");
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync("/api/v1/notifications/preferences")).StatusCode);
    }
}
