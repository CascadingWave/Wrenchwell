using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Round A, Undo for "Mark all read" (UI Standard v2 rules 9.8 and 9.10): POST /notifications/read-all returns the
/// ids it marked; POST /notifications/unread with those ids restores exactly that unread set; only the caller's own
/// notifications are changed (another person's ids are ignored and counted 0).
/// </summary>
public sealed class NotificationsUndoTests(TestDatabase fx)
{
    private async Task<Guid> NotifyAsync(SeededOrg org, Guid user, string marker) =>
        (await fx.NotifyAsync(org.OrgId, NotificationTypes.TransferRequested, [user], new() { ["asset"] = marker, ["from"] = "A", ["to"] = "B" })).Recipients[0].NotificationId;

    private static async Task<int> UnreadAsync(ApiClient c) => (int)(await R2.OkJsonAsync(await c.GetAsync("/api/v1/notifications/unread-count")))["unread"]!;

    private static async Task<bool> IsReadAsync(ApiClient c, Guid id) => (await R2.OkJsonAsync(await c.GetAsync($"/api/v1/notifications/{id}")))["readAt"] is not null;

    private static List<string> Ids(JsonObject body) => [.. body["ids"]!.AsArray().Select(x => (string)x!).Order()];

    [Fact] // 9.10: read-all returns marked and the ids it marked; unread with those ids restores exactly the same unread set
    public async Task MarkAllRead_GivenUnreadNotifications_WhenUndone_ThenExactlyTheSameSetIsUnreadAgain()
    {
        var o = await R2.OrgAsync(fx, "ux1-undo");
        var (me, client) = await Ux.PersonAsync(fx, o.Org, "Una Undo", BaselineRoles.Technician);
        var n1 = await NotifyAsync(o.Org, me, "UNDO-1");
        var n2 = await NotifyAsync(o.Org, me, "UNDO-2");
        var n3 = await NotifyAsync(o.Org, me, "UNDO-3");
        await R2.OkJsonAsync(await client.PostAsync($"/api/v1/notifications/{n1}/read", null)); // already read before Mark all read
        Assert.Equal(2, await UnreadAsync(client));

        var marked = await R2.OkJsonAsync(await client.PostAsync("/api/v1/notifications/read-all", null));
        Assert.Equal(2, (int)marked["marked"]!);
        Assert.Equal(new[] { n2, n3 }.Select(x => x.ToString()).Order().ToList(), Ids(marked));
        Assert.Equal(0, await UnreadAsync(client));

        var restored = await R2.OkJsonAsync(await client.PostAsync("/api/v1/notifications/unread", new { ids = marked["ids"]!.AsArray().Select(x => Guid.Parse((string)x!)).ToArray() }));
        Assert.Equal(2, (int)restored["restored"]!);
        Assert.Equal(2, await UnreadAsync(client)); // back to before
        Assert.True(await IsReadAsync(client, n1)); // the one read earlier stays read: Undo restores exactly the marked set
        Assert.False(await IsReadAsync(client, n2));
        Assert.False(await IsReadAsync(client, n3));

        // a second read-all with nothing new marks the same two again (the Undo is repeatable)
        var again = await R2.OkJsonAsync(await client.PostAsync("/api/v1/notifications/read-all", null));
        Assert.Equal(2, (int)again["marked"]!);
        var nothing = await R2.OkJsonAsync(await client.PostAsync("/api/v1/notifications/read-all", null));
        Assert.Equal(0, (int)nothing["marked"]!);
        Assert.Empty(nothing["ids"]!.AsArray());
    }

    [Fact] // 9.10 / contract: ids of another person's notifications are ignored (restored 0) and their state is unchanged
    public async Task Unread_GivenAnotherPersonsNotificationIds_WhenPosted_ThenNothingChangedAndRestoredZero()
    {
        var o = await R2.OrgAsync(fx, "ux1-undo-other");
        var (me, mine) = await Ux.PersonAsync(fx, o.Org, "Mo Mine", BaselineRoles.Technician);
        var (them, theirs) = await Ux.PersonAsync(fx, o.Org, "Tia Theirs", BaselineRoles.Technician);
        var m1 = await NotifyAsync(o.Org, them, "OTHER-1");
        var m2 = await NotifyAsync(o.Org, them, "OTHER-2");
        var own = await NotifyAsync(o.Org, me, "OWN-1");
        await R2.OkJsonAsync(await theirs.PostAsync("/api/v1/notifications/read-all", null));
        await R2.OkJsonAsync(await mine.PostAsync("/api/v1/notifications/read-all", null));
        Assert.Equal(0, await UnreadAsync(theirs));

        var foreign = await R2.OkJsonAsync(await mine.PostAsync("/api/v1/notifications/unread", new { ids = new[] { m1, m2 } }));
        Assert.Equal(0, (int)foreign["restored"]!);
        Assert.Equal(0, await UnreadAsync(theirs));
        Assert.True(await IsReadAsync(theirs, m1));
        Assert.True(await IsReadAsync(theirs, m2));

        // mixed: only the caller's own id is restored
        var mixed = await R2.OkJsonAsync(await mine.PostAsync("/api/v1/notifications/unread", new { ids = new[] { m1, own, Guid.NewGuid() } }));
        Assert.Equal(1, (int)mixed["restored"]!);
        Assert.Equal(1, await UnreadAsync(mine));
        Assert.Equal(0, await UnreadAsync(theirs));
        Assert.True(await IsReadAsync(theirs, m1));
    }

    [Fact] // floor: a malformed id in the body -> 400, nothing changed
    public async Task Unread_GivenMalformedIds_WhenPosted_Then400()
    {
        var o = await R2.OrgAsync(fx, "ux1-undo");
        var (me, client) = await Ux.PersonAsync(fx, o.Org, "Mal Formed", BaselineRoles.Technician);
        var n = await NotifyAsync(o.Org, me, "MAL-1");
        await R2.OkJsonAsync(await client.PostAsync("/api/v1/notifications/read-all", null));
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await client.PostAsync("/api/v1/notifications/unread", new { ids = new[] { "not-a-guid" } }));
        Assert.True(await IsReadAsync(client, n));
    }
}
