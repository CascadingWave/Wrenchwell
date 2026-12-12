using System.Net;
using Wrenchwell.Modules.Config;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 Gate 4, Developer self-review round 2 (code review of b8f1df4a, 6 findings; red first). Synthetic data only. Set-ups are copied from
/// G4Cr1Tests (CR2-1, CR2-6), G4CsRelayTests.CS13_27 (CR2-2), FleetR5Fx134Tests.FX134_AC4 (CR2-3) and G4CsRecordTests.CS13_11 (CR2-4).
/// CR2-1  FleetDriverService (ruling F1296, refining F1294): a capture without a hold check is flagged hold_check_missing only when it was
///        received more than the staleness limit after the capture.
/// CR2-2  PackPmDueNotices: "pack on at the site" is PackSwitchService.Effective (through IPackSwitches), the no-row case included.
/// CR2-3  WorkOrderTemplateService: with no hard-stop change row, the author of the value in force is the creator only when the template was
///        created with LegallyRequired true; otherwise there is no author.
/// CR2-4  PmRecordCompletion: an addendum moving the performed date after the site's today is refused at the addendum write (422).
/// CR2-5  is structural (Run13G4CodeReviewR2Tests); CS13_15 keeps its behaviour.
/// CR2-6  FleetR4RecordRules: records.oosorder.vehicle_moved no longer carries the constant from_held_by_other_order.
/// </summary>
public sealed class G4Cr2Tests(TestDatabase fx)
{
    private const string VehicleMoved = "records.oosorder.vehicle_moved";
    private const string PerformedInFuture = "pm_performed_date_in_future";

    // ============================================================================ CR2-1 (F1296)

    private async Task<F2.Dv> DvirAsync(string key)
    {
        var d = await F2.DvirWorldAsync(fx, "cr2-1" + key);
        await F5.SetStalenessAsync(d.Dana, 60);
        return d;
    }

