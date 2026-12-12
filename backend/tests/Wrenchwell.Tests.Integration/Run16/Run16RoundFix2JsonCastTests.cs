using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run13b;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round 2, OR29 (orchestrator review R5 at a8e11da8: FX16-38 incomplete, remaining unsafe JSON casts; CR2-5 "malformed pack
/// content reads as not set, never an exception"). Grounded at HEAD b74ea50c:
/// - PackStepItems.OfAsync by CODE (PackStepItems.cs:26) already reads through JsonText.StringOrNull: does NOT reproduce, no test.
/// - Reproduces: WorkOrderStepService.PackStepAsync (:905 code, :906 label: (string?)s["code"] / (string?)s["label"]), reached by every skip
///   (PackStepNotSkippableAsync); PackStepItems.OfAsync by LABEL (:27) and PackStepItems.OffersAsync (:32, (string?)x over on_fail_record_types),
///   reached by the step views of a failed or skipped step. Each throws InvalidOperationException today, a 500 on the skip.
/// - ShutdownPromptReads.Of (:71, (string?)x == evt over shutdown_prompt.on, (string?)sp["record_type"]): BOTH callers swallow the exception
///   (D4, the savepoint of FX15-6 / FX16-33), so no 500 reproduces; the observable defect is that ONE non-string entry in "on" loses the whole
///   prompt. CONTRACT: a non-string entry is ignored and the valid event still prompts. A non-string record_type gives no prompt either way (not
///   observable over HTTP; no test).
/// - PackSourceReports.TextsOf / VersionOf (JsonNode.Parse(content)?["report_definitions"] on a non-object root): unit test
///   Wrenchwell.Tests.Unit Run16RoundFix2JsonRootTests (not reachable over HTTP: a non-object content declares no report).
/// Worlds: R15e.CopyWorldAsync (a private food-shaped copy, FILL-04 flagged with the copy's food-contact flag, an open order carrying the lubricant
/// shell; the malformed value written into the copy's installed content by R5Cal.SetItemAsync after set-up); Run 13b R2 ImpWorldAsync (sprinkler
/// SP-E3 of the healthcare class whose pack_config carries shutdown_prompt; the class row's pack_config altered by superuser set-up SQL).
/// </summary>
public sealed class Run16RoundFix2JsonCastTests(TestDatabase fx)
{
    private const string Templates = "checklist_templates";
    private const string SkipReason = "Nothing removed on this job";

    private static void NotFailed(HttpResponseMessage r, string body, string what) =>
        Assert.True(r.StatusCode != HttpStatusCode.InternalServerError && !body.Contains("InvalidOperationException", StringComparison.Ordinal)
            && !body.Contains("InvalidCastException", StringComparison.Ordinal), $"{what}: malformed content never throws: {(int)r.StatusCode} {body}");

    /// <summary>FILL-04 (copy flag) on an open order (the lubricant shell attached by the flag); (world, order, the accounted-for step).</summary>
    private async Task<(E.W W, Guid Wo, Guid Accounted)> OrderAsync(string key)
    {
        var w = await E.CopyWorldAsync(fx, key);
        var fill = await F6.FlaggedAsync(fx, w);
        var wo = await E.OpenOrderAsync(fx, w, fill);
        return (w, wo, await R4aQa.StepIdAsync(w.Dana, wo, E.AccountedStep));
    }

    private Task<string> StepResultAsync(Guid org, Guid step) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT result FROM app.work_order_step WHERE id = @s", ("s", step)));

    // Pin (green at b74ea50c): the copy world skips the accounted-for step (the AnswerLubeAsync path), so the malformed cases below exercise the same route.
    [Fact] // OR29 (control, pin): on the valid copy the accounted-for step (pack skippable true) is skipped with a reason: 200, result skipped
    public async Task OR29_GivenValidCopy_WhenAccountedStepSkipped_Then200()
    {
        var (w, wo, step) = await OrderAsync("r16fx2-jc0");
        await R9Calc.OkAsync(await E.SkipAsync(w.Dana, wo, step, SkipReason), "skip the accounted-for step (valid copy)");
        Assert.Equal("skipped", await StepResultAsync(w.Org, step));
    }

    // Expected red (b74ea50c): PackStepAsync (WorkOrderStepService.cs:905) casts (string?)s["code"] while scanning the steps; the first step's code
    // 5 throws InvalidOperationException before the accounted-for step is reached: 500.
    [Fact] // OR29 (WorkOrderStepService.PackStepAsync code): the lubricant shell's FIRST step has the number 5 as its code; skipping the accounted-for step: no exception, 200, result skipped (its own pack step is found by its code)
    public async Task OR29_GivenNumericSiblingStepCode_WhenStepSkipped_ThenNoException()
    {
        var (w, wo, step) = await OrderAsync("r16fx2-jc1");
        await R5Cal.SetItemAsync(fx, w.PackId, Templates, E.C(w, E.LubeTemplate), ["steps", "0", "code"], "5");
        var res = await E.SkipAsync(w.Dana, wo, step, SkipReason);
        NotFailed(res, await res.Content.ReadAsStringAsync(), "skip with a numeric sibling step code");
        await R9Calc.OkAsync(res, "the accounted-for step is skipped");
        Assert.Equal("skipped", await StepResultAsync(w.Org, step));
    }

    // Expected red (b74ea50c): the skip passes, then the step view's offers (WorkOrderStepService.OffersAsync -> PackStepItems.OffersAsync, :32)
    // cast (string?)x over on_fail_record_types and the number 5 throws: 500.
    [Fact] // OR29 (PackStepItems.OffersAsync): the accounted-for pack step's on_fail_record_types is [5, {"code":"x"}]; skipping it: no exception, 200, result skipped; the non-string entries offer nothing
    public async Task OR29_GivenNonStringOfferEntries_WhenStepSkipped_ThenNoException()
    {
        var (w, wo, step) = await OrderAsync("r16fx2-jc2");
        await R5Cal.SetItemAsync(fx, w.PackId, Templates, E.C(w, E.LubeTemplate), ["steps", "3", "on_fail_record_types"], """[5, {"code":"x"}]""");
        var res = await E.SkipAsync(w.Dana, wo, step, SkipReason);
        var body = await res.Content.ReadAsStringAsync();
        NotFailed(res, body, "skip with non-string offer entries");
        await R9Calc.OkAsync(res, "the accounted-for step is skipped");
        Assert.Equal("skipped", await StepResultAsync(w.Org, step));
    }

    // Expected red (b74ea50c): with the order's steps carrying no pack step code (a pre-M128 materialization), PackStepAsync matches by label
    // ((string?)s["label"], WorkOrderStepService.cs:906; the same cast in PackStepItems.cs:27) and the first step's label 5 throws: 500.
    [Fact] // OR29 (label path, pre-M128 steps): the order's steps carry no pack step code (set-up SQL) and the lubricant shell's first step label is the number 5; skipping the accounted-for step: no exception, 200 (found by its own label, pack skippable true)
    public async Task OR29_GivenUncodedStepsAndNumericSiblingLabel_WhenStepSkipped_ThenNoException()
    {
        var (w, wo, step) = await OrderAsync("r16fx2-jc3");
        var n = await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_step SET pack_step_code = NULL WHERE work_order_id = @w", ("w", wo));
        Assert.True(n >= 1, $"set-up: the order's steps lose their pack step code (rows {n})");
        await R5Cal.SetItemAsync(fx, w.PackId, Templates, E.C(w, E.LubeTemplate), ["steps", "0", "label"], "5");
        var res = await E.SkipAsync(w.Dana, wo, step, SkipReason);
        NotFailed(res, await res.Content.ReadAsStringAsync(), "skip with a numeric sibling label (label path)");
        await R9Calc.OkAsync(res, "the accounted-for step is skipped");
        Assert.Equal("skipped", await StepResultAsync(w.Org, step));
    }

    // Expected red (b74ea50c): Of() casts (string?)x == evt over "on"; the number 5 (read first) throws InvalidOperationException, the caller swallows it
    // (D4) and the out-of-service answer carries NO prompt although "out_of_service" is listed.
    [Fact] // OR29 (ShutdownPromptReads.Of): the sprinkler class's shutdown_prompt.on is [5, ...the shipped events]; SP-E3 taken out of service: 200 and the open_impairment prompt is still answered (the non-string entry is ignored)
    public async Task OR29_GivenNonStringPromptEvent_WhenOutOfService_ThenPromptStillAnswered()
    {
        var i = await HR2.ImpWorldAsync(fx, "r16fx2jc4");
        var n = await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.asset_class c SET pack_config = jsonb_set(c.pack_config, '{shutdown_prompt,on}', '[5]'::jsonb || (c.pack_config -> 'shutdown_prompt' -> 'on'))
            FROM app.asset a WHERE a.id = @a AND c.id = a.asset_class_id AND jsonb_typeof(c.pack_config -> 'shutdown_prompt' -> 'on') = 'array'
            """, ("a", i.Sprinkler));
        Assert.True(n == 1, $"set-up: the sprinkler class carries shutdown_prompt.on (rows {n})");
        Now = HR1.At(6, 15, 8, 2);

        var res = await HR2.OutOfServiceAsync(fx, i, i.Sprinkler);
        var text = await res.Content.ReadAsStringAsync();
        NotFailed(res, text, "out of service with a non-string prompt event");
        var answer = await R9Calc.OkAsync(res, "SP-E3 out of service");
        Assert.True(HR2.HasPrompt(answer, i.Sprinkler), "the open_impairment prompt is still answered: " + answer.ToJsonString());
    }
}
