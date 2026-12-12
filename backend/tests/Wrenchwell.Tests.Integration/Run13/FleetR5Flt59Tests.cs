using System.Net;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5, FLT-59 (notices and escalation; PARTIAL; RS-19). Built: the audience notifier (IAudienceNotifier, AudienceNotifier.cs; moved to R2
/// by F1223), the escalation service and its rule route, the reminder jobs. Red in R5 (seam H4, H5): the shipped fleet_dvir_defect audience is
/// shop_lead only (the entry says shop lead and fleet manager); the four new notice types are absent; records.packnotice.sent and
/// records.packnotice.acknowledged do not exist; the certification does not acknowledge the pending notice; a notice with no holder is dropped
/// (no fallback to the site's Administrators); the escalation wait has no upper bound and its lower bound is 1 minute; an unknown audience role
/// loads. Deviation SA-58: the escalation rule screen saves through POST /notifications/escalation-rules (no PUT). Contract items 5, 6.
/// </summary>
public sealed class FleetR5Flt59Tests(TestDatabase fx)
{
    private sealed record Nw(F2.Dv D, R2Pack.Person Dana, R2Pack.Person Luis);

    private async Task<Nw> NoticeWorldAsync(string key, bool alsoSouth = false)
    {
        var d = await F2.DvirWorldAsync(fx, "r5-59" + key, alsoSouth);
        var dana = await F2.ShopLeadAsync(fx, d.W, "DanaW");
        var luis = await F2.FleetManagerAsync(fx, d.W, "LuisO");
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 12));
        return new Nw(d, dana, luis);
    }

    [Fact] // FLT-59-AC1 (source acceptance; red: audience shop_lead only and no records.packnotice.sent): the brakes defect DVIR notifies the shop lead and the fleet manager once each with fleet_dvir_defect, the text names T-114 and the group but not the defect free text, and one records.packnotice.sent row is written
    public async Task FLT59_AC1_GivenDefectDvir_WhenSigned_ThenShopLeadAndFleetManagerNotified()
    {
        var n = await NoticeWorldAsync("a1");
        var report = F2.IdOf(await F2.DefectReportAsync(n.D.Jamal, n.D.T114, F2.BrakeLeak));
        Assert.Equal(1L, await F2.NoticesAsync(fx, n.D.Org, DefectNotice, n.Dana.Id));
        Assert.Equal(1L, await F2.NoticesAsync(fx, n.D.Org, DefectNotice, n.Luis.Id));
        var text = await NoticeTextAsync(fx, n.D.Org, DefectNotice, n.Luis.Id);
        Assert.Contains("T-114", text, StringComparison.Ordinal);
        Assert.DoesNotContain(F2.BrakeLeak.Description, text, StringComparison.Ordinal);
        Assert.Equal(1L, await F2.AuditAboutAsync(fx, n.D.Org, PackNoticeSent, report));
        var payload = await F2.PayloadAsync(fx, n.D.Org, PackNoticeSent, report);
        Assert.Contains(DefectNotice, payload, StringComparison.Ordinal);
        Assert.DoesNotContain("LuisO", payload, StringComparison.Ordinal);
    }

    [Fact] // FLT-59-AC2 (red: no fleet_certification_pending type and no acknowledge-by-certification): with a 120-minute rule to the Fleet manager, the uncertified DVIR escalates at 20:12; after the certification at 20:30 the pending notice is acknowledged (records.packnotice.acknowledged) and no further escalation fires
    public async Task FLT59_AC2_GivenEscalationRule_WhenNoCertification_ThenEscalatesUntilCertified()
    {
        var n = await NoticeWorldAsync("a2");
        var managerRole = await TemplateRoleIdAsync(fx, n.D.Org, F2.FleetManagerTemplate);
        await R9Calc.OkAsync(await EscalationRuleAsync(n.D.Dana, CertPendingNotice, 120, "role", managerRole, 2), "the pending-certification rule");
        // Run 13 R5 test set-up fix (H20, disclosed): the certifier holds the role when the report is signed (a notice reaches the role's holders
        // at that moment; a person given the role later was not told)
        var sofia = await F2.SofiaAsync(fx, n.D.W);
        var report = F2.IdOf(await F2.DefectReportAsync(n.D.Jamal, n.D.T114, F2.BrakeLeak));
        Assert.True(await F2.NoticesAsync(fx, n.D.Org, CertPendingNotice, sofia.Id) >= 1, "the certifier gets fleet_certification_pending");
        await F2.MoveAsync(fx, n.D.W, At(3, 2, 20, 13));
        var before = await EscalationsAsync(fx, n.D.Org);
        await RunEscalationAsync(n.D.Org);
        Assert.True(await EscalationsAsync(fx, n.D.Org) > before, "the uncertified DVIR escalates");
        await F2.MoveAsync(fx, n.D.W, At(3, 2, 20, 30));
        var defects = await F2.DefectIdsAsync(fx, n.D.Org, report);
        var wo = (await F2.WorkOrdersOfAsync(fx, n.D.Org, report)).FirstOrDefault();
        if (wo != Guid.Empty) await F2.OrderStatusAsync(fx, wo, "completed");
        await F2.CertifiedAsync(sofia.Client, report, F2.CertBody("certified", defects, "Brake chamber replaced", wo == Guid.Empty ? null : wo), "certify");
        Assert.Equal(1L, await F2.AuditAboutAsync(fx, n.D.Org, PackNoticeAcknowledged, report));
        Assert.Equal(0L, await OpenNoticesAsync(fx, n.D.Org, CertPendingNotice, sofia.Id));
        var afterCert = await EscalationsAsync(fx, n.D.Org);
        await F2.MoveAsync(fx, n.D.W, At(3, 2, 23, 30));
        await RunEscalationAsync(n.D.Org);
        Assert.Equal(afterCert, await EscalationsAsync(fx, n.D.Org));
    }

    [Theory] // FLT-59-AC3 (red: today only a wait below 1 is refused, no upper bound, other message): waits 0, 4 and 10081 are refused 422 naming waitMinutes with "wait must be 5 to 10080 minutes"; nothing stored
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(10081)]
    public async Task FLT59_AC3_GivenWaitOutOfRange_WhenRuleSaved_ThenRefused(int wait)
    {
        var n = await NoticeWorldAsync("a3" + wait);
        var role = await TemplateRoleIdAsync(fx, n.D.Org, F2.FleetManagerTemplate);
        var before = await fx.CountAsync(n.D.Org, "SELECT count(*) FROM app.escalation_rule");
        var errors = await ErrorsAsync(await EscalationRuleAsync(n.D.Dana, DefectNotice, wait, "role", role, 1), $"wait {wait}");
        Assert.True(errors.TryGetValue("waitMinutes", out var m) && string.Join(" ", m).Contains(WaitRangeText, StringComparison.OrdinalIgnoreCase), "names waitMinutes with the range: " + string.Join(", ", errors.Keys));
        Assert.Equal(before, await fx.CountAsync(n.D.Org, "SELECT count(*) FROM app.escalation_rule"));
    }

    [Fact] // FLT-59-AC3 (red): with no rule set, 4 hours after the defect nothing escalates and the pending notice says "no escalation time set"
    public async Task FLT59_AC3_GivenNoRule_WhenTimePasses_ThenNoEscalationAndTextSaysSo()
    {
        var n = await NoticeWorldAsync("a3n");
        var sofia = await F2.SofiaAsync(fx, n.D.W); // Run 13 R5 test set-up fix (H20, disclosed): the certifier holds the role when the report is signed
        _ = F2.IdOf(await F2.DefectReportAsync(n.D.Jamal, n.D.T114, F2.BrakeLeak));
        await F2.MoveAsync(fx, n.D.W, At(3, 2, 22, 15));
        var before = await EscalationsAsync(fx, n.D.Org);
        await RunEscalationAsync(n.D.Org);
        Assert.Equal(before, await EscalationsAsync(fx, n.D.Org));
        Assert.Contains(NoEscalationText, await NoticeTextAsync(fx, n.D.Org, CertPendingNotice, sofia.Id), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FLT-59-AC4 (red: the catalog stores shop_lead; the entry and contract 5 say shop_lead,fleet_manager): the catalog row of fleet_dvir_defect stores audience shop_lead,fleet_manager and its template key; fleet_inspection_due stores fleet_manager
    public async Task FLT59_AC4_GivenShippedManifest_WhenLoaded_ThenCatalogStoresAudience()
    {
        _ = await F2.DvirWorldAsync(fx, "r5-59a4");
        var defect = await CatalogAudienceAsync(fx, DefectNotice);
        Assert.NotNull(defect);
        Assert.Contains("fleet_manager", defect!.Split('|')[0], StringComparison.Ordinal);
        Assert.Contains("shop_lead", defect.Split('|')[0], StringComparison.Ordinal);
        Assert.Equal("fleet_manager|" + InspectionDueNotice, await CatalogAudienceAsync(fx, InspectionDueNotice));
    }

    [Fact] // FLT-59-AC4 (red: an unknown role template code loads today): a Fleet-shaped copy whose notification type names audience "no_such_role" is refused at load naming the type
    public async Task FLT59_AC4_GivenUnknownAudienceRole_WhenLoaded_ThenRefusedNamingType()
    {
        var code = NewCode();
        var outcome = await CopyAsync(code, "1.0.1", ["notification_types", "role_templates"], r =>
        {
            foreach (var t in Items(r, "notification_types")) t["audience_role"] = "no_such_role";
        });
        Assert.True(outcome.Outcome != PackFileOutcome.Loaded, "an unknown audience role is refused: " + Wrenchwell.Tests.Integration.Run12.R12Pack.Show(outcome));
        Assert.Contains(DefectNotice, Wrenchwell.Tests.Integration.Run12.R12Pack.Show(outcome), StringComparison.Ordinal);
    }

    [Fact] // FLT-59-AC4 (red: no holder means nothing is sent today): with no shop lead or fleet manager at Depot North the defect notice falls to the site's Administrators and records.packnotice.sent records fallback
    public async Task FLT59_AC4_GivenNoHolder_WhenDefect_ThenFallsToAdministrators()
    {
        var d = await F2.DvirWorldAsync(fx, "r5-59a4f");
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 12));
        var report = F2.IdOf(await F2.DefectReportAsync(d.Jamal, d.T114, F2.BrakeLeak));
        Assert.True(await F2.NoticesAsync(fx, d.Org, DefectNotice, d.W.X.AdminAId) >= 1, "the administrator gets the fallback notice");
        Assert.Contains("fallback", await F2.PayloadAsync(fx, d.Org, PackNoticeSent, report), StringComparison.Ordinal);
    }

    [Fact] // FLT-59-AC5 (guard): the Depot North defect notifies only the Depot North holder; the Depot South fleet manager and Bravo's fleet manager get none; NC2 a Depot South defect notifies the Depot South holder
    public async Task FLT59_AC5_GivenHoldersAtTwoSitesAndBravo_WhenDefect_ThenOnlyInSiteHolder()
    {
        var n = await NoticeWorldAsync("a5", alsoSouth: true);
        var southManager = await F2.TemplatePersonAsync(fx, n.D.W, "Yard2Mgr", F2.FleetManagerTemplate, n.D.South, "assets.view", "pack_records.view", "reports.view");
        var b = await F2.BravoFleetAsync(fx, n.D.W, "59a5");
        _ = F2.IdOf(await F2.DefectReportAsync(n.D.Jamal, n.D.T114, F2.BrakeLeak));
        Assert.Equal(0L, await F2.NoticesAsync(fx, n.D.Org, DefectNotice, southManager.Id));
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.notification"));
        var t2 = await F2.TruckAsync(fx, n.D.W, "T-214", n.D.South, company: "AF-214");
        var southDriver = await F2.BadgeDriverAsync(fx, n.D.W.X, n.D.Dana, "Kira", n.D.South, "6284");
        _ = await F2.DefectReportAsync(southDriver, t2, F2.TireBulge);
        Assert.Equal(1L, await F2.NoticesAsync(fx, n.D.Org, F2.DefectNotice, southManager.Id)); // NC2 (red until the fleet_manager audience lands)
    }

    [Fact] // FLT-59-AC6 (guard): the signing replayed with the same X-Client-Operation-Id returns the first report and exactly one notice per recipient
    public async Task FLT59_AC6_GivenReplay_WhenSameOperation_ThenOneNoticePerRecipient()
    {
        var n = await NoticeWorldAsync("a6");
        var op = Guid.NewGuid().ToString();
        var body = F2.DvirBody(n.D.T114, Now, [F2.BrakeLeak], n.D.Jamal.Pin);
        var first = await F2.PostedAsync(n.D.Jamal.Client, body, "first", op);
        var again = await R9Calc.OkAsync(await F2.PostAsync(n.D.Jamal.Client, body, op), "replay");
        Assert.Equal(F2.IdOf(first), F2.IdOf(again));
        Assert.Equal(1L, await F2.NoticesAsync(fx, n.D.Org, DefectNotice, n.Dana.Id));
        Assert.True(await F2.AuditAboutAsync(fx, n.D.Org, PackNoticeSent, F2.IdOf(first)) == 1, "one records.packnotice.sent row");
    }

    [Fact] // FLT-59-AC6 (failing writer; red if the notice is written outside the signing transaction): with app.notification inserts refused, the DVIR signing fails and no DVIR row exists
    public async Task FLT59_AC6_GivenNoticeInsertFails_WhenSigned_ThenRolledBack()
    {
        var n = await NoticeWorldAsync("a6f");
        var res = await F2.WithInsertRefusedAsync(fx, "notification", n.D.Org, () => F2.PostAsync(n.D.Jamal.Client, F2.DvirBody(n.D.T114, Now, [F2.BrakeLeak], n.D.Jamal.Pin)));
        Assert.False(res.IsSuccessStatusCode, "the signing without its notice fails: " + (int)res.StatusCode);
        Assert.Equal(0L, await F2.DvirCountAsync(fx, n.D.Org, n.D.T114));
    }

    [Fact] // FLT-59-AC7 (red: no fleet_inspection_due type): the periodic PM of TRK-101 due 30 September with reminder 30 days: the reminder job on 31 August notifies the Fleet manager once with "valid through" and no word "compliant"; a second run the same day sends nothing
    public async Task FLT59_AC7_GivenPeriodicPmDue_WhenReminderRuns_ThenFleetManagerOnce()
    {
        var pi = await F3.InspectionWorldAsync(fx, "r5-59a7", At(2, 1, 8));
        var manager = await F2.FleetManagerAsync(fx, pi.W, "LuisM");
        await F3.SweepAsync(pi.Org, At(2, 1, 9));
        var pm = await F3.PeriodicPmAsync(fx, pi.Org);
        var inst = await F3.InstanceOkAsync(fx, pi.Org, pm, pi.Trk101);
        await F3.InstanceDueAsync(fx, inst.Id, Date(9, 30));
        await F3.RemindAsync(pi.Org, At(8, 31, 7));
        Assert.Equal(1L, await F2.NoticesAsync(fx, pi.Org, InspectionDueNotice, manager.Id));
        var text = await NoticeTextAsync(fx, pi.Org, InspectionDueNotice, manager.Id);
        Assert.Contains("valid through", text, StringComparison.OrdinalIgnoreCase);
        F4.NoClaim(text, "fleet_inspection_due text");
        await F3.RemindAsync(pi.Org, At(8, 31, 9));
        Assert.Equal(1L, await F2.NoticesAsync(fx, pi.Org, InspectionDueNotice, manager.Id));
    }

    [Fact] // FLT-59 design (red: the shipped notice types lack the four new codes): the Fleet manifest carries the six notice types of the entry (F1220 names) each with an audience role
    public void FLT59_Design_GivenShippedManifest_WhenRead_ThenSixNoticeTypes()
    {
        var codes = ShippedNoticeCodes();
        foreach (var c in SixNotices) Assert.Contains(c, codes);
        foreach (var c in SixNotices) Assert.False(string.IsNullOrEmpty((string?)ShippedNotice(c)?["audience_role"]), $"{c} names its audience role");
    }

    [Fact] // FLT-59 negative (guard): an unauthenticated escalation rule save answers 401 and a person without notifications.administer answers 403
    public async Task FLT59_GivenNoRight_WhenRuleSaved_Then401Or403()
    {
        var n = await NoticeWorldAsync("neg");
        var anon = new ApiClient(Host(fx));
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync(EscalationRules, new { typeCode = DefectNotice })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await EscalationRuleAsync(n.Dana.Client, DefectNotice, 60, "role", Guid.CreateVersion7(), 1)).StatusCode);
    }
}
