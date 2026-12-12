using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15e;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R5, FDA-05 (food-contact classification: three exclusive flags, default unset, a reason on every set and clear, the unclassified list,
/// display on scan and work order) and FDA-06 (the flag is a protected attribute: person only, no approval queue, a notice to the food safety role
/// only for the food-contact value on an asset with open work), red first. Contract: R15e E1, E3, E4, E5. Synthetic data only; fixed dates.
/// </summary>
public sealed class Run15R5FlagTests(TestDatabase fx)
{
    private static string Label(string code) => (string)Item(Root(), "flag_definitions", code)["label"]!;

    // ============================================================================ FDA-05

    [Fact] // FDA-05-AC1: Priya sets food.food_contact_surface on FP-12 with a note: the asset, the scan result and a new work order's asset line show the flag in words (packFlags {code, label}), asset.pack_flag_set carries the flag, the note and the actor, and FP-12 leaves the unclassified list
    public async Task FDA05_AC1_GivenUnflaggedAsset_WhenPersonSetsWithReason_ThenShownEverywhereAndLeavesUnclassified()
    {
        var w = await WorldAsync(fx, "05a1");
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        var (_, before) = await ReportAsync(w.Priya, RepUnclassified, w.Plant1);
        Assert.Equal(1, RowsNaming(before, fp12.Tag));

        await FlagOkAsync(w.Priya, fp12.Id, FlagContact, "Product path, per line walk");
        Assert.Equal(1L, await LiveAsync(fx, w, fp12.Id, FlagContact));
        var audit = await AuditTextAsync(fx, w.Org, FlagSet, fp12.Id);
        Assert.Contains(FlagContact, audit, StringComparison.Ordinal);
        Assert.Contains("Product path, per line walk", audit, StringComparison.Ordinal);
        Assert.Contains(w.PriyaId.ToString(), audit, StringComparison.OrdinalIgnoreCase);

        Assert.Contains(FlagContact, (await R9Calc.OkAsync(await w.Priya.GetAsync($"{AssetsApi}/{fp12.Id}"), "GET asset")).ToJsonString(), StringComparison.Ordinal);
        var scan = await R9Calc.OkAsync(await w.Priya.GetAsync($"{R15e.V1}/scan/resolve?code={Uri.EscapeDataString(fp12.Tag)}"), "scan FP-12");
        var scanned = PackFlags(scan)?.OfType<JsonObject>().ToList();
        Assert.True(scanned is not null, "the scan result carries packFlags (spec 4.2): " + scan.ToJsonString());
        var shown = Assert.Single(scanned!);
        Assert.Equal(FlagContact, R9Calc.S(shown, "code"));
        Assert.Equal(Label(FlagContact), R9Calc.S(shown, "label"));
        var wo = await OrderAsync(fx, w, fp12);
        var line = PackFlags((await R9Calc.OkAsync(await w.Priya.GetAsync($"{WorkOrders}/{wo}"), "GET work order"))["assets"]);
        Assert.True(line is not null && line.OfType<JsonObject>().Any(f => R9Calc.S(f, "label") == Label(FlagContact)), "the work order asset line shows the flag in words");

        var (_, after) = await ReportAsync(w.Priya, RepUnclassified, w.Plant1);
        Assert.Equal(0, RowsNaming(after, fp12.Tag));
    }

    [Fact] // FDA-05-AC2 (negative): a second value of the group is 409 flag_family_conflict naming the live flag; a clear with no note and with a 2-character note 422 flag_reason_required; a set with a 2-character note 422; nothing changes; clear with a reason then set the new value: two audited acts, two reasons
    public async Task FDA05_AC2_GivenLiveValue_WhenSecondValueOrNoReason_ThenRefusedThenTwoAuditedActs()
    {
        var w = await WorldAsync(fx, "05a2");
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        var fp20 = await AssetAsync(fx, w, "Hopper", "FP-20");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var conflict = await R9Calc.RefusedAsync(await SetFlagAsync(w.Priya, fp12.Id, FlagNot, "Moved off the line"), 409, FamilyConflict, null, "a second value of the group");
        Assert.Contains(FlagContact, conflict, StringComparison.Ordinal);
        await R9Calc.RefusedAsync(await ClearFlagAsync(w.Priya, fp12.Id, FlagContact, null), 422, FlagReasonRequired, null, "a clear with no note");
        await R9Calc.RefusedAsync(await ClearFlagAsync(w.Priya, fp12.Id, FlagContact, "ok"), 422, FlagReasonRequired, null, "a clear with a 2-character note");
        await R9Calc.RefusedAsync(await SetFlagAsync(w.Priya, fp20.Id, FlagArea, "ok"), 422, FlagReasonRequired, null, "a set with a 2-character note");
        await R9Calc.RefusedAsync(await SetFlagAsync(w.Priya, fp20.Id, FlagArea, null), 422, FlagReasonRequired, null, "a set with no note");
        Assert.Equal(1L, await LiveAsync(fx, w, fp12.Id, FlagContact));
        Assert.Equal(0L, await AssignmentsAsync(fx, w.Org, fp20.Id));

        await R9Calc.OkAsync(await ClearFlagAsync(w.Priya, fp12.Id, FlagContact, "Line moved, no product contact now"), "clear with a reason");
        await FlagOkAsync(w.Priya, fp12.Id, FlagNot, "Relocated to the warehouse aisle");
        Assert.Equal(1L, await LiveAsync(fx, w, fp12.Id, FlagNot));
        Assert.Contains("Line moved, no product contact now", await AuditTextAsync(fx, w.Org, FlagCleared, fp12.Id), StringComparison.Ordinal);
        Assert.Equal(2L, await AuditAsync(fx, w.Org, FlagSet, fp12.Id));
    }

    [Fact] // FDA-05-AC3: 12 Plant 1 assets, 5 classified: food.unclassified_assets lists exactly the 7 others and no Plant 2 asset; a set at Plant 2 (Food off) is 422; a classified asset leaves the list at once
    public async Task FDA05_AC3_GivenTwelveAssetsFiveClassified_WhenReportRun_ThenSevenListedAndPlant2Refused()
    {
        var w = await WorldAsync(fx, "05a3");
        var cls = await fx.ClassAsync(w.Org, "Fillers " + Hex(4));
        var assets = new List<R6Q.AssetRef>();
        for (var i = 1; i <= 12; i++) assets.Add(await AssetAsync(fx, w, "Line asset " + i, $"LA{i:00}", cls: cls));
        string[] flags = [FlagContact, FlagContact, FlagArea, FlagArea, FlagNot];
        for (var i = 0; i < 5; i++) await FlagOkAsync(w.Priya, assets[i].Id, flags[i], "Classified on the line walk");
        var p2 = await AssetAsync(fx, w, "Dry store rack", "P2-01", site: w.Plant2);

        var (_, rows) = await ReportAsync(w.Priya, RepUnclassified, w.Plant1);
        Assert.All(assets.Take(5), a => Assert.Equal(0, RowsNaming(rows, a.Tag)));
        Assert.All(assets.Skip(5), a => Assert.Equal(1, RowsNaming(rows, a.Tag)));
        Assert.Equal(0, RowsNaming(rows, p2.Tag));
        await R9Calc.RefusedAsync(await SetFlagAsync(w.Priya, p2.Id, FlagContact, "Plant 2 trial"), 422, null, R4P.PackOffText, "a set where Food is off");

        await FlagOkAsync(w.Priya, assets[5].Id, FlagNot, "Warehouse only");
        var (_, again) = await ReportAsync(w.Priya, RepUnclassified, w.Plant1);
        Assert.Equal(0, RowsNaming(again, assets[5].Tag));
        Assert.Equal(6, assets.Skip(6).Count(a => RowsNaming(again, a.Tag) == 1));
    }

    [Fact] // FDA-05-AC4 (concurrency): Priya and Dana set food_contact_surface on FP-12 at the same instant (OP-A, OP-B): one live flag, the loser 409 already set; a replay of OP-A writes no second row
    public async Task FDA05_AC4_GivenTwoPeopleAtOnce_WhenSetting_ThenOneLiveFlagAndReplaySafe()
    {
        var w = await WorldAsync(fx, "05a4");
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        const string opA = "0b6a4f7e-005a-4f00-9a00-00000000000a";
        const string opB = "0b6a4f7e-005a-4f00-9a00-00000000000b";
        var both = await Task.WhenAll(SetFlagAsync(w.Priya, fp12.Id, FlagContact, "Product path, per line walk", opA), SetFlagAsync(w.Dana.Clone(Host(fx)), fp12.Id, FlagContact, "Product path, QA walk", opB));
        Assert.Single(both, Is2xx);
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.Conflict);
        await SetFlagAsync(w.Priya, fp12.Id, FlagContact, "Product path, per line walk", opA);
        Assert.Equal(1L, await LiveAsync(fx, w, fp12.Id, FlagContact));
        Assert.Equal(1L, await AssignmentsAsync(fx, w.Org, fp12.Id));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, FlagSet, fp12.Id));
    }

    [Fact] // FDA-05-AC5 (isolation): Nadia (Bravo) and Ravi (Plant 2 only) setting the flag on FP-12 get the unknown-id 404 body and neither report lists FP-12; control: Priya sets and reads 200
    public async Task FDA05_AC5_GivenOtherOrgAndOtherSite_WhenSettingAndReporting_Then404AndNotListed()
    {
        var w = await WorldAsync(fx, "05a5");
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        var b = await BravoAsync(fx, "05a5");
        await SameNotFoundAsync(() => SetFlagAsync(b.Priya, Guid.CreateVersion7(), FlagContact), () => SetFlagAsync(b.Priya, fp12.Id, FlagContact), "Nadia sets on FP-12");
        await SameNotFoundAsync(() => SetFlagAsync(w.Ravi, Guid.CreateVersion7(), FlagContact), () => SetFlagAsync(w.Ravi, fp12.Id, FlagContact), "Ravi sets on FP-12");
        Assert.Equal(0L, await AssignmentsAsync(fx, w.Org, fp12.Id));
        var (_, bravo) = await ReportAsync(b.Priya, RepUnclassified, null);
        Assert.Equal(0, RowsNaming(bravo, fp12.Tag));
        var ravi = await w.Ravi.GetAsync(ReportPath(RepUnclassified, w.Plant1));
        Assert.False(Is2xx(ravi) && (await BodyAsync(ravi)).Contains(fp12.Tag, StringComparison.Ordinal), "Ravi's report never lists a Plant 1 asset");

        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        await R9Calc.OkAsync(await w.Priya.GetAsync($"{AssetsApi}/{fp12.Id}"), "control: Priya reads FP-12");
    }

    // ============================================================================ FDA-06

    [Theory] // FDA-06-AC1 (negative): every non-person actor (rule, sync, API key, AI, job ...) setting food_contact_surface through the service is refused person-only with exactly one assets.packflag.refused row naming the kind; no flag; no queue
    [MemberData(nameof(R4PackFlagTests.NonPersonKinds), MemberType = typeof(R4PackFlagTests))]
    public async Task FDA06_AC1_GivenNonPersonActor_WhenSettingFoodFlag_ThenRefusedWithOneRow(ActorKind kind)
    {
        var w = await WorldAsync(fx, "06n" + (int)kind);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        var before = await AuditAsync(fx, w.Org, FlagRefused);
        var source = kind == ActorKind.SystemJob ? "import_batch" : "qa_" + kind.ToString().ToLowerInvariant();
        var ex = await R4P.AsActorAsync(w.Org, kind, source, "AssetService", "SetPackFlagAsync", fp12.Id, new { code = FlagContact, note = "Set by the feed" });
        Assert.True(ex is CodedException { Status: 403 } c && (c.Code == ProtectedPersonOnly || c.Code == RegulatedPersonOnly), $"{kind}: person only: {ex?.GetType().Name} {ex?.Message}");
        Assert.Equal(before + 1, await AuditAsync(fx, w.Org, FlagRefused));
        Assert.Contains(kind.ToString(), (await AuditTextAsync(fx, w.Org, FlagRefused)).Replace("_", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, await AssignmentsAsync(fx, w.Org, fp12.Id));
    }

    [Fact] // FDA-06-AC1 (negative, HTTP): a service account key holding assets.edit setting the flag and a bulk set are 403 person-only, one refusal row each, no flag
    public async Task FDA06_AC1_GivenApiKey_WhenSettingOrBulkSetting_ThenRefused()
    {
        var w = await WorldAsync(fx, "06a1k");
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        var key = await R4P.MachineKeyAsync(w.X, "assets.view", "assets.edit");
        Assert.True(key is not null, "assets.edit is a machine scope");
        using var http = R4P.Machine(fx, key!);
        var before = await AuditAsync(fx, w.Org, FlagRefused);
        await PersonOnlyAsync(await http.PostAsJsonAsync($"{AssetsApi}/{fp12.Id}/flags", new { code = FlagContact, note = "From the plant feed" }), "API key set");
        await PersonOnlyAsync(await http.PostAsJsonAsync($"{AssetsApi}/pack-flags/bulk", new { flagCode = FlagContact, set = true, reason = "Feed bulk classification", assetIds = new[] { fp12.Id } }), "API key bulk set");
        Assert.Equal(before + 2, await AuditAsync(fx, w.Org, FlagRefused));
        Assert.Equal(0L, await AssignmentsAsync(fx, w.Org, fp12.Id));
    }

    [Fact] // FDA-06-AC2: Priya's set is audited with the flag, the reason, actor kind user and the site; the bulk route with a reason behaves the same (person, 3 to 1000 characters)
    public async Task FDA06_AC2_GivenPerson_WhenSetAndBulkSet_ThenAuditedWithActorKindReasonAndSite()
    {
        var w = await WorldAsync(fx, "06a2");
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        var fp13 = await AssetAsync(fx, w, "Filler pump", "FP-13");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact, "Product path");
        var row = Assert.Single(await AuditRowsAsync(fx, w.Org, FlagSet, fp12.Id));
        Assert.Contains("Product path", row, StringComparison.Ordinal);
        Assert.Contains(FlagContact, row, StringComparison.Ordinal);
        Assert.StartsWith("user|" + w.Plant1.ToString(), row, StringComparison.OrdinalIgnoreCase);

        var bulk = new Dictionary<string, object?> { ["flagCode"] = FlagArea, ["set"] = true, ["reason"] = "ok", ["assetIds"] = new[] { fp13.Id }, ["filter"] = null };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await R9Calc.OpPostAsync(w.Priya, $"{AssetsApi}/pack-flags/bulk", bulk)).StatusCode);
        bulk["reason"] = "Area walk of line 3";
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, $"{AssetsApi}/pack-flags/bulk", bulk), "bulk set with a reason");
        Assert.Equal(1L, await LiveAsync(fx, w, fp13.Id, FlagArea));
    }

    [Fact] // FDA-06-AC3: Amara (food safety role) gets ONE notice for food_contact_surface set on FP-12 with two open work orders; FP-13 (no open work) and food_area_no_contact on FP-14 (open work) send nothing; one food.flag.change_noticed
    public async Task FDA06_AC3_GivenOpenWork_WhenContactValueSet_ThenRoleNoticedOnlyThen()
    {
        var w = await WorldAsync(fx, "06a3");
        var amara = await FoodSafetyAsync(fx, w);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        var fp13 = await AssetAsync(fx, w, "Filler pump", "FP-13");
        var fp14 = await AssetAsync(fx, w, "Capper", "FP-14");
        await OpenOrderAsync(fx, w, fp12);
        await OpenOrderAsync(fx, w, fp12);
        await OpenOrderAsync(fx, w, fp14);

        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        await FlagOkAsync(w.Priya, fp13.Id, FlagContact);
        await FlagOkAsync(w.Priya, fp14.Id, FlagArea);
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, FlagChangedNotice, amara.Id));
        Assert.Equal(1L, await NoticesOfTypeAsync(fx, w.Org, FlagChangedNotice));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, FlagNoticed));
        Assert.Contains(fp12.Id.ToString(), await AuditTextAsync(fx, w.Org, FlagNoticed), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FDA-06-AC3 (fallback): with no food safety role holder at Plant 1 the notice goes to the site Administrators (Priya)
    public async Task FDA06_AC3_GivenNoRoleHolder_WhenContactValueSetWithOpenWork_ThenAdministratorsNoticed()
    {
        var w = await WorldAsync(fx, "06a3f");
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await OpenOrderAsync(fx, w, fp12);
        await FlagOkAsync(w.Dana, fp12.Id, FlagContact);
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, FlagChangedNotice, w.PriyaId));
    }

    [Fact] // FDA-06-AC4 (concurrency): the set sent with OP-61 five times, two at the same instant: one assignment, one audit row, one notice (dedupe key the assignment id)
    public async Task FDA06_AC4_GivenOneOperationId_WhenSetReplayed_ThenOneAssignmentOneAuditOneNotice()
    {
        var w = await WorldAsync(fx, "06a4");
        var amara = await FoodSafetyAsync(fx, w);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await OpenOrderAsync(fx, w, fp12);
        const string op = "0b6a4f7e-0061-4f00-9a00-000000000061";
        await Task.WhenAll(SetFlagAsync(w.Priya, fp12.Id, FlagContact, "Product path", op), SetFlagAsync(w.Priya.Clone(Host(fx)), fp12.Id, FlagContact, "Product path", op));
        for (var i = 0; i < 3; i++) await SetFlagAsync(w.Priya, fp12.Id, FlagContact, "Product path", op);
        Assert.Equal(1L, await AssignmentsAsync(fx, w.Org, fp12.Id));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, FlagSet, fp12.Id));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, FlagChangedNotice, amara.Id));
    }

    [Fact] // FDA-06-AC5 (isolation): Nadia and Ravi setting or clearing FP-12's flag get the unknown-id 404 body; no notice reaches Bravo; Bravo sees none of Alpha's refusal rows; control: Priya 200
    public async Task FDA06_AC5_GivenOtherOrgAndOtherSite_WhenSetOrClear_Then404AndNoBravoNotice()
    {
        var w = await WorldAsync(fx, "06a5");
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await OpenOrderAsync(fx, w, fp12);
        var b = await BravoAsync(fx, "06a5");
        await SameNotFoundAsync(() => SetFlagAsync(b.Priya, Guid.CreateVersion7(), FlagContact), () => SetFlagAsync(b.Priya, fp12.Id, FlagContact), "Nadia sets");
        await SameNotFoundAsync(() => SetFlagAsync(w.Ravi, Guid.CreateVersion7(), FlagContact), () => SetFlagAsync(w.Ravi, fp12.Id, FlagContact), "Ravi sets");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        await SameNotFoundAsync(() => ClearFlagAsync(b.Priya, Guid.CreateVersion7(), FlagContact), () => ClearFlagAsync(b.Priya, fp12.Id, FlagContact), "Nadia clears");
        await SameNotFoundAsync(() => ClearFlagAsync(w.Ravi, Guid.CreateVersion7(), FlagContact), () => ClearFlagAsync(w.Ravi, fp12.Id, FlagContact), "Ravi clears");
        Assert.Equal(1L, await LiveAsync(fx, w, fp12.Id, FlagContact));
        Assert.Equal(0L, await NoticesOfTypeAsync(fx, b.Org, FlagChangedNotice));
        Assert.Equal(0L, await AuditAsync(fx, b.Org, FlagRefused));
        Assert.Equal(1L, await NoticesOfTypeAsync(fx, w.Org, FlagChangedNotice));
    }
}
