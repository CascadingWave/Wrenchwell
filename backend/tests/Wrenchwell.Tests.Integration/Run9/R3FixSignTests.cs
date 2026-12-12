using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3-FIX (QA, red first): one test per R3 review item S1, A to H (r3fix_items.md). Mutable-clock host (R9Clk), the R3Sig and R2Pack
/// fixtures (test_pack, January 2027 Chicago instants). Synthetic data only. QA readings (stated, the Developer honours them or raises them):
/// S1. The route sweep takes every GET endpoint whose RequirePermission area is pack_records (the pack record, signing, slot rule, step-up,
///     procedure authorization, certification and clearance rule reads) from the API's EndpointDataSource; {id} is a record (or, under
///     /certifications, a certification) NOT assigned to the external caller, query parameters get the values of a fixture dictionary by the
///     handler's parameter names (called once without and once with them). A response "sees" data when its body contains a marker of the
///     organization's data not tied to the caller's assigned record (an unassigned record's id and title, an internal person's id and name on a
///     procedure authorization, a certification id, a step-up setting id, the clearance rule ids, the slot rule ids of other record types). Any
///     status is accepted (404, 403, 200 with nothing). The sweep is a Theory over the external account kind (sign_only, and since Run 9 R4
///     external_read: the in-scope record of an external_read account plays the assigned record). Control: an internal pack_records.view person
///     sees the markers. R4_S1 sweeps the R4 read routes (qualifications, requirements, visibility rules, external accounts, location and
///     storeroom fields and flags) the same way for both kinds.
/// A.  The non-two-factor signing is a credential-free Simple slot signing (test_pack_extension_request slot 1, session method on a personal
///     device), which goes through the same session stamp as the work-order Simple signing named by the item; the step-up facts are read on
///     GET /pack-records/{id}/signature-policy (pack_records.sign) so the item B guard does not mask item A.
/// B.  GET /signature-policy?recordId= (the pack branch) answers a sign-only signer (pack_records.sign, no work_orders.sign) and an internal
///     pack signer without work_orders.sign; a work_orders.sign holder without pack_records.sign is refused 403; the work-order branch keeps
///     work_orders.sign (403 for a pack-only signer).
/// C.  A sign-only person assigned outside the account's record type or slot: 422 (any 422; nothing stored); an assignment that exists anyway
///     (written by set-up SQL) is re-checked at signing: 403 signature_not_expected, nothing stored.
/// E.  The alert is forced to fail by refusing its audit row security.alert.unauthorized_use in the database (R9Calc.WithAuditRefusedAsync):
///     the third denial still answers 403 and its security.access_denied row is kept.
/// F.  Site East in Asia/Tokyo: at 2027-01-19 20:00Z the organization date (America/Chicago) is 01-19 and the latest site-local today 01-20.
/// H.  Three further fixture packs, each with one slot rule the database CHECKs refuse: switch-on answers 422 slot_rule_invalid (or the content
///     is refused at registration, R3Sig Q1), and no slot rule of the pack's type is stored.
/// </summary>
public sealed class R3FixSignTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Expiry = Local(20, 17);

    private sealed record SignOnlySetup(R9Calc.Ctx X, R2Pack.Person Dana, Guid Rec, Guid Account, R2Pack.Person Ext);

    /// <summary>An external person of <paramref name="kind"/> assigned slot 2 of an extension request (sign_only), or an external_read person scoped to its type (Run 9 R4).</summary>
    private async Task<SignOnlySetup> ExternalAsync(string key, string kind = "sign_only")
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await RecordAsync(dana.Client, x, Extension, "EXT-" + Hex(4), new() { ["reason"] = "Parts on back order" });
        (Guid Account, R2Pack.Person P) ext = kind switch
        {
            "sign_only" => await SignOnlyPersonAsync(fx, x, "Jordan", Expiry),
            // Run 9 R4 (K526, PEN-33; QA): an external_read account (view-only role pack_records.view) scoped to South, the extension request type and
            // January 2027; its in-scope record is the extension request (the sign-only account's assigned record)
            "external_read" => await R4P.ExternalPersonAsync(fx, x, "Jordan", await RoleAsync(x, "view"), [x.South], [Extension], "2027-01-01", "2027-01-31", "2027-01-25"),
            _ => throw new NotSupportedException($"external account kind {kind}"),
        };
        if (kind == "sign_only") await AssignAsync(x.AdminA, rec, 2, ext.P.Id);
        return new SignOnlySetup(x, dana, rec, ext.Account, ext.P);
    }

    // ============================================================================ S1 (Medium): sign-only reads of unscoped internal data

    [Theory] // R3FIX S1: a sign-only caller reads the pack_records and certification routes (taken from the endpoint metadata) and never sees data not tied to its assigned record; the internal pack_records.view person does. Run 9 R4: an external_read account (scoped to the extension request type) is swept the same way
    [InlineData("sign_only")]
    [InlineData("external_read")]
    public async Task R3FIX_S1_GivenExternalAccount_WhenSweepingPackRecordReadRoutes_ThenNoUnassignedDataSeen(string kind)
    {
        var s = await ExternalAsync("s1-" + kind[..4], kind);
        var x = s.X;
        var hiddenTitle = "HIDDEN-" + Hex(6).ToUpperInvariant();
        var hidden = await RecordAsync(s.Dana.Client, x, Slotted, hiddenTitle, new() { ["root_cause"] = "worn seal" });
        var patName = "Pat Internal " + Hex(4);
        var pat = await fx.CreateUserWithRoleAsync(x.Org, patName, $"pat.{Hex(8)}@{x.O.Org.Code}.test", await RoleAsync(x), [x.South]);
        var procRef = "QA-PROC-" + Hex(6).ToUpperInvariant();
        var proc = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, ProcAuth, new { procedureRef = procRef, userId = pat, basis = "authorized", effectiveFrom = "2027-01-04" }),
            "record a procedure authorization of an internal person"));
        var truck = await R2Pack.AssetAsync(fx, x, x.South, "Truck 14", "TRK");
        Now = Day16(9);
        var cert = R9Calc.Id(await R9Calc.OkAsync(await CertifyAsync(s.Dana.Client, CertBody("certified", "asset", truck, "Repair checked on the road test (QA)", fx.Password, CodeOf(s.Dana))),
            "certify the truck"));
        await RrOnAttestedAsync(fx, x); // Run 15 R2 (disclosed amendment, F1639/PD1): drafting needs regulated_records on
        var setting = R9Calc.Id(await R9Calc.OkAsync(await DraftStepUpAsync(x.AdminA, Slotted, await fx.RecordTypeIdAsync(x.Org, Slotted), "session_relaxed", "2027-01-18"), "draft a step-up setting"));
        var clearanceIds = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.status_clearance_rule"));
        var otherSlotRuleIds = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT s.id::text FROM app.signature_slot_rule s JOIN rules.record_type t ON t.id = s.record_type_id WHERE t.code <> @t", ("t", Extension)));
        Assert.NotEmpty(clearanceIds); // control: test_pack materialized its clearance rules
        Assert.NotEmpty(otherSlotRuleIds); // control: and the slot rules of the other R3 types

        var markers = new Dictionary<string, string>
        {
            ["unassigned record id"] = hidden.ToString(), ["unassigned record title"] = hiddenTitle, ["internal person id"] = pat.ToString(), ["internal person name"] = patName,
            ["procedure reference"] = procRef, ["procedure authorization id"] = proc.ToString(), ["certification id"] = cert.ToString(), ["step-up setting id"] = setting.ToString(),
        };
        foreach (var id in clearanceIds) markers["clearance rule " + id] = id;
        foreach (var id in otherSlotRuleIds) markers["slot rule of another type " + id] = id;
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["subjectType"] = "asset", ["subjectId"] = truck.ToString(), ["procedureRef"] = procRef, ["recordType"] = Slotted, ["slotNo"] = "1", ["recordId"] = hidden.ToString(),
        };

        var routes = PackRecordGetRoutes();
        foreach (var named in new[] { "/procedure-authorizations", "/certifications/for-subject", "/signing/step-up-settings", "/signing/slot-rules", "/status-clearance-rules" })
            Assert.Contains(routes, r => r.Template.EndsWith(named, StringComparison.Ordinal)); // the sweep reaches the routes the item names

        var violations = new List<string>();
        foreach (var (template, parameters) in routes)
        {
            var path = Regex.Replace(template, @"\{(\w+)(:[^}]*)?\}", m => m.Groups[1].Value == "id" ? (template.Contains("/certifications/", StringComparison.Ordinal) ? cert : hidden).ToString() : Guid.CreateVersion7().ToString());
            var withQuery = path + "?" + string.Join('&', parameters.Where(query.ContainsKey).Select(p => $"{p}={Uri.EscapeDataString(query[p])}"));
            foreach (var url in new[] { path, withQuery }.Distinct())
            {
                var res = await s.Ext.Client.GetAsync(url);
                var body = await res.Content.ReadAsStringAsync();
                foreach (var (what, marker) in markers)
                {
                    if (body.Contains(marker, StringComparison.OrdinalIgnoreCase)) violations.Add($"GET {url} ({(int)res.StatusCode}) shows the {what}");
                }
            }
        }

        Assert.True(violations.Count == 0, $"a {kind} caller sees data not tied to its assigned record:\n{string.Join('\n', violations)}");

        // control: the internal pack_records.view person still gets the data
        var ivy = await SignerAsync(fx, x, "Ivy", "view");
        Assert.Contains(pat.ToString(), await (await ivy.Client.GetAsync($"{ProcAuth}?procedureRef={procRef}")).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(cert.ToString(), await (await ivy.Client.GetAsync($"{Certs}/for-subject?subjectType=asset&subjectId={truck}")).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(setting.ToString(), await (await ivy.Client.GetAsync(StepUp)).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(clearanceIds[0], await (await ivy.Client.GetAsync(ClearanceRules)).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        var slotted = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT s.id::text FROM app.signature_slot_rule s JOIN rules.record_type t ON t.id = s.record_type_id WHERE t.code = @t", ("t", Slotted)));
        var rulesBody = await (await ivy.Client.GetAsync($"{SlotRules}?recordType={Slotted}")).Content.ReadAsStringAsync();
        Assert.All(slotted, id => Assert.Contains(id, rulesBody, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Every GET endpoint of the pack_records area: (route template, the handler's parameter names).</summary>
    private List<(string Template, List<string> Parameters)> PackRecordGetRoutes()
    {
        var endpoints = Host(fx).Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        var result = new List<(string, List<string>)>();
        foreach (var e in endpoints)
        {
            var methods = e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
            if (!methods.Contains("GET")) continue;
            if (e.Metadata.GetMetadata<RequirePermissionAttribute>() is not { Area: Areas.PackRecords }) continue;
            var parameters = e.Metadata.GetMetadata<MethodInfo>()?.GetParameters().Select(p => p.Name ?? string.Empty).ToList() ?? [];
            result.Add((e.RoutePattern.RawText ?? string.Empty, parameters));
        }

        Assert.True(result.Count >= 10, $"the sweep found the pack_records read routes: {result.Count}");
        return result;
    }

    // ============================================================================ Run 9 R4: the R4 read routes swept for both external kinds

    private static readonly string[] R4Fragments =
        ["/qualifications", "/qualification-requirements", "/visibility-rules", "/external-accounts", "/locations/{}/fields", "/locations/{}/flags", "/stock-locations"];

    private static string NormRoute(string template) => Regex.Replace(template.TrimEnd('/'), @"\{[^}]+\}", "{}");

    [Theory] // Run 9 R4 (orchestrator: the sign-only scoping fixes S1 and C apply to external_read): an external caller of either kind reads every GET route of the R4 surfaces (from the endpoint metadata) and never sees an internal qualification, requirement, visibility rule, another external account, a location or storeroom field value or flag note; the administrator does (control)
    [InlineData("sign_only")]
    [InlineData("external_read")]
    public async Task R4_S1_GivenExternalAccount_WhenSweepingR4ReadRoutes_ThenNothingSeen(string kind)
    {
        await R4P.EnsureFlagsAsync(fx);
        var s = await ExternalAsync("r4s1-" + kind[..4], kind);
        var x = s.X;
        var patName = "Pat Internal " + Hex(4);
        var pat = await fx.CreateUserWithRoleAsync(x.Org, patName, $"pat.{Hex(8)}@{x.O.Org.Code}.test", await RoleAsync(x), [x.South]);
        var qtype = await R4P.QualTypeAsync(x.AdminA, "Lockout authorized " + Hex(4));
        var cert = "QA-CERT-" + Hex(6).ToUpperInvariant();
        var qbody = R4P.QualBody(qtype, "2027-01-05", null);
        qbody["certificateNumber"] = cert;
        var qual = await R4P.AddQualOkAsync(x.AdminA, pat, qbody, "an internal qualification");
        var req = R9Calc.Id(await R4P.ReqOkAsync(x.AdminA, R4P.ReqBody("record_type", null, Slotted, qtype)));
        var rule = await R4P.RuleOkAsync(x.AdminA, "field", R4P.SafetyIncident, "injured_party_name", await RoleAsync(x, "view", "create"), "hide");
        var otherName = "Other Visitor " + Hex(4);
        var other = R9Calc.Id(await R9Calc.OkAsync(await R4P.CreateExternalAsync(x.AdminA, R4P.ExternalBody(otherName, $"other.{Hex(8)}@outside.test", await RoleAsync(x, "view"), [x.South],
            [R2Pack.CorrectiveAction], "2026-01-01", "2026-12-31", "2027-01-25")), "another external account"));
        var loc = await fx.LocationAsync(x.Org, x.South, "Boiler room " + Hex(4));
        var fieldValue = "QA-FIELD-" + Hex(6).ToUpperInvariant();
        var def = await R4P.CustomFieldAsync(x.AdminA, "location_node", "Permit zone " + Hex(4), "text");
        await R9Calc.OkAsync(await R4P.PutFieldsAsync(x.AdminA, R4P.LocationsApi, loc, (def, fieldValue)), "location field");
        var note = "QA-NOTE-" + Hex(6).ToUpperInvariant();
        await R9Calc.OkAsync(await R4P.FlagAsync(x.AdminA, R4P.LocationsApi, loc, R4P.EmergencyPower, note), "location flag");
        var room = await R4P.StoreroomAsync(x.AdminA, x.South, "Chemical store");
        var roomNote = "QA-ROOM-" + Hex(6).ToUpperInvariant();
        await R9Calc.OkAsync(await R4P.FlagAsync(x.AdminA, R4P.StockLocationsApi, room, R4P.ToxicMaterials, roomNote), "storeroom flag");

        var markers = new Dictionary<string, string>
        {
            ["internal person id"] = pat.ToString(), ["internal person name"] = patName, ["qualification id"] = qual.ToString(), ["certificate number"] = cert,
            ["requirement id"] = req.ToString(), ["visibility rule id"] = rule.ToString(), ["other external account id"] = other.ToString(), ["other external account name"] = otherName,
            ["location field value"] = fieldValue, ["location flag note"] = note, ["storeroom flag note"] = roomNote,
        };
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal)
        {
            ["/qualifications/{}"] = qual, ["/qualification-requirements/{}"] = req, ["/visibility-rules/{}"] = rule, ["/external-accounts/{}"] = other, ["/locations/{}"] = loc,
            ["/stock-locations/{}"] = room, ["/users/{}"] = pat,
        };
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["scopeKind"] = "asset_class", ["scopeRefId"] = Guid.CreateVersion7().ToString(), ["revision"] = "1", ["asOf"] = "2027-01-18", ["state"] = "qualified",
            ["subjectKind"] = "record_type", ["subjectCode"] = Slotted, ["subjectId"] = Guid.CreateVersion7().ToString(), ["status"] = "active", ["kind"] = "external_read",
        };

        var endpoints = Host(fx).Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Contains("GET"))
            .Select(e => (Template: e.RoutePattern.RawText ?? string.Empty, Parameters: e.Metadata.GetMetadata<MethodInfo>()?.GetParameters().Select(p => p.Name ?? string.Empty).ToList() ?? []))
            .Where(e => R4Fragments.Any(f => NormRoute(e.Template).Contains(f, StringComparison.Ordinal))).ToList();
        foreach (var named in new[] { "/qualifications/by-scope", "/qualification-requirements", "/visibility-rules", "/external-accounts", "/locations/{}/fields", "/stock-locations/{}/fields" })
            Assert.Contains(endpoints, e => NormRoute(e.Template).EndsWith(named, StringComparison.Ordinal)); // the sweep reaches the R4 routes

        var violations = new List<string>();
        foreach (var (template, parameters) in endpoints)
        {
            var norm = NormRoute(template);
            var path = Regex.Replace(template, @"\{(\w+)(:[^}]*)?\}", m =>
            {
                var prefix = NormRoute(template[..m.Index] + "{}");
                var hit = ids.OrderByDescending(kv => kv.Key.Length).FirstOrDefault(kv => prefix.EndsWith(kv.Key, StringComparison.Ordinal));
                return (hit.Key is null ? Guid.CreateVersion7() : hit.Value).ToString();
            });
            var withQuery = path + "?" + string.Join('&', parameters.Where(query.ContainsKey).Select(p => $"{p}={Uri.EscapeDataString(query[p])}"));
            foreach (var url in new[] { path, withQuery }.Distinct())
            {
                var res = await s.Ext.Client.GetAsync(url);
                var body = await res.Content.ReadAsStringAsync();
                foreach (var (what, marker) in markers)
                {
                    if (body.Contains(marker, StringComparison.OrdinalIgnoreCase)) violations.Add($"GET {url} ({(int)res.StatusCode}) shows the {what} [{norm}]");
                }
            }
        }

        Assert.True(violations.Count == 0, $"a {kind} caller sees R4 data outside its scope:\n{string.Join('\n', violations)}");

        // control: the administrator gets the data on the same routes
        Assert.Contains(cert, await (await x.AdminA.GetAsync($"{R4P.Quals}/{qual}")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains(fieldValue, await (await x.AdminA.GetAsync($"{R4P.LocationsApi}/{loc}/fields")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains(otherName, await (await x.AdminA.GetAsync(R4P.External)).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    // ============================================================================ A (Medium): the first-signed stamp needs a two-component signing

    [Fact] // R3FIX A: relaxed approved for the Part 11 slotted type; a credential-free Simple slot signing in the session; the Part 11 slot still asks two components (policy 2, password only 403 signature_factor_required, nothing stored); after a two-factor signing, password only succeeds with credential_in_session
    public async Task R3FIX_A_GivenSimpleSigningInSession_WhenPart11RelaxedSlot_ThenTwoComponentsUntilATwoFactorSigning()
    {
        var x = await OrgAsync(fx, "rfa");
        Now = Day16(7);
        await Part11Async(x, Slotted);
        Now = Day16(7, 30);
        await RelaxedAsync(fx, x, Slotted, "2027-01-18");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        await AttestSignersAsync(fx, x); // Run 15 R2 (disclosed amendment, F1639): Dana is granted after the switch-on; attested (PD13)
        var ext = await RecordAsync(dana.Client, x, Extension, "EXT-A", new() { ["reason"] = "Simple signing first" });
        var r1 = await SlottedAsync(dana.Client, x, "CA-A1");
        var r2 = await SlottedAsync(dana.Client, x, "CA-A2");
        async Task<int> ComponentsAsync(Guid rec) =>
            (int)(await R9Calc.OkAsync(await dana.Client.GetAsync($"{PackRecords}/{rec}/signature-policy?slotNo=1"), "slot policy"))["componentsRequired"]!;
        Assert.Equal(2, await ComponentsAsync(r1)); // control: a fresh session asks two

        Now = Day16(9, 30);
        await SignOkAsync(fx, dana, ext, 1, F.None, "a credential-free Simple slot signing");
        Now = Day16(9, 40);
        Assert.True(await ComponentsAsync(r1) == 2, "a Simple signing is not the first two-component ceremony: the Part 11 slot still asks two");
        await R9Calc.RefusedAsync(await SignAsync(fx, dana, r1, 1, F.Password), 403, FactorRequired, null, "password only after a Simple signing");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, r1));

        await SignOkAsync(fx, dana, r1, 1, F.Both, "the first two-component signing");
        Now = Day16(9, 50);
        var second = await SignOkAsync(fx, dana, r2, 1, F.Password, "password only after the two-component signing");
        Assert.Equal("credential_in_session", R9Calc.S(second, "authMethod"));
    }

    // ============================================================================ B (Medium): the pack branch of GET /signature-policy

    [Fact] // R3FIX B1: a sign-only signer (pack_records.sign, no work_orders.sign) reads GET /signature-policy?recordId= of its assigned record: 200, both components
    public async Task R3FIX_B1_GivenSignOnlySigner_WhenReadingPackPolicyOnGenericRoute_Then200()
    {
        var s = await ExternalAsync("rfb1");
        var res = await s.Ext.Client.GetAsync($"{Policy}?recordId={s.Rec}&slotNo=2");
        var body = await R9Calc.OkAsync(res, "sign-only reads the pack-branch policy");
        Assert.Equal(2, (int)body["componentsRequired"]!);
    }

    [Fact] // R3FIX B2: an internal pack signer without work_orders.sign reads the pack branch (200); the work-order branch still needs work_orders.sign (403)
    public async Task R3FIX_B2_GivenPackSignerWithoutWorkOrderSign_WhenReadingBothBranches_ThenPack200WorkOrder403()
    {
        var x = await OrgAsync(fx, "rfb2");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x);
        await R9Calc.OkAsync(await dana.Client.GetAsync($"{Policy}?recordId={rec}&slotNo=1"), "pack branch without work_orders.sign");
        Assert.Equal(HttpStatusCode.Forbidden, (await dana.Client.GetAsync($"{Policy}?subjectType=work_order_step&subjectId={Guid.CreateVersion7()}")).StatusCode);
    }

    [Fact] // R3FIX B3: a work_orders.sign holder with pack_records.view but no pack_records.sign is refused the pack branch (403); nothing of the step-up facts is answered
    public async Task R3FIX_B3_GivenWorkOrderSignerWithoutPackSign_WhenReadingPackBranch_Then403()
    {
        var x = await OrgAsync(fx, "rfb3");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x);
        var wes = await SignerAsync(fx, x, "Wes", "view", "work_orders.view", "work_orders.sign");
        var res = await wes.Client.GetAsync($"{Policy}?recordId={rec}&slotNo=1");
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"work_orders.sign without pack_records.sign: expected 403, got {(int)res.StatusCode}: {body}");
        Assert.DoesNotContain("stepUpMode", body, StringComparison.Ordinal);
    }

    // ============================================================================ C (Low-Medium): the account's type and slot

    [Fact] // R3FIX C: a sign-only person (extension request slot 2) assigned slot 1 of an extension request or slot 2 of a slotted action: 422, nothing stored; an assignment written anyway is re-checked at signing: 403 signature_not_expected, no signature
    public async Task R3FIX_C_GivenSignOnlyOutsideItsTypeOrSlot_WhenAssignedOrSigning_Then422And403()
    {
        var s = await ExternalAsync("rfc");
        var x = s.X;
        var ext2 = await RecordAsync(s.Dana.Client, x, Extension, "EXT-C2", new() { ["reason"] = "Second request" });
        var slotted = await SlottedAsync(s.Dana.Client, x, "CA-C");
        Task<long> AssignmentsAsync() => fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_slot_assignment WHERE assigned_user_id = @u", ("u", s.Ext.Id));
        Assert.Equal(1L, await AssignmentsAsync());

        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(x.AdminA, $"{PackRecords}/{ext2}/slot-assignments", new { slotNo = 1, userId = s.Ext.Id }), 422, null, null, "another slot of the account's type");
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(x.AdminA, $"{PackRecords}/{slotted}/slot-assignments", new { slotNo = 2, userId = s.Ext.Id }), 422, null, null, "another record type");
        Assert.Equal(1L, await AssignmentsAsync());

        // an assignment outside the account's scope that exists anyway (set-up SQL, as a legacy row would): the signing re-checks it
        var insert = await R9Calc.InsertCopySqlAsync(fx, "record_slot_assignment");
        var copy = await R9Calc.RowCopyAsync(fx, x.Org, "record_slot_assignment", o =>
        {
            o["pack_record_id"] = slotted.ToString();
            o["slot_no"] = 1;
        }, "assigned_user_id = @u", ("u", s.Ext.Id));
        await fx.SuperExecWithoutTriggersAsync(insert, ("j", copy));
        Now = Day16(10);
        await R9Calc.RefusedAsync(await SignAsync(fx, s.Ext, slotted, 1, F.Both), 403, NotExpected, null, "a sign-only signing outside the account's type");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, slotted));
    }

    [Fact] // Run 9 R4 (orchestrator: fix C applies to external_read): a view-only external_read person can be assigned no slot (422, nothing stored); an assignment that exists anyway (set-up SQL) is refused at signing (403), no signature
    public async Task R4_C_GivenExternalReadAccount_WhenAssignedOrSigning_Then422And403()
    {
        var s = await ExternalAsync("r4c", "external_read");
        var x = s.X;
        Task<long> AssignmentsAsync() => fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_slot_assignment WHERE assigned_user_id = @u", ("u", s.Ext.Id));
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(x.AdminA, $"{PackRecords}/{s.Rec}/slot-assignments", new { slotNo = 2, userId = s.Ext.Id }), 422, null, null, "a view-only account takes no slot");
        Assert.Equal(0L, await AssignmentsAsync());

        await AssignAsync(x.AdminA, s.Rec, 1, s.Dana.Id); // a real row to copy
        var insert = await R9Calc.InsertCopySqlAsync(fx, "record_slot_assignment");
        var copy = await R9Calc.RowCopyAsync(fx, x.Org, "record_slot_assignment", o =>
        {
            o["assigned_user_id"] = s.Ext.Id.ToString();
            o["slot_no"] = 2;
        }, "pack_record_id = @r", ("r", s.Rec));
        await fx.SuperExecWithoutTriggersAsync(insert, ("j", copy));
        Now = Day16(9, 30);
        await SignOkAsync(fx, s.Dana, s.Rec, 1);
        Now = Day16(10);
        var res = await SignAsync(fx, s.Ext, s.Rec, 2, F.Both);
        Assert.True((int)res.StatusCode == 403, $"an external_read signing: expected 403, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, s.Rec, 2));
    }

    // ============================================================================ D: a null recordVersion on a slotted type

    [Fact] // R3FIX D: the record is edited after it was opened; a signing without recordVersion is 422 (recordVersion required), no signature row
    public async Task R3FIX_D_GivenSlottedTypeEditedAfterView_WhenSigningWithoutRecordVersion_Then422()
    {
        var x = await OrgAsync(fx, "rfd");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x);
        var seen = await R2Pack.GetAsync(dana.Client, rec);
        await R9Calc.OkAsync(await R2Pack.PatchAsync(dana.Client, rec, new() { ["root_cause"] = "worn seal, second look" }, R2Pack.RowVersion(seen)), "edit after the view");
        var body = await R9Calc.RefusedAsync(await PostSigAsync(dana.Client, rec, SigBody(1, null, fx.Password, null)), 422, null, null, "no recordVersion");
        Assert.Contains("recordVersion", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec));
    }

    // ============================================================================ E: a failing alert never turns a 403 into a 500

    [Fact] // R3FIX E: three work_orders.sign denials with the unauthorized-use alert failing: every answer is 403 and the three security.access_denied rows are kept
    public async Task R3FIX_E_GivenFailingAlert_WhenThirdDenial_Then403AndDenialRowKept()
    {
        var x = await OrgAsync(fx, "rfe");
        Now = Day16(10);
        var sam = await SignerAsync(fx, x, "Sam");
        var statuses = new List<string>();
        await R9Calc.WithAuditRefusedAsync(fx, x.Org, UnauthorizedUse, async () =>
        {
            for (var i = 0; i < 3; i++)
            {
                Now = Now.AddMinutes(2);
                HttpResponseMessage? res = null;
                var thrown = await Record.ExceptionAsync(async () =>
                    res = await R9Calc.OpPostAsync(sam.Client, "/api/v1/signatures", new { subjectType = "work_order_step", subjectId = Guid.CreateVersion7(), meaning = "Completed" }));
                statuses.Add(thrown is not null ? "exception " + thrown.GetType().Name : ((int)res!.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            return 0;
        });

        Assert.Equal(["403", "403", "403"], statuses);
        Assert.Equal(3L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @u AND new_value ->> 'permission' = 'work_orders.sign'
            """, ("u", sam.Id)));
    }

    // ============================================================================ F: one date basis for step-up approve and withdraw

    [Fact] // R3FIX F: East in Asia/Tokyo; at 2027-01-19 20:00Z (Chicago 01-19, Tokyo 01-20) an approved relaxed setting effective 01-20 is already in force at East: its withdrawal is refused (409) and it stays approved
    public async Task R3FIX_F_GivenApprovedSettingInForceAtLatestSite_WhenWithdrawn_Then409()
    {
        var x = await OrgAsync(fx, "rff");
        await fx.SuperExecWithoutTriggersAsync("UPDATE platform.organization SET default_time_zone = 'America/Chicago' WHERE id = @o", ("o", x.Org));
        var east = await fx.CreateSiteAsync(x.Org, "East", "EA");
        await R1b.SetSiteZoneSqlAsync(fx, east, "Asia/Tokyo");
        // K621 (test fix at cause): ZoneAtAsync reads the zone history first, so the site's creation history row must carry the zone too
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.site_timezone_history SET tz_id = 'Asia/Tokyo' WHERE site_id = @s", ("s", east));
        Now = Utc(2027, 1, 19, 20);
        await RrOnAttestedAsync(fx, x); // Run 15 R2 (disclosed amendment, F1639/PD1): drafting needs regulated_records on
        var id = R9Calc.Id(await R9Calc.OkAsync(await DraftStepUpAsync(x.AdminA, Slotted, await fx.RecordTypeIdAsync(x.Org, Slotted), "session_relaxed", "2027-01-20"), "draft effective 01-20"));
        await R9Calc.OkAsync(await ApproveStepUpAsync(x.AdminB, id), "B approves");
        Now = Utc(2027, 1, 19, 21);
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(x.AdminA, $"{StepUp}/{id}/withdraw", new { reason = "Audit changed its mind (QA)" }), 409, null, null,
            "withdraw a setting already in force at the site whose day is 01-20");
        var row = (await R9Calc.ListAsync(x.AdminA, StepUp)).Single(r => R9Calc.G(r, "id") == id);
        Assert.Equal("approved", R9Calc.S(row, "status"));
    }

    // ============================================================================ G: a certification supersedes the current effective row once

    [Fact] // R3FIX G: C2 supersedes C1; a second supersede of C1 (no longer effective, already superseded) is 409 and stores no certification
    public async Task R3FIX_G_GivenSupersededCertification_WhenSupersededAgain_Then409()
    {
        var x = await OrgAsync(fx, "rfg");
        Now = Day16(8);
        var eli = await SignerAsync(fx, x, "Eli");
        var truck = await R2Pack.AssetAsync(fx, x, x.South, "Truck 14", "TRK");
        Now = Day16(9);
        var c1 = R9Calc.Id(await R9Calc.OkAsync(await CertifyAsync(eli.Client, CertBody("not_certified", "asset", truck, "Axle noise on the road test (QA)", fx.Password, CodeOf(eli))), "C1"));
        Now = Day16(10);
        var c2 = R9Calc.Id(await R9Calc.OkAsync(await CertifyAsync(eli.Client, CertBody("certified", "asset", truck, "Bearing replaced, noise gone (QA)", fx.Password, CodeOf(eli), c1)), "C2 supersedes C1"));
        Assert.NotEqual(c1, c2);
        Now = Day16(11);
        await R9Calc.RefusedAsync(await CertifyAsync(eli.Client, CertBody("repair_unnecessary", "asset", truck, "Second correction of C1 (QA)", fx.Password, CodeOf(eli), c1)), 409, null, null,
            "a second supersede of C1");
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.certification WHERE subject_id = @s", ("s", truck)));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.certification WHERE supersedes_certification_id = @c", ("c", c1)));
    }

    // ============================================================================ H: manifest slot rules mirror the database CHECKs

    private static string BadSlotManifest(string pack, string ruleExtra) => $$"""
        {
          "pack_code": "{{pack}}", "version": "1", "effective_from": "2027-01-04", "citation": "Test source (QA fixture pack, slot rule outside the CHECKs)",
          "record_types": [
            { "code": "{{pack}}_note", "name": "{{pack}} note (test pack)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "{{pack}}", "signature_level": "simple",
              "fields_schema": [ { "code": "note", "label": "Note", "kind": "text", "required": true, "max_length": 200 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ] }
          ],
          "signature_slot_rules": [
            { "record_type": "{{pack}}_note", "slot_no": 1, "label": "Approver", "meaning": "approved", "required": true, "excluded_sets": [], {{ruleExtra}} }
          ]
        }
        """;

    [Theory] // R3FIX H: min_signers on a single-mode slot, sign_only_max_days 400, an unknown signer_role: the switch-on answers 422 slot_rule_invalid (never 409/500) and stores no slot rule
    [InlineData("test_pack_rfh_min", "\"signer_role\": \"approver\", \"signer_mode\": \"single\", \"min_signers\": 2")]
    [InlineData("test_pack_rfh_days", "\"signer_role\": \"approver\", \"signer_mode\": \"single\", \"sign_only_max_days\": 400")]
    [InlineData("test_pack_rfh_role", "\"signer_role\": \"boss\", \"signer_mode\": \"single\"")]
    public async Task R3FIX_H_GivenSlotRuleOutsideTheChecks_WhenSwitchedOn_Then422SlotRuleInvalid(string pack, string ruleExtra)
    {
        var x = await OrgAsync(fx, "rfh-" + pack[^4..]);
        var registered = await ExtraPackAsync(fx, pack, BadSlotManifest(pack, ruleExtra));
        if (registered) await R9Calc.RefusedAsync(await SwitchPackAsync(x.AdminA, pack, "on"), 422, SlotRuleInvalid, null, $"switch on {pack}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.signature_slot_rule s JOIN rules.record_type t ON t.id = s.record_type_id WHERE t.code = @c
            """, ("c", pack + "_note")));
    }
}
