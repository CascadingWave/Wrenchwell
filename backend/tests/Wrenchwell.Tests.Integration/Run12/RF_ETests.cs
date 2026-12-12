using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster E (QA21, red first; head 4f510c1e): work\fixitems_r4.txt items 1 to 6 (the R4 interim review). Each item has a
/// red-first test, a sibling-path test and a cross-organization test. Synthetic data only; fixed calendar dates through R9Clk (Plant 1 =
/// x.South, America/Chicago); the shipped Safety equipment content (R12EquipSupport world). QA contract (each lives here once; the Developer
/// honours it or raises it):
/// RE1 (item 1, MEDIUM, Tier 1 candidate, SAF-60 / S38). An asset idle (standby, idle_since 2026-09-01: 8 months) that is then put out of
///     service, and returned to service by ANY path - the manual POST /assets/{id}/status {in_service} (an episode without an order) or the
///     work-order paths (the detail's POST /work-orders/{id}/return-to-service, and the verify-and-close V2) - runs the idle tiers of the shipped
///     rule set assets.idle_inspection for the months idle counted from the ORIGINAL idle_since (8 months: frequent AND periodic): refused 409
///     return_to_service_inspection_required naming the missing tiers, one assets.returntoservice.refused row, the asset stays out of service;
///     once sealed passed frequent and periodic inspections performed on or after idle_since exist, the same return passes (gate_passed). An
///     asset never idle returns out of an order-less out_of_service as before (no inspection asked). Another organization gets 404.
/// RE2 (item 2, MEDIUM). A move between the two idle statuses (standby to mothballed, mothballed to standby) without an idle date KEEPS the
///     stored idle_since (7 months idle stays 7 months: the event, the asset detail idleSince/idleDays and return-readiness idleSince and
///     requiredTiers agree); a person may enter an EARLIER explicit date (stored as entered); a LATER explicit date than the stored one is
///     REFUSED 422 <c>idle_since_after_current</c> (QA code, option chosen: refuse) and nothing is written (no status event, no
///     assets.status.idle_recorded, status unchanged). A move from in service still defaults to the site-local today.
/// RE3 (item 3, LOW). Completing the truck operator refresher review task whose record names no truck (the optional asset field left out), or
///     a truck that is not there (set-up SQL points the field at an id with no asset row), is REFUSED 422 <c>training_scope_missing</c> (QA
///     code, option chosen: refuse, not skip) and writes no qualification (no unscoped training record); the task stays open. With the truck
///     present the completion writes the class-scoped training record (as SAF-36-AC4). Another organization completing it gets 404.
/// RE4 (item 4, LOW). (a) The pack step flag <c>skippable</c> is honoured on a materialized template: recording "skipped" (with a reason) on a
///     step of the shipped crane return confirmation (skippable false) is refused 422 <c>step_not_skippable</c> (QA code) and the step stays
///     pending; a step of a licensee template (no pack flag) is still skipped with a reason. (b) A half-created template (the pack template's
///     name exists with only an empty draft, no published version: the state a crash between create and publish leaves) is COMPLETED at the
///     next switch-on: still one template of that name, one published version carrying the pack's steps, the inspection tier set.
/// RE5 (item 5, LOW). No orphan warning row on a failed check-out: a check-out of a holder without a current truck operator record that is
///     refused after the warning was computed (a reason over 1000 characters; the losing side of two simultaneous check-outs of one truck)
///     leaves no warning row (assets.custody.operator_warned / identity.qualificationwarning.shown) carrying its reason and no custody record;
///     the saved check-out has exactly one. Expected GREEN today (the warning row with a reason is written by the request's audit writer in
///     the request transaction, rolled back with it): these are guards pinning the behaviour for the move.
/// RE6 (item 6, LOW). (a) Renaming the materialized pack class "Overhead crane" (PUT /asset-classes/{id}) does not drop the R4 idle gate: an
///     idle crane of the renamed class is still refused without its frequent inspection, and readiness still names the tier; a NEW licensee
///     class later named "Overhead crane" carries no pack gate (the gate follows the pack item, not the name). (b) A qualification edit of an
///     UNCAPPED type (designated person) leaving the evaluatedOn key out keeps the stored evaluation date (R4b covered the capped type only;
///     expected GREEN today through KeepAbsentEvaluation: a guard). PM generator memoization (item 6 middle part): no behavioural test (a
///     refactor with no observable change; reviewed reason).
/// </summary>
public sealed class RF_ETests(TestDatabase fx)
{
    private const string IdleSinceAfterCurrent = "idle_since_after_current";
    private const string TrainingScopeMissing = "training_scope_missing";
    private const string StepNotSkippable = "step_not_skippable";
    private const string QualUpdated = "qualification.updated";
    private static readonly string[] Confirmations = ["Guards reinstalled", "Safety devices reactivated", "Maintenance equipment removed"];

    // ================================================================================= shared set-up

    private static Task<HttpResponseMessage> RawStatusAsync(ApiClient c, Guid asset, Dictionary<string, object?> body, int rowVersion)
    {
        body["rowVersion"] = rowVersion;
        return c.PostAsync($"{AssetsApi}/{asset}/status", body);
    }

    /// <summary>A person's manual out of service (an episode without an order) with the breakdown reason.</summary>
    private async Task<HttpResponseMessage> ManualOutAsync(Eq e, Guid asset) =>
        await R5.StatusAsync(e.X.AdminA, asset, new Dictionary<string, object?> { ["status"] = "out_of_service", ["reasonValueId"] = await R5aQa.ReasonAsync(fx, e.Org) });

    private static Task<HttpResponseMessage> MothballAsync(ApiClient c, Guid asset, string? idleSince = null) => StatusAsync(c, asset, "mothballed", idleSince, mothball: 90);

    /// <summary>
    /// A sealed passed inspection of the shipped <paramref name="tier"/> template on <paramref name="asset"/> performed on <paramref name="performed"/>
    /// (R12Eq.TierInspectionAsync with the PM kept running while the asset is out of service, so its instance is not suspended).
    /// </summary>
    private async Task TierAsync(Eq e, Guid asset, string tier, DateOnly performed)
    {
        var at = Chi(performed.Year, performed.Month, performed.Day, 10);
        if (at > Now) Now = at;
        var today = Wrenchwell.Packs.Contracts.LayoutVersionResolver.LocalDate(Now, "America/Chicago");
        var anchor = performed < today ? today : performed;
        var input = await PmInputAsync(fx, e, "Crane " + tier, "inspection_periodic", await TierTemplateAsync(fx, e.Org, tier), [asset], anchor, "months");
        input["keepRunningWhenOutOfService"] = true;
        var pm = await ActivePmAsync(e, input);
        await R4Pm.SweepAsync(e.Org, Chi(anchor.Year, anchor.Month, anchor.Day, 5));
        var instances = await R5Ins.InstancesOfPmAsync(fx, e.Org, pm);
        Assert.True(instances.Length >= 1, $"set-up: the {tier} inspection PM has an instance on {Day(anchor)}");
        await PassAndSealAsync(e, R5Ins.Gid(instances[0], "id"), performed);
    }

