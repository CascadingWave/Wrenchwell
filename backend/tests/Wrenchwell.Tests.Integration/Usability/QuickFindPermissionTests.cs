using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Round A, GET /search (quick find, UI Standard v2 rule 9.2): permissions are enforced on the server - a group is
/// present only with its permission (assets.view), site scope is exactly that of GET /assets/{id}, another tenant never
/// matches; q is 2-100 characters with % and _ matched literally; at most 8 items per group with "more", up to 25 for
/// one group. Every "not found" assertion has a control showing an entitled caller does find the record.
/// </summary>
/// <remarks>
/// contract assumption: the asset table has no separate "asset number" column; the asset number of the contract is the
/// asset tag (the record's human number), so "asset number" and "current tag" are the same search term here.
/// </remarks>
public sealed class QuickFindPermissionTests(TestDatabase fx)
{
    private static async Task<string> ShortCodeAsync(ApiClient c, Guid asset) => (string)(await R4Assets.DetailAsync(c, asset))["shortCode"]!;

    private static async Task RetagAsync(ApiClient admin, Guid asset, string newTag) =>
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{asset}/tag", new { tag = newTag, reason = "Relabelled for QA", rowVersion = await R4Assets.RowVersionAsync(admin, asset) }));

    [Fact] // 9.2 / contract: a person without assets.view gets neither the assets nor the labels group (control: an administrator gets both)
    public async Task Search_GivenPersonWithoutAssetsView_WhenSearching_ThenNoAssetsOrLabelsGroup()
    {
        var o = await R2.OrgAsync(fx, "ux1-find-perm");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Permission probe pump", "PRB-1"));
        var role = await Ux.RoleAsync(admin, "Site viewers " + Ux.Short(), "sites.view");
        var (_, viewer) = await Ux.PersonWithRoleAsync(fx, o.Org, "Vic Viewer", role);

        var groups = await Ux.SearchAsync(viewer, "probe");
        Assert.Null(Ux.Group(groups, "assets"));
        Assert.Null(Ux.Group(groups, "labels"));
        Assert.Empty(Ux.AllIds(groups));
        // asking for the group by name does not open it either
        Assert.Empty(Ux.AllIds(await Ux.SearchAsync(viewer, "probe", "assets")));
        Assert.Empty(Ux.AllIds(await Ux.SearchAsync(viewer, "PRB-1", "labels")));

        var control = await Ux.SearchAsync(admin, "probe");
        Assert.NotNull(Ux.Group(control, "assets"));
        Assert.NotNull(Ux.Group(control, "labels")); // present even with no label match (empty items)
        Assert.Single(Ux.Group(control, "assets")!["items"]!.AsArray());
    }

