using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15e;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R5, FDA-07 (hygiene-design review shell, the skip notice), the checklist half of FDA-09 (lubricant and removed parts shell attached by
/// flag, "None used" one tap, the issued part on the timeline) and the step half of FDA-11 (one "accounted for" signature step, skippable with a
/// reason, noticed once), red first. Contract: R15e E1, E4, E8; F1625 (the skip notice type is read from the pack step item, never a core literal:
/// here only its effect is counted). Synthetic data only; fixed dates.
/// </summary>
public sealed class Run15R5ChecklistTests(TestDatabase fx)
{
    private const string SkipReason = "Seam not reachable until next shutdown";

    // ============================================================================ FDA-07

    [Fact] // FDA-07-AC1: an Install order on FP-14 with the hygiene review attached: completion is 409 closeout_missing naming the pending steps; answered and one skipped with a reason it completes; the step stores the reason; ONE food_step_skipped notice reaches Amara and one workorders.checklist.skip_noticed
    public async Task FDA07_AC1_GivenHygieneReview_WhenIncompleteThenAnsweredAndSkipped_ThenRefusedThenCompletedAndNoticedOnce()
    {
        var w = await WorldAsync(fx, "07a1");
        var amara = await FoodSafetyAsync(fx, w);
        var fp14 = await AssetAsync(fx, w, "Capper", "FP-14");
        var wo = await OrderWithAsync(fx, w, fp14, await TemplateIdAsync(fx, w, HygieneTemplate));
        var refused = await R9Calc.RefusedAsync(await CompleteAsync(w.Dana, wo), 409, CloseoutMissing, null, "completion with the review pending");
        Assert.Contains(HygieneStep1, refused, StringComparison.Ordinal);

        foreach (var label in new[] { HygieneStep2, HygieneStep3, HygieneStep4 }) await R4aQa.RecordOkAsync(w.Dana, wo, await R4aQa.StepIdAsync(w.Dana, wo, label), "passed");
        var step1 = await R4aQa.StepIdAsync(w.Dana, wo, HygieneStep1);
        await R9Calc.OkAsync(await SkipAsync(w.Dana, wo, step1, SkipReason), "skip with a reason");
        Assert.Equal(SkipReason, R9Calc.S(await R6Q.StepDbRowAsync(fx, w.Org, step1), "skip_reason"));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, StepSkippedNotice, amara.Id));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, SkipNoticed, step1));
        await R9Calc.OkAsync(await CompleteAsync(w.Dana, wo), "completion with every step answered or skipped");
    }

    [Fact] // FDA-07-AC2 (negative): a skip with no reason is 422; skipping the non-skippable lubricant step 1 is 422 "cannot be skipped"; no notice; the steps stay pending
    public async Task FDA07_AC2_GivenNoReasonOrNotSkippable_WhenSkipping_Then422AndNoNotice()
    {
        var w = await WorldAsync(fx, "07a2");
        var amara = await FoodSafetyAsync(fx, w);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var wo = await OrderWithAsync(fx, w, fp12, await TemplateIdAsync(fx, w, HygieneTemplate));
        var step2 = await R4aQa.StepIdAsync(w.Dana, wo, HygieneStep2);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SkipAsync(w.Dana, wo, step2, null)).StatusCode);
        var lube = await R4aQa.StepIdAsync(w.Dana, wo, LubeStep);
        var text = await R9Calc.RefusedAsync(await SkipAsync(w.Dana, wo, lube, "Nothing to lubricate today"), 422, null, null, "skip the non-skippable lubricant step");
        Assert.Contains("skip", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, await NoticesOfTypeAsync(fx, w.Org, StepSkippedNotice));
        Assert.NotEqual("skipped", R9Calc.S(await R6Q.StepDbRowAsync(fx, w.Org, step2), "result"));
        Assert.NotEqual("skipped", R9Calc.S(await R6Q.StepDbRowAsync(fx, w.Org, lube), "result"));
        _ = amara;
    }

    [Fact] // FDA-07-AC3 (concurrency and isolation): the skip sent with OP-71 four times: one notice and one audit row; Nadia reading or skipping a step of the Alpha order gets the unknown-id 404 body; no notice reaches Bravo; a step of an ordinary tenant template sends nothing
    public async Task FDA07_AC3_GivenReplayAndOtherOrg_WhenSkipping_ThenOneNoticeAnd404AndPlainTemplateSilent()
    {
        var w = await WorldAsync(fx, "07a3");
        var amara = await FoodSafetyAsync(fx, w);
        var fp14 = await AssetAsync(fx, w, "Capper", "FP-14");
        var wo = await OrderWithAsync(fx, w, fp14, await TemplateIdAsync(fx, w, HygieneTemplate));
        var step1 = await R4aQa.StepIdAsync(w.Dana, wo, HygieneStep1);
        const string op = "0b6a4f7e-0071-4f00-9a00-000000000071";
        var rv = await R4aQa.StepRvAsync(w.Dana, wo, step1);
        for (var i = 0; i < 4; i++) await R4aQa.RecordAsync(w.Dana, wo, step1, "skipped", skipReason: SkipReason, rowVersion: rv, op: op);
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, StepSkippedNotice, amara.Id));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, SkipNoticed, step1));

        var b = await BravoAsync(fx, "07a3");
        await SameNotFoundAsync(() => b.Priya.GetAsync($"{WorkOrders}/{Guid.CreateVersion7()}/steps"), () => b.Priya.GetAsync($"{WorkOrders}/{wo}/steps"), "Nadia reads the Alpha steps");
        var step2 = await R4aQa.StepIdAsync(w.Dana, wo, HygieneStep2);
        await SameNotFoundAsync(() => SkipAsync(b.Priya, Guid.CreateVersion7(), step2, SkipReason), () => SkipAsync(b.Priya, wo, step2, SkipReason), "Nadia skips an Alpha step");
        Assert.Equal(0L, await NoticesOfTypeAsync(fx, b.Org, StepSkippedNotice));

        var (plain, _) = await R4aQa.PublishedAsync(w.Priya, R4aQa.Unique("Plain lube round"), [R4aQa.Step("check", "Grease points topped up", required: false)]);
        var wo2 = await OrderWithAsync(fx, w, fp14, plain);
        await R9Calc.OkAsync(await SkipAsync(w.Dana, wo2, await R4aQa.StepIdAsync(w.Dana, wo2, "Grease points topped up"), "No grease points on this unit"), "skip a plain step");
        Assert.Equal(1L, await NoticesOfTypeAsync(fx, w.Org, StepSkippedNotice));
    }

    // ============================================================================ FDA-09 (checklist half) / FDA-13 seam (attach by flag)

    [Fact] // FDA-09 / spec 4.3 (create-time attach by attach_flags): an order on a contact or area asset gets the lubricant template once; not_food_area and an unflagged asset get none; an asset flagged after its order gets it on the NEXT order only
    public async Task FDA09_Attach_GivenFlags_WhenOrdersCreated_ThenLubricantTemplateOnContactAndAreaOnly()
    {
        var w = await WorldAsync(fx, "09att");
        var contact = await AssetAsync(fx, w, "Filler pump", "FP-12");
        var area = await AssetAsync(fx, w, "Conveyor", "CV-3");
        var notFood = await AssetAsync(fx, w, "Boiler", "BL-1");
        var plain = await AssetAsync(fx, w, "Forklift", "FL-2");
        await FlagOkAsync(w.Priya, contact.Id, FlagContact);
        await FlagOkAsync(w.Priya, area.Id, FlagArea);
        await FlagOkAsync(w.Priya, notFood.Id, FlagNot);
        Assert.Equal(1L, await StepsLabelledAsync(fx, w, await OrderAsync(fx, w, contact), LubeStep));
        Assert.Equal(1L, await StepsLabelledAsync(fx, w, await OrderAsync(fx, w, area), LubeStep));
        Assert.Equal(0L, await StepsLabelledAsync(fx, w, await OrderAsync(fx, w, notFood), LubeStep));
        var before = await OrderAsync(fx, w, plain);
        Assert.Equal(0L, await StepsLabelledAsync(fx, w, before, LubeStep));
        await FlagOkAsync(w.Priya, plain.Id, FlagContact, "Converted to a product line");
        Assert.Equal(0L, await StepsLabelledAsync(fx, w, before, LubeStep));
        Assert.Equal(1L, await StepsLabelledAsync(fx, w, await OrderAsync(fx, w, plain, title: "Next corrective job (R15 R5 QA)"), LubeStep));
        Assert.True(await AuditAsync(fx, w.Org, AttachedByFlag) >= 3, "workorders.checklist.attached_by_flag per attach");
    }

    [Fact] // FDA-09-AC1: on FP-12 (contact) the order shows the lubricant step; "Used: recorded as a part issued" with Grease NSF-2 issued at 0.25 completes and the timeline lists the part; a second order completes with the one choice "None used"; a third with step 1 unanswered is 409 closeout_missing naming the step
    public async Task FDA09_AC1_GivenFlaggedAsset_WhenLubricantStepAnswered_ThenCompletesAndUnansweredRefused()
    {
        var w = await WorldAsync(fx, "09a1");
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var s = await StoreAsync(fx, w);
        var grease = await StockedPartAsync(w, s, "Grease NSF-2 cartridge", true);

        var (wo, line) = await IssueLineAsync(fx, w, s, fp12, grease, 0.25m);
        await R9Calc.OkAsync(await IssueAsync(w.Dana, wo, line, s.Bin, 0.25m, null), "issue 0.25 of the grease");
        await AnswerLubeAsync(w, wo, UsedIssued);
        await R15f.PassReleaseAsync(w, wo); // Run 15 R6 (disclosed amendment, F1686): the clean-and-release steps now attach to a food-contact surface order too
        await R9Calc.OkAsync(await CompleteAsync(w.Dana, wo), "completion with the lubricant step answered");
        var timeline = (await R9Calc.OkAsync(await w.Priya.GetAsync($"{R6Q.Timeline}/{fp12.Id}"), "FP-12 timeline")).ToJsonString();
        Assert.Contains("0.25", timeline, StringComparison.Ordinal);

        var wo2 = await OpenOrderAsync(fx, w, fp12);
        await AnswerLubeAsync(w, wo2, NoneUsed);
        await R15f.PassReleaseAsync(w, wo2); // Run 15 R6 (disclosed amendment, F1686)
        await R9Calc.OkAsync(await CompleteAsync(w.Dana, wo2), "completion with None used");

        var wo3 = await OpenOrderAsync(fx, w, fp12);
        await R9Calc.OkAsync(await SkipAsync(w.Dana, wo3, await R4aQa.StepIdAsync(w.Dana, wo3, AccountedStep), "Nothing removed on this job"), "skip the accounted-for step");
        var refused = await R9Calc.RefusedAsync(await CompleteAsync(w.Dana, wo3), 409, CloseoutMissing, null, "completion with the lubricant step unanswered");
        Assert.Contains(LubeStep, refused, StringComparison.Ordinal);
    }

    /// <summary>Step 1 answered with the choice <paramref name="choice"/>; the accounted-for step skipped with a reason (it is skippable, FDA-11).</summary>
    private static async Task AnswerLubeAsync(W w, Guid wo, string choice)
    {
        var step = await R4aQa.StepAsync(w.Dana, wo, LubeStep);
        await R9Calc.OkAsync(await R4aQa.RecordAsync(w.Dana, wo, R9Calc.Id(step), "done", choice: ChoiceValue(step, choice)), "answer " + choice);
        await R9Calc.OkAsync(await SkipAsync(w.Dana, wo, await R4aQa.StepIdAsync(w.Dana, wo, AccountedStep), "Nothing removed on this job"), "skip the accounted-for step");
    }

    // ============================================================================ FDA-11 (step half)

    [Fact] // FDA-11-AC3 (shared with FDA-07): the accounted-for signature step is ONE skippable step; skipped with a reason it stores the reason and notifies Amara once (a replay of the same skip adds nothing)
    public async Task FDA11_AC3_GivenAccountedForStep_WhenSkippedAndReplayed_ThenReasonStoredAndOneNotice()
    {
        var w = await WorldAsync(fx, "11a3s");
        var amara = await FoodSafetyAsync(fx, w);
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var wo = await OpenOrderAsync(fx, w, fp12);
        Assert.Equal(1L, await StepsLabelledAsync(fx, w, wo, AccountedStep));
        var step = await R4aQa.StepAsync(w.Dana, wo, AccountedStep);
        Assert.Equal("signature", R9Calc.S(step, "stepType"));
        const string op = "0b6a4f7e-0113-4f00-9a00-000000000113";
        var rv = await R4aQa.StepRvAsync(w.Dana, wo, R9Calc.Id(step));
        for (var i = 0; i < 2; i++) await R4aQa.RecordAsync(w.Dana, wo, R9Calc.Id(step), "skipped", skipReason: "Count done on the paper sheet", rowVersion: rv, op: op);
        Assert.Equal("Count done on the paper sheet", R9Calc.S(await R6Q.StepDbRowAsync(fx, w.Org, R9Calc.Id(step)), "skip_reason"));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, StepSkippedNotice, amara.Id));
    }
}
