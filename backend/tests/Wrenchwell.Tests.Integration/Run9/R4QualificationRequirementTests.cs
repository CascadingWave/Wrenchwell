using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4, PEN-30 qualification requirement mapping (AC1 to AC7) with the K527 rulings, red first: the template array joins the required set
/// read at assignment and by the planning readiness (a disclosed behaviour change); the new requirement rows (warn by default, block per row)
/// apply at assignment and at the other signings (work-order step signatures, pack record slot signings), never at verify (the existing verifier
/// 403 stays as built). AC1 to AC3 run on the real-clock Run 3 work-order organizations (WoQa, R3bQa, R4bQa); AC4, AC6, AC7 on the R3 pack
/// records (mutable clock). Routes and bodies: R4P S3, S7.
/// </summary>
public sealed class R4QualificationRequirementTests(TestDatabase fx)
{
    // ============================================================================ helpers (work orders, real clock)

    private sealed record WoSetup(WoQa.Ctx X, R3bQa.U Pln, Guid Type, string TypeName);

    private async Task<WoSetup> WorkAsync(string key, string typeName)
    {
        var x = await WoQa.SetupAsync(fx, key + "-" + Hex(4));
        var name = typeName + " " + Hex(4);
        var type = await R3bQa.QualTypeAsync(x.Admin, name);
        return new WoSetup(x, await R3bQa.UserAsync(fx, x, "PLN", "pla"), type, name);
    }

    private static async Task<Guid> TemplateOrderAsync(TestDatabase fx, WoQa.Ctx x, Guid woTemplate)
    {
        var body = WoQa.NewWo(x, title: "Replace pump seal", type: x.TypeCorrective);
        body["workOrderTemplateId"] = woTemplate;
        return (await WoQa.OrderInAsync(fx, x, "approved", body)).Id;
    }

    // ============================================================================ AC1 (gap fix)

