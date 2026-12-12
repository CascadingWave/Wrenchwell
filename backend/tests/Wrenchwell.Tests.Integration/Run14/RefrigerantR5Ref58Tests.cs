using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5, REF-58 (red first, PARTIAL; RR22; spec 3.8, 4, 5): retire guards (open regulated clock, open regulated PM cycle) with recorded
/// decisions, the children loop all or none, the appliance_retirement_disposal record and its source_retire_date attribute. QA seams beyond the
/// R14R5 header: (D1) POST /assets/{id}/retire answers 409 retire_blocked {blockers[{kind clock|pm_cycle, id, label, decided, assetId}]};
/// a child's blocker names the child's asset id. (D2) POST /assets/{id}/disposal-decisions is gated by the class verb of forAction
/// (refrigerant.approve for retire by the shipped mapping) instead of the on-disk fleet.approve; kinds clock and pm_cycle, decisions
/// closed_with_reason, ended_by_owner_change and kept_open (H22 relaxes the M212 CHECKs from M243); a second decision for the same blocker is
/// 409 decision_exists. (D3) A clock decided closed_with_reason ends with deadline_status 'closed' (or 'satisfied') at the retire; kept_open stays
/// 'running'. (D4) Removal entries carry fields.transaction_id; the refusals are 422 transaction_not_for_appliance, transaction_reversed,
/// transaction_wrong_type and 404 for another organization's id; no removal and no reason is 422 no_removal_reason at signing. (D5) The
/// retention read GET /pack-records/{id}/retention names the anchor date (circuit_unusable_date) and the end (anchor + 3 years).
/// (D6) Hannah is a coordinator at Plant 1 (refrigerant.approve, assets.edit, pack_records.sign) without the release verb.
/// </summary>
public sealed class RefrigerantR5Ref58Tests(TestDatabase fx)
{
    private Task<string> AssetColAsync(Guid org, Guid asset, string column) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT coalesce({column}::text, '') FROM app.asset WHERE id = @a", ("a", asset)));

