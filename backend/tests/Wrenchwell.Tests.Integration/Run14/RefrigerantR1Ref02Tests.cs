using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1, REF-02 (red first): pack content is data. The advisory reads the rule-set version in force on its date (Q3: a far-scenario
/// version 900 is set-up SQL), the Parts 82 and 84 standards-text tripwire (planted files through the loader), the unverified status, and the
/// adopt-newer-content action (preview hash, adopt, guards, replay, concurrency, failing audit writer) on an hvac-shaped copy (Q2). REF-02-AC2
/// (a running provisional clock keeps its version through an adopt) needs the provisional port: RefrigerantR1ProvisionalPortTests.
/// </summary>
public sealed class RefrigerantR1Ref02Tests(TestDatabase fx)
{
    private static decimal Num(JsonNode? n, string key) => decimal.Parse(R9Calc.S(n, key) ?? "-1", CultureInfo.InvariantCulture);

    [Fact] // REF-02-AC1: weight threshold 15 (version 1) and a newer version 20 effective 1 July: an 18 lb appliance passes on 15 June and fails on 5 July, each answer naming its version; neither says "applies"
    public async Task REF02_AC1_GivenNewerRuleSetVersion_WhenAdvisoryReadEitherSide_ThenThresholdOfTheDate()
    {
        await RuleVersionAsync(fx, Rule84, 900, Date(7, 1, 6), Date(3, 1), "weight_threshold_lb", number: 20m);
        var w = await WorldAsync(fx, "02a1", At(3, 1, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await SetAttrOkAsync(w.Dana, a, FullCharge, "18", Dy(1, 1));

        var june = await AdvisoryOkAsync(w.Dana, a, Dy(6, 15, 6));
        var july = await AdvisoryOkAsync(w.Dana, a, Dy(7, 5, 6));
        var wJune = CheckOf(Set(june, "84_106"), "weight");
        var wJuly = CheckOf(Set(july, "84_106"), "weight");
        Assert.Equal("pass", R9Calc.S(wJune, "state"));
        Assert.Equal(15m, Num(wJune, "threshold"));
        Assert.Equal("fail", R9Calc.S(wJuly, "state"));
        Assert.Equal(20m, Num(wJuly, "threshold"));
        Assert.NotEqual(wJune?["source"]?.ToJsonString(), wJuly?["source"]?.ToJsonString()); // each names its version, effective date and citation
        Assert.Contains("900", wJuly?["source"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        NoClaim(june.ToJsonString() + july.ToJsonString(), "the advisory");
    }

    /// <summary>A minimal planted pack (one notice; optional rule set) for the tripwire.</summary>
    private static string Planted(string code, string statement, string? ruleValueJson = null)
    {
        var from = Dy(1, 15);
        var content = new JsonObject
        {
            ["version"] = "1.0.0", ["citation"] = "40 CFR 84.106(c); counsel to confirm", ["effectiveFrom"] = from, ["releasedOn"] = from, ["summary"] = "QA planted tripwire file",
            ["notices"] = new JsonArray
            {
                new JsonObject
                {
                    ["code"] = code + "_notice", ["family_pack_code"] = code, ["version"] = 1, ["effective_from"] = from, ["citation"] = "40 CFR 82.157; 84.106", ["text_status"] = "placeholder",
                    ["body"] = "Notice text supplied by the licensee or counsel.",
                    ["statements"] = new JsonArray { new JsonObject { ["code"] = "qa_statement", ["text"] = statement, ["counsel_to_confirm"] = true } },
                },
            },
        };
        if (ruleValueJson is not null)
        {
            content["ruleSets"] = JsonNode.Parse($$"""
                [ { "name": "{{code}}.rule.threshold", "version": 1, "citation": "40 CFR 84.106(c); counsel to confirm", "effectiveFrom": "{{from}}",
                    "values": [ { "key": "weight_threshold_lb", "kind": {{ruleValueJson}}, "citation": "40 CFR 84.106(c)" } ] } ]
                """);
        }

        return new JsonObject { ["pack"] = new JsonObject { ["code"] = code, ["name"] = "QA planted " + code, ["version"] = "1.0.0" }, ["content"] = content }.ToJsonString();
    }

    [Fact] // REF-02-AC3: "Repair within 30 days under 84.106(d)" in a statement is refused with file, path and the message, writing platform.packcontent.refused; the same reference only in citation with a JSON number 15 loads; a string "82.157" in a value is refused; Safety and Fleet still load
    public async Task REF02_AC3_GivenPlantedFiles_WhenLoaded_ThenTripwireOutsideCitationOnly()
    {
        var bad = NewCode();
        var refused = await F13.LoadTextAsync(bad, Planted(bad, "Repair within 30 days under 84.106(d)"));
        R12Pack.Refused(refused, null, "carries a Part 82 or 84 section reference outside a citation", "statements[0].text");
        Assert.True(await R12Pack.JobsAsync(fx, R12Pack.ContentRefused, bad) >= 1, "platform.packcontent.refused is written");

        var good = NewCode();
        var loaded = await F13.LoadTextAsync(good, Planted(good, "Wrenchwell records what your technicians enter.", "\"number\", \"value\": 15"));
        Assert.True(loaded.Outcome == PackFileOutcome.Loaded, "the reference only in citation and a JSON number load: " + R12Pack.Show(loaded));

        var text = NewCode();
        var numeric = await F13.LoadTextAsync(text, Planted(text, "Wrenchwell records what your technicians enter.", "\"text\", \"value\": \"82.157\""));
        R12Pack.Refused(numeric, null, "carries a Part 82 or 84 section reference outside a citation");

        foreach (var folder in new[] { R12Pack.ShippedFolder, F13.FleetFolder })
        {
            var report = await R12Pack.Loader().LoadFolderAsync(folder);
            Assert.All(report.Files, f => Assert.True(f.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged, "the shipped file still loads: " + R12Pack.Show(f)));
        }
    }

    [Fact] // REF-02-AC4 (integration half): GET /packs/content answers hvac 1.0.0 as unverified with its reason; a verified copy without a gateRecord is refused
    public async Task REF02_AC4_GivenShippedFile_WhenContentReadAndVerifiedCopyLoaded_ThenUnverifiedAndGateRequired()
    {
        var w = await WorldAsync(fx, "02a4", At(3, 1, 9));
        var row = await F13.ContentRowAsync(w.Dana, Pack, ContentVersion);
        Assert.True(row is not null, "GET /packs/content lists hvac_refrigerant " + ContentVersion);
        Assert.Equal("unverified", R9Calc.S(row, "contentStatus"));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(row, "unverifiedReason")), "the unverified reason is answered for the admin chip");

        var code = NewCode();
        var verified = await CopyAsync(code, "1.0.1", ["notices"], root =>
        {
            Content(root)["contentStatus"] = "verified";
            Content(root).Remove("unverifiedReason");
            Content(root).Remove("gateRecord");
        });
        R12Pack.Refused(verified, null, "gateRecord");
    }

    // ================================================================================================ adopt (spec 3.2, 4.2)

    /// <summary>The newer copy content: one more protected field on the class and one more serviced-part value (REF-02-AC2 shape).</summary>
    private static void June(JsonObject root)
    {
        var cfg = ClassConfig(root);
        (cfg["protected_fields"] as JsonArray)!.Add("safety_critical");
        var parts = Items(root, "config_lists").First(l => (string?)l["code"] == PartsList);
        (parts["values"] as JsonArray)!.Add(new JsonObject { ["code"] = "accumulator", ["label"] = "Accumulator" });
    }

    private async Task<(W W, string Code, Guid V2)> AdoptWorldAsync(string key, bool alsoPlant2 = false)
    {
        var (w, code) = await CopyWorldAsync(fx, key, At(3, 1, 9), alsoPlant2: alsoPlant2);
        var v2 = await NewerCopyAsync(fx, code, "1.0.2", Dy(6, 20), June);
        Now = At(6, 21, 9);
        return (w, code, v2);
    }

    private static async Task<string> HashAsync(ApiClient c, W w, Guid v2)
    {
        var p = await R9Calc.OkAsync(await PreviewAsync(c, w.PackId, w.Plant1, v2), "adopt preview");
        var hash = R9Calc.S(p, "previewHash");
        Assert.False(string.IsNullOrWhiteSpace(hash), "the preview answers a previewHash: " + p.ToJsonString());
        return hash!;
    }

    private Task<string> ClassConfigTextAsync(W w) =>
        fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(pack_config::text, '') FROM app.asset_class WHERE pack_item_code = @c", ("c", ClassCode)));

    private Task<long> PartValuesAsync(W w) =>
        fx.CountAsync(w.Org, "SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id WHERE l.code = @l", ("l", PartsList));

    [Fact] // REF-02-AC5: Lena (Plant 2 only) org-scope adopt 403; a Technician preview 403; Bravo preview of Alpha's site 404; an API key 403 person-only with adopt_refused; an edited hash 409 preview_stale with the refusal row; 1.0.1 is 422 version_not_newer; the adopt 200 once, five resends 200 with no second row, a new operation id 409 already_on_version
    public async Task REF02_AC5_GivenGuards_WhenAdoptAttempted_ThenEachRefusedAndOneAdopt()
    {
        var (w, code, v2) = await AdoptWorldAsync("02a5", alsoPlant2: true);
        var tomas = await TomasAsync(fx, w);
        var bravo = await BravoAsync(fx, "02a5");
        var hash = await HashAsync(w.Ines, w, v2);

        Assert.Equal(HttpStatusCode.Forbidden, (await AdoptAsync(w.Lena, w.PackId, AdoptBody(null, v2, hash))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PreviewAsync(tomas.Client, w.PackId, w.Plant1, v2)).StatusCode);
        await SameNotFoundAsync(() => PreviewAsync(bravo.AdminA, w.PackId, Guid.CreateVersion7(), v2), () => PreviewAsync(bravo.AdminA, w.PackId, w.Plant1, v2), "Bravo previews Alpha's site");

        // QA fix after run 1 (spec-accuracy): a service account cannot hold configuration.edit (422 scopes), so the key is refused 403 by the
        // route before the person-only guard; regulated_action_person_only and its adopt_refused row are not reachable through an API key
        var key = await KeyClientAsync(fx, w, "assets.view"); // QA fix after run 2: no configuration scope can be held by a service account
        Assert.Equal(HttpStatusCode.Forbidden, (await KeySendAsync(key, HttpMethod.Post, $"{PacksApi}/{w.PackId}/content/adopt", AdoptBody(w.Plant1, v2, hash))).StatusCode);
        Assert.Equal(0L, await AuditAsync(fx, w.Org, Adopted));
        await R9Calc.RefusedAsync(await AdoptAsync(w.Ines, w.PackId, AdoptBody(w.Plant1, v2, hash[..^1] + (hash[^1] == '0' ? '1' : '0'))), 409, PreviewStale, null, "an edited hash");
        Assert.Equal(1L, await AuditAsync(fx, w.Org, AdoptRefused));
        var v1 = await R12Pack.ContentVersionIdAsync(fx, code, "1.0.1");
        await R9Calc.RefusedAsync(await AdoptAsync(w.Ines, w.PackId, AdoptBody(w.Plant1, v1, hash)), 422, VersionNotNewer, null, "adopt to the pinned version");
        Assert.Equal(0L, await AuditAsync(fx, w.Org, Adopted));

        var op = Guid.NewGuid().ToString();
        var first = await R9Calc.OkAsync(await AdoptAsync(w.Ines, w.PackId, AdoptBody(w.Plant1, v2, hash), op), "the adopt");
        for (var i = 0; i < 5; i++)
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(first, await R9Calc.OkAsync(await AdoptAsync(w.Ines, w.PackId, AdoptBody(w.Plant1, v2, hash), op), "a resend")),
                "a resend answers the first body (QA fix after run 3: compared as JSON, the stored replay body keeps jsonb key order)");
        Assert.Equal(1L, await AuditAsync(fx, w.Org, Adopted));
        await R9Calc.RefusedAsync(await AdoptAsync(w.Ines, w.PackId, AdoptBody(w.Plant1, v2, hash)), 409, AlreadyOnVersion, null, "a new operation id");
        Assert.EndsWith("|on|" + v2, Assert.Single(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1)), StringComparison.Ordinal);
        Assert.Contains("safety_critical", await ClassConfigTextAsync(w), StringComparison.Ordinal);
        await F13.PackListValueAsync(fx, w.Org, PartsList, "accumulator");
    }

    [Fact] // REF-02-AC5 NC1/NC2: Ines previews (200); a Bravo administrator previews Bravo's own pack state (200)
    public async Task NC1_REF02_AC5_GivenOwnOrg_WhenPreviewing_ThenServed()
    {
        var (w, code, v2) = await AdoptWorldAsync("02a5n");
        await R9Calc.OkAsync(await PreviewAsync(w.Ines, w.PackId, w.Plant1, v2), "NC1: Ines previews");
        var keep = Now;
        var b = await CtxAsync(fx, "r14b-02a5n", At(3, 1, 9));
        var root = HvacRoot();
        foreach (var n in Items(root, "notices")) n["family_pack_code"] = code;
        await SwitchOnAsync(b, w.PackId, b.South, root);
        Now = keep;
        await R9Calc.OkAsync(await PreviewAsync(b.AdminA, w.PackId, b.South, v2), "NC2: Bravo previews its own pack state");
    }

    [Fact] // REF-02-AC6: two administrators adopting with the same valid hash at once: exactly one succeeds, the other is 409 already_on_version or preview_stale, one adopted row; with the adopted audit refused nothing changes (switch row, class, lists)
    public async Task REF02_AC6_GivenSameHash_WhenAdoptsRaceAndAuditFails_ThenOneWinsAndRollback()
    {
        var (w, _, v2) = await AdoptWorldAsync("02a6");
        var hash = await HashAsync(w.Dana, w, v2);
        var both = await Task.WhenAll(AdoptAsync(w.Dana, w.PackId, AdoptBody(w.Plant1, v2, hash)), AdoptAsync(w.Ines, w.PackId, AdoptBody(w.Plant1, v2, hash)));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        var loser = both.Single(r => !r.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        var text = await TextAsync(loser);
        Assert.True(text.Contains(AlreadyOnVersion, StringComparison.Ordinal) || text.Contains(PreviewStale, StringComparison.Ordinal), text);
        Assert.Equal(1L, await AuditAsync(fx, w.Org, Adopted));

        var (w2, _, v22) = await AdoptWorldAsync("02a6r");
        var hash2 = await HashAsync(w2.Dana, w2, v22);
        var rows = await R12Pack.OpenRowsAsync(fx, w2.Org, w2.PackId, w2.Plant1);
        var cfg = await ClassConfigTextAsync(w2);
        var parts = await PartValuesAsync(w2);
        var res = await R9Calc.WithAuditRefusedAsync(fx, w2.Org, Adopted, () => AdoptAsync(w2.Dana, w2.PackId, AdoptBody(w2.Plant1, v22, hash2)));
        Assert.False(res.IsSuccessStatusCode, $"the adopt fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(rows, await R12Pack.OpenRowsAsync(fx, w2.Org, w2.PackId, w2.Plant1));
        Assert.Equal(cfg, await ClassConfigTextAsync(w2));
        Assert.Equal(parts, await PartValuesAsync(w2));
    }
}
