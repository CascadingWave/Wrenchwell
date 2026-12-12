using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run14.R14R5Plan;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5, REF-57 (red first, PARTIAL; RR20; spec 2.3, 3.9, 4 SignLockedAsync): the authorized company official on the signing path.
/// restrict_signing_to_templates [authorized_company_official] is checked at the slot signature (role ASSIGNMENTS at the record's site on the
/// signing date; delegation never counts; per site); a sign-only account scoped to one type and slot signs, any other scope or an expired
/// account is refused; an attached copy never replaces the slot; GET /pack-record-types/{code}/eligible-signers lists the holders before a
/// user starts; every regulated REF layout declares slot_signers, restrict_signing_to_templates or signing_open with a reason; person-only
/// and replay. Seams P1 (R14R5Plan) and: S57-1 the eligible-signers answer is {slot, templateCodes[], people[{userId, name, since}], text?}
/// (an empty people list carries a text naming that no official is assigned); S57-2 the official field (user_ref_requires_verb
/// pack_records.approve) is satisfied by the template's grant of pack_records.approve (spec 2.3; finding: the shipped template grants
/// refrigerant.sign and pack_records.sign, not pack_records.approve), or by a sign-only account issued for the type and slot.
/// </summary>
public sealed class RefrigerantR5Ref57Tests(TestDatabase fx)
{
    private static readonly string[] OfficialTypes = [PlanType, ReliefType, ScheduleExtType, StatementType];

