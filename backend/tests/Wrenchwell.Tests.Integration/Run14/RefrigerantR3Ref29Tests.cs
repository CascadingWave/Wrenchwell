using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R3, REF-29 (red first, PARTIAL; RR12, RC2, RC5, F1332, F1333): the ref84.* clock templates are content: provisioned at switch-on with
/// their kind, cap, fixed date, variant length, pause rule, citation and effective date 2026-01-01 and an unverified counting status; the
/// manifest refuses an uncited item, a fixed_date item with a value, an unknown successor or start event and an unknown key (file and path);
/// a changed length in newer content becomes a NEW version through the adopt (clocks.template.versioned, F1345) and never moves a running
/// clock; isolation and idempotent switch-on and adopt. Adopt worlds use an hvac-shaped copy (R1 Q2).
/// </summary>
public sealed class RefrigerantR3Ref29Tests(TestDatabase fx)
{
    private static string Effective => (string?)Item(HvacRoot(), "clock_templates", Repair)["effective_from"] ?? "2026-01-01";

    [Fact] // REF-29-AC1: Dana's template list shows every ref84 template with its length and unit, citation, effective date 2026-01-01 and the unverified status
    public async Task REF29_AC1_GivenPackOn_WhenTemplatesListed_ThenRef84WithCitationEffectiveUnverified()
    {
        var w = await WorldAsync(fx, "329a1", At(3, 1, 9));
        var list = await R9Calc.ListAsync(w.Dana, Templates);
        foreach (var code in Ref84)
        {
            var t = list.FirstOrDefault(x => R9Calc.S(x, "code") == code);
            Assert.True(t is not null, $"spec 2.2: template {code} is provisioned and listed: {string.Join(", ", list.Select(x => R9Calc.S(x, "code")))}");
            var detail = await GetTemplateAsync(w.Dana, R9Calc.Id(t));
            var text = detail.ToJsonString();
            Assert.Contains("2026-01-01", text, StringComparison.Ordinal);
            Assert.Contains("unverified", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("CFR", text, StringComparison.Ordinal); // the citation
        }
    }

    [Fact] // REF-29-AC1 negative: a ref84 item without citation (and one without effective_from) is refused at load with the file and the item path
    public async Task REF29_AC1_GivenUncitedTemplate_WhenLoaded_ThenRefusedWithPath()
    {
        _ = await LoadShippedAsync(fx);
        foreach (var key in new[] { "citation", "effective_from" })
        {
            var o = await CopyAsync(NewCode(), "1.0.1", change: root => Item(root, "clock_templates", Repair).Remove(key));
            Assert.Equal(PackFileOutcome.Refused, o.Outcome);
            Assert.Contains(o.Problems, p => p.Path.Contains("clock_templates[", StringComparison.Ordinal));
        }
    }

    [Fact] // REF-29-AC2: the version rows: chronic_report fixed_date 1 Mar (ald_install_legacy 1 Jan), extension_cap_components capped cap 180 anchor start, repair variant_length 120 and the pause and resume codes with their payload filters (F1335)
    public async Task REF29_AC2_GivenSwitchOn_WhenVersionsRead_ThenKindsCapsVariantAndPauseRule()
    {
        var w = await WorldAsync(fx, "329a2", At(3, 1, 9));
        var chronic = Assert.Single(await VersionsAsync(fx, w.Org, ChronicReport)).Split('|');
        Assert.Equal(["fixed_date", "3", "1"], [chronic[1], chronic[6], chronic[7]]);
        var legacy = Assert.Single(await VersionsAsync(fx, w.Org, AldInstallLegacy)).Split('|');
        Assert.Equal(["fixed_date", "1", "1"], [legacy[1], legacy[6], legacy[7]]);
        var cap = Assert.Single(await VersionsAsync(fx, w.Org, CapComponents)).Split('|');
        Assert.Equal(["capped", "180", "start"], [cap[1], cap[4], cap[5]]);
        var repair = Assert.Single(await VersionsAsync(fx, w.Org, Repair)).Split('|');
        Assert.Equal(["duration", "days", "30", "120", PauseCode, ResumeCode], [repair[1], repair[2], repair[3], repair[8], repair[9], repair[10]]);
        Assert.Contains("mothballed", repair[11], StringComparison.Ordinal);
        Assert.Contains("add", repair[12], StringComparison.Ordinal);
        Assert.Equal(Effective, repair[13]);
    }

    [Fact] // REF-29-AC2 negative: a fixed_date item that also sets value is refused at load
    public async Task REF29_AC2_GivenFixedDateWithValue_WhenLoaded_ThenRefused()
    {
        _ = await LoadShippedAsync(fx);
        var o = await CopyAsync(NewCode(), "1.0.1", change: root => Item(root, "clock_templates", ChronicReport)["value"] = 30);
        Assert.Equal(PackFileOutcome.Refused, o.Outcome);
        Assert.Contains(o.Problems, p => p.Path.Contains("value", StringComparison.Ordinal) || p.Message.Contains("value", StringComparison.Ordinal));
    }

    [Fact] // REF-29-AC3: a running ref84.repair clock started 15 Jun on version 1 (30 days); content v2 sets 25 days from 1 Jul; the adopt adds version 2 once (clocks.template.versioned), the clock keeps version 1 and its due, a second adopt adds no third version
    public async Task REF29_AC3_GivenRunningClock_WhenNewerLengthAdopted_ThenNewVersionClockUnmoved()
    {
        var (w, code) = await CopyWorldAsync(fx, "329a3", At(3, 1, 9));
        var clock = await HandClockAsync(fx, w, Repair, At(6, 15, 10));
        var before = await ClockRowAsync(fx, w.Org, clock);
        var v2 = await NewerClockCopyAsync(fx, code, Repair, Dy(6, 20), i => { i["value"] = 25; i["effective_from"] = Dy(7, 1); });
        Now = At(6, 21, 9);
        Assert.True((await AdoptVersionAsync(w, v2)).IsSuccessStatusCode, "the adopt");
        var versions = await VersionsAsync(fx, w.Org, Repair);
        Assert.Equal(2, versions.Count);
        Assert.Equal(["2", "25", Dy(7, 1)], [versions[1].Split('|')[0], versions[1].Split('|')[3], versions[1].Split('|')[13]]);
        Assert.Equal(1L, await AuditAsync(fx, w.Org, TemplateVersioned, await TemplateIdAsync(fx, w.Org, Repair)));
        var after = await ClockRowAsync(fx, w.Org, clock);
        Assert.Equal([(string?)before["clock_template_version"]?.ToJsonString(), (string?)before["due_local_date"]], [(string?)after["clock_template_version"]?.ToJsonString(), (string?)after["due_local_date"]]);
        Assert.Equal(Dy(7, 15), (string?)after["due_local_date"]);
        await RepeatAdoptAsync(w, v2); // H12 disclosed: the repeat is refused version_not_newer (as built)
        Assert.Equal(2, (await VersionsAsync(fx, w.Org, Repair)).Count);
    }

    [Fact] // REF-29-AC4: next_template_code naming no template, a start_event_code outside the allow-list and an unknown key "lenght" are each refused with the path and key; no template row is written
    public async Task REF29_AC4_GivenBadItems_WhenLoaded_ThenRefusedWithKey()
    {
        _ = await LoadShippedAsync(fx);
        (string Key, Action<JsonObject> Change)[] cases =
        [
            ("next_template_code", i => i["next_template_code"] = "ref84.does_not_exist"),
            ("start_event_code", i => i["start_event_code"] = "qa_not_registered"),
            ("lenght", i => i["lenght"] = 30),
        ];
        foreach (var (key, change) in cases)
        {
            var copy = NewCode();
            var o = await CopyAsync(copy, "1.0.1", change: root => change(Item(root, "clock_templates", Repair)));
            Assert.True(o.Outcome == PackFileOutcome.Refused, $"{key}: refused: {R12Pack.Show(o)}");
            Assert.Contains(o.Problems, p => p.Path.Contains("clock_templates[", StringComparison.Ordinal) && (p.Path.Contains(key, StringComparison.Ordinal) || p.Message.Contains(key, StringComparison.Ordinal)));
            Assert.Equal(0L, await R12Pack.OwnerAsync<long>(fx, "SELECT count(*) FROM platform.pack WHERE code = @c AND EXISTS (SELECT 1 FROM platform.pack_content_version v WHERE v.pack_id = platform.pack.id)", ("c", copy)));
        }
    }

    [Fact] // REF-29-AC5: Bravo without the pack sees no ref84 template and the impact read of ref84.repair is 404; Alpha's administrator sees them (NC1); switching Bravo on creates Bravo's own rows only (NC2)
    public async Task REF29_AC5_GivenBravoWithoutPack_WhenListing_ThenNoneThenOwnRows()
    {
        var w = await WorldAsync(fx, "329a5", At(3, 1, 9));
        var bravo = await WorldAsync(fx, "329a5b", At(3, 1, 9), packOn: false);
        Assert.DoesNotContain(await R9Calc.ListAsync(bravo.Dana, Templates), t => (R9Calc.S(t, "code") ?? string.Empty).StartsWith("ref84.", StringComparison.Ordinal));
        Is(await bravo.Dana.GetAsync(ImpactPath(Repair, "2")), HttpStatusCode.NotFound, "Bravo's impact read");
        Assert.Contains(await R9Calc.ListAsync(w.Dana, Templates), t => R9Calc.S(t, "code") == Repair); // NC1
        var alphaRows = await fx.CountAsync(w.Org, "SELECT count(*) FROM app.clock_template WHERE code LIKE 'ref84.%'");
        await SwitchOnAsync(bravo.X, bravo.PackId, bravo.Plant1, HvacRoot());
        Assert.Equal(alphaRows, await fx.CountAsync(bravo.Org, "SELECT count(*) FROM app.clock_template WHERE code LIKE 'ref84.%'"));
        Assert.Equal(alphaRows, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.clock_template WHERE code LIKE 'ref84.%'")); // NC2
    }

    [Fact] // REF-29-AC6: the switch-on twice (Plant 2) and two administrators adopting v2 at once: each code once, version 2 once, the loser answered without an error and no duplicate audit row
    public async Task REF29_AC6_GivenRepeatSwitchAndRacingAdopts_WhenDone_ThenOnceEach()
    {
        var (w, code) = await CopyWorldAsync(fx, "329a6", At(3, 1, 9));
        await SwitchOnAsync(w.X, w.PackId, w.Plant2, HvacRoot().Also(r => { foreach (var n in Items(r, "notices")) n["family_pack_code"] = code; }));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.clock_template WHERE code = @c", ("c", Repair)));
        var v2 = await NewerClockCopyAsync(fx, code, Repair, Dy(6, 20), i => { i["value"] = 25; i["effective_from"] = Dy(7, 1); });
        Now = At(6, 21, 9);
        var p = await R9Calc.OkAsync(await PreviewAsync(w.Ines, w.PackId, w.Plant1, v2), "preview");
        var hash = R9Calc.S(p, "previewHash");
        var race = await Task.WhenAll(AdoptAsync(w.Ines, w.PackId, AdoptBody(w.Plant1, v2, hash)), AdoptAsync(w.Dana, w.PackId, AdoptBody(w.Plant1, v2, hash)));
        Assert.Contains(race, r => r.IsSuccessStatusCode);
        Assert.DoesNotContain(race, r => (int)r.StatusCode >= 500);
        Assert.Equal(2, (await VersionsAsync(fx, w.Org, Repair)).Count);
        Assert.Equal(1L, await AuditAsync(fx, w.Org, TemplateVersioned, await TemplateIdAsync(fx, w.Org, Repair)));
    }
}

internal static class R14R3JsonExtensions
{
    public static JsonObject Also(this JsonObject o, Action<JsonObject> change)
    {
        change(o);
        return o;
    }
}
