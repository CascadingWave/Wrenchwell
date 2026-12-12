using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster H, cluster-F delta item 1 (QA25, red first; head 9ffcec86): work\fixitems_r4b.txt "R4 cluster F delta review" item 1
/// (MEDIUM Confirmed) under ruling F884. PackChecklistTemplateProvisioner completes ANY same-named template without a published version - a
/// licensee's own draft included: it overwrites the draft's steps (SaveVersionAsync), publishes it and stamps inspection_tier and
/// pack_item_code. QA contract (each lives here once; the Developer honours it or raises it):
/// F1a. A licensee draft named like a pack template ("Crane frequent inspection (starter)": the licensee's own steps saved in version 1, never
///      published, no pack item code, no "Pack ... starter" version note) survives the equipment switch-on UNCHANGED: still no published
///      version, the draft's steps and change note as the licensee saved them, inspection_tier and pack_item_code still null.
/// F1b. The provisioner's own unfinished template still completes (siblings, guards today): (i) a template of that name with an EMPTY draft
///      and no published version that carries the pack item code (pack_item_code = ww_safety.crane_frequent, set-up SQL) and (ii) one whose
///      empty draft carries the provisioner's change note "Pack {pack code} starter" are completed: one published version with the pack's steps, tier frequent.
/// F1c. Cross-organization: Bravo's licensee draft of the same name is untouched by Alpha's switch-on (guard).
/// KNOWN CONFLICT (surfaced, not changed - QA rule: never modify an existing passing test): RF_ETests.RE4b_GivenHalfCreatedTemplate_* (cluster
/// E) builds its "half-created" template through the API with no marker at all, so under F884 it is indistinguishable from a licensee draft
/// and will go red with this fix. The Developer either amends its set-up to carry the provisioner's marker (e.g. the pack item code, as F1b
/// (i); register entry) or raises it. Note also: a crash between the provisioner's create and its first save leaves NO marker today (the
/// code is stamped after the publish) - the provisioner would need to stamp the pack item code at create for its own half-created template to
/// be recognisable (a Developer fork).
/// Synthetic data only; R12Eq world (the R4 equipment content switched on at Plant 1 after energy control); fixed dates.
/// </summary>
public sealed class RFHF1ProvisionerDraftTests(TestDatabase fx)
{
    private const string FrequentName = "Crane frequent inspection (starter)";
    private const string FrequentCode = "ww_safety.crane_frequent";
    private const string LicenseeNote = "Licensee draft (QA)";
    private static readonly string[] LicenseeSteps = ["Licensee hook latch check (QA)", "Licensee rope wear check (QA)"];

    private static string EquipmentPack()
    {
        var packs = R4Packs();
        Assert.True(packs.Count == 1, $"set-up: one shipped R4 pack file, found {packs.Count}");
        return packs[0].Pack;
    }