    [Fact] // 9.2 / contract: site scope as GET /assets/{id}: a site-1 person never gets a site-2 asset by name, asset number, current tag, short code or historical tag
    public async Task Search_GivenSiteScopedPerson_WhenSearchingOtherSitesAsset_ThenNothingReturnedButOwnSiteFound()
    {
        var o = await R2.OrgAsync(fx, "ux1-find-scope");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var here = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Scopetest booster alpha", "SCP1-PUMP"));
        var there = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Site2Room, "Scopetest yard bravo", "SCP2-OLD"));
        await RetagAsync(admin, there, "SCP2-NEW"); // SCP2-OLD becomes a historical tag
        var thereCode = await ShortCodeAsync(admin, there);
        var hereCode = await ShortCodeAsync(admin, here);
        var (_, planner) = await Ux.PersonAsync(fx, o.Org, "Pia Planner", BaselineRoles.Planner, [o.Org.SiteId]);

        // the record page itself is closed to the planner (the scope the search must copy)
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await planner.GetAsync($"/api/v1/assets/{there}"));

        foreach (var term in new[] { "Scopetest yard bravo", "yard bravo", "SCP2-NEW", thereCode, "SCP2-OLD" })
        {
            var mine = await Ux.SearchAsync(planner, term);
            Assert.DoesNotContain(there.ToString(), Ux.AllIds(mine));
            Assert.DoesNotContain(mine.SelectMany(g => g!["items"]!.AsArray()), i => ((string?)i!["title"] ?? string.Empty).Contains(thereCode, StringComparison.OrdinalIgnoreCase)
                || ((string?)i["meta"] ?? string.Empty).Contains("SCP2", StringComparison.OrdinalIgnoreCase));
            foreach (var g in new[] { "assets", "labels" })
            {
                Assert.DoesNotContain(there.ToString(), Ux.AllIds(await Ux.SearchAsync(planner, term, g)));
            }

            // control: the administrator (all sites) finds it by the same term
            Assert.Contains(there.ToString(), Ux.AllIds(await Ux.SearchAsync(admin, term)));
        }

        // the planner's own site asset is found by name, tag and short code
        Assert.Contains(here.ToString(), Ux.Group(await Ux.SearchAsync(planner, "booster alpha"), "assets")!["items"]!.AsArray().Select(i => (string)i!["id"]!));
        Assert.Contains(here.ToString(), Ux.AllIds(await Ux.SearchAsync(planner, "SCP1-PUMP")));
        var labels = Ux.Group(await Ux.SearchAsync(planner, hereCode), "labels")!["items"]!.AsArray();
        var label = labels.Single(i => (string)i!["id"]! == here.ToString())!;
        Assert.Equal("label", (string?)label["kind"]);
        Assert.Equal(hereCode, (string?)label["title"], ignoreCase: true);
        Assert.Equal("Asset SCP1-PUMP", (string?)label["meta"]);

        // assets group item shape: title "<asset number> <name>", meta = location path
        var asset = Ux.Group(await Ux.SearchAsync(planner, "booster alpha"), "assets")!["items"]!.AsArray().Single(i => (string)i!["id"]! == here.ToString())!;
        Assert.Equal("asset", (string?)asset["kind"]);
        Assert.Equal("SCP1-PUMP Scopetest booster alpha", (string?)asset["title"]);
        Assert.EndsWith("Room 1", (string?)asset["meta"]);
    }

    [Fact] // contract: another tenant never matches (Bravo's administrator searching Alpha-side names and codes); control: the owning tenant finds it
    public async Task Search_GivenOtherTenantsAsset_WhenSearchingByNameAndCode_ThenNeverReturned()
    {
        var o = await R2.OrgAsync(fx, "ux1-find-tenant");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Tenantprobe chiller", "TNP-77"));
        var code = await ShortCodeAsync(admin, asset);
        var bravo = await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.AdminEmail);

        foreach (var term in new[] { "Tenantprobe", "TNP-77", code })
        {
            Assert.DoesNotContain(asset.ToString(), Ux.AllIds(await Ux.SearchAsync(bravo, term)));
            Assert.DoesNotContain(asset.ToString(), Ux.AllIds(await Ux.SearchAsync(bravo, term, "assets")));
            Assert.DoesNotContain(asset.ToString(), Ux.AllIds(await Ux.SearchAsync(bravo, term, "labels")));
            Assert.Contains(asset.ToString(), Ux.AllIds(await Ux.SearchAsync(admin, term)));
        }
    }

    [Theory] // contract: q trimmed, length 2-100 else 400 (problem+json)
    [InlineData("")]
    [InlineData("a")]
    [InlineData("  a  ")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("x101")]
    public async Task Search_GivenQueryOutsideLength_WhenSearching_Then400(string? q)
    {
        var o = await R2.OrgAsync(fx, "ux1-find-q");
        var admin = await fx.AdminAsync(o);
        var path = q switch
        {
            null => "/api/v1/search",
            "x101" => "/api/v1/search?q=" + new string('x', 101),
            _ => "/api/v1/search?q=" + Uri.EscapeDataString(q),
        };
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await admin.GetAsync(path));
    }

    [Fact] // boundary control: 2 and 100 characters (after trimming) are accepted
    public async Task Search_GivenQueryAtLengthLimits_WhenSearching_Then200()
    {
        var o = await R2.OrgAsync(fx, "ux1-find-q");
        var admin = await fx.AdminAsync(o);
        await R2.OkJsonAsync(await Ux.SearchRawAsync(admin, "ab"));
        await R2.OkJsonAsync(await Ux.SearchRawAsync(admin, "  ab  "));
        await R2.OkJsonAsync(await Ux.SearchRawAsync(admin, new string('y', 100)));
    }

    [Fact] // contract: %, _ and \ in q are matched literally, never as wildcards (control: a name that really contains them is found)
    public async Task Search_GivenWildcardCharacters_WhenSearching_ThenMatchedLiterally()
    {
        var o = await R2.OrgAsync(fx, "ux1-find-like");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        for (var i = 0; i < 3; i++) await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, $"Plain valve {i}", $"PLV-{i}"));
        var pct = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Mixer 50% duty", "MIX-50"));

        foreach (var q in new[] { "%%", "__", "%_", "\\%", "_%_" })
        {
            var all = Ux.AllIds(await Ux.SearchAsync(admin, q)).ToList();
            Assert.True(all.Count == 0, $"q '{q}' must match literally and return nothing, got {all.Count}");
        }

        var literal = Ux.AllIds(await Ux.SearchAsync(admin, "0% d")).ToList();
        Assert.Equal([pct.ToString()], literal.Distinct());
        Assert.Empty(Ux.AllIds(await Ux.SearchAsync(admin, "50_duty")));
    }

    [Fact] // contract: at most 8 items per group with more=true when more matched; group=assets returns only that group, up to 25
    public async Task Search_GivenManyMatches_WhenSearching_ThenCappedAt8WithMoreAndSingleGroupUpTo25()
    {
        var o = await R2.OrgAsync(fx, "ux1-find-cap");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        for (var i = 0; i < 27; i++) await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, $"Capfill unit {i:D2}", $"CAP-{i:D2}"));
        for (var i = 0; i < 2; i++) await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, $"Fewfill unit {i}", $"FEW-{i}"));

        var groups = await Ux.SearchAsync(admin, "Capfill");
        var assets = Ux.Group(groups, "assets")!;
        Assert.Equal(8, assets["items"]!.AsArray().Count);
        Assert.True((bool)assets["more"]!);

        var labelGroups = await Ux.SearchAsync(admin, "CAP-");
        var labels = Ux.Group(labelGroups, "labels")!;
        Assert.Equal(8, labels["items"]!.AsArray().Count);
        Assert.True((bool)labels["more"]!);

        var few = Ux.Group(await Ux.SearchAsync(admin, "Fewfill"), "assets")!;
        Assert.Equal(2, few["items"]!.AsArray().Count);
        Assert.False((bool)few["more"]!);

        var only = await Ux.SearchAsync(admin, "Capfill", "assets");
        var single = Assert.Single(only)!;
        Assert.Equal("assets", (string?)single["key"]);
        Assert.Equal(25, single["items"]!.AsArray().Count);
        Assert.True((bool)single["more"]!);

        var onlyLabels = Assert.Single(await Ux.SearchAsync(admin, "CAP-", "labels"))!;
        Assert.Equal("labels", (string?)onlyLabels["key"]);
        Assert.Equal(25, onlyLabels["items"]!.AsArray().Count);

        // registry order: assets before labels
        Assert.Equal(["assets", "labels"], groups.Select(g => (string)g!["key"]!).ToArray());
    }

    [Fact] // contract "No search text in logs (length only)": the query string never appears in the API's log output
    public async Task Search_GivenQuery_WhenLogged_ThenSearchTextAbsent()
    {
        var o = await R2.OrgAsync(fx, "ux1-find-log");
        var (_, _, client) = await R6.PersonAsync(fx, o, "Lou Logger", BaselineRoles.Administrator);
        const string q = "QALogProbeTerm9912";
        await R2.OkJsonAsync(await Ux.SearchRawAsync(client, q));
        Assert.DoesNotContain(R6.Logs.Lines, l => l.Contains(q, StringComparison.OrdinalIgnoreCase));
    }
}
