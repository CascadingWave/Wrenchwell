using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R1, HCF-07 (pack rules are data, REUSE of the Run 12 loader and the Run 14 adopt) and the loader half of HCF-08 and HCF-11 (two new
/// tripwires outside citation, the class item key parent, the pack_config key expected_flags), driven through the real loader on
/// healthcare-shaped copies (H2). DISCLOSED DEVIATION (ruling RS-17, stricter than HCF-08-AC3): ANY NFPA number outside a citation is refused,
/// including the bare edition naming "NFPA 99 and NFPA 101, 2012 editions"; the same string inside citation is accepted. HCF-08-AC2's fourth
/// planted manifest (a pm_definitions item with interval_value) is a structure-test finding (HealthcarePackStructureOnlyTests), not a loader
/// refusal: Safety, Fleet and HVAC ship intervals, so the loader cannot refuse one for every pack.
/// </summary>
public sealed class HealthcareR1ContentTests(TestDatabase fx)
{
    private static JsonObject FirstStatement(JsonObject root) => (Items(root, "notices")[0]["statements"] as JsonArray)!.OfType<JsonObject>().First();

    private static JsonObject ClassItem(JsonObject root, string code, string suffix) =>
        Items(root, "asset_classes").First(c => ((string?)c["code"])?.EndsWith(suffix, StringComparison.Ordinal) == true && ((string?)c["code"])!.StartsWith(code, StringComparison.Ordinal));

    // ============================================================================ HCF-07

    [Fact] // HCF-07-AC1: the shipped file loads as 1.0.0, unverified, with a citation, an effective date and an unverifiedReason naming the three gates (official text read, editions confirmed, practitioner review); GET /packs/content lists it unverified
    public async Task HCF07_AC1_GivenShippedFile_WhenLoaded_ThenOneUnverifiedVersionWithGates()
    {
        var w = await WorldAsync(fx, "07a1");
        Assert.Equal(1L, await R12Pack.OwnerAsync<long>(fx,
            "SELECT count(*) FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id WHERE p.code = @c AND v.version = @v", ("c", Pack), ("v", ContentVersion)));
        var content = Content(Root());
        Assert.Equal("unverified", (string?)content["contentStatus"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)content["citation"]), "a citation");
        Assert.False(string.IsNullOrWhiteSpace((string?)content["effectiveFrom"]), "an effective date");
        Assert.True((bool?)content["strictCitations"] == true, "strictCitations");
        Assert.Equal(StarterLabel, (string?)content["starterLabel"]);
        var reason = ((string?)content["unverifiedReason"] ?? string.Empty).ToLowerInvariant();
        Assert.True((reason.Contains("e-cfr", StringComparison.Ordinal) || reason.Contains("official", StringComparison.Ordinal)) && reason.Contains("edition", StringComparison.Ordinal)
            && reason.Contains("practitioner", StringComparison.Ordinal), "the unverified reason names the three release gates: " + reason);
        var row = await F13.ContentRowAsync(w.Dana, Pack, ContentVersion);
        Assert.True(row is not null, "GET /packs/content lists healthcare 1.0.0");
        Assert.Equal("unverified", R9Calc.S(row, "contentStatus"));
    }

    [Fact] // HCF-07-AC2: switch-on pins 1.0.0; a 1.0.1 with layout version 2 adopted applies to new records only; the open record keeps layout 1; one config.pack_content.adopted row
    public async Task HCF07_AC2_GivenOpenRecord_WhenNewerLayoutAdopted_ThenOpenRecordKeepsLayout()
    {
        var w = await CopyWorldAsync(fx, "07a2");
        var type = RecordType(w, Edition);
        var doc = await DocumentAsync(fx, w, "Life safety edition memo");
        var first = await RecordAsync(w.Ines, Body(type, w.Plant1, "Edition 2012", EditionFields(w.Plant1, "nfpa_101", "2012", doc, Dy(1, 1))), "the open record under layout 1");
        Assert.Equal(1, (int?)(await GetRecordAsync(w.Ines, first))["layoutVersion"]);

        var later = Dy(6, 1);
        var o = await LoadCopyAsync(w.Code, "1.0.1", r =>
        {
            Content(r).Remove("notices"); // a newer copy ships no notices (the Run 14 Q2 rule)
            foreach (var l in Items(r, "record_layouts").Where(l => (string?)l["record_type_code"] == type)) l["layout_version"] = 2;
        }, later);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, "the 1.0.1 copy loads: " + R12Pack.Show(o));
        var v2 = await R12Pack.ContentVersionIdAsync(fx, w.Code, "1.0.1");
        Now = At(6, 2, 9);
        var preview = await R9Calc.OkAsync(await Run14.R14.PreviewAsync(w.Ines, w.PackId, w.Plant1, v2), "adopt preview");
        await R9Calc.OkAsync(await Run14.R14.AdoptAsync(w.Ines, w.PackId, Run14.R14.AdoptBody(w.Plant1, v2, R9Calc.S(preview, "previewHash"), "Adopt the June content")), "adopt 1.0.1");

        Assert.Equal(1L, await AuditAsync(fx, w, Adopted));
        Assert.Equal(1, (int?)(await GetRecordAsync(w.Ines, first))["layoutVersion"]);
        var second = await RecordAsync(w.Ines, Body(type, w.Plant1, "Edition 2018", EditionFields(w.Plant1, "nfpa_101", "2018", doc, Dy(6, 2))), "a new record after the adopt");
        Assert.Equal(2, (int?)(await GetRecordAsync(w.Ines, second))["layoutVersion"]);
    }

    [Fact] // HCF-07-AC3 (negative): the same version with other bytes is refused pack_content_changed_in_place and stores nothing
    public async Task HCF07_AC3_GivenLoadedVersion_WhenChangedBytes_ThenRefusedInPlace()
    {
        var code = NewCode();
        var o = await LoadCopyAsync(code, "1.0.0");
        Assert.True(o.Outcome == PackFileOutcome.Loaded, R12Pack.Show(o));
        var refused = await LoadCopyAsync(code, "1.0.0", r => Content(r)["summary"] = "Edited in place (QA)");
        R12Pack.Refused(refused, ChangedInPlace);
        Assert.Equal(1L, await R12Pack.ContentVersionsAsync(fx, code));
    }

    [Fact] // HCF-07-AC4 (cross-org): a Bravo administrator previewing an adopt on Alpha's site answers the unknown-id 404; control: the Alpha administrator 200
    public async Task HCF07_AC4_GivenOtherOrg_WhenAdoptPreview_Then404SameBody()
    {
        var w = await CopyWorldAsync(fx, "07a4");
        var later = Dy(6, 1);
        var o = await LoadCopyAsync(w.Code, "1.0.1", r => Content(r).Remove("notices"), later);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, R12Pack.Show(o));
        var v2 = await R12Pack.ContentVersionIdAsync(fx, w.Code, "1.0.1");
        Now = At(6, 2, 9); // QA self-correction (item 1): the site's today is on or after the newer version's effectiveFrom (else 422 version_not_effective)
        var b = await BravoWorldAsync(fx, "07a4");
        await SameNotFoundAsync(() => Run14.R14.PreviewAsync(b.Dana, w.PackId, Guid.CreateVersion7(), v2), () => Run14.R14.PreviewAsync(b.Dana, w.PackId, w.Plant1, v2),
            "Bravo previews an adopt at Alpha's Plant 1");
        await R9Calc.OkAsync(await Run14.R14.PreviewAsync(w.Ines, w.PackId, w.Plant1, v2), "control: Ines previews");
    }

    [Fact] // HCF-07-AC5: the adopt sent three times with one operation id answers 200 each time and writes one adopted row (as built: a new operation id would be 409 already_on_version)
    public async Task HCF07_AC5_GivenAdopt_WhenReplayed_ThenOneRow()
    {
        var w = await CopyWorldAsync(fx, "07a5");
        var o = await LoadCopyAsync(w.Code, "1.0.1", r => Content(r).Remove("notices"), Dy(6, 1));
        Assert.True(o.Outcome == PackFileOutcome.Loaded, R12Pack.Show(o));
        var v2 = await R12Pack.ContentVersionIdAsync(fx, w.Code, "1.0.1");
        Now = At(6, 2, 9);
        var hash = R9Calc.S(await R9Calc.OkAsync(await Run14.R14.PreviewAsync(w.Ines, w.PackId, w.Plant1, v2), "preview"), "previewHash");
        var op = Guid.NewGuid().ToString();
        for (var i = 0; i < 3; i++) await R9Calc.OkAsync(await Run14.R14.AdoptAsync(w.Ines, w.PackId, Run14.R14.AdoptBody(w.Plant1, v2, hash), op), $"adopt send {i + 1}");
        Assert.Equal(1L, await AuditAsync(fx, w, Adopted));
    }

    // ============================================================================ HCF-08 (loader half)

    public static TheoryData<string, string> Planted() => new()
    {
        { "see 482.41(b)(8) for the limit", "482" },
        { "NFPA 101 section 19.7.3", "NFPA" },
        { "NFPA 99 and NFPA 101, 2012 editions, as named in the retrieved copy; confirm current", "NFPA" }, // HCF-08-AC3 under RS-17 (disclosed deviation): refused
    };

    [Theory] // HCF-08-AC2 / HCF-08-AC3 (RS-17): a statement carrying 482.x or any NFPA number outside citation is refused at its path; the same text inside citation loads
    [MemberData(nameof(Planted))]
    public async Task HCF08_AC2_GivenPlantedStandardsText_WhenLoaded_ThenRefusedOutsideCitationOnly(string text, string marker)
    {
        var refused = await LoadCopyAsync(NewCode(), "1.0.0", r => FirstStatement(r)["text"] = text);
        R12Pack.Refused(refused, null, "statements[0].text");
        Assert.Contains(refused.Problems, p => p.Path.Contains("statements[0].text", StringComparison.Ordinal) && p.Message.Contains("citation", StringComparison.OrdinalIgnoreCase));
        _ = marker;

        var ok = await LoadCopyAsync(NewCode(), "1.0.0", r => Items(r, "notices")[0]["citation"] = text);
        Assert.True(ok.Outcome == PackFileOutcome.Loaded, $"inside citation the text is accepted: {R12Pack.Show(ok)}");
    }

    [Fact] // HCF-08-AC2: a 401-character string outside citation is refused at its path
    public async Task HCF08_AC2_GivenLongString_WhenLoaded_ThenRefused()
    {
        var refused = await LoadCopyAsync(NewCode(), "1.0.0", r => FirstStatement(r)["text"] = new string('x', 401));
        R12Pack.Refused(refused, null, "statements[0].text", "400");
    }

    // ============================================================================ HCF-11 (loader half: parent, expected_flags)

    [Fact] // HCF-11 loader rule: a class parent naming no class code of the same file is refused at its path
    public async Task HCF11_Loader_GivenUnknownParent_WhenLoaded_ThenRefusedWithPath()
    {
        var code = NewCode();
        var refused = await LoadCopyAsync(code, "1.0.0", r => ClassItem(r, code, "_sprinkler_system")["parent"] = code + "_no_such_group");
        R12Pack.Refused(refused, null, ".parent");
    }

    [Fact] // HCF-11 loader rule: two classes naming each other as parent (a cycle) are refused at a parent path
    public async Task HCF11_Loader_GivenParentCycle_WhenLoaded_ThenRefused()
    {
        var code = NewCode();
        var refused = await LoadCopyAsync(code, "1.0.0", r =>
        {
            ClassItem(r, code, "_life_safety_equipment")["parent"] = code + "_sprinkler_system";
            ClassItem(r, code, "_sprinkler_system")["parent"] = code + "_life_safety_equipment";
        });
        R12Pack.Refused(refused, null, ".parent");
    }

    [Fact] // HCF-11 loader rule: pack_config expected_flags naming a flag the pack does not define is refused at its path; the shipped value (the pack's own flag) loads
    public async Task HCF11_Loader_GivenUnknownExpectedFlag_WhenLoaded_ThenRefused()
    {
        var code = NewCode();
        var refused = await LoadCopyAsync(code, "1.0.0", r => ClassItem(r, code, "_sprinkler_system")["pack_config"]!["expected_flags"] = new JsonArray("qa.no_such_flag"));
        R12Pack.Refused(refused, null, "expected_flags");
        var ok = await LoadCopyAsync(NewCode(), "1.0.0");
        Assert.True(ok.Outcome == PackFileOutcome.Loaded, "control: the healthcare-shaped copy with its own expected flag loads: " + R12Pack.Show(ok));
    }
}
