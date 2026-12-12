using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R4 (QA17, red first; RS isolation, Functional Spec Safety R4 section 8): the tenant and site isolation scenarios of the eight R4
/// entries (SAF-57-AC3, SAF-58-AC3, SAF-09-AC4, SAF-59-AC4, SAF-60-AC5, SAF-61-AC5, SAF-36-AC5, SAF-05-AC5) over the new route GET
/// /assets/{id}/return-readiness and the extended existing routes. R4 adds no table (Run12SafetyR4SchemaTests), so this class is route level:
/// a Bravo administrator (another organization) and Olga, an Alpha administrator limited to Main Plant (x.OutOfSite), each get 404 with the
/// SAME body as an unknown id and nothing is written or leaked (no reason text, no warning text); every refusal is paired with a negative
/// control NC1_ (the in-site caller is served) and NC2_ (the in-site caller reaches the guard or the write). Contract: R12EquipSupport.cs.
/// </summary>
public sealed class Run12SafetyR4IsolationTests(TestDatabase fx)
{
    private static async Task<string> BodyAsync(HttpResponseMessage res, string what) => await NotFoundAsync(res, what);

    // ============================================================================ SAF-57-AC3 / SAF-58-AC3 pre-use and scan

    private sealed record Pre(Eq E, Guid Truck, Guid Pm, Guid Cycle, R2Pack.Person Luc, ApiClient Bravo);

    private async Task<Pre> PreAsync(string key, bool outOfService)
    {
        var e = await WorldAsync(fx, key, Chi(2027, 3, 8, 5));
        await R5Ins.AllDaysWorkingAsync(e.X.AdminA, e.Site);
        var truck = await AssetAsync(fx, e, e.Truck, "Truck T-014", "T014");
        var luc = await OperatorAsync(fx, e, "Luc");
        var input = await PmInputAsync(fx, e, "Truck pre-use", R5Ins.KindPreuse, await TemplateAsync(fx, e.Org, TruckStarter), [truck], D(2027, 3, 8));
        input["keepRunningWhenOutOfService"] = true;
        var pm = await ActivePmAsync(e, input);
        if (outOfService) await OutOfServiceBySqlAsync(fx, e, truck, Utc(2027, 3, 8, 12, 10), "Failed pre-use: Overheating");
        Now = Chi(2027, 3, 8, 6, 10);
        var cycle = await CycleAsync(fx, e, pm, D(2027, 3, 8));
        Now = Chi(2027, 3, 8, 6, 10);
        return new Pre(e, truck, pm, cycle, luc, await BravoAsync(fx, key));
    }

    [Fact] // SAF-57-AC3: a Bravo administrator and an out-of-site Alpha user submitting the pre-use check of T-014 get the unknown-cycle 404; no row, order or status event
    public async Task SAF57_AC3_GivenOtherOrgOrOutOfSite_WhenSubmitting_ThenNotFoundNothingWritten()
    {
        var p = await PreAsync("i57", outOfService: false);
        var body = await PreuseBodyAsync(p.Luc.Client, p.Cycle, "Overheating");
        var unknown = await BodyAsync(await SubmitAsync(p.E.X.AdminA, Guid.CreateVersion7(), body), "unknown cycle");
        Assert.Equal(unknown, await BodyAsync(await SubmitAsync(p.Bravo, p.Cycle, body), "Bravo submits"));
        Assert.Equal(unknown, await BodyAsync(await SubmitAsync(p.E.X.OutOfSite, p.Cycle, body), "out-of-site submits"));
        Assert.Empty(await R5Ins.PreuseRowsAsync(fx, p.E.Org, p.Pm));
        Assert.Empty(await R3Pm.OrdersOnAssetAsync(fx, p.E.Org, p.Truck));
        Assert.Empty(await StatusEventsAsync(fx, p.E.Org, p.Truck));
    }

