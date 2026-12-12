using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1, FLT-09 (red first): pack rules are data with an unverified marker; strict citations; a record keeps its layout version; an open
/// hold keeps the content version and the clearance rule it was placed under (contract 16, M211 app.hold.content_version_id and
/// clearance_rule_snapshot). QA seam for AC3: a hold is "placed from a pack source" when a status_clearance_rule of a pack switched on at the
/// site matches its reason; it stamps the content version of that pack in force at the site's local date and copies the rule; clear evaluates
/// the snapshot. The "Unverified" chip on the screens is the frontend half (E2E run13-r1); GET /packs/content carries contentStatus here.
/// </summary>
public sealed class FleetR1Flt09Tests(TestDatabase fx)
{
    [Fact] // FLT-09-AC1: the shipped file (strictCitations) loads as content version 1.0.1 and every list item carries a citation, notices their effective date; a copy whose first checklist template has no citation is refused "checklist_templates[0].citation is required", platform.packcontent.refused written, nothing stored
    public async Task FLT09_AC1_GivenFleetFile_WhenLoadedAndCopyWithoutCitation_ThenVersionedAndRefused()
    {
        var root = FleetRoot();
        var content = Content(root);
        Assert.Equal(ContentVersion, (string?)content["version"]);
        Assert.True((bool?)content["strictCitations"] == true, "contract 1: strictCitations true");
        Assert.Equal("2026-11-21", (string?)content["effectiveFrom"]); // Developer fix (F1271 effective date): the shipped content is in force from 2026-11-21
        foreach (var p in content.Where(p => p.Value is JsonArray))
        {
            var i = 0;
            foreach (var item in (p.Value as JsonArray)!.OfType<JsonObject>())
            {
                Assert.False(string.IsNullOrWhiteSpace((string?)item["citation"]), $"{p.Key}[{i}] carries a citation (or \"none stated\")");
                i++;
            }
        }

        Assert.All(Items(root, "notices"), n => Assert.Equal("2026-11-21", (string?)n["effective_from"])); // Developer fix (F1271 effective date)
        await LoadShippedAsync(fx);
        Assert.NotEqual(Guid.Empty, await R12Pack.ContentVersionIdAsync(fx, Pack, ContentVersion));

        var code = NewCode();
        var refused = await CopyAsync(code, ContentVersion, [.. content.Select(p => p.Key)], r => Items(r, "checklist_templates")[0].Remove("citation"));
        R12Pack.Refused(refused, null, "checklist_templates[0].citation is required");
        Assert.True(await JobsAsync(fx, R12Pack.ContentRefused, code) >= 1, "platform.packcontent.refused is written for the copy");
        Assert.Equal(0L, await R12Pack.ContentVersionsAsync(fx, code));
    }

