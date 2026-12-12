using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R3 (QA, red first): SAF-27 inspector independence (Functional Spec Safety R3 3.2, 4; Addendum S12; forks F505). The procedure-user
/// set is the qualifications authorized scoped to the procedure in force on the inspection date + the assignees of work orders that pinned the
/// procedure in the 12 months up to the inspection date (window start inclusive) + the applicants in lockout entries (R5; not reachable here,
/// covered by the window unit tests). Slot 2 blocks with no override; the inspector must hold an authorized qualification on some procedure.
/// Contract: R12InspSupport.cs I1, I3 to I5. Red today: no lockout_inspection type, procedure_user reads only procedure_authorization, no
/// reason_set, no eligible-inspectors route, no early-warning job.
/// </summary>
public sealed class R3InspectorTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb10 = Chi(2027, 2, 10, 13, 30);

    private static async Task<string> SodBodyAsync(HttpResponseMessage res, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is 403 or 409, $"{what}: refused 403/409, got {(int)res.StatusCode}: {body}");
        Assert.Contains(SoD, body, StringComparison.Ordinal);
        return body;
    }

    private static string? ReasonSet(string body) => (JsonNode.Parse(body) as JsonObject)?["reason_set"]?.GetValue<string>() ?? (JsonNode.Parse(body) as JsonObject)?["reasonSet"]?.GetValue<string>();

    [Fact] // SAF-27-AC1: Alice (authorized on ECP-014) as performed_by is 409 inspector_not_eligible (records.inspection.inspector_refused); her slot 2 signature is refused with reason_set authorized_employee and the text, records.signature.refused, no signature
    public async Task SAF27_AC1_GivenAuthorizedEmployee_WhenSelectedOrSigns_ThenRefused()
    {
        var w = await WorldAsync(fx, "q-ac1");
        var rec = await RecordAsync(w, Feb10);
        var patch = await PatchFreshAsync(w.Bao.Client, rec, new() { ["performed_by"] = w.Alice.Id.ToString() });
        await R9Calc.RefusedAsync(patch, 409, InspectorNotEligible, null, "Alice as performed_by");
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, InspectorRefused, rec));

        await R3Sig.SignOkAsync(fx, w.Greg, rec, 1, what: "Greg acknowledges slot 1");
        var body = await SodBodyAsync(await R3Sig.SignAsync(fx, w.Alice, rec, 2), "Alice signs slot 2");
        Assert.Contains(AuthorizedText, body, StringComparison.Ordinal);
        Assert.Equal("authorized_employee", ReasonSet(body));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, w.Org, SignatureRefused, rec));
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, rec, 2));
    }

    /// <summary>A work order on Press 4 assigned to <paramref name="assignee"/> and pinned (safety panel acknowledged) at <paramref name="at"/>.</summary>
    private static async Task PinnedByAsync(TestDatabase fx, World w, R2Pack.Person assignee, DateTimeOffset at, string title)
    {
        Now = at.AddHours(-1);
        var wo = await R12Proc.OrderOnAsync(fx, w.X, w.Press4, title);
        var assign = await R12Proc.AssignAsync(w.X.AdminA, wo, assignee.Id, ack: true, reason: "Only qualified fitter on shift (QA)");
        Assert.True(assign.IsSuccessStatusCode, $"assign {title}: {(int)assign.StatusCode} {await assign.Content.ReadAsStringAsync()}");
        await R9Calc.OkAsync(await R12Proc.MoveAsync(w.X.AdminA, wo, "approve"), "approve " + title);
        Now = at;
        await R9Calc.OkAsync(await R12Proc.AckAsync(assignee.Client, wo), "the assignee acknowledges " + title);
    }

    [Fact] // SAF-27-AC2 (I1: pins 2027-09-14 and 2027-02-09, inspection 2028-02-10): Carl is refused work_order_assignee_12m; Bao (one day before the window) signs; for an inspection dated 2028-02-08 Bao is excluded
    public async Task SAF27_AC2_GivenPinningAssignees_WhenSigning_ThenTwelveMonthWindowOnTheInspectionDate()
    {
        var w = await WorldAsync(fx, "q-ac2");
        await R9Calc.OkAsync(await R12Proc.LinkAssetAsync(w.L.Marcus.Client, w.Doc, w.Press4), "ECP-014 covers Press 4");
        var carl = await R4P.PersonAsync(fx, w.X, "Carl", [w.X.South], InspectorVerbs);
        await R12Proc.ScopedAsync(fx, w.L, carl.Id, w.OtherDoc, 1, "authorized", "2027-01-05");
        await PinnedByAsync(fx, w, w.Bao, Chi(2027, 2, 9, 8), "WO-4977 die change");
        await PinnedByAsync(fx, w, carl, Chi(2027, 9, 14, 8), "WO-5410 ram seal");
        var gina = await R4P.PersonAsync(fx, w.X, "Gina", [w.X.South], InspectorVerbs);
        await R12Proc.ScopedAsync(fx, w.L, gina.Id, w.OtherDoc, 1, "authorized", "2027-01-05");

        // the records name Gina (eligible) as performed_by so the save-time check does not decide; the slot 2 signatures are the subject
        var rec = await RecordAsync(w, Chi(2028, 2, 10, 9), by: gina);
        await R3Sig.SignOkAsync(fx, w.Greg, rec, 1, what: "Greg acknowledges");
        var body = await SodBodyAsync(await R3Sig.SignAsync(fx, carl, rec, 2), "Carl signs slot 2");
        Assert.Equal("work_order_assignee_12m", ReasonSet(body));
        Assert.Contains(AssigneeText, body, StringComparison.Ordinal);

        var early = await RecordAsync(w, Chi(2028, 2, 8, 9), by: gina);
        await R3Sig.SignOkAsync(fx, w.Greg, early, 1, what: "Greg acknowledges (2028-02-08)");
        Assert.Equal("work_order_assignee_12m", ReasonSet(await SodBodyAsync(await R3Sig.SignAsync(fx, w.Bao, early, 2), "Bao signs the 2028-02-08 inspection")));

        Now = Chi(2028, 2, 10, 12);
        await R3Sig.SignOkAsync(fx, w.Bao, rec, 2, what: "Bao (pin one day before the window) certifies the 2028-02-10 inspection");
    }

    [Fact] // SAF-27-AC3: an override reason on an excluded signer is 403/409 signature_override_not_allowed; Eli (no authorized qualification) is 409 qualification_required; neither signs
    public async Task SAF27_AC3_GivenOverrideOrNoQualification_WhenSigning_ThenRefused()
    {
        var w = await WorldAsync(fx, "q-ac3");
        var rec = await RecordAsync(w, Feb10);
        await R3Sig.SignOkAsync(fx, w.Greg, rec, 1, what: "Greg acknowledges");
        var ov = await R3Sig.SignAsync(fx, w.Alice, rec, 2, overrideReason: "Small site, only option for this press");
        var body = await ov.Content.ReadAsStringAsync();
        Assert.True((int)ov.StatusCode is 403 or 409 && body.Contains(OverrideNotAllowed, StringComparison.Ordinal), $"override refused: {(int)ov.StatusCode} {body}");
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, w.Eli, rec, 2), 409, QualificationRequired, null, "Eli signs without a qualification");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, rec, 2));
    }

    [Fact] // SAF-27-AC4 (I1: approval 2027-01-05, due 2028-01-05, 60-day lead 2027-11-06): with only Alice (listed) and Carl (pinned 2027-09-14) qualified, the coordinator gets no_eligible_inspector once; after a contractor is qualified the 30-day lead raises nothing
    public async Task SAF27_AC4_GivenNobodyEligible_WhenLeadReached_ThenOneNoticeAndNoneAfterQualification()
    {
        var w = await WorldAsync(fx, "q-ac4", authorizedRoster: false, inspectorQualified: false);
        await R12Proc.ScopedAsync(fx, w.L, w.Alice.Id, w.Doc, 1, "authorized", "2027-01-05");
        await R9Calc.OkAsync(await R12Proc.LinkAssetAsync(w.L.Marcus.Client, w.Doc, w.Press4), "ECP-014 covers Press 4");
        var carl = await R4P.PersonAsync(fx, w.X, "Carl", [w.X.South], InspectorVerbs);
        await R12Proc.ScopedAsync(fx, w.L, carl.Id, w.OtherDoc, 1, "authorized", "2027-01-05");
        await PinnedByAsync(fx, w, carl, Chi(2027, 9, 14, 8), "WO-5410 ram seal");

        await EarlyWarningAsync(w.Org, Chi(2027, 11, 6, 7));
        await EarlyWarningAsync(w.Org, Chi(2027, 11, 6, 9));
        Assert.Equal(1L, await AuditCountAsync(fx, w.Org, NoEligible));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, "no_eligible_inspector", w.Priti.Id));
        Assert.Contains("ECP-014", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(coalesce(new_value::text, ''), ' '), '') FROM audit.audit_event WHERE action = @a", ("a", NoEligible))), StringComparison.Ordinal);

        Now = Chi(2027, 11, 10, 9);
        var zed = await R4P.PersonAsync(fx, w.X, "Zed", [w.X.South], InspectorVerbs);
        await R12Proc.ScopedAsync(fx, w.L, zed.Id, w.OtherDoc, 1, "authorized", "2027-11-10");
        await EarlyWarningAsync(w.Org, Chi(2027, 12, 6, 7));
        Assert.Equal(1L, await AuditCountAsync(fx, w.Org, NoEligible));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, "no_eligible_inspector", w.Priti.Id));
    }

    /// <summary>The early warning (spec 4): InspectionEarlyWarningJob when it exists, else the reminder job it extends.</summary>
    private static Task EarlyWarningAsync(Guid org, DateTimeOffset at) =>
        JobAsync(JobType("InspectionEarlyWarningJob") is not null ? "InspectionEarlyWarningJob" : "ReminderJobs", org, at);

    [Fact] // SAF-27-AC5: eligible-inspectors as Bravo's administrator and as an Alpha user outside Plant 1 is 404 (unknown-id body); NC1 a view-only Plant 1 user sees candidates only; an editor also sees the excluded with reasons
    public async Task SAF27_AC5_GivenOtherOrgOrSite_WhenEligibleRead_Then404AndViewerSeesCandidatesOnly()
    {
        var w = await WorldAsync(fx, "q-ac5");
        var rec = await RecordAsync(w, Feb10);
        var bravo = await R12Pack.OrgAsync(fx, "q-ac5-bravo", Now);
        foreach (var c in new[] { bravo.AdminA, w.X.OutOfSite })
        {
            var body = await R12Rec.NotFoundAsync(await c.GetAsync(EligiblePath(rec)), "someone else's eligible inspectors");
            Assert.Equal(await UnknownBodyAsync(c, EligiblePath), body);
            Assert.DoesNotContain("Bao", body, StringComparison.Ordinal);
        }

        var viewer = await R4P.PersonAsync(fx, w.X, "Vic", [w.X.South], "pack_records.view");
        var seen = await R9Calc.OkAsync(await viewer.Client.GetAsync(EligiblePath(rec)), "viewer reads eligible inspectors");
        var ids = R9Calc.Items(seen).Select(i => R9Calc.G(i, "userId")).ToList();
        Assert.Contains(w.Bao.Id, ids);
        Assert.DoesNotContain(w.Alice.Id, ids);
        Assert.True(seen["excluded"] is null || (seen["excluded"] as JsonArray)!.Count == 0, "no excluded names for a viewer: " + seen.ToJsonString());

        var edited = await R9Calc.OkAsync(await w.Bao.Client.GetAsync(EligiblePath(rec)), "editor reads eligible inspectors");
        var alice = (edited["excluded"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(e => R9Calc.G(e, "userId") == w.Alice.Id);
        Assert.True(alice is not null, "Alice is listed as excluded for an editor: " + edited.ToJsonString());
        Assert.Equal("authorized_employee", R9Calc.S(alice, "reasonSet"));
    }

    [Fact] // SAF-27-AC6: Bao and Gina sign slot 2 at the same moment: one signature, one lock; the loser is 409
    public async Task SAF27_AC6_GivenTwoEligibleInspectors_WhenSigningConcurrently_ThenOneSignature()
    {
        var w = await WorldAsync(fx, "q-ac6");
        var gina = await R4P.PersonAsync(fx, w.X, "Gina", [w.X.South], InspectorVerbs);
        await R12Proc.ScopedAsync(fx, w.L, gina.Id, w.OtherDoc, 1, "authorized", "2027-01-05");
        var rec = await RecordAsync(w, Feb10);
        await R3Sig.SignOkAsync(fx, w.Greg, rec, 1, what: "Greg acknowledges");
        var v = await R3Sig.VersionAsync(w.Bao.Client, rec);
        var both = await Task.WhenAll(R3Sig.SignAsync(fx, w.Bao, rec, 2, version: v), R3Sig.SignAsync(fx, gina, rec, 2, version: v));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(409, (int)both.Single(r => !r.IsSuccessStatusCode).StatusCode);
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, w.Org, rec, 2));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, w.Org, R12Rec.Locked, rec));
    }
}
