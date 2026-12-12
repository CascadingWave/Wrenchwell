using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run4.R5Ins;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R4, S17-12 (security review, Low, Confirmed, partly domain-amplified: a regulated inspection record; QA red first, tests only, grounded
/// at 89d6c1fd). InspectionService checks a certificate or addendum file id only with db.Set&lt;FileObject&gt;().AnyAsync(f =&gt; f.Id == file)
/// (InspectionService.cs:288 RecordResultAsync, :516 AddAddendumAsync, :640 AddExistingAsync): ANY file of the organization passes, including a file
/// of another work order, a qualification evidence file and a held file (scan pending).
/// CONTRACT: the file of a result (certificateFileId) or an addendum (fileId) must be a file attached to the inspection's own work order (the I4
/// route POST /work-orders/{id}/attachments, or a file uploaded for the inspection) and not held (FileScan.IsHeld); otherwise 422 at the field and
/// nothing is stored (no result, no addendum row, no instance). An entered existing certificate has no work order (I4: no free-standing file route),
/// so a file of a work order is refused there too.
/// World: R3Pm.CtxAsync (Run 4 R5 inspection world): a regulatory PM on two new assets generates two instances, each with its own work order.
/// Synthetic data only.
/// </summary>
public sealed class Run17RoundR4DataInspectionFileTests(TestDatabase fx)
{
    private sealed record Two(R2Pm.Ctx C, Guid Ins1, Guid Wo1, Guid Ins2, Guid Wo2);

    private async Task<Two> TwoAsync(string key)
    {
        var c = await R3Pm.CtxAsync(fx, key);
        var pm = await RegulatoryAsync(fx, c, [await R3Pm.NewAssetAsync(c), await R3Pm.NewAssetAsync(c)]);
        var rows = await InstancesOfPmAsync(fx, c.Org, pm);
        Assert.True(rows.Length >= 2, "setup: two inspection instances");
        return new Two(c, R3Pm.Gid(rows[0], "id"), R3Pm.Gid(rows[0], "work_order_id"), R3Pm.Gid(rows[1], "id"), R3Pm.Gid(rows[1], "work_order_id"));
    }

    private static async Task AssertRefusedAtAsync(HttpResponseMessage res, string field, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == (HttpStatusCode)422, $"{what}: expected 422, got {(int)res.StatusCode}: {body}");
        var errors = (JsonNode.Parse(body) as JsonObject)?["errors"] as JsonObject;
        Assert.True(errors is not null && errors.ContainsKey(field), $"{what}: the refusal names {field}: {body}");
    }

    private async Task AssertNoResultAsync(Guid org, Guid id)
    {
        var row = await InstanceRowAsync(fx, org, id);
        Assert.Null(R3Pm.S(row, "result"));
        Assert.Null(R3Pm.S(row, "certificate_file_id"));
    }

    /// <summary>A qualification evidence file of a technician of the organization (the C-03 route); its file id.</summary>
    private async Task<Guid> EvidenceFileAsync(R2Pm.Ctx c)
    {
        var type = Guid.Parse((string)(await R3.CreatedJsonAsync(await c.Admin.PostAsync("/api/v1/qualification-types",
            new { name = "Gas safe R17R4 " + Guid.NewGuid().ToString("N")[..6], issuerGuidance = "State licensing board", requiresExpiry = false, requiresEvidence = true })))["id"]!);
        var email = $"ev.{Guid.NewGuid():N}"[..20] + $"@{c.X.O.Org.Code}.test";
        var person = await fx.CreateUserAsync(c.Org, "Eve Evidence", email, BaselineRoles.Technician, [c.Site]);
        var q = Guid.Parse((string)(await R3.CreatedJsonAsync(await c.Admin.PostAsync($"/api/v1/users/{person}/qualifications",
            new { qualificationTypeId = type, certificateNumber = "GS-R17R4", issuer = "State board", issuedOn = (DateOnly?)null, expiresOn = (DateOnly?)null, verified = false })))["id"]!);
        var rv = (int)(await R2.OkJsonAsync(await c.Admin.GetAsync($"/api/v1/qualifications/{q}")))["rowVersion"]!;
        var view = await R2.OkJsonAsync(await c.Admin.PostAsync($"/api/v1/users/{person}/qualifications/{q}/evidence",
            R5Records.Form("gas-safe.pdf", "application/pdf", R5Records.Pdf("evidence R17R4"), new Dictionary<string, string?> { ["rowVersion"] = rv.ToString(System.Globalization.CultureInfo.InvariantCulture) })));
        return Guid.Parse((string)view["evidenceFile"]!["id"]!);
    }

    private Task<long> InstancesAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.inspection_instance");

    // ============================================================================ the result (InspectionService.cs:288)

    // Expected red (89d6c1fd): the file exists in the organization, so the pass is recorded with work order 2's file: 200.
    [Fact] // S17-12 (red first): instance 1's pass names a certificate file attached to instance 2's work order: 422 at certificateFileId; instance 1 has no result and no file
    public async Task S17_12_GivenFileOfAnotherWorkOrder_WhenResultRecorded_Then422AndNothingStored()
    {
        var t = await TwoAsync("r17r4-ins-other");
        var foreign = await CertificateFileAsync(t.C.Admin, t.Wo2, "other-order-certificate.jpg");

        await AssertRefusedAtAsync(await RecordAsync(t.C.Admin, t.Ins1, PassBody(T.AddMonths(11), "QA-CERT-R17R4-1", foreign)), "certificateFileId", "a pass with another order's file");

        await AssertNoResultAsync(t.C.Org, t.Ins1);
    }

    // Expected red (89d6c1fd): a qualification evidence file of the same organization passes the AnyAsync test.
    [Fact] // S17-12 (red first): instance 1's pass names a technician's qualification evidence file: 422 at certificateFileId; nothing stored
    public async Task S17_12_GivenQualificationEvidenceFile_WhenResultRecorded_Then422AndNothingStored()
    {
        var t = await TwoAsync("r17r4-ins-evidence");
        var evidence = await EvidenceFileAsync(t.C);

        await AssertRefusedAtAsync(await RecordAsync(t.C.Admin, t.Ins1, PassBody(T.AddMonths(11), "QA-CERT-R17R4-2", evidence)), "certificateFileId", "a pass with an evidence file");

        await AssertNoResultAsync(t.C.Org, t.Ins1);
    }

    // Expected red (89d6c1fd): the held state is not read: 200.
    [Fact] // S17-12 (red first): instance 1's own order's certificate scan is held (scan pending); the pass names it: 422 at certificateFileId; nothing stored
    public async Task S17_12_GivenHeldFileOfOwnWorkOrder_WhenResultRecorded_Then422AndNothingStored()
    {
        var t = await TwoAsync("r17r4-ins-held");
        var held = await CertificateFileAsync(t.C.Admin, t.Wo1, "held-certificate.jpg");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.file_object SET scan_status = 'pending_scan' WHERE id = @f", ("f", held));

        await AssertRefusedAtAsync(await RecordAsync(t.C.Admin, t.Ins1, PassBody(T.AddMonths(11), "QA-CERT-R17R4-3", held)), "certificateFileId", "a pass with a held file");

        await AssertNoResultAsync(t.C.Org, t.Ins1);
    }

    [Fact] // S17-12 (control, green today and after): instance 1's pass names the certificate scan attached to its own work order: 200, the file is stored on the result
    public async Task S17_12_Control_GivenFileOfOwnWorkOrder_WhenResultRecorded_ThenStored()
    {
        var t = await TwoAsync("r17r4-ins-own");
        var own = await CertificateFileAsync(t.C.Admin, t.Wo1, "own-certificate.jpg");

        var passed = await RecordOkAsync(t.C.Admin, t.Ins1, PassBody(T.AddMonths(11), "QA-CERT-R17R4-4", own));

        Assert.Equal(own.ToString(), R3Pm.S(passed, "certificateFileId"));
        Assert.Equal(own.ToString(), R3Pm.S(await InstanceRowAsync(fx, t.C.Org, t.Ins1), "certificate_file_id"));
    }

    // ============================================================================ the addendum (InspectionService.cs:516)

    // Expected red (89d6c1fd): the addendum's file need only exist in the organization: the addendum is written.
    [Fact] // S17-12 (red first): a "certificate attached" addendum on sealed instance 1 names a file of instance 2's work order: 422 at fileId; no addendum row
    public async Task S17_12_GivenFileOfAnotherWorkOrder_WhenAddendumFiled_Then422AndNoAddendum()
    {
        var t = await TwoAsync("r17r4-ins-add");
        await PassAndSealAsync(fx, t.C, t.C.Admin, t.Ins1, PassBody(T.AddMonths(11), "QA-CERT-R17R4-5"));
        var foreign = await CertificateFileAsync(t.C.Admin, t.Wo2, "other-order-addendum.jpg");

        await AssertRefusedAtAsync(await AddendumAsync(t.C.Admin, t.Ins1, AddendumBody("certificate_attached", fileId: foreign)), "fileId", "an addendum with another order's file");

        Assert.Empty(await AddendaRowsAsync(fx, t.C.Org, t.Ins1));
    }

    [Fact] // S17-12 (control, green today and after): the same addendum naming a scan attached to instance 1's own work order is filed (one addendum row)
    public async Task S17_12_Control_GivenFileOfOwnWorkOrder_WhenAddendumFiled_ThenStored()
    {
        var t = await TwoAsync("r17r4-ins-addok");
        await PassAndSealAsync(fx, t.C, t.C.Admin, t.Ins1, PassBody(T.AddMonths(11), "QA-CERT-R17R4-6"));
        var own = await CertificateFileAsync(t.C.Admin, t.Wo1, "own-addendum.jpg");

        var res = await AddendumAsync(t.C.Admin, t.Ins1, AddendumBody("certificate_attached", fileId: own));

        Assert.True(res.IsSuccessStatusCode, $"the addendum is filed: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Single(await AddendaRowsAsync(fx, t.C.Org, t.Ins1));
    }

    // ============================================================================ an existing certificate (InspectionService.cs:640)

    // Expected red (89d6c1fd): the existing certificate is created with another order's file: 201.
    [Fact] // S17-12 (red first): an entered existing certificate (no work order) names the certificate scan of instance 2's work order: 422 at certificateFileId; no instance created
    public async Task S17_12_GivenWorkOrderFile_WhenExistingCertificateEntered_Then422AndNothingCreated()
    {
        var t = await TwoAsync("r17r4-ins-exist");
        var foreign = await CertificateFileAsync(t.C.Admin, t.Wo2, "other-order-existing.jpg");
        var before = await InstancesAsync(t.C.Org);

        await AssertRefusedAtAsync(await ExistingAsync(t.C.Admin, ExistingBody(await R3Pm.NewAssetAsync(t.C), null, fileId: foreign)), "certificateFileId",
            "an existing certificate with an order's file");

        Assert.Equal(before, await InstancesAsync(t.C.Org));
    }
}
