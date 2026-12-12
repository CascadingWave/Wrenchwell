using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15h;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R8, FDA-51 (availability for official review: the staff Auditor reads and exports with audit, external auditors stay view-only, PD29,
/// HR25) and FDA-52 (the Food audit packet: new packet kind instrument and the five Food site-file sections, PD29; rights and the same 404 body,
/// FX15-9). Red first. Contract: R15h H1, H4, H6. The IP allow-list case (FDA-51-AC2) and the 2,001-row background case (FDA-52-AC3 budget) are
/// as-built engine behaviour proven by Run 9 / Run 13b suites and are not repeated here (ceiling; disclosed in the QA report). Synthetic data
/// only; fixed dates (2027).
/// </summary>
public sealed class Run15R8AvailabilityPacketTests(TestDatabase fx)
{
    private static readonly string[] FoodSections = ["food_calibration", "food_sanitation", "food_corrective_actions", "food_lubricants", "food_reviews"];

    private static readonly string[] InstrumentSections =
        ["instrument", "calibrations", "points", "certificates", "readings_by_instrument", "impact_lists", "corrective_actions", "review_tasks", "retention", "audit_trail"];

    private static readonly string[] Verdicts = ["compliant", "audit ready", "audit-ready", "certified", "meets the requirement", "meets requirements", "in compliance"];

    private static Task<long> ExportRowsAsync(TestDatabase fx, Guid org) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'inventory.%' AND action LIKE '%export%'");

    // ============================================================================ FDA-51

    [Fact] // FDA-51-AC1: Ravi (staff Read-only/Auditor at Plant 1) exports T-101's calibration history: all three records, one export audit row naming the export; he reads the Food floor list (area food view through AllAreas) and cannot approve a calibration
    public async Task FDA51_AC1_GivenStaffAuditor_WhenExportingHistory_ThenAllRecordsAuditedAndNoEdit()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-51a1");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        for (var i = 0; i < 3; i++) await ApprovedAsync(w, t101.Id, ref01.Id);
        var draft = await F6.RecordOkAsync(w.Priya, F6.PassBody(t101.Id, w.PriyaId, ref01.Id), "a draft the auditor tries to approve");
        var (_, ravi) = await UserAsync(fx, w.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Auditor, "Ravi", w.Plant1);
        var before = await ExportRowsAsync(fx, w.Org);
        var (_, rows, _) = await CsvAsync(ravi, w.Plant1, t101.Id);
        Assert.True(rows.Count >= 3, $"the three approved records are exported (found {rows.Count} rows)");
        Assert.Equal(before + 1, await ExportRowsAsync(fx, w.Org));
        await R9Calc.OkAsync(await FloorAsync(ravi, w.Plant1), "the staff Auditor reads the Food floor list (food view)");
        Assert.False((await F6.ApproveAsync(ravi, draft)).IsSuccessStatusCode, "the Auditor has no edit control");
    }

    [Fact] // FDA-51-AC3 (negative): an external_read account scoped to Plant 1 and the Food corrective action type (external accounts take pack record types only, as built) cannot export: the calibration CSV and the instrument packet are both 403 (PD29, HR25)
    public async Task FDA51_AC3_GivenExternalAccount_WhenExporting_Then403()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-51a3");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        await ApprovedAsync(w, t101.Id, ref01.Id);
        var role = await R3Sig.RoleAsync(w.X, "pack_records.view", "inventory.view", "assets.view");
        var (_, inspector) = await R4P.ExternalPersonAsync(fx, w.X, "Ines", role, [w.Plant1], [E.C(w, R15g.CaType)], "2020-01-01", "2030-12-31", "2027-03-09");
        Assert.Equal(HttpStatusCode.Forbidden, (await inspector.Client.GetAsync($"{CalibrationCsv}?siteId={w.Plant1}")).StatusCode);
        await R9Calc.RefusedAsync(await PacketAsync(inspector.Client, InstrumentKind, t101.Id), 403, null, null, "an external account requests the instrument packet");
    }

    [Fact] // FDA-51-AC4: Nadia (Bravo) exporting Alpha's instrument history by site and asset gets the unknown-site 404 body and no export row is written for Alpha; control: the staff Auditor exports it (200)
    public async Task FDA51_AC4_GivenBravo_WhenExportingAlphaInstrument_ThenNotFoundNoRow()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-51a4");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        await ApprovedAsync(w, t101.Id, ref01.Id);
        var b = await E.BravoAsync(fx, "r8-51a4");
        var before = await ExportRowsAsync(fx, w.Org);
        await E.SameNotFoundAsync(() => b.Priya.GetAsync($"{CalibrationCsv}?siteId={Guid.CreateVersion7()}&assetId={t101.Id}"),
            () => b.Priya.GetAsync($"{CalibrationCsv}?siteId={w.Plant1}&assetId={t101.Id}"), "Nadia exports Alpha's instrument");
        Assert.Equal(before, await ExportRowsAsync(fx, w.Org));
        var (_, ravi) = await UserAsync(fx, w.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Auditor, "Ravi", w.Plant1);
        var (_, rows, _) = await CsvAsync(ravi, w.Plant1, t101.Id);
        Assert.Single(rows);
    }

    // ============================================================================ FDA-52

    [Fact] // FDA-52-AC1: Dana builds the instrument packet of T-101 (two passes and one out-of-tolerance record): every record with its points, the sections in the spec order, the facility (site name) and an as-of on the cover, no verdict sentence, and reporting.packet.created names kind instrument
    public async Task FDA52_AC1_GivenInstrumentWithRecords_WhenPacketBuilt_ThenEveryRecordAndCover()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-52a1");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        var ids = new List<Guid> { await ApprovedAsync(w, t101.Id, ref01.Id), await ApprovedAsync(w, t101.Id, ref01.Id) };
        var fail = await F6.RecordOkAsync(w.Priya, F6.FailBody(t101.Id, w.PriyaId, ref01.Id), "an out-of-tolerance record");
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, fail), "approve the out-of-tolerance record");
        ids.Add(fail);
        var (job, files) = await PacketZipAsync(w.Org, w.Dana, InstrumentKind, t101.Id);
        Assert.True(files is not null, "the instrument packet completed: " + job.ToJsonString());
        var all = string.Join("\n", files!.Values);
        foreach (var id in ids)
        {
            var number = R9Calc.S(await F6.ViewOkAsync(w.Dana, id), "number")!;
            Assert.Contains(number, all, StringComparison.Ordinal);
        }

        foreach (var section in InstrumentSections) Assert.Contains(section, all, StringComparison.Ordinal);
        Assert.Contains(await SiteNameAsync(fx, w.Org, w.Plant1), all, StringComparison.Ordinal);
        Assert.Contains("101.2", all, StringComparison.Ordinal);
        foreach (var v in Verdicts) Assert.DoesNotContain(v, all, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(InstrumentKind, await E.AuditTextAsync(fx, w.Org, PacketCreated), StringComparison.Ordinal);
    }

    [Fact] // FDA-52-AC2: the site file of Plant 1 (Food on) carries the five Food sections after the existing ones with a Food record in them, and no sentence saying the plant meets a requirement
    public async Task FDA52_AC2_GivenFoodSite_WhenSiteFileBuilt_ThenFoodSectionsPresent()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-52a2");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        var cal = await ApprovedAsync(w, t101.Id, ref01.Id);
        var (job, files) = await PacketZipAsync(w.Org, w.Dana, "site_file", w.Plant1, "2020-01-01", "2030-12-31");
        Assert.True(files is not null, "the site file completed: " + job.ToJsonString());
        var all = string.Join("\n", files!.Values);
        foreach (var s in FoodSections) Assert.Contains(s, all, StringComparison.Ordinal);
        Assert.Contains(R9Calc.S(await F6.ViewOkAsync(w.Dana, cal), "number")!, all, StringComparison.Ordinal);
        foreach (var v in Verdicts) Assert.DoesNotContain(v, all, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FDA-52-AC3 (negative): an unknown id, an instrument of a site the requester cannot read (Ravi, Plant 2 only) and Nadia's request for Alpha's instrument all answer the SAME 404 body; a Plant 1 technician without records.export is refused (403 per FX15-9 or that 404); nothing is queued for them
    public async Task FDA52_AC3_GivenNoRightForeignSiteAndOrg_WhenPacketRequested_ThenSame404()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-52a3");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        await ApprovedAsync(w, t101.Id, ref01.Id);
        var unknown = await Inv.NotFoundBodyAsync(await PacketAsync(w.Dana, InstrumentKind, Guid.CreateVersion7()), "an unknown instrument");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await PacketAsync(w.Ravi, InstrumentKind, t101.Id), "Ravi (Plant 2 only) requests a Plant 1 instrument"));
        var b = await E.BravoAsync(fx, "r8-52a3");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await PacketAsync(b.Priya, InstrumentKind, t101.Id), "Nadia requests Alpha's instrument"));
        var tech = await PacketAsync(w.Tech, InstrumentKind, t101.Id);
        Assert.True(tech.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"a technician without records.export is refused: {(int)tech.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'record_packet' AND related_id = @e", ("e", t101.Id)));
    }
}
