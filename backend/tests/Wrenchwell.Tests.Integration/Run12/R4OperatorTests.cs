using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R4 (QA17, red first): people and basis - SAF-36 truck operator evaluation (cap as pack data, check-out warning, refresher triggers),
/// SAF-09 authorized-repairer warning, SAF-05 process-critical inspection basis and out-of-limit readings (Functional Spec Safety R4 sections
/// 2, 4, 5; Addendum S7, S9, S14, S19, S22, S27, S38; forks F505, F512, F540). Contract: R12EquipSupport.cs E1, E7, E9 to E11, E13. Isolation
/// (SAF-36-AC5, SAF-09-AC4, SAF-05-AC5) is in Run12SafetyR4IsolationTests. Red today: no validity cap or evaluated_on in the service, no
/// check-out warning, no refresher type, no asset_flag requirement on assignment, no PM basis, no out_of_service range action.
/// </summary>
public sealed class R4OperatorTests(TestDatabase fx)
{
    private static readonly string[] HolderVerbs = ["assets.view", "custody.view", "custody.create", "checklists.execute"];
    private static readonly string[] EvaluatorVerbs = ["reviews.view", "reviews.approve", "qualifications.view", "qualifications.create", "pack_records.view"];

    // ============================================================================ SAF-36

    private async Task<(Eq E, Guid Type, R2Pack.Person Luc, R2Pack.Person Nadia)> OperatorWorldAsync(string key, DateTimeOffset at)
    {
        var e = await WorldAsync(fx, key, at);
        var type = await QualTypeAsync(fx, e.Org, TruckOperator);
        var luc = await R4P.PersonAsync(fx, e.X, "Luc", [e.Site], HolderVerbs);
        var nadia = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Technician, "Nadia", e.Site);
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(e.X.AdminA, Evaluator, nadia.Id, e.Site, "Nadia evaluates truck operators at Plant 1"), "Truck Operator evaluator for Nadia");
        return (e, type, luc, nadia);
    }

    [Fact] // SAF-36-AC1: training 2027-01-20, evaluation 2027-02-10 by Nadia, no expiry -> evaluated_on stored, expires 2030-02-10 (36 months, pack data), reminder at the pack lead (60 days: 2029-12-12, not 2029-12-11)
    public async Task SAF36_AC1_GivenEvaluationWithoutExpiry_WhenRecorded_ThenDefaultExpiryAndPackLeadReminder()
    {
        var (e, type, luc, nadia) = await OperatorWorldAsync("36ac1", Chi(2027, 2, 10, 9));
        Assert.Equal(36, ShippedQualificationType(TruckOperator).GetProperty("max_validity_months").GetInt32()); // pack data, never a core literal
        var q = await R4P.AddQualOkAsync(nadia.Client, luc.Id, QualBody(type, "2027-01-20", "2027-02-10", null, assessor: nadia.Id, scopeKind: "asset_class", scopeRef: e.Truck), "Nadia records the evaluation");
        var row = await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, "SELECT issued_on::text, evaluated_on::text, expires_on::text, assessor_user_id::text FROM app.qualification WHERE id = @q", ("q", q)));
        Assert.Equal([$"2027-01-20|2027-02-10|2030-02-10|{nadia.Id}"], row);

        await JobAsync("QualificationExpiringJobs", e.Org, Chi(2029, 12, 11, 9));
        Assert.Equal(0L, await R4P.NoticesAsync(fx, e.Org, "qualification_expiring", luc.Id));
        await JobAsync("QualificationExpiringJobs", e.Org, Chi(2029, 12, 12, 9));
        Assert.Equal(1L, await R4P.NoticesAsync(fx, e.Org, "qualification_expiring", luc.Id));
    }

    [Fact] // SAF-36-AC2: expiry 2030-03-01 -> 422 qualification_validity_exceeds_maximum (text), nothing written, no audit row; without an evaluation date under the capped type -> 422
    public async Task SAF36_AC2_GivenExpiryBeyondCap_WhenSaved_ThenRefusedNothingWritten()
    {
        var (e, type, luc, nadia) = await OperatorWorldAsync("36ac2", Chi(2027, 2, 10, 9));
        var seq = await R12Rec.SeqAsync(fx, e.Org);
        await R9Calc.RefusedAsync(await R4P.AddQualAsync(nadia.Client, luc.Id, QualBody(type, "2027-01-20", "2027-02-10", "2030-03-01")), 422, ExceedsMaximum, ExceedsText, "expiry beyond the cap");
        await R9Calc.RefusedAsync(await R4P.AddQualAsync(nadia.Client, luc.Id, QualBody(type, "2027-01-20", null, "2029-01-01")), 422, null, null, "no evaluation date under the capped type");
        Assert.Equal(0L, await fx.CountAsync(e.Org, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", luc.Id)));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, e.Org, seq));
    }

    [Fact] // SAF-36-AC3: Luc's evaluation expired 2027-02-28; check-out of T-014 on 2027-03-15 -> 409 qualification_warning, then with the reason 201, one warning row carrying the reason (never a block)
    public async Task SAF36_AC3_GivenExpiredOperator_WhenCheckingOut_ThenWarningThenSuccess()
    {
        var (e, type, luc, _) = await OperatorWorldAsync("36ac3", Chi(2027, 2, 1, 9));
        await fx.MakePortableAsync(e.Org, e.Truck);
        var truck = await AssetAsync(fx, e, e.Truck, "Truck T-014", "T014");
        await HoldsAsync(e.X.AdminA, luc.Id, type, "2024-03-01", "2027-02-28", evaluated: "2024-03-01");
        Now = Chi(2027, 3, 15, 7);
        var warned = await R9Calc.RefusedAsync(await CheckOutAsync(luc.Client, truck, luc.Id, null), 409, QualificationWarning, null, "check-out without a reason");
        Assert.Contains("warnings", warned, StringComparison.Ordinal);
        const string reason = "Supervisor approved, evaluation booked 2027-03-18";
        var ok = await CheckOutAsync(luc.Client, truck, luc.Id, reason);
        Assert.True(ok.StatusCode == HttpStatusCode.Created, $"check-out with the reason: {(int)ok.StatusCode} {await ok.Content.ReadAsStringAsync()}");
        var rows = await fx.CountAsync(e.Org, """
            SELECT count(*) FROM audit.audit_event WHERE action IN (@a, @b) AND (coalesce(reason, '') || coalesce(new_value::text, '')) LIKE '%' || @r || '%'
            """, ("a", OperatorWarned), ("b", WarningShown), ("r", reason));
        Assert.Equal(1L, rows);
    }

    [Fact] // SAF-36-AC4: a trigger "assignment to a different type of truck" for Luc on N-002 (2027-04-05) -> exactly one review task; completed by Nadia 2027-04-12 -> a training qualification scoped to the narrow-aisle class, dated 2027-04-12
    public async Task SAF36_AC4_GivenRefresherTrigger_WhenTaskCompleted_ThenTrainingRecord()
    {
        var e = await WorldAsync(fx, "36ac4", Chi(2027, 4, 5, 9));
        var luc = await R4P.PersonAsync(fx, e.X, "Luc", [e.Site], HolderVerbs);
        var nadia = await R4P.PersonAsync(fx, e.X, "Nadia", [e.Site], EvaluatorVerbs);
        // B18 set-up fix (disclosed): the refresher task is assigned to the Truck Operator evaluator role template (S22), so Nadia holds a role
        // made from it at Plant 1 (as OperatorWorldAsync does); only its holders see and complete the task (F511)
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(e.X.AdminA, Evaluator, nadia.Id, e.Site, "Nadia evaluates truck operators at Plant 1"), "Truck Operator evaluator for Nadia");
        var narrow = await fx.ClassAsync(e.Org, "Narrow-aisle truck " + Hex(4));
        var n002 = await AssetAsync(fx, e, narrow, "Narrow-aisle truck N-002", "N002");
        var fields = new Dictionary<string, object?>
        {
            ["operator"] = luc.Id.ToString(), ["trigger"] = "different_truck_type", ["truck"] = n002.ToString(), ["occurred_on"] = "2027-04-05", ["note"] = "Moved to the narrow-aisle fleet",
        };
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await R2Pack.CreateAsync(e.X.AdminA, R2Pack.RecordBody(Refresher, e.Site, "Refresher LUC-01", fields, n002)), "record the trigger"));
        await StarterAsync(e.Org, Now);
        await StarterAsync(e.Org, Now); // a second run creates nothing more
        var tasks = await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.review_task WHERE subject_id = @r", ("r", rec)));
        Assert.True(tasks.Count == 1, $"exactly one retraining task for the trigger record, found {tasks.Count}");

        Now = Chi(2027, 4, 12, 10);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(nadia.Client, $"{ReviewTasks}/{tasks[0]}/complete", new { outcome = "Retrained and evaluated on the narrow-aisle truck" }), "Nadia completes the task");
        var q = await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, "SELECT scope_kind, scope_ref_id::text, issued_on::text FROM app.qualification WHERE user_id = @u", ("u", luc.Id)));
        Assert.Equal([$"asset_class|{narrow}|2027-04-12"], q);
    }

    [Theory] // SAF-36-AC6 / S27: an AI service account and a rule creating a Truck operator qualification -> named, audited refusal, no row
    [InlineData(ActorKind.Ai, "ai", "ai")]
    [InlineData(ActorKind.Rule, "rule", "rule")]
    public async Task SAF36_AC6_GivenNonPerson_WhenRecordsEvaluation_ThenPersonOnly(ActorKind kind, string source, string dbKind)
    {
        var (e, type, luc, nadia) = await OperatorWorldAsync("36ac6" + source, Chi(2027, 2, 10, 9));
        var seq = await R12Rec.SeqAsync(fx, e.Org);
        var ex = await R12Rec.InvokeAsync(e.Org, kind, nadia.Id, source, "QualificationService", "AddAsync",
            new { qualificationTypeId = type, issuedOn = "2027-01-20", evaluatedOn = "2027-02-10", verified = true, assessorUserId = nadia.Id }, [luc.Id]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} records an evaluation: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, e.Org, seq, dbKind, source + " records an evaluation");
        Assert.Equal(0L, await fx.CountAsync(e.Org, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", luc.Id)));
    }

    // ============================================================================ SAF-09

    private sealed record Repair(Eq E, Guid Pump, Guid Type, R2Pack.Person Hugo, R2Pack.Person Mireille);

    /// <summary>PMP-220 flagged safety.authorized_repair_only by administrator A on 2027-02-01; Hugo (Planner) assigns; Mireille (Technician) lacks the qualification.</summary>
    private async Task<Repair> RepairAsync(string key)
    {
        var e = await WorldAsync(fx, key, Chi(2027, 2, 1, 9));
        var pump = await AssetAsync(fx, e, await fx.ClassAsync(e.Org, "Pump " + Hex(4)), "Pump PMP-220", "PMP220");
        await R9Calc.OkAsync(await FlagAsync(e.X.AdminA, pump, RepairFlag), "flag authorized repair only");
        var hugo = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Planner, "Hugo", e.Site);
        var mireille = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Technician, "Mireille", e.Site);
        Now = Chi(2027, 3, 15, 9);
        return new Repair(e, pump, await QualTypeAsync(fx, e.Org, AuthorizedRepairer), hugo, mireille);
    }

    [Fact] // SAF-09-AC1: 409 qualification_warning, then with the reason 200; the order shows the warning to Mireille; one acknowledgment event with user, reason, requirement
    public async Task SAF09_AC1_GivenFlaggedAssetAndUnqualifiedTech_WhenAssigned_ThenWarningThenLoggedOverride()
    {
        var r = await RepairAsync("09ac1");
        var wo = await R12Proc.OrderOnAsync(fx, r.E.X, r.Pump, "WO-5531 seal leak");
        await R9Calc.RefusedAsync(await R12Proc.AssignAsync(r.Hugo.Client, wo, r.Mireille.Id), 409, QualificationWarning, null, "first assignment");
        const string reason = "Only tech on shift, supervisor aware";
        await R9Calc.OkAsync(await R12Proc.AssignAsync(r.Hugo.Client, wo, r.Mireille.Id, ack: true, reason: reason), "assignment with the reason");
        var shown = await R9Calc.OkAsync(await r.Mireille.Client.GetAsync($"{WorkOrders}/{wo}/qualification-requirements"), "Mireille reads the order's requirements");
        Assert.Contains(AuthorizedRepairerName(), shown.ToJsonString(), StringComparison.Ordinal);
        var rows = await fx.CountAsync(r.E.Org, """
            SELECT count(*) FROM audit.audit_event WHERE action IN (@a, @b) AND (coalesce(reason, '') || coalesce(new_value::text, '')) LIKE '%' || @r || '%'
              AND new_value::text LIKE '%' || @u || '%'
            """, ("a", AssignAck), ("b", WarningAck), ("r", reason), ("u", r.Mireille.Id.ToString()));
        Assert.Equal(1L, rows);
    }

    private static string AuthorizedRepairerName() =>
        ShippedQualificationType(AuthorizedRepairer).GetProperty("name").GetString()!;

    [Fact] // SAF-09-AC2: a holder (effective 2026-11-01) gets no warning and no acknowledgment event; a holder expired 2027-02-28 is warned on 2027-03-15
    public async Task SAF09_AC2_GivenHolder_WhenAssigned_ThenNoWarningExpiredHolderWarned()
    {
        var r = await RepairAsync("09ac2");
        var etienne = await R4P.BaselineAsync(fx, r.E.X, BaselineRoles.Technician, "Etienne", r.E.Site);
        var expired = await R4P.BaselineAsync(fx, r.E.X, BaselineRoles.Technician, "Odile", r.E.Site);
        await HoldsAsync(r.E.X.AdminA, etienne.Id, r.Type, "2026-11-01", "2029-11-01");
        await HoldsAsync(r.E.X.AdminA, expired.Id, r.Type, "2025-03-01", "2027-02-28");
        var wo = await R12Proc.OrderOnAsync(fx, r.E.X, r.Pump, "WO-5532");
        await R9Calc.OkAsync(await R12Proc.AssignAsync(r.Hugo.Client, wo, etienne.Id), "the holder is assigned without a warning");
        Assert.Equal(0L, await AuditAsync(fx, r.E.Org, AssignAck) + await AuditAsync(fx, r.E.Org, WarningAck));
        var wo2 = await R12Proc.OrderOnAsync(fx, r.E.X, r.Pump, "WO-5533");
        await R9Calc.RefusedAsync(await R12Proc.AssignAsync(r.Hugo.Client, wo2, expired.Id), 409, QualificationWarning, null, "the expired holder is warned");
    }

    [Theory] // SAF-09-AC3 / SAF-05-AC4 / S7: an import row and an AI service account setting the protected flag are refused (assets.packflag.refused with the actor kind, nothing set); a person succeeds
    [InlineData("safety.authorized_repair_only")]
    [InlineData("safety.process_critical")]
    public async Task SAF09_AC3_GivenImportOrAi_WhenSettingProtectedFlag_ThenRefusedPersonSucceeds(string flag)
    {
        var e = await WorldAsync(fx, "09ac3" + flag[7..12], Chi(2027, 2, 1, 9));
        var pump = await AssetAsync(fx, e, await fx.ClassAsync(e.Org, "Pump " + Hex(4)), "Pump PMP-221", "PMP221");
        foreach (var (kind, source, dbKind) in new[] { (ActorKind.User, "import_batch", "user"), (ActorKind.Ai, "ai", "ai") })
        {
            var ex = await R12Rec.InvokeAsync(e.Org, kind, kind == ActorKind.User ? e.X.AdminAId : Guid.CreateVersion7(), source, "AssetService", "SetPackFlagAsync",
                new { code = flag, note = "Nightly import row 14" }, [pump]);
            Assert.True(ex is CodedException { Status: 403 }, $"{source} sets {flag}: {R12Rec.Show(ex)}");
            Assert.True(await fx.CountAsync(e.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e AND actor_kind = @k", ("a", PackFlagRefused), ("e", pump), ("k", dbKind)) >= 1,
                $"{PackFlagRefused} with actor kind {dbKind}");
        }

        Assert.Equal(0L, await fx.CountAsync(e.Org, "SELECT count(*) FROM app.asset_pack_flag WHERE asset_id = @a", ("a", pump)));
        await R9Calc.OkAsync(await FlagAsync(e.X.AdminA, pump, flag), "a permitted person sets the flag");
    }

    [Fact] // SAF-09-AC5: the same assignment twice with one key -> one assignment and one acknowledgment event; never refused for the missing qualification
    public async Task SAF09_AC5_GivenRepeatedAcknowledgedAssignment_WhenSent_ThenOneAssignmentOneEvent()
    {
        var r = await RepairAsync("09ac5");
        var wo = await R12Proc.OrderOnAsync(fx, r.E.X, r.Pump, "WO-5534");
        const string op = "0192f0cc-0900-7000-8000-000000000001";
        const string reason = "Only tech on shift, supervisor aware";
        var body = new { userIds = new[] { r.Mireille.Id }, teamId = (Guid?)null, acknowledgeWarnings = true, reason };
        var a = await R9Calc.OpPostAsync(r.Hugo.Client, $"{WorkOrders}/{wo}/assignments", body, op);
        var b = await R9Calc.OpPostAsync(r.Hugo.Client, $"{WorkOrders}/{wo}/assignments", body, op);
        Assert.True(a.IsSuccessStatusCode && b.IsSuccessStatusCode, $"never refused: {(int)a.StatusCode}/{(int)b.StatusCode}");
        Assert.Equal(1L, await fx.CountAsync(r.E.Org, "SELECT count(*) FROM app.work_order_assignment WHERE work_order_id = @w", ("w", wo)));
        Assert.Equal(1L, await AuditAsync(fx, r.E.Org, AssignAck) + await AuditAsync(fx, r.E.Org, WarningAck));
    }

    // ============================================================================ SAF-05

    private async Task<(Eq E, Guid Pump, Guid Template)> CriticalAsync(string key, bool flag = true)
    {
        var e = await WorldAsync(fx, key, Chi(2027, 2, 1, 9));
        var pump = await AssetAsync(fx, e, await fx.ClassAsync(e.Org, "Reactor feed pump " + Hex(4)), "Reactor feed pump PMP-301", "PMP301");
        if (flag) await R9Calc.OkAsync(await FlagAsync(e.X.AdminA, pump, CriticalFlag), "a person flags process critical");
        var (template, _) = await R4aQa.PublishedAsync(e.X.AdminA, R4aQa.Unique("Seal inspection"), [R4aQa.Step("check", "Seal dry")], kind: "inspection");
        Now = Chi(2027, 3, 10, 9);
        return (e, pump, template);
    }

    private async Task<Dictionary<string, object?>> InspectionPmAsync(Eq e, Guid pump, Guid template, string? basis, string? note)
    {
        var input = await PmInputAsync(fx, e, "Seal inspection", "inspection_periodic", template, [pump], D(2027, 4, 1), "months", 12);
        input["basisKind"] = basis;
        input["basisNote"] = note;
        return input;
    }

    [Fact] // SAF-05-AC1: no basis on the flagged pump -> 422 basis_required; manufacturer_recommendation saves and the version row stores it
    public async Task SAF05_AC1_GivenFlaggedAsset_WhenPmWithoutBasis_ThenRequiredThenSavedWithBasis()
    {
        var (e, pump, template) = await CriticalAsync("05ac1");
        await R9Calc.RefusedAsync(await CreatePmAsync(e.X.AdminA, await InspectionPmAsync(e, pump, template, null, null)), 422, BasisRequired, null, "no basis");
        var pm = R9Calc.Id(await R9Calc.OkAsync(await CreatePmAsync(e.X.AdminA, await InspectionPmAsync(e, pump, template, "manufacturer_recommendation", null)), "with a basis"));
        Assert.Equal("manufacturer_recommendation", await fx.AsAppAsync(e.Org, c => Sql.ScalarAsync<string>(c, "SELECT basis_kind FROM app.pm_schedule WHERE id = @p", ("p", pm))));
        await R9Calc.OkAsync(await R2Pm.ActivateAsync(e.X.AdminA, pm), "activate");
        var snap = await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, "SELECT to_jsonb(v)::text FROM app.pm_schedule_version v WHERE pm_schedule_id = @p", ("p", pm)));
        Assert.True(snap.Count >= 1 && snap.All(s => s.Contains("manufacturer_recommendation", StringComparison.Ordinal)), $"the version row stores the basis: {string.Join(" || ", snap)}");
    }

    [Fact] // SAF-05-AC2: operating_experience with an empty note (12 -> 6 months) -> 422 basis_note_required; with "Seal wear found at 8 months in 2026 audit" it saves
    public async Task SAF05_AC2_GivenOperatingExperience_WhenNoNote_ThenNoteRequiredThenSaved()
    {
        var (e, pump, template) = await CriticalAsync("05ac2");
        var pm = R9Calc.Id(await R9Calc.OkAsync(await CreatePmAsync(e.X.AdminA, await InspectionPmAsync(e, pump, template, "manufacturer_recommendation", null)), "the PM"));
        void Change(Dictionary<string, object?> i, string? note)
        {
            i["basisKind"] = "operating_experience";
            i["basisNote"] = note;
            R2Pm.CalendarOf(R2Pm.Triggers(i)[0])["intervalN"] = 6;
        }

        await R9Calc.RefusedAsync(await R2Pm.EditAsync(e.X.AdminA, pm, i => Change(i, "")), 422, BasisNoteRequired, null, "operating experience without a note");
        await R9Calc.OkAsync(await R2Pm.EditAsync(e.X.AdminA, pm, i => Change(i, "Seal wear found at 8 months in 2026 audit")), "with the note");
        Assert.Equal("operating_experience|Seal wear found at 8 months in 2026 audit",
            Assert.Single(await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, "SELECT basis_kind, basis_note FROM app.pm_schedule WHERE id = @p", ("p", pm)))));
    }

    [Fact] // SAF-05-AC3: 5.1 mm outside 0 to 4.5 mm (on_out_of_range out_of_service) on 2027-03-22 14:05 -> one follow-up, PMP-301 out of service "Reading 5.1 mm outside 0 to 4.5 mm", range_actioned and set_by_check (step_limit) together
    public async Task SAF05_AC3_GivenOutOfLimitReading_WhenRecorded_ThenFollowUpAndOutOfService()
    {
        var (e, pump, _) = await CriticalAsync("05ac3");
        var mm = await R5.ListValueAsync(fx, e.X, "Meter unit", "mm", "mm");
        await R4aQa.PublishedAsync(e.X.AdminA, R4aQa.Unique("Shaft play check"), [R6Q.NumberStep("Shaft play", mm, null, "out_of_service", 0m, 4.5m)], attachments: [R4aQa.Attach("asset", pump, true)]);
        var wo = await OrderAsync(fx, e, pump, "Shaft play check PMP-301");
        await R6Q.StartAsync(e.X.AdminA, wo);
        Now = Chi(2027, 3, 22, 14, 5);
        var step = await StepAsync(fx, e.Org, wo, "Shaft play");
        await R9Calc.OkAsync(await R6Q.RecordStepAsync(e.X.AdminA, wo, step, "done", value: "5.1"), "record 5.1 mm");
        var followUp = await FollowUpAsync(fx, e.Org, wo);
        Assert.True(followUp is not null, "one follow-up order");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, e.Org, pump));
        Assert.Equal([$"step_limit|{followUp}|Reading 5.1 mm outside 0 to 4.5 mm|{e.X.AdminAId}"], await OosEventsAsync(fx, e.Org, pump));
        Assert.Equal(1L, await AuditAsync(fx, e.Org, RangeActioned, step));
        Assert.Contains("step_limit", Assert.Single(await R9Calc.AuditPayloadsAsync(fx, e.Org, OosByCheck, pump)), StringComparison.Ordinal);
    }

    [Fact] // SAF-05-AC3 / atomic: under a failing set_by_check audit writer the reading, the follow-up and the status change all roll back
    public async Task SAF05_AC3_GivenFailingAudit_WhenOutOfLimitRecorded_ThenNothingChanges()
    {
        var (e, pump, _) = await CriticalAsync("05ac3b");
        var mm = await R5.ListValueAsync(fx, e.X, "Meter unit", "mm", "mm");
        await R4aQa.PublishedAsync(e.X.AdminA, R4aQa.Unique("Shaft play check"), [R6Q.NumberStep("Shaft play", mm, null, "out_of_service", 0m, 4.5m)], attachments: [R4aQa.Attach("asset", pump, true)]);
        var wo = await OrderAsync(fx, e, pump, "Shaft play check PMP-301");
        await R6Q.StartAsync(e.X.AdminA, wo);
        var step = await StepAsync(fx, e.Org, wo, "Shaft play");
        var res = await R9Calc.WithAuditRefusedAsync(fx, e.Org, OosByCheck, () => R6Q.RecordStepAsync(e.X.AdminA, wo, step, "done", value: "5.1"));
        Assert.False(res.IsSuccessStatusCode, $"the reading fails with the audit writer: {(int)res.StatusCode}");
        Assert.Null(await FollowUpAsync(fx, e.Org, wo));
        Assert.Equal("in_service", await AssetStatusAsync(fx, e.Org, pump));
        Assert.Equal(0L, await AuditAsync(fx, e.Org, RangeActioned, step));
    }

    [Fact] // SAF-05-AC6: three basis-less inspection PMs on PMP-303, the flag set 2027-04-01 -> PMs keep running, one basis_missing_flagged listing the three; a replay with the same key adds none
    public async Task SAF05_AC6_GivenBasislessPms_WhenFlagSet_ThenOneNoticeAndPmsKeepRunning()
    {
        var (e, pump, template) = await CriticalAsync("05ac6", flag: false);
        var pms = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var pm = R9Calc.Id(await R9Calc.OkAsync(await CreatePmAsync(e.X.AdminA, await InspectionPmAsync(e, pump, template, null, null)), $"PM {i + 1}"));
            await R9Calc.OkAsync(await R2Pm.ActivateAsync(e.X.AdminA, pm), "activate");
            pms.Add(pm);
        }

        Now = Chi(2027, 4, 1, 9);
        const string op = "0192f0ff-0500-7000-8000-000000000001";
        await R9Calc.OkAsync(await FlagAsync(e.X.AdminA, pump, CriticalFlag, op), "a person sets process critical");
        await FlagAsync(e.X.AdminA, pump, CriticalFlag, op);
        var payloads = await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, "SELECT coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a", ("a", BasisMissing)));
        Assert.True(payloads.Count == 1, $"one {BasisMissing}, found {payloads.Count}");
        foreach (var pm in pms) Assert.Contains(pm.ToString(), payloads[0], StringComparison.Ordinal);
        var states = await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, "SELECT state FROM app.pm_schedule WHERE id = ANY(@p)", ("p", pms.ToArray())));
        Assert.All(states, s => Assert.Equal("active", s));
    }
}
