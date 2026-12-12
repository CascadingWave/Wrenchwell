using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R4 (QA17, red first): SAF-57 the truck pre-use checklist and SAF-58 "out of service stays out" (Functional Spec Safety R4 sections
/// 3, 4, 5; Addendum S19; fork F528). Contract: R12EquipSupport.cs E1 to E3. The truck T-014 is an asset of the shipped class
/// powered_industrial_truck at Plant 1 (America/Chicago); its daily pre-use PM uses the shipped starter template ww_safety.truck_preuse_starter
/// (three items, on_fail out_of_service). Luc Arceneaux holds the baseline Operator and Driver role at Plant 1. Isolation (SAF-57-AC3,
/// SAF-58-AC3) is in Run12SafetyR4IsolationTests. Red today: no handler for asset_classes / checklist_templates / pm_definitions, no out of
/// service from a check, no refusal of a pass, no reason in the scan.
/// </summary>
public sealed class R4PreUseTests(TestDatabase fx)
{
    private static readonly DateOnly Mar8 = D(2027, 3, 8);
    private static readonly DateOnly Mar9 = D(2027, 3, 9);
    private static readonly DateOnly Mar10 = D(2027, 3, 10);
    private static readonly DateOnly Mar11 = D(2027, 3, 11);

    private sealed record Truck(Eq E, Guid Asset, R2Pack.Person Luc, Guid Template, Guid Pm);

    /// <summary>The world on <paramref name="day"/> 05:00 Chicago, every day working, T-014 with its daily pre-use PM (kept running while out of service when asked).</summary>
    private async Task<Truck> TruckAsync(string key, DateOnly day, bool keepRunning = false)
    {
        var e = await WorldAsync(fx, key, Chi(day.Year, day.Month, day.Day, 5));
        await R5Ins.AllDaysWorkingAsync(e.X.AdminA, e.Site);
        var truck = await AssetAsync(fx, e, e.Truck, "Truck T-014", "T014");
        var luc = await OperatorAsync(fx, e, "Luc");
        var template = await TemplateAsync(fx, e.Org, TruckStarter);
        var input = await PmInputAsync(fx, e, "Truck pre-use", R5Ins.KindPreuse, template, [truck], day);
        if (keepRunning) input["keepRunningWhenOutOfService"] = true;
        return new Truck(e, truck, luc, template, await ActivePmAsync(e, input));
    }

    private static async Task<JsonObject> SubmitOkAsync(ApiClient c, Guid cycle, Dictionary<string, object?> body, string what, string? op = null) =>
        await R9Calc.OkAsync(await SubmitAsync(c, cycle, body, op), what);

    /// <summary>T-014 out of service through a failed "Overheating" check by Luc on 2027-03-08 06:10 Chicago (12:10Z).</summary>
    private async Task<JsonObject> FailedOverheatingAsync(Truck t)
    {
        Now = Chi(2027, 3, 8, 6, 10);
        var cycle = await CycleAsync(fx, t.E, t.Pm, Mar8);
        return await SubmitOkAsync(t.Luc.Client, cycle, await PreuseBodyAsync(t.Luc.Client, cycle, "Overheating"), "Luc fails Overheating");
    }

    // ============================================================================ SAF-57

    [Fact] // SAF-57-AC1: a failed item -> one defect order, T-014 out of service "Failed pre-use: Overheating", actor Luc, stamped 2027-03-08 06:10 Chicago
    public async Task SAF57_AC1_GivenFailedItem_WhenSubmitted_ThenDefectOrderAndOutOfServiceWithReason()
    {
        var t = await TruckAsync("57ac1", Mar8);
        var view = await FailedOverheatingAsync(t);

        var defect = R9Calc.G(view, "defectWorkOrderId");
        Assert.True(defect is not null, $"one defect work order: {view.ToJsonString()}");
        Assert.Single(await R3Pm.OrdersOnAssetAsync(fx, t.E.Org, t.Asset));
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, t.E.Org, t.Asset));
        Assert.Equal([$"preuse|{defect}|Failed pre-use: Overheating|{t.Luc.Id}"], await OosEventsAsync(fx, t.E.Org, t.Asset));
        var submitted = DateTimeOffset.Parse((string)view["submittedAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(Math.Abs((submitted - Chi(2027, 3, 8, 6, 10)).TotalMinutes) < 1, $"stamped 2027-03-08 06:10 Chicago: {submitted:o}");
    }

    [Fact] // SAF-57-AC2: all passed -> no order, no status event; a second, different check for the use day 409 with the entry text; a 2027-03-08 check sent 2027-03-10 refused with the existing text
    public async Task SAF57_AC2_GivenAllPassed_WhenSubmitted_ThenNothingChangesAndDayRulesHold()
    {
        var t = await TruckAsync("57ac2", Mar8);
        var cycle8 = await CycleAsync(fx, t.E, t.Pm, Mar8);
        Now = Chi(2027, 3, 9, 6, 0);
        var cycle9 = await CycleAsync(fx, t.E, t.Pm, Mar9);
        var view = await SubmitOkAsync(t.Luc.Client, cycle9, await PreuseBodyAsync(t.Luc.Client, cycle9), "Luc passes every item");
        Assert.Null(R9Calc.G(view, "defectWorkOrderId"));
        Assert.Empty(await R3Pm.OrdersOnAssetAsync(fx, t.E.Org, t.Asset));
        Assert.Empty(await StatusEventsAsync(fx, t.E.Org, t.Asset));

        await R9Calc.RefusedAsync(await SubmitAsync(t.Luc.Client, cycle9, await PreuseBodyAsync(t.Luc.Client, cycle9, "Other defect")), 409, null, UseDayText, "second check of the use day");
        Now = Chi(2027, 3, 10, 7, 0);
        await R9Calc.RefusedAsync(await SubmitAsync(t.Luc.Client, cycle8, await PreuseBodyAsync(t.Luc.Client, cycle8)), 409, null, OtherDayText, "the 2027-03-08 check sent on 2027-03-10");
    }

    [Fact] // SAF-57-AC4: one assets.outofservice.set_by_check with source preuse; under a failing audit writer nothing exists (no check, no order, no status change)
    public async Task SAF57_AC4_GivenFailedSubmission_WhenAuditFails_ThenEverythingRolledBack()
    {
        var t = await TruckAsync("57ac4", Mar8);
        await FailedOverheatingAsync(t);
        Assert.Equal(1L, await AuditNamingAsync(fx, t.E.Org, OosByCheck, t.Asset));
        var payload = await R9Calc.AuditPayloadsAsync(fx, t.E.Org, OosByCheck, t.Asset);
        Assert.Contains("preuse", Assert.Single(payload), StringComparison.Ordinal);

        var u = await TruckAsync("57ac4b", Mar8);
        Now = Chi(2027, 3, 8, 6, 10);
        var cycle = await CycleAsync(fx, u.E, u.Pm, Mar8);
        var body = await PreuseBodyAsync(u.Luc.Client, cycle, "Overheating");
        var res = await R9Calc.WithAuditRefusedAsync(fx, u.E.Org, OosByCheck, () => SubmitAsync(u.Luc.Client, cycle, body));
        Assert.False(res.IsSuccessStatusCode, $"the submission fails with the audit writer: {(int)res.StatusCode}");
        Assert.Empty(await R5Ins.PreuseRowsAsync(fx, u.E.Org, u.Pm));
        Assert.Empty(await R3Pm.OrdersOnAssetAsync(fx, u.E.Org, u.Asset));
        Assert.Empty(await StatusEventsAsync(fx, u.E.Org, u.Asset));
        Assert.Equal("in_service", await AssetStatusAsync(fx, u.E.Org, u.Asset));
    }

    [Fact] // SAF-57-AC5: Luc's request twice with one X-Client-Operation-Id -> the same check (200), one episode; a second operator's failing check (the per-shift PM of the same day) -> its own defect order linked to the open episode, no second episode
    public async Task SAF57_AC5_GivenReplayAndSecondOperator_WhenSubmitted_ThenOneEpisodeTwoOrders()
    {
        var t = await TruckAsync("57ac5", Mar8, keepRunning: true);
        var shift = await PmInputAsync(fx, t.E, "Truck pre-use per shift", R5Ins.KindPreuse, t.Template, [t.Asset], Mar8);
        shift["keepRunningWhenOutOfService"] = true;
        var shiftPm = await ActivePmAsync(t.E, shift);
        var rosalie = await OperatorAsync(fx, t.E, "Rosalie");
        Now = Chi(2027, 3, 8, 6, 10);
        var cycle = await CycleAsync(fx, t.E, t.Pm, Mar8);
        var shiftCycle = await CycleAsync(fx, t.E, shiftPm, Mar8);
        Now = Chi(2027, 3, 8, 6, 10);
        const string op = "0192f0bb-5700-7000-8000-000000000001";
        var body = await PreuseBodyAsync(t.Luc.Client, cycle, "Overheating");
        var first = await SubmitOkAsync(t.Luc.Client, cycle, body, "Luc's request", op);
        var retry = await SubmitOkAsync(t.Luc.Client, cycle, body, "Luc's retry", op);
        Assert.Equal((string?)first["submissionId"], (string?)retry["submissionId"]);

        var other = await SubmitOkAsync(rosalie.Client, shiftCycle, await PreuseBodyAsync(rosalie.Client, shiftCycle, "Other defect"), "Rosalie's failing check");
        var mine = R9Calc.G(first, "defectWorkOrderId");
        var hers = R9Calc.G(other, "defectWorkOrderId");
        Assert.True(mine is not null && hers is not null && mine != hers, "each failing check has its own defect order");
        var episodes = await OosEventsAsync(fx, t.E.Org, t.Asset);
        Assert.True(episodes.Count == 1, $"one out-of-service episode: {string.Join(" || ", episodes)}");
        Assert.Equal(1L, await AuditNamingAsync(fx, t.E.Org, OosByCheck, t.Asset));
    }

    [Fact] // SAF-57-AC6: the shipped starter lists exactly three items (two named topics and "Other defect") marked starter; a round-the-clock site (the per-shift PM enabled) gives two checks that use day, one per PM
    public async Task SAF57_AC6_GivenShippedStarterAndPerShiftPm_WhenUsed_ThenThreeItemsAndTwoChecks()
    {
        var t = await TruckAsync("57ac6", Mar8);
        var template = await R9Calc.OkAsync(await t.E.X.AdminA.GetAsync($"/api/v1/checklists/templates/{t.Template}"), "GET the starter template");
        var text = template.ToJsonString();
        Assert.Contains(Starter, text, StringComparison.Ordinal);
        foreach (var label in new[] { "Exhaust: sparks or flame", "Overheating", "Other defect" })
            Assert.Contains(label, text, StringComparison.Ordinal);
        Assert.Equal(3, (await R5Ins.PreuseCheckOkAsync(t.Luc.Client, await CycleAsync(fx, t.E, t.Pm, Mar8)))["steps"]!.AsArray().Count);

        Assert.Equal("inspection_preuse", Str(Shipped("pm_definitions", PerShift), "kind"));
        var shiftPm = await ActivePmAsync(t.E, await PmInputAsync(fx, t.E, "Truck pre-use per shift", R5Ins.KindPreuse, t.Template, [t.Asset], Mar8));
        Now = Chi(2027, 3, 8, 6, 0);
        var day = await CycleAsync(fx, t.E, t.Pm, Mar8);
        await SubmitOkAsync(t.Luc.Client, day, await PreuseBodyAsync(t.Luc.Client, day), "06:00 shift check");
        Now = Chi(2027, 3, 8, 18, 0);
        var night = await CycleAsync(fx, t.E, shiftPm, Mar8);
        await SubmitOkAsync(t.Luc.Client, night, await PreuseBodyAsync(t.Luc.Client, night), "18:00 shift check");
        Assert.Single(await R5Ins.PreuseRowsAsync(fx, t.E.Org, t.Pm));
        Assert.Single(await R5Ins.PreuseRowsAsync(fx, t.E.Org, shiftPm));
    }

    private static string? Str(System.Text.Json.JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;

    // ============================================================================ SAF-58

    [Fact] // SAF-58-AC1: the scan shows "OUT OF SERVICE: Failed pre-use: Overheating" (reason and since); a pass on 2027-03-09 06:05 is 409 asset_out_of_service with the reason; no check row, no audit row
    public async Task SAF58_AC1_GivenOutOfServiceTruck_WhenScannedAndPassSubmitted_ThenBannerAndRefusal()
    {
        var t = await TruckAsync("58ac1", Mar8, keepRunning: true);
        await FailedOverheatingAsync(t);
        Now = Chi(2027, 3, 9, 6, 5);
        var scan = await R9Calc.OkAsync(await ScanAsync(t.Luc.Client, t.E.X.AdminA, t.Asset), "Luc scans T-014");
        Assert.Equal("out_of_service", (string?)scan["status"]);
        Assert.Equal("Failed pre-use: Overheating", (string?)scan["outOfServiceReason"]);
        Assert.True(scan["outOfServiceSince"] is not null, "the scan names since when");

        var cycle = await CycleAsync(fx, t.E, t.Pm, Mar9);
        Now = Chi(2027, 3, 9, 6, 5);
        var seq = await R12Rec.SeqAsync(fx, t.E.Org);
        await R9Calc.RefusedAsync(await SubmitAsync(t.Luc.Client, cycle, await PreuseBodyAsync(t.Luc.Client, cycle)), 409, AssetOos, "OUT OF SERVICE: Failed pre-use: Overheating", "a pass on the out-of-service truck");
        Assert.Single(await R5Ins.PreuseRowsAsync(fx, t.E.Org, t.Pm)); // only the failed check of 2027-03-08
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, t.E.Org, seq));
    }

    [Fact] // SAF-58-AC2: a failed check on the out-of-service truck is accepted (its defect order, no new episode); a pass from the same keep-running PM is still refused
    public async Task SAF58_AC2_GivenOutOfServiceTruck_WhenFailedThenPass_ThenRecordedThenRefused()
    {
        var t = await TruckAsync("58ac2", Mar8, keepRunning: true);
        await FailedOverheatingAsync(t);
        Now = Chi(2027, 3, 9, 6, 10);
        var cycle9 = await CycleAsync(fx, t.E, t.Pm, Mar9);
        Now = Chi(2027, 3, 9, 6, 10);
        var view = await SubmitOkAsync(t.Luc.Client, cycle9, await PreuseBodyAsync(t.Luc.Client, cycle9, "Other defect"), "Other defect failed on the out-of-service truck");
        Assert.True(R9Calc.G(view, "defectWorkOrderId") is not null, "its own defect order");
        Assert.Equal(2, (await R3Pm.OrdersOnAssetAsync(fx, t.E.Org, t.Asset)).Length);
        Assert.Single(await OosEventsAsync(fx, t.E.Org, t.Asset));

        Now = Chi(2027, 3, 10, 6, 10);
        var cycle10 = await CycleAsync(fx, t.E, t.Pm, Mar10);
        Now = Chi(2027, 3, 10, 6, 10);
        await R9Calc.RefusedAsync(await SubmitAsync(t.Luc.Client, cycle10, await PreuseBodyAsync(t.Luc.Client, cycle10)), 409, AssetOos, null, "a pass from the keep-running PM");
    }

    [Fact] // SAF-58-AC4: after the return to service on 2027-03-10 (D2a, low-risk truck) a pass on 2027-03-11 is accepted, no banner, and the return is the only event that cleared the status
    public async Task SAF58_AC4_GivenReturnedToService_WhenPassNextDay_ThenAcceptedAndNoBanner()
    {
        var t = await TruckAsync("58ac4", Mar8, keepRunning: true);
        var failed = await FailedOverheatingAsync(t);
        var defect = R9Calc.G(failed, "defectWorkOrderId")!.Value;
        Now = Chi(2027, 3, 10, 9, 0);
        await R9Calc.OkAsync(await ReturnAsync(t.E.X.AdminA, defect, t.Asset), "return to service signed 2027-03-10");
        Now = Chi(2027, 3, 11, 6, 10);
        var cycle = await CycleAsync(fx, t.E, t.Pm, Mar11);
        Now = Chi(2027, 3, 11, 6, 10);
        await SubmitOkAsync(t.Luc.Client, cycle, await PreuseBodyAsync(t.Luc.Client, cycle), "a pass after the return");
        var scan = await R9Calc.OkAsync(await ScanAsync(t.Luc.Client, t.E.X.AdminA, t.Asset), "scan after the return");
        Assert.Equal("in_service", (string?)scan["status"]);
        Assert.Null((string?)scan["outOfServiceReason"]);
        var events = await StatusEventsAsync(fx, t.E.Org, t.Asset);
        Assert.Equal(["out_of_service", "in_service"], events.Select(r => r.Split('|')[0]).ToArray());
    }

    [Fact] // SAF-58-AC5: a return and a pass in the same second -> the pass sees the open episode (409) or the cleared state (200), never a pass against an open episode; one outcome stored
    public async Task SAF58_AC5_GivenReturnAndPassTogether_WhenRun_ThenOneOutcome()
    {
        var t = await TruckAsync("58ac5", Mar8, keepRunning: true);
        var failed = await FailedOverheatingAsync(t);
        var defect = R9Calc.G(failed, "defectWorkOrderId")!.Value;
        Now = Chi(2027, 3, 10, 6, 10);
        var cycle = await CycleAsync(fx, t.E, t.Pm, Mar10);
        Now = Chi(2027, 3, 10, 6, 10);
        var body = await PreuseBodyAsync(t.Luc.Client, cycle);
        var both = await Task.WhenAll(ReturnAsync(t.E.X.AdminA, defect, t.Asset), SubmitAsync(t.Luc.Client, cycle, body));
        var (back, pass) = (both[0], both[1]);
        Assert.True(back.IsSuccessStatusCode, $"the return succeeds: {(int)back.StatusCode} {await back.Content.ReadAsStringAsync()}");
        Assert.True(pass.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"the pass is 200 or 409: {(int)pass.StatusCode} {await pass.Content.ReadAsStringAsync()}");
        var passes = (await R5Ins.PreuseRowsAsync(fx, t.E.Org, t.Pm)).Count(r => R5Ins.B(r, "all_pass"));
        Assert.Equal(pass.StatusCode == HttpStatusCode.OK ? 1 : 0, passes);
        if (pass.StatusCode == HttpStatusCode.OK)
        {
            var clearedAt = await fx.AsAppAsync(t.E.Org, c => Sql.ScalarAsync<DateTime>(c,
                "SELECT max(created_at) FROM app.asset_status_event WHERE asset_id = @a AND to_status = 'in_service'", ("a", t.Asset)));
            var passedAt = await fx.AsAppAsync(t.E.Org, c => Sql.ScalarAsync<DateTime>(c,
                "SELECT max(created_at) FROM app.inspection_preuse_check WHERE pm_schedule_id = @p AND all_pass", ("p", t.Pm)));
            Assert.True(passedAt >= clearedAt, $"the pass ({passedAt:o}) was stored after the clearing ({clearedAt:o})");
        }
    }
}
