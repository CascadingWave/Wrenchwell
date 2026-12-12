using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R1a, INV-06 (link a bill of materials line to a catalogue part: POST /assets/{assetId}/bom/{lineId}/link {partId}, coordinator ruling; audit assets.bom_line.linked)
/// and INV-07 (criticality derived from the linked assets, contract 3 rule inventory.count_tier: band A = an asset safety-critical or at rank 1
/// of the default scale, B = rank 2, else C; override with a reason wins). Assets are synthetic rows (R4.AssetAsync, the Run 2 precedent); bill
/// lines are created through the existing POST /assets/{id}/bom. Red until the module exists.
/// </summary>
public sealed class R1BomCriticalityTests(TestDatabase fx)
{
    private sealed record Setup(Ctx X, Guid ClassId, Guid RoomA, Guid RoomB);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Setup? _setup;

    private async Task<Setup> SetupAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_setup is not null) return _setup;
            var x = await CtxAsync(fx, "bom");
            var cls = await fx.ClassAsync(x.Org, "Pump (R5 QA)");
            var roomA = await fx.LocationAsync(x.Org, x.SiteA, "Pump room (R5 QA)");
            var roomB = await fx.LocationAsync(x.Org, x.SiteB, "Depot bay (R5 QA)");
            _setup = new Setup(x, cls, roomA, roomB);
            return _setup;
        }
        finally
        {
            Gate.Release();
        }
    }

    private Task<Guid> LevelAsync(Guid org, int rank) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT l.id FROM app.criticality_level l JOIN app.criticality_scale s ON s.org_id = l.org_id AND s.id = l.scale_id
            WHERE s.is_default AND l.rank = @r
            """, ("r", (short)rank)));

    private async Task<Guid> AssetAsync(Setup s, int rank, bool safety = false, bool siteB = false)
    {
        var id = await fx.AssetAsync(s.X.Org, s.ClassId, siteB ? s.RoomB : s.RoomA, "R5-" + Guid.NewGuid().ToString("N")[..8], await LevelAsync(s.X.Org, rank));
        if (safety)
        {
            await fx.AsAppAsync(s.X.Org, c => Sql.ExecAsync(c, "UPDATE app.asset SET safety_critical = true, row_version = row_version + 1 WHERE id = @a", ("a", id)), commit: true);
        }

        return id;
    }

    private static async Task<Guid> LineAsync(ApiClient c, Guid asset, decimal quantity = 2m, string description = "Mechanical seal 35 mm (synthetic)") =>
        Id(await StatusAsync(await c.PostAsync($"{Inv.Api}/assets/{asset}/bom", new { partDescription = description, quantity, note = (string?)null }), HttpStatusCode.Created, "bom line"));

    private static Task<HttpResponseMessage> LinkAsync(ApiClient c, Guid asset, Guid line, Guid? part) =>
        c.PostAsync($"{Inv.Api}/assets/{asset}/bom/{line}/link", new { partId = part });

    private static async Task LinkOkAsync(ApiClient c, Guid asset, Guid line, Guid part) => await OkAsync(await LinkAsync(c, asset, line, part), "link");

    private static async Task<JsonObject[]> BomAsync(ApiClient c, Guid asset) => Items(JsonNode.Parse(await (await c.GetAsync($"{Inv.Api}/assets/{asset}/bom")).Content.ReadAsStringAsync()));

    [Fact] // INV-06-AC1: a linked line keeps its text and quantity and now references the part
    public async Task INV06_AC1_GivenBomLine_WhenLinkedToPart_ThenTextAndQuantityKeptAndPartReferenced()
    {
        var s = await SetupAsync();
        var asset = await AssetAsync(s, 3);
        var line = await LineAsync(s.X.Admin, asset);
        var part = await PartAsync(s.X);
        var seq = await MaxSeqAsync(fx, s.X.Org);

        await LinkOkAsync(s.X.Admin, asset, line, part);

        Assert.Equal(1L, await AuditSinceAsync(fx, s.X.Org, "assets.bom_line.linked", seq));
        var row = (await BomAsync(s.X.Admin, asset)).Single(r => Id(r) == line);
        Assert.Equal(part.ToString(), (string?)row["partId"]);
        Assert.Equal("Mechanical seal 35 mm (synthetic)", (string?)row["partDescription"]);
        Assert.Equal(2m, Num(row, "quantity"));
        Assert.Equal(part, await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT part_id FROM app.asset_bom_line WHERE id = @l", ("l", line))));
    }

    [Fact] // INV-07-AC1/AC3: a part on a rank-3 asset derives C; linking a line of a rank-1 asset derives A (highest wins), recomputed with the link
    public async Task INV07_AC1_AC3_GivenAssetsOfTwoLevels_WhenLinked_ThenDerivedIsHighest()
    {
        var s = await SetupAsync();
        var low = await AssetAsync(s, 3);
        var high = await AssetAsync(s, 1);
        var part = await PartAsync(s.X);

        await LinkOkAsync(s.X.Admin, low, await LineAsync(s.X.Admin, low), part);
        Assert.Equal("C", (string?)(await GetPartAsync(s.X.Admin, part))["criticalityDerived"]);

        await LinkOkAsync(s.X.Admin, high, await LineAsync(s.X.Admin, high), part);
        var v = await GetPartAsync(s.X.Admin, part);
        Assert.Equal("A", (string?)v["criticalityDerived"]);
        Assert.Equal("A", (string?)v["criticality"]);
    }

    [Fact] // INV-07-AC1: a rank-2 asset derives B
    public async Task INV07_AC1_GivenRankTwoAsset_WhenLinked_ThenDerivedB()
    {
        var s = await SetupAsync();
        var mid = await AssetAsync(s, 2);
        var part = await PartAsync(s.X);
        await LinkOkAsync(s.X.Admin, mid, await LineAsync(s.X.Admin, mid), part);
        Assert.Equal("B", (string?)(await GetPartAsync(s.X.Admin, part))["criticalityDerived"]);
    }

    [Fact] // INV-07-AC2 / contract 3: a safety-critical asset puts the part in band A whatever its level
    public async Task INV07_AC2_GivenSafetyCriticalAsset_WhenLinked_ThenDerivedA()
    {
        var s = await SetupAsync();
        var asset = await AssetAsync(s, 3, safety: true);
        var part = await PartAsync(s.X);
        await LinkOkAsync(s.X.Admin, asset, await LineAsync(s.X.Admin, asset), part);
        Assert.Equal("A", (string?)(await GetPartAsync(s.X.Admin, part))["criticalityDerived"]);
    }

    [Fact] // INV-07-AC4 / contract 3: a part on no bill of materials is not derived higher than C (derived null "not derived", or C); never A or B
    public async Task INV07_AC4_GivenUnlinkedPart_WhenRead_ThenBandC()
    {
        var s = await SetupAsync();
        var v = await GetPartAsync(s.X.Admin, await PartAsync(s.X));
        Assert.True((string?)v["criticalityDerived"] is null or "C", $"unlinked part: {v.ToJsonString()}");
        Assert.True((string?)v["criticality"] is null or "C", $"unlinked part effective: {v.ToJsonString()}");
    }

    [Fact] // INV-07-AC5: an override with a reason wins over the derived value; the derived value stays beside it
    public async Task INV07_AC5_GivenDerivedA_WhenOverriddenToB_ThenEffectiveBDerivedA()
    {
        var s = await SetupAsync();
        var asset = await AssetAsync(s, 1);
        var part = await PartAsync(s.X);
        await LinkOkAsync(s.X.Admin, asset, await LineAsync(s.X.Admin, asset), part);

        await OkAsync(await s.X.Admin.PostAsync($"{Parts}/{part}/criticality", new { @override = "B", reason = "second source qualified (QA)" }), "override");

        var v = await GetPartAsync(s.X.Admin, part);
        Assert.Equal("B", (string?)v["criticality"]);
        Assert.Equal("A", (string?)v["criticalityDerived"]);
    }

    [Fact] // INV-06-AC6: a second line of the same asset linked to the same part is 409 duplicate_bom_part and stays unlinked
    public async Task INV06_AC6_GivenAssetAlreadyLinkingPart_WhenAnotherLineLinked_Then409DuplicateBomPart()
    {
        var s = await SetupAsync();
        var asset = await AssetAsync(s, 3);
        var part = await PartAsync(s.X);
        await LinkOkAsync(s.X.Admin, asset, await LineAsync(s.X.Admin, asset), part);
        var second = await LineAsync(s.X.Admin, asset, description: "Seal kit, second line (synthetic)");

        await RefusedAsync(await LinkAsync(s.X.Admin, asset, second, part), 409, "duplicate_bom_part", "duplicate link");
        Assert.Null(await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<Guid?>(c, "SELECT part_id FROM app.asset_bom_line WHERE id = @l", ("l", second))));
    }

    [Fact] // INV-06-AC7: linking to another organization's part id answers 404 with the body of a missing part; nothing changes
    public async Task INV06_AC7_GivenOtherOrgPart_WhenLinked_Then404SameBodyNothingChanges()
    {
        var s = await SetupAsync();
        var y = await CtxAsync(fx, "bom-other");
        var asset = await AssetAsync(s, 3);
        var line = await LineAsync(s.X.Admin, asset);
        var foreign = await PartAsync(y);

        var other = await NotFoundBodyAsync(await LinkAsync(s.X.Admin, asset, line, foreign), "other org part");
        var missing = await NotFoundBodyAsync(await LinkAsync(s.X.Admin, asset, line, Guid.CreateVersion7()), "missing part");
        Assert.Equal(missing, other);
        Assert.Null(await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<Guid?>(c, "SELECT part_id FROM app.asset_bom_line WHERE id = @l", ("l", line))));
    }

    [Fact] // INV-06-AC9: a Technician (assets view/create, no assets.edit) linking a line gets 403 and nothing changes
    public async Task INV06_AC9_GivenNoAssetsEdit_WhenLinked_Then403()
    {
        var s = await SetupAsync();
        var asset = await AssetAsync(s, 3);
        var line = await LineAsync(s.X.Admin, asset);
        var part = await PartAsync(s.X);
        var tech = await s.X.TechnicianAsync(fx);

        await StatusAsync(await LinkAsync(tech.Client, asset, line, part), HttpStatusCode.Forbidden, "technician link");
        Assert.Null(await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<Guid?>(c, "SELECT part_id FROM app.asset_bom_line WHERE id = @l", ("l", line))));
    }

    [Fact] // INV-06-AC4: used-on lists the assets of visible sites only: a site-A-only user sees the site-A asset, not the site-B one
    public async Task INV06_AC4_GivenAssetsAtTwoSites_WhenUsedOnReadBySiteAUser_ThenOnlySiteA()
    {
        var s = await SetupAsync();
        var a = await AssetAsync(s, 3);
        var b = await AssetAsync(s, 3, siteB: true);
        var part = await PartAsync(s.X);
        await LinkOkAsync(s.X.Admin, a, await LineAsync(s.X.Admin, a), part);
        await LinkOkAsync(s.X.Admin, b, await LineAsync(s.X.Admin, b), part);
        var store = await s.X.StoreroomAAsync(fx);

        var all = await ListAsync(s.X.Admin, $"{Parts}/{part}/used-on");
        Assert.Equal(2, all.Length); // control
        var mine = await ListAsync(store.Client, $"{Parts}/{part}/used-on");
        Assert.Equal([a.ToString()], mine.Select(r => (string?)r["assetId"]).ToArray());
    }
}
