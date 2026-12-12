using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6b fix slice (QA28, red first): the R6 runtime validation defects (dev_scratch\r6\runtime_validation_r6.md R6-D1 to R6-D4, O-1) on
/// the SHIPPED Safety content (R12R6 world: Plant 1 Chicago, Plant 2 New York, every shipped Safety file on at both). Rulings F1016, F1017,
/// F1018 (dev_status.md R6) bind. Synthetic data only. Each scenario has a sibling-path and a cross-org test. QA seams assumed (the Developer
/// honours them or raises them):
/// Q1. R6-D1: a slots_signed close requirement that carries a message (the shipped safety_incident close_requires[0].message "The incident
///     needs its approval signature before it closes.") names the open item by that message: the 409 close_requirements_open items[] is
///     exactly [message] and the detail carries it; no item says "Slot 1 (...) is not signed.". A slots_signed rule with no message (the
///     shipped procedure_exchange [1, 2]) keeps "Slot {n} ({label}) is not signed." (sibling). The codes list ("slot:1") is not asserted.
/// Q2. R6-D2 / F1016 (RS privacy, conservative): GET /pack-records/{id} carries ownerView (bool) and statusLabel (the label of the record's
///     status in its layout's status list). ownerView is true only when the caller reads the record through the owner-visible exception
///     alone (the creator, the type hidden from them); a reader the visibility rule names gets ownerView false (also when that reader is the
///     creator). The owner's GET of signature-slots, signatures, signatures/pending, entries, links and retention stay the unknown-id 404 with
///     the body of that caller's unknown id on the same route (no widening).
/// Q3. R6-D3 / F1017 (RS identity): GET /pack-records/people?siteId={site}&amp;recordType={code} answers 200 { items: [{ id, name }] } - the
///     ACTIVE people at the site, each item exactly the keys id and name - to a caller holding pack_records.create OR pack_records.edit at
///     that site; a caller without either verb there, at another site, or of another organization gets exactly what an unknown siteId gets
///     (same status and body, not 200). Inactive people and people of other sites only are absent. The read writes no audit row. For an
///     existing record the record-scoped GET /pack-records/{id}/people (the F868 pattern of /lockout-records/{id}/people) answers the same
///     shape to a caller who can view the record, and the unknown-id 404 to anyone who cannot.
/// Q4. R6-D4 / F1018: GET /records/record-types/{code}/signature-levels answers 200 { items: [...] } (the type's levels, or empty) for every
///     pack-coded record type GET /records/record-types lists to the caller - the pack permit types (table app.work_order_permit, e.g.
///     safety_permits_permit_cse_entry) included; an unknown code stays the unknown-type 404; another organization's level rows never appear.
/// Q5. Observation O-1: the incident a request converts to is titled "Incident from " + the reference as the request screens print it
///     (displayReference: an 8-character code as XXXX-XXXX, with the dash).
/// </summary>
public sealed class R6bFixTests(TestDatabase fx)
{
    private static async Task<(int Status, string Body)> AnswerAsync(HttpResponseMessage r) =>
        ((int)r.StatusCode, Regex.Replace(await r.Content.ReadAsStringAsync(), "\"traceId\"\\s*:\\s*\"[^\"]*\"", "\"traceId\":\"\""));

