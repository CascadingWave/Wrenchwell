using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Proc;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1d, the authorized-employee warning (SAF-35; Addendum S9, S15; F505, F540), red first, on the SHIPPED energy control pack (its two
/// requirement rows: authorized on the flagged asset and authorized on the procedure, mode warn, check_at assignment and start). Matching is
/// scope-aware (document, revision, role); at assignment the warning is the Run 3 pattern (409 qualification_warning until a reason is given,
/// then the assignment is saved: a warning, never a block, F540); at start the answer is 200 with warnings[]; every warning shown writes
/// identity.qualificationwarning.shown in its own transaction and is reportable. Contract: R12ProcSupport.cs P9. Fixed dates: start 2027-04-14
/// 08:10 Chicago; report range 2027-04-01 to 2027-04-30 (site-local).
/// </summary>
public sealed class R1AuthorizationWarningTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);

    private sealed record Warn(Lib L, Guid Doc, Guid Wo, R2Pack.Person Tom, R2Pack.Person Nina);

    /// <summary>LOTO-PRESS-3 revisions 1 to 3 approved, linked to Press 3; Press 3 flagged lockout required; Luis authorized on revision 3; Tom not recorded; Nina the planner; WO-1042 on Press 3.</summary>
    private async Task<Warn> SetupAsync(string key, bool luisAuthorized = true)
    {
        var l = await LibAsync(fx, key, Feb15);
        await FlagAsync(l.X.AdminA, l.Press3);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15, Mar1, Apr12);
        await R12Rec.CreatedAsync(await LinkAssetAsync(l.Marcus.Client, doc, l.Press3), "link LOTO-PRESS-3 to Press 3");
        if (luisAuthorized) await ScopedAsync(fx, l, l.Luis.Id, doc, 3, "authorized", "2027-04-12");
        var tom = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Technician, "Tom", l.X.South);
        var nina = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Planner, "Nina", l.X.South);
        Now = Apr13;
        var wo = await OrderOnAsync(fx, l.X, l.Press3, "WO-1042 replace platen seal");
        return new Warn(l, doc, wo, tom, nina);
    }

    private Task<long> ShownAsync(Warn w, string? checkAt = null) =>
        fx.CountAsync(w.L.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value::text LIKE '%' || @w || '%' AND (@c::text IS NULL OR new_value::text LIKE '%' || @c || '%')",
            ("a", WarningShown), ("w", w.Wo.ToString()), ("c", (object?)checkAt ?? DBNull.Value));

    private static string ReportPath(Guid site) => $"{ApiV1}/qualifications/warnings?siteId={site}&from=2027-04-01&to=2027-04-30";

    // ============================================================================ AC1

    [Fact] // SAF-35-AC1 (source acceptance) / F540: Nina assigns WO-1042 to Luis (authorized on revision 3): 200, no warning; to Tom: 409 qualification_warning "Tom ... is not recorded as authorized for LOTO-PRESS-3. Give a reason to assign anyway." (not_authorized); with the reason "Authorization record in paper binder, entering Friday" the assignment is saved and the override with the reason is audited
    public async Task SAF35_AC1_GivenAuthorizedAndNot_WhenAssigned_ThenNoWarningThenWarningThenSaved()
    {
        var w = await SetupAsync("p35-ac1");
        var luis = await AssignAsync(w.Nina.Client, w.Wo, w.L.Luis.Id);
        var luisText = await BodyAsync(luis);
        Assert.True(luis.StatusCode == HttpStatusCode.OK && !luisText.Contains(QualWarning, StringComparison.Ordinal), $"Luis: {(int)luis.StatusCode} {luisText}");

        var tom = await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id);
        var text = await R9Calc.RefusedAsync(tom, 409, QualWarning, "is not recorded as authorized for LOTO-PRESS-3. Give a reason to assign anyway.", "Tom without a reason");
        Assert.Contains(w.Tom.Name, text, StringComparison.Ordinal);
        Assert.Contains(NotAuthorized, text, StringComparison.Ordinal);
        await R9Calc.OkAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id, ack: true, reason: "Authorization record in paper binder, entering Friday"), "Tom with the reason");
        Assert.Equal(1L, await R3bQa.OverridesAsync(fx, w.L.X.Org, w.Tom.Id, w.Wo));
        Assert.Contains("Authorization record in paper binder, entering Friday", await R4P.AuditTextAsync(fx, w.L.X.Org, R4P.WarningOverridden, w.Tom.Id), StringComparison.Ordinal);
    }

    // ============================================================================ AC2

    [Fact] // SAF-35-AC2 / S15: Tom (assigned with the override) acknowledges and starts on 2027-04-14 08:10: 200 with warnings [not_authorized for LOTO-PRESS-3], the order in progress (never blocked), one identity.qualificationwarning.shown with check_at start
    public async Task SAF35_AC2_GivenTomAssigned_WhenStarts_Then200WithWarningAndShownRow()
    {
        var w = await SetupAsync("p35-ac2");
        await R9Calc.OkAsync(await MoveAsync(w.L.X.AdminA, w.Wo, "approve"), "approve");
        await R9Calc.OkAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id, ack: true, reason: "Authorization record in paper binder, entering Friday"), "assign Tom");
        Now = Apr14.AddMinutes(-5);
        await R9Calc.OkAsync(await AckAsync(w.Tom.Client, w.Wo), "Tom acknowledges the panel");
        Now = Apr14;
        var res = await MoveAsync(w.Tom.Client, w.Wo, "start");
        var body = await R9Calc.OkAsync(res, "Tom starts (never blocked)");
        Assert.Equal("in_progress", R9Calc.S(body, "status"));
        var warnings = body["warnings"] as JsonArray;
        Assert.True(warnings is not null && warnings.ToJsonString().Contains(NotAuthorized, StringComparison.Ordinal) && warnings.ToJsonString().Contains("LOTO-PRESS-3", StringComparison.Ordinal),
            $"the start answer carries warnings [not_authorized for LOTO-PRESS-3]: {body.ToJsonString()}");
        Assert.Equal(1L, await ShownAsync(w, "start"));
    }

    // ============================================================================ AC3

    [Fact] // SAF-35-AC3 / S9: Luis authorized on revision 1 only (flagged for revision 3) is matched with retraining_due "Retraining on revision 3 is due"; Ana authorized on LOTO-PRESS-5 (same type) is not_authorized for LOTO-PRESS-3
    public async Task SAF35_AC3_GivenOldRevisionAndOtherProcedure_WhenAssigned_ThenRetrainingDueAndNotAuthorized()
    {
        var l = await LibAsync(fx, "p35-ac3", Feb15);
        await FlagAsync(l.X.AdminA, l.Press3);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15);
        await ScopedAsync(fx, l, l.Luis.Id, doc, 1, "authorized", "2027-02-15");
        foreach (var at in new[] { Mar1, Apr12 })
        {
            Now = at.AddDays(-1);
            await DraftAsync(l, doc, "Next revision (QA)");
            Now = at;
            await R9Calc.OkAsync(await ApproveAsync(fx, l.Dana.Client, doc, Revisions(await ProcAsync(l.Marcus.Client, doc)).Max(r => (int)r["revisionNo"]!)), "approve the next revision");
        }

        await R12Rec.CreatedAsync(await LinkAssetAsync(l.Marcus.Client, doc, l.Press3), "link LOTO-PRESS-3");
        var (doc5, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-5", Apr12);
        var ana = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Technician, "Ana", l.X.South);
        await ScopedAsync(fx, l, ana.Id, doc5, 1, "authorized", "2027-04-12");
        Assert.Equal(3L, await fx.CountAsync(l.X.Org, "SELECT coalesce(max(retraining_for_revision), 0) FROM app.qualification WHERE user_id = @u", ("u", l.Luis.Id))); // set-up control
        Now = Apr13;
        var wo = await OrderOnAsync(fx, l.X, l.Press3);
        var nina = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Planner, "Nina", l.X.South);

        var luis = await R9Calc.RefusedAsync(await AssignAsync(nina.Client, wo, l.Luis.Id), 409, QualWarning, "Retraining on revision 3 is due", "Luis on revision 1");
        Assert.Contains(RetrainingDue, luis, StringComparison.Ordinal);
        Assert.DoesNotContain(NotAuthorized, luis, StringComparison.Ordinal);
        var anaText = await R9Calc.RefusedAsync(await AssignAsync(nina.Client, wo, ana.Id), 409, QualWarning, null, "Ana on another procedure");
        Assert.Contains(NotAuthorized, anaText, StringComparison.Ordinal);
        Assert.Contains("LOTO-PRESS-3", anaText, StringComparison.Ordinal);
    }

    // ============================================================================ AC4

    [Fact] // SAF-35-AC4: Press 9 flagged with no linked procedure: assigning its work order warns lockout_no_procedure "No procedure is linked to this lockout-required asset."; with a reason it is saved (never blocked)
    public async Task SAF35_AC4_GivenFlaggedAssetWithoutProcedure_WhenAssigned_ThenLockoutNoProcedureNeverBlocked()
    {
        var w = await SetupAsync("p35-ac4");
        var press9 = await R2Pack.AssetAsync(fx, w.L.X, w.L.X.South, "Press 9", "PR9");
        await FlagAsync(w.L.X.AdminA, press9);
        var wo = await OrderOnAsync(fx, w.L.X, press9, "WO-1099 press 9 guard");
        var text = await R9Calc.RefusedAsync(await AssignAsync(w.Nina.Client, wo, w.L.Luis.Id), 409, QualWarning, "No procedure is linked to this lockout-required asset.", "Press 9 order");
        Assert.Contains(LockoutNoProcedure, text, StringComparison.Ordinal);
        await R9Calc.OkAsync(await AssignAsync(w.Nina.Client, wo, w.L.Luis.Id, ack: true, reason: "Procedure being written this week (QA)"), "assigned with a reason");
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, w.L.X.Org, wo));
    }

    // ============================================================================ AC5

    [Fact] // SAF-35-AC5: the planner cancels Tom's warning on WO-1042 without a reason, and overrides on WO-1043 with a reason; the report for 2027-04-01..30 at Plant 1 lists the abandoned warning (acknowledged false) and the override with its reason
    public async Task SAF35_AC5_GivenAbandonedAndOverridden_WhenReported_ThenBothListed()
    {
        var w = await SetupAsync("p35-ac5");
        var wo2 = await OrderOnAsync(fx, w.L.X, w.L.Press3, "WO-1043 replace guard");
        await R9Calc.RefusedAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id), 409, QualWarning, null, "abandoned (no reason, dialog cancelled)");
        await R9Calc.RefusedAsync(await AssignAsync(w.Nina.Client, wo2, w.Tom.Id), 409, QualWarning, null, "warned on WO-1043");
        await R9Calc.OkAsync(await AssignAsync(w.Nina.Client, wo2, w.Tom.Id, ack: true, reason: "Authorization record in paper binder, entering Friday"), "override on WO-1043");
        var rows = await R9Calc.ListAsync(w.L.X.AdminA, ReportPath(w.L.X.South));
        Assert.Contains(rows, r => R9Calc.G(r, "workOrderId") == w.Wo && R9Calc.G(r, "userId") == w.Tom.Id && (bool?)r["acknowledged"] == false);
        Assert.Contains(rows, r => R9Calc.G(r, "workOrderId") == wo2 && R9Calc.S(r, "overrideReason") == "Authorization record in paper binder, entering Friday");
        Assert.All(rows, r => Assert.Contains(NotAuthorized, r["codes"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal));
    }

    // ============================================================================ AC6

    [Fact] // SAF-35-AC6 / A10: an Alpha user with Plant 2 only and Bravo's administrator asking for the Plant 1 report get the unknown-site 404 body and no rows; NC1 the Plant 1 supervisor (200 with rows); NC2 the same supervisor assigns a work order (200)
    public async Task SAF35_AC6_GivenPlant1Report_WhenPlant2UserAndBravo_Then404AndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rd-p35-ac6-b", Apr12);
        var w = await SetupAsync("p35-ac6");
        await R9Calc.RefusedAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id), 409, QualWarning, null, "a warning to report");
        var unknown = await R12Rec.NotFoundAsync(await w.L.X.OutOfSite.GetAsync(ReportPath(Guid.CreateVersion7())), "a random site");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await w.L.X.OutOfSite.GetAsync(ReportPath(w.L.X.South)), "Plant 2 user asks for Plant 1"));
        await R12Rec.NotFoundAsync(await b.AdminA.GetAsync(ReportPath(w.L.X.South)), "Bravo asks for Alpha's Plant 1");
        var sup = await R2Pack.BaselinePersonAsync(fx, w.L.X, BaselineRoles.Supervisor, "Sue", w.L.X.South);
        Assert.NotEmpty(await R9Calc.ListAsync(sup.Client, ReportPath(w.L.X.South))); // NC1
        await R9Calc.OkAsync(await AssignAsync(sup.Client, w.Wo, w.L.Luis.Id), "NC2: the supervisor assigns Luis");
    }

    // ============================================================================ AC7

    [Fact] // SAF-35-AC7 / A9: the shown row of a 409 assignment persists although the assignment was rolled back (written in its own transaction)
    public async Task SAF35_AC7_GivenWarningShown_When409_ThenShownRowSurvivesNoAssignment()
    {
        var w = await SetupAsync("p35-ac7");
        await R9Calc.RefusedAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id), 409, QualWarning, null, "the warning");
        Assert.Equal(0L, await R3bQa.ActiveRowsAsync(fx, w.L.X.Org, w.Wo));
        Assert.Equal(1L, await ShownAsync(w, "assignment"));
    }

    [Fact] // SAF-35-AC7 / A1: the start repeated with one operation id: one start (one status change to in_progress) and at most one shown row for it
    public async Task SAF35_AC7_GivenSameOperationId_WhenStartTwice_ThenOneStartOneShownRow()
    {
        var w = await SetupAsync("p35-ac7r");
        await R9Calc.OkAsync(await MoveAsync(w.L.X.AdminA, w.Wo, "approve"), "approve");
        await R9Calc.OkAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id, ack: true, reason: "Authorization record in paper binder, entering Friday"), "assign Tom");
        Now = Apr14.AddMinutes(-5);
        await R9Calc.OkAsync(await AckAsync(w.Tom.Client, w.Wo), "acknowledge");
        Now = Apr14;
        var op = Guid.CreateVersion7().ToString();
        // REG-R12-07 (Developer correction, R1d build): a replay is the SAME request again (PLT-22 AC8: the same id with another body is 422,
        // R6dClosureTests); MoveAsync reads the row version afresh, so after the start it would send another body. Both sends carry the first body.
        var rv = (int)(await ViewAsync(w.Tom.Client, w.Wo))["rowVersion"]!;
        Task<HttpResponseMessage> StartAsync() => R9Calc.OpPostAsync(w.Tom.Client, $"{WorkOrders}/{w.Wo}/transitions", new Dictionary<string, object?>
        {
            ["transition"] = "start", ["rowVersion"] = rv, ["reasonId"] = null, ["reasonText"] = null, ["occurredAt"] = null, ["lateReason"] = null,
            ["scheduledStart"] = null, ["gateReason"] = null,
        }, op);
        await R9Calc.OkAsync(await StartAsync(), "start");
        var again = await StartAsync();
        Assert.True(Ok(again) || again.StatusCode == HttpStatusCode.Conflict, $"the replay answers the first result: {(int)again.StatusCode}");
        Assert.Equal(1L, await fx.CountAsync(w.L.X.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @w AND new_value::text LIKE '%in_progress%' AND action LIKE 'workorders.%'", ("w", w.Wo)));
        Assert.Equal(1L, await ShownAsync(w, "start"));
    }
}