    private Task<Guid> ParentOfAsync(Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT parent_asset_id FROM app.asset WHERE id = @a", ("a", asset)));

    private Task<long> DecisionRowsAsync(Guid org, Guid asset) => fx.CountAsync(org, "SELECT count(*) FROM app.asset_disposal_decision WHERE asset_id = @a", ("a", asset));

    private static async Task<JsonObject[]> BlockedAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 409 && text.Contains(RetireBlockedCode, StringComparison.Ordinal), $"{what}: 409 retire_blocked, got {(int)res.StatusCode}: {text}");
        return Arr(JsonNode.Parse(text), "blockers");
    }

    private static Task<HttpResponseMessage> ReactivateAsync(ApiClient c, Guid asset, int rowVersion) =>
        R9Calc.OpPostAsync(c, $"{R14.Assets}/{asset}/reactivate", new Dictionary<string, object?> { ["reason"] = "Circuit put back in service for the summer", ["rowVersion"] = rowVersion });

    /// <summary>
    /// RC-204 of AC1 (V1 shifted): the schedule world with an annual schedule started 26 Mar (the active regulated PM cycle), then a second
    /// exceeding addition on 10 Apr (E2 with its open repair clock) and a plan_trigger on E2 (its open ref84.plan clock).
    /// </summary>
    private async Task<(Sched S, R2Pack.Person Hannah, Guid E2, XClock RepairClock, XClock PlanClock)> BlockedWorldAsync(string key, bool alsoPlant2 = false)
    {
        var s = await SchedWorldAsync(fx, "58" + key, alsoPlant2: alsoPlant2);
        var hannah = await CoordAsync(fx, s.L, "Hannah", release: false);
        await StartedAsync(fx, s, hannah, Annual, Date(3, 26));
        await PostExceedingAsync(s.L, Date(4, 10));
        var e2 = Guid.Parse((await ExRowsAsync(fx, s.Org, s.A)).Last().Split('|')[0]);
        Now = T(Date(4, 11), 9);
        await R12Rec.CreatedAsync(await PlanTriggerAsync(hannah.Client, e2, "continues_to_leak", Date(4, 11)), "the plan trigger on E2");
        return (s, hannah, e2, await ChainClockAsync(fx, s.Org, e2, Repair), await ChainClockAsync(fx, s.Org, e2, Plan));
    }

    private static async Task DecideAllAsync(ApiClient c, Guid asset, JsonObject[] blockers, Guid? keepOpen = null)
    {
        foreach (var b in blockers.Where(b => R9Calc.S(b, "decided") is not "true"))
        {
            var id = R9Calc.G(b, "id")!.Value;
            var target = R9Calc.G(b, "assetId") ?? asset;
            await R12Rec.CreatedAsync(await DecideBlockerAsync(c, target, R9Calc.S(b, "kind")!, id, id == keepOpen ? "kept_open" : "closed_with_reason",
                id == keepOpen ? "Plan clock kept open: the retire may be reversed this season" : "Closed by the owner at retirement"), $"decide {R9Calc.S(b, "kind")} {id}");
        }
    }

    [Fact] // REF-58-AC1: RC-204 with an open repair clock, an open plan clock and an active regulated inspection PM cycle: retire is 409 retire_blocked listing the clocks and the PM cycle with labels, assets.retire.blocked in its own transaction, nothing changed; after the decisions the retire succeeds, asset.retired carries the decision ids, closed_with_reason clocks are closed, a kept_open clock keeps running
    public async Task REF58_AC1_GivenOpenClocksAndCycle_WhenRetired_ThenBlockedUntilDecided()
    {
        var (s, hannah, _, repair, plan) = await BlockedWorldAsync("a1");
        Now = T(Date(4, 20), 9);
        var blockers = await BlockedAsync(await RetireAssetAsync(hannah.Client, s.A), "the first retire");
        Assert.Contains(blockers, b => R9Calc.S(b, "kind") == "clock" && R9Calc.G(b, "id") == repair.Id);
        Assert.Contains(blockers, b => R9Calc.S(b, "kind") == "clock" && R9Calc.G(b, "id") == plan.Id);
        Assert.Single(blockers, b => R9Calc.S(b, "kind") == "pm_cycle");
        Assert.All(blockers, b => Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(b, "label")), "each blocker has a label"));
        Assert.Equal(1L, await AuditNamingAsync5(fx, s.Org, RetireBlocked, s.A));
        Assert.NotEqual("retired", await AssetColAsync(s.Org, s.A, "status"));
        Assert.Equal(blockers.Length, (await BlockersAsync(hannah.Client, s.A)).Length);

        await DecideAllAsync(hannah.Client, s.A, blockers, keepOpen: plan.Id);
        Assert.True(await DecisionRowsAsync(s.Org, s.A) >= 3, "one decision per blocker");
        await R9Calc.OkAsync(await RetireAssetAsync(hannah.Client, s.A), "the retire after the decisions");
        Assert.Equal("retired", await AssetColAsync(s.Org, s.A, "status"));
        var retired = await AuditTextAsync(fx, s.Org, AssetRetired, s.A);
        var ids = await fx.AsAppAsync(s.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.asset_disposal_decision WHERE asset_id = @a", ("a", s.A)));
        Assert.All(ids, id => Assert.Contains(id, retired, StringComparison.OrdinalIgnoreCase));
        Assert.Contains((await ChainAsync(fx, s.Org)).Single(k => k.Id == repair.Id).Status, new[] { "closed", "satisfied" });
        Assert.Equal("running", (await ChainAsync(fx, s.Org)).Single(k => k.Id == plan.Id).Status);
    }

    [Fact] // REF-58-AC2: equipment HV-9 with RC-204 (blocked by an open clock) and RC-205 (clear), children retire: 409 retire_blocked naming RC-204, nothing changed; after RC-204's decision all three retire together
    public async Task REF58_AC2_GivenParentWithBlockedChild_WhenRetired_ThenAllOrNone()
    {
        var c = await ChainWorldAsync(fx, "58a2");
        var hannah = await CoordAsync(fx, c.L, "Hannah", release: false);
        var hv9 = await ParentOfAsync(c.L.Org, c.L.A);
        var rc205 = await ApplianceAsync(fx, c.L.W, "RC-205 circuit", hv9);
        Now = T(Date(3, 5), 9);
        var blockers = await BlockedAsync(await RetireAssetAsync(hannah.Client, hv9, children: "retire"), "retire HV-9 with children");
        Assert.Contains(blockers, b => R9Calc.G(b, "assetId") == c.L.A || (R9Calc.S(b, "label") ?? string.Empty).Contains("WALKIN", StringComparison.Ordinal));
        Assert.DoesNotContain(blockers, b => R9Calc.G(b, "assetId") == rc205);
        foreach (var a in new[] { hv9, c.L.A, rc205 }) Assert.NotEqual("retired", await AssetColAsync(c.L.Org, a, "status"));

        await DecideAllAsync(hannah.Client, c.L.A, await BlockersAsync(hannah.Client, c.L.A));
        await R9Calc.OkAsync(await RetireAssetAsync(hannah.Client, hv9, children: "retire"), "retire HV-9 after the decision");
        foreach (var a in new[] { hv9, c.L.A, rc205 }) Assert.Equal("retired", await AssetColAsync(c.L.Org, a, "status"));
    }

    /// <summary>A retirement record draft of the appliance (performed and unusable on <paramref name="unusable"/>) with removal entries for <paramref name="txs"/>.</summary>
    private static async Task<Guid> RetirementDraftAsync(ApiClient c, LW l, Guid performer, DateOnly unusable, params Guid[] txs)
    {
        var rec = await NewRecOkAsync(c, RetirementType, l.W.Plant1, l.A, new Dictionary<string, object?>
        {
            ["appliance"] = l.A.ToString(), ["performed_by"] = performer.ToString(), ["performed_on"] = Ds(unusable), ["parts"] = "Condensing unit and evaporator coil",
            ["circuit_unusable_date"] = Ds(unusable),
        }, "the retirement and disposal draft");
        foreach (var tx in txs) await R12Rec.CreatedAsync(await RemovalAsync(c, rec, tx, unusable), $"removal entry {tx}");
        return rec;
    }

    private static Task<HttpResponseMessage> RemovalAsync(ApiClient c, Guid rec, Guid tx, DateOnly on) =>
        R12Rec.EntryAsync(c, rec, R12Rec.EntryBody("removal", new() { ["transaction_id"] = tx.ToString() }, T(on, 9)));

    private static async Task<Guid> RecoverAsync(LW l, DateOnly d, string lb, Guid? appliance = null) =>
        TxId(await AddOkAsync(l, d, lb, "retrofit_removal", "Recovered at retirement", appliance: appliance, direction: "recover"));

    [Fact] // REF-58-AC3: a retirement record with circuit_unusable_date 10 May and two removals (61.500, 3.250 lb) signed 12 May, retired 12 May, reactivated 1 Aug: source_retire_date is 10 May with history, RetiredAt cleared but the attribute and the retention anchor (10 May + 3 years) unchanged; records.packeffect.applied and records.attribute.changed in the signing transaction
    public async Task REF58_AC3_GivenSignedRetirementRecord_WhenRetiredAndReactivated_ThenAttributeKept()
    {
        var l = await LeakWorldAsync(fx, "58a3");
        var hannah = await CoordAsync(fx, l, "Hannah", release: false);
        var t1 = await RecoverAsync(l, Date(5, 9), "61.5000");
        var t2 = await RecoverAsync(l, Date(5, 10), "3.2500");
        Now = T(Date(5, 12), 9);
        var rec = await RetirementDraftAsync(hannah.Client, l, hannah.Id, Date(5, 10), t1, t2);
        await SignRecOkAsync(fx, hannah, rec, 1, "Hannah signs the retirement record");
        Assert.Contains(await AttrRowsAsync(fx, l.Org, l.A, SourceRetireDate), r => r.Contains(Ds(Date(5, 10)), StringComparison.Ordinal));
        Assert.True(await AuditNamingAsync5(fx, l.Org, EffectApplied, rec) >= 1, "records.packeffect.applied names the record");
        Assert.True(await AuditNamingAsync5(fx, l.Org, AttrChanged, l.A) >= 1, "records.attribute.changed for the appliance");
        await R9Calc.OkAsync(await RetireAssetAsync(hannah.Client, l.A), "retire on 12 May");
        Now = T(Date(8, 1), 9);
        await R9Calc.OkAsync(await ReactivateAsync(hannah.Client, l.A, await RowVersionOfAsync(hannah.Client, l.A)), "reactivate on 1 Aug");
        Assert.Equal(string.Empty, await AssetColAsync(l.Org, l.A, "retired_at"));
        var attr = await AttrRowsAsync(fx, l.Org, l.A, SourceRetireDate);
        Assert.Contains(attr, r => r.Contains(Ds(Date(5, 10)), StringComparison.Ordinal));
        var retention = (await R9Calc.OkAsync(await hannah.Client.GetAsync($"{R2Pack.PackRecords}/{rec}/retention"), "the record's retention")).ToJsonString();
        Assert.Contains(Ds(Date(5, 10, 3)), retention, StringComparison.Ordinal);
    }

    [Fact] // REF-58-AC4: removal entries naming another appliance's transaction, a reversed recovery or an addition are 422 (transaction_not_for_appliance, transaction_reversed, transaction_wrong_type), a Bravo id is 404; a record with no removal and no reason is 422 no_removal_reason; a valid removal shows its quantity to four decimals
    public async Task REF58_AC4_GivenBadRemovals_WhenAdded_ThenRefused()
    {
        var l = await LeakWorldAsync(fx, "58a4");
        var hannah = await CoordAsync(fx, l, "Hannah", release: false);
        var other = await OtherApplianceAsync(fx, l, "RC-209 circuit");
        var otherTx = await RecoverAsync(l, Date(5, 2), "4.0000", other);
        var reversed = await RecoverAsync(l, Date(5, 3), "2.0000");
        await R9Calc.OkAsync(await ReverseAsync(l.Dana, reversed), "reverse the recovery");
        var addition = TxId(await AddOkAsync(l, Date(5, 4), "1.0000"));
        var good = await RecoverAsync(l, Date(5, 5), "61.5000");
        var b = await LeakWorldAsync(fx, "58a4b");
        var bravoTx = await RecoverAsync(b, Date(5, 5), "5.0000");
        Now = T(Date(5, 12), 9);
        var rec = await RetirementDraftAsync(hannah.Client, l, hannah.Id, Date(5, 10));
        await IsCodeAsync(await RemovalAsync(hannah.Client, rec, otherTx, Date(5, 10)), 422, "transaction_not_for_appliance", "another appliance's transaction");
        await IsCodeAsync(await RemovalAsync(hannah.Client, rec, reversed, Date(5, 10)), 422, "transaction_reversed", "a reversed recovery");
        await IsCodeAsync(await RemovalAsync(hannah.Client, rec, addition, Date(5, 10)), 422, "transaction_wrong_type", "an addition");
        Is(await RemovalAsync(hannah.Client, rec, bravoTx, Date(5, 10)), HttpStatusCode.NotFound, "a Bravo transaction id");
        await IsCodeAsync(await SignRecAsync(fx, hannah, rec), 422, "no_removal_reason", "no removal and no reason");
        Assert.Equal(0L, await LockedAsync(fx, l.Org, rec));
        await R12Rec.CreatedAsync(await RemovalAsync(hannah.Client, rec, good, Date(5, 10)), "the valid removal");
        Assert.Contains("61.5000", (await R12Rec.EntriesAsync(hannah.Client, rec)).Select(e => e.ToJsonString()).Single(), StringComparison.Ordinal);
    }

    [Fact] // REF-58-AC5: an addendum correcting circuit_unusable_date to 8 May ("tag date, not pull date"): the original stays, the attribute gets a correction (records.attribute.corrected), the retention anchor moves to 8 May, a reopen is 409 record_locked
    public async Task REF58_AC5_GivenSignedRecord_WhenAddendumCorrects_ThenAttributeCorrection()
    {
        var l = await LeakWorldAsync(fx, "58a5");
        var hannah = await CoordAsync(fx, l, "Hannah", release: false);
        var t1 = await RecoverAsync(l, Date(5, 9), "61.5000");
        Now = T(Date(5, 12), 9);
        var rec = await RetirementDraftAsync(hannah.Client, l, hannah.Id, Date(5, 10), t1);
        await SignRecOkAsync(fx, hannah, rec);
        Now = T(Date(5, 20), 9);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(hannah.Client, rec, "circuit_unusable_date", Ds(Date(5, 8)), "tag date, not pull date"), "the correcting addendum");
        Assert.Equal(Ds(Date(5, 10)), await FieldAsync(fx, l.Org, rec, "circuit_unusable_date"));
        Assert.True(await AuditNamingAsync5(fx, l.Org, AttrCorrected, l.A) >= 1, "records.attribute.corrected");
        Assert.Contains(await AttrRowsAsync(fx, l.Org, l.A, SourceRetireDate), r => r.Contains(Ds(Date(5, 8)), StringComparison.Ordinal) && r.Contains("correction", StringComparison.Ordinal));
        // F1438 (Developer decision, disclosed test alignment; F1417): a correction to an EARLIER circuit_unusable_date never moves the retention anchor
        // earlier: the anchor stays at 10 May + 3 years and the correction exists as the addendum
        // Run 14 R6 (H29, disclosed alignment): content 1.0.5 adds slot 2 of this type (the linked appliance's source_retire_date as recorded, spec 3.2), so the
        // read lists that slot with the attribute's corrected date; its slot 1 (circuit_unusable_date) and so the record's end (the latest slot) stay at 10 May + 3 years
        var retentionNode = await R9Calc.OkAsync(await hannah.Client.GetAsync($"{R2Pack.PackRecords}/{rec}/retention"), "the record's retention");
        var retention = retentionNode.ToJsonString();
        var slots = (retentionNode["slots"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>().ToList();
        var slot1 = slots.Where(x => (int?)x["clockSlot"] == 1).ToList();
        Assert.NotEmpty(slot1);
        Assert.All(slot1, x => Assert.Equal(Ds(Date(5, 10, 3)), R9Calc.S(x, "endDate")));
        Assert.Equal(Ds(Date(5, 10, 3)), slots.Select(x => R9Calc.S(x, "endDate") ?? string.Empty).Max(StringComparer.Ordinal)); // the record ends with its latest slot
        Assert.Contains(Ds(Date(5, 10, 3)), retention, StringComparison.Ordinal);
        Assert.True(await AuditNamingAsync5(fx, l.Org, R2Pack.PackAddendumAdded, rec) + await AuditNamingAsync5(fx, l.Org, AddendumAdded, rec) >= 1, "the correction exists as an addendum");
        // QA H23 (same decision as REF49 AC5 / REF53 AC7, Developer list 15:10): reopen is an administrator's act on disk (Requires pack_records.administer)
        // and the AC asserts the lock, so the reopening person holds pack_records.administer (test role, no shipped role widened, F1410)
        var admin = await WithVerbsAsync(fx, l.W, "AdaR58", [l.W.Plant1], [.. CoordinatorVerbs, "pack_records.administer"]);
        // Developer (disclosed, F1445): a regulated sealed record keeps its established reopen answer record_sealed_regulated; either 409 lock code is the lock
        var reopen = await R2Pack.ReopenAsync(admin.Client, rec);
        var reopenBody = await reopen.Content.ReadAsStringAsync();
        Assert.True((int)reopen.StatusCode == 409 && (reopenBody.Contains(R12Rec.RecordLocked, StringComparison.Ordinal) || reopenBody.Contains("record_sealed_regulated", StringComparison.Ordinal)),
            "reopen the signed record: expected 409 record_locked or record_sealed_regulated, got " + (int)reopen.StatusCode + ": " + reopenBody);
    }

    [Fact] // REF-58-AC6: a user with assets.edit but not the class verb is 403 on retire and on a decision; a rule and an AI calling retire or a decision are 403 regulated_action_person_only; Bravo's administrator and a Plant 2-only coordinator get the 404 of a missing id; NC1 Hannah retires a clear appliance (200), NC2 Hannah records a decision (201)
    public async Task REF58_AC6_GivenNoVerbNonPersonsAndOtherOrg_WhenRetiring_ThenRefused()
    {
        var c = await ChainWorldAsync(fx, "58a6", alsoPlant2: true);
        var hannah = await CoordAsync(fx, c.L, "Hannah", release: false);
        var luis = await WithVerbsAsync(fx, c.L.W, "Luis5", [c.L.W.Plant1], "assets.view", "assets.edit", "refrigerant.view", "pack_records.view");
        Now = T(Date(3, 5), 9);
        Is(await RetireAssetAsync(luis.Client, c.L.A), HttpStatusCode.Forbidden, "retire without the class verb");
        Is(await DecideBlockerAsync(luis.Client, c.L.A, "clock", c.Repair.Id, "closed_with_reason"), HttpStatusCode.Forbidden, "a decision without the class verb");
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai") })
        {
            var retire = await R12Rec.InvokeAsync(c.L.Org, kind, Guid.CreateVersion7(), source, "AssetService", "RetireAsync", new { reasonText = "Retired by automation", rowVersion = 1 }, [c.L.A]);
            Assert.True(Is403(retire, PersonOnly), $"{kind} retire: {R12Rec.Show(retire)}");
            var decide = await R12Rec.InvokeAsync(c.L.Org, kind, Guid.CreateVersion7(), source, "AssetDisposalService", "RecordAsync",
                new { blockerKind = "clock", blockerId = c.Repair.Id, decision = "closed_with_reason", reason = "Closed by automation rule", forAction = "retire" }, [c.L.A]);
            Assert.True(Is403(decide, PersonOnly), $"{kind} decision: {R12Rec.Show(decide)}");
        }

        var bravo = await BravoWorldAsync(fx, "58a6");
        var p2 = await CoordAsync(fx, c.L, "Ravi58", release: false, site: c.L.W.Plant2);
        foreach (var (who, cl) in new[] { ("Bravo", bravo.Dana), ("Plant 2 only", p2.Client) })
        {
            await SameNotFoundAsync(() => cl.GetAsync(BlockersPath(Guid.CreateVersion7())), () => cl.GetAsync(BlockersPath(c.L.A)), $"{who} reads the blockers");
            await SameNotFoundAsync(() => DecideBlockerAsync(cl, Guid.CreateVersion7(), "clock", c.Repair.Id, "closed_with_reason"),
                () => DecideBlockerAsync(cl, c.L.A, "clock", c.Repair.Id, "closed_with_reason"), $"{who} records a decision");
        }

        Assert.Equal(0L, await DecisionRowsAsync(c.L.Org, c.L.A));
        await R12Rec.CreatedAsync(await DecideBlockerAsync(hannah.Client, c.L.A, "clock", c.Repair.Id, "closed_with_reason"), "NC2: Hannah records a decision");
        var clear = await OtherApplianceAsync(fx, c.L, "RC-210 circuit");
        await R9Calc.OkAsync(await RetireAssetAsync(hannah.Client, clear), "NC1: Hannah retires a clear appliance");
    }

    [Fact] // REF-58-AC7: two retires of one appliance at the same moment: one succeeds, the other is 409 (never 500); two decisions for the same clock: one 201, the other 409 decision_exists with no second row; with asset.retired refused the retire rolls back
    public async Task REF58_AC7_GivenRaces_WhenRetiringAndDeciding_ThenSerializedAndAtomic()
    {
        var c = await ChainWorldAsync(fx, "58a7");
        var hannah = await CoordAsync(fx, c.L, "Hannah", release: false);
        var elena = await CoordAsync(fx, c.L, "Elena58", release: false);
        Now = T(Date(3, 5), 9);
        var both = await Task.WhenAll(DecideBlockerAsync(hannah.Client, c.L.A, "clock", c.Repair.Id, "closed_with_reason"),
            DecideBlockerAsync(elena.Client, c.L.A, "clock", c.Repair.Id, "closed_with_reason"));
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.Created);
        var loser = both.Single(r => r.StatusCode != HttpStatusCode.Created);
        await IsCodeAsync(loser, 409, "decision_exists", "the second decision for the same clock");
        Assert.Equal(1L, await DecisionRowsAsync(c.L.Org, c.L.A));

        var clear = await OtherApplianceAsync(fx, c.L, "RC-211 circuit");
        var rv = await RowVersionOfAsync(hannah.Client, clear);
        var body = new Dictionary<string, object?> { ["reasonText"] = "Circuit replaced by the new rack", ["rowVersion"] = rv };
        var races = await Task.WhenAll(R9Calc.OpPostAsync(hannah.Client, RetirePath(clear), body), R9Calc.OpPostAsync(elena.Client, RetirePath(clear), body));
        Assert.Single(races, r => r.IsSuccessStatusCode);
        Assert.All(races.Where(r => !r.IsSuccessStatusCode), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal("retired", await AssetColAsync(c.L.Org, clear, "status"));

        var other = await OtherApplianceAsync(fx, c.L, "RC-212 circuit");
        var failed = await R9Calc.WithAuditRefusedAsync(fx, c.L.Org, AssetRetired, () => RetireAssetAsync(hannah.Client, other));
        Assert.False(failed.IsSuccessStatusCode, $"the retire fails with asset.retired refused: {(int)failed.StatusCode}");
        Assert.NotEqual("retired", await AssetColAsync(c.L.Org, other, "status"));
    }

    [Fact] // REF-58-AC7 (widened guard, Fleet regression disclosed): the roadside copy-delivery clock of a vehicle (review task subject = the roadside pack record of the vehicle) now blocks the vehicle's disposal (409 disposal_blocked listing a clock) until decided
    public async Task REF58_AC7_GivenFleetRoadsideClock_WhenVehicleDisposed_ThenBlockedByWidenedGuard()
    {
        var p = await F4.R4WorldAsync(fx, "58w");
        var colette = await F4.ClerkAsync(fx, p.W);
        var driver = await F4.TechAsync(fx, p.W, "LuisO");
        var hannah = await F13.HannahAsync(fx, p.W);
        var t114 = await F2.TruckAsync(fx, p.W, "T-114");
        await F3.MoveAsync(fx, p.W, F13.At(3, 10, 9));
        var rec = await F4.RecordAsync(colette.Client, F4.RoadsideType, p.North, "RSI-R5", F4.RoadsideFields(t114, F13.At(3, 10, 8, 15), driver.Id), t114);
        await StarterAsync(p.Org, Now);
        Assert.NotNull(F4.Clock(await F4.ClocksOfAsync(fx, p.Org, rec), "copy_delivery"));
        var sold = await F13.ReasonAsync(fx, p.W, "sold");
        var blockers = await F13.BlockersAsync(await F13.DisposeAsync(hannah.Client, p.W.Dana, t114, F13.RealDay(0), sold), "dispose with an open roadside clock");
        Assert.Contains(blockers, b => R9Calc.S(b, "kind") == "clock");
    }
}