    /// <summary>The refusal of the real id is the unknown-id 404 of that caller on the same route (same body).</summary>
    private static async Task SameAsUnknownAsync(Func<Guid, Task<HttpResponseMessage>> call, Guid real, string what)
    {
        var unknown = await R12Rec.NotFoundAsync(await call(Guid.CreateVersion7()), what + " (unknown id)");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await call(real), what));
    }

    private static List<string> ItemsOf(string body) =>
        ((JsonNode.Parse(body) as JsonObject)?["items"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? string.Empty).ToList() ?? [];

    // ============================================================================ R6-D1 close refusal in the layout's words

    private const string ApprovalMessage = "The incident needs its approval signature before it closes.";

    [Fact] // R6-D1: INC-0007 investigating, no approval: Lee's close is 409 close_requirements_open whose single item is the shipped layout message (not the generic slot text); the detail carries it; the incident stays investigating
    public async Task R6B_D1_GivenIncidentWithoutApproval_WhenCloseRefused_ThenTheItemIsTheLayoutMessage()
    {
        var w = await R6Inv.WorldAsync(fx, "b-d1a");
        var inc = await R6Inv.Inc0007Async(w);
        await R6Inv.InvestigateAsync(w, inc);

        var body = await R9Calc.RefusedAsync(await R2Pack.StatusAsync(w.Lee.Client, inc, "closed"), 409, R6Inv.CloseOpen, null, "close without the approval");
        var items = ItemsOf(body);
        Assert.Equal([ApprovalMessage], items);
        Assert.Contains(ApprovalMessage, (string?)(JsonNode.Parse(body) as JsonObject)?["detail"] ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(items, i => i.Contains("is not signed", StringComparison.Ordinal));
        Assert.Equal("investigating", (string?)(await R6Inv.ReadAsync(w.Lee.Client, inc))["status"]);
    }

    [Fact] // R6-D1 sibling paths: once Dana signs the approval the close succeeds; the procedure exchange (shipped slots_signed [1, 2] with no message) keeps "Slot 2 (contractor acknowledged) is not signed." as its only item
    public async Task R6B_D1_SIBLING_GivenApprovalOrMessagelessSlotRule_WhenClosing_ThenClosedOrSlotText()
    {
        var w = await R6Inv.WorldAsync(fx, "b-d1s");
        var inc = await R6Inv.Inc0007Async(w);
        await R6Inv.InvestigateAsync(w, inc);
        Now = R12R6.Nyc(2027, 5, 20, 10);
        await R9Calc.OkAsync(await R6Inv.ApproveAsync(fx, w.Dana, inc), "Dana signs the approval");
        await R9Calc.OkAsync(await R2Pack.StatusAsync(w.Dana.Client, inc, "closed"), "Dana closes INC-0007");

        var lw = await R12Lock.WorldAsync(fx, "r6b-d1s");
        var wo = await R12Lock.OrderAsync(fx, lw, lw.Press4, "WO-1060 Delta Electric panel work");
        Now = R12Lock.Mar8(8, 30);
        var ex = R9Calc.Id(await R12Rec.CreatedAsync(await R12Lock.CreateExchangeAsync(lw.Dev.Client, R12Lock.ExchangeBody(wo)), "Dev records the exchange"));
        await R3Sig.SignOkAsync(fx, lw.Dev, ex, 1, what: "Dev signs slot 1");
        var body = await R9Calc.RefusedAsync(await R12Lock.CloseAsync(lw.Dev.Client, ex, "acknowledged"), 409, R12Lock.CloseOpen, null, "close the exchange with slot 1 only");
        Assert.Equal(["Slot 2 (contractor acknowledged) is not signed."], ItemsOf(body));
    }

    [Fact] // R6-D1 cross-org and other site: Bruno (Bravo) and Mo (Supervisor at Plant 1) closing INC-0007 get the unknown-id 404 (same body); no message, the incident stays investigating
    public async Task R6B_D1_GivenOtherOrgOrSite_WhenClosing_ThenUnknownIdNotFoundAndNoMessage()
    {
        var w = await R6Inv.WorldAsync(fx, "b-d1x");
        var inc = await R6Inv.Inc0007Async(w);
        await R6Inv.InvestigateAsync(w, inc);
        var bravo = await R12R6.BravoAsync(fx, "b-d1x");
        // QA28 set-up (run 1): the baseline Supervisor holds no pack_records verb, so the status route answered its 403 before the record was
        // looked at; Mo holds pack_records view and edit at Plant 1 only, so the other-site refusal (the unknown-id 404) is what is reached
        var mo = await R4P.PersonAsync(fx, w.X, "Mo", [w.W.Plant1], "pack_records.view", "pack_records.edit");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bruno"), (mo.Client, "Mo (Plant 1 only)") })
        {
            await SameAsUnknownAsync(id => R2Pack.StatusAsync(c, id, "closed"), inc, $"{who} closes INC-0007");
            Assert.DoesNotContain(ApprovalMessage, await (await R2Pack.StatusAsync(c, inc, "closed")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Equal("investigating", (string?)(await R6Inv.ReadAsync(w.Lee.Client, inc))["status"]);
    }

    // ============================================================================ R6-D2 / F1016 the owner view

    private sealed record Own(R12R6.World W, R2Pack.Person Tom, R2Pack.Person Lee, Guid Incident);

    /// <summary>Tom (Technician + authorized_employee at Plant 2: no incident view) reports INC-0011 at Plant 2; Lee (Supervisor + safety_coordinator at Plant 2) is a named reader.</summary>
    private async Task<Own> OwnAsync(string key)
    {
        var w = await R12R6.WorldAsync(fx, key);
        var tom = await R12R6.PersonAsync(fx, w, "Tom", BaselineRoles.Technician, R12R6.AuthorizedEmployee, w.Plant2);
        var lee = await R12R6.PersonAsync(fx, w, "Lee", BaselineRoles.Supervisor, R12R6.SafetyCoordinator, w.Plant2);
        Now = R12R6.Nyc(2027, 5, 13, 11);
        var inc = await R6Inc.IncidentAsync(tom.Client, w.Plant2, "INC-0011");
        return new Own(w, tom, lee, inc);
    }

    private static readonly string[] OwnerHiddenReads = ["signature-slots", "signatures", "signatures/pending", "entries", "links", "retention"];

    [Fact] // F1016: Tom reads his own INC-0011: 200 with ownerView true and statusLabel "Open"; his signature-slots, signatures, signatures/pending, entries, links and retention reads each stay the unknown-id 404 (same body as his random id on that route)
    public async Task R6B_D2_GivenOwnerWithoutIncidentView_WhenReading_ThenOwnerViewAndLabelAndPanelsStayHidden()
    {
        var o = await OwnAsync("b-d2a");
        var rec = await R6Inc.ReadAsync(o.Tom.Client, o.Incident, "Tom reads his own INC-0011");
        Assert.True(rec["ownerView"] is JsonValue v && v.TryGetValue<bool>(out var ov) && ov, $"ownerView true on the owner's read: {rec.ToJsonString()}");
        Assert.Equal("open", (string?)rec["status"]);
        Assert.Equal("Open", R9Calc.S(rec, "statusLabel"));
        Assert.Equal(R6Inc.WhatHappened, R2Pack.Field(rec, "what_happened")); // the record's own fields stay readable (F907)

        foreach (var sub in OwnerHiddenReads)
            await SameAsUnknownAsync(id => o.Tom.Client.GetAsync($"{R12R6.PackRecords}/{id}/{sub}"), o.Incident, $"Tom reads {sub} of his own INC-0011");
    }

    [Fact] // F1016 sibling paths: Lee (named reader) gets ownerView false and statusLabel "Open" and reads the signature slots (200); after Dana moves INC-0011 to investigating Tom's statusLabel is "Investigating"; Dana's own INC-0007 (creator AND named reader) is ownerView false
    public async Task R6B_D2_SIBLING_GivenNamedReaderOrStatusChange_WhenReading_ThenNoOwnerViewAndTheLabelFollows()
    {
        var o = await OwnAsync("b-d2s");
        var lee = await R6Inc.ReadAsync(o.Lee.Client, o.Incident, "Lee reads INC-0011");
        Assert.True(lee["ownerView"] is JsonValue lv && lv.TryGetValue<bool>(out var lo) && !lo, $"ownerView false for a named reader: {lee.ToJsonString()}");
        Assert.Equal("Open", R9Calc.S(lee, "statusLabel"));
        await R9Calc.OkAsync(await o.Lee.Client.GetAsync($"{R12R6.PackRecords}/{o.Incident}/signature-slots"), "Lee reads the signature slots");

        Now = R12R6.Nyc(2027, 5, 14, 9);
        await R9Calc.OkAsync(await R2Pack.StatusAsync(o.W.Dana.Client, o.Incident, "investigating"), "Dana moves INC-0011 to investigating");
        var tom = await R6Inc.ReadAsync(o.Tom.Client, o.Incident, "Tom reads INC-0011 again");
        Assert.Equal("Investigating", R9Calc.S(tom, "statusLabel"));

        var own = await R6Inc.IncidentAsync(o.W.Dana.Client, o.W.Plant2);
        var dana = await R6Inc.ReadAsync(o.W.Dana.Client, own, "Dana reads her own INC-0007");
        Assert.True(dana["ownerView"] is JsonValue dv && dv.TryGetValue<bool>(out var d) && !d, $"ownerView false when the creator is also a named reader: {dana.ToJsonString()}");
    }

    [Fact] // F1016 cross-org and other site: Bruno (Bravo, incident pack on) and Mo (Supervisor at Plant 1) get the unknown-id 404 (same body) on INC-0011 and on each panel read; Ben (Tom's rights, not the creator) too
    public async Task R6B_D2_GivenOtherOrgSiteOrNonOwner_WhenReading_ThenUnknownIdEverywhere()
    {
        var o = await OwnAsync("b-d2x");
        var bravo = await R12R6.BravoAsync(fx, "b-d2x");
        await R12R6.ShippedOnAsync(fx, bravo, bravo.South);
        var mo = await R2Pack.BaselinePersonAsync(fx, o.W.X, BaselineRoles.Supervisor, "Mo", o.W.Plant1);
        var ben = await R12R6.PersonAsync(fx, o.W, "Ben", BaselineRoles.Technician, R12R6.AuthorizedEmployee, o.W.Plant2);
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bruno"), (mo.Client, "Mo (Plant 1 only)"), (ben.Client, "Ben (not the creator)") })
        {
            await SameAsUnknownAsync(id => R12R6.GetAsync(c, id), o.Incident, $"{who} reads INC-0011");
            Assert.DoesNotContain("ownerView", await (await R12R6.GetAsync(c, o.Incident)).Content.ReadAsStringAsync(), StringComparison.Ordinal);
            foreach (var sub in OwnerHiddenReads)
                await SameAsUnknownAsync(id => c.GetAsync($"{R12R6.PackRecords}/{id}/{sub}"), o.Incident, $"{who} reads {sub} of INC-0011");
        }
    }

    // ============================================================================ R6-D3 / F1017 people of a site for person fields

    private static string PeoplePath(Guid site, string type) => $"{R12R6.PackRecords}/people?siteId={site}&recordType={type}";

    private sealed record Ppl(R12R6.World W, Guid Kim, string KimName, Guid Ina, string InaName, Guid Mo, string MoName);

    /// <summary>Kim (Technician at Plant 2), Ina (Technician at Plant 2, deactivated), Mo (Technician at Plant 1 only), next to Dana (Plant 1 and 2).</summary>
    private async Task<Ppl> PeopleWorldAsync(string key)
    {
        var w = await R12R6.WorldAsync(fx, key);
        var tech = await fx.RoleIdAsync(w.Org, BaselineRoles.Technician);
        var kimName = $"Kim {Hex(4)}";
        var kim = await fx.CreateUserWithRoleAsync(w.Org, kimName, $"kim.{Hex(8)}@{w.X.O.Org.Code}.test", tech, [w.Plant2]);
        var inaName = $"Ina {Hex(4)}";
        var ina = await fx.CreateUserWithRoleAsync(w.Org, inaName, $"ina.{Hex(8)}@{w.X.O.Org.Code}.test", tech, [w.Plant2]);
        await R3bQa.DeactivateAsync(w.Alex, ina, "Left the company (QA28)");
        var moName = $"Mo {Hex(4)}";
        var mo = await fx.CreateUserWithRoleAsync(w.Org, moName, $"mo.{Hex(8)}@{w.X.O.Org.Code}.test", tech, [w.Plant1]);
        return new Ppl(w, kim, kimName, ina, inaName, mo, moName);
    }

    private static void ActiveAtPlant2Only(Ppl p, JsonObject body, string who)
    {
        var items = R9Calc.Items(body);
        Assert.NotEmpty(items);
        foreach (var it in items)
            Assert.Equal(["id", "name"], it.Select(x => x.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());
        var byId = items.ToDictionary(i => R9Calc.Id(i), i => R9Calc.S(i, "name"));
        Assert.True(byId.ContainsKey(p.Kim), $"{who}: {p.KimName} (active at Plant 2) is listed");
        Assert.Equal(p.KimName, byId[p.Kim]);
        Assert.True(byId.ContainsKey(p.W.Dana.Id), $"{who}: Dana (active at Plant 1 and 2) is listed");
        Assert.Equal(p.W.Dana.Name, byId[p.W.Dana.Id]);
        Assert.False(byId.ContainsKey(p.Ina), $"{who}: the deactivated {p.InaName} is absent");
        Assert.False(byId.ContainsKey(p.Mo), $"{who}: {p.MoName} of Plant 1 only is absent");
        var text = body.ToJsonString();
        Assert.DoesNotContain("@", text, StringComparison.Ordinal);
        foreach (var word in new[] { "email", "role", "status", "site", "phone" }) Assert.DoesNotContain($"\"{word}", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // F1017: Dana (Technician + safety_coordinator: pack_records.create and edit at Plant 2, no users.view) reads the Plant 2 people for ppe_training: active Plant 2 people with id and name only; the deactivated Ina and Plant 1's Mo are absent; the read writes no audit row
    public async Task R6B_D3_GivenCreatorWithoutUsersView_WhenReadingSitePeople_ThenActiveSitePeopleWithIdAndNameOnly()
    {
        var p = await PeopleWorldAsync("b-d3a");
        Assert.Equal(HttpStatusCode.Forbidden, (await p.W.Dana.Client.GetAsync($"{R12R6.V1}/users?status=active&pageSize=200")).StatusCode); // the R6-D3 premise
        var seq = await R12R6.SeqAsync(fx, p.W.Org);
        var body = await R9Calc.OkAsync(await p.W.Dana.Client.GetAsync(PeoplePath(p.W.Plant2, R12R6.PpeTraining)), "Dana reads the Plant 2 people");
        ActiveAtPlant2Only(p, body, "Dana");
        Assert.Empty(await R12R6.AuditSinceAsync(fx, p.W.Org, seq));
    }

    [Fact] // F1017 sibling paths: a person with pack_records.edit only (no create) at Plant 2 gets the same list; for an existing incident at Plant 2 the record-scoped GET /pack-records/{id}/people gives Lee (a reader) the same list; no audit row
    public async Task R6B_D3_SIBLING_GivenEditOnlyOrAnExistingRecord_WhenReadingPeople_ThenTheSameList()
    {
        var p = await PeopleWorldAsync("b-d3s");
        var editor = await R4P.PersonAsync(fx, p.W.X, "Eda", [p.W.Plant2], "pack_records.view", "pack_records.edit");
        var dana = R9Calc.Items(await R9Calc.OkAsync(await p.W.Dana.Client.GetAsync(PeoplePath(p.W.Plant2, R12R6.PpeTraining)), "Dana")).Select(i => R9Calc.Id(i)).OrderBy(g => g).ToList();
        var edit = await R9Calc.OkAsync(await editor.Client.GetAsync(PeoplePath(p.W.Plant2, R12R6.PpeTraining)), "Eda (edit only)");
        ActiveAtPlant2Only(p, edit, "Eda");
        Assert.Equal(dana, R9Calc.Items(edit).Select(i => R9Calc.Id(i)).OrderBy(g => g).ToList());

        var lee = await R12R6.PersonAsync(fx, p.W, "Lee", BaselineRoles.Supervisor, R12R6.SafetyCoordinator, p.W.Plant2);
        Now = R6Inc.Created;
        var inc = await R6Inc.IncidentAsync(p.W.Dana.Client, p.W.Plant2);
        var seq = await R12R6.SeqAsync(fx, p.W.Org);
        var scoped = await R9Calc.OkAsync(await lee.Client.GetAsync($"{R12R6.PackRecords}/{inc}/people"), "Lee reads the incident's people");
        ActiveAtPlant2Only(p, scoped, "Lee (record-scoped)");
        Assert.Empty(await R12R6.AuditSinceAsync(fx, p.W.Org, seq));
    }

    [Fact] // F1017 refusals: Sam (pack_records.view only at Plant 2), Pia (create at Plant 1 only, asking Plant 2) and Bruno (Bravo administrator, asking Alpha's Plant 2) each get exactly what an unknown siteId gets them (never 200, no name); the record-scoped read is the unknown-id 404 for Bruno and Mo (Supervisor at Plant 1)
    public async Task R6B_D3_GivenNoVerbOtherSiteOrOtherOrg_WhenReadingPeople_ThenLikeAnUnknownSite()
    {
        var p = await PeopleWorldAsync("b-d3x");
        var sam = await R4P.PersonAsync(fx, p.W.X, "Sam", [p.W.Plant2], "pack_records.view");
        var pia = await R4P.PersonAsync(fx, p.W.X, "Pia", [p.W.Plant1], "pack_records.view", "pack_records.create");
        var bravo = await R12R6.BravoAsync(fx, "b-d3x");
        await R12R6.ShippedOnAsync(fx, bravo, bravo.South);
        foreach (var (c, who) in new[] { (sam.Client, "Sam (view only)"), (pia.Client, "Pia (Plant 1 only)"), (bravo.AdminA, "Bruno (Bravo)") })
        {
            var real = await AnswerAsync(await c.GetAsync(PeoplePath(p.W.Plant2, R12R6.PpeTraining)));
            var unknown = await AnswerAsync(await c.GetAsync(PeoplePath(Guid.CreateVersion7(), R12R6.PpeTraining)));
            Assert.NotEqual(200, real.Status);
            Assert.Equal(unknown, real);
            Assert.DoesNotContain(p.KimName, real.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(p.W.Dana.Name, real.Body, StringComparison.Ordinal);
        }

        Now = R6Inc.Created;
        var inc = await R6Inc.IncidentAsync(p.W.Dana.Client, p.W.Plant2);
        var moSup = await R2Pack.BaselinePersonAsync(fx, p.W.X, BaselineRoles.Supervisor, "MoS", p.W.Plant1);
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bruno"), (moSup.Client, "Mo (Supervisor at Plant 1)") })
            await SameAsUnknownAsync(id => c.GetAsync($"{R12R6.PackRecords}/{id}/people"), inc, $"{who} reads the incident's people");
    }

    // ============================================================================ R6-D4 / F1018 signature levels of a pack permit type

    private static string LevelsPath(string code) => $"{R12R6.V1}/records/record-types/{Uri.EscapeDataString(code)}/signature-levels";

    private static async Task<List<(string Code, string Table)>> ListedPackTypesAsync(ApiClient c)
    {
        var res = await c.GetAsync($"{R12R6.V1}/records/record-types");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"GET /records/record-types: {(int)res.StatusCode} {text}");
        var node = JsonNode.Parse(text);
        var arr = node as JsonArray ?? (node?["items"] as JsonArray) ?? [];
        return [.. arr.OfType<JsonObject>().Where(t => R9Calc.S(t, "packCode") is { Length: > 0 }).Select(t => (R9Calc.S(t, "code")!, R9Calc.S(t, "tableName") ?? string.Empty))];
    }

    private static async Task<string> CseEntryCodeAsync(ApiClient c)
    {
        var types = await ListedPackTypesAsync(c);
        var cse = types.Where(t => t.Code.EndsWith("cse_entry", StringComparison.Ordinal) && t.Table == "app.work_order_permit").Select(t => t.Code).ToList();
        return Assert.Single(cse); // set-up truth: the retention page lists the shipped permit cse_entry type (RV R6 section 10)
    }

    [Fact] // F1018: Alex reads the signature levels of the shipped permit type safety_permits_permit_cse_entry (the retention page lists it): 200 with an empty items list; every pack-coded type the page lists answers 200 with items
    public async Task R6B_D4_GivenPackPermitType_WhenReadingSignatureLevels_Then200LevelsOrEmpty()
    {
        var w = await R12R6.WorldAsync(fx, "b-d4a");
        var cse = await CseEntryCodeAsync(w.Alex);
        var body = await R9Calc.OkAsync(await w.Alex.GetAsync(LevelsPath(cse)), $"levels of {cse}");
        Assert.True(body["items"] is JsonArray, $"items is a list: {body.ToJsonString()}");
        Assert.Empty(R9Calc.Items(body));

        var refused = new List<string>();
        foreach (var (code, table) in await ListedPackTypesAsync(w.Alex))
        {
            var res = await w.Alex.GetAsync(LevelsPath(code));
            if (res.StatusCode != HttpStatusCode.OK) refused.Add($"{code} ({table}): {(int)res.StatusCode}");
        }

        Assert.True(refused.Count == 0, "every listed pack-coded type answers 200: " + string.Join(" | ", refused));
    }

    [Fact] // F1018 sibling paths: a pack record type (ppe_training) still answers 200; an unknown code stays the unknown-type 404; a level row of the permit type set up for Alpha is listed to Alex (the levels, not only empty)
    public async Task R6B_D4_SIBLING_GivenPackRecordTypeUnknownCodeAndALevelRow_WhenReading_ThenAsBeforeAndTheRowListed()
    {
        var w = await R12R6.WorldAsync(fx, "b-d4s");
        await R9Calc.OkAsync(await w.Alex.GetAsync(LevelsPath(R12R6.PpeTraining)), "levels of ppe_training");
        Assert.Equal(HttpStatusCode.NotFound, (await w.Alex.GetAsync(LevelsPath("qa28_no_such_type_" + Hex(6)))).StatusCode);

        var cse = await CseEntryCodeAsync(w.Alex);
        var row = await AlphaLevelRowAsync(w, cse);
        var items = R9Calc.Items(await R9Calc.OkAsync(await w.Alex.GetAsync(LevelsPath(cse)), $"levels of {cse} with a row"));
        Assert.Contains(items, i => R9Calc.Id(i) == row);
    }

    [Fact] // F1018 cross-org: Bravo (Safety packs on) reads the cse_entry levels: 200 and Alpha's level row never appears; Bravo with no pack on gets the unknown-type 404 like an unknown code (the type is not on its list)
    public async Task R6B_D4_GivenOtherOrg_WhenReadingTheLevels_ThenNoAlphaRow()
    {
        var w = await R12R6.WorldAsync(fx, "b-d4x");
        var cse = await CseEntryCodeAsync(w.Alex);
        var row = await AlphaLevelRowAsync(w, cse);

        var bravo = await R12R6.BravoAsync(fx, "b-d4x");
        var off = await AnswerAsync(await bravo.AdminA.GetAsync(LevelsPath(cse)));
        var unknown = await AnswerAsync(await bravo.AdminA.GetAsync(LevelsPath("qa28_no_such_type_" + Hex(6))));
        Assert.Equal(404, off.Status);
        Assert.Equal(unknown.Status, off.Status);
        Assert.DoesNotContain(row.ToString(), off.Body, StringComparison.OrdinalIgnoreCase);

        await R12R6.ShippedOnAsync(fx, bravo, bravo.South);
        var on = await bravo.AdminA.GetAsync(LevelsPath(cse));
        var text = await on.Content.ReadAsStringAsync();
        Assert.True(on.StatusCode == HttpStatusCode.OK, $"Bravo with the permit pack on: 200, got {(int)on.StatusCode}: {text}");
        Assert.DoesNotContain(row.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Set-up (superuser insert, never asserted as a write path): one approved simple level row of <paramref name="code"/> for Alpha from 2027-01-01.</summary>
    private async Task<Guid> AlphaLevelRowAsync(R12R6.World w, string code)
    {
        var typeId = await R12Pack.OwnerAsync<Guid>(fx, "SELECT id FROM rules.record_type WHERE code = @c", ("c", code));
        var id = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.record_type_signature_level (org_id, id, record_type_id, level, effective_from, reason, proposed_by, proposed_at, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, @t, 'simple', DATE '2027-01-01', 'QA28 set-up level row', @u, now(), @u, now(), @u, @u)
            """, ("o", w.Org), ("id", id), ("t", typeId), ("u", w.X.AdminAId));
        return id;
    }

    // ============================================================================ O-1 the incident title carries the printed reference

    /// <summary>The reference as the request screens print it (frontend displayReference): an 8-character code as XXXX-XXXX.</summary>
    private static string Printed(string code)
    {
        var bare = code.Replace("-", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        return bare.Length == 8 ? $"{bare[..4]}-{bare[4..]}" : code;
    }

    private Task<string> ReferenceAsync(Guid org, Guid request) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT reference_code FROM app.work_request WHERE id = @r", ("r", request)));

    [Fact] // O-1: DanaR converts Tom's safety concern: the incident is titled "Incident from XXXX-XXXX" (the reference as printed, with the dash)
    public async Task R6B_O1_GivenConvertedRequest_WhenTheIncidentIsMade_ThenTheTitleCarriesThePrintedReference()
    {
        var r = await R6Inv.RequestWorldAsync(fx, "b-o1a");
        var req = await R6Inv.RequestAsync(r);
        var made = await R12Rec.CreatedAsync(await R6Inv.ConvertAsync(r.Dana.Client, req), "DanaR converts the request");
        var inc = R6Inv.IncidentIdOf(made);
        var printed = Printed(await ReferenceAsync(r.Org, req));
        Assert.Contains("-", printed, StringComparison.Ordinal); // set-up truth: the shipped reference is printed grouped
        var view = await R6Inv.ReadAsync(r.Dana.Client, inc);
        Assert.Equal($"Incident from {printed}", (string?)view["title"]);
    }

    [Fact] // O-1 sibling path: the incident list searched by the printed reference finds the converted incident for DanaR; a second request's incident carries its own reference
    public async Task R6B_O1_SIBLING_GivenThePrintedReference_WhenSearchingTheIncidentList_ThenFound()
    {
        var r = await R6Inv.RequestWorldAsync(fx, "b-o1s");
        var req = await R6Inv.RequestAsync(r);
        var inc = R6Inv.IncidentIdOf(await R12Rec.CreatedAsync(await R6Inv.ConvertAsync(r.Dana.Client, req), "DanaR converts the request"));
        var printed = Printed(await ReferenceAsync(r.Org, req));
        var found = await R9Calc.ListAsync(r.Dana.Client, $"{R12R6.PackRecords}?type={R12R6.Incident}&q={Uri.EscapeDataString(printed)}");
        Assert.Contains(found, x => R9Calc.Id(x) == inc);

        var req2 = await R6Inv.RequestAsync(r, "Oil on the floor at line 3");
        var inc2 = R6Inv.IncidentIdOf(await R12Rec.CreatedAsync(await R6Inv.ConvertAsync(r.Rita.Client, req2), "Rita converts the second request"));
        Assert.Equal($"Incident from {Printed(await ReferenceAsync(r.Org, req2))}", (string?)(await R6Inv.ReadAsync(r.Rita.Client, inc2))["title"]);
    }

    [Fact] // O-1 cross-org: Bruno (Bravo administrator) converting Alpha's request gets the request's unknown-id 404 (same body); no incident is made and the reference never appears
    public async Task R6B_O1_GivenOtherOrg_WhenConverting_ThenUnknownIdAndNoIncident()
    {
        var r = await R6Inv.RequestWorldAsync(fx, "b-o1x");
        var req = await R6Inv.RequestAsync(r);
        var bravo = await R12R6.BravoAsync(fx, "b-o1x");
        await R12R6.ShippedOnAsync(fx, bravo, bravo.South);
        var before = await R6Inv.IncidentsAsync(fx, r.Org);
        await SameAsUnknownAsync(id => R6Inv.ConvertAsync(bravo.AdminA, id), req, "Bruno converts Alpha's request");
        var text = await (await R6Inv.ConvertAsync(bravo.AdminA, req)).Content.ReadAsStringAsync();
        var code = await ReferenceAsync(r.Org, req);
        Assert.DoesNotContain(code, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Printed(code), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await R6Inv.IncidentsAsync(fx, r.Org));
    }
}