    [Fact] // REF-57-AC1: Dev (pack_records.sign through the planner role, no template) signs the official slot: 403 template_required with one records.signature.refused and the plan stays draft; Rita locks it; the same attempt by Dev through the generic sign route is refused identically
    public async Task REF57_AC1_GivenPlanner_WhenSigningOfficialSlot_ThenTemplateRequired()
    {
        var p = await PlanWorldAsync(fx, "57a1");
        var plan = await PlanDraftAsync(fx, p, Date(5, 19));
        var dev = await DevAsync(fx, p.L);
        var seq = await R12Rec.SeqAsync(fx, p.Org);
        await IsCodeAsync(await OfficialSignAsync(fx, dev, plan, Date(5, 20)), 403, R12Rec.TemplateRequired, "Dev signs the official slot");
        Now = T(Date(5, 20), 10);
        await IsCodeAsync(await R2Pack.SignAsync(dev.Client, plan, "official_signature", fx.Password), 403, R12Rec.TemplateRequired, "Dev through the generic sign route");
        var since = await R12Rec.AuditSinceAsync(fx, p.Org, seq);
        Assert.Equal(2, since.Count(r => r.StartsWith(SignatureRefused + "|", StringComparison.Ordinal)));
        Assert.Equal("draft", await StatusOfAsync(fx, p.Org, plan));
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.Org, plan));
        await R9Calc.OkAsync(await OfficialSignAsync(fx, p.Official, plan, Date(5, 20)), "Rita signs");
        Assert.Equal(1L, await LockedAsync(fx, p.Org, plan));
    }

    [Fact] // REF-57-AC2: Rita delegates her approvals to Dev for 1 to 30 Jun; Dev (named official on the request) signs on 10 Jun: 403 template_required (assignments only); after Dana assigns Dev the template at Plant 1 with a reason, Dev signs on 12 Jun: accepted
    public async Task REF57_AC2_GivenDelegation_WhenDelegateSigns_ThenOnlyAssignmentCounts()
    {
        var p = await PlanWorldAsync(fx, "57a2");
        var dev = await WithVerbsAsync(fx, p.L.W, "Dev", [p.L.W.Plant1], "refrigerant.view", "refrigerant.create", "pack_records.view", "pack_records.create", "pack_records.sign",
            "pack_records.approve", "assets.view");
        Now = T(Date(5, 30), 9);
        var options = await R9Calc.OkAsync(await p.Official.Client.GetAsync($"{R14.V1}/delegations/options"), "the delegation options");
        var areas = options["approvalAreas"] is JsonArray a ? a.Select(x => (string?)x).OfType<string>().ToList() : [];
        var area = areas.FirstOrDefault(x => x.Contains("pack", StringComparison.Ordinal) || x.Contains("refrigerant", StringComparison.Ordinal)) ?? areas.FirstOrDefault() ?? "pack_records";
        var del = await p.Official.Client.PostAsync($"{R14.V1}/delegations", new
        {
            delegatorId = (Guid?)null, delegateId = dev.Id, startsOn = Date(6, 1), endsOn = Date(6, 30), areas = new[] { area }, allSites = false, siteIds = new[] { p.L.W.Plant1 },
            reason = "Annual leave in June",
        });
        // F1431 (Developer decision, disclosed test alignment; F1418, Rulings for Scott): authorized_company_official grants no pack_records.approve,
        // so Rita has no approval to delegate: the delegation is refused and nothing is granted; Dev, named on the request, still cannot sign
        Assert.True((int)del.StatusCode >= 400 && (int)del.StatusCode < 500, $"F1431: Rita's delegation is refused: {(int)del.StatusCode} {await BodyAsync(del)}");
        var dels = await R9Calc.OkAsync(await p.Official.Client.GetAsync($"{R14.V1}/delegations"), "Rita's delegations");
        Assert.DoesNotContain(dev.Id.ToString(), dels.ToJsonString(), StringComparison.Ordinal);
        Now = T(Date(6, 10), 9);
        var req = R9Calc.Id(await R12Rec.CreatedAsync(await NewRecAsync(p.Coord.Client, ScheduleExtType, p.L.W.Plant1, p.L.A,
            RequestFields(p.Ex, p.L.A, dev.Id, number: 1), "Extension request naming Dev"), "the request draft"));
        await IsCodeAsync(await OfficialSignAsync(fx, dev, req, Date(6, 10)), 403, R12Rec.TemplateRequired, "Dev as a delegate");
        Now = T(Date(6, 11), 9);
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(p.L.Dana, OfficialTemplate, dev.Id, p.L.W.Plant1, "Named official for Plant 1 by the board"), "assign Dev the template");
        await R9Calc.OkAsync(await OfficialSignAsync(fx, dev, req, Date(6, 12)), "Dev signs after the assignment");
        Assert.Equal(1L, await LockedAsync(fx, p.Org, req));
    }

    [Fact] // REF-57-AC3: Rita (sites Plant 1 and 2) holds the template at Plant 1 only; the Plant 2 request naming her: 403 template_required; Rita without Plant 2 in her scope gets the unknown 404; Pat (template at Plant 2) signs the Plant 2 request naming him
    public async Task REF57_AC3_GivenTemplateAtOneSite_WhenSigningOtherSite_ThenRefused()
    {
        var p = await PlanWorldAsync(fx, "57a3", alsoPlant2: true);
        var rita2 = await WithVerbsAsync(fx, p.L.W, "Rita2", [p.L.W.Plant1, p.L.W.Plant2], "refrigerant.view", "pack_records.view", "pack_records.sign", "assets.view");
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(p.L.Dana, OfficialTemplate, rita2.Id, p.L.W.Plant1, "Official for Plant 1"), "Rita2 at Plant 1");
        var pat = await OfficialAsync(fx, p.L, "Pat", p.L.W.Plant2);
        var north = await OtherApplianceAsync(fx, p.L, "DEPOT-N circuit 1", site: p.L.W.Plant2);
        Now = T(Date(4, 10), 9);
        var coord2 = await CoordAsync(fx, p.L, "Coord2", site: p.L.W.Plant2);
        var reqRita = await NewRecOkAsync(coord2.Client, ScheduleExtType, p.L.W.Plant2, north, RequestFields(p.Ex, north, rita2.Id, number: 1), "the Depot North request naming Rita");
        await IsCodeAsync(await OfficialSignAsync(fx, rita2, reqRita, Date(4, 11)), 403, R12Rec.TemplateRequired, "Rita signs at Depot North");
        await SameNotFoundAsync(() => SignRecAsync(fx, p.Official, Guid.CreateVersion7()), () => SignRecAsync(fx, p.Official, reqRita), "Rita (Plant 1 only) signs the Depot North request");
        var reqPat = await NewRecOkAsync(coord2.Client, ScheduleExtType, p.L.W.Plant2, north, RequestFields(p.Ex, north, pat.Id, number: 2), "the Depot North request naming Pat");
        await R9Calc.OkAsync(await OfficialSignAsync(fx, pat, reqPat, Date(4, 11)), "Pat signs at Depot North");
        Assert.Equal(1L, await LockedAsync(fx, p.Org, reqPat));
    }

    [Fact] // REF-57-AC4: a sign-only account for Gordon scoped to schedule_extension_request slot 1 (official), expiring in 7 days: he signs that request (locked, signer shown external sign-only); the plan type with the same account is refused (scope); after expiry he is refused; password and code each time
    public async Task REF57_AC4_GivenSignOnlyAccount_WhenSigningInAndOutOfScope_ThenOnlyScopedSigns()
    {
        var p = await PlanWorldAsync(fx, "57a4");
        Now = T(Date(4, 10), 9);
        var (_, gordon) = await R3Sig.SignOnlyPersonAsync(fx, p.L.W.X, "Gordon", T(Date(4, 17), 17), ScheduleExtType, 1);
        var req = await NewRecOkAsync(p.Coord.Client, ScheduleExtType, p.L.W.Plant1, p.L.A, RequestFields(p.Ex, p.L.A, gordon.Id, number: 1), "the request naming Gordon");
        await R3Sig.AssignAsync(p.L.Dana, req, 1, gordon.Id);
        Now = T(Date(4, 11), 10);
        var pwOnly = await R3Sig.SignAsync(fx, gordon, req, 1, R3Sig.F.Password);
        Assert.False(pwOnly.IsSuccessStatusCode, $"a sign-only signer needs password and code: {(int)pwOnly.StatusCode}");
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, gordon, req, 1, R3Sig.F.Both), "Gordon signs the request");
        Assert.Equal(1L, await LockedAsync(fx, p.Org, req));
        Assert.Contains("sign", (await RecordTextAsync(p.Coord.Client, req)).ToLowerInvariant(), StringComparison.Ordinal);
        Assert.Contains("external", (await RecordTextAsync(p.Coord.Client, req)).ToLowerInvariant(), StringComparison.Ordinal);

        var plan = await PlanDraftAsync(fx, p, Date(4, 12), change: f => f["authorized_official"] = gordon.Id.ToString());
        Now = T(Date(4, 12), 10);
        var outOfScope = await R3Sig.SignAsync(fx, gordon, plan, 1, R3Sig.F.Both);
        Assert.False(outOfScope.IsSuccessStatusCode, $"the plan type is outside Gordon's scope: {(int)outOfScope.StatusCode}");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.Org, plan));

        var req2 = await NewRecOkAsync(p.Coord.Client, ScheduleExtType, p.L.W.Plant1, p.L.A, RequestFields(p.Ex, p.L.A, gordon.Id, number: 2), "a second request naming Gordon");
        await R3Sig.AssignAsync(p.L.Dana, req2, 1, gordon.Id);
        await R3Sig.ExpiryJobAsync(p.Org, T(Date(4, 18), 9));
        Now = T(Date(4, 18), 9, 5);
        var expired = await R3Sig.SignAsync(fx, gordon, req2, 1, R3Sig.F.Both);
        Assert.False(expired.IsSuccessStatusCode, $"an expired account signs: {(int)expired.StatusCode}");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.Org, req2));
    }

    [Fact] // REF-57-AC5: an attached_copy plan with the scan: Dev moving it to final by status is refused (only the slot locks); Rita signs: locked, "uploaded copy" shown next to the signature; with no document the signature is 422 required_field
    public async Task REF57_AC5_GivenAttachedCopy_WhenStatusOrSlot_ThenOnlySlotLocks()
    {
        var p = await PlanWorldAsync(fx, "57a5");
        var doc = await DocumentAsync(fx, p.L.W, p.L.A, "Signed plan scan");
        var plan = await PlanDraftAsync(fx, p, Date(5, 19), mode: "attached_copy", signedCopy: doc);
        var dev = await DevAsync(fx, p.L);
        Now = T(Date(5, 20), 9);
        var byStatus = await R2Pack.StatusAsync(dev.Client, plan, "final", "The scan is attached");
        Assert.False(byStatus.IsSuccessStatusCode, $"a regulated record locks only through the slot: {(int)byStatus.StatusCode} {await BodyAsync(byStatus)}");
        Assert.Equal(0L, await LockedAsync(fx, p.Org, plan));
        await R9Calc.OkAsync(await OfficialSignAsync(fx, p.Official, plan, Date(5, 20)), "Rita signs the slot");
        Assert.Equal(1L, await LockedAsync(fx, p.Org, plan));
        Assert.Contains("uploaded copy", await RecordTextAsync(p.Coord.Client, plan), StringComparison.Ordinal);
        var noDoc = await PlanDraftAsync(fx, p, Date(5, 19), mode: "attached_copy");
        await IsCodeAsync(await OfficialSignAsync(fx, p.Official, noDoc, Date(5, 20)), 422, RequiredField, "attached_copy with no document");
    }

    [Fact] // REF-57-AC6: two holders at Plant 1, none at Plant 2: eligible-signers for retrofit_retirement_plan lists both with start dates at Plant 1, none with the no-official text at Plant 2; Bravo's administrator gets the unknown 404
    public async Task REF57_AC6_GivenHolders_WhenEligibleSignersRead_ThenListedPerSite()
    {
        var p = await PlanWorldAsync(fx, "57a6", alsoPlant2: true);
        var ramon = await OfficialAsync(fx, p.L, "Ramon");
        var at1 = await R9Calc.OkAsync(await p.Coord.Client.GetAsync(EligiblePath(PlanType, p.L.W.Plant1)), "eligible signers at Plant 1");
        var people = Arr(at1, "people");
        Assert.Contains(people, x => R9Calc.G(x, "userId") == p.Official.Id && R9Calc.S(x, "since") is { Length: > 0 });
        Assert.Contains(people, x => R9Calc.G(x, "userId") == ramon.Id);
        Assert.Contains(OfficialTemplate, at1.ToJsonString(), StringComparison.Ordinal);
        var coord2 = await CoordAsync(fx, p.L, "Coord2", site: p.L.W.Plant2);
        var at2 = await R9Calc.OkAsync(await coord2.Client.GetAsync(EligiblePath(PlanType, p.L.W.Plant2)), "eligible signers at Plant 2");
        Assert.Empty(Arr(at2, "people"));
        Assert.Contains("no official", at2.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var bravo = await BravoWorldAsync(fx, "57a6");
        await SameNotFoundAsync(() => bravo.Dana.GetAsync(EligiblePath(PlanType, Guid.CreateVersion7())), () => bravo.Dana.GetAsync(EligiblePath(PlanType, p.L.W.Plant1)),
            "Bravo reads Alpha's eligible signers");
    }

    [Fact] // REF-57-AC7: every regulated REF layout of the shipped file declares slot_signers, restrict_signing_to_templates or signing_open with a reason; the four official types name both; a planted layout without any of them fails the check (planted control)
    public void REF57_AC7_GivenShippedLayouts_WhenScanned_ThenEachDeclaresSigners()
    {
        var root = HvacRoot();
        var regulated = Items(root, "record_types").Where(t => t["regulated"] is JsonValue v && v.TryGetValue<bool>(out var b) && b).Select(t => (string)t["code"]!).ToHashSet();
        foreach (var t in OfficialTypes) Assert.Contains(t, regulated);
        var layouts = Items(root, "record_layouts").Where(l => regulated.Contains((string?)l["record_type_code"] ?? string.Empty)).ToList();
        var bad = layouts.Where(l => !Declares(l)).Select(l => (string)l["record_type_code"]!).ToList();
        Assert.True(bad.Count == 0, "RR20 / spec 9: regulated layouts without slot_signers, restrict_signing_to_templates or signing_open with a reason: " + string.Join(", ", bad));
        foreach (var t in OfficialTypes)
        {
            var l = layouts.Single(x => (string?)x["record_type_code"] == t);
            Assert.True(l["slot_signers"] is not null && l["restrict_signing_to_templates"] is JsonArray r && r.Any(x => (string?)x == OfficialTemplate),
                $"REF-57: {t} names slot_signers and restrict_signing_to_templates [{OfficialTemplate}]");
        }

        Assert.False(Declares(new JsonObject { ["record_type_code"] = "planted_layout", ["fields"] = new JsonArray() }), "the planted layout without any signing key fails the check");
        Assert.False(Declares(new JsonObject { ["record_type_code"] = "planted_layout", ["signing_open"] = true }), "signing_open without a reason fails the check");
    }

    private static bool Declares(JsonObject l) =>
        l["slot_signers"] is JsonObject or JsonArray
        || l["restrict_signing_to_templates"] is JsonArray { Count: > 0 }
        || (l["signing_open"] is JsonObject o && o["reason"] is JsonValue rv && rv.TryGetValue<string>(out var s) && s.Trim().Length >= 10)
        || (l["signing_open"] is JsonValue && l["signing_open_reason"] is JsonValue r2 && r2.TryGetValue<string>(out var s2) && s2.Trim().Length >= 10);

    [Fact] // REF-57-AC8: AI and rule actors signing: 403 regulated_action_person_only with records.regulatedaction.refused; Rita's sign request five times: one signature, replays 409 record_locked; NC1 Rita reads the plan 200, NC2 Rita signs a valid draft 200
    public async Task REF57_AC8_GivenNonPersonsAndReplay_WhenSigning_ThenPersonOnlyAndOnce()
    {
        var p = await PlanWorldAsync(fx, "57a8");
        var plan = await PlanDraftAsync(fx, p, Date(5, 19));
        var refusals = await AuditAsync(fx, p.Org, RegulatedRefused);
        // F1430 (= F1105, Developer refinement: a person behind a refused source meets visibility first, a non-person kind the guard first): import and sync cannot see the plan and get the unknown 404 first; nothing is signed (asserted below)
        await NonPersonsRefusedOrHiddenAsync(p.Org, "RecordSignatureService", "SignAsync", new { slotNo = 1, password = fx.Password }, [plan], "sign the plan");
        Assert.True(await AuditAsync(fx, p.Org, RegulatedRefused) > refusals, "records.regulatedaction.refused survives the refusal");
        var key = await KeySend5Async(fx, p.L, HttpMethod.Post, R3Sig.SignaturesPath(plan), R3Sig.SigBody(1, 1, fx.Password, null));
        Assert.Equal(HttpStatusCode.Forbidden, key.StatusCode);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.Org, plan));
        await R9Calc.OkAsync(await OfficialSignAsync(fx, p.Official, plan, Date(5, 20)), "NC2: Rita signs");
        for (var i = 0; i < 4; i++) await ReplayRefusedAsync(await OfficialSignAsync(fx, p.Official, plan, Date(5, 20)), $"replay {i + 2}"); // F1427 (Developer decision, disclosed by H25): either 409 code
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, p.Org, plan));
        _ = await R2Pack.GetAsync(p.Official.Client, plan); // NC1
    }
}