    [Fact] // FLT-09-AC2: a record made on 3 February under layout version 1 keeps version 1 and its fields after content 1.0.2 brings layout version 2 (effective 1 March); a record made on 5 March gets version 2; the loader wrote records.recordtype.layout_added once for version 2
    public async Task FLT09_AC2_GivenLayoutVersion2_WhenSecondRecordMade_ThenFirstKeepsVersion1()
    {
        var w = await WorldAsync(fx, "09a2", At(2, 3, 9));
        var p = await TestPackAsync(fx, w);
        var driver = await DriverAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        Now = At(2, 3, 10);
        var first = R9Calc.Id(await NoteOkAsync(driver.Client, p, w.North, t101, "NOTE-1", NoteFields(At(2, 3, 9, 30), summary: "Under layout one")));

        var added = await JobsAsync(fx, R12Pack.LayoutAdded, p.Code);
        await LoadedTextAsync(p.Code, TestPackJson(p.Code, "1.0.2", D(3, 1), layoutVersion: 2));
        Assert.Equal(added + 1, await JobsAsync(fx, R12Pack.LayoutAdded, p.Code));

        Now = At(3, 5, 10);
        var second = R9Calc.Id(await NoteOkAsync(driver.Client, p, w.North, t101, "NOTE-2", NoteFields(At(3, 5, 9, 30), summary: "Under layout two")));
        Task<int> LayoutOf(Guid r) => fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<int>(c, "SELECT layout_version FROM app.pack_record WHERE id = @r", ("r", r)));
        Assert.Equal(1, await LayoutOf(first));
        Assert.Equal(2, await LayoutOf(second));
        Assert.Equal("Under layout one", Str(await StoredFieldsAsync(fx, w.Org, first), "summary"));
    }

    private static string RuleFile(JsonObject root, string reasonCode, bool allowOverride)
    {
        // QA fix after green run 1: the clearance rule names a certification type the pack itself defines (the copy carried none)
        var certType = reasonCode + "_cert";
        Content(root)["certification_types"] = new JsonArray
        {
            new JsonObject { ["code"] = certType, ["label"] = "Repair certification (QA " + reasonCode + ")", ["citation"] = "none stated" },
        };
        Content(root)["status_clearance_rules"] = new JsonArray
        {
            new JsonObject
            {
                ["record_type"] = "hold", ["status_code"] = "cleared", ["certification_type"] = certType, ["template_code"] = reasonCode,
                ["allow_override"] = allowOverride, ["citation"] = "none stated",
            },
        };
        return root.ToJsonString();
    }

    private static Task<string> StampAsync(TestDatabase fx, Guid org, Guid hold) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(content_version_id::text, '') || '|' || coalesce(clearance_rule_snapshot::text, '') FROM app.hold WHERE id = @h", ("h", hold)));

    [Fact] // FLT-09-AC3: a hold placed on 2 May under content 1.0.1 (override allowed) keeps 1.0.1 and its snapshot after 1.0.2 (no override) loads on 4 May; the snapshot decides its clearance; a hold placed on 6 May names 1.0.2 and is refused an override (Developer fix, review R1 item 2b, F1278: it names the 1.0.1 pinned at switch-on and its override is allowed); no audit row says the first hold changed; an open clock of the vehicle keeps its template version
    public async Task FLT09_AC3_GivenOpenHold_WhenNewerContentLoaded_ThenHoldKeepsVersionAndRule()
    {
        await R2Pack.EnsureTestPackAsync(fx); // the repair_certification certification type of the fixture pack
        var w = await WorldAsync(fx, "09a3", At(5, 2, 8));
        var code = NewCode();
        var reasonCode = "qa13_hold_" + Hex(6);
        Assert.Equal(PackFileOutcome.Loaded, (await LoadTextAsync(code, RuleFile(StripToHeader(code, "1.0.1", null), reasonCode, allowOverride: true))).Outcome);
        var packId = await R12Pack.PackIdAsync(fx, code);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, packId, "on", w.North, "Hold rules for Depot North (QA)"), "rule pack on at Depot North");
        var v1 = await R12Pack.ContentVersionIdAsync(fx, code, "1.0.1");
        var t101 = await VehicleAsync(fx, w, "T-101");
        var t102 = await VehicleAsync(fx, w, "T-102");
        var reason = await R5.ListValueAsync(fx, w.X, "Hold reason", reasonCode, "DVIR defect awaiting certification");
        var clock = await RegulatedClockAsync(fx, w, t101);
        var clockVersion = (string?)(await ClockRowAsync(fx, w.Org, clock))["clock_template_version_id"];

        Now = At(5, 2, 9);
        var hold1 = await HoldOnAsync(fx, w, t101, reason);
        var stamp1 = await StampAsync(fx, w.Org, hold1);
        Assert.StartsWith(v1 + "|", stamp1, StringComparison.Ordinal);
        Assert.Contains("true", stamp1.Split('|', 2)[1], StringComparison.Ordinal);

        Now = At(5, 4, 9);
        Assert.Equal(PackFileOutcome.Loaded, (await LoadTextAsync(code, RuleFile(StripToHeader(code, "1.0.2", D(5, 4)), reasonCode, allowOverride: false))).Outcome);
        var v2 = await R12Pack.ContentVersionIdAsync(fx, code, "1.0.2");

        Now = At(5, 5, 9);
        await R9Calc.OkAsync(await w.Dana.GetAsync($"{Holds}/{hold1}"), "the first hold reads");
        Assert.Equal(stamp1, await StampAsync(fx, w.Org, hold1));
        Assert.Equal(0L, await AuditAsync(fx, w.Org, R5.HoldUpdated, hold1));
        Assert.Equal(clockVersion, (string?)(await ClockRowAsync(fx, w.Org, clock))["clock_template_version_id"]);

        Now = At(5, 6, 9);
        var hold2 = await HoldOnAsync(fx, w, t102, reason);
        // Developer fix (review R1 item 2b, F1278): a new hold stamps the version pinned at the switch-on (1.0.1; 1.0.2 loaded without a re-switch)
        // and that version's rule (override allowed), not the newer version in force by effective date
        var stamp2 = await StampAsync(fx, w.Org, hold2);
        Assert.StartsWith(v1 + "|", stamp2, StringComparison.Ordinal);
        Assert.False(stamp2.StartsWith(v2 + "|", StringComparison.Ordinal), "the newer version is not stamped without a re-switch");
        Assert.Contains("true", stamp2.Split('|', 2)[1], StringComparison.Ordinal);

        await R9Calc.OkAsync(await R5.RestoreAsync(w.Dana, hold1), "restore the first hold");
        await R9Calc.OkAsync(await R5.ClearAsync(w.Dana, hold1, null, "Yard check done; the snapshot allows an override"), "the first hold's snapshot decides: override allowed");
        await R9Calc.OkAsync(await R5.RestoreAsync(w.Dana, hold2), "restore the second hold");
        // Developer fix (review R1 item 2b, F1278): the second hold's pinned rule (1.0.1) allows the override (was: 409 under 1.0.2's rule)
        await R9Calc.OkAsync(await R5.ClearAsync(w.Dana, hold2, null, "Yard check done; the pinned rule allows an override"), "the second hold's pinned rule allows an override");
    }

    /// <summary>The Fleet header only (no content key) under <paramref name="code"/> and <paramref name="version"/>.</summary>
    private static JsonObject StripToHeader(string code, string version, string? from)
    {
        var root = FleetRoot();
        root["pack"]!["code"] = code;
        var content = Content(root);
        content["version"] = version;
        if (from is not null)
        {
            content["effectiveFrom"] = from;
            content["releasedOn"] = from;
        }

        foreach (var key in content.Select(p => p.Key).ToList())
            if (!PackManifestKeys.Metadata.Contains(key)) content.Remove(key);
        return root;
    }

    [Fact] // FLT-09-AC4: the shipped content is unverified with its reason (GET /packs/content) and the switch-on is not blocked; a 1.0.3 file saying verified without gateRecord is refused; with gateRecord it loads and its content row says verified
    public async Task FLT09_AC4_GivenUnverifiedContent_WhenSwitchedOnAndVerifiedFileLoaded_ThenMarkerAndClosure()
    {
        var w = await WorldAsync(fx, "09a4", At(2, 1, 10, 15)); // the switch-on succeeded: the marker never blocks
        var row = await ContentRowAsync(w.Dana, Pack, ContentVersion);
        Assert.True(row is not null, "GET /packs/content lists fleet 1.0.1");
        Assert.Equal("unverified", R9Calc.S(row, "contentStatus"));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(row, "unverifiedReason")), "the unverified reason is listed");

        var code = NewCode();
        var without = await CopyAsync(code, "1.0.3", ["notices"], r => Content(r)["contentStatus"] = "verified");
        R12Pack.Refused(without, null, "gateRecord");
        var with = await CopyAsync(code, "1.0.3", ["notices"], r =>
        {
            Content(r)["contentStatus"] = "verified";
            Content(r)["gateRecord"] = $"OHC-F4-1 closed {D(4, 10)} by counsel review";
        });
        Assert.True(with.Outcome == PackFileOutcome.Loaded, "with gateRecord it loads: " + R12Pack.Show(with));
        Assert.Equal("verified", R9Calc.S(await ContentRowAsync(w.Dana, code, "1.0.3"), "contentStatus"));
        Assert.True(await JobsAsync(fx, R12Pack.ContentLoaded, code) >= 1, "platform.packcontent.loaded is written");
    }

    [Fact] // FLT-09-AC5: Bravo and an Alpha administrator limited to Depot South reading Alpha's hold on T-101 and the vehicle get the unknown-id 404 (same body); GET /packs/content is served to both without tenant data
    public async Task FLT09_AC5_GivenOtherOrgOrOutOfSite_WhenReadingHoldAndVehicle_Then404AndPlatformContentOnly()
    {
        var w = await WorldAsync(fx, "09a5", At(5, 2, 8));
        var t101 = await VehicleAsync(fx, w, "T-101");
        Now = At(5, 2, 9);
        var hold = await HoldOnAsync(fx, w, t101);
        var bravo = await BravoAsync(fx, "09a5");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (w.X.OutOfSite, "out of site") })
        {
            var unknownHold = await NotFoundAsync(await c.GetAsync($"{Holds}/{Guid.CreateVersion7()}"), "unknown hold");
            Assert.Equal(unknownHold, await NotFoundAsync(await c.GetAsync($"{Holds}/{hold}"), who + " reads the hold"));
            Assert.Equal(await UnknownAssetGetAsync(c), await NotFoundAsync(await c.GetAsync($"{F13.Assets}/{t101}"), who + " reads T-101"));
            var content = await (await c.GetAsync(R12Pack.PacksApi + "/content")).Content.ReadAsStringAsync();
            Assert.DoesNotContain(w.Org.ToString(), content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(hold.ToString(), content, StringComparison.OrdinalIgnoreCase);
        }

        await R9Calc.OkAsync(await bravo.AdminA.GetAsync(R12Pack.PacksApi + "/content"), "Bravo lists platform content");
    }

    [Fact] // FLT-09-AC5 NC1/NC2: Hannah at Depot North reads the hold (200); Dana places a hold on T-101 (201)
    public async Task NC1_FLT09_AC5_GivenInSiteUsers_WhenReadingAndPlacing_ThenServed()
    {
        var w = await WorldAsync(fx, "09a5n", At(5, 2, 8));
        var t101 = await VehicleAsync(fx, w, "T-101");
        var hannah = await HannahAsync(fx, w);
        Now = At(5, 2, 9);
        var hold = await HoldOnAsync(fx, w, t101); // NC2
        await R9Calc.OkAsync(await hannah.Client.GetAsync($"{Holds}/{hold}"), "NC1: Hannah reads the hold");
    }

    [Fact] // FLT-09-AC6: the shipped file again is a no-op; the same version 1.0.1 with one changed word is refused pack_content_changed_in_place (platform.packcontent.refused, own transaction) and the stored hash is unchanged
    public async Task FLT09_AC6_GivenLoadedContent_WhenSameAgainAndChangedInPlace_ThenNoOpAndRefused()
    {
        await LoadShippedAsync(fx);
        var again = await R12Pack.Loader().LoadFolderAsync(FleetFolder);
        Assert.All(again.Files, f => Assert.Equal(PackFileOutcome.Unchanged, f.Outcome));
        var sha = await R12Pack.ShaAsync(fx, Pack, ContentVersion);
        Assert.Equal(R12Pack.Sha(FleetFile), sha);

        var refusedBefore = await JobsAsync(fx, R12Pack.ContentRefused, Pack);
        var root = FleetRoot();
        Content(root)["summary"] = ((string?)Content(root)["summary"] ?? "Fleet") + " changed";
        var o = await LoadTextAsync(Pack, root.ToJsonString());
        R12Pack.Refused(o, ChangedInPlace);
        Assert.Equal(refusedBefore + 1, await JobsAsync(fx, R12Pack.ContentRefused, Pack));
        Assert.Equal(sha, await R12Pack.ShaAsync(fx, Pack, ContentVersion));
    }
}
