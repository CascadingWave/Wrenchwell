using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run6;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 fix round 3 FR-R7-4 (one rule for own versus delegated grants: EffectiveAccess.SitesFor), QA qa25, live HTTP half. A person holds
/// {area}.view and {area}.export at Site A by role; Bea Approver (administrator) delegates her {area}.approve at ALL sites to that person
/// (POST /delegations, in period). The export answers Site A rows only: a delegated approve never widens export (the delegated grant counts
/// only for exactly its own key). Control: the administrator's export of the same organization has both sites' rows (the seam sees Site B).
/// Unit half: Unit/Run7/FixR4GrantsUnitTests; structural half: Structural/Run7FixR4Tests. Each test owns its organization; synthetic data.
/// </summary>
public sealed class FixR4GrantsTests(TestDatabase fx)
{
    [Theory] // FR-R7-4: assets.export (or locations.export) at Site A by role plus assets.approve (or locations.approve) delegated at all sites: the export has Site A rows only (sibling: green today, as the delegation carries only the approve key; it guards the SitesFor change)
    [InlineData("assets")]
    [InlineData("locations")]
    public async Task FR_R7_4_GivenExportAtSiteAAndApproveDelegatedEverywhere_WhenExported_ThenSiteARowsOnly(string area)
    {
        var (o, admin) = await Onb.OrgAsync(fx, $"r7fr4-4-{area[..3]}-" + Onb.Hex(6));
        var org = o.Org.OrgId;
        var hex = Onb.Hex(6).ToUpperInvariant();
        var s = await fx.StructureAsync(o, " " + Onb.Hex(4).ToUpperInvariant());
        await R3Fix.RulesAsync(fx, org, o.Admin2Id, o.Org.AdminId, "exports", ("max_rows", 50000));
        var atA = $"FA{hex}";
        var atB = $"FB{hex}";
        if (area == "assets")
        {
            await fx.AssetAsync(org, s.PumpClass, s.Room1, atA);
            await fx.AssetAsync(org, s.PumpClass, s.Site2Room, atB);
        }
        else
        {
            await fx.LocationAsync(org, o.Org.SiteId, atA);
            await fx.LocationAsync(org, s.Site2, atB);
        }

        var person = await Onb.PersonAsync(fx, o, admin, "fr4g", [o.Org.SiteId], $"{area}.view", $"{area}.export");
        var bea = await fx.Admin2Async(o);
        var today = await fx.TodayAsync(org);
        var del = await bea.PostAsync("/api/v1/delegations", new
        {
            delegatorId = (Guid?)null, delegateId = person.Id, startsOn = today, endsOn = today.AddDays(3), areas = new[] { area }, allSites = true,
            siteIds = Array.Empty<Guid>(), reason = "Annual leave (QA FR-R7-4)",
        });
        Assert.True(del.StatusCode == HttpStatusCode.Created, $"setup: the delegation is created: {(int)del.StatusCode} {await del.Content.ReadAsStringAsync()}");
        var me = await ApiClient.JsonAsync(await person.Client.GetAsync("/api/v1/auth/me"));
        var perms = (me["permissions"] as JsonArray ?? []).Select(p => (string?)p).ToList();
        Assert.True(perms.Contains($"{area}.approve"), $"setup: the delegated {area}.approve is in force for the person: [{string.Join(", ", perms)}]");

        var route = $"{Onb.ApiV1}/{area}/export.csv";
        var mine = await R3Fix.StreamedCsvAsync(person.Client, route);
        var all = await R3Fix.StreamedCsvAsync(admin, route);

        static int Rows(string text, string token) => Onb.Lines(text).Skip(1).Count(l => l.Contains(token, StringComparison.Ordinal));
        Assert.True(Rows(all.Text, atA) == 1 && Rows(all.Text, atB) == 1, $"control: the administrator's {area} export has the Site A and the Site B row:\n{all.Text}");
        Assert.True(Rows(mine.Text, atA) == 1 && Rows(mine.Text, atB) == 0,
            $"the person's {area} export has the Site A row only (the delegated {area}.approve at all sites never widens export):\n{mine.Text}");
    }
}
