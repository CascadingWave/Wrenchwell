using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Round A, recent items (UI Standard v2 rule 9.7; contract POST/GET /me/recents): newest first, de-duplicated, at
/// most 8; stored only when the caller can open the record now (otherwise ignored, still 204, nothing revealed); a record
/// the person can no longer open is dropped from GET; per person.
/// </summary>
public sealed class RecentsTests(TestDatabase fx)
{
    [Fact] // 9.7: newest first, de-duplicated, max 8; audited as preference.changed (field recents) without old/new values
    public async Task Recents_GivenAssetsOpened_WhenRead_ThenNewestFirstDeduplicatedAndAtMost8()
    {
        var o = await R2.OrgAsync(fx, "ux1-recents");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var assets = new List<Guid>();
        for (var i = 0; i < 10; i++) assets.Add(await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, $"Recent pump {i}", $"RCP-{i}")));
        var (me, client) = await Ux.PersonAsync(fx, o.Org, "Rae Recent", BaselineRoles.Technician);

        Assert.Empty(await Ux.RecentIdsAsync(client));
        foreach (var a in assets) await R2.AssertStatusAsync(HttpStatusCode.NoContent, await Ux.PostRecentAsync(client, "asset", a));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await Ux.PostRecentAsync(client, "asset", assets[3])); // opened again

        var expected = new[] { assets[3], assets[9], assets[8], assets[7], assets[6], assets[5], assets[4], assets[2] }.Select(x => x.ToString()).ToList();
        Assert.Equal(expected, await Ux.RecentIdsAsync(client));

        var items = (await R2.OkJsonAsync(await client.GetAsync("/api/v1/me/recents")))["items"]!.AsArray();
        Assert.All(items, i =>
        {
            Assert.Equal("asset", (string?)i!["kind"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)i["title"]));
        });
        // contract assumption: the recents title follows the quick-find asset title ("<asset number> <name>")
        Assert.Equal("RCP-3 Recent pump 3", (string?)items[0]!["title"]);

        var audit = await fx.PreferenceAuditAsync(o.Org.OrgId, me, "recents");
        Assert.Equal(11, audit.Count); // one per stored POST
        Assert.All(audit, r =>
        {
            var p = r.Split('|');
            Assert.Equal("-", p[0]);
            Assert.Equal("-", p[1]);
        });
    }

    [Fact] // 9.7: a recent item the person can no longer open is dropped from GET and from storage
           // (Developer, UX1: the asset moves outside the person's site scope; narrowing the person's role assignment ends
           // their sessions under the Run 1 rule, which would test sign-in instead of the recents drop)
    public async Task Recents_GivenAssetNoLongerInScope_WhenRead_ThenNoLongerOpenableAssetDropped()
    {
        var o = await R2.OrgAsync(fx, "ux1-recents-scope");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var here = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Kept pump", "RKS-1"));
        var there = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Dropped pump", "RKS-2"));
        var (me, client) = await Ux.PersonAsync(fx, o.Org, "Pat Onesite", BaselineRoles.Planner, [o.Org.SiteId]);

        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await Ux.PostRecentAsync(client, "asset", there));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await Ux.PostRecentAsync(client, "asset", here));
        Assert.Equal([here.ToString(), there.ToString()], await Ux.RecentIdsAsync(client));

        // the asset moves to site 2 (outside the person's scope)
        await using (var su = await fx.OpenAsync(DbRole.Super))
        {
            await Sql.ExecAsync(su, "UPDATE app.asset SET location_id = @l, row_version = row_version + 1 WHERE id = @a", ("l", s.Site2Room), ("a", there));
        }

        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await client.GetAsync($"/api/v1/assets/{there}")); // the record page is closed now

        Assert.Equal([here.ToString()], await Ux.RecentIdsAsync(client));
        var stored = (await fx.StoredPrefAsync(me, "recents"))!.Value.Value;
        Assert.DoesNotContain(there.ToString(), stored, StringComparison.OrdinalIgnoreCase); // removed from storage too
        Assert.Contains(here.ToString(), stored, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // 9.12: recents are per person: another person never sees mine (control: mine are there)
    public async Task Recents_GivenTwoPeople_WhenEachReads_ThenNeverAnothersRecents()
    {
        var o = await R2.OrgAsync(fx, "ux1-recents-two");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Private recent", "RPV-1"));
        var (_, a) = await Ux.PersonAsync(fx, o.Org, "Ann Opener", BaselineRoles.Technician);
        var (_, b) = await Ux.PersonAsync(fx, o.Org, "Bo Bystander", BaselineRoles.Technician);

        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await Ux.PostRecentAsync(a, "asset", asset));
        Assert.Equal([asset.ToString()], await Ux.RecentIdsAsync(a));
        Assert.Empty(await Ux.RecentIdsAsync(b));
        Assert.Empty(await Ux.RecentIdsAsync(admin));
    }

    [Theory] // contract: unknown kind or bad id -> 400
    [InlineData("work_order", "valid")]
    [InlineData("Asset", "valid")]
    [InlineData("", "valid")]
    [InlineData(null, "valid")]
    [InlineData("asset", "not-a-guid")]
    [InlineData("asset", "")]
    [InlineData("asset", null)]
    public async Task Recents_GivenUnknownKindOrBadId_WhenPosted_Then400(string? kind, string? id)
    {
        var o = await R2.OrgAsync(fx, "ux1-recents");
        var (me, client) = await Ux.CachedPersonAsync(fx, o.Org, "ux1-recents-bad", "Bad Poster", BaselineRoles.Technician);
        object? idValue = id == "valid" ? (object)Guid.NewGuid() : id;
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await client.PostAsync("/api/v1/me/recents", new { kind, id = idValue }));
        Assert.Null(await fx.StoredPrefAsync(me, "recents"));
    }

    [Fact] // contract: a record the caller cannot open (other site, other tenant, unknown id) is not stored; the answer is the same 204 (nothing revealed)
    public async Task Recents_GivenRecordCallerCannotOpen_WhenPosted_Then204AndNotStored()
    {
        var o = await R2.OrgAsync(fx, "ux1-recents-deny");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var here = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Open pump", "RDN-1"));
        var there = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Site2Room, "Closed pump", "RDN-2"));
        var other = await R2.OrgAsync(fx, "ux1-recents-other");
        var os = await fx.StructureAsync(other);
        var foreign = await R4Assets.CreateAssetAsync(await fx.AdminAsync(other), R4Assets.NewAsset(os.PumpClass, os.Room1, "Foreign pump", "RDN-9"));
        var (me, planner) = await Ux.PersonAsync(fx, o.Org, "Sid Sitebound", BaselineRoles.Planner, [o.Org.SiteId]);

        foreach (var id in new[] { there, foreign, Guid.NewGuid() })
        {
            await R2.AssertStatusAsync(HttpStatusCode.NoContent, await Ux.PostRecentAsync(planner, "asset", id));
        }

        Assert.Empty(await Ux.RecentIdsAsync(planner));
        var stored = await fx.StoredPrefAsync(me, "recents");
        Assert.True(stored is null || (!stored.Value.Value.Contains(there.ToString(), StringComparison.OrdinalIgnoreCase)
            && !stored.Value.Value.Contains(foreign.ToString(), StringComparison.OrdinalIgnoreCase)), "a record the caller cannot open must not be stored");

        // control: an openable record is stored
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await Ux.PostRecentAsync(planner, "asset", here));
        Assert.Equal([here.ToString()], await Ux.RecentIdsAsync(planner));
    }
}