    private static void NamesBothTiers(string body, string what)
    {
        Assert.True(body.Contains("frequent", StringComparison.Ordinal) && body.Contains("periodic", StringComparison.Ordinal), $"{what}: the refusal names frequent and periodic: {body}");
    }

    // ================================================================================= RE1 (item 1): the idle tiers on every return to service

    /// <summary>A crane set to standby on 2027-05-03 08:00 with idle_since 2026-09-01 (8 months idle).</summary>
    private async Task<(Eq E, Guid Crane)> IdleCraneAsync(string key, bool safety = false)
    {
        var e = await WorldAsync(fx, "rfe1" + key, Chi(2027, 5, 3, 8));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-41", "CR41", safety: safety);
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "standby", "2026-09-01"), "set-up: standby since 2026-09-01");
        return (e, crane);
    }

    [Fact] // item 1 (red, Tier 1 candidate): standby since 2026-09-01, put out of service by hand 2027-05-03, returned by hand 2027-05-04 -> 409 return_to_service_inspection_required naming frequent and periodic, one refusal row, still out of service (today 200: the idle tiers are skipped); after sealed passed frequent and periodic inspections 2027-05-04 the return passes
    public async Task RE1_GivenIdleThenOutOfService_WhenReturnedByHand_ThenIdleTiersDemandedThenAllowed()
    {
        var (e, crane) = await IdleCraneAsync("man");
        Now = Chi(2027, 5, 3, 9);
        await R9Calc.OkAsync(await ManualOutAsync(e, crane), "set-up: out of service by hand (no order)");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, e.Org, crane));

        Now = Chi(2027, 5, 4, 9);
        var body = await R9Calc.RefusedAsync(await StatusAsync(e.X.AdminA, crane, "in_service"), 409, InspectionRequired, null, "return by hand after 8 months idle, no inspection");
        NamesBothTiers(body, "manual return");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, e.Org, crane));
        Assert.Equal(1L, await AuditNamingAsync(fx, e.Org, RtsRefused, crane));
        Assert.DoesNotContain(await StatusEventsAsync(fx, e.Org, crane), x => x.StartsWith("in_service|", StringComparison.Ordinal));

        await TierAsync(e, crane, "frequent", D(2027, 5, 4));
        await TierAsync(e, crane, "periodic", D(2027, 5, 4));
        Now = Chi(2027, 5, 5, 9);
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "in_service"), "return by hand with both tiers after idle_since");
        Assert.Equal("in_service", await AssetStatusAsync(fx, e.Org, crane));
        Assert.Equal(1L, await AuditNamingAsync(fx, e.Org, RtsPassed, crane));
    }

    private sealed record Wo(Eq E, Guid Crane, Guid Order, R2Pack.Person Repairer, R2Pack.Person Verifier);

    /// <summary>
    /// The idle crane (safety critical) with an order assigned to Rene (Technician, designated) and started; Rene takes the crane out of service
    /// on the order on 2027-05-03 09:00 and records the three return confirmations passed. Vera (Supervisor, designated) signs returns.
    /// </summary>
    private async Task<Wo> IdleOutOnOrderAsync(string key)
    {
        var (e, crane) = await IdleCraneAsync(key, safety: true);
        var rene = await BaselineAsync(fx, e, BaselineRoles.Technician, "Rene");
        var vera = await BaselineAsync(fx, e, BaselineRoles.Supervisor, "Vera");
        var designated = await QualTypeAsync(fx, e.Org, DesignatedPerson);
        await HoldsAsync(e.X.AdminA, rene.Id, designated, "2026-12-01", "2028-12-01");
        await HoldsAsync(e.X.AdminA, vera.Id, designated, "2026-12-01", "2028-12-01");
        var wo = await OrderAsync(fx, e, crane, "Hoist brake repair CR-41");
        var assign = await R12Proc.AssignAsync(e.X.AdminA, wo, rene.Id);
        if (assign.StatusCode == HttpStatusCode.Conflict) assign = await R12Proc.AssignAsync(e.X.AdminA, wo, rene.Id, ack: true, reason: "Repair by the crane crew");
        await R9Calc.OkAsync(assign, "set-up: assign Rene");
        await R6Q.StartAsync(e.X.AdminA, wo);
        Now = Chi(2027, 5, 3, 9);
        await R6aQa.OkOrCreatedAsync(await R6aQa.OutOfServiceAsync(rene.Client, wo, crane, await R5aQa.ReasonAsync(fx, e.Org)), "set-up: Rene takes the idle crane out of service on the order");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, e.Org, crane));
        foreach (var label in Confirmations)
            await R9Calc.OkAsync(await R6Q.RecordStepAsync(rene.Client, wo, await StepAsync(fx, e.Org, wo, label), "passed"), $"set-up: {label} passed");
        return new Wo(e, crane, wo, rene, vera);
    }

    [Fact] // item 1 (red, Tier 1 candidate): the idle crane out of service on an order, confirmations passed, both people designated; Vera's "Return to service" on the detail 2027-05-04 -> 409 return_to_service_inspection_required naming frequent and periodic, one refusal row, still out of service (today 200: RequiredTiers []); after both tiers the return passes
    public async Task RE1_GivenIdleThenOutOfServiceOnOrder_WhenReturnedFromTheDetail_ThenIdleTiersDemandedThenAllowed()
    {
        var w = await IdleOutOnOrderAsync("det");
        Now = Chi(2027, 5, 4, 9);
        var body = await R9Calc.RefusedAsync(await ReturnAsync(w.Verifier.Client, w.Order, w.Crane), 409, InspectionRequired, null, "detail return after 8 months idle, no inspection");
        NamesBothTiers(body, "detail return");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, w.E.Org, w.Crane));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.E.Org, RtsRefused, w.Crane));

        await TierAsync(w.E, w.Crane, "frequent", D(2027, 5, 4));
        await TierAsync(w.E, w.Crane, "periodic", D(2027, 5, 4));
        Now = Chi(2027, 5, 5, 9);
        await R6aQa.OkOrCreatedAsync(await ReturnAsync(w.Verifier.Client, w.Order, w.Crane), "detail return with both tiers");
        Assert.Equal("in_service", await AssetStatusAsync(fx, w.E.Org, w.Crane));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.E.Org, RtsPassed, w.Crane));
    }

    [Fact] // item 1 (red, Tier 1 candidate): the same order completed by Rene (separate verifier) and verified-and-closed by Vera 2027-05-04 -> 409 return_to_service_inspection_required, nothing returned (order completed, crane out of service), one refusal row (today 200, closed, in service); after both tiers the verify closes and returns it
    public async Task RE1_GivenIdleThenOutOfServiceOnOrder_WhenVerifiedAndClosed_ThenIdleTiersDemandedThenAllowed()
    {
        var w = await IdleOutOnOrderAsync("ver");
        Now = Chi(2027, 5, 4, 8);
        await R6aQa.OkOrCreatedAsync(await R6aQa.CompleteViaCloseoutAsync(w.Repairer.Client, w.Order, "found"), "set-up: Rene completes the order");
        Now = Chi(2027, 5, 4, 9);
        var body = await R9Calc.RefusedAsync(await R6aQa.VerifyAsync(w.Verifier.Client, w.Order), 409, InspectionRequired, null, "verify and close after 8 months idle, no inspection");
        NamesBothTiers(body, "verify and close");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, w.E.Org, w.Crane));
        Assert.Equal("completed", await fx.AsAppAsync(w.E.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order WHERE id = @w", ("w", w.Order))));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.E.Org, RtsRefused, w.Crane));

        await TierAsync(w.E, w.Crane, "frequent", D(2027, 5, 4));
        await TierAsync(w.E, w.Crane, "periodic", D(2027, 5, 4));
        Now = Chi(2027, 5, 5, 9);
        await R9Calc.OkAsync(await R6aQa.VerifyAsync(w.Verifier.Client, w.Order), "verify and close with both tiers");
        Assert.Equal("in_service", await AssetStatusAsync(fx, w.E.Org, w.Crane));
        Assert.Equal("closed", await fx.AsAppAsync(w.E.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order WHERE id = @w", ("w", w.Order))));
    }

    [Fact] // item 1 sibling (guard): a crane never idle, put out of service by hand and returned by hand the next day -> 200, in service, no inspection asked, no refusal row
    public async Task RE1_Sibling_GivenNeverIdle_WhenOutOfServiceAndReturned_ThenReturnedAsBefore()
    {
        var e = await WorldAsync(fx, "rfe1sib", Chi(2027, 5, 3, 8));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-42", "CR42");
        Now = Chi(2027, 5, 3, 9);
        await R9Calc.OkAsync(await ManualOutAsync(e, crane), "set-up: out of service by hand");
        Now = Chi(2027, 5, 4, 9);
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "in_service"), "return by hand of a crane never idle");
        Assert.Equal("in_service", await AssetStatusAsync(fx, e.Org, crane));
        Assert.Equal(0L, await AuditNamingAsync(fx, e.Org, RtsRefused, crane));
    }

    [Fact] // item 1 cross-org: Bravo's administrator returning Alpha's idle-then-out-of-service crane -> 404 unknown-asset body, Alpha's crane out of service, no gate row of either kind
    public async Task RE1_CrossOrg_GivenOtherOrganization_WhenReturns_ThenNotFoundAndNothingWritten()
    {
        var (e, crane) = await IdleCraneAsync("x");
        Now = Chi(2027, 5, 3, 9);
        await R9Calc.OkAsync(await ManualOutAsync(e, crane), "set-up: out of service by hand");
        Now = Chi(2027, 5, 4, 9);
        var bravo = await BravoAsync(fx, "rfe1x");
        var unknown = await UnknownAssetBodyAsync(bravo, id => $"{AssetsApi}/{id}");
        var res = await RawStatusAsync(bravo, crane, new Dictionary<string, object?> { ["status"] = "in_service" }, 3);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(unknown, await NotFoundAsync(await bravo.GetAsync($"{AssetsApi}/{crane}"), "Bravo reads Alpha's crane"));
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, e.Org, crane));
        Assert.Equal(0L, await AuditNamingAsync(fx, e.Org, RtsRefused, crane));
        Assert.Equal(0L, await AuditNamingAsync(fx, e.Org, RtsPassed, crane));
    }

    // ================================================================================= RE2 (item 2): a move between idle statuses keeps idle_since

    /// <summary>A crane idle since 2027-01-01 in <paramref name="first"/> (standby or mothballed), the world on 2027-08-02 09:00 (7 months).</summary>
    private async Task<(Eq E, Guid Crane)> SevenMonthsAsync(string key, string first)
    {
        var e = await WorldAsync(fx, "rfe2" + key, Chi(2027, 8, 2, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-51", "CR51");
        var res = first == "mothballed" ? await MothballAsync(e.X.AdminA, crane, "2027-01-01") : await StatusAsync(e.X.AdminA, crane, "standby", "2027-01-01");
        await R9Calc.OkAsync(res, $"set-up: {first} since 2027-01-01");
        return (e, crane);
    }

    private async Task<string> LastIdleSinceAsync(Guid org, Guid crane) => (await StatusEventsAsync(fx, org, crane))[^1].Split('|')[4];

    [Theory] // item 2 (red): idle since 2027-01-01, moved to the other idle status on 2027-08-02 without a date -> the event keeps 2027-01-01 (today 2027-08-02, idle reset to 0); detail idleSince 2027-01-01 and idleDays 213; readiness idleSince 2027-01-01 and requiredTiers frequent + periodic (7 months)
    [InlineData("standby", "mothballed")]
    [InlineData("mothballed", "standby")]
    public async Task RE2_GivenIdleSevenMonths_WhenMovedToOtherIdleStatusWithoutDate_ThenIdleSinceKept(string first, string second)
    {
        var (e, crane) = await SevenMonthsAsync("k" + first[..2], first);
        var res = second == "mothballed" ? await MothballAsync(e.X.AdminA, crane) : await StatusAsync(e.X.AdminA, crane, second);
        await R9Calc.OkAsync(res, $"{first} -> {second} without an idle date");
        Assert.Equal(second, await AssetStatusAsync(fx, e.Org, crane));
        Assert.Equal("2027-01-01", await LastIdleSinceAsync(e.Org, crane));

        var detail = await R4Assets.DetailAsync(e.X.AdminA, crane);
        Assert.Equal("2027-01-01", (string?)detail["idleSince"]);
        Assert.Equal(213, (int?)detail["idleDays"]); // 2027-01-01 to 2027-08-02 (site-local)
        var readiness = await R9Calc.OkAsync(await ReadinessAsync(e.X.AdminA, crane), "GET return-readiness");
        Assert.Equal("2027-01-01", (string?)readiness["idleSince"]);
        Assert.Equal("[\"frequent\",\"periodic\"]", readiness["requiredTiers"]!.ToJsonString());
    }

    [Fact] // item 2 sibling (guard): standby since 2027-01-01, moved to mothballed with the EARLIER explicit date 2026-12-01 -> 200, stored 2026-12-01, one more idle_recorded row
    public async Task RE2_Sibling_GivenEarlierExplicitDate_WhenMovedToMothballed_ThenStoredAsEntered()
    {
        var (e, crane) = await SevenMonthsAsync("early", "standby");
        var before = await AuditAsync(fx, e.Org, IdleRecorded, crane);
        await R9Calc.OkAsync(await MothballAsync(e.X.AdminA, crane, "2026-12-01"), "standby -> mothballed with an earlier idle date");
        Assert.Equal("2026-12-01", await LastIdleSinceAsync(e.Org, crane));
        Assert.Equal("2026-12-01", (string?)(await R4Assets.DetailAsync(e.X.AdminA, crane))["idleSince"]);
        Assert.Equal(before + 1, await AuditAsync(fx, e.Org, IdleRecorded, crane));
    }

    [Fact] // item 2 (red): standby since 2027-01-01, moved to mothballed with the LATER explicit date 2027-05-01 -> 422 idle_since_after_current, nothing written (status standby, no new event, no idle_recorded row); today 200 and the idle period shortened
    public async Task RE2_GivenLaterExplicitDate_WhenMovedToMothballed_ThenRefusedNothingWritten()
    {
        var (e, crane) = await SevenMonthsAsync("late", "standby");
        var events = await StatusEventsAsync(fx, e.Org, crane);
        var idleRows = await AuditAsync(fx, e.Org, IdleRecorded, crane);
        await R9Calc.RefusedAsync(await MothballAsync(e.X.AdminA, crane, "2027-05-01"), 422, IdleSinceAfterCurrent, null, "a later idle date than the stored 2027-01-01");
        Assert.Equal("standby", await AssetStatusAsync(fx, e.Org, crane));
        Assert.Equal(events, await StatusEventsAsync(fx, e.Org, crane));
        Assert.Equal(idleRows, await AuditAsync(fx, e.Org, IdleRecorded, crane));
    }

    [Fact] // item 2 sibling (guard): an in-service crane moved to mothballed without a date -> idle since the site-local today (2027-08-02), 0 days
    public async Task RE2_Sibling_GivenInService_WhenMothballedWithoutDate_ThenToday()
    {
        var e = await WorldAsync(fx, "rfe2ins", Chi(2027, 8, 2, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-52", "CR52");
        await R9Calc.OkAsync(await MothballAsync(e.X.AdminA, crane), "in service -> mothballed without a date");
        Assert.Equal("2027-08-02", await LastIdleSinceAsync(e.Org, crane));
        Assert.Equal(0, (int?)(await R4Assets.DetailAsync(e.X.AdminA, crane))["idleDays"]);
    }

    [Fact] // item 2 cross-org: Bravo moving Alpha's standby crane to mothballed -> 404, Alpha's crane standby with its events unchanged
    public async Task RE2_CrossOrg_GivenOtherOrganization_WhenMovesToMothballed_ThenNotFound()
    {
        var (e, crane) = await SevenMonthsAsync("x", "standby");
        var events = await StatusEventsAsync(fx, e.Org, crane);
        var bravo = await BravoAsync(fx, "rfe2x");
        var res = await RawStatusAsync(bravo, crane, new Dictionary<string, object?> { ["status"] = "mothballed", ["mothballIntervalDays"] = 90 }, 2);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal("standby", await AssetStatusAsync(fx, e.Org, crane));
        Assert.Equal(events, await StatusEventsAsync(fx, e.Org, crane));
    }

    // ================================================================================= RE3 (item 3): no unscoped training record

    private static readonly string[] HolderVerbs = ["assets.view", "custody.view", "custody.create", "checklists.execute"];
    private static readonly string[] EvaluatorVerbs = ["reviews.view", "reviews.approve", "qualifications.view", "qualifications.create", "pack_records.view"];

    private sealed record Refresh(Eq E, R2Pack.Person Luc, R2Pack.Person Nadia, Guid Record, Guid Task, Guid Narrow);

    /// <summary>
    /// SAF-36-AC4 set-up on 2027-04-05: Luc (holder), Nadia (Truck Operator evaluator at Plant 1), a narrow-aisle class and truck N-002; the
    /// refresher trigger record (with or without the truck field) and its one review task.
    /// </summary>
    private async Task<Refresh> RefresherAsync(string key, bool withTruck)
    {
        var e = await WorldAsync(fx, "rfe3" + key, Chi(2027, 4, 5, 9));
        var luc = await R4P.PersonAsync(fx, e.X, "Luc", [e.Site], HolderVerbs);
        var nadia = await R4P.PersonAsync(fx, e.X, "Nadia", [e.Site], EvaluatorVerbs);
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(e.X.AdminA, Evaluator, nadia.Id, e.Site, "Nadia evaluates truck operators at Plant 1"), "set-up: Truck Operator evaluator for Nadia");
        var narrow = await fx.ClassAsync(e.Org, "Narrow-aisle truck " + Hex(4));
        var n002 = await AssetAsync(fx, e, narrow, "Narrow-aisle truck N-002", "N002");
        var fields = new Dictionary<string, object?>
        {
            ["operator"] = luc.Id.ToString(), ["trigger"] = "different_truck_type", ["occurred_on"] = "2027-04-05", ["note"] = "Moved to the narrow-aisle fleet",
        };
        if (withTruck) fields["truck"] = n002.ToString();
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await R2Pack.CreateAsync(e.X.AdminA, R2Pack.RecordBody(Refresher, e.Site, "Refresher LUC-01", fields, withTruck ? n002 : null)),
            "set-up: record the trigger"));
        await StarterAsync(e.Org, Now);
        var tasks = await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.review_task WHERE subject_id = @r", ("r", rec)));
        Assert.True(tasks.Count == 1, $"set-up: one retraining task for the trigger record, found {tasks.Count}");
        return new Refresh(e, luc, nadia, rec, Guid.Parse(tasks[0]), narrow);
    }

    private static Task<HttpResponseMessage> CompleteAsync(ApiClient c, Guid task) =>
        R9Calc.OpPostAsync(c, $"{ReviewTasks}/{task}/complete", new { outcome = "Retrained and evaluated on the narrow-aisle truck" });

    private Task<long> QualificationsOfAsync(Guid org, Guid user) => fx.CountAsync(org, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", user));

    private Task<string> TaskStateAsync(Guid org, Guid task) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.review_task WHERE id = @t", ("t", task)));

    [Fact] // item 3 (red): the trigger record names no truck; Nadia completes the task 2027-04-12 -> 422 training_scope_missing, no qualification for Luc, the task stays open (today 200 and an UNSCOPED truck operator training record)
    public async Task RE3_GivenNoTruckOnTheRecord_WhenTaskCompleted_ThenRefusedNoUnscopedTraining()
    {
        var r = await RefresherAsync("none", withTruck: false);
        Now = Chi(2027, 4, 12, 10);
        await R9Calc.RefusedAsync(await CompleteAsync(r.Nadia.Client, r.Task), 422, TrainingScopeMissing, null, "complete with no truck on the record");
        Assert.Equal(0L, await QualificationsOfAsync(r.E.Org, r.Luc.Id));
        Assert.Equal("open", await TaskStateAsync(r.E.Org, r.Task));
    }

    [Fact] // item 3 (red): the record's truck field names an id with no asset row (set-up SQL); Nadia completes the task -> 422 training_scope_missing, no qualification, the task open (today an unscoped record)
    public async Task RE3_GivenTruckGone_WhenTaskCompleted_ThenRefusedNoUnscopedTraining()
    {
        var r = await RefresherAsync("gone", withTruck: true);
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = fields || jsonb_build_object('truck', @g::text) WHERE id = @r",
            ("g", Guid.CreateVersion7().ToString()), ("r", r.Record)));
        Now = Chi(2027, 4, 12, 10);
        await R9Calc.RefusedAsync(await CompleteAsync(r.Nadia.Client, r.Task), 422, TrainingScopeMissing, null, "complete with a truck that is not there");
        Assert.Equal(0L, await QualificationsOfAsync(r.E.Org, r.Luc.Id));
        Assert.Equal("open", await TaskStateAsync(r.E.Org, r.Task));
    }

    [Fact] // item 3 sibling (guard): with the truck present the completion writes the class-scoped training record dated 2027-04-12 and closes the task
    public async Task RE3_Sibling_GivenTruckPresent_WhenTaskCompleted_ThenScopedTraining()
    {
        var r = await RefresherAsync("ok", withTruck: true);
        Now = Chi(2027, 4, 12, 10);
        await R9Calc.OkAsync(await CompleteAsync(r.Nadia.Client, r.Task), "complete with the truck");
        var q = await fx.AsAppAsync(r.E.Org, c => Sql.RowsAsync(c, "SELECT scope_kind, scope_ref_id::text, issued_on::text FROM app.qualification WHERE user_id = @u", ("u", r.Luc.Id)));
        Assert.Equal([$"asset_class|{r.Narrow}|2027-04-12"], q);
        Assert.Equal("done", await TaskStateAsync(r.E.Org, r.Task));
    }

    [Fact] // item 3 cross-org: Bravo's administrator completing Alpha's task (no truck on the record) -> 404, no qualification, the task open
    public async Task RE3_CrossOrg_GivenOtherOrganization_WhenCompletes_ThenNotFoundNothingWritten()
    {
        var r = await RefresherAsync("x", withTruck: false);
        Now = Chi(2027, 4, 12, 10);
        var bravo = await BravoAsync(fx, "rfe3x");
        Assert.Equal(HttpStatusCode.NotFound, (await CompleteAsync(bravo, r.Task)).StatusCode);
        Assert.Equal(0L, await QualificationsOfAsync(r.E.Org, r.Luc.Id));
        Assert.Equal("open", await TaskStateAsync(r.E.Org, r.Task));
    }

    // ================================================================================= RE4 (item 4): skippable honoured; half-created template completed

    private sealed record Steps(Eq E, Guid Crane, Guid Order, R2Pack.Person Rene);

    /// <summary>A crane with a licensee checklist ("Pendant controls", auto-attached) and an order on it (the shipped return confirmation auto-attached), assigned to Rene and started.</summary>
    private async Task<Steps> CraneOrderAsync(string key)
    {
        var e = await WorldAsync(fx, "rfe4" + key, Chi(2027, 5, 4, 8));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-61", "CR61");
        var rene = await BaselineAsync(fx, e, BaselineRoles.Technician, "Rene");
        var designated = await QualTypeAsync(fx, e.Org, DesignatedPerson);
        await HoldsAsync(e.X.AdminA, rene.Id, designated, "2026-12-01", "2028-12-01");
        await R4aQa.PublishedAsync(e.X.AdminA, R4aQa.Unique("Crane daily (licensee)"), [R4aQa.Step("check", "Pendant controls")], attachments: [R4aQa.Attach("asset", crane, true)]);
        var wo = await OrderAsync(fx, e, crane, "Crane work CR-61");
        var assign = await R12Proc.AssignAsync(e.X.AdminA, wo, rene.Id);
        if (assign.StatusCode == HttpStatusCode.Conflict) assign = await R12Proc.AssignAsync(e.X.AdminA, wo, rene.Id, ack: true, reason: "Crane crew");
        await R9Calc.OkAsync(assign, "set-up: assign Rene");
        await R6Q.StartAsync(e.X.AdminA, wo);
        Now = Chi(2027, 5, 4, 9);
        return new Steps(e, crane, wo, rene);
    }

    private Task<string> StepResultAsync(Guid org, Guid step) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT result FROM app.work_order_step WHERE id = @s", ("s", step)));

    [Fact] // item 4 (a) (red): Rene records "Guards reinstalled" (shipped crane return confirmation, skippable false) as skipped with a reason -> 422 step_not_skippable, the step stays pending (today 200 skipped)
    public async Task RE4a_GivenPackStepNotSkippable_WhenSkipped_ThenRefusedStepPending()
    {
        var s = await CraneOrderAsync("a");
        var step = await StepAsync(fx, s.E.Org, s.Order, "Guards reinstalled");
        await R9Calc.RefusedAsync(await R6Q.RecordStepAsync(s.Rene.Client, s.Order, step, "skipped", skipReason: "Guard not reachable today"), 422, StepNotSkippable, null,
            "skip a pack step that is not skippable");
        Assert.Equal("pending", await StepResultAsync(s.E.Org, step));
    }

    [Fact] // item 4 (a) sibling (guard): the licensee step "Pendant controls" (no pack flag) is skipped with a reason -> 200, result skipped
    public async Task RE4a_Sibling_GivenLicenseeStep_WhenSkipped_ThenSkipped()
    {
        var s = await CraneOrderAsync("as");
        var step = await StepAsync(fx, s.E.Org, s.Order, "Pendant controls");
        await R9Calc.OkAsync(await R6Q.RecordStepAsync(s.Rene.Client, s.Order, step, "skipped", skipReason: "Pendant replaced, tested on the next shift"), "skip a licensee step");
        Assert.Equal("skipped", await StepResultAsync(s.E.Org, step));
    }

    [Fact] // item 4 (a) cross-org: Bravo's administrator recording Alpha's pack step -> 404, the step pending
    public async Task RE4a_CrossOrg_GivenOtherOrganization_WhenRecordsStep_ThenNotFound()
    {
        var s = await CraneOrderAsync("ax");
        var step = await StepAsync(fx, s.E.Org, s.Order, "Guards reinstalled");
        var bravo = await BravoAsync(fx, "rfe4ax");
        var res = await bravo.PutAsync($"{WorkOrders}/{s.Order}/steps/{step}", new { result = "skipped", skipReason = "Bravo", rowVersion = 1 });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal("pending", await StepResultAsync(s.E.Org, step));
    }

    private const string FrequentName = "Crane frequent inspection (starter)";

    /// <summary>The organization's templates named <paramref name="name"/> as "id|inspection_tier|published versions|steps of the published version".</summary>
    private Task<List<string>> TemplateStateAsync(Guid org, string name) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT t.id::text, coalesce(t.inspection_tier, ''),
                   (SELECT count(*) FROM app.checklist_template_version v WHERE v.template_id = t.id AND v.state = 'published')::text,
                   coalesce((SELECT string_agg(s.label, ';' ORDER BY s.sequence) FROM app.checklist_template_step s
                             JOIN app.checklist_template_version v ON v.org_id = s.org_id AND v.id = s.version_id
                             WHERE v.template_id = t.id AND v.state = 'published'), '')
            FROM app.checklist_template t WHERE lower(btrim(t.name)) = lower(btrim(@n)) ORDER BY t.created_at
            """, ("n", name)));

    private static string ShippedSteps(string code) =>
        string.Join(';', Shipped("checklist_templates", code).GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("label").GetString()));

    /// <summary>The R12Eq world, except that <paramref name="before"/> runs after energy control is on and before the equipment content is switched on.</summary>
    private async Task<Eq> WorldWithAsync(string key, DateTimeOffset at, Func<R9Calc.Ctx, Task> before)
    {
        var x = await R12Pack.OrgAsync(fx, "eq-" + key, at);
        await R12Rec.ShippedOnAsync(fx, x);
        await before(x);
        foreach (var (pack, confirmations) in R4Packs())
        {
            var id = await R12Pack.PackIdAsync(fx, pack);
            await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, id, "on", x.South, "Plant 1 runs trucks and overhead cranes", confirmations), $"{pack} on at Plant 1");
        }

        return new Eq(x, await ClassAsync(fx, x.Org, TruckClass), await ClassAsync(fx, x.Org, CraneClass), await ClassAsync(fx, x.Org, HookClass), await ClassAsync(fx, x.Org, ChainClass));
    }

    private static async Task HalfCreatedAsync(ApiClient admin) =>
        await R3.CreatedJsonAsync(await R4aQa.CreateTemplateAsync(admin, R4aQa.NewTemplate(FrequentName, "inspection")));

    // Run 12 cluster H (disclosed amendment, F885): under F884 the provisioner completes only its OWN unfinished template, so the half-created
    // template of RE4b carries the provisioner's marker (the pack item code, set-up SQL, as RFHF1 F1b (i)); set-up only, assertions unchanged
    private async Task HalfCreatedMarkedAsync(ApiClient admin)
    {
        var id = WoQa.Id(await R3.CreatedJsonAsync(await R4aQa.CreateTemplateAsync(admin, R4aQa.NewTemplate(FrequentName, "inspection"))));
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE app.checklist_template SET pack_item_code = @c WHERE id = @t", ("c", "ww_safety.crane_frequent"), ("t", id)));
    }

    [Fact] // item 4 (b) (red): the frequent pack template exists only as an empty draft (half created) when the equipment content is switched on -> one template of that name, one published version with the pack's steps, tier frequent (today the draft is left: 0 published, no tier)
    public async Task RE4b_GivenHalfCreatedTemplate_WhenSwitchedOn_ThenCompleted()
    {
        var e = await WorldWithAsync("rfe4b", Chi(2027, 5, 4, 8), x => HalfCreatedMarkedAsync(x.AdminA)); // Run 12 cluster H (disclosed amendment, F885)
        var rows = await TemplateStateAsync(e.Org, FrequentName);
        var row = Assert.Single(rows).Split('|');
        Assert.True(row[1] == "frequent" && row[2] == "1" && row[3] == ShippedSteps("ww_safety.crane_frequent"),
            $"the half-created template is completed (tier frequent, one published version with the pack steps): {string.Join(" || ", rows)}");
    }

    [Fact] // item 4 (b) sibling (guard): a normal switch-on materializes the frequent template once with one published version carrying the pack's steps and the tier
    public async Task RE4b_Sibling_GivenNoTemplate_WhenSwitchedOn_ThenOnePublishedVersion()
    {
        var e = await WorldAsync(fx, "rfe4bs", Chi(2027, 5, 4, 8));
        var row = Assert.Single(await TemplateStateAsync(e.Org, FrequentName)).Split('|');
        Assert.Equal(["frequent", "1", ShippedSteps("ww_safety.crane_frequent")], row[1..]);
    }

    [Fact] // item 4 (b) cross-org: Bravo's half-created template of the same name is untouched by Alpha's switch-on (still no published version, no tier)
    public async Task RE4b_CrossOrg_GivenOtherOrganizationHalfTemplate_WhenAlphaSwitchesOn_ThenBravoUntouched()
    {
        var bravo = await R12Pack.OrgAsync(fx, "rfe4bx-b", Chi(2027, 5, 4, 7));
        await HalfCreatedAsync(bravo.AdminA);
        await WorldAsync(fx, "rfe4bx", Chi(2027, 5, 4, 8));
        var row = Assert.Single(await TemplateStateAsync(bravo.Org, FrequentName)).Split('|');
        Assert.Equal(["", "0", ""], row[1..]);
    }

    // ================================================================================= RE5 (item 5): no orphan warning row on a failed check-out

    private sealed record Out(Eq E, Guid Truck, R2Pack.Person Luc, R2Pack.Person Rosa);

    /// <summary>A portable truck T-071 at Plant 1; Luc and Rosa (holders) hold no truck operator record (the check-out warns).</summary>
    private async Task<Out> TruckAsync(string key)
    {
        var e = await WorldAsync(fx, "rfe5" + key, Chi(2027, 3, 15, 7));
        var truck = await AssetAsync(fx, e, e.Truck, "Truck T-071", "T071");
        var luc = await R4P.PersonAsync(fx, e.X, "Luc", [e.Site], HolderVerbs);
        var rosa = await R4P.PersonAsync(fx, e.X, "Rosa", [e.Site], HolderVerbs);
        return new Out(e, truck, luc, rosa);
    }

    private Task<long> WarningRowsAsync(Guid org, string reason) => fx.CountAsync(org, """
        SELECT count(*) FROM audit.audit_event WHERE action IN (@a, @b) AND (coalesce(reason, '') || coalesce(new_value::text, '')) LIKE '%' || @r || '%'
        """, ("a", OperatorWarned), ("b", WarningShown), ("r", reason));

    private Task<long> CustodyRecordsAsync(Guid org, Guid truck) => fx.CountAsync(org, "SELECT count(*) FROM app.custody_record WHERE asset_id = @a", ("a", truck));

    [Fact] // item 5 (guard): Luc's check-out with an acknowledgment reason over 1000 characters (refused after the warning is computed) -> 422, no warning row carrying the reason, no custody record
    public async Task RE5_GivenReasonTooLong_WhenCheckingOut_ThenNoOrphanWarningRow()
    {
        var o = await TruckAsync("long");
        var reason = "QA-long-" + new string('r', 1001);
        await R9Calc.RefusedAsync(await CheckOutAsync(o.Luc.Client, o.Truck, o.Luc.Id, reason), 422, null, null, "a reason over 1000 characters");
        Assert.Equal(0L, await WarningRowsAsync(o.E.Org, "QA-long-"));
        Assert.Equal(0L, await CustodyRecordsAsync(o.E.Org, o.Truck));
    }

    [Fact] // item 5 (guard; sibling and concurrency): Luc and Rosa check out T-071 at the same moment, each with a reason -> one 201 and one 409; exactly one warning row carrying the winner's reason, none carrying the loser's; one custody record
    public async Task RE5_GivenTwoSimultaneousCheckOuts_WhenOneFails_ThenOnlyTheSavedOneHasAWarningRow()
    {
        var o = await TruckAsync("race");
        const string lucReason = "Luc: supervisor approved, evaluation booked (QA)";
        const string rosaReason = "Rosa: supervisor approved, evaluation booked (QA)";
        var both = await Task.WhenAll(CheckOutAsync(o.Luc.Client, o.Truck, o.Luc.Id, lucReason), CheckOutAsync(o.Rosa.Client, o.Truck, o.Rosa.Id, rosaReason));
        var texts = await Task.WhenAll(both.Select(r => r.Content.ReadAsStringAsync()));
        Assert.True(both.Count(r => r.StatusCode == HttpStatusCode.Created) == 1 && both.Count(r => r.StatusCode == HttpStatusCode.Conflict) == 1,
            $"one check-out saved, one refused: {(int)both[0].StatusCode} {texts[0]} || {(int)both[1].StatusCode} {texts[1]}");
        var lucWon = both[0].StatusCode == HttpStatusCode.Created;
        Assert.Equal(1L, await WarningRowsAsync(o.E.Org, lucWon ? lucReason : rosaReason));
        Assert.Equal(0L, await WarningRowsAsync(o.E.Org, lucWon ? rosaReason : lucReason));
        Assert.Equal(1L, await CustodyRecordsAsync(o.E.Org, o.Truck));
    }

    [Fact] // item 5 cross-org: Bravo's administrator checking out Alpha's truck for Bravo with a reason -> 404, no warning row, no custody record
    public async Task RE5_CrossOrg_GivenOtherOrganization_WhenChecksOut_ThenNotFoundNoWarningRow()
    {
        var o = await TruckAsync("x");
        var bravo = await R12Pack.OrgAsync(fx, "rfe5x-b", Now);
        const string reason = "Bravo: check-out attempt (QA)";
        Assert.Equal(HttpStatusCode.NotFound, (await CheckOutAsync(bravo.AdminA, o.Truck, bravo.AdminAId, reason)).StatusCode);
        Assert.Equal(0L, await WarningRowsAsync(o.E.Org, reason));
        Assert.Equal(0L, await WarningRowsAsync(bravo.Org, reason));
        Assert.Equal(0L, await CustodyRecordsAsync(o.E.Org, o.Truck));
    }

    // ================================================================================= RE6 (item 6): a class rename keeps the gate; uncapped evaluatedOn kept

    private Task<int> ClassRowVersionAsync(Guid org, Guid cls) => fx.AsAppAsync(org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.asset_class WHERE id = @c", ("c", cls)));

    private async Task<HttpResponseMessage> RenameAsync(ApiClient c, Guid org, Guid cls, string name) =>
        await c.PutAsync($"{V1Api}/asset-classes/{cls}", new { name, rowVersion = await ClassRowVersionAsync(org, cls) });

    [Fact] // item 6 (a) (red): standby crane since 2027-01-15; the organization renames "Overhead crane" to "Bridge crane (plant name)"; return 2027-03-12 without an inspection -> still 409 return_to_service_inspection_required, readiness names frequent (today the rename drops the gate: 200)
    public async Task RE6a_GivenPackClassRenamed_WhenIdleCraneReturned_ThenGateStillApplies()
    {
        var e = await WorldAsync(fx, "rfe6a", Chi(2027, 1, 15, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-71", "CR71");
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "standby", "2027-01-15"), "set-up: standby since 2027-01-15");
        var renamed = await RenameAsync(e.X.AdminA, e.Org, e.Crane, "Bridge crane (plant name)");
        Assert.True(renamed.IsSuccessStatusCode, $"set-up: the rename is accepted: {(int)renamed.StatusCode} {await renamed.Content.ReadAsStringAsync()}");

        Now = Chi(2027, 3, 12, 9);
        var r = await R9Calc.OkAsync(await ReadinessAsync(e.X.AdminA, crane), "GET return-readiness after the rename");
        Assert.Equal("[\"frequent\"]", r["requiredTiers"]!.ToJsonString());
        await R9Calc.RefusedAsync(await StatusAsync(e.X.AdminA, crane, "in_service"), 409, InspectionRequired, null, "return after the class rename, no inspection");
        Assert.Equal("standby", await AssetStatusAsync(fx, e.Org, crane));
    }

    [Fact] // item 6 (a) (red): after the rename, a NEW licensee class named "Overhead crane" and a standby crane of it since 2027-01-15; return 2027-03-12 without an inspection -> 200 (no pack gate on a class the pack did not make; today the name match gives it the gate: 409)
    public async Task RE6a_GivenLicenseeClassTakingThePackName_WhenIdleAssetReturned_ThenNoPackGate()
    {
        var e = await WorldAsync(fx, "rfe6an", Chi(2027, 1, 15, 9));
        var renamed = await RenameAsync(e.X.AdminA, e.Org, e.Crane, "Bridge crane (plant name)");
        Assert.True(renamed.IsSuccessStatusCode, $"set-up: the rename is accepted: {(int)renamed.StatusCode} {await renamed.Content.ReadAsStringAsync()}");
        var mine = await fx.ClassAsync(e.Org, "Overhead crane");
        var hoist = await AssetAsync(fx, e, mine, "Hoist H-72", "H72");
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, hoist, "standby", "2027-01-15"), "set-up: standby since 2027-01-15");

        Now = Chi(2027, 3, 12, 9);
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, hoist, "in_service"), "return an idle asset of the licensee's own class");
        Assert.Equal(0L, await AuditNamingAsync(fx, e.Org, RtsRefused, hoist));
    }

    [Fact] // item 6 (a) sibling (guard): the pack class unrenamed (a description-only edit keeps its name) -> the same return is refused 409 return_to_service_inspection_required
    public async Task RE6a_Sibling_GivenPackClassNotRenamed_WhenIdleCraneReturned_ThenRefused()
    {
        var e = await WorldAsync(fx, "rfe6as", Chi(2027, 1, 15, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-73", "CR73");
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "standby", "2027-01-15"), "set-up: standby since 2027-01-15");
        var name = await fx.AsAppAsync(e.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.asset_class WHERE id = @c", ("c", e.Crane)));
        var edited = await e.X.AdminA.PutAsync($"{V1Api}/asset-classes/{e.Crane}", new { name, description = "Overhead cranes of Plant 1", rowVersion = await ClassRowVersionAsync(e.Org, e.Crane) });
        Assert.True(edited.IsSuccessStatusCode, $"set-up: the edit is accepted: {(int)edited.StatusCode} {await edited.Content.ReadAsStringAsync()}");
        Now = Chi(2027, 3, 12, 9);
        await R9Calc.RefusedAsync(await StatusAsync(e.X.AdminA, crane, "in_service"), 409, InspectionRequired, null, "return without the frequent inspection");
    }

    [Fact] // item 6 (a) cross-org: Bravo renaming Alpha's pack class -> 404, the name unchanged
    public async Task RE6a_CrossOrg_GivenOtherOrganization_WhenRenames_ThenNotFound()
    {
        var e = await WorldAsync(fx, "rfe6ax", Chi(2027, 1, 15, 9));
        var before = await fx.AsAppAsync(e.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.asset_class WHERE id = @c", ("c", e.Crane)));
        var bravo = await BravoAsync(fx, "rfe6ax");
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.PutAsync($"{V1Api}/asset-classes/{e.Crane}", new { name = "Hijack", rowVersion = 1 })).StatusCode);
        Assert.Equal(before, await fx.AsAppAsync(e.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.asset_class WHERE id = @c", ("c", e.Crane))));
    }

    private async Task<(Eq E, Guid Type, Guid Q)> DesignatedAsync(string key)
    {
        var e = await WorldAsync(fx, "rfe6b" + key, Chi(2027, 2, 10, 9));
        var type = await QualTypeAsync(fx, e.Org, DesignatedPerson);
        var luc = await R4P.PersonAsync(fx, e.X, "Luc", [e.Site], "assets.view");
        var q = await HoldsAsync(e.X.AdminA, luc.Id, type, "2027-01-20", "2029-01-20", evaluated: "2027-02-01");
        return (e, type, q);
    }

    private async Task<string> QualRowAsync(Guid org, Guid q) =>
        Assert.Single(await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT coalesce(evaluated_on::text, '<null>'), coalesce(expires_on::text, '<null>'), coalesce(issuer, '<null>') FROM app.qualification WHERE id = @q", ("q", q))));

    [Fact] // item 6 (b) (guard; R4b covered the capped type only): PUT of an UNCAPPED designated-person record WITHOUT the evaluatedOn key (an issuer edit) -> 200, evaluated_on 2027-02-01 kept, one qualification.updated row
    public async Task RE6b_GivenUncappedQualification_WhenEditedWithoutEvaluatedOnKey_ThenDateKept()
    {
        var (e, type, q) = await DesignatedAsync("k");
        Assert.Equal("2027-02-01|2029-01-20|Site training", await QualRowAsync(e.Org, q));
        var view = await R4P.QualAsync(e.X.AdminA, q);
        var body = R4P.QualBody(type, "2027-01-20", "2029-01-20", rowVersion: (int)view["rowVersion"]!);
        body["issuer"] = "Plant 1 crane school";
        body.Remove("evaluatedOn");
        var seq = await R12Rec.SeqAsync(fx, e.Org);
        await R9Calc.OkAsync(await e.X.AdminA.PutAsync($"{R4P.Quals}/{q}", body), "an issuer edit without the evaluatedOn key");
        Assert.Equal("2027-02-01|2029-01-20|Plant 1 crane school", await QualRowAsync(e.Org, q));
        Assert.Equal(1L, await fx.CountAsync(e.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a AND entity_id = @q", ("s", seq), ("a", QualUpdated), ("q", q)));
    }

    [Fact] // item 6 (b) sibling (guard): the same edit WITH evaluatedOn null under the uncapped type -> 200 and the evaluation date cleared (a key sent is taken as sent)
    public async Task RE6b_Sibling_GivenUncappedQualification_WhenEvaluatedOnSentNull_ThenCleared()
    {
        var (e, type, q) = await DesignatedAsync("n");
        var view = await R4P.QualAsync(e.X.AdminA, q);
        var body = R4P.QualBody(type, "2027-01-20", "2029-01-20", rowVersion: (int)view["rowVersion"]!);
        body["evaluatedOn"] = null;
        await R9Calc.OkAsync(await e.X.AdminA.PutAsync($"{R4P.Quals}/{q}", body), "an edit with evaluatedOn null");
        Assert.Equal("<null>|2029-01-20|Site training", await QualRowAsync(e.Org, q));
    }

    [Fact] // item 6 (b) cross-org: Bravo's administrator editing Alpha's designated-person record without the key -> 404, nothing changed
    public async Task RE6b_CrossOrg_GivenOtherOrganization_WhenEdits_ThenNotFound()
    {
        var (e, type, q) = await DesignatedAsync("x");
        var bravo = await BravoAsync(fx, "rfe6bx");
        var body = R4P.QualBody(type, "2027-01-20", "2029-01-20", rowVersion: 1);
        body["issuer"] = "Bravo issuer";
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.PutAsync($"{R4P.Quals}/{q}", body)).StatusCode);
        Assert.Equal("2027-02-01|2029-01-20|Site training", await QualRowAsync(e.Org, q));
    }
}
