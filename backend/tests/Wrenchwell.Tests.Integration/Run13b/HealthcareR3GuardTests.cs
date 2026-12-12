using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run13b.HR3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using R7Rules = Wrenchwell.Tests.Integration.Run4.R7;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R3, HCF-48 (AI limits proven: AI never sets the life-safety or door flags, the 10-hour limit, an impairment value or a duration) and
/// HCF-49 (rules, imports, sync, AI, system and API keys cannot sign, end, close or amend regulated Healthcare records; refused with ONE
/// refusal row in its own unit, no approval queue; a person with the verb succeeds; a person without the verb is 403 forbidden, not
/// person-only). Cloned in shape from Run 14 RefrigerantR7Ref70Tests; table-driven over the regulated Healthcare record types read from the
/// shipped content so a later round's type is covered without edits. The structural halves (ai_draft false, NeverSettable, the closed rule
/// action set, the frontend draft-control scan) are in Run13bRoundR3Tests. Red first where R3 adds names (the door flags); the rest are
/// REUSE pins that may be green on arrival (disclosed, HR28).
/// CONTRACT: a non-person on a regulated Healthcare act is 403 regulated_action_person_only with exactly one refusal row
/// (records.regulatedaction.refused, or healthcare.impairment.action_refused / assets.packflag.refused for their own paths) and no change.
/// CONTRACT (F1510 overrides HCF-48-AC1's positive control): a PERSON publishing a new version of the regulated pack-owned impairment clock is
/// 409 pack_owned_template (the one owner of the 10 is the pack content); the AI actor meets the person-only guard FIRST (403 plus one row).
/// CONTRACT: each refused send writes its own refusal row (a failed write keeps no idempotency row, domain rules; the Run 14 REF-08-AC6 and
/// REF-70-AC6 precedent): five refused sends are five 403 answers and five rows, never a change.
/// </summary>
public sealed class HealthcareR3GuardTests(TestDatabase fx)
{
    private Task<Guid> ClockTemplateIdAsync(Guid org) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.clock_template WHERE code = @c", ("c", LimitClock)));

    private Task<long> ClockVersionsAsync(Guid org, Guid template) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.clock_template_version v WHERE to_jsonb(v)->>'clock_template_id' = @t OR to_jsonb(v)->>'template_id' = @t", ("t", template.ToString()));

    private static object NewVersionBody(int length = 12) => new Dictionary<string, object?>
    {
        ["version"] = new Dictionary<string, object?> { ["length"] = length, ["value"] = length, ["unit"] = "hours", ["effectiveFrom"] = Today(), ["citation"] = "QA attempt" },
        ["reason"] = "Raise the impairment limit (QA attempt)", ["rowVersion"] = 1,
    };

    [Fact] // HCF-48-AC1: an AI actor publishing 12 hours on the impairment clock template is 403 regulated_action_person_only with one refusal row, no version stored; the administrator (person) meets the pack-owned refusal 409 (F1510), not the person-only one
    public async Task HCF48_AC1_GivenAiActor_WhenChangingTenHourLimit_ThenPersonOnlyAndValueKept()
    {
        var i = await ImpWorldAsync(fx, "48a1");
        var template = await ClockTemplateIdAsync(i.Org);
        var versions = await ClockVersionsAsync(i.Org, template);
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await R12Rec.InvokeAsync(i.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "ClockTemplateService", "PublishVersionAsync", NewVersionBody(), [template]);
        Assert.True(ex is CodedException { Status: 403, Code: PersonOnly }, "the AI actor is refused person-only: " + R12Rec.Show(ex));
        await OneHcRefusalAsync(fx, i.Org, seq, "ai", "the AI limit change");
        Assert.Equal(versions, await ClockVersionsAsync(i.Org, template));
        Assert.Equal(10, LimitHours());

        var person = await R9Calc.OpPostAsync(i.Admin, $"{HR1.V1}/clocks/templates/{template}/versions", NewVersionBody());
        var text = await person.Content.ReadAsStringAsync();
        Assert.True((int)person.StatusCode == 409 && text.Contains(PackOwnedTemplate, StringComparison.Ordinal), $"the person meets the pack-owned refusal: {(int)person.StatusCode} {text}");
        Assert.Equal(versions, await ClockVersionsAsync(i.Org, template));
    }

