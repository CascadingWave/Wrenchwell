using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R7aQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7a, CO-A (PersonPreferences savepoint, AC1-AC4) and the WOM-37 saved view ("My open", F121: filters.work-orders). Assumptions
/// H4-H5 (R7aQa). The CO-A races are forced deterministically (H5): a superuser transaction holds an uncommitted row of the same key, the
/// request blocks on the unique index, the blocker commits, and the request meets the unique violation. Before CO-A the recents path
/// swallows the violation on an aborted transaction and the request fails on commit (500); after CO-A it answers 204.
/// </summary>
public sealed class SavedViewTests(TestDatabase fx)
{
    // ============================================================================ CO-A

    [Fact] // CO-A-AC1: two first saves of one key: one row, the loser gets the existing 412, never a transaction-aborted 500
    public async Task COA_AC1_GivenRacingFirstSave_WhenUniqueViolationHits_Then412AndOneRow()
    {
        var x = await SetupAsync(fx, "r7a-coa-ac1");
        var u = await R3bQa.UserAsync(fx, x, "PLN", "r7acoa1");
        var key = "filters.coa-" + Stamp();

        await using var blocker = await Blocker.OpenAsync(fx, x.Org, u.Id, key, """[{"name":"Theirs","filters":{"status":"draft"}}]""");
        var request = PutPrefAsync(u.Client, key, View("Mine", ("status", "in_progress")), null);
        Assert.True(await WaitBlockedAsync(fx), "the save waits on the unique index");
        await blocker.CommitAsync();
        var res = await request;

        var body = await BodyAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.PreconditionFailed, $"the losing first save answers 412: {(int)res.StatusCode} {body}");
        Assert.DoesNotContain("25P02", body, StringComparison.Ordinal);
        Assert.Equal(1L, await PrefRowsAsync(fx, u.Id, key));
        Assert.Equal("Theirs", (string?)(await PrefAsync(u.Client, key))?["value"]?[0]?["name"]);

