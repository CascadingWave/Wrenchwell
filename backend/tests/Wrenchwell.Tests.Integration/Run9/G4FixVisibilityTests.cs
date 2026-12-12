using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 Gate 4 fix loop (QA, red first): the visibility, external-account, export and secret findings V1 to V14 of gate4_cse_findings.md.
/// "Hidden" is a live app.visibility_rule (R4P.RuleOkAsync: record_type visible_only naming ANOTHER role hides the type from everyone else, the
/// administrators included; record_type "hold" hide is K717). External accounts are external_read (R4P.ExternalPersonAsync, a view-only role,
/// record types and sites) or sign_only (R3Sig.SignOnlyPersonAsync). Synthetic data, fixed 2027 dates on the mutable clock. Contracts (each lives
/// here once; a difference is raised at Gate 4):
/// W1 (V1). GET /pack-records/types leaves out a type hidden from the caller and, for an external_read account, every type outside its record
///     types; GET /records/record-types/{code}/signature-levels of a hidden type answers the unknown-type 404 (same body).
/// W2 (V2, K718). GET /packs/{id}/switch-blockers and the 409 pack_switch_blocked body never carry an item the caller cannot see (a hidden record
///     type's record) and an external account gets no item at all; hidden items may be COUNTED, never listed (id and label absent).
/// W3 (V3). The packet cover sheet reads with the requester's visibility: a record of a type hidden from the requester is not found (missing).
/// W4 (V4). GET /assets/{id}/validity leaves out a validity derived from a type hidden from the caller.
/// W5 (V5). GET /records/retention/pending-anchors?recordId= of a hidden record answers like an unknown id (the same 404 body).
/// W6 (V6, K717). GET /holds and GET /holds/{id} apply the hold rule: a caller whose roles all hide "hold" lists none and reads the unknown 404.
/// W7 (V7). POST /record-signatures/{id}/verify of a certification signature answers an external account the unknown-id 404.
/// W8 (V8). GET /timeline/assets/{id} shows an external account no certification entry.
/// W9 (V9). GET /delegations/options answers an external account no staff (403 or 404, or no staff id in the body).
/// W10 (V10). A delegation naming an external account as the delegate is refused (4xx), no row.
/// W11 (V11). POST /external-accounts is .ReturnsSecret(): the idempotency store keeps no response body containing the invitation token and a
///     replay of the operation id answers 409 without it.
/// W12 (V12). The protected export's idempotency request_hash is not the unsalted SHA-256 of a body holding the passphrase (salted/keyed, or the
///     key material is excluded from the hashed body, or no row is stored).
/// W13 (V13). POST /calculations/runs naming a hidden pack record answers exactly like an unknown subject id (status and body, no trace id).
/// W14 (V14). An external_read account never lists or reads a review task outside its scope (a location subject): not listed, the unknown 404.
/// </summary>
public sealed class G4FixVisibilityTests(TestDatabase fx)
{
    // ------------------------------------------------------------------------------------------- helpers

    private static string NoTrace(string body) => Regex.Replace(body, "\"traceId\"\\s*:\\s*\"[^\"]*\"", string.Empty);

    private static Task<Guid> OtherRoleAsync(R9Calc.Ctx x, string name = "Safety Lead") =>
        CustodyQa.CustomRoleAsync(x.AdminA, name + " " + Hex(4), ["pack_records.view", "pack_records.create", "pack_records.edit"]);

    /// <summary>An external_read person at South (role of view verbs), created on 2027-01-18 (expires 2027-01-25).</summary>
    private async Task<R2Pack.Person> ExternalAsync(R9Calc.Ctx x, string[] types, params string[] verbs) =>
        (await R4P.ExternalPersonAsync(fx, x, "Jordan", await R3Sig.RoleAsync(x, verbs), [x.South], types, "2027-01-01", "2027-01-31", "2027-01-25")).P;

    private sealed record Hidden(R9Calc.Ctx X, Guid LeadRole, R2Pack.Person Lead, R2Pack.Person Sup, Guid Incident);

