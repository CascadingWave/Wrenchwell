using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12; // Developer fix (R4 copy-in compile): R12Rec lives in Run12
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R4, FLT-45 (red first): the brake inspector qualification (type brake_inspector; basis cdl_air_brake_tests_passed offered; evidence
/// NOT relaxed for any basis), the requirement on the brake checklist template (subject checklist_template, assignment, warn: never blocks,
/// D6), and the work-order field responsible_brake_inspector (default the qualified assignee; naming an unqualified user warns with the D6
/// acknowledgment; event workorders.workorder.brake_inspector_set, F1221; idempotent on X-Client-Operation-Id). Seams G5, G6.
/// </summary>
public sealed class FleetR4Flt45Tests(TestDatabase fx)
{
    private sealed record Bw(Pi P, R2Pack.Person Marcel, R2Pack.Person Paul, R2Pack.Person Planner, Guid Field);

    private async Task<Bw> BrakeWorldAsync(string key, bool marcelQualified = true)
    {
        var p = await R4WorldAsync(fx, key);
        await MoveAsync(fx, p.W, At(2, 9, 9));
        var marcel = await TechAsync(fx, p.W, "Marcel");
        var paul = await TechAsync(fx, p.W, "Paul");
        if (marcelQualified) await QualifyAsync(fx, p.W, marcel.Id, BrakeType);
        var planner = await AssignerAsync(fx, p.W);
        return new Bw(p, marcel, paul, planner, await ResponsibleFieldAsync(fx, p.Org));
    }

    [Fact] // FLT-45-AC1: Dana saves for Marcel a "Brake inspector" qualification with basis cdl_air_brake_tests_passed, both ticks, the assessor, 5 February and the evidence: stored as entered; without the evidence file it is 422 qualification_basis_incomplete "Attach the evidence document" (not relaxed)
    public async Task FLT45_AC1_GivenCdlBasis_WhenSavedWithAndWithoutEvidence_ThenEvidenceStillRequired()
    {
        var b = await BrakeWorldAsync("45a1", marcelQualified: false);
        var type = await QualTypeIdAsync(fx, b.P.Org, BrakeType);
        var data = QualData(type, Basis("cdl_air_brake_tests_passed"), BrakeTicks());
        await RefusedAsync(await SaveQualAsync(b.P.Dana, b.Marcel.Id, data, withFile: false), 422, BasisIncomplete, "CDL basis without evidence", AttachEvidence);
        Assert.Equal(0L, await QualRowsAsync(fx, b.P.Org, b.Marcel.Id));
        var id = R9Calc.Id(await R12Rec.CreatedAsync(await SaveQualAsync(b.P.Dana, b.Marcel.Id, data), "CDL basis with evidence"));
        var text = (await R9Calc.OkAsync(await b.P.Dana.GetAsync(QualPath(id)), "GET qualification")).ToJsonString();
        Assert.Contains("cdl_air_brake_tests_passed", text, StringComparison.Ordinal);
        Assert.Contains("understands_task", text, StringComparison.Ordinal);
    }

    [Fact] // FLT-45-AC2: a brake work order assigned to Marcel (current brake_inspector) shows responsible_brake_inspector Marcel, the requirement list shows brake_inspector held, and workorders.workorder.brake_inspector_set was written when the default was applied
    public async Task FLT45_AC2_GivenQualifiedAssignee_WhenAssigned_ThenDefaultResponsibleInspector()
    {
        var b = await BrakeWorldAsync("45a2");
        var wo = await BrakeOrderAsync(fx, b.P.W, b.P.Trk101);
        await MoveAsync(fx, b.P.W, At(3, 2, 9));
        await R3bQa.AssignOkAsync(b.Planner.Client, wo, [b.Marcel.Id]);
        Assert.Contains(b.Marcel.Id.ToString(), await FieldValueAsync(fx, b.P.Org, b.Field, wo), StringComparison.OrdinalIgnoreCase);
        var reqs = await R9Calc.OkAsync(await b.Planner.Client.GetAsync(WoQualPath(wo)), "GET qualification requirements");
        var brakeType = await QualTypeIdAsync(fx, b.P.Org, BrakeType);
        Assert.Contains(brakeType.ToString(), reqs.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(b.Marcel.Id.ToString(), reqs.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await AuditAboutAsync(fx, b.P.Org, BrakeInspectorSet, wo));
    }

    [Fact] // FLT-45-AC3 (negative path, D6): assigning Paul (no brake_inspector) without an acknowledgment answers 409 qualification_warning naming the type (missing); with the reason it succeeds and records qualification.warning_overridden; no call answers qualification_required
    public async Task FLT45_AC3_GivenUnqualifiedTech_WhenAssigned_ThenWarnsNeverBlocks()
    {
        var b = await BrakeWorldAsync("45a3");
        var wo = await BrakeOrderAsync(fx, b.P.W, b.P.Trk101, "WO-2027-0413 Slack adjuster");
        var first = await R3bQa.AssignAsync(b.Planner.Client, wo, [b.Paul.Id]);
        var text = await first.Content.ReadAsStringAsync();
        Assert.DoesNotContain(QualRequired, text, StringComparison.Ordinal);
        var warned = await WoQa.RefusedAsync(first, HttpStatusCode.Conflict, QualWarning, "assign Paul without acknowledging");
        Assert.Contains(R3bQa.Warnings(warned), x => (string?)x["status"] == "missing" && (string?)x["typeName"] == TypeName(BrakeType));
        var ok = await R3bQa.AssignAsync(b.Planner.Client, wo, [b.Paul.Id], ack: true, reason: "Only tech on shift; Marcel reviews the brake work");
        Assert.DoesNotContain(QualRequired, await ok.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.True(ok.IsSuccessStatusCode, $"the acknowledged assignment succeeds: {(int)ok.StatusCode}");
        Assert.Equal(1L, await R3bQa.OverridesAsync(fx, b.P.Org, b.Paul.Id, wo));
    }

    [Fact] // FLT-45-AC4: the requirement sits on brake work only: assigning Paul to an oil change order of the same vehicle (no brake template step) returns no qualification warning
    public async Task FLT45_AC4_GivenOilChange_WhenUnqualifiedAssigned_ThenNoWarning()
    {
        var b = await BrakeWorldAsync("45a4");
        var oil = await ApprovedOrderAsync(fx, b.P.W, b.P.Trk101, "OC-2027-0090 Oil change");
        var res = await R3bQa.AssignAsync(b.Planner.Client, oil, [b.Paul.Id]);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"assigned without a warning: {(int)res.StatusCode} {body}");
        Assert.DoesNotContain(TypeName(BrakeType), body, StringComparison.Ordinal);
        Assert.Equal(0L, await R3bQa.OverridesAsync(fx, b.P.Org, b.Paul.Id, oil));
    }

    [Fact] // FLT-45-AC4 (data): the shipped brake requirement row is bound to the brake checklist template (subject_kind checklist_template), not to the vehicle asset class
    public async Task FLT45_AC4_GivenProvisionedRequirement_WhenRead_ThenOnChecklistTemplate()
    {
        var b = await BrakeWorldAsync("45a4d", marcelQualified: false);
        var template = await ChecklistAsync(fx, b.P.Org, BrakeTemplate);
        var brakeType = await QualTypeIdAsync(fx, b.P.Org, BrakeType);
        Assert.Equal(1L, await fx.CountAsync(b.P.Org, """
            SELECT count(*) FROM app.qualification_requirement WHERE subject_kind = 'checklist_template' AND subject_id = @t AND qualification_type_id = @q AND retired_at IS NULL
            AND enforcement = 'warn'
            """, ("t", template), ("q", brakeType)));
        Assert.Equal(0L, await fx.CountAsync(b.P.Org, "SELECT count(*) FROM app.qualification_requirement WHERE subject_kind = 'asset_class' AND subject_id = @c AND qualification_type_id = @q",
            ("c", b.P.W.VehicleClass), ("q", brakeType)));
    }

    [Fact] // FLT-45-AC5: Bravo's administrator and the Alpha administrator limited to Depot South get the unknown-record 404 body on GET /work-orders/{id}/qualification-requirements and see no requirement rows
    public async Task FLT45_AC5_GivenOtherOrgOrOutOfSite_WhenRequirementsRead_ThenSame404()
    {
        var b = await BrakeWorldAsync("45a5");
        var wo = await BrakeOrderAsync(fx, b.P.W, b.P.Trk101);
        var bravo = await F2.BravoFleetAsync(fx, b.P.W, "45a5");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (b.P.X.OutOfSite, "Depot South only") })
            await SameNotFoundAsync(() => c.GetAsync(WoQualPath(Guid.CreateVersion7())), () => c.GetAsync(WoQualPath(wo)), who);
    }

    [Fact] // FLT-45-AC5 negative controls: NC1 the Alpha planner at Depot North reads the requirements (200); NC2 the same planner names Marcel in the field (200)
    public async Task FLT45_AC5_NC_GivenAlphaPlanner_WhenReadAndEdit_ThenServed()
    {
        var b = await BrakeWorldAsync("45a5n");
        var wo = await BrakeOrderAsync(fx, b.P.W, b.P.Trk101);
        await R9Calc.OkAsync(await b.Planner.Client.GetAsync(WoQualPath(wo)), "NC1 requirements");
        await R9Calc.OkAsync(await NameInspectorAsync(b.Planner.Client, wo, b.Field, b.Marcel.Id, ack: false, reason: null), "NC2 name Marcel");
    }

    [Fact] // FLT-45-AC6: changing responsible_brake_inspector from Marcel to Paul with the override reason and operation id 5b0c-77 writes one brake_inspector_set row (old, new, reason, actor kind) with the field change; the retry with the same operation id replays and writes no second row
    public async Task FLT45_AC6_GivenOverrideChange_WhenRetried_ThenOneAuditRow()
    {
        var b = await BrakeWorldAsync("45a6");
        var wo = await BrakeOrderAsync(fx, b.P.W, b.P.Trk101);
        await R9Calc.OkAsync(await NameInspectorAsync(b.Planner.Client, wo, b.Field, b.Marcel.Id, ack: false, reason: null), "name Marcel");
        var before = await AuditAboutAsync(fx, b.P.Org, BrakeInspectorSet, wo);
        var unacked = await NameInspectorAsync(b.Planner.Client, wo, b.Field, b.Paul.Id, ack: false, reason: null);
        await RefusedAsync(unacked, 409, QualWarning, "name Paul without the acknowledgment");
        const string Reason = "Marcel on leave; Paul named with the shop lead's review";
        var op = "5b0c-77-" + Guid.NewGuid().ToString("N")[..8];
        var rv = (int)(await WoQa.ViewAsync(b.Planner.Client, wo))["rowVersion"]!;
        var firstRes = await NameInspectorAsync(b.Planner.Client, wo, b.Field, b.Paul.Id, ack: true, reason: Reason, op: op, rowVersion: rv);
        var first = await R9Calc.OkAsync(firstRes, "name Paul with the reason");
        var retry = await R9Calc.OkAsync(await NameInspectorAsync(b.Planner.Client, wo, b.Field, b.Paul.Id, ack: true, reason: Reason, op: op, rowVersion: rv), "retry");
        Assert.Equal(R9Calc.S(first, "rowVersion"), R9Calc.S(retry, "rowVersion"));
        Assert.Equal(before + 1, await AuditAboutAsync(fx, b.P.Org, BrakeInspectorSet, wo));
        var payload = await PayloadAsync(fx, b.P.Org, BrakeInspectorSet, wo);
        foreach (var t in new[] { b.Marcel.Id.ToString(), b.Paul.Id.ToString(), Reason }) Assert.Contains(t, payload, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(b.Paul.Id.ToString(), await FieldValueAsync(fx, b.P.Org, b.Field, wo), StringComparison.OrdinalIgnoreCase);
    }
}
