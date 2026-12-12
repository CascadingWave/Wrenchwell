using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Proc;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1g (QA, red first): findings of the R1 runtime validation (dev_scratch\r1\runtime_validation_r1.md), on the SHIPPED energy control
/// pack. Synthetic data only; fixed 2027 dates on the R9Clk mutable clock (site zone America/Chicago through the R12Proc set-up).
/// QA contract (each lives here once; the Developer honours it or raises it):
/// G1 (D1, SAF-35 "shown at assignment", WOM-11 preview pattern). GET /work-orders/{id}/assignment-check?userId= answers the procedure
///    warnings (not_authorized, retraining_due, lockout_no_procedure) of that person for the order, in the same AssignmentWarning shape and
///    with the same status (code), typeName and message as the warnings[] of the 409 qualification_warning the assign POST answers for the
///    same person. acknowledgementNeeded is true for a person not yet warned on the order; blocked stays false (a procedure warning never
///    blocks, F540). The preview is NOT a showing: it writes no identity.qualificationwarning.shown row (decided from the existing preview,
///    WorkOrderAssignments.CheckAssignmentAsync, which writes no audit row for the Run 3 qualification warnings either; the row is written
///    when the assign/reassign/start answer shows the warning, SAF-35-AC7). An authorized person's preview carries no procedure warning.
/// G2 (F654, PEN-32 on the print answer). GET /documents/{id}/revisions/{n}/print masks the header for the caller exactly as the record read
///    does: a field of the procedure header type (energy_control_procedure) hidden from the caller's role by a field hide rule is absent from
///    <c>header</c>, from <c>layout.fields</c> and, for a *_steps field, from <c>sections</c>; a caller whose role is not named still gets
///    the field in all three. The print still writes exactly one assets.documentrevision.printed row per print with its existing new_value
///    keys (document_id, revision_no, work_order_id, printed_by, banner) - the audit row is unchanged by the masking.
/// G3 (Run 12 R1h, F659, PEN-32 on the procedure read). GET /procedures/{id} masks <c>header</c> (the newest revision's header record) for the
///    caller exactly as the print answer does (G2): a field of energy_control_procedure hidden from the caller's role by a field hide rule is
///    absent from <c>header</c> and its value text appears nowhere in the answer (the view carries no layout or sections member today; should
///    it gain one, the field is absent there too: the whole-answer text check covers it); a caller whose role is not named still gets it.
/// G4 (Run 12 R1h, F658, PEN-32 on the PDF export). GET /documents/{id}/revisions/{n}/export is drawn from the masked print view: the value
///    text of a *_steps field hidden from the caller's role is absent from the PDF bytes (the built-in writer emits ASCII text strings, so the
///    text is searchable); the administrator's PDF of the same revision carries it (the control proving the search finds it). A regression
///    guard: expected green at R1h head 86a5a7b2 (the export reuses PrintViewAsync, masked by R1g).
/// </summary>
public sealed class R1gFindingsTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);

    // ============================================================================ G1 (D1): the assignment preview answers the procedure warnings

    private sealed record Warn(Lib L, Guid Doc, Guid Wo, R2Pack.Person Tom, R2Pack.Person Nina);

    /// <summary>As R1AuthorizationWarningTests: LOTO-PRESS-3 revisions 1 to 3 approved, linked to Press 3 (flagged); Luis authorized on revision 3; Tom not recorded; Nina the planner; WO-1042 on Press 3.</summary>
    private async Task<Warn> SetupAsync(string key)
    {
        var l = await LibAsync(fx, key, Feb15);
        await FlagAsync(l.X.AdminA, l.Press3);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15, Mar1, Apr12);
        await R12Rec.CreatedAsync(await LinkAssetAsync(l.Marcus.Client, doc, l.Press3), "link LOTO-PRESS-3 to Press 3");
        await ScopedAsync(fx, l, l.Luis.Id, doc, 3, "authorized", "2027-04-12");
        var tom = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Technician, "Tom", l.X.South);
        var nina = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Planner, "Nina", l.X.South);
        Now = Apr13;
        var wo = await OrderOnAsync(fx, l.X, l.Press3, "WO-1042 replace platen seal");
        return new Warn(l, doc, wo, tom, nina);
    }

    private Task<long> ShownAsync(Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value::text LIKE '%' || @w || '%'", ("a", WarningShown), ("w", wo.ToString()));

    private static async Task<JsonObject> PreviewAsync(ApiClient c, Guid wo, Guid user, string what)
    {
        var res = await R3bQa.CheckAsync(c, wo, user);
        var text = await BodyAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: the preview answers 200 (never a refusal): {(int)res.StatusCode} {text}");
        return (JsonNode.Parse(text) as JsonObject) ?? throw new InvalidOperationException($"{what}: object body expected: {text}");
    }

    /// <summary>The (status, typeName, message) triples of the person's warnings, ordinal-sorted (order is not part of the contract).</summary>
    private static List<string> Triples(IEnumerable<JsonObject> warnings, Guid user) =>
        [.. warnings.Where(w => R9Calc.G(w, "userId") == user).Select(w => $"{R9Calc.S(w, "status")}|{R9Calc.S(w, "typeName")}|{R9Calc.S(w, "message")}").Order(StringComparer.Ordinal)];

    [Fact] // D1 / SAF-35 / G1: Nina previews Tom (not authorized on LOTO-PRESS-3) for WO-1042: 200 with the not_authorized warning (same status, typeName and message as the 409 of the assign POST that follows), acknowledgementNeeded true, blocked false; the preview writes no identity.qualificationwarning.shown row (the refused assign then writes one)
    public async Task D1_GivenUnauthorizedTechnician_WhenAssignmentPreviewed_ThenSameWarningAs409AndNoShownRow()
    {
        var w = await SetupAsync("r1g-d1");

        var preview = await PreviewAsync(w.Nina.Client, w.Wo, w.Tom.Id, "Nina previews Tom");
        var previewed = Triples(R3bQa.Warnings(preview), w.Tom.Id);
        Assert.True(previewed.Any(t => t.StartsWith(NotAuthorized + "|", StringComparison.Ordinal)),
            $"the preview answers Tom's not_authorized warning for LOTO-PRESS-3 (D1: it answered no procedure warning): {preview.ToJsonString()}");
        Assert.Contains("is not recorded as authorized for LOTO-PRESS-3", preview.ToJsonString(), StringComparison.Ordinal);
        Assert.True((bool?)preview["acknowledgementNeeded"] == true, $"an acknowledgement would be needed (Tom never warned on WO-1042): {preview.ToJsonString()}");
        Assert.False((bool?)preview["blocked"] ?? false, $"a procedure warning never blocks (F540): {preview.ToJsonString()}");
        Assert.Equal(0L, await ShownAsync(w.L.X.Org, w.Wo)); // a preview is not a showing
        Assert.Equal(0L, await R3bQa.ActiveRowsAsync(fx, w.L.X.Org, w.Wo)); // nothing assigned by the preview

        var refused = await R9Calc.RefusedAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id), 409, QualWarning, null, "Tom without a reason");
        var assigned = Triples(R3bQa.Warnings(JsonNode.Parse(refused) as JsonObject), w.Tom.Id);
        Assert.NotEmpty(assigned);
        Assert.Equal(assigned, previewed);
        Assert.Equal(1L, await ShownAsync(w.L.X.Org, w.Wo)); // control: the refused assign (the showing) writes its row, as SAF-35-AC7
    }

    [Fact] // D1 / G1 NC: Nina previews Luis (authorized on revision 3): 200, no procedure warning (no not_authorized, retraining_due or lockout_no_procedure), no shown row
    public async Task D1_GivenAuthorizedTechnician_WhenAssignmentPreviewed_ThenNoProcedureWarning()
    {
        var w = await SetupAsync("r1g-d1nc");
        var preview = await PreviewAsync(w.Nina.Client, w.Wo, w.L.Luis.Id, "Nina previews Luis");
        var text = preview.ToJsonString();
        Assert.DoesNotContain(NotAuthorized, text, StringComparison.Ordinal);
        Assert.DoesNotContain(RetrainingDue, text, StringComparison.Ordinal);
        Assert.DoesNotContain(LockoutNoProcedure, text, StringComparison.Ordinal);
        Assert.Equal(0L, await ShownAsync(w.L.X.Org, w.Wo));
    }

    [Fact] // D1 / SAF-35-AC4 / G1: Press 9 flagged with no linked procedure: the preview of Luis for its order answers lockout_no_procedure "No procedure is linked to this lockout-required asset." as the assign 409 does; blocked false; no shown row from the preview
    public async Task D1_GivenFlaggedAssetWithoutProcedure_WhenPreviewed_ThenLockoutNoProcedureAsOn409()
    {
        var w = await SetupAsync("r1g-d1ac4");
        var press9 = await R2Pack.AssetAsync(fx, w.L.X, w.L.X.South, "Press 9", "PR9");
        await FlagAsync(w.L.X.AdminA, press9);
        var wo = await OrderOnAsync(fx, w.L.X, press9, "WO-1099 press 9 guard");

        var preview = await PreviewAsync(w.Nina.Client, wo, w.L.Luis.Id, "Nina previews Luis on the Press 9 order");
        var previewed = Triples(R3bQa.Warnings(preview), w.L.Luis.Id);
        Assert.True(previewed.Any(t => t.StartsWith(LockoutNoProcedure + "|", StringComparison.Ordinal)), $"the preview answers lockout_no_procedure: {preview.ToJsonString()}");
        Assert.False((bool?)preview["blocked"] ?? false, $"never a block: {preview.ToJsonString()}");
        Assert.Equal(0L, await ShownAsync(w.L.X.Org, wo));

        var refused = await R9Calc.RefusedAsync(await AssignAsync(w.Nina.Client, wo, w.L.Luis.Id), 409, QualWarning, "No procedure is linked to this lockout-required asset.", "Press 9 order");
        Assert.Equal(Triples(R3bQa.Warnings(JsonNode.Parse(refused) as JsonObject), w.L.Luis.Id), previewed);
    }

    // ============================================================================ G2 (F654): the print answer is masked for PEN-32 hidden fields

    private sealed record Printable(Lib L, Guid Doc, Guid TechRole, R2Pack.Person Theo);

    /// <summary>LOTO-PRESS-3 revision 1 approved 2027-02-15 (all header fields and sections written); Theo of the custom role "Procedure readers" (documents.view, pack_records.view) at Plant 1.</summary>
    private async Task<Printable> PrintSetupAsync(string key)
    {
        var l = await LibAsync(fx, key, Feb15);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15);
        var role = await Wrenchwell.Tests.Integration.Run2.CustodyQa.CustomRoleAsync(l.X.AdminA, "Procedure readers", "documents.view", "pack_records.view");
        var theo = await R2Pack.PersonAsync(fx, l.X, role, "Theo", l.X.South);
        return new Printable(l, doc, role, theo);
    }

    private static List<string> LayoutFieldCodes(JsonObject page)
    {
        var layout = page["layout"] as JsonObject;
        Assert.True(layout is not null, $"the print answer carries the header layout (F629/F630): {page.ToJsonString()}");
        return [.. ((layout!["fields"] as JsonArray) ?? []).OfType<JsonObject>().Select(f => (string?)f["code"] ?? string.Empty)];
    }

    private static bool HasKey(JsonObject page, string member, string key) => (page[member] as JsonObject)?.ContainsKey(key) ?? false;

    private async Task PrintAuditedOnceAsync(Printable p, Guid user, long expectedTotal, string what)
    {
        Assert.Equal(expectedTotal, await R9Calc.AuditAsync(fx, p.L.X.Org, Printed));
        var text = await R4P.AuditTextAsync(fx, p.L.X.Org, Printed);
        foreach (var key in new[] { "document_id", "revision_no", "work_order_id", "printed_by", "banner" })
            Assert.True(text.Contains(key, StringComparison.Ordinal), $"{what}: the print audit row keeps its key {key}: {text}");
        Assert.Contains(user.ToString(), text, StringComparison.Ordinal);
    }

    [Fact] // F654 / PEN-32 / G2: equipment_covered of energy_control_procedure hidden from "Procedure readers": Theo's print of revision 1 has neither header.equipment_covered nor the layout field; the administrator's print has both (value as written); one printed audit row per print, keys unchanged
    public async Task F654_GivenHeaderFieldHiddenFromRole_WhenRevisionPrinted_ThenFieldAbsentForThatRoleOnly()
    {
        var p = await PrintSetupAsync("r1g-f654");
        await R4P.RuleOkAsync(p.L.X.AdminA, "field", "energy_control_procedure", "equipment_covered", p.TechRole, "hide");

        var theo = await R9Calc.OkAsync(await PrintAsync(p.Theo.Client, p.Doc, 1), "Theo prints revision 1");
        Assert.False(HasKey(theo, "header", "equipment_covered"), $"header.equipment_covered is masked for Theo (PEN-32): {theo.ToJsonString()}");
        Assert.DoesNotContain("equipment_covered", LayoutFieldCodes(theo));
        Assert.DoesNotContain("Hydraulic presses, press room bay 3", theo.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("LOTO-PRESS-3", R9Calc.S(theo, "identifier")); // control: the rest of the page is answered
        Assert.True(HasKey(theo, "header", "intended_use"), $"control: a field not named stays: {theo.ToJsonString()}");
        await PrintAuditedOnceAsync(p, p.Theo.Id, 1L, "Theo's print");

        // NC: the administrator (role not named by the rule) sees the field in the header and the layout
        var admin = await R9Calc.OkAsync(await PrintAsync(p.L.X.AdminA, p.Doc, 1), "the administrator prints revision 1");
        Assert.Equal("Hydraulic presses, press room bay 3", (string?)(admin["header"] as JsonObject)?["equipment_covered"]);
        Assert.Contains("equipment_covered", LayoutFieldCodes(admin));
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, p.L.X.Org, Printed));
    }

    [Fact] // F654 / PEN-32 / G2: a section field (device_steps) hidden from "Procedure readers": absent from Theo's header, sections and layout fields; present in all three for the administrator
    public async Task F654_GivenSectionFieldHiddenFromRole_WhenRevisionPrinted_ThenSectionAbsentForThatRoleOnly()
    {
        var p = await PrintSetupAsync("r1g-f654s");
        await R4P.RuleOkAsync(p.L.X.AdminA, "field", "energy_control_procedure", "device_steps", p.TechRole, "hide");

        var theo = await R9Calc.OkAsync(await PrintAsync(p.Theo.Client, p.Doc, 1), "Theo prints revision 1");
        Assert.False(HasKey(theo, "header", "device_steps"), $"header.device_steps is masked for Theo: {theo.ToJsonString()}");
        Assert.False(HasKey(theo, "sections", "device_steps"), $"sections.device_steps is masked for Theo: {theo.ToJsonString()}");
        Assert.DoesNotContain("device_steps", LayoutFieldCodes(theo));
        Assert.True(HasKey(theo, "sections", "isolation_steps"), $"control: another section stays: {theo.ToJsonString()}");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, p.L.X.Org, Printed));

        var admin = await R9Calc.OkAsync(await PrintAsync(p.L.X.AdminA, p.Doc, 1), "the administrator prints revision 1");
        Assert.True(HasKey(admin, "header", "device_steps") && HasKey(admin, "sections", "device_steps"), $"the administrator sees device_steps: {admin.ToJsonString()}");
        Assert.Contains("device_steps", LayoutFieldCodes(admin));
    }

    // ============================================================================ G3 (F659): the procedure read is masked for PEN-32 hidden fields

    private const string EquipmentText = "Hydraulic presses, press room bay 3";
    private const string DeviceStepsText = "device_steps written by the licensee's safety person (QA synthetic)";

    [Fact] // Run 12 R1h / F659 / PEN-32 / G3: equipment_covered hidden from "Procedure readers": Theo's GET /procedures/{id} has no header.equipment_covered and the value text nowhere in the answer; the administrator's read has it (value as written)
    public async Task F659_GivenHeaderFieldHiddenFromRole_WhenProcedureRead_ThenFieldAbsentForThatRoleOnly()
    {
        var p = await PrintSetupAsync("r1h-f659");
        await R4P.RuleOkAsync(p.L.X.AdminA, "field", "energy_control_procedure", "equipment_covered", p.TechRole, "hide");

        var theo = await ProcAsync(p.Theo.Client, p.Doc);
        Assert.False(HasKey(theo, "header", "equipment_covered"), $"header.equipment_covered is masked for Theo on the procedure read (F659, PEN-32): {theo.ToJsonString()}");
        Assert.DoesNotContain(EquipmentText, theo.ToJsonString(), StringComparison.Ordinal);
        Assert.True(HasKey(theo, "header", "intended_use"), $"control: a field not named stays: {theo.ToJsonString()}");
        Assert.Equal("LOTO-PRESS-3", R9Calc.S(theo, "identifier")); // control: the rest of the view is answered

        // NC: the administrator (role not named by the rule) sees the field as written
        var admin = await ProcAsync(p.L.X.AdminA, p.Doc);
        Assert.Equal(EquipmentText, (string?)(admin["header"] as JsonObject)?["equipment_covered"]);
    }

    [Fact] // Run 12 R1h / F659 / PEN-32 / G3: a section field (device_steps) hidden from "Procedure readers": absent from Theo's procedure read header, its text nowhere in the answer; another section stays; the administrator sees it
    public async Task F659_GivenSectionFieldHiddenFromRole_WhenProcedureRead_ThenSectionAbsentForThatRoleOnly()
    {
        var p = await PrintSetupAsync("r1h-f659s");
        await R4P.RuleOkAsync(p.L.X.AdminA, "field", "energy_control_procedure", "device_steps", p.TechRole, "hide");

        var theo = await ProcAsync(p.Theo.Client, p.Doc);
        Assert.False(HasKey(theo, "header", "device_steps"), $"header.device_steps is masked for Theo on the procedure read (F659): {theo.ToJsonString()}");
        Assert.DoesNotContain(DeviceStepsText, theo.ToJsonString(), StringComparison.Ordinal);
        Assert.True(HasKey(theo, "header", "isolation_steps"), $"control: another section stays: {theo.ToJsonString()}");

        var admin = await ProcAsync(p.L.X.AdminA, p.Doc);
        Assert.Equal(DeviceStepsText, (string?)(admin["header"] as JsonObject)?["device_steps"]);
    }

    // ============================================================================ G4 (F658): the PDF export is masked for PEN-32 hidden fields (regression guard)

    private static async Task<string> PdfTextAsync(HttpResponseMessage res, string what)
    {
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: 200 expected: {(int)res.StatusCode} {System.Text.Encoding.UTF8.GetString(bytes)}");
        Assert.Equal("application/pdf", res.Content.Headers.ContentType?.MediaType);
        return System.Text.Encoding.ASCII.GetString(bytes); // the built-in writer emits ASCII text strings (ProcedurePdf)
    }

    [Fact] // Run 12 R1h / F658 / PEN-32 / G4: device_steps hidden from "Procedure readers": the administrator's PDF of revision 1 carries the device_steps text (control: the search finds it); Theo's PDF does not, while another section's text stays
    public async Task F658_GivenSectionFieldHiddenFromRole_WhenRevisionExported_ThenTextAbsentFromThatRolesPdfOnly()
    {
        var p = await PrintSetupAsync("r1h-f658");
        await R4P.RuleOkAsync(p.L.X.AdminA, "field", "energy_control_procedure", "device_steps", p.TechRole, "hide");
        const string isolationText = "isolation_steps written by the licensee's safety person";
        const string deviceText = "device_steps written by the licensee's safety person";

        var admin = await PdfTextAsync(await ExportAsync(p.L.X.AdminA, p.Doc, 1), "the administrator exports revision 1");
        Assert.True(admin.Contains(deviceText, StringComparison.Ordinal), $"control: the administrator's PDF carries the device_steps text (searchable ASCII): {admin}");

        var theo = await PdfTextAsync(await ExportAsync(p.Theo.Client, p.Doc, 1), "Theo exports revision 1");
        Assert.False(theo.Contains(deviceText, StringComparison.Ordinal), $"the device_steps text is masked in Theo's PDF (F658, PEN-32): {theo}");
        Assert.DoesNotContain("device_steps:", theo, StringComparison.Ordinal);
        Assert.True(theo.Contains(isolationText, StringComparison.Ordinal), $"control: another section stays in Theo's PDF: {theo}");
    }
}