    [Fact] // HCF-48-AC3: an AI actor setting the life-safety flag on generator G-7 and each door flag on a door is refused and audited, nothing changes; Maria (person, Dana) sets them
    public async Task HCF48_AC3_GivenAiActor_WhenSettingProtectedFlags_ThenRefusedPersonSets()
    {
        var w = await WorldAsync(fx, "48a3");
        var g7 = await AssetAsync(fx, w, PowerClass, "G-7");
        var door = await DoorIdAsync(fx, w, "D-148");
        foreach (var (asset, code) in new[] { (g7, Flag), (door, Corridor), (door, Flammable) })
        {
            var before = await AuditAsync(fx, w, FlagRefused, asset);
            var ex = await R12Rec.InvokeAsync(w.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "AssetService", "SetPackFlagAsync", new { code, note = "Suggested by the assistant" }, [asset]);
            Assert.True(ex is CodedException { Status: 403 }, $"AI on {code}: refused 403: {R12Rec.Show(ex)}");
            Assert.Equal(before + 1, await AuditAsync(fx, w, FlagRefused, asset));
            Assert.Equal(0L, await LiveFlagAsync(fx, w, asset, code));
        }

        await FlagOkAsync(w.Dana, g7, Flag);
        await FlagOkAsync(w.Dana, door, Corridor);
        Assert.Equal(1L, await LiveFlagAsync(fx, w, g7, Flag));
        Assert.Equal(1L, await LiveFlagAsync(fx, w, door, Corridor));
    }

    [Theory] // HCF-48-AC3 / spec 9.8: the impairment_elapsed calculation run by an AI actor or a rule is 403 calculation_actor_not_allowed and stores no run
    [InlineData(ActorKind.Ai, "ai")]
    [InlineData(ActorKind.Rule, "rule")]
    public async Task HCF48_AC3_GivenNonPerson_WhenRunningImpairmentElapsed_ThenRefused(ActorKind kind, string source)
    {
        var i = await ImpWorldAsync(fx, "48el" + K(source));
        Now = At(6, 15, 8, 2);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        var body = new Dictionary<string, object?>
        {
            ["calculation"] = "impairment_elapsed", ["version"] = 1, ["occurredAt"] = Iso(At(6, 15, 9)), ["siteId"] = i.Site, ["subjectKind"] = "pack_record", ["subjectId"] = id,
            ["seriesKey"] = "impairment:" + id, ["parameterSetCode"] = null,
            ["inputs"] = new Dictionary<string, object?> { ["start_at"] = Iso(At(6, 15, 8)), ["end_at"] = Iso(At(6, 15, 9)), ["limit_hours"] = "10" },
        };
        var ex = await R12Rec.InvokeAsync(i.Org, kind, Guid.CreateVersion7(), source, "CalcRunService", "RunAsync", body);
        Assert.True(ex is CodedException { Status: 403, Code: CalcActorNotAllowed }, $"{source}: 403 {CalcActorNotAllowed}: {R12Rec.Show(ex)}");
        Assert.Equal(0L, await CalcRunsAsync(fx, i.Org, id));
    }

