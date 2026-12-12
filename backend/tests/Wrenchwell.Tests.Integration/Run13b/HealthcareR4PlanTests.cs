using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R4, HCF-34 (fire control plan as a controlled document kind) and HCF-35 (the five-element plan checklist, simple signature, "checklist
/// of topics only"); spec 2.1, 2.2, 4.1; HR22, HR27, HR28. Red first: the document kind hcf_fire_control_plan and the record type
/// hcf_plan_check (F1501, SA-3) do not exist before content 1.0.3.
/// CONTRACT: HR4 L2 (plan routes, effective date, current-on read) and L3 (checklist). QA alignments (disclosed): the entries' revision 3 and 4
/// are revisions 1 and 2 here (the first approved revision and its successor; the rule is the same); the reminder test sets the register's
/// review_due_on by set-up SQL (the register row of a document-kind plan is created by the procedure route, its date is not under test).
/// CONTRACT: a non-person approving a revision of the regulated plan kind is 403 regulated_action_person_only with ONE refusal row
/// (Documents.cs RegulatedActorDocumentAsync, REUSE) and the revision stays a draft.
/// </summary>
public sealed class HealthcareR4PlanTests(TestDatabase fx)
{
    private async Task<(R4W R, Plan P)> ApprovedPlanAsync(string key)
    {
        var r = await R4WorldAsync(fx, key, At(1, 20, 9));
        var p = await PlanAsync(r.Dana.Client, r.Main);
        await R9Calc.OkAsync(await PatchAsync(r.Dana.Client, p.Header, PlanHeader(r.Dana.Id, r.Hannah.Id, Dy(2, 1), null)), "Dana fills revision 1's header");
        Now = At(2, 1, 9);
        await R9Calc.OkAsync(await ApprovePlanAsync(fx, r.Hannah.Client, p.Doc, 1), "Hannah approves revision 1");
        return (r, p);
    }

    [Fact] // HCF-34-AC1: revision 2 (effective 2026-12-15, reason "Added north annex", sites Main Hospital and North Annex) approved by Hannah on 2026-11-27: revision 1 is current until 2026-12-15, then revision 2; revision 1 stays readable with its dates
    public async Task HCF34_AC1_GivenRevisionWithFutureEffectiveDate_WhenApproved_ThenEarlierCurrentUntilThen()
    {
        var (r, p) = await ApprovedPlanAsync("34a1");
        Now = At(11, 20, 9);
        var (no, header) = await NewRevisionAsync(r.Dana.Client, p.Doc);
        Assert.Equal(2, no);
        await R9Calc.OkAsync(await PatchAsync(r.Dana.Client, header, PlanHeader(r.Dana.Id, r.Hannah.Id, Dy(12, 15), "Added north annex", "Main Hospital; North Annex")),
            "Dana fills revision 2's header");
        Now = At(11, 27, 10);
        await R9Calc.OkAsync(await ApprovePlanAsync(fx, r.Hannah.Client, p.Doc, 2), "Hannah approves revision 2");

        Assert.Equal(1, await CurrentOnAsync(r.Hannah.Client, p.Doc, Dy(12, 14)));
        Assert.Equal(2, await CurrentOnAsync(r.Hannah.Client, p.Doc, Dy(12, 15)));
        var view = await R12Proc.ProcAsync(r.Hannah.Client, p.Doc);
        Assert.Equal(Dy(2, 1), R9Calc.S(R12Proc.Rev(view, 1), "effectiveDate"));
        Assert.Equal(Dy(12, 15), R9Calc.S(R12Proc.Rev(view, 2), "effectiveDate"));
        var fields = await FieldsOfAsync(fx, r.Org, header);
        Assert.Contains("North Annex", fields["sites_covered"]?.ToString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // HCF-34 design: revision 2 and later needs reason_for_change (422 naming the field, nothing approved); revision 1 does not
    public async Task HCF34_GivenRevisionTwoWithoutReason_WhenApproved_Then422NamingReason()
    {
        var (r, p) = await ApprovedPlanAsync("34rs");
        Now = At(11, 20, 9);
        var (_, header) = await NewRevisionAsync(r.Dana.Client, p.Doc);
        await R9Calc.OkAsync(await PatchAsync(r.Dana.Client, header, PlanHeader(r.Dana.Id, r.Hannah.Id, Dy(12, 15), null)), "Dana fills the header without a reason");
        var res = await ApprovePlanAsync(fx, r.Hannah.Client, p.Doc, 2);
        var body = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity && body.Contains("reason_for_change", StringComparison.Ordinal), $"422 naming reason_for_change: {(int)res.StatusCode} {body}");
        Assert.StartsWith("draft|", await R12Proc.RevRowAsync(fx, r.Org, p.Doc, 2), StringComparison.Ordinal);
    }

    [Fact] // HCF-34-AC2 (uploader): Dana, who drafted revision 2, approving it is 409 document_approver_must_differ; it stays a draft
    public async Task HCF34_AC2_GivenUploader_WhenApproving_ThenRefused()
    {
        var (r, p) = await ApprovedPlanAsync("34a2");
        Now = At(11, 20, 9);
        var (_, header) = await NewRevisionAsync(r.Dana.Client, p.Doc);
        await R9Calc.OkAsync(await PatchAsync(r.Dana.Client, header, PlanHeader(r.Dana.Id, r.Hannah.Id, Dy(12, 15), "Added north annex")), "header");
        await R9Calc.RefusedAsync(await ApprovePlanAsync(fx, r.Dana.Client, p.Doc, 2), 409, ApproverMustDiffer, null, "the uploader approves");
        Assert.StartsWith("draft|", await R12Proc.RevRowAsync(fx, r.Org, p.Doc, 2), StringComparison.Ordinal);
    }

    [Theory] // HCF-34-AC2 / HCF-42-AC3 (non-persons): rule, import, sync, AI and system approving revision 2 of the plan are each 403 regulated_action_person_only with ONE refusal row; it stays a draft
    [MemberData(nameof(ServiceNonPersons), MemberType = typeof(HR4))]
    public async Task HCF34_AC2_GivenNonPerson_WhenApprovingPlan_ThenPersonOnlyOneRow(ActorKind kind, string source, string dbKind)
    {
        var (r, p) = await ApprovedPlanAsync("34np" + HR2.K(source));
        Now = At(11, 20, 9);
        var (_, header) = await NewRevisionAsync(r.Dana.Client, p.Doc);
        await R9Calc.OkAsync(await PatchAsync(r.Dana.Client, header, PlanHeader(r.Dana.Id, r.Hannah.Id, Dy(12, 15), "Added north annex")), "header");
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        var ex = await R12Rec.InvokeAsync(r.Org, kind, ActorIdFor(kind, r.Hannah), source, "DocumentService", "ApproveAsync",
            new { meaning = "approved", password = fx.Password, credential = fx.Password }, [p.Doc], number: 2);
        HR2.IsPersonOnly(ex, source + " approves the plan");
        await HR2.OneHcRefusalAsync(fx, r.Org, seq, dbKind, source + " approves the plan");
        Assert.StartsWith("draft|", await R12Proc.RevRowAsync(fx, r.Org, p.Doc, 2), StringComparison.Ordinal);
    }

    [Fact] // HCF-34-AC3: review date 2027-02-01, lead days 30 and 7: the reminder job on 2027-01-02 (twice) and 2027-01-25 writes one controlled_document_review_due notice each day to the owner, none on the replay
    public async Task HCF34_AC3_GivenReviewDate_WhenReminderRuns_ThenOncePerLeadDay()
    {
        var (r, p) = await ApprovedPlanAsync("34a3");
        var owner = await fx.AsAppAsync(r.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT owner_user_id FROM app.controlled_document WHERE document_id = @d", ("d", p.Doc)));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.controlled_document SET review_due_on = @due WHERE document_id = @d",
            ("due", DateOnly.Parse(Dy(2, 1, 1), System.Globalization.CultureInfo.InvariantCulture)), ("d", p.Doc)); // set-up only, never asserted
        await R5.ControlledReminderAsync(r.Org, At(1, 2, 8, yearOffset: 1));
        Assert.Equal(1L, await R5.NoticesAsync(fx, r.Org, R5.ReviewNotice, owner));
        await R5.ControlledReminderAsync(r.Org, At(1, 2, 9, yearOffset: 1));
        Assert.Equal(1L, await R5.NoticesAsync(fx, r.Org, R5.ReviewNotice, owner));
        await R5.ControlledReminderAsync(r.Org, At(1, 25, 8, yearOffset: 1));
        Assert.Equal(2L, await R5.NoticesAsync(fx, r.Org, R5.ReviewNotice, owner));
    }

    [Fact] // HCF-34-AC4: Bravo's administrator, Omar (North Annex only) and an unknown id reading Alpha's Main Hospital plan get one identical 404 body; NC1 Hannah reads it; NC2 Bravo reads its own plan
    public async Task HCF34_AC4_GivenForeignAndUnseenCallers_WhenReadingPlan_Then404AsUnknown()
    {
        var (r, p) = await ApprovedPlanAsync("34a4");
        var b = await BravoR4Async(fx, "34a4");
        await SameNotFoundAsync(() => b.Admin.GetAsync($"{Procedures}/{Guid.CreateVersion7()}"), () => b.Admin.GetAsync($"{Procedures}/{p.Doc}"), "Bravo reads Alpha's plan");
        await SameNotFoundAsync(() => r.Omar.Client.GetAsync($"{Procedures}/{Guid.CreateVersion7()}"), () => r.Omar.Client.GetAsync($"{Procedures}/{p.Doc}"), "Omar reads the Main Hospital plan");
        await R9Calc.OkAsync(await r.Hannah.Client.GetAsync($"{Procedures}/{p.Doc}"), "NC1: Hannah reads the plan");
        var own = await PlanAsync(b.Dana.Client, b.Main, "FCP-BRAVO");
        await R9Calc.OkAsync(await b.Hannah.Client.GetAsync($"{Procedures}/{own.Doc}"), "NC2: Bravo reads its own plan");
    }

    [Fact] // HCF-34-AC5: two approvers at the same instant: exactly one approval (one signature, one audit row), the other 409; a replay of the winner's operation id answers the first answer
    public async Task HCF34_AC5_GivenTwoApprovers_WhenSimultaneous_ThenOneWinsReplayEqual()
    {
        var (r, p) = await ApprovedPlanAsync("34a5");
        var ines = await R4P.PersonAsync(fx, r.W.X, "InesP", [r.Main], StaffVerbs);
        Now = At(11, 20, 9);
        var (_, header) = await NewRevisionAsync(r.Dana.Client, p.Doc);
        await R9Calc.OkAsync(await PatchAsync(r.Dana.Client, header, PlanHeader(r.Dana.Id, r.Hannah.Id, Dy(12, 15), "Added north annex")), "header");
        var signaturesBefore = await R12Proc.SignaturesOfAsync(fx, r.Org, p.Doc);
        var opA = Guid.NewGuid().ToString();
        var answers = await Task.WhenAll(ApprovePlanAsync(fx, r.Hannah.Client, p.Doc, 2, opA), ApprovePlanAsync(fx, ines.Client, p.Doc, 2));
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(signaturesBefore + 1, await R12Proc.SignaturesOfAsync(fx, r.Org, p.Doc));
        if (answers[0].StatusCode == HttpStatusCode.OK)
        {
            var first = await TextAsync(answers[0]);
            var replay = await ApprovePlanAsync(fx, r.Hannah.Client, p.Doc, 2, opA);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(R9Calc.S(JsonNode.Parse(first), "id"), R9Calc.S(JsonNode.Parse(await TextAsync(replay)), "id"));
            Assert.Equal(signaturesBefore + 1, await R12Proc.SignaturesOfAsync(fx, r.Org, p.Doc));
        }
    }

    // ============================================================================ HCF-35 plan checklist

    private async Task<(R4W R, Plan P, Guid Check)> CheckAsync(string key, string? evacuation = "Section 5.1")
    {
        var (r, p) = await ApprovedPlanAsync(key);
        Now = At(11, 28, 9);
        var check = await RecordOkAsync(r.Dana.Client, PlanCheck, r.Main, "Plan content check rev 1", CheckFields(p.Doc, 1, r.Dana.Id, evacuation));
        return (r, p, check);
    }

    [Fact] // HCF-35-AC1: Dana answers the five elements and signs (simple signature) on 2026-11-28: signed and sealed with reviewer and date; the layout shows "Checklist of topics only"; no verdict word in the record view
    public async Task HCF35_AC1_GivenFiveAnswers_WhenSigned_ThenSealedAndTopicsOnly()
    {
        var (r, _, check) = await CheckAsync("35a1");
        await R3Sig.SignOkAsync(fx, r.Dana, check, 1, what: "Dana signs the plan checklist");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, r.Org, check));
        var record = await GetRecordAsync(r.Hannah.Client, check);
        var text = record.ToJsonString();
        var layout = Items(Root(), "record_layouts").FirstOrDefault(l => (string?)l["record_type_code"] == PlanCheck);
        Assert.True(layout is not null && layout.ToJsonString().Contains(Banner, StringComparison.Ordinal), "the checklist layout carries the banner " + Banner);
        NoClaim(text, "the signed checklist");
        var edit = await PatchAsync(r.Dana.Client, check, new() { ["addressed_in_section_evacuation"] = "Section 9" });
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
    }

    [Fact] // HCF-35-AC2: the evacuation element empty: signing is 422 required_fields_missing naming addressed_in_section_evacuation; nothing signed; one refusal audit row
    public async Task HCF35_AC2_GivenEmptyElement_WhenSigned_Then422NamingElement()
    {
        var (r, _, check) = await CheckAsync("35a2", evacuation: null);
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        var res = await R3Sig.SignAsync(fx, r.Dana, check, 1);
        var body = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity && body.Contains(RequiredMissing, StringComparison.Ordinal)
            && body.Contains("addressed_in_section_evacuation", StringComparison.Ordinal), $"422 {RequiredMissing} naming the element: {(int)res.StatusCode} {body}");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, r.Org, check));
        var rows = (await R12Rec.AuditSinceAsync(fx, r.Org, seq)).Where(x => x.StartsWith("records.signature.refused|", StringComparison.Ordinal)
            || x.StartsWith(RegulatedRefused + "|", StringComparison.Ordinal)).ToList();
        Assert.Single(rows);
    }

    [Theory] // HCF-35-AC3: rule, import, sync, AI and system signing a draft checklist: 403 regulated_action_person_only, one records.regulatedaction.refused row each, no signature
    [MemberData(nameof(ServiceNonPersons), MemberType = typeof(HR4))]
    public async Task HCF35_AC3_GivenNonPerson_WhenSigningChecklist_ThenPersonOnlyOneRow(ActorKind kind, string source, string dbKind)
    {
        var (r, _, check) = await CheckAsync("35a3" + HR2.K(source));
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        var ex = await R12Rec.InvokeAsync(r.Org, kind, ActorIdFor(kind, r.Dana), source, "RecordSignatureService", "SignAsync",
            new { slotNo = 1, recordVersion = 1, meaning = (string?)null, password = fx.Password }, [check], number: 1);
        HR2.IsPersonOnly(ex, source + " signs the checklist");
        await HR2.OneHcRefusalAsync(fx, r.Org, seq, dbKind, source + " signs the checklist");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, r.Org, check));
    }

    [Fact] // HCF-35-AC4 / HCF-42-AC2: a signed checklist with a wrong evacuation reference: Dana's field_change addendum (reason "Section renumbered in revision 4") keeps the original visible; the sealed value is not overwritten
    public async Task HCF35_AC4_GivenSignedChecklist_WhenAddendum_ThenOriginalKept()
    {
        var (r, _, check) = await CheckAsync("35a4");
        await R3Sig.SignOkAsync(fx, r.Dana, check, 1, what: "Dana signs");
        Assert.True((await AddendumAsync(r.Dana.Client, check, "addressed_in_section_evacuation", "Section 5.3", "Section renumbered in revision 4")).IsSuccessStatusCode,
            "the addendum is accepted on the sealed checklist");
        Assert.Equal("Section 5.1", (string?)(await FieldsOfAsync(fx, r.Org, check))["addressed_in_section_evacuation"]);
        Assert.Equal(1L, await AddendaAsync(fx, r.Org, check));
        Assert.Equal(1L, await AddendumAuditsAsync(fx, r.Org, check));
    }

    [Fact] // HCF-35-AC5: Bravo's administrator and an unknown id reading Alpha's checklist: one identical 404 body; NC1 Hannah 200; NC2 Bravo reads its own checklist
    public async Task HCF35_AC5_GivenBravo_WhenReadingChecklist_Then404AsUnknown()
    {
        var (r, _, check) = await CheckAsync("35a5");
        var b = await BravoR4Async(fx, "35a5");
        await SameNotFoundAsync(() => b.Admin.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}"), () => b.Admin.GetAsync($"{PackRecords}/{check}"), "Bravo reads the checklist");
        await R9Calc.OkAsync(await r.Hannah.Client.GetAsync($"{PackRecords}/{check}"), "NC1");
        var bPlan = await PlanAsync(b.Dana.Client, b.Main, "FCP-BRAVO");
        var own = await RecordOkAsync(b.Dana.Client, PlanCheck, b.Main, "Bravo plan check", CheckFields(bPlan.Doc, 1, b.Dana.Id));
        await R9Calc.OkAsync(await b.Hannah.Client.GetAsync($"{PackRecords}/{own}"), "NC2");
    }
}