    [Fact] // PEN-30-AC1 / K527 (red-first: today the template array is never read): template "Replace pump seal" names "Confined space entry"; Carla's expired 2026-10-01; the planner's assignment answers 409 qualification_warning naming the type and the date; with a reason it is made and qualification.warning_overridden and workorders.assignment.assigned are written
    public async Task PEN30_AC1_GivenTemplateRequirement_WhenAssigningExpiredPerson_ThenWarnsThenOverride()
    {
        var w = await WorkAsync("r4-p30-ac1", "Confined space entry");
        var template = await R4aQa.WoTemplateAsync(w.X.Admin, R4aQa.NewWoTemplate(w.X, R4aQa.Unique("Replace pump seal"), type: w.X.TypeCorrective, title: "Replace pump seal", qualifications: [w.Type]));
        var carla = await R3bQa.UserAsync(fx, w.X, "TEC", "carla", w.X.O.Org.SiteId);
        await R3bQa.AddQualAsync(w.X.Admin, carla.Id, w.Type, new DateOnly(2026, 10, 1));
        var wo = await TemplateOrderAsync(fx, w.X, template);

        var warned = await WoQa.RefusedAsync(await R3bQa.AssignAsync(w.Pln.Client, wo, [carla.Id]), HttpStatusCode.Conflict, QualWarning, "assign without a reason");
        var warning = Assert.Single(R3bQa.Warnings(warned), x => (string?)x["userId"] == carla.Id.ToString());
        Assert.Equal((w.TypeName, "expired", "2026-10-01"), ((string?)warning["typeName"], (string?)warning["status"], (string?)warning["expiresOn"]));
        Assert.Equal(0L, await R3bQa.RowsAsync(fx, w.X.Org, wo));

        await R3bQa.AssignOkAsync(w.Pln.Client, wo, [carla.Id], ack: true, reason: "No other certified tech on shift");
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, w.X.Org, wo));
        Assert.Equal(1L, await R3bQa.OverridesAsync(fx, w.X.Org, carla.Id, wo));
        Assert.Equal(1L, await R3bQa.AssignAuditAsync(fx, w.X.Org, Assigned, wo));
    }

    [Fact] // K527 (disclosed behaviour change): the planning readiness of an order from that template names the template's type for the assigned person who lacks it (the Scheduling readers merge the template array)
    public async Task K527_GivenTemplateRequirement_WhenReadinessRead_ThenTemplateTypeNamed()
    {
        var w = await WorkAsync("r4-k527-ready", "Confined space entry");
        var template = await R4aQa.WoTemplateAsync(w.X.Admin, R4aQa.NewWoTemplate(w.X, R4aQa.Unique("Replace pump seal"), type: w.X.TypeCorrective, title: "Replace pump seal", qualifications: [w.Type]));
        var carla = await R3bQa.UserAsync(fx, w.X, "TEC", "carla", w.X.O.Org.SiteId);
        var wo = await TemplateOrderAsync(fx, w.X, template);
        await R3bQa.AssignOkAsync(w.Pln.Client, wo, [carla.Id], ack: true, reason: "Training buddy on site");
        var res = await w.X.Admin.GetAsync($"/api/v1/scheduling/work-orders/{wo}/readiness");
        var text = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"readiness: {(int)res.StatusCode} {text}");
        Assert.Contains(w.TypeName, text, StringComparison.Ordinal);
    }

    // ============================================================================ AC2

    [Fact] // PEN-30-AC2: a row on asset class "Walk-in cooler" for "Refrigerant handling, Type II": assigning a person without it answers 409 qualification_warning (missing); after the row is retired the same assignment is made without a warning
    public async Task PEN30_AC2_GivenAssetClassRow_WhenAssignedThenRetired_ThenWarnsThenNot()
    {
        var w = await WorkAsync("r4-p30-ac2", "Refrigerant handling, Type II");
        var cooler = await fx.ClassAsync(w.X.Org, "Walk-in cooler " + Hex(4));
        var asset = await R4Assets.CreateAssetAsync(w.X.Admin, R4Assets.NewAsset(cooler, w.X.S.Room1, "Walk-in cooler 2", WoQa.Tag("WIC")));
        var row = R9Calc.Id(await ReqOkAsync(w.X.Admin, ReqBody("asset_class", cooler, null, w.Type)));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, ReqCreated, row));
        var tec = await R3bQa.UserAsync(fx, w.X, "TEC", "tom", w.X.O.Org.SiteId);
        var wo = (await WoQa.OrderInAsync(fx, w.X, "approved", WoQa.NewWo(w.X, title: "Cooler not holding temperature", assets: [asset]))).Id;

        var merged = await R9Calc.ListAsync(w.Pln.Client, $"{WoQa.Base}/{wo}/qualification-requirements");
        Assert.Contains(merged, r => R9Calc.G(r, "qualificationTypeId") == w.Type);

        var warned = await WoQa.RefusedAsync(await R3bQa.AssignAsync(w.Pln.Client, wo, [tec.Id]), HttpStatusCode.Conflict, QualWarning, "assign without the type");
        Assert.Contains(R3bQa.Warnings(warned), x => (string?)x["status"] == "missing" && (string?)x["typeName"] == w.TypeName);

        Assert.True((await RetireReqAsync(w.X.Admin, row)).IsSuccessStatusCode, "retire the row");
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, ReqRetired, row));
        Assert.NotNull(R9Calc.S(await ReqAsync(w.X.Admin, row), "retiredAt")); // never deleted
        await R3bQa.AssignOkAsync(w.Pln.Client, wo, [tec.Id]);
        Assert.Equal(0L, await R3bQa.OverridesAsync(fx, w.X.Org, tec.Id, wo));
    }

    [Theory] // PEN-30 design (negative): a record_type row with a subject id, an asset_class row with a subject code, a row with neither and an unknown subject kind answer 422 requirement_subject_invalid; nothing stored
    [InlineData("record_type", true, true)]
    [InlineData("asset_class", false, true)]
    [InlineData("asset_class", false, false)]
    [InlineData("vehicle", true, false)]
    public async Task PEN30_GivenInvalidSubject_WhenCreated_Then422(string kind, bool withId, bool withCode)
    {
        var x = await OrgAsync(fx, "p30-subj-" + kind[..3] + withId + withCode);
        var type = await QualTypeAsync(x.AdminA, "Lockout authorized " + Hex(4));
        var cls = await fx.ClassAsync(x.Org, "Walk-in cooler " + Hex(4));
        await R9Calc.RefusedAsync(await CreateReqAsync(x.AdminA, ReqBody(kind, withId ? cls : null, withCode ? R3Sig.Slotted : null, type)), 422, "requirement_subject_invalid", null, $"{kind}/{withId}/{withCode}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.qualification_requirement"));
    }

    [Fact] // PEN-30 design: an enforcement other than warn|block is 422; block on create without a reason is 422 reason_required; a planner (qualifications.view, no administer) creating a row gets 403; nothing stored
    public async Task PEN30_GivenBadEnforcementOrNoAdminister_WhenCreated_ThenRefused()
    {
        var x = await OrgAsync(fx, "p30-enf");
        var type = await QualTypeAsync(x.AdminA, "Lockout authorized " + Hex(4));
        Assert.Equal(422, (int)(await CreateReqAsync(x.AdminA, ReqBody("record_type", null, R3Sig.Slotted, type, enforcement: "stop"))).StatusCode);
        await R9Calc.RefusedAsync(await CreateReqAsync(x.AdminA, ReqBody("record_type", null, R3Sig.Slotted, type, enforcement: "block")), 422, ReasonRequired, null, "block without a reason");
        var viewer = await PersonAsync(fx, x, "Vic", [], "qualifications.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateReqAsync(viewer.Client, ReqBody("record_type", null, R3Sig.Slotted, type))).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.qualification_requirement"));
    }

    [Fact] // PEN-30 (same transaction): with identity.qualificationrequirement.created refused by the database the create fails and leaves no row
    public async Task PEN30_GivenAuditRefused_WhenCreated_ThenNoRow()
    {
        var x = await OrgAsync(fx, "p30-audit");
        var type = await QualTypeAsync(x.AdminA, "Lockout authorized " + Hex(4));
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, ReqCreated, () => CreateReqAsync(x.AdminA, ReqBody("record_type", null, R3Sig.Slotted, type)));
        Assert.False(res.IsSuccessStatusCode, $"create with its audit refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.qualification_requirement"));
    }

    // ============================================================================ AC3 (work-order signing, warn)

    [Fact] // PEN-30-AC3: a work-order signature (checklist sign-off step) on an order whose template requires "Electrical safety", signer without it: 409 qualification_warning and no signature; with qualificationAckReason the signature is stored and identity.qualification.signing_warning_overridden written once
    public async Task PEN30_AC3_GivenTemplateRequirement_WhenSigningWithoutThenWithReason_ThenWarnThenSigned()
    {
        var w = await WorkAsync("r4-p30-ac3", "Electrical safety");
        await R4bQa.SignatureRulesAsync(fx, w.X, throttleCount: 10, noticeCount: 10);
        var tec = await R4bQa.PersonAsync(fx, w.X, "TEC", "tess", false, w.X.O.Org.SiteId);
        var (checklist, _) = await R4bQa.TemplateAsync(w.X, "Closeout sign-off", [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", "Technician sign-off", meaning: "Completed")]);
        var template = await R4aQa.WoTemplateAsync(w.X.Admin, R4aQa.NewWoTemplate(w.X, R4aQa.Unique("Panel rewire"), checklist, w.X.TypeCorrective, title: "Panel rewire", qualifications: [w.Type]));
        var wo = await TemplateOrderAsync(fx, w.X, template);
        await R3bQa.AssignOkAsync(w.X.Admin, wo, [tec.Id], ack: true, reason: "Only electrician on shift");
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");
        var step = await R4aQa.StepIdAsync(w.X.Admin, wo, "Technician sign-off");

        object Body(string? reason) => new
        {
            subjectType = "work_order_step", subjectId = step, meaning = "Completed", signerRole = (string?)null, credential = (string?)null, pin = (string?)null,
            secondFactor = (string?)null, occurredAt = (DateTimeOffset?)null, qualificationAckReason = reason,
        };

        var first = await R4bQa.SignAsync(tec.Client, Body(null));
        var text = await TextAsync(first);
        Assert.True(first.StatusCode == HttpStatusCode.Conflict && text.Contains(QualWarning, StringComparison.Ordinal), $"first signing: {(int)first.StatusCode} {text}");
        Assert.Contains(w.TypeName, text, StringComparison.Ordinal);
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, w.X.Org, step));

        await R4bQa.SignedAsync(await R4bQa.SignAsync(tec.Client, Body("Supervisor Ray Guidry confirmed on the floor")), "signing with the reason");
        Assert.Equal(1L, await R4bQa.SignatureRowsAsync(fx, w.X.Org, step));
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (coalesce(reason, '') || coalesce(new_value::text, '')) LIKE '%Ray Guidry%'",
            ("a", SigningOverridden)));
    }

    // ============================================================================ helpers (pack records, mutable clock)

    private sealed record Pack(R9Calc.Ctx X, Guid Type, string TypeName, R2Pack.Person Dana, Guid Rec, Guid Row);

    private async Task<Pack> PackAsync(string key, string? enforcement = null)
    {
        var x = await R3Sig.OrgAsync(fx, "r4-" + key);
        Now = R3Sig.Day16(8);
        var name = "Lockout authorized " + Hex(4);
        var type = await QualTypeAsync(x.AdminA, name);
        var row = R9Calc.Id(await ReqOkAsync(x.AdminA, ReqBody("record_type", null, R3Sig.Slotted, type)));
        if (enforcement == "block") await R9Calc.OkAsync(await EnforceAsync(x.AdminA, row, "block", "Pack rule 4.2"), "set block");
        var dana = await R3Sig.SignerAsync(fx, x, "Dana");
        var rec = await R3Sig.SlottedAsync(dana.Client, x, "CA-" + Hex(4).ToUpperInvariant());
        return new Pack(x, type, name, dana, rec, row);
    }

    private static async Task<HttpResponseMessage> SignSlotAsync(TestDatabase fx, R2Pack.Person p, Guid rec, string? reason)
    {
        var body = R3Sig.SigBody(1, await R3Sig.VersionAsync(p.Client, rec), fx.Password, null);
        body["qualificationAckReason"] = reason;
        return await R3Sig.PostSigAsync(p.Client, rec, body);
    }

    // ============================================================================ AC4

    [Fact] // PEN-30-AC4: record type slotted action with a row set to block by an administrator with reason "Pack rule 4.2" (identity.qualificationrequirement.enforcement_changed); a signer without the qualification signs slot 1 with and without a reason: 409 qualification_required with the exact sentence, no signature, identity.qualification.signing_blocked written; a fresh row stays warn
    public async Task PEN30_AC4_GivenBlockRow_WhenSigning_Then409RequiredExactNoSignature()
    {
        var p = await PackAsync("p30-ac4", "block");
        Assert.Equal(1L, await AuditAsync(fx, p.X.Org, ReqEnforcement, p.Row));
        Assert.Contains("Pack rule 4.2", await AuditTextAsync(fx, p.X.Org, ReqEnforcement, p.Row), StringComparison.Ordinal);
        var sentence = $"You do not hold the required qualification: {p.TypeName} (missing). This record type blocks signing until it is current.";

        Now = R3Sig.Day16(9);
        await R9Calc.RefusedAsync(await SignSlotAsync(fx, p.Dana, p.Rec, null), 409, QualRequired, sentence, "block without a reason");
        Now = R3Sig.Day16(9, 5);
        await R9Calc.RefusedAsync(await SignSlotAsync(fx, p.Dana, p.Rec, "I was trained last week"), 409, QualRequired, sentence, "block with a reason");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.X.Org, p.Rec));
        Assert.True(await AuditAsync(fx, p.X.Org, SigningBlocked) >= 1, "identity.qualification.signing_blocked written");

        var other = await QualTypeAsync(p.X.AdminA, "Hot work " + Hex(4));
        var fresh = await ReqOkAsync(p.X.AdminA, ReqBody("record_type", null, R3Sig.Slotted, other));
        Assert.Equal("warn", R9Calc.S(fresh, "enforcement"));
    }

    [Fact] // PEN-30-AC4 control: with the qualification current the same block row lets the signer sign slot 1 (nothing extra audited)
    public async Task PEN30_AC4_Control_GivenQualificationHeld_WhenSigning_ThenSigned()
    {
        var p = await PackAsync("p30-ac4c", "block");
        await AddQualOkAsync(p.X.AdminA, p.Dana.Id, QualBody(p.Type, "2027-01-04", "2028-01-04"));
        Now = R3Sig.Day16(9);
        await R9Calc.OkAsync(await SignSlotAsync(fx, p.Dana, p.Rec, null), "signing with the qualification");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, p.X.Org, p.Rec));
        Assert.Equal(0L, await AuditAsync(fx, p.X.Org, SigningBlocked));
    }

    [Fact] // PEN-30 spec 3.2: setting block needs a reason (422 reason_required, enforcement unchanged); a row changed back to warn with a reason audits enforcement_changed again
    public async Task PEN30_GivenEnforcementFlip_WhenReasonMissingOrGiven_ThenRefusedOrAudited()
    {
        var p = await PackAsync("p30-flip");
        await R9Calc.RefusedAsync(await EnforceAsync(p.X.AdminA, p.Row, "block", "  "), 422, ReasonRequired, null, "block without a reason");
        Assert.Equal("warn", R9Calc.S(await ReqAsync(p.X.AdminA, p.Row), "enforcement"));
        await R9Calc.OkAsync(await EnforceAsync(p.X.AdminA, p.Row, "block", "Pack rule 4.2"), "block");
        await R9Calc.OkAsync(await EnforceAsync(p.X.AdminA, p.Row, "warn", "Shift cover problem, back to warn"), "warn");
        Assert.Equal(2L, await AuditAsync(fx, p.X.Org, ReqEnforcement, p.Row));
    }

    // ============================================================================ AC5

    [Fact] // PEN-30-AC5: B's administrator reads, updates and retires A's requirement and creates a row naming A's qualification type: each the same 404 body as an unknown id; NC: A's administrator reads it; an out-of-site administrator asking the requirements of a South order gets the 404 of an unknown order
    public async Task PEN30_AC5_GivenOtherOrganization_WhenUsingRequirementIds_Then404LikeUnknown()
    {
        var a = await PackAsync("p30-ac5a");
        var b = await PackAsync("p30-ac5b");
        var c = b.X.AdminA;
        var unknownId = Guid.CreateVersion7();
        Assert.Equal(await Inv.NotFoundBodyAsync(await c.GetAsync($"{Requirements}/{unknownId}"), "unknown"), await Inv.NotFoundBodyAsync(await c.GetAsync($"{Requirements}/{a.Row}"), "B reads A's row"));
        var body = ReqBody("record_type", null, R3Sig.Slotted, b.Type, enforcement: "block", reason: "stranger", rowVersion: 1);
        Assert.Equal(await Inv.NotFoundBodyAsync(await PutReqAsync(c, unknownId, body), "unknown put"), await Inv.NotFoundBodyAsync(await PutReqAsync(c, a.Row, body), "B updates A's row"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await RetireReqAsync(c, unknownId), "unknown retire"), await Inv.NotFoundBodyAsync(await RetireReqAsync(c, a.Row), "B retires A's row"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await CreateReqAsync(c, ReqBody("record_type", null, R3Sig.Slotted, Guid.CreateVersion7())), "unknown type"),
            await Inv.NotFoundBodyAsync(await CreateReqAsync(c, ReqBody("record_type", null, R3Sig.Slotted, a.Type)), "B names A's type"));
        Assert.DoesNotContain(await R9Calc.ListAsync(c, Requirements), r => R9Calc.Id(r) == a.Row);

        var row = await ReqAsync(a.X.AdminA, a.Row); // NC
        Assert.Equal(("warn", null), (R9Calc.S(row, "enforcement"), R9Calc.S(row, "retiredAt")));

        var wo = await OrderAsync(fx, a.X);
        Assert.Equal(await Inv.NotFoundBodyAsync(await a.X.OutOfSite.GetAsync($"{Wo}/{Guid.CreateVersion7()}/qualification-requirements"), "unknown order"),
            await Inv.NotFoundBodyAsync(await a.X.OutOfSite.GetAsync($"{Wo}/{wo}/qualification-requirements"), "out-of-site order"));
        Assert.Equal(HttpStatusCode.OK, (await a.X.AdminA.GetAsync($"{Wo}/{wo}/qualification-requirements")).StatusCode);
    }

    // ============================================================================ AC6

    [Fact] // PEN-30-AC6: warned at 10:00, the row flipped to block at 10:01, the retry with a reason at 10:02 is refused 409 qualification_required (re-evaluated in the signing transaction); no signature
    public async Task PEN30_AC6_GivenWarnedThenBlocked_WhenRetriedWithReason_ThenRequired()
    {
        var p = await PackAsync("p30-ac6");
        Now = R3Sig.Day16(10);
        await R9Calc.RefusedAsync(await SignSlotAsync(fx, p.Dana, p.Rec, null), 409, QualWarning, p.TypeName, "warn at 10:00");
        Now = R3Sig.Day16(10, 1);
        await R9Calc.OkAsync(await EnforceAsync(p.X.AdminA, p.Row, "block", "Pack rule 4.2"), "block at 10:01");
        Now = R3Sig.Day16(10, 2);
        await R9Calc.RefusedAsync(await SignSlotAsync(fx, p.Dana, p.Rec, "Supervisor confirmed on the floor"), 409, QualRequired, null, "retry at 10:02");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.X.Org, p.Rec));
    }

    [Fact] // PEN-30-AC6 / spec 3.3 warn rows: a warn row signed with a reason stores the signature and identity.qualification.signing_warning_overridden in the same transaction (a refused audit row leaves no signature)
    public async Task PEN30_AC6_GivenWarnRow_WhenSignedWithReason_ThenSignedAndOverrideAuditedInSameTransaction()
    {
        var p = await PackAsync("p30-ac6w");
        Now = R3Sig.Day16(10);
        var refused = await R9Calc.WithAuditRefusedAsync(fx, p.X.Org, SigningOverridden, () => SignSlotAsync(fx, p.Dana, p.Rec, "Supervisor confirmed on the floor"));
        Assert.False(refused.IsSuccessStatusCode, $"the override audit is refused: {(int)refused.StatusCode}");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.X.Org, p.Rec));
        Now = R3Sig.Day16(10, 5);
        await R9Calc.OkAsync(await SignSlotAsync(fx, p.Dana, p.Rec, "Supervisor confirmed on the floor"), "signing with the reason");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, p.X.Org, p.Rec));
        Assert.Equal(1L, await AuditAsync(fx, p.X.Org, SigningOverridden));
    }

    [Fact] // PEN-30-AC6 (concurrency): two administrators change the enforcement of the same row at the same row version: exactly one wins, the other gets 409 concurrent_update
    public async Task PEN30_AC6_GivenConcurrentEnforcementChanges_WhenBothSent_ThenOneWinsOther409()
    {
        var p = await PackAsync("p30-ac6c");
        var rv = (int)(await ReqAsync(p.X.AdminA, p.Row))["rowVersion"]!;
        var results = await Task.WhenAll(EnforceAsync(p.X.AdminA, p.Row, "block", "Pack rule 4.2", rv), EnforceAsync(p.X.AdminB, p.Row, "block", "Audit finding 7", rv));
        Assert.Single(results, r => r.IsSuccessStatusCode);
        var loser = results.Single(r => !r.IsSuccessStatusCode);
        await R9Calc.RefusedAsync(loser, 409, ConcurrentUpdate, null, "the second change");
        Assert.Equal(1L, await AuditAsync(fx, p.X.Org, ReqEnforcement, p.Row));
    }

    // ============================================================================ AC7

    [Fact] // PEN-30-AC7: a block row and a qualification lookup that raises an error: the signing answers 409 qualification_unconfirmed "Cannot confirm the qualification, try again." and no signature is stored
    public async Task PEN30_AC7_GivenLookupFailing_WhenSigningBlockRow_Then409Unconfirmed()
    {
        var p = await PackAsync("p30-ac7", "block");
        // QA amendment: the S7 policy fires only on a qualification row the gate actually reads (an index lookup by person reads no row of a
        // person without any), so the signer holds a qualification of ANOTHER type: the required one is still missing, and the read raises
        var otherType = await QualTypeAsync(p.X.AdminA, "Forklift licence " + Hex(4));
        await AddQualOkAsync(p.X.AdminA, p.Dana.Id, QualBody(otherType, "2027-01-04", "2028-01-04"));
        Now = R3Sig.Day16(11);
        var res = await WithQualificationLookupFailingAsync(fx, p.X.Org, () => SignSlotAsync(fx, p.Dana, p.Rec, null));
        await R9Calc.RefusedAsync(res, 409, QualUnconfirmed, UnconfirmedText, "lookup failing in block mode");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.X.Org, p.Rec));
    }

    [Fact] // PEN-30 spec 3.3 (cannot evaluate, warn): the lookup failing on a warn row answers 409 qualification_warning without a reason; no signature
    public async Task PEN30_GivenLookupFailingWarnRow_WhenSigningWithoutReason_ThenWarning()
    {
        var p = await PackAsync("p30-ac7w");
        // QA amendment: the S7 policy fires only on a qualification row the gate actually reads (an index lookup by person reads no row of a
        // person without any), so the signer holds a qualification of ANOTHER type: the required one is still missing, and the read raises
        var otherType = await QualTypeAsync(p.X.AdminA, "Forklift licence " + Hex(4));
        await AddQualOkAsync(p.X.AdminA, p.Dana.Id, QualBody(otherType, "2027-01-04", "2028-01-04"));
        Now = R3Sig.Day16(11);
        var res = await WithQualificationLookupFailingAsync(fx, p.X.Org, () => SignSlotAsync(fx, p.Dana, p.Rec, null));
        await R9Calc.RefusedAsync(res, 409, QualWarning, null, "lookup failing in warn mode");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.X.Org, p.Rec));
    }

    [Fact] // K527 / PK2 control: a block row on another record type (extension request) does not gate the slotted action: the gate is per row, nothing global
    public async Task K527_GivenNoRowForType_WhenSigning_ThenNoGate()
    {
        var x = await R3Sig.OrgAsync(fx, "r4-k527-none");
        Now = R3Sig.Day16(8);
        var type = await QualTypeAsync(x.AdminA, "Lockout authorized " + Hex(4));
        await ReqOkAsync(x.AdminA, ReqBody("record_type", null, R3Sig.Extension, type, enforcement: "block", reason: "Pack rule 4.2"));
        var dana = await R3Sig.SignerAsync(fx, x, "Dana");
        var rec = await R3Sig.SlottedAsync(dana.Client, x);
        Now = R3Sig.Day16(9);
        await R9Calc.OkAsync(await SignSlotAsync(fx, dana, rec, null), "a type no row names signs as before");
    }
}