    [Fact] // HCF-48-AC4: an API key setting a door flag, sent five times with five distinct operation ids, answers five 403s and writes five refusal rows; the same id five times never changes anything; an AI actor aimed at Bravo's asset answers the unknown-id 404 before any refusal detail (no row in either organization)
    public async Task HCF48_AC4_GivenReplaysAndForeignTarget_WhenRefused_ThenOneRowPerRequestAnd404()
    {
        var w = await WorldAsync(fx, "48a4");
        var door = await DoorIdAsync(fx, w, "D-149");
        using var key = await KeyClientAsync(fx, w, "assets.view", "assets.edit");
        var before = await AuditAsync(fx, w, FlagRefused, door) + await AuditAsync(fx, w, RegulatedRefused, door);
        for (var n = 0; n < 5; n++)
            Assert.Equal(HttpStatusCode.Forbidden, (await KeyPostAsync(key, $"{HR1.Assets}/{door}/flags", new { code = Corridor, note = "Gateway" })).StatusCode);
        Assert.Equal(before + 5, await AuditAsync(fx, w, FlagRefused, door) + await AuditAsync(fx, w, RegulatedRefused, door));
        var op = Guid.NewGuid().ToString();
        for (var n = 0; n < 5; n++)
            Assert.Equal(HttpStatusCode.Forbidden, (await KeyPostAsync(key, $"{HR1.Assets}/{door}/flags", new { code = Corridor, note = "Gateway" }, op)).StatusCode);
        Assert.Equal(0L, await LiveFlagAsync(fx, w, door, Corridor));

        var b = await BravoWorldAsync(fx, "48a4");
        var bDoor = await DoorIdAsync(fx, b, "D-901");
        var seqA = await R12Rec.SeqAsync(fx, w.Org);
        var seqB = await R12Rec.SeqAsync(fx, b.Org);
        var ex = await R12Rec.InvokeAsync(w.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "AssetService", "SetPackFlagAsync", new { code = Corridor, note = "Assistant" }, [bDoor]);
        Assert.True(ex is CodedException { Status: 404 } || ex is NotFoundException, "the foreign asset is the unknown-id 404 first: " + R12Rec.Show(ex));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, w.Org, seqA));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, b.Org, seqB));
    }

    [Fact] // HCF-49-AC1: rule "end impairment when the work order closes" (action kind end_impairment) is 422 and nothing is stored; a set_field rule on the life-safety flag or the impairment start is 422; "notify the life-safety officer when the work order is completed" is accepted (positive control)
    public async Task HCF49_AC1_GivenRuleActions_WhenSaved_ThenOnlyTheClosedFourAndNoRegulatedField()
    {
        var w = await WorldAsync(fx, "49a1");
        var before = await fx.CountAsync(w.Org, "SELECT count(*) FROM app.automation_rule");
        var end = await R7Rules.CreateRuleAsync(w.Dana, R7Rules.Rule(R7Rules.Unique("End impairment on close"), R7Rules.EvCompleted, null,
            [R7Rules.Act("end_impairment", new() { ["recordType"] = ImpType })], [w.Plant1]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, end.StatusCode);
        foreach (var field in new[] { Flag, Corridor, "start_at", "restored_at", "response_value" })
        {
            var res = await R7Rules.CreateRuleAsync(w.Dana, R7Rules.Rule(R7Rules.Unique("Set " + field), R7Rules.EvCompleted, null,
                [R7Rules.Act("set_field", new() { ["field"] = field, ["value"] = "true" })], [w.Plant1]));
            Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"set_field {field} is 422: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }

        Assert.Equal(before, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.automation_rule"));
        var role = await fx.RoleIdAsync(w.Org, BaselineRoles.Administrator);
        var notify = await R7Rules.CreateRuleAsync(w.Dana, R7Rules.Rule(R7Rules.Unique("Tell the facilities lead"), R7Rules.EvCompleted, null,
            [R7Rules.NotifyRole(role, "Order {{number}} completed (synthetic)")], [w.Plant1]));
        Assert.True(notify.IsSuccessStatusCode, $"a notify rule is accepted: {(int)notify.StatusCode} {await notify.Content.ReadAsStringAsync()}");
    }

    public static IEnumerable<object[]> ServiceNonPersons() => HR2.NonPersons().Where(p => (ActorKind)p[0] != ActorKind.ServiceAccount);

    [Theory] // HCF-49-AC2 (table-driven): each non-person source adding an addendum to an open impairment is 403 regulated_action_person_only with ONE refusal row and no addendum
    [MemberData(nameof(ServiceNonPersons))]
    public async Task HCF49_AC2_GivenNonPerson_WhenAddendumOnImpairment_ThenPersonOnlyOneRow(ActorKind kind, string source, string dbKind)
    {
        var i = await ImpWorldAsync(fx, "49ad" + K(source));
        Now = At(6, 15, 8, 4);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await InvokeServiceAsync(i.Org, kind, ActorIdFor(kind, i), source, "PackRecordService", ["AddAddendum"],
            new { fieldCode = "reason", newValue = "Changed by an automated caller", reason = "Automated correction (QA)" }, [id]);
        IsPersonOnly(ex, source + " adds an addendum");
        await OneHcRefusalAsync(fx, i.Org, seq, dbKind, source + " adds an addendum");
        Assert.Equal(0L, await fx.CountAsync(i.Org, "SELECT count(*) FROM app.pack_record_addendum a WHERE to_jsonb(a)->>'pack_record_id' = @r", ("r", id.ToString())));
    }

    [Theory] // HCF-49-AC2 (table-driven): each non-person source signing slot 1 of an impairment is 403 regulated_action_person_only with ONE refusal row and no signature
    [MemberData(nameof(ServiceNonPersons))]
    public async Task HCF49_AC2_GivenNonPerson_WhenSigningImpairment_ThenPersonOnlyOneRow(ActorKind kind, string source, string dbKind)
    {
        var i = await ImpWorldAsync(fx, "49sg" + K(source), At(6, 15, 5)); // QA self-correction: the world exists before the 06:00 opening
        var id = await RestoredAsync(fx, i, At(6, 15, 6), At(6, 15, 7));
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await R12Rec.InvokeAsync(i.Org, kind, ActorIdFor(kind, i), source, "RecordSignatureService", "SignAsync",
            new { slotNo = 1, recordVersion = 1, meaning = SlotMeaning(), password = fx.Password }, [id], number: 1);
        IsPersonOnly(ex, source + " signs the restoration");
        await OneHcRefusalAsync(fx, i.Org, seq, dbKind, source + " signs the restoration");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, id));
    }

    [Theory] // HCF-49-AC2 (table-driven over the shipped content): for EVERY regulated Healthcare record type, a rule closing a record through the generic status route is 403 person-only with one row (the types are read from the file, so later rounds' types are covered)
    [MemberData(nameof(ServiceNonPersons))]
    public async Task HCF49_AC2_GivenEveryRegulatedType_WhenRuleCloses_ThenPersonOnly(ActorKind kind, string source, string dbKind)
    {
        var regulated = Items(Root(), "record_types").Where(t => (bool?)t["regulated"] == true).Select(t => (string)t["code"]!).ToList();
        Assert.Contains(ImpType, regulated);
        var i = await ImpWorldAsync(fx, "49ty" + K(source));
        Now = At(6, 15, 8, 4);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await InvokeServiceAsync(i.Org, kind, ActorIdFor(kind, i), source, "PackRecordService", ["ChangeStatus"], new { toStatus = "closed", reason = "Closed by automation (QA)" }, [id]);
        IsPersonOnly(ex, source + " closes " + ImpType);
        await OneHcRefusalAsync(fx, i.Org, seq, dbKind, source + " closes " + ImpType);
        Assert.Equal("open", (await RowAsync(fx, i.Org, id)).Status);
    }

    [Fact] // HCF-49-AC2 (API key over HTTP): an organization key with the record verbs it may hold is 403 regulated_action_person_only on the addendum and the status route; NC2 a person without the edit verb is 403 not person-only; NC1 Dana responds (the guard lets a person through)
    public async Task HCF49_AC2_GivenApiKeyAndNoVerbPerson_WhenWriting_ThenPersonOnlyAndForbidden()
    {
        var i = await ImpWorldAsync(fx, "49key");
        Now = At(6, 15, 8, 4);
        var id = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        using var key = await KeyClientAsync(fx, i.W, "pack_records.view", "pack_records.edit", "healthcare.view", "healthcare.create");
        foreach (var (path, body) in new (string, object)[]
                 {
                     ($"{PackRecords}/{id}/addenda", new { fieldCode = "reason", newValue = "Gateway", reason = "Gateway correction" }),
                     ($"{PackRecords}/{id}/status", new { toStatus = "closed", reason = "Gateway close" }),
                 })
        {
            var res = await KeyPostAsync(key, path, body);
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden && text.Contains(PersonOnly, StringComparison.Ordinal), $"the API key on {path}: 403 {PersonOnly}, got {(int)res.StatusCode} {text}");
        }

        var viewer = await VerbPersonAsync(fx, i, "Viv", i.Site, "pack_records.view", "healthcare.view");
        var nc2 = await R9Calc.OpPostAsync(viewer.Client, $"{PackRecords}/{id}/addenda", new { fieldCode = "reason", newValue = "Viewer", reason = "Viewer correction" });
        Assert.Equal(HttpStatusCode.Forbidden, nc2.StatusCode);
        Assert.DoesNotContain(PersonOnly, await nc2.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Now = At(6, 15, 8, 30);
        Assert.Equal(HttpStatusCode.Created, (await RespondAsync(i.Dana.Client, id, ResponseBody(Evacuated, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 25)))).StatusCode); // NC1
        Assert.Equal("open", (await RowAsync(fx, i.Org, id)).Status);
    }

    [Fact] // HCF-49-AC4 (cross-org): a Bravo rule actor naming Alpha's impairment id meets the unknown-id 404 (not visible, nothing written in Alpha); NC1 the Alpha record is unchanged
    public async Task HCF49_AC4_GivenBravoRule_WhenNamingAlphaRecord_Then404NothingWritten()
    {
        var a = await ImpWorldAsync(fx, "49a4");
        Now = At(6, 15, 8, 4);
        var id = await OpenOkAsync(a.Dana.Client, OpenBody(a, At(6, 15, 8)));
        var keep = Now;
        var b = await ImpWorldAsync(fx, "49a4b", keep);
        Now = keep;
        var seqA = await R12Rec.SeqAsync(fx, a.Org);
        var ex = await InvokeServiceAsync(b.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "PackRecordService", ["ChangeStatus"], new { toStatus = "closed", reason = "Rule (QA)" }, [id]);
        Assert.True(ex is NotFoundException || ex is CodedException { Status: 404 }, "the Alpha record is not visible to Bravo: " + R12Rec.Show(ex));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, a.Org, seqA));
        Assert.Equal("open", (await RowAsync(fx, a.Org, id)).Status);
    }
}
