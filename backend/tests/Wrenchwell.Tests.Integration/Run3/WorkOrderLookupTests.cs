using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1b contract section 9 (frontend builder finding; supports MOB-02-AC4 typed asset code entry):
/// GET /work-orders/lookups (work_orders.view) -> { types [{valueId, code, label, closeoutLevel}], priorities [{valueId, code,
/// label, rank, emergency}], holdReasons, cancelReasons, declineReasons [{valueId, code, label}], sites [{id, name}], locations
/// [{id, siteId, name, path}] } limited to active values and the caller's sites;
/// GET /work-orders/asset-search?q=&amp;locationId= (work_orders.create) -> [{id, name, tag, shortCode, safetyCritical}] within the
/// caller's sites. A Technician (no configuration.view, no assets.view) gets the add-form data from these.
/// Assumptions encoded: q matches name, tag or short code (case-insensitive, contains); locationId narrows to assets at that
/// location; a caller without work_orders.view / create (Operator) gets 403; no session 401.
/// </summary>
public sealed class WorkOrderLookupTests(TestDatabase fx)
{
    private const string Lookups = Base + "/lookups";
    private const string AssetSearch = Base + "/asset-search";

    private static string[] Ids(JsonNode? arr, string key = "valueId") => [.. arr!.AsArray().Select(n => (string)n![key]!)];

    [Fact] // contract 9: a site-1 Technician without configuration.view and assets.view gets the add-form data (types, priorities, reasons, own site and its locations)
    public async Task Lookups_GivenSiteScopedTechnician_WhenReading_ThenAddFormDataWithinOwnSites()
    {
        var x = await SetupAsync(fx, "r3b-lk-tec");
        var tec = await fx.WoUserAsync(x.O, BaselineRoles.Technician, "lktec", x.O.Org.SiteId);
        // control: the technician does not hold the generic list permissions the add form used before
        Assert.Equal(HttpStatusCode.Forbidden, (await tec.Client.GetAsync("/api/v1/config/lists")).StatusCode);

        var l = await OkAsync(await tec.Client.GetAsync(Lookups), "lookups");

        Assert.Contains(x.TypeCorrective.ToString(), Ids(l["types"]));
        Assert.Contains(l["types"]!.AsArray(), t => (string?)t!["code"] == "corrective" && (string?)t["closeoutLevel"] == "breakdown" && !string.IsNullOrWhiteSpace((string?)t["label"]));
        Assert.Equal(new[] { x.PrioEmergency, x.PrioUrgent, x.PrioRoutine, x.PrioLow }.Select(g => g.ToString()).Order(), Ids(l["priorities"]).Order());
        Assert.Contains(l["priorities"]!.AsArray(), p => (string?)p!["code"] == "emergency" && (bool)p["emergency"]! && (int)p["rank"]! == 1);
        Assert.Contains(l["holdReasons"]!.AsArray(), r => (string?)r!["code"] == "parts");
        Assert.Contains(l["cancelReasons"]!.AsArray(), r => (string?)r!["code"] == "duplicate");
        Assert.NotEmpty(l["declineReasons"]!.AsArray());

        var sites = Ids(l["sites"], "id");
        Assert.Contains(x.O.Org.SiteId.ToString(), sites);
        Assert.DoesNotContain(x.S.Site2.ToString(), sites); // out of the technician's sites
        var locations = l["locations"]!.AsArray().Select(n => n!.AsObject()).ToList();
        Assert.Contains(locations, n => (string?)n["id"] == x.S.Room1.ToString() && (string?)n["siteId"] == x.O.Org.SiteId.ToString() && !string.IsNullOrWhiteSpace((string?)n["path"]));
        Assert.DoesNotContain(locations, n => (string?)n["id"] == x.S.Site2Room.ToString());
        Assert.All(locations, n => Assert.Equal(x.O.Org.SiteId.ToString(), (string?)n["siteId"]));
    }