    /// <summary>The R4VisibilityTests set-up on 2027-01-18: SafetyIncident visible only to "Safety Lead"; an incident by the lead; a Supervisor outside the rule.</summary>
    private async Task<Hidden> HiddenAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = R3Sig.Day16(8);
        var leadRole = await OtherRoleAsync(x);
        var lead = await R2Pack.PersonAsync(fx, x, leadRole, "Lena", x.South);
        var sup = await R4P.BaselineAsync(fx, x, BaselineRoles.Supervisor, "Sam", x.South);
        await R4P.RuleOkAsync(x.AdminA, "record_type", R4P.SafetyIncident, null, leadRole, "visible_only");
        var incident = await R4P.IncidentAsync(lead.Client, x, "SI-G4-" + Hex(4));
        return new Hidden(x, leadRole, lead, sup, incident);
    }

    /// <summary>A South person outside the visibility rule holding the read verbs these routes need (pack records, records, configuration, audit).</summary>
    private Task<R2Pack.Person> ViewerAsync(Hidden h) =>
        R4P.PersonAsync(fx, h.X, "Theo", [h.X.South], "pack_records.view", "records.view", "configuration.view", "audit.view");

    private static async Task<string> TextOkAsync(ApiClient c, string path)
    {
        var res = await c.GetAsync(path);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET {path}: {(int)res.StatusCode} {body}");
        return body;
    }

    // ============================================================================ V1

    [Fact] // V1 (W1): the Supervisor's GET /pack-records/types does not list the type hidden from him
    public async Task V1_GivenHiddenType_WhenTypesListed_ThenLeftOut()
    {
        var h = await HiddenAsync("g4-v1a");
        Assert.Contains(R4P.SafetyIncident, await TextOkAsync(h.Lead.Client, R2Pack.PackTypes), StringComparison.Ordinal); // control: the lead sees it
        Assert.DoesNotContain(R4P.SafetyIncident, await TextOkAsync(h.Sup.Client, R2Pack.PackTypes), StringComparison.Ordinal);
    }

    [Fact] // V1 (W1): the signature levels of a hidden type answer the Supervisor the unknown-type 404 (no existence oracle)
    public async Task V1_GivenHiddenType_WhenLevelsRead_ThenUnknown404()
    {
        var h = await HiddenAsync("g4-v1b");
        var theo = await ViewerAsync(h);
        Assert.Equal(await Inv.NotFoundBodyAsync(await theo.Client.GetAsync(R2Pack.LevelsPath("test_pack_no_such_type")), "unknown type"),
            await Inv.NotFoundBodyAsync(await theo.Client.GetAsync(R2Pack.LevelsPath(R4P.SafetyIncident)), "hidden type"));
    }

    [Fact] // V1 (W1): an external_read account scoped to the corrective action type lists no other pack record type
    public async Task V1_GivenExternalRead_WhenTypesListed_ThenOnlyItsTypes()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-v1c");
        Now = R3Sig.Day16(8);
        var ext = await ExternalAsync(x, [R2Pack.CorrectiveAction], "view");
        var text = await TextOkAsync(ext.Client, R2Pack.PackTypes);
        Assert.DoesNotContain(R2Pack.VehicleService, text, StringComparison.Ordinal);
        Assert.DoesNotContain(R2Pack.LeakRepair, text, StringComparison.Ordinal);
    }

    // ============================================================================ V2

    [Fact] // V2 (W2): a pending signature of a hidden type: the administrator's 409 and an external's preview list neither its id nor its title
    public async Task V2_GivenHiddenPendingSignature_WhenBlockersRead_ThenNotListed()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-v2");
        Now = R3Sig.Day16(8);
        var title = "CA-HIDDEN-" + Hex(4);
        var rec = await R7.PendingSignatureAsync(fx, x, title);
        await R4P.RuleOkAsync(x.AdminA, "record_type", R3Sig.Slotted, null, await OtherRoleAsync(x, "Quality lead"), "visible_only");
        var ext = await ExternalAsync(x, [R3Sig.Extension], "view", "configuration.view");
        var pack = await R7.PackIdAsync(fx, R2Pack.PackCode);
        var preview = await (await R7.PreviewAsync(ext.Client, pack)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(rec.ToString(), preview, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(title, preview, StringComparison.Ordinal);
        var refused = await (await R7.SwitchAsync(x.AdminA, pack, "off")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(rec.ToString(), refused, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(title, refused, StringComparison.Ordinal);
    }

    // ============================================================================ V3

    [Fact] // V3 (W3): the annual certificate's type is hidden from the requesting administrator: the cover item reads missing and names no source record
    public async Task V3_GivenHiddenCertificateType_WhenPacketBuilt_ThenCoverItemMissing()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-v3");
        Now = R5.Chi(2027, 3, 10, 9);
        await R7.CoverPackOnAsync(fx, x);
        var truck = await R6Q.AssetAsync(fx, x, x.South, "Truck 12", "TRK");
        var cert = await R7.CoverRecordAsync(x, R7.CertType, truck.Id, "issued_on", "2026-09-10", "2027-09-10", "Annual inspection 2026 (QA)");
        await R4P.RuleOkAsync(x.AdminA, "record_type", R7.CertType, null, await OtherRoleAsync(x, "Fleet auditor"), "visible_only");
        Now = R5.Chi(2027, 3, 15, 9);
        var (_, _, job, zip) = await R7.PacketAsync(x, x.AdminA, "asset", truck.Id);
        Assert.True(zip is not null, "the packet is ready: " + job.ToJsonString());
        var item = R7.CoverItem(R7.Json(zip!, "cover.json"), "annual_inspection_certificate");
        Assert.True(item is not null, "the cover lists the item");
        Assert.Equal("missing", R7.S(item, "status"));
        Assert.DoesNotContain(cert.ToString(), item!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ V4

    [Fact] // V4 (W4): a validity derived from the annual inspection type, hidden from the Supervisor, is not in his GET /assets/{id}/validity
    public async Task V4_GivenHiddenInspectionType_WhenValidityRead_ThenLeftOut()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-v4");
        Now = R6Q.Mar(15, 16);
        await R6Q.ValiditySetupAsync(fx, x);
        var asset = await R6Q.AssetAsync(fx, x, x.South, "Boiler 3", "BLR");
        await R6Q.ClosedInspectionAsync(x, asset.Id, x.South, "2027-03-15");
        Assert.NotEmpty(await R6Q.ValidityAsync(x.AdminA, asset.Id)); // control before the rule
        await R4P.RuleOkAsync(x.AdminA, "record_type", R6Q.AnnualInspection, null, await OtherRoleAsync(x, "Boiler inspector"), "visible_only");
        var sup = await R6Q.SupervisorAsync(fx, x, x.South);
        Assert.Empty(await R6Q.ValidityAsync(sup.Client, asset.Id));
    }

    // ============================================================================ V5

    [Fact] // V5 (W5): pending-anchors?recordId= of a hidden record answers the Supervisor like an unknown id
    public async Task V5_GivenHiddenRecord_WhenPendingAnchorsAsked_ThenUnknown404()
    {
        var h = await HiddenAsync("g4-v5");
        var theo = await ViewerAsync(h);
        Assert.Equal(await Inv.NotFoundBodyAsync(await theo.Client.GetAsync($"{R2Pack.PendingAnchors}?recordId={Guid.CreateVersion7()}"), "unknown record"),
            await Inv.NotFoundBodyAsync(await theo.Client.GetAsync($"{R2Pack.PendingAnchors}?recordId={h.Incident}"), "hidden record"));
    }

    // ============================================================================ V6

    [Fact] // V6 (W6, K717): a person whose only role hides "hold" lists no hold in GET /holds and reads GET /holds/{id} as unknown
    public async Task V6_GivenHoldsHidden_WhenHoldsRead_ThenNoneAndUnknown404()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-v6");
        Now = R4P.Feb(4, 8);
        var reason = await R5.ListValueAsync(fx, x, "Hold reason", R5.Sprinkler, "Sprinkler impairment");
        var truck = await R2Pack.AssetAsync(fx, x, x.South, "TRK-204", "TRK");
        var hold = await R5.HoldAsync(x.AdminA, R5.HoldBody("asset", truck, reason, "Riser valve closed"));
        string[] verbs = ["assets.view", "locations.view", "configuration.view"];
        var otto = await R4P.PersonAsync(fx, x, "Otto", [x.South], verbs);
        await R4P.RuleOkAsync(x.AdminA, "record_type", "hold", null, await R4P.RoleAsync(x, verbs), "hide");
        Assert.DoesNotContain(hold.ToString(), await TextOkAsync(otto.Client, R5.Holds), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(await Inv.NotFoundBodyAsync(await otto.Client.GetAsync($"{R5.Holds}/{Guid.CreateVersion7()}"), "unknown hold"),
            await Inv.NotFoundBodyAsync(await otto.Client.GetAsync($"{R5.Holds}/{hold}"), "hidden hold"));
    }

    // ============================================================================ V7, V8

    private async Task<(R9Calc.Ctx X, Guid Truck, Guid Cert)> CertifiedAsync(string key)
    {
        var x = await R3Sig.OrgAsync(fx, key);
        Now = R3Sig.Day16(8);
        var eli = await R3Sig.SignerAsync(fx, x, "Eli");
        var truck = await R2Pack.AssetAsync(fx, x, x.South, "Truck 14", "TRK");
        var cert = R9Calc.Id(await R9Calc.OkAsync(await R3Sig.CertifyAsync(eli.Client,
            R3Sig.CertBody("repair_unnecessary", "asset", truck, "Inspected, no repair needed (QA)", fx.Password, R3Sig.CodeOf(eli))), "certify"));
        return (x, truck, cert);
    }

    [Fact] // V7 (W7): an external account (view, audit.view) verifying a certification signature reads the unknown-id 404
    public async Task V7_GivenCertificationSignature_WhenExternalVerifies_ThenUnknown404()
    {
        var (x, _, cert) = await CertifiedAsync("g4-v7");
        var sig = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_signature WHERE certification_id = @c", ("c", cert)));
        var ext = await ExternalAsync(x, [R3Sig.Extension], "view", "audit.view");
        Assert.Equal(await Inv.NotFoundBodyAsync(await R3Sig.VerifyRecAsync(ext.Client, Guid.CreateVersion7()), "unknown signature"),
            await Inv.NotFoundBodyAsync(await R3Sig.VerifyRecAsync(ext.Client, sig), "certification signature"));
    }

    [Fact] // V8 (W8): the asset timeline shows an external account (view, assets.view) no certification; the administrator sees it (control)
    public async Task V8_GivenCertification_WhenExternalReadsTimeline_ThenNotShown()
    {
        var (x, truck, cert) = await CertifiedAsync("g4-v8");
        Assert.Contains(cert.ToString(), await TextOkAsync(x.AdminA, $"/api/v1/timeline/assets/{truck}"), StringComparison.OrdinalIgnoreCase);
        var ext = await ExternalAsync(x, [R3Sig.Extension], "view", "assets.view");
        var res = await ext.Client.GetAsync($"/api/v1/timeline/assets/{truck}");
        Assert.DoesNotContain(cert.ToString(), await res.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ V9, V10

    [Fact] // V9 (W9): GET /delegations/options names no staff to an external account
    public async Task V9_GivenExternal_WhenDelegationOptionsRead_ThenNoStaff()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-v9");
        Now = R3Sig.Day16(8);
        var ext = await ExternalAsync(x, [R2Pack.CorrectiveAction], "view");
        var res = await ext.Client.GetAsync("/api/v1/delegations/options");
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound || !body.Contains(x.AdminAId.ToString(), StringComparison.OrdinalIgnoreCase),
            $"the delegation options name the administrator to an external account: {(int)res.StatusCode} {body}");
    }

    [Fact] // V10 (W10): a delegation to an external account is refused (4xx) and no delegation row names it
    public async Task V10_GivenExternal_WhenNamedDelegate_ThenRefused()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-v10");
        Now = R3Sig.Day16(8);
        var ext = await ExternalAsync(x, [R2Pack.CorrectiveAction], "view");
        object Body(Guid delegate_) => new
        {
            delegatorId = x.AdminAId, delegateId = delegate_, startsOn = "2027-01-18", endsOn = "2027-01-22", areas = new[] { "work_orders" }, allSites = true,
            siteIds = (Guid[]?)null, reason = "Cover while away (QA)",
        };
        var res = await x.AdminA.PostAsync("/api/v1/delegations", Body(ext.Id));
        Assert.True((int)res.StatusCode is >= 400 and < 500, $"a delegation to an external account: expected 4xx, got {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        var control = await x.AdminA.PostAsync("/api/v1/delegations", Body(x.O.Admin2Id)); // the same body to a staff member is accepted (the refusal is about the delegate)
        Assert.True((int)control.StatusCode < 300, $"control: the delegation body is valid for staff: {(int)control.StatusCode} {await control.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.delegation WHERE delegate_id = @u", ("u", ext.Id)));
    }

    // ============================================================================ V11

    [Fact] // V11 (W11): the external account's invitation token is not kept in the idempotency store and a replay answers 409 without it
    public async Task V11_GivenExternalAccountCreated_WhenReplayed_ThenSecretNotStored()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-v11");
        Now = R3Sig.Day16(8);
        var op = Guid.NewGuid().ToString();
        var body = R4P.ExternalBody("Jordan " + Hex(4), $"jordan.{Hex(8)}@outside.{x.O.Org.Code}.test", await R3Sig.RoleAsync(x, "view"), [x.South], [R2Pack.CorrectiveAction],
            "2027-01-01", "2027-01-31", "2027-01-25");
        var created = await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, R4P.External, body, op), "create external account");
        var token = LinkTokens.Of(R9Calc.S(created, "acceptPath")!);
        var stored = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(string_agg(coalesce(response_body::text, ''), ''), '') FROM app.idempotency_key WHERE idempotency_key = @k", ("k", op)));
        Assert.DoesNotContain(token, stored, StringComparison.Ordinal);
        var replay = await R9Calc.OpPostAsync(x.AdminA, R4P.External, body, op);
        var text = await replay.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        Assert.DoesNotContain(token, text, StringComparison.Ordinal);
    }

    // ============================================================================ V12

    [Fact] // V12 (W12): a protected download with an operation id does not store the unsalted SHA-256 of the passphrase body as its request hash
    public async Task V12_GivenPassphraseWithOperationId_WhenProtected_ThenRequestHashNotUnsaltedBody()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-v12");
        Now = R3Sig.Day16(8);
        var export = await R7.TenantExportAsync(x);
        var op = Guid.NewGuid().ToString();
        var path = $"{R7.Exports}/{export}/protected-file";
        var body = new Dictionary<string, object?> { ["keyB64"] = null, ["passphrase"] = "correct horse battery staple (QA)" };
        await R9Calc.OpPostAsync(x.AdminA, path, body, op);
        var hashes = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT encode(request_hash, 'hex') FROM app.idempotency_key WHERE idempotency_key = @k", ("k", op)));
        var unsalted = Convert.ToHexString(SHA256.HashData([.. Encoding.UTF8.GetBytes($"POST\n{path}\n"), .. JsonSerializer.SerializeToUtf8Bytes(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))]))
            .ToLowerInvariant();
        Assert.DoesNotContain(unsalted, hashes);
    }

    // ============================================================================ V13

    [Fact] // V13 (W13): a calculation run naming a hidden pack record answers exactly like one naming an unknown record (no existence oracle), no run stored for it
    public async Task V13_GivenHiddenRecord_WhenRunNamesIt_ThenSameAsUnknown()
    {
        var h = await HiddenAsync("g4-v13");
        await R9Calc.LeakSetAsync(h.X);
        var cal = await R4P.PersonAsync(fx, h.X, "Cal", [h.X.South], "calculations.view", "calculations.create", "pack_records.view");
        Dictionary<string, object?> Body(Guid subject)
        {
            var b = R9Calc.RunBody(R9Calc.Ratio, R9Calc.LeakInputs(), R9Calc.On(2027, 1, 17), h.X.South, R9Calc.LeakCode);
            b["subjectKind"] = "pack_record";
            b["subjectId"] = subject;
            return b;
        }

        var unknown = await R9Calc.PostRunAsync(cal.Client, Body(Guid.CreateVersion7()));
        Assert.True(unknown.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity,
            $"control: an unknown subject is refused as unknown, not for want of the right: {(int)unknown.StatusCode} {await unknown.Content.ReadAsStringAsync()}");
        var visible = await R9Calc.PostRunAsync(cal.Client, Body(R9Calc.Id(await R2Pack.CorrectiveActionAsync(h.Lead.Client, h.X, "CA-G4V13"))));
        Assert.True((int)visible.StatusCode < 300, $"control: a run naming a record Cal can see is accepted: {(int)visible.StatusCode} {await visible.Content.ReadAsStringAsync()}");
        var hidden = await R9Calc.PostRunAsync(cal.Client, Body(h.Incident));
        Assert.Equal((int)unknown.StatusCode, (int)hidden.StatusCode);
        Assert.Equal(NoTrace(await unknown.Content.ReadAsStringAsync()), NoTrace((await hidden.Content.ReadAsStringAsync()).Replace(h.Incident.ToString(), "{id}", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(0L, await fx.CountAsync(h.X.Org, "SELECT count(*) FROM app.calc_run WHERE subject_id = @s", ("s", h.Incident)));
    }

    // ============================================================================ V14

    [Fact] // V14 (W14): a review task on a location at South is neither listed nor readable by an external_read account (view, reviews.view)
    public async Task V14_GivenReviewTask_WhenExternalReads_ThenNotListedAndUnknown404()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-v14");
        Now = R3Sig.Day16(8);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "Quality reviewer " + Hex(4), ["reviews.view", "reviews.approve"]);
        var clockCode = Code();
        await TemplateAsync(x.AdminA, Version(3, extensionMaxCount: 3, extensionCapDays: 2), code: clockCode);
        var tpl = R9Calc.Id(await R9Calc.OkAsync(await x.AdminA.PostAsync(ReviewTemplates, new Dictionary<string, object?>
        {
            ["code"] = Code(), ["name"] = "Batch review " + Hex(4), ["assigneeRoleId"] = role, ["clockTemplateCode"] = clockCode, ["subjectKinds"] = new[] { "location" },
            ["batchAllowed"] = false, ["signatureRequired"] = false, ["justificationMinLength"] = 10, ["createOnEventCode"] = null,
        }), "create review template"));
        var subject = await fx.LocationAsync(x.Org, x.South, "Batch record bay " + Hex(4));
        var task = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, ReviewTasks, new Dictionary<string, object?>
        {
            ["templateId"] = tpl, ["siteId"] = x.South, ["subjectKind"] = "location", ["subjectId"] = subject, ["batchRef"] = null, ["batchItems"] = null,
        }), "create review task"));
        var ext = await ExternalAsync(x, [R2Pack.CorrectiveAction], "view", "reviews.view");
        Assert.Contains(task.ToString(), await TextOkAsync(x.AdminA, ReviewTasks), StringComparison.OrdinalIgnoreCase); // control
        var list = await ext.Client.GetAsync(ReviewTasks);
        Assert.DoesNotContain(task.ToString(), await list.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(await Inv.NotFoundBodyAsync(await ext.Client.GetAsync($"{ReviewTasks}/{Guid.CreateVersion7()}"), "unknown task"),
            await Inv.NotFoundBodyAsync(await ext.Client.GetAsync($"{ReviewTasks}/{task}"), "out-of-scope task"));
    }
}
