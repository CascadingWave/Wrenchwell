using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6a, separation of duties at verify (WOM-29 AC1-AC5; Closeout spec 6.2; contract F92: refusal 403 wo_separation_of_duties
/// with the reason in words - WOM-29 AC1's 409 is overruled; the doer set is the completer, anyone with a time entry or a step result,
/// any assignee, the assignee who started it, plus the creator unless closeout.verifier_may_be_creator is on (then exception_kind
/// creator_may_verify, audited); live delegations are looked up directly; a missing required qualification is refused).
/// Routes and shapes: <see cref="R6aQa"/> H1-H5, H15-H18.
/// </summary>
public sealed class SeparationOfDutiesTests(TestDatabase fx)
{
    /// <summary>The refusal: 403 wo_separation_of_duties with a non-empty reason; nothing changes; one verification_refused audit more.</summary>
    private async Task<string> RefusedAsync(WoQa.Ctx x, Guid wo, R3bQa.U who, string what, string? mustSay = null)
    {
        var refusals = await AuditAsync(fx, x.Org, WoVerificationRefused, wo);
        var json = await WoQa.RefusedAsync(await VerifyAsync(who.Client, wo), HttpStatusCode.Forbidden, SeparationCode, what);
        var reason = (string?)json?["reason"] ?? (string?)json?["detail"] ?? string.Empty;
        Assert.False(string.IsNullOrWhiteSpace(reason), $"{what}: the reason is given in words: {json?.ToJsonString()}");
        if (mustSay is not null) Assert.Contains(mustSay, reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(refusals + 1, await AuditAsync(fx, x.Org, WoVerificationRefused, wo));
        Assert.Equal(0L, await CloseoutSignaturesAsync(fx, x.Org, wo, "verifier"));
        return json!.ToJsonString();
    }

    [Fact] // WOM-29-AC1 / F92: a supervisor who completed the safety-flagged order (and holds verify) is refused 403 wo_separation_of_duties naming the rule; it stays Completed; verification_refused is audited
    public async Task WOM29_AC1_GivenCompleterHoldingVerify_WhenVerifying_ThenRefusedWithReasonAndAudited()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-sod-completer");
        var sup = await SignerAsync(fx, x, "SUP", "did", x.O.Org.SiteId);
        var wo = await SafetyCompletedAsync(fx, x, sup);

        await RefusedAsync(x, wo, sup, "completer verifies", "complete");
    }

    [Fact] // WOM-29-AC3 / spec 6.2: a supervisor who recorded time on the order is not independent ("You recorded time on this order"); a supervisor not on the order verifies
    public async Task WOM29_AC3_GivenSupervisorWithTimeEntry_WhenVerifying_ThenRefusedAndIndependentOneVerifies()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-sod-time");
        var tec = await SignerAsync(fx, x, "TEC", "tm", x.O.Org.SiteId);
        var helper = await SignerAsync(fx, x, "SUP", "helped");
        var other = await SignerAsync(fx, x, "SUP", "indep");
        var wo = await SafetyInProgressAsync(fx, x, tec);
        await R5aQa.AddTimeOkAsync(helper.Client, wo, 1.5m);
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found"));

        await RefusedAsync(x, wo, helper, "helper with time verifies", "time");
        await VerifyOkAsync(other.Client, wo);
        Assert.Equal("closed", await WoQa.DbStatusAsync(fx, x.Org, wo));
    }

    [Fact] // spec 6.2 doer set: an assignee who did nothing and a person who recorded a step result are both refused
    public async Task WOM29_GivenAssigneeAndStepRecorder_WhenVerifying_ThenBothRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-sod-assignee");
        var tec = await SignerAsync(fx, x, "TEC", "as", x.O.Org.SiteId);
        var coAssignee = await SignerAsync(fx, x, "SUP", "coassign");
        var stepper = await SignerAsync(fx, x, "SUP", "stepper");
        var (t, _) = await R4aQa.PublishedAsync(x.Admin, R4aQa.Unique("Guard check"), [R4aQa.Step("check", "Guard refitted")]);
        var body = R4aQa.With(WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [x.SafetyAsset], description: "Guard check"), t);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", body);
        await R3bQa.AssignOkAsync(x.Admin, wo, [tec.Id, coAssignee.Id], ack: true, reason: "QA set-up");
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");
        await R4aQa.RecordOkAsync(stepper.Client, wo, await R4aQa.StepIdAsync(x.Admin, wo, "Guard refitted"), "passed");
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found"));

        await RefusedAsync(x, wo, coAssignee, "co-assignee verifies", "assign");
        await RefusedAsync(x, wo, stepper, "step recorder verifies");
    }

    [Fact] // spec 6.2 (b) / F92: the creator may not verify by default; with closeout.verifier_may_be_creator on, the creator verifies and the round records exception_kind creator_may_verify, which the audit carries
    public async Task WOM29_GivenCreator_WhenVerifying_ThenRefusedByDefaultAndAuditedExceptionWhenConfigured()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-sod-creator");
        var tec = await SignerAsync(fx, x, "TEC", "cr", x.O.Org.SiteId);
        var creator = await SignerAsync(fx, x, "ADM", "creator");
        var body = WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [x.SafetyAsset]);
        var first = WoQa.Id(await WoQa.CreateOkAsync(creator.Client, body));
        await WoQa.StepAsync(x.Admin, first, "approve");
        await R3bQa.AssignOkAsync(x.Admin, first, [tec.Id], ack: true, reason: "QA set-up");
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, first), "start");
        await CompleteOkAsync(tec.Client, first, Closeout("nothing_found"));

        await RefusedAsync(x, first, creator, "creator verifies (exception off)", "creat");

        await CloseoutRulesAsync(fx, x, creatorMayVerify: true);
        await VerifyOkAsync(creator.Client, first);
        var round = await CloseoutRowAsync(fx, x.Org, first);
        Assert.Equal("creator_may_verify", (string?)round["exception_kind"]);
        Assert.Contains("creator_may_verify", await AuditTextAsync(fx, x.Org, WoVerified, first) + await AuditTextAsync(fx, x.Org, CloseoutVerified, first), StringComparison.Ordinal);
    }

    [Fact] // WOM-29-AC2 / F92: a supervisor who did the repair delegated work orders to another supervisor: the delegate (who holds verify in their own right) is refused, the live delegation is looked up even when it is not used; the refusal mentions the delegation
    public async Task WOM29_AC2_GivenDelegateOfADoer_WhenVerifying_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-sod-deleg");
        var tec = await SignerAsync(fx, x, "TEC", "dl", x.O.Org.SiteId);
        var doer = await SignerAsync(fx, x, "SUP", "doer");
        var delegate_ = await SignerAsync(fx, x, "SUP", "delegate");
        var wo = await SafetyInProgressAsync(fx, x, tec);
        await R5aQa.AddTimeOkAsync(doer.Client, wo, 2m);
        await CompleteOkAsync(tec.Client, wo, Closeout("found"));
        var today = await fx.TodayAsync(x.Org);
        await R3bQa.DelegateAsync(doer.Client, delegate_.Id, today, today.AddDays(5));

        await RefusedAsync(x, wo, delegate_, "delegate of the doer verifies", "delegat");
        await RefusedAsync(x, wo, doer, "the doer verifies");
    }

    [Fact] // WOM-29-AC2 / spec 6.2 (d): the completer delegated to a supervisor lacking the qualification the type requires: refused, and the qualification is named
    public async Task WOM29_AC2_GivenDelegateWithoutQualification_WhenVerifying_ThenQualificationNamed()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-sod-qual");
        var qualName = R4aQa.Unique("Pressure vessel ticket");
        var qual = await R3bQa.QualTypeAsync(x.Admin, qualName);
        await R3bQa.SetTypeAsync(x.Admin, x.TypeRoutinePm, requiredQualifications: [qual]);
        var tec = await SignerAsync(fx, x, "TEC", "ql", x.O.Org.SiteId);
        await R3bQa.AddQualAsync(x.Admin, tec.Id, qual, DateOnly.FromDateTime(DateTime.UtcNow.AddYears(1)));
        var noQual = await SignerAsync(fx, x, "SUP", "noq");
        var qualified = await SignerAsync(fx, x, "SUP", "hasq");
        await R3bQa.AddQualAsync(x.Admin, qualified.Id, qual, DateOnly.FromDateTime(DateTime.UtcNow.AddYears(1)));
        var wo = await SafetyCompletedAsync(fx, x, tec);

        var refused = await WoQa.RefusedAsync(await VerifyAsync(noQual.Client, wo), HttpStatusCode.Forbidden, QualificationCode, "verifier without the qualification");
        Assert.Contains(qualName, refused!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        await VerifyOkAsync(qualified.Client, wo);
    }

    [Fact] // WOM-29-AC3: the doer set cannot use remote verification either: a supervisor with time on the order is refused remotely as not independent
    public async Task WOM29_AC3_GivenSupervisorWithTimeEntry_WhenVerifyingRemotely_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-sod-remote");
        var tec = await SignerAsync(fx, x, "TEC", "rm", x.O.Org.SiteId);
        var helper = await SignerAsync(fx, x, "SUP", "helped");
        var wo = await SafetyInProgressAsync(fx, x, tec);
        await R5aQa.AddTimeOkAsync(helper.Client, wo, 1m);
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found"));

        await WoQa.RefusedAsync(await VerifyRemoteAsync(helper.Client, wo), HttpStatusCode.Forbidden, SeparationCode, "helper verifies remotely");
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
    }

    [Fact] // WOM-29-AC4: a view-only user gets 403 and organization B 404 on the verify route; nothing changes
    public async Task WOM29_AC4_GivenViewOnlyAndOrgB_WhenCallingVerify_Then403And404()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-sod-perm");
        var tec = await SignerAsync(fx, x, "TEC", "pm", x.O.Org.SiteId);
        var wo = await SafetyCompletedAsync(fx, x, tec);
        var viewer = await R3bQa.RoleUserAsync(fx, x, "vw", "work_orders.view");
        var b = await WoQa.SetupAsync(fx, "r6a-sod-perm-b");

        await WoQa.RefusedAsync(await VerifyAsync(viewer.Client, wo), HttpStatusCode.Forbidden, null, "view-only verifies");
        await WoQa.RefusedAsync(await VerifyAsync(b.Admin, wo, rvFrom: x.Admin), HttpStatusCode.NotFound, null, "org B verifies");
        await WoQa.RefusedAsync(await VerifyRemoteAsync(b.Admin, wo, rvFrom: x.Admin), HttpStatusCode.NotFound, null, "org B verifies remotely");
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
    }

    [Fact] // WOM-29-AC5 (Priya): the refusal names the rule in one sentence and never reveals who else could verify
    public async Task WOM29_AC5_GivenRefusal_WhenRead_ThenOneSentenceAndNoOtherNames()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-sod-words");
        var sup = await SignerAsync(fx, x, "SUP", "did", x.O.Org.SiteId);
        var eligible = await SignerAsync(fx, x, "SUP", "elig");
        var wo = await SafetyCompletedAsync(fx, x, sup);

        var body = await RefusedAsync(x, wo, sup, "completer verifies");
        Assert.DoesNotContain(eligible.Name, body, StringComparison.Ordinal);
        Assert.DoesNotContain(eligible.Id.ToString(), body, StringComparison.Ordinal);
        var reason = (string?)System.Text.Json.Nodes.JsonNode.Parse(body)?["reason"] ?? (string?)System.Text.Json.Nodes.JsonNode.Parse(body)?["detail"] ?? string.Empty;
        Assert.True(reason.TrimEnd('.').Split(". ").Length == 1, $"one sentence: {reason}");
    }
}
