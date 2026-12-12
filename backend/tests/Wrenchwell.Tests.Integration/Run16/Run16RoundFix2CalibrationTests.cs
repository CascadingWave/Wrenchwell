using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using G = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round 2 (orchestrator reviews R5 at a8e11da8 and fix-delta at b74ea50c), calibration findings. Red first; grounded at HEAD b74ea50c.
/// OR25 (CalibrationService.R6.cs:99): every save re-runs IsVisibleApprovedAsync on extension.procedureDocumentRevisionId, even when the id is the one
///      ALREADY STORED on the draft, so a draft whose revision was later superseded (a newer approved revision) or hidden from the editor (a restricted
///      document type) can no longer be saved at all. CONTRACT: the approved-and-visible check runs only when the sent id differs from the stored one;
///      the unchanged stored id is accepted (200, still stored); changing to ANOTHER invalid revision is still 422 procedure_revision_invalid.
///      World: Run16RoundR5ProcedureRevisionTests (R15f.CalWorldAsync, TH-12, a gauge document; Rae with RecorderVerbs incl. calculations.view and
///      calculations.create, F1868).
/// OR38 (CalibrationService.R7.cs:52): the early expectedBack check (OR19) runs for every status except out_of_service, so a RETIRED instrument now
///      answers 422 on expectedBack instead of the 409 instrument_not_at_vendor it answered before (SetByCheckAsync starts no episode for a non-live
///      asset). CONTRACT: the early check runs only for a live asset; a retired instrument answers 409 instrument_not_at_vendor whatever date is
///      typed, nothing written. World: Run16RoundR4SendOutTests (R15e at 2027-03-02 09:00, site date moved to 2027-03-12).
/// </summary>
public sealed class Run16RoundFix2CalibrationTests(TestDatabase fx)
{
    private static readonly string[] RecorderVerbs = ["assets.view", "inventory.view", "inventory.create", "documents.view", "calculations.view", "calculations.create"]; // F1868
    private const string NotAtVendor = "instrument_not_at_vendor";

    private sealed record World(E.W W, Guid Ref01, R6Q.AssetRef Th12);

