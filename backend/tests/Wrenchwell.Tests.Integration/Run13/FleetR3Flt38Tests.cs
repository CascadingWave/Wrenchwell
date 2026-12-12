using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-38 (red first): the generic pack record print and sticker summary routes GET /pack-records/{id}/print and /summary
/// (pack_records.view, site scope; the page model of seam P10), the all-pass guard over the latest linked set (FLT-39 reader), 409
/// summary_requires_signed_report and 409 summary_requires_all_pass (listing the failing labels), and records.packrecord.printed (kind report
/// or summary) written before the answer (no unaudited print). The entity block reads the licensee name and the records-site address; the
/// address set-up is the Developer's (no site address route is named), so AC1 asserts a non-empty entity and the identification fields.
/// </summary>
public sealed class FleetR3Flt38Tests(TestDatabase fx)
{
    private static async Task<JsonObject> PageAsync(HttpResponseMessage res, string what) => await R9Calc.OkAsync(res, what);

    [Fact] // FLT-38-AC1: Luis opens the summary of an all-pass signed report dated 2 March: inspection date, the entity, the identification fields, the passed statement and valid through 2 March Y+1, a note that the physical sticker is outside the product; one printed row of kind summary
    public async Task FLT38_AC1_GivenAllPassSignedReport_WhenSummaryOpened_ThenPrintedAndAudited()
    {
        var p = await InspectionWorldAsync(fx, "38a1");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), FourPass);
        var page = await PageAsync(await p.Luis.Client.GetAsync(SummaryPath(rec)), "GET summary");
        Assert.Equal(R5.Iso(Date(3, 2)), R9Calc.S(page, "inspectionDate"));
        Assert.Equal(R5.Iso(Date(3, 2, 1)), R9Calc.S(page, "validThrough"));
        Assert.Equal("T-101", R9Calc.S(page, "companyNumber"));
        Assert.StartsWith("1FUJGLDR5KLTEST01", R9Calc.S(page, "serialNumber") ?? string.Empty, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(page, "entityName")), "the entity (licensee name or report_kept_by) is shown");
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(page, "statement")), "the passed statement is shown");
        Assert.Contains("sticker", (R9Calc.S(page, "note") ?? string.Empty).ToLowerInvariant(), StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(R9Calc.S(page, "qrSvg")), "the record's QR label");
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, Printed, rec));
        Assert.Contains("summary", await PayloadAsync(fx, p.Org, Printed, rec), StringComparison.Ordinal);
    }

    [Fact] // FLT-38-AC2 (negative): a signed report with Tires failed and no follow-up: the summary is 409 summary_requires_all_pass listing Tires, the full report still prints (audited kind report); an unsigned report's summary is 409 summary_requires_signed_report
    public async Task FLT38_AC2_GivenFailedOrUnsigned_WhenSummaryRequested_ThenRefusedReportPrints()
    {
        var p = await InspectionWorldAsync(fx, "38a2");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), TiresFail);
        await RefusedAsync(await p.Luis.Client.GetAsync(SummaryPath(rec)), 409, SummaryRequiresAllPass, "summary of a failed set", "Tires");
        await PageAsync(await p.Luis.Client.GetAsync(PrintPath(rec)), "the full report prints");
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, Printed, rec));
        Assert.Contains("report", await PayloadAsync(fx, p.Org, Printed, rec), StringComparison.Ordinal);

        var open = await ReportAsync(p.Luis.Client, p.North, p.Trk101, ReportFields(p.Luis.Id, Date(3, 3), p.Trk101), "PIR-0003");
        await RefusedAsync(await p.Luis.Client.GetAsync(SummaryPath(open)), 409, SummaryRequiresSigned, "summary of an unsigned report");
        var draft = await PageAsync(await p.Luis.Client.GetAsync(PrintPath(open)), "the open report prints marked not signed");
        Assert.Equal("false", R9Calc.S(draft, "signed")?.ToLowerInvariant());
    }

    [Fact] // FLT-38-AC3: a signed follow-up dated 20 March where Tires passes makes the set printable from the original id, showing 2 March and 20 March and valid through 2 March Y+1
    public async Task FLT38_AC3_GivenPassingFollowUp_WhenSummaryOfOriginal_ThenBothDatesAndValidThrough()
    {
        var p = await InspectionWorldAsync(fx, "38a3");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), TiresFail);
        var follow = await FollowUpAsync(fx, p, rec, Date(3, 20), [("Tires", "pass")]);
        await SignOkAsync(fx, p.Luis, follow, what: "the follow-up is signed");
        var page = await PageAsync(await p.Luis.Client.GetAsync(SummaryPath(rec)), "summary of the completed set");
        Assert.Equal(R5.Iso(Date(3, 2)), R9Calc.S(page, "inspectionDate"));
        Assert.Contains(R5.Iso(Date(3, 20)), page["followUpDates"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(R5.Iso(Date(3, 2, 1)), R9Calc.S(page, "validThrough"));
    }

    [Fact] // FLT-38-AC4 (pack rule, rendered half; the shipped strings are scanned by the structural class): neither page answer contains "compliant"
    public async Task FLT38_AC4_GivenRenderedPages_WhenScanned_ThenNoClaimWord()
    {
        var p = await InspectionWorldAsync(fx, "38a4");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), FourPass);
        foreach (var path in new[] { SummaryPath(rec), PrintPath(rec) })
        {
            var res = await p.Luis.Client.GetAsync(path);
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"{path}: {(int)res.StatusCode} {text}");
            Assert.DoesNotContain("compliant", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // FLT-38-AC5: Bravo and an Alpha user outside Depot North requesting print and summary get the unknown-id 404 body and no printed row is written for them
    public async Task FLT38_AC5_GivenOtherOrgOrOutOfSite_WhenPrinted_Then404AndNoAudit()
    {
        var p = await InspectionWorldAsync(fx, "38a5");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), FourPass);
        var bravo = await F2.BravoFleetAsync(fx, p.W, "38a5");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (p.X.OutOfSite, "out of site") })
        {
            await SameNotFoundAsync(() => c.GetAsync(PrintPath(Guid.CreateVersion7())), () => c.GetAsync(PrintPath(rec)), who + " print");
            await SameNotFoundAsync(() => c.GetAsync(SummaryPath(Guid.CreateVersion7())), () => c.GetAsync(SummaryPath(rec)), who + " summary");
        }

        Assert.Equal(0L, await AuditAboutAsync(fx, p.Org, Printed, rec));
    }

    [Fact] // FLT-38-AC5 negative controls: NC1 an Alpha user prints the summary (200); NC2 prints the full report (200)
    public async Task FLT38_AC5_NC_GivenAlphaUser_WhenPrinted_ThenServed()
    {
        var p = await InspectionWorldAsync(fx, "38a5n");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), FourPass);
        await PageAsync(await p.Dana.GetAsync(SummaryPath(rec)), "NC1");
        await PageAsync(await p.Dana.GetAsync(PrintPath(rec)), "NC2");
        Assert.Equal(2L, await AuditAboutAsync(fx, p.Org, Printed, rec));
    }

    [Fact] // FLT-38-AC6: with the audit writer failing the summary request is an error and no page is returned
    public async Task FLT38_AC6_GivenAuditFailure_WhenSummaryRequested_ThenErrorNoPage()
    {
        var p = await InspectionWorldAsync(fx, "38a6");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), FourPass);
        var res = await WithAuditRefusedAsync(fx, p.Org, Printed, () => p.Luis.Client.GetAsync(SummaryPath(rec)));
        var text = await res.Content.ReadAsStringAsync();
        Assert.False(Ok(res), $"an unaudited print is not served: {(int)res.StatusCode}");
        Assert.DoesNotContain("validThrough", text, StringComparison.Ordinal);
        Assert.Equal(0L, await AuditAboutAsync(fx, p.Org, Printed, rec));
    }
}
