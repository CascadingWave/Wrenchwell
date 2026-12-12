using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R3, HCF-30 (door class, two protected flags, licensee hardware list, the prohibited roller latch derived on read by the generic
/// value_checks seam and a work order offered, never created). Red first: the door class, its flags, the hardware attribute, the rule set and
/// the valueCheckFindings member do not exist before R3. Cross-organization reads live here (AC4) and in HealthcareR3IsolationTests.
/// CONTRACT: K1, K2 of HR3 (valueCheckFindings [{code prohibited_hardware, label "Prohibited hardware recorded", attribute door_hardware_type,
/// value, flagCodes, offer create_work_order}] on create, edit and detail; empty array when none; nothing stored; no work order created).
/// CONTRACT: a non-person setting a door flag is 403 (regulated_action_person_only or protected_attribute_person_only) with ONE refusal row
/// (assets.packflag.refused, the built single-flag event) and the flag stays unset.
/// CONTRACT: the licensee widens the prohibited set by drafting hcf.door.prohibited_hardware (key values, json list) and a second administrator
/// approving it; the finding follows at the next read (no re-save).
/// </summary>
public sealed class HealthcareR3DoorTests(TestDatabase fx)
{
    private static void IsFinding(JsonObject[] findings, string value, string what)
    {
        var f = Assert.Single(findings);
        Assert.True(R9Calc.S(f, "code") == FindingCode, $"{what}: code {FindingCode}: {f.ToJsonString()}");
        Assert.True(R9Calc.S(f, "label") == FindingLabel, $"{what}: label \"{FindingLabel}\": {f.ToJsonString()}");
        Assert.True(R9Calc.S(f, "attribute") == HardwareAttr, $"{what}: attribute {HardwareAttr}: {f.ToJsonString()}");
        Assert.True(string.Equals(R9Calc.S(f, "value"), value, StringComparison.OrdinalIgnoreCase), $"{what}: value {value}: {f.ToJsonString()}");
        Assert.True(R9Calc.S(f, "offer") == OfferWorkOrder, $"{what}: a create-work-order offer: {f.ToJsonString()}");
        Assert.Contains(Corridor, f["flagCodes"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // HCF-30-AC1 (source acceptance): Dana flags D-114 corridor and saves hardware roller_latch: the save answer carries the finding with the label and a work order offer; no work order exists; the detail shows the same finding
    public async Task HCF30_AC1_GivenCorridorDoor_WhenRollerLatchSaved_ThenFindingAndOfferNoOrder()
    {
        var w = await WorldAsync(fx, "30a1");
        var d114 = await DoorIdAsync(fx, w, "D-114");
        await FlagOkAsync(w.Dana, d114, Corridor);
        var saved = await R9Calc.OkAsync(await SetHardwareAsync(w, w.Dana, d114, RollerLatch), "save hardware roller_latch on D-114");
        IsFinding(Findings(saved), RollerLatch, "the save answer");
        Assert.Equal(0L, await OrdersOnAsync(fx, w.Org, d114)); // D5: the offer creates nothing by itself
        IsFinding(await DetailFindingsAsync(w.Dana, d114), RollerLatch, "the detail read");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.data_quality_item WHERE subject_id = @a AND detail::text LIKE '%prohibited%'", ("a", d114))); // F1517: derived, never stored
    }

    [Fact] // HCF-30-AC1 (create path): a flammable-room door created with the hardware in one request answers the finding at create (flag set first on a second save) and a create without hardware answers an empty list
    public async Task HCF30_AC1_GivenCreate_WhenHardwareGiven_ThenFindingsMemberPresent()
    {
        var w = await WorldAsync(fx, "30a1c");
        var (plain, answer) = await DoorAsync(fx, w, "D-130");
        Assert.True(answer["valueCheckFindings"] is JsonArray a && a.Count == 0, "the create answer carries an empty valueCheckFindings list: " + answer.ToJsonString());
        await FlagOkAsync(w.Dana, plain, Flammable);
        var saved = await R9Calc.OkAsync(await SetHardwareAsync(w, w.Dana, plain, "ROLLER_LATCH"), "save hardware in upper case");
        var f = Assert.Single(Findings(saved)); // spec 4.1: the comparison is case-insensitive on the value code
        Assert.Equal(FindingCode, R9Calc.S(f, "code"));
        Assert.Contains(Flammable, f["flagCodes"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // HCF-30-AC2 (negative): D-115 unflagged with roller_latch and flagged D-116 with lever_handle answer no finding; after Dana drafts and Ines approves lever_handle into the prohibited set, D-116 shows the finding at the next read
    public async Task HCF30_AC2_GivenUnflaggedOrOtherHardware_WhenSaved_ThenNoneUntilSetWidened()
    {
        var w = await WorldAsync(fx, "30a2");
        var d115 = await DoorIdAsync(fx, w, "D-115");
        Assert.Empty(Findings(await R9Calc.OkAsync(await SetHardwareAsync(w, w.Dana, d115, RollerLatch), "D-115 roller latch, no flag")));
        Assert.Empty(await DetailFindingsAsync(w.Dana, d115));

        await R5.ListValueAsync(fx, w.X, HardwareListName, LeverHandle, "Lever handle"); // the licensee adds a value to its list (K1)
        var d116 = await DoorIdAsync(fx, w, "D-116");
        await FlagOkAsync(w.Dana, d116, Corridor);
        Assert.Empty(Findings(await R9Calc.OkAsync(await SetHardwareAsync(w, w.Dana, d116, LeverHandle), "D-116 lever handle")));

        var draft = await R9Calc.OkAsync(await w.Dana.PostAsync(RuleDrafts, new Dictionary<string, object?>
        {
            ["name"] = ProhibitedSet, ["effectiveFrom"] = Today(), ["sourceCitation"] = "Customer life-safety policy 7 (synthetic)",
            ["values"] = new[] { new Dictionary<string, object?> { ["key"] = ProhibitedKey, ["number"] = null, ["bool"] = null, ["text"] = null, ["date"] = null,
                ["json"] = "[\"roller_latch\",\"lever_handle\"]", ["unit"] = null, ["citation"] = "Customer life-safety policy 7 (synthetic)" } },
        }), "Dana drafts the widened prohibited set");
        Assert.Empty(await DetailFindingsAsync(w.Dana, d116)); // a draft is not in force
        var approve = await w.Ines.PostAsync($"{HR1.V1}/rules/versions/{(string)draft["id"]!}/approve", null);
        Assert.True(approve.IsSuccessStatusCode, $"Ines approves the widened set: {(int)approve.StatusCode} {await approve.Content.ReadAsStringAsync()}");
        IsFinding(await DetailFindingsAsync(w.Dana, d116), LeverHandle, "D-116 after the approval");
        Assert.Empty(await DetailFindingsAsync(w.Dana, d115)); // still no flag
    }

    [Fact] // HCF-30 lifecycle: the finding disappears when the hardware changes or the flag is cleared (no acknowledge, RR25)
    public async Task HCF30_Lifecycle_GivenFinding_WhenValueOrFlagChanges_ThenGone()
    {
        var w = await WorldAsync(fx, "30lc");
        var d = await DoorIdAsync(fx, w, "D-140");
        await FlagOkAsync(w.Dana, d, Corridor);
        await R9Calc.OkAsync(await SetHardwareAsync(w, w.Dana, d, RollerLatch), "roller latch");
        Assert.Single(await DetailFindingsAsync(w.Dana, d));
        await R5.ListValueAsync(fx, w.X, HardwareListName, "push_bar", "Push bar");
        // QA alignment (r3i2, disclosed): an attribute takes one value per site date (409 attribute_effective_date_taken, Run 9 effective dating),
        // so each change of the hardware is made on the next site day
        Now = At(3, 3, 9);
        Assert.Empty(Findings(await R9Calc.OkAsync(await SetHardwareAsync(w, w.Dana, d, "push_bar"), "push bar")));
        Now = At(3, 4, 9);
        await R9Calc.OkAsync(await SetHardwareAsync(w, w.Dana, d, RollerLatch), "roller latch again");
        Assert.Single(await DetailFindingsAsync(w.Dana, d));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Dana, $"{HR1.Assets}/{d}/flags/{Corridor}/clear", new { note = "Not a corridor door after the survey of the wing" }), "clear the flag");
        Assert.Empty(await DetailFindingsAsync(w.Dana, d));
    }

    [Fact] // HCF-30-AC3: an import batch and a rule (through the service) and an API key (HTTP) setting hcf_door_corridor on D-117 are each refused 403 with one refusal row; the flag stays unset; Ines (person) sets it (positive control)
    public async Task HCF30_AC3_GivenNonPersons_WhenSettingDoorFlag_ThenRefusedOncePersonSets()
    {
        var w = await WorldAsync(fx, "30a3");
        var d117 = await DoorIdAsync(fx, w, "D-117");
        foreach (var (kind, source) in new[] { (ActorKind.User, "import_batch"), (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai") })
        {
            var before = await AuditAsync(fx, w, FlagRefused, d117);
            var ex = await R12Rec.InvokeAsync(w.Org, kind, kind == ActorKind.User ? w.DanaId : Guid.CreateVersion7(), source, "AssetService", "SetPackFlagAsync",
                new { code = Corridor, note = "Set by " + source }, [d117]);
            Assert.True(ex is CodedException { Status: 403 } c && (c.Code == PersonOnly || c.Code == ProtectedPersonOnly), $"{source} is refused 403 person-only: {R12Rec.Show(ex)}");
            Assert.Equal(before + 1, await AuditAsync(fx, w, FlagRefused, d117));
        }

        using var key = await KeyClientAsync(fx, w, "assets.view", "assets.edit");
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var res = await KeyPostAsync(key, $"{HR1.Assets}/{d117}/flags", new { code = Corridor, note = "Set by the gateway" });
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden && (text.Contains(PersonOnly, StringComparison.Ordinal) || text.Contains(ProtectedPersonOnly, StringComparison.Ordinal)),
            $"the API key is refused 403 person-only: {(int)res.StatusCode} {text}");
        var rows = (await R12Rec.AuditSinceAsync(fx, w.Org, seq)).Where(r => !r.StartsWith("security.api_key_used|", StringComparison.Ordinal)).ToList();
        Assert.True(rows.Count == 1 && (rows[0].StartsWith(FlagRefused + "|", StringComparison.Ordinal) || rows[0].StartsWith(RegulatedRefused + "|", StringComparison.Ordinal)),
            "exactly one refusal row for the API key: " + string.Join(" || ", rows));
        Assert.Equal(0L, await LiveFlagAsync(fx, w, d117, Corridor));

        await FlagOkAsync(w.Ines, d117, Corridor); // NC: the person
        Assert.Equal(1L, await LiveFlagAsync(fx, w, d117, Corridor));
        Assert.Equal(1L, await AuditAsync(fx, w, FlagSet, d117));
    }

    [Fact] // HCF-30-AC4 (replay): a door create with one X-Client-Operation-Id (and client id) sent five times makes one door and the same finding each time
    public async Task HCF30_AC4_GivenCreateReplayedFiveTimes_ThenOneDoorOneFinding()
    {
        var w = await WorldAsync(fx, "30a4r");
        var cls = await ClassAsync(fx, w, DoorClass);
        var loc = await RoomAsync(fx, w, "Corridor");
        var body = DoorBody(cls, loc, "D-118", RollerLatch, Guid.CreateVersion7());
        var op = Guid.NewGuid().ToString();
        var ids = new HashSet<string>();
        for (var i = 0; i < 5; i++)
        {
            var answer = await R12Rec.CreatedAsync(await CreateAssetAsync(w.Dana, body, op), $"send {i + 1}");
            ids.Add((string)answer["id"]!);
            Assert.True(answer["valueCheckFindings"] is JsonArray, $"send {i + 1} carries valueCheckFindings: {answer.ToJsonString()}");
        }

        Assert.Single(ids);
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset WHERE asset_class_id = @c", ("c", cls)));
        Assert.Empty(await DetailFindingsAsync(w.Dana, Guid.Parse(ids.Single()))); // no flag yet: no finding (the flag needs a person, then the finding follows)
        await FlagOkAsync(w.Dana, Guid.Parse(ids.Single()), Corridor);
        Assert.Single(await DetailFindingsAsync(w.Dana, Guid.Parse(ids.Single())));
    }

    [Fact] // HCF-30-AC4 (cross-org): Nadia (Bravo administrator) reading Alpha's D-901 answers the unknown-id 404 body; NC1 Dana reads it with its finding; NC2 Bravo reads its own door
    public async Task HCF30_AC4_GivenBravo_WhenReadingAlphaDoor_Then404AsUnknown()
    {
        var w = await WorldAsync(fx, "30a4x");
        var d901 = await DoorIdAsync(fx, w, "D-901");
        await FlagOkAsync(w.Dana, d901, Corridor);
        await R9Calc.OkAsync(await SetHardwareAsync(w, w.Dana, d901, RollerLatch), "Alpha hardware");
        var b = await BravoWorldAsync(fx, "30a4x");
        await SameNotFoundAsync(() => b.Dana.GetAsync($"{HR1.Assets}/{Guid.CreateVersion7()}"), () => b.Dana.GetAsync($"{HR1.Assets}/{d901}"), "Nadia reads D-901");
        Assert.Single(await DetailFindingsAsync(w.Dana, d901)); // NC1
        var own = await DoorIdAsync(fx, b, "D-B01"); // NC2
        await R9Calc.OkAsync(await b.Dana.GetAsync($"{HR1.Assets}/{own}"), "Bravo reads its own door");
    }
}
