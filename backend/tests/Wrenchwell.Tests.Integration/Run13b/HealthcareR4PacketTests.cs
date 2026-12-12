using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R4, HCF-40 (surveyor packet site_file with cover sheet; spec 2.6, 4.4; HR24, HR27, RC10; F1516). Red first: the kind site_file does
/// not exist (POST /exports answers 422 packet_record_unsupported today).
/// CONTRACT: HR4 L7. QA alignments (disclosed, owed checks): HCF-40-AC5's three-year volume (1,500 test results) and HCF-40-AC6's 300 MB of
/// attachments are not seeded here (the provisional budgets are owed practitioner checks, spec 13 item 7); the background progress fields and
/// the size refusal code are pinned on a small packet (sectionsDone equals sectionsTotal when ready) and structurally (Run13bFx13bTests).
/// HCF-40-AC3's hidden-type case needs a per-type visibility fixture of the technician baseline and is carried to Gate 4 (disclosed).
/// </summary>
public sealed class HealthcareR4PacketTests(TestDatabase fx)
{
    private async Task<(R4W R, R2Pack.Person Exporter)> SiteAsync(string key)
    {
        var r = await R4WorldAsync(fx, key, At(11, 2, 9));
        var exporter = await ExporterAsync(fx, r, "Hannah exporter", [r.Main]);
        await FiledAgencyAsync(fx, r, await CertificateAsync(fx, r.W));
        Now = At(11, 27, 9);
        return (r, exporter);
    }

    [Fact] // HCF-40-AC1: a permitted user builds the Main Hospital packet for 2026-01-01..2026-11-27: the sections in the fixed order ending with audit_trail, the title "Site file: ..., records on file", one reporting.packet.created in the request transaction, readable and electronic both present
    public async Task HCF40_AC1_GivenPermittedUser_WhenSitePacket_ThenSectionsTitleAndOneAudit()
    {
        var (r, exporter) = await SiteAsync("40a1");
        var before = await AuditAsync(fx, r.W, PacketCreated);
        var p = Ready(await PacketZipAsync(r.Org, exporter.Client, r.Main));
        var sections = SectionsIn(p);
        Assert.Contains("agency_inspections", sections);
        Assert.Equal("audit_trail", sections[^1]);
        Assert.Equal(sections, [.. Sections.Where(sections.Contains)]); // the fixed order
        Assert.Contains("Site file:", p.Readable, StringComparison.Ordinal);
        Assert.Contains("records on file", p.Readable, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(p.Electronic), "the electronic form is present");
        Assert.Equal(before + 1, await AuditAsync(fx, r.W, PacketCreated));
        Assert.True(await fx.CountAsync(r.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value::text LIKE '%site_file%'", ("a", PacketCreated)) >= 1,
            "the audit payload names the kind site_file");
    }

    [Fact] // HCF-40-AC2: Annex Clinic with a certificate that expired 2026-09-30: the cover lists the item expired with the date, its counts carry the fourth status overdue, the footer is the fact statement, no verdict word
    public async Task HCF40_AC2_GivenExpiredCertificate_WhenPacket_ThenCoverFactsWithOverdueStatus()
    {
        var r = await R4WorldAsync(fx, "40a2", At(9, 1, 9));
        var exporter = await ExporterAsync(fx, r, "Hannah annex", [r.Annex]);
        var fields = AgencyFields(await CertificateAsync(fx, r.W));
        fields["valid_through"] = Dy(9, 30);
        var id = await RecordOkAsync(r.Omar.Client, AgencyInspection, r.Annex, "Annex agency inspection", fields);
        await R9Calc.OkAsync(await StatusAsync(r.Omar.Client, id, "filed"), "file the annex record");
        Now = At(11, 27, 9);
        var p = Ready(await PacketZipAsync(r.Org, exporter.Client, r.Annex));
        Assert.True(p.Cover is not null, "the packet carries cover.json");
        Assert.Contains(CoverItems(p), i => R9Calc.S(i, "status") == "expired" && (R9Calc.S(i, "valid_through") ?? string.Empty).Contains(Dy(9, 30), StringComparison.Ordinal));
        Assert.True(p.Cover!["counts"]?["overdue"] is not null, "the cover counts carry the fourth status overdue: " + p.Cover.ToJsonString());
        Assert.Contains("It is a list of facts.", p.All, StringComparison.Ordinal);
        NoClaim(p.All, "the annex packet");
    }

    [Fact] // HCF-40-AC3: a user with view but no records.export gets 403; the North Annex-only exporter asking for Main Hospital gets the unknown-id 404 body; reports.export is not required (the permitted exporter holds none)
    public async Task HCF40_AC3_GivenNoExportOrOtherSite_WhenRequested_Then403Or404()
    {
        var (r, _) = await SiteAsync("40a3");
        var viewer = await ExporterAsync(fx, r, "Viewer", [r.Main], export: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await PacketAsync(viewer.Client, r.Main)).StatusCode);
        var annex = await ExporterAsync(fx, r, "Annex exporter", [r.Annex]);
        await SameNotFoundAsync(() => PacketAsync(annex.Client, Guid.CreateVersion7()), () => PacketAsync(annex.Client, r.Main), "the North Annex exporter asks for Main Hospital");
        Assert.Equal(0L, await PacketJobsAsync(fx, r.Org, r.Main));
    }

