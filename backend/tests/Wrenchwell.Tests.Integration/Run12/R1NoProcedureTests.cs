using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Proc;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1d, one procedure for many assets and the no-procedure list (SAF-17; Addendum S7, S27; F521), red first, on the SHIPPED energy
/// control pack (flag safety.lockout_required, document kind energy_control_procedure, record type energy_exception). A link records its type
/// (common | specific) and location, write-once; the list is "flagged lockout required, no live link to a procedure, no locked exception that
/// is not withdrawn in the effective overlay". AC3 (an import or a rule setting the flag) is covered by R1GuardTests
/// SAF23_AC2_GivenImportSource_WhenSettingLockoutFlag_Then403ProtectedAndAudited and SAF23_AC2_GivenRuleActionKinds (R1c). Contract:
/// R12ProcSupport.cs P4.
/// </summary>
public sealed class R1NoProcedureTests(TestDatabase fx)
{
    private async Task<Guid> PressAsync(Lib l, string name) => await R2Pack.AssetAsync(fx, l.X, l.X.South, name, "PR");

    [Fact] // SAF-17-AC1 (source acceptance): Press 3 flagged lockout required by Dana on 2027-02-02 with nothing linked is listed (flagged by, when); after linking LOTO-PRESS-3 (specific, "Press room, bay 3") it is not
    public async Task SAF17_AC1_GivenFlaggedPress_WhenNothingThenProcedureLinked_ThenListedThenNot()
    {
        var l = await LibAsync(fx, "p17-ac1", Feb2);
        await FlagAsync(l.X.AdminA, l.Press3, "Dana flags Press 3 on 2027-02-02");
        var rows = await R9Calc.ListAsync(l.Luis.Client, $"{ApiV1}/assets/no-procedure?siteId={l.X.South}");
        var row = Assert.Single(rows, r => R9Calc.G(r, "assetId") == l.Press3);
        Assert.Equal(l.X.AdminAId, R9Calc.G(row, "flaggedBy"));
        Assert.False(string.IsNullOrEmpty(R9Calc.S(row, "flaggedAt")), $"the row says when the flag was set: {row.ToJsonString()}");

        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1);
        await R12Rec.CreatedAsync(await LinkAssetAsync(l.Marcus.Client, doc, l.Press3, "specific", "Press room, bay 3"), "link LOTO-PRESS-3 to Press 3");
        Assert.DoesNotContain(l.Press3, await NoProcedureAsync(l.Luis.Client, l.X.South));
    }

    [Fact] // SAF-17-AC1 (boundary): an unflagged asset is never listed; a flagged asset linked to a document that is NOT a procedure kind is still listed; the count field equals the rows
    public async Task SAF17_AC1_GivenUnflaggedOrPlainDocument_WhenListed_ThenRulesHold()
    {
        var l = await LibAsync(fx, "p17-ac1b", Feb2);
        var press5 = await PressAsync(l, "Press 5");
        await FlagAsync(l.X.AdminA, l.Press3);
        var manual = await R5.DocumentAsync(fx, l.X, l.Press3, "Press 3 operator manual");
        await R12Rec.CreatedAsync(await R5.LinkAsync(l.X.AdminA, manual, "asset", press5), "a plain manual linked to Press 5");
        var res = await l.Luis.Client.GetAsync($"{ApiV1}/assets/no-procedure?siteId={l.X.South}");
        var body = await R9Calc.OkAsync(res, "no-procedure list");
        var ids = R9Calc.Items(body).Select(r => R9Calc.G(r, "assetId")).ToList();
        Assert.Contains(l.Press3, ids);
        Assert.DoesNotContain(press5, ids);
        Assert.Equal(ids.Count, (int?)body["count"]);
    }

    [Fact] // SAF-17-AC2 / S10 / S5f: Press 4 flagged, no link, a LOCKED energy_exception on it: absent; an addendum setting withdrawn true ("Condition 6 no longer true"): present again (the effective overlay)
    public async Task SAF17_AC2_GivenLockedException_WhenWithdrawnByAddendum_ThenAbsentThenPresent()
    {
        var l = await LibAsync(fx, "p17-ac2", Mar1);
        var press4 = await PressAsync(l, "Press 4");
        await FlagAsync(l.X.AdminA, press4);
        var decider = await R3Sig.SignerAsync(fx, l.X, "Decider");
        var reviewer = await R3Sig.SignerAsync(fx, l.X, "Reviewer");
        var fields = new Dictionary<string, object?>
        {
            ["summary"] = "Press 4: single energy source, no stored energy (QA)", ["equipment"] = press4.ToString(), ["decider"] = decider.Id.ToString(),
            ["reviewer"] = reviewer.Id.ToString(), ["decided_on"] = "2027-03-01",
        };
        for (var i = 1; i <= 8; i++) fields["c" + i] = "true";
        var claim = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.CreateAsync(decider.Client, R2Pack.RecordBody(R12Rec.EnergyException, l.X.South, "EXC-PRESS-4", fields, press4)), "the claim"));
        Assert.Contains(press4, await NoProcedureAsync(l.Luis.Client, l.X.South)); // an open (not locked) claim does not count yet
        Now = Mar1.AddHours(1);
        await R3Sig.SignOkAsync(fx, decider, claim, 1, what: "slot 1 decided");
        Now = Mar1.AddHours(2);
        await R3Sig.SignOkAsync(fx, reviewer, claim, 2, what: "slot 2 reviewed (locks)");
        Assert.DoesNotContain(press4, await NoProcedureAsync(l.Luis.Client, l.X.South));

        await R9Calc.OkAsync(await R2Pack.AddendumAsync(decider.Client, claim, "withdrawn", "true", "Condition 6 no longer true"), "withdraw by addendum");
        Assert.Contains(press4, await NoProcedureAsync(l.Luis.Client, l.X.South));
    }

    [Fact] // SAF-17-AC4 / S41: LOTO-PRESS-3 linked to Press 3, 5 and 6 as common with a location each: each link shows type and location; GET /documents/{id}/links lists three live links; ending Press 6's ("Press 6 scrapped") keeps the row with ended_at; the type and location are write-once
    public async Task SAF17_AC4_GivenCommonProcedure_WhenThreeLinksAndOneEnded_ThenTypeLocationAndRowKept()
    {
        var l = await LibAsync(fx, "p17-ac4", Mar1);
        var press5 = await PressAsync(l, "Press 5");
        var press6 = await PressAsync(l, "Press 6");
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1);
        var made = new List<JsonObject>();
        foreach (var (asset, where) in new[] { (l.Press3, "Press room, bay 3"), (press5, "Press room, bay 5"), (press6, "Press room, bay 6") })
            made.Add(await R12Rec.CreatedAsync(await LinkAssetAsync(l.Marcus.Client, doc, asset, "common", where), $"link {where}"));
        Assert.All(made, m => Assert.Equal("common", R9Calc.S(m, "linkType")));
        Assert.Equal("Press room, bay 5", R9Calc.S(made[1], "locationText"));
        var live = (await R9Calc.ListAsync(l.Marcus.Client, $"{Documents}/{doc}/links")).Where(x => x["endedAt"] is null).ToList();
        Assert.Equal(3, live.Count);

        var link6 = R9Calc.Id(made[2]);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(l.Marcus.Client, $"{Documents}/{doc}/links/{link6}/end", new { reason = "Press 6 scrapped" }), "end Press 6's link");
        Assert.Equal("common|Press room, bay 6|true", await fx.AsAppAsync(l.X.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT link_type || '|' || location_text || '|' || (ended_at IS NOT NULL)::text FROM app.document_link WHERE id = @l", ("l", link6))));
        var err = await fx.AsAppAsync(l.X.Org, c => R9Calc.TryAsync(c, "UPDATE app.document_link SET location_text = 'Moved' WHERE id = @l", ("l", R9Calc.Id(made[0]))));
        Assert.True(err is not null, "location_text is write-once (the database refuses a change)");
    }

    [Fact] // SAF-17 (input limits): a link type outside common | specific and a location of 201 characters are 422; nothing stored
    public async Task SAF17_GivenBadTypeOrLongLocation_WhenLinked_Then422()
    {
        var l = await LibAsync(fx, "p17-bad", Mar1);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1);
        await R9Calc.RefusedAsync(await LinkAssetAsync(l.Marcus.Client, doc, l.Press3, "shared"), 422, null, null, "link type shared");
        await R9Calc.RefusedAsync(await LinkAssetAsync(l.Marcus.Client, doc, l.Press3, "specific", new string('L', 201)), 422, null, null, "a 201-character location");
        Assert.Equal(0L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.document_link WHERE document_id = @d", ("d", doc)));
    }

    [Fact] // SAF-17-AC5 / A10: an Alpha user with Plant 2 only gets 404 for the Plant 1 site id and no rows; Bravo's administrator gets 404; NC1 the Plant 1 user lists Press 3 (200); NC2 the same site links a procedure (201)
    public async Task SAF17_AC5_GivenPlant1List_WhenPlant2UserAndBravo_Then404AndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rd-p17-ac5-b", Mar1);
        var l = await LibAsync(fx, "p17-ac5", Mar1);
        await FlagAsync(l.X.AdminA, l.Press3);
        var plant2 = await R2Pack.BaselinePersonAsync(fx, l.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician, "Pat", l.X.Main);
        var unknownSite = await R12Rec.NotFoundAsync(await plant2.Client.GetAsync($"{ApiV1}/assets/no-procedure?siteId={Guid.CreateVersion7()}"), "a random site");
        Assert.Equal(unknownSite, await R12Rec.NotFoundAsync(await plant2.Client.GetAsync($"{ApiV1}/assets/no-procedure?siteId={l.X.South}"), "Plant 2 user asks for Plant 1"));
        await R12Rec.NotFoundAsync(await b.AdminA.GetAsync($"{ApiV1}/assets/no-procedure?siteId={l.X.South}"), "Bravo asks for Alpha's Plant 1");
        Assert.Contains(l.Press3, await NoProcedureAsync(l.Luis.Client, l.X.South)); // NC1
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1);
        await R12Rec.CreatedAsync(await LinkAssetAsync(l.Marcus.Client, doc, l.Press3), "NC2: link a procedure");
    }

    [Fact] // SAF-17-AC6 / A9: with assets.documentlink.added refused at the database no document_link row exists; on success one assets.documentlink.added carries the link type and location
    public async Task SAF17_AC6_GivenLinkAuditFails_WhenLinked_ThenNoRowThenOneAuditWithTypeAndLocation()
    {
        var l = await LibAsync(fx, "p17-ac6", Mar1);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1);
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.X.Org, DocLinkAdded, () => LinkAssetAsync(l.Marcus.Client, doc, l.Press3, "specific", "Press room, bay 3"));
        Assert.False(res.IsSuccessStatusCode, $"link with its audit refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.document_link WHERE document_id = @d", ("d", doc)));
        await R12Rec.CreatedAsync(await LinkAssetAsync(l.Marcus.Client, doc, l.Press3, "specific", "Press room, bay 3"), "the link with the audit writable");
        var payloads = await R9Calc.AuditPayloadsAsync(fx, l.X.Org, DocLinkAdded, doc);
        var one = Assert.Single(payloads);
        Assert.Contains("specific", one, StringComparison.Ordinal);
        Assert.Contains("Press room, bay 3", one, StringComparison.Ordinal);
    }

    [Fact] // performance floor (qa-engineer.md): 25 flagged assets at Plant 1, the list answers within 3 seconds with all 25 and count 25
    public async Task SAF17_Perf_GivenTwentyFiveFlagged_WhenListed_ThenWithinThreshold()
    {
        var l = await LibAsync(fx, "p17-perf", Mar1);
        var ids = new List<Guid>();
        for (var i = 0; i < 25; i++)
        {
            var a = await R2Pack.AssetAsync(fx, l.X, l.X.South, $"Press {i + 10}", "PP");
            await FlagAsync(l.X.AdminA, a);
            ids.Add(a);
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = await l.Luis.Client.GetAsync($"{ApiV1}/assets/no-procedure?siteId={l.X.South}");
        sw.Stop();
        var body = await R9Calc.OkAsync(res, "the list");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"the list answered in {sw.Elapsed.TotalMilliseconds:F0} ms (threshold 3000 ms)");
        Assert.True((int?)body["count"] >= 25, $"count: {body["count"]}");
        Assert.True(ids.All(i => R9Calc.Items(body).Any(r => R9Calc.G(r, "assetId") == i)), "every flagged asset is listed");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }
}
