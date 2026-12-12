using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first): the R3 alignment and the cross-cutting R5 pieces (brief_r5; forks F509, F532, F739m, F739p; Addendum S11, S12,
/// S39). QA contract (each lives here once; the Developer honours it or raises it):
/// A1. F739m: opening a lockout record (records.packrecord.created of type lockout_record, linked by pack_record_link document_revision to a
///     revision of the procedure) is a use of the procedure: the event starter (ClockEventStarterJob) listens to lockout_record_opened through
///     a shipped review task template on clock template safety.proc_inspection (code starting safety.proc_inspection_use) and, for a procedure
///     with an ACTIVE rarely-used marker, opens ONE use task due the existing maximum, triggered_by_event lockout_record_opened and
///     triggered_by_ref the lockout record; records.inspectionclock.use_triggered once; a second opening the same day adds nothing.
/// A2. F739p / S12: the procedure-user set reads the R5 device entries: a person who APPLIED a device (actor_user_id of a device entry) on a
///     lockout record of the procedure (its document_revision link, any revision of the document) at the inspection's site in the 12 months
///     up to the inspection date is excluded as inspector with reason_set lockout_applicant (slot 2 refused with the separation code; listed
///     in eligible-inspectors' excluded for an editor); outside the window he signs. R3's assumed entry kind "applicant" is replaced.
/// A3. F532 / S39: an escalated copy of a lockout notice (subject pack_record) reveals the record only to a target who may see it (pack_records
///     view at the record's site, visibility rules applied): the Plant 1 Safety Coordinator's copy carries the subject; Pia's (pack_records at
///     Main Plant only) carries neither the subject nor its content.
/// </summary>
public sealed class R5AlignmentTests(TestDatabase fx)
{
    // ============================================================================ A1 use trigger (F739m)

    private static Task<List<string>> UseTasksAsync(TestDatabase fx, Guid org, IEnumerable<Guid> headers) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT t.state, coalesce(k.due_local_date::text, ''), coalesce(t.triggered_by_event, ''), coalesce(t.triggered_by_ref::text, '')
            FROM app.review_task t JOIN app.review_task_template tt ON tt.org_id = t.org_id AND tt.id = t.template_id
            LEFT JOIN app.work_order_clock k ON k.org_id = t.org_id AND k.id = t.clock_id
            WHERE tt.code LIKE 'safety.proc_inspection_use%' AND t.subject_kind = 'pack_record' AND t.subject_id = ANY(@h)
            ORDER BY t.created_at, t.id
            """, ("h", headers.ToArray())));

    [Fact] // F739m / SAF-26 (R5 listener): ECP-031 (approved 2027-03-31) with an active rarely-used marker; Bao opens a lockout record naming revision 1 on an unpinned order on 2027-11-03: ONE use task due 2028-03-31 triggered by lockout_record_opened and the record; a second record the same day adds nothing
    public async Task F739m_GivenActiveMarker_WhenLockoutRecordOpened_ThenOneUseTask()
    {
        var w = await R12Insp.WorldAsync(fx, "r5-use", R12Insp.Chi(2027, 3, 31, 9), "ECP-031", authorizedRoster: false);
        var dana = await R4P.PersonAsync(fx, w.X, "DanaO", [w.X.South], R12Insp.CoordinatorVerbs);
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(w.X.AdminA, R12Lock.AuthorizedEmployee, w.Bao.Id, w.X.South, "Bao applies locks at Plant 1 (QA)"), "Bao's template");
        Now = R12Insp.Chi(2027, 6, 10, 9);
        var markerFields = new Dictionary<string, object?>
        {
            ["procedure"] = w.Doc.ToString(), ["marker_kind"] = "rarely_used", ["reason"] = "Seasonal line, run twice a year at most", ["approver"] = w.Priti.Id.ToString(),
            ["effective_on"] = "2027-06-11",
        };
        var marker = R9Calc.Id(await R12Rec.CreatedAsync(await R12Insp.CreateAsync(dana.Client, w, markerFields, "MRK-ECP-031", type: R12Insp.Marker), "Dana proposes the marker"));
        Now = R12Insp.Chi(2027, 6, 11, 9);
        await R3Sig.SignOkAsync(fx, w.Priti, marker, 1, what: "Priti approves the marker");

        Now = R12Insp.Chi(2027, 11, 3, 7);
        var wo = await R12Proc.OrderOnAsync(fx, w.X, w.Press5, "WO-5600 conveyor drive");
        await R9Calc.OkAsync(await R12Proc.MoveAsync(w.X.AdminA, wo, "approve"), "approve WO-5600");
        Now = R12Insp.Chi(2027, 11, 3, 8);
        var rec = await R12Lock.OpenAsync(w.Bao.Client, wo, w.Rev1, what: "Bao opens a lockout record on ECP-031 revision 1");
        await StarterAsync(w.Org, Now);
        var wo2 = await R12Proc.OrderOnAsync(fx, w.X, w.Press5, "WO-5601 conveyor belt");
        await R9Calc.OkAsync(await R12Proc.MoveAsync(w.X.AdminA, wo2, "approve"), "approve WO-5601");
        Now = R12Insp.Chi(2027, 11, 3, 13);
        await R12Lock.OpenAsync(w.Bao.Client, wo2, w.Rev1, what: "a second lockout record the same day");
        await StarterAsync(w.Org, Now);

        var use = Assert.Single(await UseTasksAsync(fx, w.Org, w.Headers)).Split('|');
        Assert.Equal(("open", "2028-03-31", "lockout_record_opened", rec.ToString()), (use[0], use[1], use[2], use[3]));
        Assert.Equal(1L, await R12Insp.AuditCountAsync(fx, w.Org, R12Insp.ClockUseTriggered));
    }

    // ============================================================================ A2 the applier set (F739p, S12)

    private static string? ReasonSet(string body) =>
        (JsonNode.Parse(body) as JsonObject)?["reason_set"]?.GetValue<string>() ?? (JsonNode.Parse(body) as JsonObject)?["reasonSet"]?.GetValue<string>();

    [Fact] // F739p / S12: Bao applied B-201 under ECP-014 on 2027-03-08; on the 2027-06-10 inspection his slot 2 signature is refused with reason_set lockout_applicant and he is listed excluded; on a 2028-03-10 inspection (window from 2027-03-10) he certifies
    public async Task F739p_GivenDeviceApplierInWindow_WhenSigningInspection_ThenExcludedAsApplicant()
    {
        var w = await R12Insp.WorldAsync(fx, "r5-app");
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(w.X.AdminA, R12Lock.AuthorizedEmployee, w.Bao.Id, w.X.South, "Bao applies locks at Plant 1 (QA)"), "Bao's template");
        var gina = await R4P.PersonAsync(fx, w.X, "Gina", [w.X.South], R12Insp.InspectorVerbs);
        await R12Proc.ScopedAsync(fx, w.L, gina.Id, w.OtherDoc, 1, "authorized", "2027-01-05");

        Now = R12Lock.Mar8(6);
        var wo = await R12Proc.OrderOnAsync(fx, w.X, w.Press5, "WO-1101 conveyor guard");
        await R9Calc.OkAsync(await R12Proc.MoveAsync(w.X.AdminA, wo, "approve"), "approve WO-1101");
        Now = R12Lock.Mar8(7, 10);
        var rec = await R12Lock.OpenAsync(w.Bao.Client, wo, w.Rev1, what: "Bao opens a lockout record on ECP-014 revision 1");
        Now = R12Lock.Mar8(7, 12);
        await R12Lock.AppliedAsync(w.Bao.Client, rec, "B-201");

        var ins = await R12Insp.RecordAsync(w, R12Insp.Chi(2027, 6, 10, 9), by: gina);
        await R3Sig.SignOkAsync(fx, w.Greg, ins, 1, what: "Greg acknowledges");
        var res = await R3Sig.SignAsync(fx, w.Bao, ins, 2);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is 403 or 409, $"Bao (a device applier) signs slot 2: {(int)res.StatusCode} {body}");
        Assert.Contains(R12Insp.SoD, body, StringComparison.Ordinal);
        Assert.Equal("lockout_applicant", ReasonSet(body));
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, ins, 2));
        var eligible = await R9Calc.OkAsync(await w.Priti.Client.GetAsync(R12Insp.EligiblePath(ins)), "eligible inspectors (editor)");
        var bao = (eligible["excluded"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(e => R9Calc.G(e, "userId") == w.Bao.Id);
        Assert.True(bao is not null, "Bao is listed as excluded: " + eligible.ToJsonString());
        Assert.Equal("lockout_applicant", R9Calc.S(bao, "reasonSet"));

        var later = await R12Insp.RecordAsync(w, R12Insp.Chi(2028, 3, 10, 9), by: gina);
        await R3Sig.SignOkAsync(fx, w.Greg, later, 1, what: "Greg acknowledges (2028-03-10)");
        Now = R12Insp.Chi(2028, 3, 10, 12);
        await R3Sig.SignOkAsync(fx, w.Bao, later, 2, what: "Bao (applied before the window) certifies the 2028-03-10 inspection");
    }

    // ============================================================================ A3 escalation visibility (F532, S39)

    [Fact] // F532 / S39: the open-at-completion notice escalated to Dev (Plant 1 Safety Coordinator) carries the lockout record; escalated to Pia (pack_records at Main Plant only) it carries no subject and no record content
    public async Task F532_GivenLockoutNotice_WhenEscalated_ThenRevealedOnlyToViewerOfTheSite()
    {
        var w = await R12Lock.WorldAsync(fx, "r5-esc");
        var pia = await R12Lock.TemplatedAsync(fx, w.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician, "Pia", R12Lock.AuthorizedEmployee, w.X.Main);
        var wo = await R12Lock.PinnedOrderAsync(fx, w);
        Now = R12Lock.Mar8(7, 10);
        var rec = await R12Lock.OpenAsync(w.Ana.Client, wo);
        Now = R12Lock.Mar8(7, 20);
        await R12Lock.AppliedAsync(w.Ben.Client, rec, "T-044", "tag", "Air supply valve", "pneumatic");
        await R12Lock.CompletedBySqlAsync(fx, wo);
        await R12Lock.OpenSweepAsync(w.Org, Utc(2027, 3, 8, 21, 15));
        Assert.NotEmpty(await R12Lock.NoticeRowsAsync(fx, w.Org, R12Lock.OpenAtCompletionType));

        // Developer set-up fix (R5 build): the escalation runner counts the copies of a notice across its rules (esc:{root}:{level}), so the second
        // rule of the same type escalates at level 2; repeatLimit 2 lets each rule's target get its copy (was 1: the second target got none)
        foreach (var target in new[] { w.Dev.Id, pia.Id })
        {
            await R9Calc.OkAsync(await w.X.AdminA.PostAsync($"{R12Lock.V1}/notifications/escalation-rules",
                new { typeCode = R12Lock.OpenAtCompletionType, waitMinutes = 1, targetKind = "user", targetId = target, repeatLimit = 2 }), "escalation rule");
        }

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.notification SET created_at = created_at - interval '10 minutes' WHERE org_id = @o", ("o", w.Org));
        Now = Utc(2027, 3, 8, 21, 40);
        await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(w.Org, sp => sp.GetRequiredService<EscalationService>().RunAsync());

        var copies = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, """
            SELECT recipient_user_id::text, coalesce(subject_record_type, ''), coalesce(subject_record_id::text, ''), replace(subject || ' ' || body, '|', '/')
            FROM app.notification WHERE dedupe_key LIKE 'esc:%' ORDER BY created_at, id
            """));
        var dev = copies.Where(c => c.StartsWith(w.Dev.Id + "|", StringComparison.Ordinal)).ToList();
        var piaCopies = copies.Where(c => c.StartsWith(pia.Id + "|", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(dev);
        Assert.NotEmpty(piaCopies);
        Assert.All(dev, c => Assert.Contains($"|pack_record|{rec}|", c, StringComparison.Ordinal));
        Assert.All(piaCopies, c =>
        {
            var p = c.Split('|', 4);
            Assert.Equal((string.Empty, string.Empty), (p[1], p[2]));
            Assert.DoesNotContain("T-044", p[3], StringComparison.Ordinal);
            Assert.DoesNotContain(rec.ToString(), p[3], StringComparison.Ordinal);
        });
    }
}
