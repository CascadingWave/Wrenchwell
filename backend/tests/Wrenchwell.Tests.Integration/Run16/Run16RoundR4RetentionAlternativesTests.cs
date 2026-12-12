using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using H = Wrenchwell.Tests.Integration.Run15.R15h;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-18 (Run 15 final review C11; RC-R4-8; spec R4 section 4; extends the Run 15 R8 retention fixtures): the use-ended
/// alternatives of a slot (linked_record_event policies of one slot and class filter) take part only when they are in the LATEST pack content
/// for that slot; an alternative a later content version dropped no longer decides; organization-written alternatives (no content version)
/// stay; stamps already written keep their policy id and version; nothing is deleted.
/// World: a food-shaped copy (R15e.CopyWorldAsync, a fresh pack code, so the platform policies of the copy's own instrument class touch no other
/// test) with the copy's calibration_record slot-2 items REPLACED by the case's alternatives (period 5 years on asset.retired, 3 years on the
/// asset attribute use_discontinued_on, floor 2 years each); content 1.0.0 then 1.0.1 through the real loader. Instrument TQ-1 (copy class) with
/// one approved calibration; use_discontinued_on 2027-04-01; retired 2027-05-03 (Plant 1, America/Chicago).
/// QA readings (stated; the Developer honours them or raises them):
/// Q1. The entry's literal scenario (retired 2027-01-01 then disposed 2027-02-01, the disposed alternative dropped) is NOT red against the built
///     selection: the slot takes the EARLIEST ANCHOR among the alternatives (RetentionSlots.OutcomesAsync), so retired (the earlier event) wins with
///     or without the fix. The red case needs the dropped alternative to happen first: here the attribute date (2027-04-01, 3 years) precedes
///     the retirement (2027-05-03, 5 years). Disposal is not used because the dispose route checks its date against the database business date.
/// Q2. The loader writes a new policy row only for a CHANGED item (RetentionPoliciesPackHandler: an equal item is skipped). So in AC1 (the
///     entry's case: v2 keeps asset.retired exactly as v1) BOTH remaining rows carry content 1.0.0's id, and "keep only the alternatives of the
///     highest content version present among the slot's pack policies" (the spec's design) would keep the dropped one. The test asks for the
///     requirement (the dropped alternative stops taking part); AC1b is the variant where v2 also changes the retired item (a new row under
///     1.0.1), which the spec's design alone satisfies. Disclosed as an ambiguity: the Developer decides how "present in the latest content" is
///     known when an unchanged item writes no row (read the content version's items, or have the loader record membership).
/// Red first: AC1, AC1b and AC3 (the dropped attribute alternative still wins: 2030-04-01). AC2 and AC4 are pins.
/// </summary>
public sealed class Run16RoundR4RetentionAlternativesTests(TestDatabase fx)
{
    private const string CalibrationRecord = "calibration_record";
    private const string Retired = "asset.retired";
    private const string Discontinued = "asset.attribute:use_discontinued_on";

    private const string EndRetired = "2032-05-03";    // retired 2027-05-03 + 5 years
    private const string EndAttribute = "2030-04-01";  // use_discontinued_on 2027-04-01 + 3 years

    private sealed record Alt(string Event, int Years, string Citation);

    private static readonly Alt RetiredV1 = new(Retired, 5, "QA R16 R4 retired alternative (synthetic)");
    private static readonly Alt RetiredV2Changed = new(Retired, 5, "QA R16 R4 retired alternative, restated in 1.0.1 (synthetic)");
    private static readonly Alt DiscontinuedV1 = new(Discontinued, 3, "QA R16 R4 use-discontinued alternative (synthetic)");

