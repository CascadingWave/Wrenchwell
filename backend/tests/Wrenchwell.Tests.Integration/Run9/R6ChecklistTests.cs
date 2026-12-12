using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run3.R4aQa;
using static Wrenchwell.Tests.Integration.Run9.R6Q;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R6 PEN-43 (attach a checklist by asset flag; required steps pinned), PEN-44 (numeric limits from the asset class or pack data with an
/// action on out of range) and AM-24-AC2 (the amended WOM-13 and WOM-14 sentences are true in the product), red first. Contract: R6Support.cs T1,
/// T4, T5, T6. The fixture flag food_contact (test_pack) is used on assets; dates of March 2026 run in March 2027 at South (America/Chicago).
/// Isolation (PEN-43-AC5, PEN-44-AC6) is in Run9R6IsolationTests. Synthetic data only.
/// Spec-accuracy note (K: SAF-43a, built behaviour pinned): the entry text of PEN-43-AC2 says 422 "These required steps have no result: ...";
/// the built completion refusal is the closeout's 409 or 422 naming the step (checklist_incomplete, "Record these steps before completing: ...");
/// the pin asserts the built behaviour (refused, names the step) and the wording difference is reported, never asserted.
/// </summary>
public sealed class R6ChecklistTests(TestDatabase fx)
{
    private const string Wash = "Verify allergen wash";
    private const string CoolerStep = "Cooler temperature";

    // ============================================================================ PEN-43

    private sealed record F(R9Calc.Ctx X, AssetRef M12, AssetRef M13, Guid Flag, Guid Template);

    private async Task<F> FlagSetupAsync(string key, Guid? mixers = null, bool classRule = false)
    {
        await EnsureFoodContactAsync(fx);
        var x = await R2Pack.OrgAsync(fx, "r6k-" + key);
        Now = Mar(10, 8);
        var cls = mixers ?? await fx.ClassAsync(x.Org, "Mixers " + Hex(4));
        var m12 = await AssetAsync(fx, x, x.South, "Mixer M-12", "M-12", cls);
        var m13 = await AssetAsync(fx, x, x.South, "Mixer M-13", "M-13", cls);
        await FlagAssetAsync(x.AdminA, m12.Id);
        var def = await FlagDefinitionIdAsync(fx);
        object[] rules = classRule ? [Attach("asset_class", cls, true), Attach("pack_flag", def, true)] : [Attach("pack_flag", def, true)];
        var (t, _) = await PublishedAsync(x.AdminA, Unique("Hygiene release"), [Step("check", Wash), Step("text", "Sanitation crew lead")], attachments: rules);
        return new F(x, m12, m13, def, t);
    }

    [Fact] // PEN-43-AC1: test_pack on at South, M-12 flagged food_contact, "Hygiene release" auto-attached by the flag: an order on M-12 holds one copy with its steps and a workorders.checklist.attached_by_flag row names the template, the flag and M-12; an order on unflagged M-13 gets none
    public async Task PEN43_AC1_GivenFlaggedAsset_WhenOrderCreated_ThenChecklistAttachedAndAudited()
    {
        var f = await FlagSetupAsync("ac1");
        var wo = await OrderOnAsync(fx, f.X, [f.M12]);
        Assert.Equal(1L, await StepsLabelledAsync(fx, f.X.Org, wo, Wash));
        Assert.Equal(1L, await StepsLabelledAsync(fx, f.X.Org, wo, "Sanitation crew lead"));
        Assert.Equal(1L, await AuditNamingAsync(fx, f.X.Org, AttachedByFlag, wo));
        var text = await AuditTextAsync(fx, f.X.Org, AttachedByFlag, wo);
        foreach (var part in new[] { f.Template.ToString(), FoodContact, f.M12.Id.ToString() }) Assert.Contains(part, text, StringComparison.OrdinalIgnoreCase);

        var other = await OrderOnAsync(fx, f.X, [f.M13]);
        Assert.Equal(0L, await StepsLabelledAsync(fx, f.X.Org, other, Wash));
        Assert.Equal(0L, await AuditNamingAsync(fx, f.X.Org, AttachedByFlag, other));
    }

    [Fact] // PEN-43-AC2 (built behaviour, pinned; SAF-43a): completing with the required step unanswered is refused naming it; a skip with the reason is stored with the actor; the second completion succeeds; no flag gate blocks closing
    public async Task PEN43_AC2_GivenRequiredStepUnanswered_WhenCompleted_ThenRefusedNamingItAndSkipWithReasonSatisfies()
    {
        var f = await FlagSetupAsync("ac2");
        var wo = await OrderOnAsync(fx, f.X, [f.M12], type: "routine_pm");
        await StartAsync(f.X.AdminA, wo);
        await RecordOkAsync(f.X.AdminA, wo, await StepIdAsync(f.X.AdminA, wo, "Sanitation crew lead"), "done", value: "R. Thibodeaux");
        var refused = await R6aQa.CompleteViaCloseoutAsync(f.X.AdminA, wo);
        var body = await TextAsync(refused);
        Assert.True(refused.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, $"the completion is refused: {(int)refused.StatusCode} {body}");
        Assert.Contains(Wash, body, StringComparison.Ordinal);

        var step = await StepIdAsync(f.X.AdminA, wo, Wash);
        await R9Calc.OkAsync(await RecordStepAsync(f.X.AdminA, wo, step, "skipped", skipReason: "wash done by sanitation crew, see their log"), "skip with a reason");
        var row = await StepDbRowAsync(fx, f.X.Org, step);
        Assert.Equal("skipped", (string?)row["result"]);
        Assert.Equal("wash done by sanitation crew, see their log", (string?)row["skip_reason"]);
        Assert.Equal(f.X.AdminAId.ToString(), (string?)row["completed_by"] ?? (string?)row["updated_by"]);
        var done = await R6aQa.CompleteViaCloseoutAsync(f.X.AdminA, wo);
        Assert.True(done.IsSuccessStatusCode, $"the second completion succeeds: {(int)done.StatusCode} {await TextAsync(done)}");
    }

    [Fact] // PEN-43-AC2 pin: a skip without a reason is refused (the reason is required) and the step stays pending
    public async Task PEN43_AC2_GivenSkipWithoutReason_WhenRecorded_ThenRefusedAndPending()
    {
        var f = await FlagSetupAsync("ac2b");
        var wo = await OrderOnAsync(fx, f.X, [f.M12], type: "routine_pm");
        await StartAsync(f.X.AdminA, wo);
        var step = await StepIdAsync(f.X.AdminA, wo, Wash);
        var res = await RecordStepAsync(f.X.AdminA, wo, step, "skipped", skipReason: "  ");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Equal("pending", (string?)(await StepAsync(f.X.AdminA, wo, Wash))["result"]);
    }

    [Fact] // PEN-43-AC3: pack switched off at South: a new order on M-12 gets no copy and no event; on again and the flag cleared: no copy; the order made earlier keeps its copy
    public async Task PEN43_AC3_GivenPackOffOrFlagCleared_WhenOrderCreated_ThenNoCopyEarlierKept()
    {
        var f = await FlagSetupAsync("ac3");
        var earlier = await OrderOnAsync(fx, f.X, [f.M12]);
        Now = Mar(10, 10);
        await R2Pack.SwitchAsync(f.X.AdminA, "off", f.X.South, "Plant leaves the test pack (QA)");
        var off = await OrderOnAsync(fx, f.X, [f.M12]);
        Assert.Equal(0L, await StepsLabelledAsync(fx, f.X.Org, off, Wash));
        Assert.Equal(0L, await AuditNamingAsync(fx, f.X.Org, AttachedByFlag, off));
        Now = Mar(10, 11);
        await R2Pack.SwitchAsync(f.X.AdminA, "on", f.X.South, "Plant back on the test pack (QA)");
        await R9Calc.OkAsync(await R4P.AssetFlagClearAsync(f.X.AdminA, f.M12.Id, FoodContact), "clear the flag");
        var cleared = await OrderOnAsync(fx, f.X, [f.M12]);
        Assert.Equal(0L, await StepsLabelledAsync(fx, f.X.Org, cleared, Wash));
        Assert.Equal(1L, await StepsLabelledAsync(fx, f.X.Org, earlier, Wash));
    }

    [Fact] // PEN-43-AC3: a rule naming a definition id that does not exist is refused 422 flag_definition_not_found "That asset flag does not exist." and no template is stored
    public async Task PEN43_AC3_GivenUnknownDefinition_WhenRuleSaved_Then422NothingStored()
    {
        await EnsureFoodContactAsync(fx);
        var x = await R2Pack.OrgAsync(fx, "r6k-ac3u");
        var name = Unique("Hygiene release");
        var res = await CreateTemplateAsync(x.AdminA, NewTemplate(name, attachments: [Attach("pack_flag", Guid.CreateVersion7(), true)]));
        await R9Calc.RefusedAsync(res, 422, FlagDefinitionNotFound, FlagDefinitionNotFoundText, "unknown flag definition");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.checklist_template WHERE name = @n", ("n", name)));
    }

    [Fact] // PEN-43-AC4: rules by asset class Mixers and by the flag on one template, M-12 both: one copy; a retry with the same client operation id returns the same order; the class rule attached it (fixed order), so no flag event
    public async Task PEN43_AC4_GivenTwoMatchingRules_WhenCreatedAndRetried_ThenOneCopyIdempotentNoFlagEvent()
    {
        var f = await FlagSetupAsync("ac4", classRule: true);
        var op = Guid.CreateVersion7().ToString();
        var first = R9Calc.Id(await R9Calc.OkAsync(await CreateOrderAsync(fx, f.X, [f.M12], op: op), "create"));
        var retry = R9Calc.Id(await R9Calc.OkAsync(await CreateOrderAsync(fx, f.X, [f.M12], op: op), "retry with the same operation id"));
        Assert.Equal(first, retry);
        Assert.Equal(1L, await StepsLabelledAsync(fx, f.X.Org, first, Wash));
        Assert.Equal(0L, await AuditNamingAsync(fx, f.X.Org, AttachedByFlag, first));
    }

    [Fact] // PEN-43-AC6: with the attached_by_flag audit refused the order is not created and no copy exists; on success the row carries the actor and the order
    public async Task PEN43_AC6_GivenAuditFailure_WhenCreated_ThenNoOrderNoCopy()
    {
        var f = await FlagSetupAsync("ac6");
        var title = "Hygiene order " + Hex(6);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, f.X.Org, AttachedByFlag, () => CreateOrderAsync(fx, f.X, [f.M12], title: title));
        Assert.False(failed.IsSuccessStatusCode, $"creation fails with the audit refused: {(int)failed.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(f.X.Org, "SELECT count(*) FROM app.work_order WHERE title = @t", ("t", title)));
        Assert.Equal(0L, await fx.CountAsync(f.X.Org, "SELECT count(*) FROM app.work_order_step WHERE label = @l", ("l", Wash)));
        var wo = await OrderOnAsync(fx, f.X, [f.M12], title: title);
        Assert.Equal(f.X.AdminAId, await fx.AsAppAsync(f.X.Org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT actor_id FROM audit.audit_event WHERE action = @a AND (entity_id = @w OR new_value::text LIKE '%' || @t || '%') LIMIT 1", ("a", AttachedByFlag), ("w", wo), ("t", wo.ToString()))));
    }

    // ============================================================================ PEN-44

    private sealed record L(R9Calc.Ctx X, Guid Cooler, AssetRef C04, Guid DegC, Guid Kg, Guid Set, Guid Template, R2Pack.Person Nora);

    private async Task<L> LimitSetupAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, "r6l-" + key);
        Now = Mar(1, 8);
        var (degc, kg) = await UnitsAsync(fx, x);
        var cls = await fx.ClassAsync(x.Org, "Walk-in cooler " + Hex(4));
        var c04 = await AssetAsync(fx, x, x.South, "Cooler C-04", "C-04", cls);
        var nora = await R4P.PersonAsync(fx, x, "Nora", [x.South], "work_orders.view");
        var set = await LimitOkAsync(x.AdminA, LimitBody(cls, "cooler_temp_c", 2.0m, 8.0m, degc));
        var (t, _) = await PublishedAsync(x.AdminA, Unique("Cooler check"),
            [NumberStep(CoolerStep, degc, "cooler_temp_c", "follow_up_and_notify", notifyUsers: [nora.Id]), NumberStep("Freezer temperature", degc, null, "none", -25m, -15m, [nora.Id])],
            attachments: [Attach("asset_class", cls, true)]);
        return new L(x, cls, c04, degc, kg, set, t, nora);
    }

    private async Task<Guid> CoolerOrderAsync(L l, DateTimeOffset at)
    {
        Now = at;
        var wo = await OrderOnAsync(fx, l.X, [l.C04]);
        await StartAsync(l.X.AdminA, wo);
        return wo;
    }

    private Task<long> FollowUpsAsync(Guid org, Guid step) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_origin_step o WHERE to_jsonb(o)::text LIKE '%' || @s || '%'", ("s", step.ToString()));

    [Fact] // PEN-44-AC1: class limit 2.0..8.0 for cooler_temp_c and follow_up_and_notify: 9.4 records done with out_of_tolerance true and snapshot 2.0/8.0, one follow-up linked to the step, Nora notified once, one range_actioned row with 9.4, the limit 8.0 and the follow-up id
    public async Task PEN44_AC1_GivenClassLimit_WhenOutOfRange_ThenFlagFollowUpNotifyAndAudit()
    {
        var l = await LimitSetupAsync("ac1");
        var wo = await CoolerOrderAsync(l, Mar(10, 9));
        var step = await StepIdAsync(l.X.AdminA, wo, CoolerStep);
        Now = Mar(10, 10);
        var view = await R9Calc.OkAsync(await RecordStepAsync(l.X.AdminA, wo, step, "done", value: "9.4"), "record 9.4");
        Assert.Equal("done", (string?)view["result"]);
        Assert.True((bool)view["outOfTolerance"]!);
        var row = await StepDbRowAsync(fx, l.X.Org, step);
        Assert.Equal(2.0m, decimal.Parse(row["min_value"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(8.0m, decimal.Parse(row["max_value"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1L, await FollowUpsAsync(l.X.Org, step));
        var followUp = R9Calc.G(await StepAsync(l.X.AdminA, wo, CoolerStep), "followUpWorkOrderId");
        Assert.NotNull(followUp);
        Assert.Equal(1L, await NoticesAsync(fx, l.X.Org, StepFailedNotice, l.Nora.Id));
        Assert.Equal(1L, await AuditAsync(fx, l.X.Org, RangeActioned, step));
        var text = await AuditTextAsync(fx, l.X.Org, RangeActioned, step);
        foreach (var part in new[] { "9.4", "8", followUp!.Value.ToString() }) Assert.Contains(part, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PEN-44-AC2: 8.0 on the cooler step is in range (inclusive): no flag, no follow-up, no notice; 99 on the step with on_out_of_range none is flagged as today and does nothing more
    public async Task PEN44_AC2_GivenBoundaryAndNone_WhenRecorded_ThenNothingExtra()
    {
        var l = await LimitSetupAsync("ac2");
        var wo = await CoolerOrderAsync(l, Mar(10, 9));
        var cooler = await StepIdAsync(l.X.AdminA, wo, CoolerStep);
        var freezer = await StepIdAsync(l.X.AdminA, wo, "Freezer temperature");
        Now = Mar(10, 10);
        Assert.False((bool)(await R9Calc.OkAsync(await RecordStepAsync(l.X.AdminA, wo, cooler, "done", value: "8.0"), "record 8.0"))["outOfTolerance"]!);
        var none = await R9Calc.OkAsync(await RecordStepAsync(l.X.AdminA, wo, freezer, "done", value: "99"), "record 99 on the none step");
        Assert.True((bool)none["outOfTolerance"]!);
        Assert.Equal("done", (string?)none["result"]);
        Assert.Equal(0L, await FollowUpsAsync(l.X.Org, cooler));
        Assert.Equal(0L, await FollowUpsAsync(l.X.Org, freezer));
        Assert.Equal(0L, await NoticesAsync(fx, l.X.Org, StepFailedNotice, l.Nora.Id));
        Assert.Equal(0L, await AuditAsync(fx, l.X.Org, RangeActioned));
    }

    [Fact] // PEN-44-AC3: the order made 2027-03-10 keeps snapshot max 8.0 after the limit set update of 2027-03-11 (max 7.0), so 7.5 is in range; an order created 2027-03-12 uses 7.0 and flags 7.5; the list says "A change applies to work orders created after the change."
    public async Task PEN44_AC3_GivenLimitChange_WhenReadingsRecorded_ThenOnlyNewOrdersUseIt()
    {
        var l = await LimitSetupAsync("ac3");
        var old = await CoolerOrderAsync(l, Mar(10, 9));
        Now = Mar(11, 9);
        var updated = await R9Calc.OkAsync(await UpdateLimitAsync(fx, l.X, l.Set, 2.0m, 7.0m, l.DegC, "2027-03-11"), "update the limit set");
        Assert.NotEqual(l.Set, R9Calc.Id(updated)); // a new row; the old one retired
        Assert.True(await fx.AsAppAsync(l.X.Org, c => Sql.ScalarAsync<bool>(c, "SELECT retired_at IS NOT NULL FROM app.checklist_limit_set WHERE id = @i", ("i", l.Set))));
        var fresh = await CoolerOrderAsync(l, Mar(12, 9));
        Now = Mar(12, 10);
        Assert.False((bool)(await R9Calc.OkAsync(await RecordStepAsync(l.X.AdminA, old, await StepIdAsync(l.X.AdminA, old, CoolerStep), "done", value: "7.5"), "old order 7.5"))["outOfTolerance"]!);
        Assert.True((bool)(await R9Calc.OkAsync(await RecordStepAsync(l.X.AdminA, fresh, await StepIdAsync(l.X.AdminA, fresh, CoolerStep), "done", value: "7.5"), "new order 7.5"))["outOfTolerance"]!);
        Assert.Contains(LimitChangeNote, await TextAsync(await l.X.AdminA.GetAsync(LimitSets)), StringComparison.Ordinal);
    }

    [Fact] // PEN-44-AC4: min 9.0 max 2.0, then no bound, are 422 limit_range_invalid with the exact message; Kilograms for a key measured in degrees C is 422 limit_unit_mismatch; nothing is stored; a min-only set is accepted (control)
    public async Task PEN44_AC4_GivenInvalidSets_WhenSaved_Then422ExactMessagesNothingStored()
    {
        var l = await LimitSetupAsync("ac4");
        var before = await RowsAsync(fx, l.X.Org, "checklist_limit_set");
        await R9Calc.RefusedAsync(await CreateLimitAsync(l.X.AdminA, LimitBody(l.Cooler, "cooler_hi_c", 9.0m, 2.0m, l.DegC)), 422, LimitRangeInvalid, LimitRangeText, "min above max");
        await R9Calc.RefusedAsync(await CreateLimitAsync(l.X.AdminA, LimitBody(l.Cooler, "cooler_hi_c", null, null, l.DegC)), 422, LimitRangeInvalid, LimitRangeText, "no bound");
        await R9Calc.RefusedAsync(await CreateLimitAsync(l.X.AdminA, LimitBody(l.Cooler, "cooler_temp_c", 1.0m, 9.0m, l.Kg, "2027-03-05")), 422, LimitUnitMismatch, LimitUnitText, "kg for degrees C");
        Assert.Equal(before, await RowsAsync(fx, l.X.Org, "checklist_limit_set"));
        await LimitOkAsync(l.X.AdminA, LimitBody(l.Cooler, "cooler_lo_c", 1.0m, null, l.DegC));
        await R9Calc.RefusedAsync(await l.X.AdminA.GetAsync($"{LimitSets}/{Guid.CreateVersion7()}"), 404, null, null, "unknown limit set");
    }

    [Fact] // PEN-44-AC5: two devices submit the same out-of-range 9.4 at once with the same client operation id: one follow-up, one notice, one range_actioned row
    public async Task PEN44_AC5_GivenConcurrentSameOperation_WhenBothRun_ThenOneFollowUpOneNoticeOneAudit()
    {
        var l = await LimitSetupAsync("ac5");
        var wo = await CoolerOrderAsync(l, Mar(10, 9));
        var step = await StepIdAsync(l.X.AdminA, wo, CoolerStep);
        Now = Mar(10, 10);
        var op = Guid.CreateVersion7().ToString();
        await Task.WhenAll(RecordStepAsync(l.X.AdminA, wo, step, "done", value: "9.4", op: op), RecordStepAsync(l.X.AdminA, wo, step, "done", value: "9.4", op: op));
        Assert.Equal(1L, await FollowUpsAsync(l.X.Org, step));
        Assert.Equal(1L, await NoticesAsync(fx, l.X.Org, StepFailedNotice, l.Nora.Id));
        Assert.Equal(1L, await AuditAsync(fx, l.X.Org, RangeActioned, step));
    }

    [Fact] // PEN-44-AC7: the update with checklists.limitset.updated refused rolls back both the new row and the retirement; on success the event carries old and new limits and the actor
    public async Task PEN44_AC7_GivenAuditFailure_WhenUpdated_ThenBothRollBack()
    {
        var l = await LimitSetupAsync("ac7");
        var before = await RowsAsync(fx, l.X.Org, "checklist_limit_set");
        Now = Mar(11, 9);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, l.X.Org, LimitSetUpdated, () => UpdateLimitAsync(fx, l.X, l.Set, 2.0m, 7.0m, l.DegC, "2027-03-11"));
        Assert.False(failed.IsSuccessStatusCode, $"the update fails with the audit refused: {(int)failed.StatusCode}");
        Assert.Equal(before, await RowsAsync(fx, l.X.Org, "checklist_limit_set"));
        Assert.False(await fx.AsAppAsync(l.X.Org, c => Sql.ScalarAsync<bool>(c, "SELECT retired_at IS NOT NULL FROM app.checklist_limit_set WHERE id = @i", ("i", l.Set))));
        await R9Calc.OkAsync(await UpdateLimitAsync(fx, l.X, l.Set, 2.0m, 7.0m, l.DegC, "2027-03-11"), "update");
        var text = await AuditTextAsync(fx, l.X.Org, LimitSetUpdated, l.Set);
        Assert.Contains("8", text, StringComparison.Ordinal);
        Assert.Contains("7", text, StringComparison.Ordinal);
        Assert.Equal(1L, await AuditNamingAsync(fx, l.X.Org, LimitSetCreated, l.Set));
    }

    [Fact] // PEN-44 design: a template step's own min and max win over the class set (the freezer step keeps -25..-15 although no class set names it); the step view carries limitKey and onOutOfRange
    public async Task PEN44_GivenTemplateLimits_WhenCopied_ThenOwnLimitsWinAndSettingShown()
    {
        var l = await LimitSetupAsync("own");
        var wo = await CoolerOrderAsync(l, Mar(10, 9));
        var cooler = await StepAsync(l.X.AdminA, wo, CoolerStep);
        Assert.Equal("cooler_temp_c", (string?)cooler["limitKey"]);
        Assert.Equal("follow_up_and_notify", (string?)cooler["onOutOfRange"]);
        var freezer = await StepDbRowAsync(fx, l.X.Org, WoQa.Id(await StepAsync(l.X.AdminA, wo, "Freezer temperature")));
        Assert.Equal(-25m, decimal.Parse(freezer["min_value"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("none", (string?)freezer["on_out_of_range"]);
    }

    // ============================================================================ AM-24-AC2

    [Fact] // AM-24-AC2: a flag-attached "Hygiene release" with a required check step and a number step limited 2.0..8.0 (follow_up_and_notify), instrument TH-07, an order on a flagged cooler: attached by the flag, 9.4 naming TH-07 flags, notifies and makes one follow-up, the reading is listed by instrument and date, completion is refused naming the required step and a skip with a reason is accepted
    public async Task AM24_AC2_GivenAmendedWording_WhenExercised_ThenEachSentenceTrue()
    {
        await EnsureFoodContactAsync(fx);
        var x = await R2Pack.OrgAsync(fx, "r6k-am24");
        Now = Mar(1, 8);
        var (degc, _) = await UnitsAsync(fx, x);
        var nora = await R4P.PersonAsync(fx, x, "Nora", [x.South], "work_orders.view");
        var th07 = await InstrumentAsync(fx, x, x.South, "TH-07", new DateOnly(2027, 1, 10), new DateOnly(2027, 9, 30));
        var c04 = await AssetAsync(fx, x, x.South, "Cooler C-04", "C-04");
        await FlagAssetAsync(x.AdminA, c04.Id);
        await PublishedAsync(x.AdminA, Unique("Hygiene release"),
            [Step("check", Wash), NumberStep(CoolerStep, degc, null, "follow_up_and_notify", 2.0m, 8.0m, [nora.Id])],
            attachments: [Attach("pack_flag", await FlagDefinitionIdAsync(fx), true)]);
        Now = Mar(10, 9);
        var wo = await OrderOnAsync(fx, x, [c04], type: "routine_pm");
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, AttachedByFlag, wo));
        await StartAsync(x.AdminA, wo);
        Now = Mar(12, 9, 40);
        var step = await StepIdAsync(x.AdminA, wo, CoolerStep);
        var rec = await R9Calc.OkAsync(await RecordStepAsync(x.AdminA, wo, step, "done", value: "9.4", instrument: th07.Id), "9.4 with TH-07");
        Assert.True((bool)rec["outOfTolerance"]!);
        Assert.Equal(1L, await FollowUpsAsync(x.Org, step));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, StepFailedNotice, nora.Id));
        Assert.Contains(await ReadingsOkAsync(x.AdminA, th07.Id, "2027-03-01", "2027-03-31"), r => R9Calc.G(r, "workOrderId") == wo);
        var refused = await R6aQa.CompleteViaCloseoutAsync(x.AdminA, wo);
        Assert.False(refused.IsSuccessStatusCode);
        Assert.Contains(Wash, await TextAsync(refused), StringComparison.Ordinal);
        await R9Calc.OkAsync(await RecordStepAsync(x.AdminA, wo, await StepIdAsync(x.AdminA, wo, Wash), "skipped", skipReason: "wash done by sanitation crew, see their log"), "skip with reason");
    }
}
