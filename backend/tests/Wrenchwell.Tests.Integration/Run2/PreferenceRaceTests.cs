using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Usability;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round A, UX1 follow-ups on the per-person preferences store (app.person_preference, one row per person and
/// key, unique (org_id, user_id, pref_key)).
/// UX1-L1: two first saves of the same key racing (no row yet) never answer 5xx or 409: one 200, the other 200 or 412,
/// and exactly one row. The same for two first "store recent" calls. A stale version is still 412.
/// UX1-L4: GET /me/recents drops a record the person can no longer open from storage too; two such reads in parallel
/// both answer 200 with the filtered list (neither 412), and the stored list no longer holds the dropped id.
/// Each race is repeated (fresh keys, or the stored list re-seeded) to make the overlap likely; the requests are released
/// together from separate client copies of the same session.
/// </summary>
public sealed class PreferenceRaceTests(TestDatabase fx)
{
    private const int Rounds = 5;

    private static async Task<(HttpStatusCode Status, string Body)[]> TogetherAsync(params Func<Task<HttpResponseMessage>>[] calls)
    {
        using var start = new ManualResetEventSlim(false);
        var tasks = calls.Select(call => Task.Run(async () =>
        {
            start.Wait();
            using var res = await call();
            return (res.StatusCode, await res.Content.ReadAsStringAsync());
        })).ToArray();
        start.Set();
        return await Task.WhenAll(tasks);
    }

    private Task<long> RowsAsync(Guid user, string key) => SuperCount(fx, "SELECT count(*) FROM app.person_preference WHERE user_id = @u AND pref_key = @k", ("u", user), ("k", key));

    private static async Task<long> SuperCount(TestDatabase fx, string sql, params (string Name, object? Value)[] p)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(c, sql, p);
    }

    private static string Filters(string name) => $$$"""[{"name":"{{{name}}}","filters":{"status":"open"}}]""";

    [Fact] // UX1-L1 AC1: two first saves of one key in parallel: neither 5xx nor 409; one 200, the other 200 or 412; exactly one row (5 rounds, fresh keys)
    public async Task UXL1_AC1_GivenNoStoredPreference_WhenTwoFirstSavesRace_ThenNo5xxNo409AndExactlyOneRow()
    {
        var o = await R2.OrgAsync(fx, "r2-l1-race");
        var (me, client) = await Ux.PersonAsync(fx, o.Org, "Rae Racer", BaselineRoles.Technician);
        for (var round = 1; round <= Rounds; round++)
        {
            var key = $"filters.race-{round}-{Ux.Short()}";
            var c1 = client.Clone(fx.Api);
            var c2 = client.Clone(fx.Api);
            var results = await TogetherAsync(
                () => Ux.PutPrefRawAsync(c1, key, Filters("First"), null),
                () => Ux.PutPrefRawAsync(c2, key, Filters("Second"), null));
            var codes = results.Select(r => (int)r.Status).ToArray();
            var shown = $"round {round}: " + string.Join(", ", results.Select(r => $"{(int)r.Status} {r.Body}"));
            Assert.True(codes.All(c => c < 500), "no 5xx: " + shown);
            Assert.True(codes.All(c => c != 409), "no 409: " + shown);
            Assert.True(codes.All(c => c is 200 or 412), "each answer is 200 or 412: " + shown);
            Assert.Contains(200, codes);
            Assert.Equal(1L, await RowsAsync(me, key));
            // the stored value is one of the two lists, whole
            var stored = (await fx.StoredPrefAsync(me, key))!.Value.Value;
            Assert.True(stored.Contains("First", StringComparison.Ordinal) ^ stored.Contains("Second", StringComparison.Ordinal), $"round {round}: one whole value is stored: {stored}");
        }
    }

    [Fact] // UX1-L1 AC2: two first "store recent" calls in parallel (no recents row yet): both 2xx, one row with a valid list (5 rounds, fresh people)
    public async Task UXL1_AC2_GivenNoRecentsRow_WhenTwoFirstStoreRecentRace_ThenBoth2xxAndOneValidRow()
    {
        var o = await R2.OrgAsync(fx, "r2-l1-recent");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var a1 = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Race pump A", "RRA-" + Ux.Short()));
        var a2 = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Race pump B", "RRB-" + Ux.Short()));
        for (var round = 1; round <= Rounds; round++)
        {
            var (me, client) = await Ux.PersonAsync(fx, o.Org, $"Rex Recent {round}", BaselineRoles.Technician);
            Assert.Equal(0L, await RowsAsync(me, "recents"));
            var c1 = client.Clone(fx.Api);
            var c2 = client.Clone(fx.Api);
            var results = await TogetherAsync(() => Ux.PostRecentAsync(c1, "asset", a1), () => Ux.PostRecentAsync(c2, "asset", a2));
            var shown = $"round {round}: " + string.Join(", ", results.Select(r => $"{(int)r.Status} {r.Body}"));
            Assert.True(results.All(r => (int)r.Status is >= 200 and < 300), "both succeed: " + shown);
            Assert.Equal(1L, await RowsAsync(me, "recents"));
            var stored = JsonNode.Parse((await fx.StoredPrefAsync(me, "recents"))!.Value.Value)!.AsArray();
            Assert.InRange(stored.Count, 1, 2);
            Assert.All(stored, i =>
            {
                Assert.Equal("asset", (string?)i!["kind"]);
                Assert.True(Guid.TryParse((string?)i["id"], out var id) && (id == a1 || id == a2), $"round {round}: a stored id is one of the two assets");
            });
            Assert.Equal(stored.Count, stored.Select(i => (string?)i!["id"]).Distinct().Count());
        }
    }

    [Fact] // UX1-L1 AC3: an existing preference saved with a stale version is still 412 (unchanged)
    public async Task UXL1_AC3_GivenExistingPreference_WhenSavedWithStaleVersion_Then412()
    {
        var o = await R2.OrgAsync(fx, "r2-l1-stale");
        var (me, client) = await Ux.PersonAsync(fx, o.Org, "Sto Stale", BaselineRoles.Technician);
        var v1 = await Ux.SetPrefAsync(client, "view.theme", "\"dark\"");
        var v2 = await Ux.SetPrefAsync(client, "view.theme", "\"light\"", v1);
        Assert.NotEqual(v1, v2);
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await Ux.PutPrefRawAsync(client, "view.theme", "\"device\"", v1));
        Assert.Contains("light", (await fx.StoredPrefAsync(me, "view.theme"))!.Value.Value, StringComparison.Ordinal);
    }

    [Fact] // UX1-L4 AC1/AC3: recents holding a record no longer openable; two GETs in parallel both 200 with the filtered list (neither 412); afterwards storage no longer holds the dropped id (5 rounds)
    public async Task UXL4_AC1_AC3_GivenRecentNoLongerOpenable_WhenTwoReadsRace_ThenBoth200FilteredAndDroppedFromStorage()
    {
        var o = await R2.OrgAsync(fx, "r2-l4-recents");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var here = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Kept race pump", "RKR-" + Ux.Short()));
        var there = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Dropped race pump", "RDR-" + Ux.Short()));
        var (me, client) = await Ux.PersonAsync(fx, o.Org, "Pat Onesite", BaselineRoles.Planner, [o.Org.SiteId]);
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await Ux.PostRecentAsync(client, "asset", there));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await Ux.PostRecentAsync(client, "asset", here));
        Assert.Equal([here.ToString(), there.ToString()], await Ux.RecentIdsAsync(client));

        // the asset moves to site 2 (outside the person's scope), as in Usability/RecentsTests
        await using (var su = await fx.OpenAsync(DbRole.Super))
        {
            await Sql.ExecAsync(su, "UPDATE app.asset SET location_id = @l, row_version = row_version + 1 WHERE id = @a", ("l", s.Site2Room), ("a", there));
        }

        var both = $$"""[{"kind":"asset","id":"{{here}}"},{"kind":"asset","id":"{{there}}"}]""";
        for (var round = 1; round <= Rounds; round++)
        {
            // the stored list holds the no-longer-openable id again (as it did before the first read dropped it)
            await using (var su = await fx.OpenAsync(DbRole.Super))
            {
                await Sql.ExecAsync(su, "UPDATE app.person_preference SET value = @v::jsonb, row_version = row_version + 1 WHERE user_id = @u AND pref_key = 'recents'", ("v", both), ("u", me));
            }

            Assert.Contains(there.ToString(), (await fx.StoredPrefAsync(me, "recents"))!.Value.Value, StringComparison.OrdinalIgnoreCase);
            var c1 = client.Clone(fx.Api);
            var c2 = client.Clone(fx.Api);
            var results = await TogetherAsync(() => c1.GetAsync("/api/v1/me/recents"), () => c2.GetAsync("/api/v1/me/recents"));
            var shown = $"round {round}: " + string.Join(", ", results.Select(r => $"{(int)r.Status} {r.Body}"));
            Assert.True(results.All(r => r.Status == HttpStatusCode.OK), "both reads answer 200 (neither 412): " + shown);
            foreach (var r in results)
            {
                var ids = JsonNode.Parse(r.Body)!["items"]!.AsArray().Select(i => (string)i!["id"]!).ToList();
                Assert.Equal([here.ToString()], ids);
            }

            // AC3: one more read; the stored list no longer holds the dropped id
            Assert.Equal([here.ToString()], await Ux.RecentIdsAsync(client));
            var stored = (await fx.StoredPrefAsync(me, "recents"))!.Value.Value;
            Assert.DoesNotContain(there.ToString(), stored, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(here.ToString(), stored, StringComparison.OrdinalIgnoreCase);
        }
    }
}
