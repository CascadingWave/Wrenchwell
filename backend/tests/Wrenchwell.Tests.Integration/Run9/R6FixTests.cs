using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run3.R4aQa;
using static Wrenchwell.Tests.Integration.Run9.R6Q;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R6-FIX (QA, red first; dev_scratch/r6fix_items.md R6-1 to R6-9). Contract: R6Support.cs T1 to T8 plus the fix contracts below (each lives
/// here once; a difference is raised at Gate 4):
/// F1 (R6-1). PUT /checklists/limit-sets/{id} with an effectiveFrom later than the site's date keeps the old set live (retired_at null) until the
///     new one takes effect; a work order created before that date snapshots the OLD limits; a refusal (422) of a future effectiveFrom is the
///     accepted alternative, in which case the old set is unchanged and the order still carries the old limits.
/// F2 (R6-2). Closing a record whose performed date is EARLIER than the current derived row's performed date writes no new row: the current row
///     (the later performance) stays current; the skip is audited (any event, not asserted by name). A record correcting itself still supersedes
///     (R6ValidityTests AC4).
/// F3 (R6-3). PUT /parts/{id} without the foodGrade key keeps the stored value (omitted = unchanged); an explicit null clears it.
/// F4 (R6-4). PUT /assets/{id}/couplings/{couplingId} without the endedOn key keeps an ended coupling ended (end date and end reason kept); only the
///     explicit field clearEnd: true reopens it.
/// F5 (R6-5). A timed entry's occurredAt later than now plus 5 minutes, or earlier than the plan's startedAt, answers 422 and stores nothing;
///     2 minutes in the past is accepted.
/// F6 (R6-6). The valid-through rule lookup uses the SITE-LOCAL date of the closing instant, not the UTC date.
/// F7 (R6-7, GUARD). The readings query omits rows of sites the caller cannot see BEFORE paging: hidden rows never take a page slot.
/// F8 (R6-8). The warning insert tolerates its unique key (org, client operation id, check, part, target): a movement whose operation id already has
///     a warning row for the same check, part and target succeeds (no 500) and leaves one warning row for that key.
/// F9 (R6-9, GUARD). One DerivedValidityJobs run over many due rows claims each once and notifies once per claim (batching changes nothing visible).
/// Synthetic data; fixed calendar dates (March 2027 Chicago, test_pack on).
/// </summary>
public sealed class R6FixTests(TestDatabase fx)
{
    // ============================================================================ R6-1

    [Fact] // R6-1 (F1): an update on 2027-03-11 effective 2027-03-12 (tomorrow) keeps the 2.0..8.0 set live today, so an order created today snapshots max 8.0, not nothing
    public async Task R6_1_GivenFutureEffectiveUpdate_WhenOrderCreatedToday_ThenOldLimitsApply()
    {
        var x = await R2Pack.OrgAsync(fx, "r6f-1");
        Now = Mar(1, 8);
        var (degc, _) = await UnitsAsync(fx, x);
        var cls = await fx.ClassAsync(x.Org, "Walk-in cooler " + Hex(4));
        var c04 = await AssetAsync(fx, x, x.South, "Cooler C-04", "C-04", cls);
        var set = await LimitOkAsync(x.AdminA, LimitBody(cls, "cooler_temp_c", 2.0m, 8.0m, degc));
        await PublishedAsync(x.AdminA, Unique("Cooler check"), [NumberStep("Cooler temperature", degc, "cooler_temp_c")], attachments: [Attach("asset_class", cls, true)]);
        Now = Mar(11, 9);
        var res = await UpdateLimitAsync(fx, x, set, 2.0m, 7.0m, degc, "2027-03-12");
        Assert.True(res.IsSuccessStatusCode || res.StatusCode == HttpStatusCode.UnprocessableEntity, $"accepted or refused 422: {(int)res.StatusCode} {await TextAsync(res)}");
        Assert.False(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<bool>(c, "SELECT retired_at IS NOT NULL FROM app.checklist_limit_set WHERE id = @i", ("i", set))), "the old set stays live until tomorrow");
        var wo = await OrderOnAsync(fx, x, [c04]);
        var row = await StepDbRowAsync(fx, x.Org, await StepIdAsync(x.AdminA, wo, "Cooler temperature"));
        Assert.True(row["max_value"] is not null, $"today's order carries the old limits: {row.ToJsonString()}");
        Assert.Equal(8.0m, decimal.Parse(row["max_value"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture));
    }

    // ============================================================================ R6-2

    [Fact] // R6-2 (F2): a record performed 2027-06-15 is current (2028-06-30); closing an older record performed 2027-02-10 afterwards keeps 2028-06-30 current and writes no second current row
    public async Task R6_2_GivenLaterPerformanceCurrent_WhenOlderRecordClosed_ThenLaterKept()
    {
        var x = await R2Pack.OrgAsync(fx, "r6f-2");
        await ValiditySetupAsync(fx, x);
        Now = Chi(2027, 6, 20, 10);
        var v17 = await AssetAsync(fx, x, x.South, "Van V-17", "V-17");
        var later = await ClosedInspectionAsync(x, v17.Id, x.South, "2027-06-15");
        Now = Chi(2027, 6, 21, 10);
        var older = await ClosedInspectionAsync(x, v17.Id, x.South, "2027-02-10");
        var current = Assert.Single(await ValidityAsync(x.AdminA, v17.Id));
        Assert.Equal("2028-06-30", R9Calc.S(current, "validThrough"));
        Assert.Equal(later, R9Calc.G(current, "sourceRecordId"));
        Assert.Equal(0L, await AuditNamingAsync(fx, x.Org, ValiditySuperseded, later));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.derived_validity WHERE record_id = @r AND state = 'current'", ("r", older)));
    }

    // ============================================================================ R6-3

    // Run 15 R5 (disclosed amendment, F1617): food_grade is protected: a PUT without the key or with the same value keeps true; an explicit null
    // is a change and is refused 422 food_grade_protected, the value stays true (mirrors Run15R5PartTests.F1617_R6_3).
    [Fact] // R6-3 (F3) as amended by F1617
    public async Task R6_3_GivenFoodGradeTrue_WhenPutWithoutField_ThenKept()
    {
        var x = await R2Pack.OrgAsync(fx, "r6f-3");
        var inv = await InvAsync(x);
        var part = await PartAsync(x.AdminA, inv.Lb, "Gear oil 220 FG", true);
        await R9Calc.OkAsync(await Inv.EditPartAsync(x.AdminA, part, b => b["description"] = "Gear oil 220 FG (food grade H1)"), "edit without foodGrade");
        Assert.True(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<bool?>(c, "SELECT food_grade FROM app.part WHERE id = @p", ("p", part))) == true, "food grade kept");
        await R9Calc.OkAsync(await Inv.EditPartAsync(x.AdminA, part, b => b["foodGrade"] = true), "the same value is no change");
        await R9Calc.RefusedAsync(await Inv.EditPartAsync(x.AdminA, part, b => b["foodGrade"] = null), 422, "food_grade_protected", null, "an explicit null is a change");
        Assert.True(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<bool?>(c, "SELECT food_grade FROM app.part WHERE id = @p", ("p", part))) == true, "food grade kept");
    }

    // ============================================================================ R6-4

    [Fact] // R6-4 (F4): an ended coupling corrected with a note-only PUT (no endedOn key) stays ended with its end date and end reason
    public async Task R6_4_GivenEndedCoupling_WhenNoteOnlyPut_ThenStillEnded()
    {
        var x = await R2Pack.OrgAsync(fx, "r6f-4");
        Now = Mar(16, 9);
        var t = await AssetAsync(fx, x, x.South, "Tractor T-114", "T-114");
        var tr = await AssetAsync(fx, x, x.South, "Trailer TR-208", "TR-208");
        var coupling = await CoupleOkAsync(x.AdminA, t.Id, tr.Id, "2027-03-10");
        await R9Calc.OkAsync(await EndCouplingAsync(fx, x, x.AdminA, t.Id, coupling, "2027-03-15"), "end");
        await R9Calc.OkAsync(await x.AdminA.PutAsync($"{AssetsApi}/{t.Id}/couplings/{coupling}",
            new { startedOn = "2027-03-10", note = "Corrected note only (QA)", reason = "typo in the note", rowVersion = await CouplingRvAsync(fx, x.Org, coupling) }), "note-only correction");
        Assert.Equal(new DateOnly(2027, 3, 15), await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateOnly?>(c, "SELECT ended_on FROM app.asset_coupling WHERE id = @i", ("i", coupling))));
        Assert.Equal("Corrected note only (QA)", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT note FROM app.asset_coupling WHERE id = @i", ("i", coupling))));
    }

    [Fact] // R6-4 (F4, guard of the explicit path): clearEnd true reopens the coupling
    public async Task R6_4_GivenEndedCoupling_WhenClearEnd_ThenReopened()
    {
        var x = await R2Pack.OrgAsync(fx, "r6f-4b");
        Now = Mar(16, 9);
        var t = await AssetAsync(fx, x, x.South, "Tractor T-114", "T-114");
        var tr = await AssetAsync(fx, x, x.South, "Trailer TR-208", "TR-208");
        var coupling = await CoupleOkAsync(x.AdminA, t.Id, tr.Id, "2027-03-10");
        await R9Calc.OkAsync(await EndCouplingAsync(fx, x, x.AdminA, t.Id, coupling, "2027-03-15"), "end");
        await R9Calc.OkAsync(await x.AdminA.PutAsync($"{AssetsApi}/{t.Id}/couplings/{coupling}",
            new { startedOn = "2027-03-10", clearEnd = true, reason = "ended by mistake", rowVersion = await CouplingRvAsync(fx, x.Org, coupling) }), "reopen");
        Assert.Null(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateOnly?>(c, "SELECT ended_on FROM app.asset_coupling WHERE id = @i", ("i", coupling))));
    }

    // ============================================================================ R6-5

    [Fact] // R6-5 (F5): occurredAt a day ahead and before the plan start are 422 with nothing stored; 2 minutes ago is accepted
    public async Task R6_5_GivenOccurredAtOutOfBounds_WhenRecorded_Then422()
    {
        var x = await R2Pack.OrgAsync(fx, "r6f-5");
        Now = Mar(10, 12, 50);
        var log = await LogRecordAsync(x, x.South);
        var plan = R9Calc.Id(await PlanOkAsync(x.AdminA, "pack_record", log, PlanBody(Mar(10, 13), 30, 4)));
        Now = Mar(10, 13, 31);
        var path = $"{PlanPath("pack_record", log)}/{plan}/entries";
        foreach (var bad in new[] { Now.AddDays(1), Mar(10, 12) })
        {
            var res = await R9Calc.OpPostAsync(x.AdminA, path, new { slotNo = 1, occurredAt = bad, note = "out of bounds (QA)" });
            Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"occurredAt {bad:O}: expected 422, got {(int)res.StatusCode} {await TextAsync(res)}");
        }

        Assert.Empty(await EntryRowsAsync(fx, x.Org, plan));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, path, new { slotNo = 1, occurredAt = Now.AddMinutes(-2), note = "checked west dock" }), "2 minutes ago");
    }

    // ============================================================================ R6-6

    [Fact] // R6-6 (F6): months is 12 until 2027-03-16 and 24 from then; a record performed 2027-03-15 closed at 20:00 Chicago (2027-03-16 01:00 UTC) uses the site date 2027-03-15: valid through 2028-03-31, not 2029-03-31
    public async Task R6_6_GivenRuleChangeAtMidnight_WhenClosedLateEvening_ThenSiteDateRuleUsed()
    {
        var x = await R2Pack.OrgAsync(fx, "r6f-6");
        await ValiditySetupAsync(fx, x);
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE rules.rule_value v SET effective_to = DATE '2027-03-16' FROM rules.rule_set s
            WHERE s.id = v.rule_set_id AND s.org_id = @o AND s.name = @n AND v.rule_key = 'months'
            """, ("o", x.Org), ("n", ValiditySet));
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, citation, effective_from, created_by, updated_by)
            SELECT @o, uuidv7(), s.id, 'months', 'number', 24, 'Test source (QA fixture pack, validity) rev 2', DATE '2027-03-16', @c, @c FROM rules.rule_set s WHERE s.org_id = @o AND s.name = @n
            """, ("o", x.Org), ("n", ValiditySet), ("c", x.AdminAId));
        Now = Chi(2027, 3, 15, 20);
        var v17 = await AssetAsync(fx, x, x.South, "Van V-17", "V-17");
        await ClosedInspectionAsync(x, v17.Id, x.South, "2027-03-15");
        Assert.Equal("2028-03-31", R9Calc.S(Assert.Single(await ValidityAsync(x.AdminA, v17.Id)), "validThrough"));
    }

    // ============================================================================ R6-7 (guard)

    [Fact] // R6-7 (F7, GUARD): 3 newer readings at Main (hidden from a South-only user) and 2 older at South: the South user's page 1 lists exactly the 2 South rows with no more pages
    public async Task R6_7_GivenHiddenNewerRows_WhenSouthUserPages_ThenOnlyVisibleRowsAndNoGaps()
    {
        var x = await R2Pack.OrgAsync(fx, "r6f-7");
        Now = Mar(1, 8);
        var (degc, _) = await UnitsAsync(fx, x);
        var th07 = await InstrumentAsync(fx, x, x.South, "TH-07", new DateOnly(2027, 1, 10), new DateOnly(2027, 9, 30));
        var cls = await fx.ClassAsync(x.Org, "Walk-in cooler " + Hex(4));
        await PublishedAsync(x.AdminA, Unique("Cooler check"), [NumberStep("Cooler temperature", degc, null, "none", 2.0m, 8.0m)], attachments: [Attach("asset_class", cls, true)]);
        var south = await AssetAsync(fx, x, x.South, "Cooler C-04", "C-04", cls);
        var main = await AssetAsync(fx, x, x.Main, "Cooler C-90", "C-90", cls);
        async Task ReadAsync(AssetRef a, DateTimeOffset at)
        {
            Now = at;
            var wo = await OrderOnAsync(fx, x, [a]);
            await StartAsync(x.AdminA, wo);
            await R9Calc.OkAsync(await RecordStepAsync(x.AdminA, wo, await StepIdAsync(x.AdminA, wo, "Cooler temperature"), "done", value: "4.0", instrument: th07.Id), "reading");
        }

        await ReadAsync(south, Mar(2, 9));
        await ReadAsync(south, Mar(3, 9));
        foreach (var d in new[] { 10, 11, 12 }) await ReadAsync(main, Mar(d, 9));
        var viewer = await R4P.PersonAsync(fx, x, "Vic", [x.South], "assets.view", "work_orders.view");
        var page = await R9Calc.OkAsync(await viewer.Client.GetAsync($"{Instruments}/{th07.Id}/readings?from=2027-03-01&to=2027-03-31&page=1"), "page 1");
        var items = R9Calc.Items(page["items"]);
        Assert.Equal(2, items.Length);
        Assert.Equal(["2027-03-03 09:00", "2027-03-02 09:00"], items.Select(i => R9Calc.S(i, "occurredAtLocal")!).ToArray());
        Assert.Equal("false", R9Calc.S(page, "hasMore"));
        Assert.Equal(5, R9Calc.Items((await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Instruments}/{th07.Id}/readings?from=2027-03-01&to=2027-03-31"), "admin"))["items"]).Length);
    }

    // ============================================================================ R6-8

    [Fact] // R6-8 (F8): a stray warning row already holds operation X for this check, part and asset; an issue sent with X succeeds (no 500) and one warning row remains for X
    public async Task R6_8_GivenExistingWarningForOperation_WhenIssuedWithSameOperation_ThenNoConflictError()
    {
        await EnsureFoodContactAsync(fx);
        var x = await R2Pack.OrgAsync(fx, "r6f-8");
        Now = Mar(1, 8);
        var inv = await InvAsync(x);
        var oil = await PartAsync(x.AdminA, inv.Lb, "Gear oil 220", false);
        var (room, bin) = await Inv.StoreroomAsync(fx, inv, x.South);
        await Inv.ReceiveOkAsync(x.AdminA, oil, bin, 10m, inv.Lb, 4.5m);
        var f3 = await AssetAsync(fx, x, x.South, "Filler F-3", "F-3");
        await FlagAssetAsync(x.AdminA, f3.Id);
        await CheckOkAsync(x.AdminA, CheckBody("asset", ["issue"]));
        async Task<(Guid Wo, Guid Line)> LineAsync()
        {
            var wo = await OrderOnAsync(fx, x, [f3]);
            await StartAsync(x.AdminA, wo);
            return (wo, await Inv.CatalogueLineAsync(x.AdminA, wo, oil, 1m, room));
        }

        Now = Mar(10, 9);
        var (wo1, line1) = await LineAsync();
        await R9Calc.OkAsync(await IssueAsync(x.AdminA, wo1, line1, bin, 1m, "food-grade oil out of stock, line down"), "first issue");
        var op = Guid.CreateVersion7().ToString();
        var sql = await R9Calc.InsertCopySqlAsync(fx, "part_check_warning");
        var stray = await R9Calc.RowCopyAsync(fx, x.Org, "part_check_warning", o => o["client_operation_id"] = op);
        await fx.SuperExecAsync(sql, ("j", stray));
        var (wo2, line2) = await LineAsync();
        var res = await IssueAsync(x.AdminA, wo2, line2, bin, 1m, "food-grade oil out of stock, line down", op);
        Assert.True(res.IsSuccessStatusCode, $"the issue with an operation id that already has a warning row succeeds: {(int)res.StatusCode} {await TextAsync(res)}");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.part_check_warning WHERE client_operation_id = @k", ("k", op)));
    }

    // ============================================================================ R6-9 (guard)

    [Fact] // R6-9 (F9, GUARD): 12 assets each valid through 2028-03-31: one job run on 2028-03-01 claims d30 for each once and sends 12 notices to the South supervisor; a second run adds nothing
    public async Task R6_9_GivenManyDueRows_WhenOneJobRun_ThenEachClaimedOnceAndNotifiedOnce()
    {
        var x = await R2Pack.OrgAsync(fx, "r6f-9");
        await ValiditySetupAsync(fx, x);
        var (sup, _) = await SupervisorAsync(fx, x, x.South);
        Now = Mar(15, 16);
        for (var i = 1; i <= 12; i++)
        {
            var v = await AssetAsync(fx, x, x.South, $"Van V-{i:00}", $"V-{i:00}");
            await ClosedInspectionAsync(x, v.Id, x.South, "2027-03-15");
        }

        await DerivedValidityJobAsync(x.Org, Chi(2028, 3, 1, 8));
        var claims = await ClaimsAsync(fx, x.Org, "derived_validity");
        Assert.Equal(12, claims.Count);
        Assert.All(claims, c => Assert.Equal("d30|2028-03-31", c));
        Assert.Equal(12L, await NoticesAsync(fx, x.Org, ValidityNotice, sup));
        await DerivedValidityJobAsync(x.Org, Chi(2028, 3, 1, 8, 30));
        Assert.Equal(12, (await ClaimsAsync(fx, x.Org, "derived_validity")).Count);
        Assert.Equal(12L, await NoticesAsync(fx, x.Org, ValidityNotice, sup));
    }
}