    /// <summary>Replaces the copy's calibration_record slot-2 items by <paramref name="alts"/> (class filter and relation kept from the shipped item).</summary>
    private static Action<JsonObject> Slot2(params Alt[] alts) => root =>
    {
        var list = (E.Content(root)["retention_policies"] as JsonArray)!;
        var template = list.OfType<JsonObject>().First(i => (string?)i["record_type"] == CalibrationRecord && (int?)i["clock_slot"] == 2);
        foreach (var old in list.OfType<JsonObject>().Where(i => (string?)i["record_type"] == CalibrationRecord && (int?)i["clock_slot"] == 2).ToList()) list.Remove(old);
        foreach (var a in alts)
        {
            var item = (template.DeepClone() as JsonObject)!;
            item["anchor_kind"] = "linked_record_event";
            item["anchor_event"] = a.Event;
            item["anchor_link_relation"] = "calibration_record.asset";
            item["period_value"] = a.Years;
            item["period_unit"] = "year";
            item["floor_value"] = 2;
            item["floor_unit"] = "year";
            item["citation"] = a.Citation;
            list.Add(item);
        }
    };

    private sealed record Setup(E.W W, R6Q.AssetRef Tq, Guid Record);

    /// <summary>The copy world on content 1.0.0 with <paramref name="v1"/>; TQ-1 with one approved calibration; use_discontinued_on 2027-04-01; retired 2027-05-03.</summary>
    private async Task<Setup> SetupAsync(string key, params Alt[] v1)
    {
        var w = await E.CopyWorldAsync(fx, key, "1.0.0", Slot2(v1));
        await F6.ApproveSetAsync(fx, w);
        var ref01 = await F6.InstrumentAsync(fx, w, "REF-01", name: "Reference thermometer");
        var tq = await H.FoodInstrumentAsync(fx, w, "TQ-1");
        var record = await H.ApprovedAsync(w, tq.Id, ref01.Id);
        Now = E.At(4, 5, 10);
        await R9Calc.OkAsync(await R2Pack.PostAttributeAsync(w.Priya, tq.Id, H.UseDiscontinued, "2027-04-01", "2027-04-01", "changed", "Taken off the line (QA)"),
            "Priya sets use_discontinued_on 2027-04-01");
        Now = E.At(5, 3, 10);
        await RetireAsync(w.Priya, tq.Id);
        return new Setup(w, tq, record);
    }