    [Fact] // SAF-57-AC3 NC1/NC2: the Plant 1 operator's failing check is accepted (out of service with the reason); Alpha's administrator reads the check
    public async Task NC1_SAF57_AC3_GivenPlantOperator_WhenSubmitting_ThenAcceptedAndAdminReads()
    {
        var p = await PreAsync("i57n", outOfService: false);
        await R9Calc.OkAsync(await SubmitAsync(p.Luc.Client, p.Cycle, await PreuseBodyAsync(p.Luc.Client, p.Cycle, "Overheating")), "NC1 the Plant 1 operator submits");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, p.E.Org, p.Truck));
        var read = await R5Ins.PreuseCheckOkAsync(p.E.X.AdminA, p.Cycle);
        Assert.True(read["submissionId"] is not null, "NC2 Alpha's administrator reads the check");
    }

    [Fact] // SAF-58-AC3: Bravo and out-of-site scans of the out-of-service T-014 get the unknown-tag 404 (no reason leaked); their pass submits get the unknown-cycle 404
    public async Task SAF58_AC3_GivenOtherOrgOrOutOfSite_WhenScanningOrPassing_ThenNotFoundNoReason()
    {
        var p = await PreAsync("i58", outOfService: true);
        var code = await ShortCodeAsync(p.E.X.AdminA, p.Truck);
        var unknownTag = await BodyAsync(await R5.ScanAsync(p.E.X.AdminA, "ZZ-" + Hex(6).ToUpperInvariant()), "unknown tag");
        foreach (var (c, who) in new[] { (p.Bravo, "Bravo"), (p.E.X.OutOfSite, "out of site") })
        {
            var res = await R5.ScanAsync(c, code);
            var text = await BodyAsync(res, who + " scans");
            Assert.Equal(unknownTag, text);
            Assert.DoesNotContain("Overheating", text, StringComparison.Ordinal);
        }

        var body = await PreuseBodyAsync(p.Luc.Client, p.Cycle);
        var unknownCycle = await BodyAsync(await SubmitAsync(p.E.X.AdminA, Guid.CreateVersion7(), body), "unknown cycle");
        Assert.Equal(unknownCycle, await BodyAsync(await SubmitAsync(p.Bravo, p.Cycle, body), "Bravo passes"));
        Assert.Equal(unknownCycle, await BodyAsync(await SubmitAsync(p.E.X.OutOfSite, p.Cycle, body), "out-of-site passes"));
    }

    [Fact] // SAF-58-AC3 NC1/NC2: the Plant 1 operator receives the banner (NC1) and a 409 asset_out_of_service for a pass (NC2: the 404 above comes from the guard, not the route)
    public async Task NC2_SAF58_AC3_GivenPlantOperator_WhenScanningAndPassing_ThenBannerAnd409()
    {
        var p = await PreAsync("i58n", outOfService: true);
        var scan = await R9Calc.OkAsync(await ScanAsync(p.Luc.Client, p.E.X.AdminA, p.Truck), "NC1 the Plant 1 operator scans");
        Assert.Equal("Failed pre-use: Overheating", (string?)scan["outOfServiceReason"]);
        await R9Calc.RefusedAsync(await SubmitAsync(p.Luc.Client, p.Cycle, await PreuseBodyAsync(p.Luc.Client, p.Cycle)), 409, AssetOos, null, "NC2 the Plant 1 operator passes");
    }

    // ============================================================================ SAF-60-AC5 return readiness and the return

    private async Task<(Eq E, Guid Crane, ApiClient Bravo)> StandbyAsync(string key)
    {
        var e = await WorldAsync(fx, key, Chi(2027, 1, 15, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-03", "CR03");
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "standby", "2027-01-15"), "standby since 2027-01-15");
        Now = Chi(2027, 3, 12, 9);
        return (e, crane, await BravoAsync(fx, key));
    }

    [Fact] // SAF-60-AC5: Bravo and out-of-site callers get the unknown-asset 404 for the readiness list and for the return; the crane stays standby
    public async Task SAF60_AC5_GivenOtherOrgOrOutOfSite_WhenReadinessOrReturn_ThenNotFound()
    {
        var (e, crane, bravo) = await StandbyAsync("i60");
        var unknown = await BodyAsync(await ReadinessAsync(e.X.AdminA, Guid.CreateVersion7()), "unknown asset");
        Assert.Equal(unknown, await BodyAsync(await ReadinessAsync(bravo, crane), "Bravo reads readiness"));
        Assert.Equal(unknown, await BodyAsync(await ReadinessAsync(e.X.OutOfSite, crane), "out-of-site reads readiness"));
        var rv = await R4Assets.RowVersionAsync(e.X.AdminA, crane);
        foreach (var (c, who) in new[] { (bravo, "Bravo"), (e.X.OutOfSite, "out of site") })
        {
            var res = await c.PostAsync($"{AssetsApi}/{crane}/status", new { status = "in_service", rowVersion = rv });
            Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"{who} returns: {(int)res.StatusCode}");
        }

        Assert.Equal("standby", await AssetStatusAsync(fx, e.Org, crane));
        Assert.Equal(0L, await AuditNamingAsync(fx, e.Org, RtsRefused, crane));
    }

    [Fact] // SAF-60-AC5 NC1/NC2: the in-site user gets the readiness list (200) and the in-site return is refused 409 (no inspection yet)
    public async Task NC2_SAF60_AC5_GivenInSiteUser_WhenReturned_Then409()
    {
        var (e, crane, _) = await StandbyAsync("i60n");
        await R9Calc.OkAsync(await ReadinessAsync(e.X.AdminA, crane), "NC1 the in-site user reads the readiness list");
        await R9Calc.RefusedAsync(await StatusAsync(e.X.AdminA, crane, "in_service"), 409, InspectionRequired, null, "NC2 the in-site return is refused by the gate");
    }

    // ============================================================================ SAF-61-AC5 return of an out-of-service crane

    private async Task<(Eq E, Guid Crane, Guid Wo, R2Pack.Person Joseph, R2Pack.Person Hugo, ApiClient Bravo)> OutCraneAsync(string key)
    {
        var e = await WorldAsync(fx, key, Chi(2027, 5, 4, 8));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-07", "CR07");
        var joseph = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Technician, "Joseph", e.Site);
        var hugo = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Supervisor, "Hugo", e.Site);
        var designated = await QualTypeAsync(fx, e.Org, DesignatedPerson);
        foreach (var p in new[] { joseph, hugo }) await HoldsAsync(e.X.AdminA, p.Id, designated, "2026-12-01", "2028-12-01");
        var wo = await OrderAsync(fx, e, crane, "Hoist brake repair CR-07");
        await R12Proc.AssignAsync(e.X.AdminA, wo, joseph.Id, ack: true, reason: "Crane crew");
        await R6Q.StartAsync(e.X.AdminA, wo);
        await R9Calc.OkAsync(await R6aQa.OutOfServiceAsync(e.X.AdminA, wo, crane, await R5aQa.ReasonAsync(fx, e.Org)), "CR-07 out of service from the order");
        Now = Chi(2027, 5, 6, 9);
        return (e, crane, wo, joseph, hugo, await BravoAsync(fx, key));
    }

    [Fact] // SAF-61-AC5: a Bravo supervisor and an out-of-site Alpha supervisor signing the return get the unknown-order 404; no row is written
    public async Task SAF61_AC5_GivenOtherOrgOrOutOfSite_WhenReturning_ThenNotFoundNoRow()
    {
        var o = await OutCraneAsync("i61");
        var unknown = await BodyAsync(await ReturnAsync(o.E.X.AdminA, Guid.CreateVersion7(), o.Crane), "unknown order");
        Assert.Equal(unknown, await BodyAsync(await ReturnAsync(o.Bravo, o.Wo, o.Crane), "Bravo returns"));
        Assert.Equal(unknown, await BodyAsync(await ReturnAsync(o.E.X.OutOfSite, o.Wo, o.Crane), "out-of-site returns"));
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, o.E.Org, o.Crane));
        Assert.Equal(0L, await AuditNamingAsync(fx, o.E.Org, RtsRefused, o.Crane));
    }

    [Fact] // SAF-61-AC5 NC1/NC2: the in-site supervisor gets 409 return_confirmation_incomplete (confirmations open); after the designated repairer passes the three, the designated signer succeeds
    public async Task NC1_SAF61_AC5_GivenInSiteSupervisor_WhenReturning_Then409ThenSuccess()
    {
        var o = await OutCraneAsync("i61n");
        await R9Calc.RefusedAsync(await ReturnAsync(o.Hugo.Client, o.Wo, o.Crane), 409, ConfirmationIncomplete, null, "NC1 confirmations open");
        foreach (var label in new[] { "Guards reinstalled", "Safety devices reactivated", "Maintenance equipment removed" })
            await R9Calc.OkAsync(await R6Q.RecordStepAsync(o.Joseph.Client, o.Wo, await StepAsync(fx, o.E.Org, o.Wo, label), "passed"), label);
        await R9Calc.OkAsync(await ReturnAsync(o.Hugo.Client, o.Wo, o.Crane), "NC2 the designated signer returns CR-07");
        Assert.Equal("in_service", await AssetStatusAsync(fx, o.E.Org, o.Crane));
    }

    // ============================================================================ SAF-59-AC4 certification records

    [Fact] // SAF-59-AC4: Bravo and out-of-site users opening the certification record or creating one for HK-07-A get the unknown-id 404; NC1 the Plant 1 inspector reads it (200), NC2 creates one (201)
    public async Task NC1_SAF59_AC4_GivenOtherOrgOrOutOfSite_WhenOpeningOrCreating_ThenNotFoundInspectorServed()
    {
        var e = await WorldAsync(fx, "i59", Chi(2027, 3, 31, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-07", "CR07");
        var hook = await AssetAsync(fx, e, e.Hook, "Hook HK-07-A", "HK07A", serial: "H-883412", parent: crane);
        var joseph = await R4P.PersonAsync(fx, e.X, "Joseph", [e.Site], "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "assets.view");
        var fields = new Dictionary<string, object?> { ["inspected_on"] = "2027-03-31", ["result"] = "pass" };
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await R2Pack.CreateAsync(joseph.Client, R2Pack.RecordBody(Certification, e.Site, "HK-07-A March", fields, hook)), "NC2 the inspector creates (201)"));
        var bravo = await BravoAsync(fx, "i59");
        var unknown = await R12Rec.UnknownRecordAsync(e.X.AdminA);
        foreach (var (c, who) in new[] { (bravo, "Bravo"), (e.X.OutOfSite, "out of site") })
        {
            Assert.Equal(unknown, await BodyAsync(await c.GetAsync($"{R12Rec.PackRecords}/{rec}"), who + " opens"));
            var create = await R2Pack.CreateAsync(c, R2Pack.RecordBody(Certification, e.Site, "HK-07-A by " + who, fields, hook));
            Assert.True(create.StatusCode == HttpStatusCode.NotFound, $"{who} creates for HK-07-A: {(int)create.StatusCode} {await create.Content.ReadAsStringAsync()}");
        }

        Assert.Equal(1L, await fx.CountAsync(e.Org, "SELECT count(*) FROM app.pack_record WHERE asset_id = @a", ("a", hook)));
        await R2Pack.GetAsync(joseph.Client, rec); // NC1 the Plant 1 inspector reads it (200)
    }

    // ============================================================================ SAF-36-AC5 qualification and trigger record

    [Fact] // SAF-36-AC5: Luc's qualification and the trigger record answer the unknown-id 404 to Bravo and to an out-of-site user; NC1 the evaluator reads it, NC2 Alpha's administrator
    public async Task NC1_SAF36_AC5_GivenOtherOrgOrOutOfSite_WhenOpening_ThenNotFoundEvaluatorAndAdminServed()
    {
        var e = await WorldAsync(fx, "i36", Chi(2027, 2, 10, 9));
        var type = await QualTypeAsync(fx, e.Org, TruckOperator);
        var luc = await R4P.PersonAsync(fx, e.X, "Luc", [e.Site], "assets.view", "custody.view", "custody.create");
        var nadia = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Technician, "Nadia", e.Site);
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(e.X.AdminA, Evaluator, nadia.Id, e.Site, "Nadia evaluates at Plant 1"), "evaluator template");
        var q = await R4P.AddQualOkAsync(nadia.Client, luc.Id, QualBody(type, "2027-01-20", "2027-02-10", null, assessor: nadia.Id, scopeKind: "asset_class", scopeRef: e.Truck), "the evaluation");
        var trigger = R9Calc.Id(await R12Rec.CreatedAsync(await R2Pack.CreateAsync(e.X.AdminA, R2Pack.RecordBody(Refresher, e.Site, "Refresher LUC-01",
            new Dictionary<string, object?> { ["operator"] = luc.Id.ToString(), ["trigger"] = "different_truck_type", ["occurred_on"] = "2027-02-10" })), "the trigger record"));
        var bravo = await BravoAsync(fx, "i36");
        var unknownQ = await BodyAsync(await e.X.AdminA.GetAsync($"{V1Api}/qualifications/{Guid.CreateVersion7()}"), "unknown qualification");
        var unknownR = await R12Rec.UnknownRecordAsync(e.X.AdminA);
        foreach (var (c, who) in new[] { (bravo, "Bravo"), (e.X.OutOfSite, "out of site") })
        {
            Assert.Equal(unknownQ, await BodyAsync(await c.GetAsync($"{V1Api}/qualifications/{q}"), who + " opens the qualification"));
            Assert.Equal(unknownR, await BodyAsync(await c.GetAsync($"{R12Rec.PackRecords}/{trigger}"), who + " opens the trigger"));
        }

        await R9Calc.OkAsync(await nadia.Client.GetAsync($"{V1Api}/qualifications/{q}"), "NC1 the evaluator reads it");
        await R9Calc.OkAsync(await e.X.AdminA.GetAsync($"{V1Api}/qualifications/{q}"), "NC2 Alpha's administrator reads it");
    }

    // ============================================================================ SAF-09-AC4 assignment

    [Fact] // SAF-09-AC4: a Bravo planner and an out-of-site Alpha planner assigning on the flagged asset get the unknown-order 404 and no warning text; NC1 the in-site planner is warned, NC2 the holder gets no warning
    public async Task NC1_SAF09_AC4_GivenOtherOrgOrOutOfSite_WhenAssigning_ThenNotFoundNoWarningText()
    {
        var e = await WorldAsync(fx, "i09", Chi(2027, 2, 1, 9));
        var pump = await AssetAsync(fx, e, await fx.ClassAsync(e.Org, "Pump " + Hex(4)), "Pump PMP-220", "PMP220");
        await R9Calc.OkAsync(await FlagAsync(e.X.AdminA, pump, RepairFlag), "flag");
        var mireille = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Technician, "Mireille", e.Site);
        var etienne = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Technician, "Etienne", e.Site);
        await HoldsAsync(e.X.AdminA, etienne.Id, await QualTypeAsync(fx, e.Org, AuthorizedRepairer), "2026-11-01", "2029-11-01");
        var planner = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Planner, "Hugo", e.Site);
        var outPlanner = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Planner, "Paul", e.X.Main);
        var bravo = await BravoAsync(fx, "i09");
        Now = Chi(2027, 3, 15, 9);
        var wo = await R12Proc.OrderOnAsync(fx, e.X, pump, "WO-5531");
        var unknown = await BodyAsync(await R12Proc.AssignAsync(e.X.AdminA, Guid.CreateVersion7(), mireille.Id), "unknown order");
        foreach (var (c, who) in new[] { (bravo, "Bravo"), (outPlanner.Client, "out-of-site planner") })
        {
            var text = await BodyAsync(await R12Proc.AssignAsync(c, wo, mireille.Id), who + " assigns");
            Assert.Equal(unknown, text);
            Assert.DoesNotContain(QualificationWarning, text, StringComparison.Ordinal);
        }

        await R9Calc.RefusedAsync(await R12Proc.AssignAsync(planner.Client, wo, mireille.Id), 409, QualificationWarning, null, "NC1 the in-site planner is warned");
        await R9Calc.OkAsync(await R12Proc.AssignAsync(planner.Client, wo, etienne.Id), "NC2 the holder gets no warning");
    }

    // ============================================================================ SAF-05-AC5 PM create

    [Fact] // SAF-05-AC5: a Bravo planner and an out-of-site Alpha planner creating an inspection PM on PMP-301 get the unknown-asset 404 and no row; NC1 the in-site planner gets 422 basis_required, NC2 saves with a basis (201)
    public async Task NC1_SAF05_AC5_GivenOtherOrgOrOutOfSite_WhenCreatingPm_ThenNotFoundInSiteGuarded()
    {
        var e = await WorldAsync(fx, "i05", Chi(2027, 2, 1, 9));
        var pump = await AssetAsync(fx, e, await fx.ClassAsync(e.Org, "Reactor feed pump " + Hex(4)), "Reactor feed pump PMP-301", "PMP301");
        await R9Calc.OkAsync(await FlagAsync(e.X.AdminA, pump, CriticalFlag), "flag process critical");
        var (template, _) = await R4aQa.PublishedAsync(e.X.AdminA, R4aQa.Unique("Seal inspection"), [R4aQa.Step("check", "Seal dry")], kind: "inspection");
        var planner = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Planner, "Hugo", e.Site);
        var outPlanner = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Planner, "Paul", e.X.Main);
        var bravo = await BravoAsync(fx, "i05");
        Now = Chi(2027, 3, 10, 9);
        var input = await PmInputAsync(fx, e, "Seal inspection", "inspection_periodic", template, [pump], D(2027, 4, 1), "months", 12);
        var ghost = await PmInputAsync(fx, e, "Seal inspection", "inspection_periodic", template, [Guid.CreateVersion7()], D(2027, 4, 1), "months", 12);
        var unknown = await BodyAsync(await CreatePmAsync(e.X.AdminA, ghost), "unknown asset");
        Assert.Equal(unknown, await BodyAsync(await CreatePmAsync(bravo, input), "Bravo creates"));
        Assert.Equal(unknown, await BodyAsync(await CreatePmAsync(outPlanner.Client, input), "out-of-site creates"));
        Assert.Equal(0L, await fx.CountAsync(e.Org, "SELECT count(*) FROM app.pm_target WHERE asset_id = @a", ("a", pump)));

        await R9Calc.RefusedAsync(await CreatePmAsync(planner.Client, input), 422, BasisRequired, null, "NC1 in-site without a basis");
        input["basisKind"] = "manufacturer_recommendation";
        var created = await CreatePmAsync(planner.Client, input);
        Assert.True(created.StatusCode == HttpStatusCode.Created, $"NC2 in-site with a basis: {(int)created.StatusCode} {await created.Content.ReadAsStringAsync()}");
    }
}