    /// <summary>The R12Eq world, except that <paramref name="before"/> runs after energy control is on and before the equipment content is switched on (as RF_ETests.WorldWithAsync).</summary>
    private async Task<Eq> WorldWithAsync(string key, Func<R9Calc.Ctx, Task> before)
    {
        var x = await R12Pack.OrgAsync(fx, "eq-" + key, Chi(2027, 5, 4, 8));
        await R12Rec.ShippedOnAsync(fx, x);
        await before(x);
        foreach (var (pack, confirmations) in R4Packs())
        {
            var id = await R12Pack.PackIdAsync(fx, pack);
            await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, id, "on", x.South, "Plant 1 runs trucks and overhead cranes", confirmations), $"{pack} on at Plant 1");
        }

        return new Eq(x, await ClassAsync(fx, x.Org, TruckClass), await ClassAsync(fx, x.Org, CraneClass), await ClassAsync(fx, x.Org, HookClass), await ClassAsync(fx, x.Org, ChainClass));
    }

    /// <summary>
    /// A draft of that name: version 1 saved with <paramref name="steps"/> (default the licensee's own) and change note <paramref name="note"/>,
    /// never published; its template id. The provisioner's own half-created templates (F1b) carry no steps: the state a crash between its
    /// create and its save leaves (an existing draft step is kept by the provisioner's save - see assumption in the hand-back).
    /// </summary>
    private static async Task<Guid> DraftAsync(ApiClient admin, string note = LicenseeNote, string[]? steps = null)
    {
        var created = await R3.CreatedJsonAsync(await R4aQa.CreateTemplateAsync(admin, R4aQa.NewTemplate(FrequentName, "inspection")));
        var id = WoQa.Id(created);
        var version = R4aQa.DraftId(await R4aQa.TemplateAsync(admin, id));
        await WoQa.OkAsync(await R4aQa.PutVersionAsync(admin, id, version, (steps ?? LicenseeSteps).Select(l => R4aQa.Step("check", l)), changeNote: note), "set-up: the draft is saved");
        return id;
    }

    private static Task<Guid> LicenseeDraftAsync(ApiClient admin) => DraftAsync(admin);

    /// <summary>The organization's templates of that name as "tier|pack_item_code|published versions|draft versions|draft steps|draft notes|published steps".</summary>
    private Task<List<string>> StateAsync(Guid org) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(t.inspection_tier, ''), coalesce(t.pack_item_code, ''),
                   (SELECT count(*) FROM app.checklist_template_version v WHERE v.template_id = t.id AND v.state = 'published')::text,
                   (SELECT count(*) FROM app.checklist_template_version v WHERE v.template_id = t.id AND v.state = 'draft')::text,
                   coalesce((SELECT string_agg(s.label, ';' ORDER BY s.sequence) FROM app.checklist_template_step s
                             JOIN app.checklist_template_version v ON v.org_id = s.org_id AND v.id = s.version_id
                             WHERE v.template_id = t.id AND v.state = 'draft'), ''),
                   coalesce((SELECT string_agg(coalesce(v.change_note, ''), ';' ORDER BY v.version_no) FROM app.checklist_template_version v WHERE v.template_id = t.id AND v.state = 'draft'), ''),
                   coalesce((SELECT string_agg(s.label, ';' ORDER BY s.sequence) FROM app.checklist_template_step s
                             JOIN app.checklist_template_version v ON v.org_id = s.org_id AND v.id = s.version_id
                             WHERE v.template_id = t.id AND v.state = 'published'), '')
            FROM app.checklist_template t WHERE lower(btrim(t.name)) = lower(btrim(@n)) ORDER BY t.created_at
            """, ("n", FrequentName)));

    private static string ShippedSteps() =>
        string.Join(';', Shipped("checklist_templates", FrequentCode).GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("label").GetString()));

    private static string Untouched => $"||0|1|{string.Join(';', LicenseeSteps)}|{LicenseeNote}|";

    [Fact] // F1a (red): a licensee draft named like the pack's frequent template survives the switch-on unchanged: no publish, its own steps and note, no tier, no pack item code (today overwritten, published, stamped)
    public async Task F1_GivenLicenseeDraftOfPackName_WhenSwitchedOn_ThenDraftUntouched()
    {
        var e = await WorldWithAsync("rfhf1a", x => LicenseeDraftAsync(x.AdminA));
        var rows = await StateAsync(e.Org);
        Assert.True(rows.Count == 1 && rows[0] == Untouched, $"the licensee draft is untouched (expected {Untouched}): {string.Join(" || ", rows)}");
    }

    [Fact] // F1b (i) sibling (guard): the same-named unpublished template carrying the pack item code (the provisioner's marker, set-up SQL) is completed: one published version with the pack steps, tier frequent
    public async Task F1_Sibling_GivenUnfinishedTemplateWithPackCode_WhenSwitchedOn_ThenCompleted()
    {
        var e = await WorldWithAsync("rfhf1c", async x =>
        {
            var id = await DraftAsync(x.AdminA, "Half created (QA)", []);
            Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE app.checklist_template SET pack_item_code = @c WHERE id = @t", ("c", FrequentCode), ("t", id)));
        });
        var row = Assert.Single(await StateAsync(e.Org)).Split('|');
        Assert.True(row[0] == "frequent" && row[1] == FrequentCode && row[2] == "1" && row[6] == ShippedSteps(), $"completed: {string.Join('|', row)}");
    }

    [Fact] // F1b (ii) sibling (guard): the same-named unpublished template whose draft carries the provisioner's note "Pack {code} starter" is completed: one published version with the pack steps, tier frequent
    public async Task F1_Sibling_GivenUnfinishedTemplateWithStarterNote_WhenSwitchedOn_ThenCompleted()
    {
        var note = $"Pack {EquipmentPack()} starter";
        var e = await WorldWithAsync("rfhf1n", x => DraftAsync(x.AdminA, note, []));
        var row = Assert.Single(await StateAsync(e.Org)).Split('|');
        Assert.True(row[0] == "frequent" && row[2] == "1" && row[6] == ShippedSteps(), $"completed: {string.Join('|', row)}");
    }

    [Fact] // F1c cross-org (guard): Bravo's licensee draft of the same name is untouched by Alpha's switch-on
    public async Task F1_CrossOrg_GivenBravoLicenseeDraft_WhenAlphaSwitchesOn_ThenBravoUntouched()
    {
        var bravo = await R12Pack.OrgAsync(fx, "rfhf1x-b", Chi(2027, 5, 4, 7));
        await LicenseeDraftAsync(bravo.AdminA);
        await WorldAsync(fx, "rfhf1x", Chi(2027, 5, 4, 8));
        Assert.Equal([Untouched], await StateAsync(bravo.Org));
    }
}