    private static async Task RetireAsync(ApiClient c, Guid asset)
    {
        var rv = (int)(await R9Calc.OkAsync(await c.GetAsync($"{V1}/assets/{asset}"), "GET the asset"))["rowVersion"]!;
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(c, $"{V1}/assets/{asset}/retire", new Dictionary<string, object?>
        {
            ["reasonText"] = "Probe replaced by the new logger (QA)", ["children"] = null, ["rowVersion"] = rv, ["effectiveAt"] = null, ["backdateReason"] = null, ["reasonValueId"] = null,
        }), "retire the instrument");
    }

    private static async Task LoadV2Async(E.W w, params Alt[] v2)
    {
        var o = await E.LoadCopyAsync(w.Code, "1.0.1", Slot2(v2));
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"content 1.0.1 of {w.Code} loads: {R12Pack.Show(o)}");
    }

    private Task<List<string>> StampsAsync(Guid org, Guid record) => H.StampsAsync(fx, org, record);

    /// <summary>"id|anchor_event|anchor_date" of the record's slot-2 anchor stamp.</summary>
    private Task<List<string>> Slot2AnchorAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text, anchor_event, to_char(anchor_date, 'YYYY-MM-DD') FROM rules.retention_anchor_stamp WHERE record_id = @r AND clock_slot = 2
            """, ("r", record)));

    private Task<long> AnchoredRowsAsync(Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'records.retentionstamp.anchored' AND entity_id = @r", ("r", record));

    private Task<long> PoliciesOfClassAsync(string cls) =>
        R12Pack.OwnerAsync<long>(fx, "SELECT count(*) FROM rules.retention_policy WHERE org_id IS NULL AND clock_slot = 2 AND applies_to_class_code = @c", ("c", cls));

    private Task<string> ClassCodeAsync(Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT c.pack_item_code FROM app.asset a JOIN app.asset_class c ON c.id = a.asset_class_id WHERE a.id = @a", ("a", asset)));

    private static void EndIs(List<string> stamps, string end, string what)
    {
        Assert.True(stamps.Count == 1, $"{what}: one retention stamp for the record: [{string.Join(", ", stamps)}]");
        Assert.True(stamps[0].StartsWith(end + "|", StringComparison.Ordinal), $"{what}: retain-until {end}, got [{string.Join(", ", stamps)}]");
    }

    // ============================================================================ AC1 (red first)

    [Fact] // FX16-18-AC1 (red first; the entry's case, Q2): content 1.0.0 carries retired (5 y) and use_discontinued_on (3 y); 1.0.1 carries retired only, UNCHANGED (the loader writes no new row): the pass on 1.0.1 ends the record at 2032-05-03 (retired), not 2030-04-01 (the dropped alternative); no policy row deleted
    public async Task FX16_18_AC1_GivenAlternativeDroppedByLatestContent_WhenEvaluated_ThenItNoLongerDecides()
    {
        var s = await SetupAsync("r16r4-ret1", RetiredV1, DiscontinuedV1);
        var cls = await ClassCodeAsync(s.W.Org, s.Tq.Id);
        var rowsBefore = await PoliciesOfClassAsync(cls);
        await LoadV2Async(s.W, RetiredV1);
        Assert.Equal(rowsBefore, await PoliciesOfClassAsync(cls)); // premise (Q2): an unchanged item writes no row, a dropped one is never deleted
        await R2Pack.PassAsync(s.W.Priya, Now);
        EndIs(await StampsAsync(s.W.Org, s.Record), EndRetired, "the dropped use-discontinued alternative no longer decides");
    }

    [Fact] // FX16-18-AC1b (red first; Q2 variant): 1.0.1 restates the retired item (a new row under content 1.0.1) and drops use_discontinued_on: the end is 2032-05-03
    public async Task FX16_18_AC1b_GivenRestatedAlternativeInLatestContent_WhenEvaluated_ThenDroppedOneNoLongerDecides()
    {
        var s = await SetupAsync("r16r4-ret1b", RetiredV1, DiscontinuedV1);
        var cls = await ClassCodeAsync(s.W.Org, s.Tq.Id);
        var rowsBefore = await PoliciesOfClassAsync(cls);
        await LoadV2Async(s.W, RetiredV2Changed);
        Assert.Equal(rowsBefore + 1, await PoliciesOfClassAsync(cls)); // premise: one new row for the restated item, none removed
        await R2Pack.PassAsync(s.W.Priya, Now);
        EndIs(await StampsAsync(s.W.Org, s.Record), EndRetired, "the dropped alternative no longer decides (restated retired)");
    }

    // ============================================================================ AC2 (pin)

    [Fact] // FX16-18-AC2 (control, pin): 1.0.1 carries both alternatives (unchanged): the earliest alternative still decides (use_discontinued_on 2027-04-01 + 3 y = 2030-04-01, as built)
    public async Task FX16_18_AC2_GivenBothAlternativesInLatestContent_WhenEvaluated_ThenEarliestApplies()
    {
        var s = await SetupAsync("r16r4-ret2", RetiredV1, DiscontinuedV1);
        await LoadV2Async(s.W, RetiredV1, DiscontinuedV1);
        await R2Pack.PassAsync(s.W.Priya, Now);
        EndIs(await StampsAsync(s.W.Org, s.Record), EndAttribute, "both alternatives in the latest content");
    }

    // ============================================================================ AC3 (red first): history and replay

    [Fact] // FX16-18-AC3 (red first): a pass on 1.0.0 stamps 2030-04-01 (slot-2 anchor use_discontinued_on 2027-04-01); 1.0.1 drops the alternative; two passes: the slot-2 anchor stamp row is untouched (same id, event and date), the end becomes 2032-05-03 (never shorter than the stamped 2030-04-01), the second pass writes nothing (no new anchored row, one stamp)
    public async Task FX16_18_AC3_GivenStampUnderOldContent_WhenPassRunsTwiceOnNew_ThenHistoryKeptAndReplayStable()
    {
        var s = await SetupAsync("r16r4-ret3", RetiredV1, DiscontinuedV1);
        await R2Pack.PassAsync(s.W.Priya, Now);
        EndIs(await StampsAsync(s.W.Org, s.Record), EndAttribute, "premise: the 1.0.0 stamp");
        var anchor = await Slot2AnchorAsync(s.W.Org, s.Record);
        Assert.True(anchor.Count == 1 && anchor[0].EndsWith("|" + Discontinued + "|2027-04-01", StringComparison.Ordinal), $"premise: slot-2 anchor of 1.0.0: [{string.Join(", ", anchor)}]");

        await LoadV2Async(s.W, RetiredV1);
        await R2Pack.PassAsync(s.W.Priya, Now.AddMinutes(5));
        var afterFirst = await AnchoredRowsAsync(s.W.Org, s.Record);
        EndIs(await StampsAsync(s.W.Org, s.Record), EndRetired, "the first pass on 1.0.1");
        await R2Pack.PassAsync(s.W.Priya, Now.AddMinutes(5));
        EndIs(await StampsAsync(s.W.Org, s.Record), EndRetired, "the second pass on 1.0.1");
        Assert.Equal(afterFirst, await AnchoredRowsAsync(s.W.Org, s.Record));
        Assert.Equal(anchor, await Slot2AnchorAsync(s.W.Org, s.Record));
    }

    // ============================================================================ AC4 (isolation, pin)

    [Fact] // FX16-18-AC4 (isolation, pin): Bravo holds an organization-written slot-2 alternative (1 year on use_discontinued_on) for Alpha's very class code; Alpha's pass on 1.0.0 (both alternatives) ends at 2030-04-01, never at Bravo's shorter end; control: Bravo's row exists under Bravo
    public async Task FX16_18_AC4_GivenBravoOrganizationAlternative_WhenAlphaPassRuns_ThenNeverTakesPart()
    {
        var s = await SetupAsync("r16r4-ret4", RetiredV1, DiscontinuedV1);
        var cls = await ClassCodeAsync(s.W.Org, s.Tq.Id);
        var keep = Now;
        var b = await R9Calc.CtxAsync(fx, "r16r4-ret4b");
        Now = keep;
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO rules.retention_policy (org_id, id, record_type_id, period_value, period_unit, trigger_event, basis, source_citation, version, effective_from, scope,
              anchor_kind, anchor_event, anchor_link_relation, clock_slot, applies_to_class_code, approved_by, created_by, updated_by)
            SELECT @o, uuidv7(), t.id, 1, 'year', t.trigger_event, 'company_policy', 'QA Bravo organization alternative (synthetic)', 1, DATE '2026-01-01', 'org_override',
              'linked_record_event', @e, 'calibration_record.asset', 2, @c, @u, @u, @u /* F1860: an org_override carries its approver (ck_retention_policy_override_approver) */
            FROM rules.record_type t WHERE t.code = 'calibration_record'
            """, ("o", b.Org), ("e", Discontinued), ("c", cls), ("u", b.AdminAId));
        Assert.Equal(1L, await fx.CountAsync(b.Org, "SELECT count(*) FROM rules.retention_policy WHERE org_id = @o AND applies_to_class_code = @c", ("o", b.Org), ("c", cls)));

        await R2Pack.PassAsync(s.W.Priya, Now);
        EndIs(await StampsAsync(s.W.Org, s.Record), EndAttribute, "Alpha's selection without Bravo's alternative");
        Assert.Equal(0L, await fx.CountAsync(s.W.Org, "SELECT count(*) FROM rules.retention_policy WHERE org_id = @o", ("o", b.Org)));
    }
}