        // the same person's next request works (nothing left poisoned)
        var version = (long)(await PrefAsync(u.Client, key))!["version"]!;
        Assert.Equal(HttpStatusCode.OK, (await PutPrefAsync(u.Client, key, View("Mine", ("status", "in_progress")), version)).StatusCode);
    }

    [Fact] // CO-A-AC2/AC3: a recents first write losing the race is dropped silently: 204, the request's transaction commits (proves the savepoint), one list stored
    public async Task COA_AC2_AC3_GivenRacingRecentsWrite_WhenUniqueViolationSwallowed_Then204AndOneList()
    {
        var x = await SetupAsync(fx, "r7a-coa-ac2");
        var u = await R3bQa.UserAsync(fx, x, "ADM", "r7acoa2");
        var wo = x.PlainAsset; // an asset (the registered recents kind); the race is on the person's recents row, not on the record
        var audits = await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'preference.changed' AND actor_id = @u", ("u", u.Id));

        await using var blocker = await Blocker.OpenAsync(fx, x.Org, u.Id, "recents", $$"""[{"kind":"asset","id":"{{wo}}"}]""");
        var request = u.Client.PostAsync("/api/v1/me/recents", new { kind = "asset", id = wo });
        Assert.True(await WaitBlockedAsync(fx), "the recents write waits on the unique index");
        await blocker.CommitAsync();
        var res = await request;

        Assert.True(res.StatusCode == HttpStatusCode.NoContent, $"the dropped recents write still answers 204: {(int)res.StatusCode} {await BodyAsync(res)}");
        Assert.Equal(1L, await PrefRowsAsync(fx, u.Id, "recents"));
        Assert.Equal(audits, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'preference.changed' AND actor_id = @u", ("u", u.Id)));
        // AC3: the next read returns a consistent list
        var recents = await R2.OkJsonAsync(await u.Client.GetAsync("/api/v1/me/recents"));
        Assert.Contains(recents["items"]!.AsArray(), i => (string?)i!["id"] == wo.ToString());
    }

    [Fact] // CO-A-AC4: the same key for two users and for organization B stores separate rows with no violation
    public async Task COA_AC4_GivenSameKeyForTwoUsersAndTwoOrgs_WhenSaved_ThenSeparateRows()
    {
        var x = await SetupAsync(fx, "r7a-coa-ac4");
        var b = await SetupAsync(fx, "r7a-coa-ac4-b");
        var u1 = await R3bQa.UserAsync(fx, x, "PLN", "r7a4a");
        var u2 = await R3bQa.UserAsync(fx, x, "PLN", "r7a4b");
        var u3 = await R3bQa.UserAsync(fx, b, "PLN", "r7a4c");

        foreach (var u in new[] { u1, u2, u3 })
        {
            Assert.Equal(HttpStatusCode.OK, (await PutPrefAsync(u.Client, SavedViewKey, View("My open", ("status", "in_progress")), null)).StatusCode);
            Assert.Equal(1L, await PrefRowsAsync(fx, u.Id, SavedViewKey));
        }
    }

    // ============================================================================ WOM-37-AC1 saved view (F121)

    [Fact] // WOM-37-AC1: "My open" stores filters and sort under filters.work-orders; reopening restores them; the list answers with them; the view is that user's only
    public async Task WOM37_AC1_GivenMyOpenView_WhenSavedAndReopened_ThenRestoredAndOwnOnly()
    {
        var x = await SetupAsync(fx, "r7a-view-ac1");
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "r7aview");
        var other = await R3bQa.UserAsync(fx, x, "PLN", "r7aview2");
        var tag = "VW" + Stamp();
        var (a, _) = await OrderInAsync(fx, x, "in_progress", NewWo(x, title: $"{tag} a", type: x.TypeRoutinePm));
        var (b, _) = await OrderInAsync(fx, x, "in_progress", NewWo(x, title: $"{tag} b", type: x.TypeRoutinePm));
        await SetDueAsync(fx, a, new DateOnly(2026, 11, 9));
        await SetDueAsync(fx, b, new DateOnly(2026, 11, 19));

        var saved = await PutPrefAsync(planner.Client, SavedViewKey,
            View("My open", ("status", "in_progress"), ("sort", "due"), ("dir", "desc"), ("q", tag), ("columns", "number,title,status,due")), null);
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"save view: {(int)saved.StatusCode} {await BodyAsync(saved)}");

        var view = (await PrefAsync(planner.Client, SavedViewKey))!["value"]![0]!.AsObject();
        Assert.Equal("My open", (string?)view["name"]);
        var f = view["filters"]!.AsObject();
        Assert.Equal("in_progress", (string?)f["status"]);
        Assert.Equal("due", (string?)f["sort"]);
        Assert.Equal("desc", (string?)f["dir"]);

        var ids = await IdsAsync(planner.Client, [.. f.Where(kv => kv.Key != "columns").Select(kv => (kv.Key, (object?)(string?)kv.Value))]);
        Assert.Equal(new[] { b, a }, ids);

        Assert.Null(await PrefAsync(other.Client, SavedViewKey)); // the view belongs to that user only
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'preference.changed' AND field_name = @k AND actor_id = @u",
            ("k", SavedViewKey), ("u", planner.Id)));
    }

    [Fact] // negative: 21 saved views is over the limit (20) - 422 on value, nothing stored
    public async Task WOM37_GivenTooManyViews_WhenSaved_Then422AndNothingStored()
    {
        var x = await SetupAsync(fx, "r7a-view-many");
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "r7amany");
        var many = new JsonArray([.. Enumerable.Range(1, 21).Select(i => (JsonNode)new JsonObject { ["name"] = $"View {i}", ["filters"] = new JsonObject { ["status"] = "draft" } })]);

        await FieldErrorAsync(await PutPrefAsync(planner.Client, SavedViewKey, many, null), "value", "21 views");
        Assert.Equal(0L, await PrefRowsAsync(fx, planner.Id, SavedViewKey));
    }
}