    [Fact] // contract 9: the technician finds an asset of its site by typed code (MOB-02-AC4), not one at another site
    public async Task AssetSearch_GivenSiteScopedTechnician_WhenSearchingByCode_ThenOwnSiteAssetOnly()
    {
        var x = await SetupAsync(fx, "r3b-lk-tec");
        var tec = await fx.WoUserAsync(x.O, BaselineRoles.Technician, "lkastec", x.O.Org.SiteId);
        // (the baseline Technician holds assets.view, so no control on /assets here; the search is still scoped to the caller's sites)
        var detail = await R4Assets.DetailAsync(x.Admin, x.SafetyAsset);
        var site2 = await R4Assets.DetailAsync(x.Admin, x.Site2Asset);

        var found = await OkArrayAsync(await tec.Client.GetAsync($"{AssetSearch}?q={Uri.EscapeDataString((string)detail["shortCode"]!)}"), "search by short code");
        var hit = found.Select(n => n!.AsObject()).Single(a => (string?)a["id"] == x.SafetyAsset.ToString());
        Assert.Equal("Boiler feed pump", (string?)hit["name"]);
        Assert.True((bool)hit["safetyCritical"]!);
        Assert.Equal((string?)detail["tag"], (string?)hit["tag"]);

        var byTag = await OkArrayAsync(await tec.Client.GetAsync($"{AssetSearch}?q={Uri.EscapeDataString((string)site2["tag"]!)}"), "search other site");
        Assert.DoesNotContain(byTag, a => (string?)a!["id"] == x.Site2Asset.ToString());

        var atRoom = await OkArrayAsync(await tec.Client.GetAsync($"{AssetSearch}?q=pump&locationId={x.S.Room1}"), "search at location");
        Assert.Contains(atRoom, a => (string?)a!["id"] == x.PlainAsset.ToString());
        Assert.DoesNotContain(atRoom, a => (string?)a!["id"] == x.Site2Asset.ToString());
    }

    [Fact] // contract 9: organization B's values, sites, locations and assets never appear in A's lookups or search
    public async Task Lookups_GivenTwoOrganizations_WhenOrgAReads_ThenNoOrgBValues()
    {
        var a = await SetupAsync(fx, "r3b-lk-isoa");
        var b = await SetupAsync(fx, "r3b-lk-isob");

        var l = (await OkAsync(await a.Admin.GetAsync(Lookups), "A lookups")).ToJsonString();
        foreach (var g in new[] { b.TypeCorrective, b.PrioEmergency, b.O.Org.SiteId, b.S.Room1, b.S.Site2 }) Assert.DoesNotContain(g.ToString(), l, StringComparison.Ordinal);

        var bAsset = await R4Assets.DetailAsync(b.Admin, b.PlainAsset);
        var found = await OkArrayAsync(await a.Admin.GetAsync($"{AssetSearch}?q={Uri.EscapeDataString((string)bAsset["shortCode"]!)}"), "A searches B's code");
        Assert.DoesNotContain(found, n => (string?)n!["id"] == b.PlainAsset.ToString());
        var foreignLocation = await a.Admin.GetAsync($"{AssetSearch}?q=pump&locationId={b.S.Room1}");
        if (foreignLocation.StatusCode == HttpStatusCode.OK) Assert.Empty(await OkArrayAsync(foreignLocation, "B location"));
        else Assert.Equal(HttpStatusCode.NotFound, foreignLocation.StatusCode);
    }

    [Fact] // contract 9 "active values": a retired hold reason is not offered
    public async Task Lookups_GivenRetiredReason_WhenRead_ThenNotOffered()
    {
        var x = await SetupAsync(fx, "r3b-lk-retire");
        var addRes = await x.Admin.PostAsync($"{Base}/settings/reasons", new { kind = "hold", label = "QA lookup reason" });
        Assert.Equal(HttpStatusCode.Created, addRes.StatusCode);
        var added = (JsonNode.Parse(await addRes.Content.ReadAsStringAsync()) as JsonObject)!;
        var id = (string)added["valueId"]!;
        Assert.Contains(id, Ids((await OkAsync(await x.Admin.GetAsync(Lookups), "before"))["holdReasons"]));

        await OkAsync(await x.Admin.PostAsync($"{Base}/settings/reasons/{id}/retire", null), "retire");

        Assert.DoesNotContain(id, Ids((await OkAsync(await x.Admin.GetAsync(Lookups), "after"))["holdReasons"]));
    }

    [Fact] // contract 9 negatives: the Operator (no work_orders.view / create) gets 403 on both; no session gets 401
    public async Task Lookups_GivenOperatorOrNoSession_WhenReading_Then403Or401()
    {
        var x = await SetupAsync(fx, "r3b-lk-neg");
        var opr = await fx.WoUserAsync(x.O, BaselineRoles.OperatorDriver, "lkopr", x.O.Org.SiteId);
        await RefusedAsync(await opr.Client.GetAsync(Lookups), HttpStatusCode.Forbidden, null, "operator lookups");
        await RefusedAsync(await opr.Client.GetAsync($"{AssetSearch}?q=pump"), HttpStatusCode.Forbidden, null, "operator asset search");
        var anonymous = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Lookups)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{AssetSearch}?q=pump")).StatusCode);
    }
}