    [Fact] // HCF-40-AC4: Bravo's administrator and an unknown id requesting Alpha's Main Hospital: one identical 404 that never names the site; nothing queued; NC1 Hannah 200/202; NC2 Bravo's administrator for its own site
    public async Task HCF40_AC4_GivenBravo_WhenRequestingAlphaSite_Then404AsUnknown()
    {
        var (r, exporter) = await SiteAsync("40a4");
        var b = await BravoR4Async(fx, "40a4");
        var foreign = await PacketAsync(b.Admin, r.Main);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.DoesNotContain("Main", await TextAsync(foreign), StringComparison.Ordinal);
        await SameNotFoundAsync(() => PacketAsync(b.Admin, Guid.CreateVersion7()), () => PacketAsync(b.Admin, r.Main), "Bravo asks for Alpha's site");
        Assert.Equal(0L, await PacketJobsAsync(fx, r.Org, r.Main));
        var nc1 = await PacketAsync(exporter.Client, r.Main);
        Assert.True(nc1.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted, $"NC1: {(int)nc1.StatusCode} {await TextAsync(nc1)}");
        var nc2 = await PacketAsync(b.Admin, b.Main);
        Assert.True(nc2.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted, $"NC2: {(int)nc2.StatusCode} {await TextAsync(nc2)}");
    }

    [Fact] // HCF-40-AC4 (empty range): a range that holds no rows is a packet (200/202, the cover lists what is missing), never a 404
    public async Task HCF40_GivenEmptyRange_WhenRequested_ThenPacketNotNotFound()
    {
        var (r, exporter) = await SiteAsync("40er");
        var p = Ready(await PacketZipAsync(r.Org, exporter.Client, r.Main, Dy(1, 1, -5), Dy(2, 1, -5)));
        Assert.Contains("audit_trail", SectionsIn(p));
    }

    [Fact] // HCF-40-AC5 (F1516): the export status read carries sectionsDone and sectionsTotal; when ready they are equal and total is the section count
    public async Task HCF40_AC5_GivenPacket_WhenStatusRead_ThenProgressFields()
    {
        var (r, exporter) = await SiteAsync("40a5");
        var p = Ready(await PacketZipAsync(r.Org, exporter.Client, r.Main));
        var job = await R9Calc.OkAsync(await exporter.Client.GetAsync($"{Exports}/{p.Id}"), "GET status");
        Assert.True(job["sectionsDone"] is not null && job["sectionsTotal"] is not null, "the status read carries progress: " + job.ToJsonString());
        Assert.Equal((int)job["sectionsTotal"]!, (int)job["sectionsDone"]!);
        Assert.True((int)job["sectionsTotal"]! >= 2, "a site file has its sections and the audit trail");
        Assert.True(await fx.CountAsync(r.Org, "SELECT count(*) FROM app.background_job_record j WHERE j.id = @i AND (to_jsonb(j)->'progress') IS NOT NULL AND to_jsonb(j)->>'progress' <> 'null'",
            ("i", p.Id)) == 1, "the progress is stored on the job row (M263)");
    }

    [Fact] // HCF-40-AC7: REQ-5 sent five times: one packet job and one reporting.packet.created; two users building at once get two independent packets
    public async Task HCF40_AC7_GivenReplayAndTwoUsers_ThenOnePerOperation()
    {
        var (r, exporter) = await SiteAsync("40a7");
        var second = await ExporterAsync(fx, r, "Second exporter", [r.Main]);
        var before = await AuditAsync(fx, r.W, PacketCreated);
        var op = Guid.NewGuid().ToString();
        var ids = new List<string?>();
        for (var n = 0; n < 5; n++)
        {
            var res = await PacketAsync(exporter.Client, r.Main, op: op);
            Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted, $"send {n + 1}: {(int)res.StatusCode} {await TextAsync(res)}");
            ids.Add(R9Calc.S(JsonNode.Parse(await TextAsync(res)), "id"));
        }

        Assert.Single(ids.Distinct());
        Assert.Equal(1L, await PacketJobsAsync(fx, r.Org, r.Main));
        Assert.Equal(before + 1, await AuditAsync(fx, r.W, PacketCreated));
        var both = await Task.WhenAll(PacketAsync(exporter.Client, r.Main), PacketAsync(second.Client, r.Main));
        Assert.All(both, a => Assert.True(a.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted));
        Assert.Equal(3L, await PacketJobsAsync(fx, r.Org, r.Main));
    }

    [Fact] // HCF-40-AC8: the generated HTML, JSON and CSV carry none of compliant, complies, compliance status, passed survey; the title carries the applicability notice reference
    public async Task HCF40_AC8_GivenPacket_ThenWordingScanClean()
    {
        var (r, exporter) = await SiteAsync("40a8");
        var p = Ready(await PacketZipAsync(r.Org, exporter.Client, r.Main));
        NoClaim(p.All, "the site packet");
        Assert.Contains(NoticeCode, p.All, StringComparison.Ordinal);
    }

    [Fact] // HCF-40 / HR25: an external auditor account requesting the site packet is 403 (no export at all) and nothing is queued
    public async Task HCF40_GivenAuditor_WhenRequested_Then403()
    {
        var (r, _) = await SiteAsync("40au");
        var (_, lee) = await AuditorAsync(fx, r);
        Assert.Equal(HttpStatusCode.Forbidden, (await PacketAsync(lee.Client, r.Main)).StatusCode);
        Assert.Equal(0L, await PacketJobsAsync(fx, r.Org, r.Main));
    }
}