    [Fact] // CR2-1 (red; F1296): staleness 60; an online submit at 14:30 carries clientCapturedAt 14:30 (now) and no holdCheckAsOf: not flagged, no offline_flagged row (today flagged hold_check_missing)
    public async Task CR2_1_GivenCaptureNowWithoutHoldCheck_WhenPosted_ThenNotFlagged()
    {
        var d = await DvirAsync("a");
        await F2.MoveAsync(fx, d.W, At(3, 2, 14, 30));
        var id = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, F5.OfflineDvir(d.T114, Now, null, null, d.Jamal.Pin), "online submit with its capture time"));
        Assert.Equal("false", (await F5.OfflineRowAsync(fx, d.Org, id)).Split('|')[0]);
        Assert.Equal(0L, await F2.AuditAboutAsync(fx, d.Org, F5.OfflineFlagged, id));
    }

    [Fact] // CR2-1 control (F1294 kept for a real replay): staleness 60; received 14:30, captured 13:25 (limit + 5 minutes earlier), no holdCheckAsOf: flagged hold_check_missing, one offline_flagged row
    public async Task CR2_1_NC_GivenStaleCaptureWithoutHoldCheck_WhenPosted_ThenFlagged()
    {
        var d = await DvirAsync("nc");
        await F2.MoveAsync(fx, d.W, At(3, 2, 14, 30));
        var body = F5.OfflineDvir(d.T114, Now.AddMinutes(-65), null, null, d.Jamal.Pin, b => b["lateReason"] = "No signal at the yard");
        var id = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, body, "replay captured 65 minutes before the receipt"));
        Assert.Equal("true", (await F5.OfflineRowAsync(fx, d.Org, id)).Split('|')[0]);
        Assert.Equal(1L, await F2.AuditAboutAsync(fx, d.Org, F5.OfflineFlagged, id));
        Assert.Contains("hold_check_missing", await F2.PayloadAsync(fx, d.Org, F5.OfflineFlagged, id), StringComparison.Ordinal);
    }

    // ============================================================================ CR2-2

    [Fact] // CR2-2: the periodic PM of TRK-101 due 30 September; every live Fleet switch row is closed (no switch row at all, the pack pinned); the reminder job on 31 August sends exactly what PackSwitchService.Effective says (no row: off, so no due notice). Behaviour was already this (the red is the structural CR2_2 test); this pins the no-row case
    public async Task CR2_2_GivenNoSwitchRow_WhenReminderRuns_ThenAsEffectiveSays()
    {
        var pi = await F3.InspectionWorldAsync(fx, "cr2-2", At(2, 1, 8));
        var manager = await F2.FleetManagerAsync(fx, pi.W, "LuisM");
        await F3.SweepAsync(pi.Org, At(2, 1, 9));
        var pm = await F3.PeriodicPmAsync(fx, pi.Org);
        var inst = await F3.InstanceOkAsync(fx, pi.Org, pm, pi.Trk101);
        await F3.InstanceDueAsync(fx, inst.Id, Date(9, 30));
        // set-up SQL: close every live switch row of the Fleet pack in this organization (the pack stays pinned; no row is live)
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pack_switch SET effective_to = greatest(now(), effective_from + interval '1 millisecond')
            WHERE org_id = @o AND pack_id = (SELECT id FROM platform.pack WHERE code = 'fleet') AND effective_to IS NULL
            """, ("o", pi.Org));
        Assert.Equal(0L, await fx.CountAsync(pi.Org, "SELECT count(*) FROM app.pack_switch WHERE pack_id = (SELECT id FROM platform.pack WHERE code = 'fleet') AND effective_to IS NULL"));
        await F3.RemindAsync(pi.Org, At(8, 31, 7));
        var expected = PackSwitchService.Effective(null, null) ? 1L : 0L;
        Assert.Equal(expected, await F2.NoticesAsync(fx, pi.Org, F5.InspectionDueNotice, manager.Id));
        if (expected == 0) Assert.Equal(0L, await fx.CountAsync(pi.Org, "SELECT count(*) FROM app.notification WHERE dedupe_key LIKE 'pm-due-notice:%'")); // nobody told
    }

    // ============================================================================ CR2-3

    private static async Task<HttpResponseMessage> SetLegalAsync(ApiClient c, Guid t, string name, bool legal)
    {
        var rv = (int)(await R9Calc.OkAsync(await c.GetAsync($"{R5.PermitTemplates}/{t}"), "GET template"))["rowVersion"]!;
        return await c.PutAsync($"{R5.PermitTemplates}/{t}", new { id = t, name, legallyRequired = legal, validityHours = 8, requiresNumber = true, active = true, rowVersion = rv });
    }

    private async Task<bool?> LegalAsync(R9Calc.Ctx x, Guid t) =>
        (bool?)(await R9Calc.OkAsync(await x.AdminA.GetAsync($"{R5.PermitTemplates}/{t}"), "GET template"))["legallyRequired"];

    [Fact] // CR2-3 (red): administrator A (work_orders.approve on all sites) created the template with the default LegallyRequired false; A sets it true alone: applied, one hard_stop_changed row and one workorders.legalflag.changed row (no prior author); today 409 legal_flag_second_person_required (the creator was taken as the author)
    public async Task CR2_3_GivenCreatorWithDefaultFlag_WhenTurnedOnAlone_ThenApplied()
    {
        var x = await CtxAsync(fx, "cr2-3a", R5.ChiY(5, 3, 9));
        var (t, name) = await R5.TemplateAsync(x.AdminA, "Hot work close-out " + Hex(4), hardStop: false);
        await R9Calc.OkAsync(await SetLegalAsync(x.AdminA, t, name, true), "the creator turns the default flag on");
        Assert.Equal(true, await LegalAsync(x, t));
        Assert.Equal(1L, await F13.AuditAsync(fx, x.Org, "checklists.permittemplate.hard_stop_changed", t));
        Assert.Equal(1L, await F13.AuditAsync(fx, x.Org, F5.LegalFlagChanged, t));
        Assert.Equal(0L, await F13.AuditAsync(fx, x.Org, "workorders.legalflag.refused", t));
    }

    [Fact] // CR2-3 control (RS-20 kept): A created the template with LegallyRequired true; A clears it alone: 409 legal_flag_second_person_required, flag still true; administrator B clears it: applied, workorders.legalflag.changed names A as the author
    public async Task CR2_3_NC_GivenCreatedLegallyRequired_WhenCreatorClears_Then409AndSecondPersonClears()
    {
        var x = await CtxAsync(fx, "cr2-3b", R5.ChiY(5, 3, 9));
        var (t, name) = await R5.TemplateAsync(x.AdminA, "Hot work close-out " + Hex(4), hardStop: true);
        await R9Calc.RefusedAsync(await SetLegalAsync(x.AdminA, t, name, false), 409, F5.LegalSecondPerson, F5.LegalSecondPersonText, "the creator of the true flag clears it");
        Assert.Equal(true, await LegalAsync(x, t));
        Assert.Equal(0L, await F13.AuditAsync(fx, x.Org, F5.LegalFlagChanged, t));
        await R9Calc.OkAsync(await SetLegalAsync(x.AdminB, t, name, false), "a second person clears the flag");
        Assert.Equal(false, await LegalAsync(x, t));
        Assert.Contains(x.AdminAId.ToString(), await F13.AuditTextAsync(fx, x.Org, F5.LegalFlagChanged, t), StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ CR2-4

    [Fact] // CR2-4 (red): a signed periodic report of 1 March on TRK-101; an addendum moving inspection_date (the PM's performed field) to 5 March, after the site's today: 422 pm_performed_date_in_future, no addendum row, no addendum_added row (today accepted)
    public async Task CR2_4_GivenSignedReport_WhenPerformedDateAddendumInFuture_Then422NothingWritten()
    {
        var p = await InspectionWorldAsync(fx, "cr2-4");
        await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var rec = await SignedReportAsync(fx, p, Date(3, 1), FourPass, title: "PIR-CR2-4");
        var res = await F5.AddendumAsync(p.Dana, rec, "inspection_date", R5.Iso(Date(3, 5)), "Inspector wrote the wrong date");
        Assert.Equal(422, (int)res.StatusCode);
        Assert.Contains(PerformedInFuture, await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0L, await F5.AddendaCountAsync(fx, p.Org, rec));
        Assert.Equal(0L, await AddendumAuditsAsync(p.Org, rec));
    }

    [Fact] // CR2-4 control: a vehicle correction on a signed report with a past performed date (1 March) succeeds and moves the completion (as CS13_11)
    public async Task CR2_4_NC_GivenPastPerformedDate_WhenVehicleCorrected_ThenAccepted()
    {
        var p = await InspectionWorldAsync(fx, "cr2-4nc");
        var trk102 = await VehicleAsync(fx, p.W, "TRK-102", attributes: Complete(marked: true, company: "T-102"));
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var rec = await SignedReportAsync(fx, p, Date(3, 1), FourPass, title: "PIR-CR2-4NC");
        await R9Calc.OkAsync(await F5.CorrectVehicleAsync(p.Dana, rec, trk102, "Inspector wrote the wrong unit"), "vehicle corrected to TRK-102");
        Assert.Equal(1L, await F5.AddendaCountAsync(fx, p.Org, rec));
        Assert.Contains(R5.Iso(Date(3, 1)), (await InstanceOkAsync(fx, p.Org, pm, trk102)).LastCompletion, StringComparison.Ordinal);
    }

    private Task<long> AddendumAuditsAsync(Guid org, Guid rec) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'records.packaddendum.added' AND new_value->>'pack_record_id' = @r", ("r", rec.ToString()));

    // ============================================================================ CR2-6

    [Fact] // CR2-6 (red): an order on T-114 corrected to T-115: records.oosorder.vehicle_moved still names both vehicles and T-114's status, and no longer carries the constant from_held_by_other_order
    public async Task CR2_6_GivenOrderCorrectedToAnotherVehicle_WhenMoved_ThenAuditHasNoConstantField()
    {
        var p = await R4WorldAsync(fx, "cr2-6");
        var gina = await GinaAsync(fx, p.W);
        var t114 = await F2.TruckAsync(fx, p.W, "T-114");
        var t115 = await F2.TruckAsync(fx, p.W, "T-115", company: "AF-115");
        await MoveAsync(fx, p.W, At(3, 10, 8, 15));
        var order = await RecordAsync(gina.Client, OosOrder, p.North, "OOS-CR2-6", OrderFields(t114, At(3, 10, 8, 15)), t114);
        await R9Calc.OkAsync(await F5.AddendumAsync(gina.Client, order, F5.VehicleField, t115.ToString(), "Officer wrote the wrong unit number"), "vehicle corrected to T-115");
        Assert.Equal(1L, await F2.AuditAboutAsync(fx, p.Org, VehicleMoved, order));
        var payload = await F2.PayloadAsync(fx, p.Org, VehicleMoved, order);
        Assert.Contains(t114.ToString(), payload, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(t115.ToString(), payload, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("from_status", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("from_held_by_other_order", payload, StringComparison.Ordinal);
    }
}