    private async Task<World> WorldAsync(string key)
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, key);
        var th12 = await F6.InstrumentAsync(fx, w, "TH-12");
        return new World(w, ref01.Id, th12);
    }

    private static Dictionary<string, object?> Body(World x, Guid? revision)
    {
        var body = F6.PassBody(x.Th12.Id, x.W.PriyaId, x.Ref01);
        ((Dictionary<string, object?>)body["extension"]!)["procedureDocumentRevisionId"] = revision;
        return body;
    }

    private Task<string?> StoredAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, "SELECT procedure_document_revision_id::text FROM app.calibration_record WHERE id = @r", ("r", record)));

    private Task<bool> SupersededAsync(Guid org, Guid revision) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<bool>(c, "SELECT superseded_at IS NOT NULL FROM app.document_revision WHERE id = @r", ("r", revision)));

    // ============================================================================ OR25

    // Expected red (b74ea50c): the PUT re-checks the stored revision 3, which is now superseded: 422 procedure_revision_invalid instead of 200.
    [Fact] // OR25 (superseded after save): the draft stores revision 3; revision 4 is uploaded (approved on upload, 3 superseded); the draft saved again with revision 3 unchanged: 200, revision 3 still stored; then a change to the superseded revision 2 (a DIFFERENT id): 422 procedure_revision_invalid, revision 3 kept
    public async Task OR25_GivenStoredRevisionSupersededLater_WhenSavedUnchanged_Then200AndChangeToOtherInvalidStill422()
    {
        var x = await WorldAsync("r16fx2-or25s");
        var holder = await E.AssetAsync(fx, x.W, "Gauge bench", "GB-01");
        var sop = await R5.DocumentAsync(fx, x.W.X, holder.Id, "SOP-12 Gauge calibration " + Hex(4), revisions: 3); // approval not required: approved on upload
        var rev2 = await R12Proc.RevisionIdAsync(fx, x.W.Org, sop, 2);
        var rev3 = await R12Proc.RevisionIdAsync(fx, x.W.Org, sop, 3);
        var id = await F6.RecordOkAsync(x.W.Priya, Body(x, rev3), "record with revision 3 as the method");
        Assert.Equal(rev3.ToString(), await StoredAsync(x.W.Org, id));

        await R5.ReviseOkAsync(fx, x.W.X, x.W.Priya, sop, "rev 4 " + Hex(6)); // revision 4 approved on upload; revision 3 superseded
        Assert.True(await SupersededAsync(x.W.Org, rev3), "set-up control: revision 3 is superseded after revision 4");

        await R9Calc.OkAsync(await F6.EditAsync(x.W.Priya, id, Body(x, rev3)), "the draft saved again with its stored (now superseded) revision unchanged");
        Assert.Equal(rev3.ToString(), await StoredAsync(x.W.Org, id));

        await R9Calc.RefusedAsync(await F6.EditAsync(x.W.Priya, id, Body(x, rev2)), 422, R5Cal.RevisionInvalid, null, "a change to another (superseded) revision");
        Assert.Equal(rev3.ToString(), await StoredAsync(x.W.Org, id));
    }

    // Expected red (b74ea50c): Rae's PUT re-checks the stored register revision, now hidden from her (restricted type): 422 instead of 200.
    [Fact] // OR25 (hidden after save): Rae saves a draft with a register document's revision, then its type is made restricted (Rae is not in a restricted role); Rae saves the draft again with the stored revision unchanged: 200, still stored; a change to a Plant 2 document's revision (hidden, different id): 422 procedure_revision_invalid, the stored one kept
    public async Task OR25_GivenStoredRevisionHiddenLater_WhenEditorSavesUnchanged_Then200AndChangeToHiddenOther422()
    {
        var x = await WorldAsync("r16fx2-or25h");
        var rae = await R4P.PersonAsync(fx, x.W.X, "Rae", [x.W.Plant1], RecorderVerbs);
        await R15.RrOnAsync(fx, x.W.X);
        var type = await R5.ListValueAsync(fx, x.W.X, "Controlled document type", "calibration_method", "Calibration method");
        var registered = await R9Calc.OkAsync(await R5.RegisterAsync(x.W.Priya, R5.RegisterForm("Later restricted method " + Hex(4), type, null, x.W.PriyaId, 12, "2028-01-31")), "register the method");
        var regRev = await R12Proc.RevisionIdAsync(fx, x.W.Org, R9Calc.G(registered, "documentId") ?? R9Calc.Id(registered), 1);
        var id = await F6.RecordOkAsync(rae.Client, Body(x, regRev), "Rae records while the type is not restricted");
        await R15b.SettingAsync(x.W.X, "regulated_records.restricted_document_types", null, new[] { "calibration_method" }, "2027-03-02");

        await R9Calc.OkAsync(await F6.EditAsync(rae.Client, id, Body(x, regRev)), "Rae saves the draft again with its stored (now hidden) revision unchanged");
        Assert.Equal(regRev.ToString(), await StoredAsync(x.W.Org, id));

        var far = await E.AssetAsync(fx, x.W, "Plant 2 bench", "GB-21", x.W.Plant2);
        var farDoc = await R5.DocumentAsync(fx, x.W.X, far.Id, "Plant 2 gauge method " + Hex(4));
        var farRev = await R12Proc.RevisionIdAsync(fx, x.W.Org, farDoc, 1);
        await R9Calc.RefusedAsync(await F6.EditAsync(rae.Client, id, Body(x, farRev)), 422, R5Cal.RevisionInvalid, null, "Rae changes to a Plant 2 document's revision");
        Assert.Equal(regRev.ToString(), await StoredAsync(x.W.Org, id));
    }

    // ============================================================================ OR38

    private static Task<HttpResponseMessage> SendOutAsync(ApiClient c, Guid asset, string? expectedBack) =>
        R9Calc.OpPostAsync(c, $"{G.Calibration}/instruments/{asset}/send-out",
            new Dictionary<string, object?> { ["vendor"] = "Acme Cal", ["expectedBack"] = expectedBack, ["note"] = null });

    private static async Task RetireAsync(E.W w, Guid asset)
    {
        var rv = (int)(await R9Calc.OkAsync(await w.Priya.GetAsync($"/api/v1/assets/{asset}"), "GET the asset"))["rowVersion"]!;
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, $"/api/v1/assets/{asset}/retire", new Dictionary<string, object?>
        {
            ["reasonText"] = "Torque tester replaced (QA fix round 2)", ["children"] = null, ["rowVersion"] = rv, ["effectiveAt"] = null, ["backdateReason"] = null, ["reasonValueId"] = null,
        }), "retire the instrument");
    }

    // Expected red (b74ea50c): statusNow is "retired" (not out_of_service), so EnsureExpectedBack runs first and answers 422 on expectedBack.
    [Theory] // OR38: a RETIRED instrument sent out with an expected date in the past, or past the two-year bound: 409 instrument_not_at_vendor (the not-live refusal), not 422; still retired, no sent_out row
    [InlineData("2027-03-01")]
    [InlineData("2031-01-01")]
    public async Task OR38_GivenRetiredInstrument_WhenSentOutWithBadDate_Then409NotAtVendor(string expectedBack)
    {
        var w = await E.WorldAsync(fx, "r16fx2-or38-" + expectedBack[..4]);
        var tq = await F6.InstrumentAsync(fx, w, "TQ-5", name: "Torque tester");
        await RetireAsync(w, tq.Id);
        Assert.Equal("retired", await F6.AssetStatusAsync(fx, w.Org, tq.Id)); // set-up control
        Now = E.At(3, 12, 9);

        var body = await R9Calc.RefusedAsync(await SendOutAsync(w.Priya, tq.Id, expectedBack), 409, NotAtVendor, null, $"send-out of a retired instrument expected back {expectedBack}");
        Assert.DoesNotContain("expectedBack", JsonNode.Parse(body)?["errors"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("retired", await F6.AssetStatusAsync(fx, w.Org, tq.Id));
        Assert.Equal(0L, await G.AuditNamingAsync(fx, w.Org, G.SentOut, tq.Id));
    }

    // Pin (green at b74ea50c): with no expected date the retired instrument is the 409 instrument_not_at_vendor refusal (the answer OR38 keeps for any date).
    [Fact] // OR38 (pin): a retired instrument sent out with no expected date: 409 instrument_not_at_vendor, nothing written
    public async Task OR38_GivenRetiredInstrument_WhenSentOutWithoutDate_Then409()
    {
        var w = await E.WorldAsync(fx, "r16fx2-or38n");
        var tq = await F6.InstrumentAsync(fx, w, "TQ-6", name: "Torque tester");
        await RetireAsync(w, tq.Id);
        Now = E.At(3, 12, 9);
        await R9Calc.RefusedAsync(await SendOutAsync(w.Priya, tq.Id, null), 409, NotAtVendor, null, "send-out of a retired instrument with no date");
        Assert.Equal("retired", await F6.AssetStatusAsync(fx, w.Org, tq.Id));
        Assert.Equal(0L, await G.AuditNamingAsync(fx, w.Org, G.SentOut, tq.Id));
    }
}
