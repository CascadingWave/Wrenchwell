using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-19 (Run 15 final review C12; ACCEPTED with no build, CR2-3): the unmark (POST /documents/{id}/offline-mark/retire) of a
/// restricted-type document the caller may not read answers by a slightly different code path (OfflineDocumentMarkService.UnmarkAsync: the live
/// mark is read first, then the restriction for someone else's mark) but with the SAME status and body as an unknown id, and writes nothing.
/// One pin, green on arrival; it records the acceptance (no red phase). The world is the Run 15 CR2-3 world: Ada (documents verbs, no protected
/// role) and the administrator's mark of a validation package made while regulated_records was off, then the pack on (the type restricted).
/// </summary>
public sealed class Run16RoundR4OfflineMarkPinTests(TestDatabase fx)
{
    private static readonly string[] DocVerbs = ["documents.view", "documents.create", "documents.edit", "assets.view", "locations.view"];

    [Fact] // FX16-19-AC1 (pin, accepted): Ada unmarks the administrator's mark of a restricted validation package and an unknown document id: both 404 with the same body; the mark stays live and no mobile.document.unmarked row is written
    public async Task FX16_19_AC1_GivenRestrictedAndUnknownDocument_WhenAdaUnmarks_ThenSame404AndNothingWritten()
    {
        var w = await R15c.WorldAsync(fx, "r16-r4-om1", rrOn: false);
        var ada = await R4P.PersonAsync(fx, w.X, "Ada", [w.X.South], DocVerbs);
        var type = await R5.ListValueAsync(fx, w.X, "Controlled document type", "validation_package", "Validation package");
        var doc = R9Calc.G(await R9Calc.OkAsync(await R5.RegisterAsync(w.X.AdminA, R5.RegisterForm("Validation package FX16-19 " + R9Clk.Hex(6), type, null, w.X.AdminAId, 12, "2028-01-31")),
            "register the validation package"), "documentId")!.Value;
        await R9Calc.OkAsync(await w.X.AdminA.PostAsync($"/api/v1/documents/{doc}/offline-mark", new { }), "the administrator marks (pack off)");
        await R15.RrOnAsync(fx, w.X);
        var unmarkedBefore = await fx.CountAsync(w.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'mobile.document.unmarked'");

        var unknown = await Inv.NotFoundBodyAsync(await ada.Client.PostAsync($"/api/v1/documents/{Guid.CreateVersion7()}/offline-mark/retire", new { }), "an unknown document");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await ada.Client.PostAsync($"/api/v1/documents/{doc}/offline-mark/retire", new { }), "Ada unmarks the restricted document"));
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.offline_document_mark WHERE document_id = @d AND retired_at IS NULL", ("d", doc)));
        Assert.Equal(unmarkedBefore, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'mobile.document.unmarked'"));
    }
}
