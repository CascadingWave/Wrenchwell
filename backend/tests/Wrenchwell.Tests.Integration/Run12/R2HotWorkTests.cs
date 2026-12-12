using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2b (QA, red first): SAF-50 the hot work templates (data-driven selector by the asset's pack flag at creation, mode_selected audited;
/// the anchor field work_ended_at written once and creating one minimum-wait clock of subject permit; the fire-watch condition from data; the
/// fire watch role), on both permit paths (F525). Contract: R12PermitSupport.cs M1 to M7; the fixture flag "&lt;pack&gt;.covered_process" stands
/// in for safety.hot_work_covered_process (F513). Ivan Petrov holds issuer (the authorizer and cancel role), Sam Lee fire_watch. The wait is
/// decided by the database clock, so work_ended_at values are chosen relative to it. Synthetic data only.
/// </summary>
public sealed class R2HotWorkTests(TestDatabase fx)
{
    private sealed record Hot(World W, Guid Covered, Guid Internal, Guid Pump, Guid Bench);

    /// <summary>Both hot work templates published; "Reactor feed pump P-101" flagged covered, "Shop bench" not (2027-04-06 Chicago).</summary>
    private async Task<Hot> SetupAsync(string key)
    {
        var w = await WorldAsync(fx, key, R5.Chi(2027, 4, 6, 6));
        var covered = await PublishedAsync(fx, w, HotCovered);
        var internalV = await PublishedAsync(fx, w, HotInternal);
        var pump = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Reactor feed pump P-101", "P101");
        var bench = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Shop bench", "BN");
        await R9Calc.OkAsync(await R4P.AssetFlagAsync(w.X.AdminA, pump, w.Flag, "Covered process (QA)"), "flag P-101 covered");
        return new Hot(w, covered, internalV, pump, bench);
    }

    private Task<HttpResponseMessage> ByGroupAsync(Hot h, Guid asset, string number, string? basis = Combustibles) =>
        CreateAsync(h.W.Luis.Client, PermitBody(null, "asset", asset, number, HotValues(h.W, basis), group: HotGroup));

    // ============================================================================ AC1 selector

    [Fact] // SAF-50-AC1: the planner creates hot work permits by group on 2027-04-06: P-101 (flagged) gets hot_work_covered (hard stop), the bench hot_work_internal (warn); each writes workorders.permit.mode_selected with the flag state; clearing the flag on 2027-04-07 leaves P-0030 on the covered template
    public async Task SAF50_AC1_GivenAssetFlag_WhenCreatedByGroup_ThenTemplateFollowsFlag()
    {
        var h = await SetupAsync("h-ac1");
        var p30 = R9Calc.Id(await R9Calc.OkAsync(await ByGroupAsync(h, h.Pump, "P-0030"), "P-0030 on P-101"));
        var p31 = R9Calc.Id(await R9Calc.OkAsync(await ByGroupAsync(h, h.Bench, "P-0031"), "P-0031 on the bench"));
        var covered = await GetAsync(h.W.Luis.Client, p30);
        Assert.Equal(h.Covered, R9Calc.G(covered, "permitTemplateVersionId"));
        Assert.Equal("true", R9Calc.S(covered, "hardStop"));
        var bench = await GetAsync(h.W.Luis.Client, p31);
        Assert.Equal(h.Internal, R9Calc.G(bench, "permitTemplateVersionId"));
        Assert.Equal("false", R9Calc.S(bench, "hardStop"));
        Assert.Equal(1L, await AuditNamingAsync(fx, h.W.X.Org, ModeSelected, p30));
        Assert.Equal(1L, await AuditNamingAsync(fx, h.W.X.Org, ModeSelected, p31));
        var payloads = await R9Calc.AuditPayloadsAsync(fx, h.W.X.Org, ModeSelected, p30);
        Assert.True(payloads.Count == 1 && payloads[0].Contains("true", StringComparison.Ordinal) && payloads[0].Contains(HotCovered, StringComparison.Ordinal),
            "mode_selected names the template and the flag state true: " + string.Join(" | ", payloads));

        Now = R5.Chi(2027, 4, 7, 9);
        await R9Calc.OkAsync(await R4P.AssetFlagClearAsync(h.W.X.AdminA, h.Pump, h.W.Flag), "clear the flag");
        Assert.Equal(h.Covered, R9Calc.G(await GetAsync(h.W.Luis.Client, p30), "permitTemplateVersionId"));
    }

    [Fact] // SAF-50-AC1 negative / S17j: passing the covered version id for the bench is 422 permit_mode_selected_by_asset (and the internal id for P-101 too); no permit row
    public async Task SAF50_AC1_GivenWrongModeVersion_WhenCreated_Then422()
    {
        var h = await SetupAsync("h-ac1n");
        await R9Calc.RefusedAsync(await CreateAsync(h.W.Luis.Client, PermitBody(h.Covered, "asset", h.Bench, "P-0032", HotValues(h.W))), 422, ModeByAsset, null, "covered id on the bench");
        await R9Calc.RefusedAsync(await CreateAsync(h.W.Luis.Client, PermitBody(h.Internal, "asset", h.Pump, "P-0033", HotValues(h.W))), 422, ModeByAsset, null, "internal id on P-101");
        Assert.Equal(0L, await PermitsNumberedAsync(fx, h.W.X.Org, "P-0032"));
        Assert.Equal(0L, await PermitsNumberedAsync(fx, h.W.X.Org, "P-0033"));
    }

    [Fact] // SAF-50-AC1 / F525: the work-order path picks by the order's asset the same way: the group on an order of P-101 gives covered; the covered id on an order of the bench is 422 permit_mode_selected_by_asset
    public async Task SAF50_AC1_F525_GivenWorkOrderPath_WhenCreated_ThenSameSelector()
    {
        var h = await SetupAsync("h-ac1w");
        var pumpOrder = await OrderAsync(fx, h.W, h.Pump, "Weld bracket on P-101");
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(h.W.Luis.Client, pumpOrder, null, "P-0034", HotValues(h.W), group: HotGroup), "group on the P-101 order"));
        Assert.Equal(h.Covered, R9Calc.G(await GetAsync(h.W.Luis.Client, p), "permitTemplateVersionId"));
        var benchOrder = await OrderAsync(fx, h.W, h.Bench, "Weld the bench leg");
        await R9Calc.RefusedAsync(await WoAddAsync(h.W.Luis.Client, benchOrder, h.Covered, "P-0035", HotValues(h.W)), 422, ModeByAsset, null, "covered id on the bench order");
        Assert.Equal(0L, await PermitsNumberedAsync(fx, h.W.X.Org, "P-0035"));
    }

    // ============================================================================ AC2 wait from work ended

    [Fact] // SAF-50-AC2: P-0030 current with fire_watch_basis "Combustibles within 35 feet" and work_ended_at 10 minutes ago: Ivan's cancel is 409 permit_minimum_wait_not_reached naming the earliest site time (work ended + 30, "h:mm AM CST/CDT"); a permit whose work ended 31 minutes ago cancels
    public async Task SAF50_AC2_GivenWorkEnded_WhenCancelledEarlyThenLate_ThenRefusedThenOk()
    {
        var h = await SetupAsync("h-ac2");
        var p30 = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0030");
        await DbTimesAsync(fx, h.W.X.Org, p30, -60, 360); // Run 12 Gate 4 (disclosed amendment, F1075): work_ended_at lies between the issue and now (F1058), so issued_at moves back first
        var ended = (await DbNowAsync(fx)).AddMinutes(-10);
        ended = new DateTimeOffset(ended.Year, ended.Month, ended.Day, ended.Hour, ended.Minute, 0, TimeSpan.Zero);
        await R12Rec.CreatedAsync(await WorkEndedAsync(h.W.Ivan.Client, p30, ended), "work ended 10 minutes ago");
        Assert.Equal(1L, await AuditNamingAsync(fx, h.W.X.Org, WorkEnded, p30));
        Assert.Equal([$"{ended.AddMinutes(30):yyyy-MM-dd'T'HH:mm}|"], await ClocksAsync(fx, h.W.X.Org, p30));
        await R9Calc.RefusedAsync(await CancelAsync(h.W.Ivan.Client, p30, "Weld complete"), 409, MinWait, LocalText(ended.AddMinutes(30)), "cancel 10 minutes after work ended");
        Assert.Equal("current", await StatusAsync(fx, h.W.X.Org, p30));

        var p36 = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0036");
        await DbTimesAsync(fx, h.W.X.Org, p36, -60, 360); // Run 12 Gate 4 (disclosed amendment, F1075): work_ended_at lies between the issue and now (F1058), so issued_at moves back first
        await R12Rec.CreatedAsync(await WorkEndedAsync(h.W.Ivan.Client, p36, (await DbNowAsync(fx)).AddMinutes(-31)), "work ended 31 minutes ago");
        await R9Calc.OkAsync(await CancelAsync(h.W.Ivan.Client, p36, "Weld complete"), "cancel 31 minutes after work ended");
        Assert.Equal("cancelled", await StatusAsync(fx, h.W.X.Org, p36));
    }

    // ============================================================================ AC3 anchor missing, write once

    [Fact] // SAF-50-AC3: with the fire-watch condition true and no work_ended_at, cancel is 409 permit_anchor_missing with "Enter the time the hot work ended" (no fallback to issue + 30, even with issued_at moved 2 hours back); work_ended_at written twice is 409 anchor_already_set; one clock
    public async Task SAF50_AC3_GivenNoAnchor_WhenCancelled_ThenAnchorMissingAndWriteOnce()
    {
        var h = await SetupAsync("h-ac3");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0030");
        await DbTimesAsync(fx, h.W.X.Org, p, -120, 360);
        await R9Calc.RefusedAsync(await CancelAsync(h.W.Ivan.Client, p, "Weld complete"), 409, AnchorMissing, "Enter the time the hot work ended", "cancel without work ended");
        Assert.Equal("current", await StatusAsync(fx, h.W.X.Org, p));

        await R12Rec.CreatedAsync(await WorkEndedAsync(h.W.Ivan.Client, p, (await DbNowAsync(fx)).AddMinutes(-40)), "work ended");
        await R9Calc.RefusedAsync(await WorkEndedAsync(h.W.Ivan.Client, p, (await DbNowAsync(fx)).AddMinutes(-35)), 409, AnchorSet, null, "a second work ended");
        Assert.Equal(1L, await EntryCountAsync(fx, h.W.X.Org, p, "work_ended_at"));
        Assert.Single(await ClocksAsync(fx, h.W.X.Org, p));
    }

    [Fact] // SAF-50 / concurrency: two work_ended_at entries at the same time with different operation ids: one 201, the other 409 anchor_already_set; one entry and one clock row
    public async Task SAF50_AC3_GivenConcurrentAnchors_WhenPosted_ThenOne()
    {
        var h = await SetupAsync("h-ac3c");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0030");
        await DbTimesAsync(fx, h.W.X.Org, p, -60, 360); // Run 12 Gate 4 (disclosed amendment, F1075): work_ended_at lies between the issue and now (F1058), so issued_at moves back first
        var now = await DbNowAsync(fx);
        var results = await Task.WhenAll(WorkEndedAsync(h.W.Ivan.Client, p, now.AddMinutes(-40)), WorkEndedAsync(h.W.Sam.Client, p, now.AddMinutes(-39)));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        await R9Calc.RefusedAsync(results.Single(r => r.StatusCode != HttpStatusCode.Created), 409, AnchorSet, null, "the losing anchor");
        Assert.Equal(1L, await EntryCountAsync(fx, h.W.X.Org, p, "work_ended_at"));
        Assert.Single(await ClocksAsync(fx, h.W.X.Org, p));
    }

    // ============================================================================ AC4 no condition, no wait

    [Fact] // SAF-50-AC4: P-0031 with fire_watch_basis empty is cancelled right after issue (no anchor needed, no wait); no clock row exists for it
    public async Task SAF50_AC4_GivenNoFireWatchBasis_WhenCancelledAtOnce_ThenOkNoClock()
    {
        var h = await SetupAsync("h-ac4");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0031", basis: null);
        await R9Calc.OkAsync(await CancelAsync(h.W.Ivan.Client, p, "Weld complete"), "cancel 0 minutes after issue");
        Assert.Equal("cancelled", await StatusAsync(fx, h.W.X.Org, p));
        Assert.Empty(await ClocksAsync(fx, h.W.X.Org, p));
    }

    // ============================================================================ AC5 fire watch role

    [Fact] // SAF-50-AC5: with fire_watch_basis set, naming Pat (no fire_watch role) in fire_watch is 422 permit_person_role_missing; Sam (holds it) saves
    public async Task SAF50_AC5_GivenFireWatchWithoutRole_WhenSaved_Then422ElseSaves()
    {
        var h = await SetupAsync("h-ac5");
        await R9Calc.RefusedAsync(await CreateAsync(h.W.Luis.Client, PermitBody(null, "asset", h.Pump, "P-0037", HotValues(h.W, fireWatch: h.W.Pat.Id), group: HotGroup)),
            422, PersonRoleMissing, null, "Pat as fire watch");
        Assert.Equal(0L, await PermitsNumberedAsync(fx, h.W.X.Org, "P-0037"));
        await R9Calc.OkAsync(await CreateAsync(h.W.Luis.Client, PermitBody(null, "asset", h.Pump, "P-0038", HotValues(h.W, fireWatch: h.W.Sam.Id), group: HotGroup)), "Sam as fire watch");
    }

    // ============================================================================ AC6 isolation

    [Fact] // SAF-50-AC6: a Bravo user and an Alpha user outside Plant 1 read P-0030 and record work_ended_at: 404 with the unknown-id body; no entry and no clock; NC1 an Alpha user at Plant 1 reads it (200); NC2 records the entry (201)
    public async Task SAF50_AC6_GivenOutsiders_WhenReadOrWorkEnded_Then404NoClock()
    {
        var h = await SetupAsync("h-ac6");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0030");
        await DbTimesAsync(fx, h.W.X.Org, p, -60, 360); // Run 12 Gate 4 (disclosed amendment, F1075): work_ended_at lies between the issue and now (F1058), so issued_at moves back first
        var b = await BravoAsync(fx, "h-ac6");
        var outsider = await R4P.PersonAsync(fx, h.W.X, "Olga", [h.W.X.Main], "work_orders.view", "work_orders.execute");
        var ended = (await DbNowAsync(fx)).AddMinutes(-40);
        foreach (var (c, who) in new[] { (b.AdminA, "Bravo"), (outsider.Client, "outsider") })
        {
            var unknown = await UnknownPermitBodyAsync(c);
            Assert.Equal(unknown, await R5.NotFoundAsync(await c.GetAsync($"{Permits}/{p}"), $"{who} reads"));
            Assert.Equal(unknown, await R5.NotFoundAsync(await WorkEndedAsync(c, p, ended), $"{who} records work ended"));
        }

        Assert.Equal(0L, await EntryCountAsync(fx, h.W.X.Org, p));
        Assert.Empty(await ClocksAsync(fx, h.W.X.Org, p));
        await GetAsync(h.W.Sam.Client, p); // NC1
        await R12Rec.CreatedAsync(await WorkEndedAsync(h.W.Sam.Client, p, ended), "NC2: Sam records work ended");
    }

    // ============================================================================ AC7 automation, audit, idempotency

    [Fact] // SAF-50-AC7 / S27: an AI account setting selector_when_flag on hot_work_covered is refused 403 with exactly one refusal row; the selector is unchanged (true)
    public async Task SAF50_AC7_GivenAiAccount_WhenChangingSelector_Then403Unchanged()
    {
        var h = await SetupAsync("h-ac7a");
        var template = await TemplateIdAsync(fx, h.W.X.Org, HotCovered);
        var name = await fx.AsAppAsync(h.W.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.permit_template WHERE id = @t", ("t", template)));
        var rv = await fx.AsAppAsync(h.W.X.Org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.permit_template WHERE id = @t", ("t", template)));
        _ = ServiceTypes;
        var seq = await R12Rec.SeqAsync(fx, h.W.X.Org);
        var ex = await R12Rec.InvokeAsync(h.W.X.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "WorkOrderTemplateService", "UpdatePermitAsync",
            new { name, legallyRequired = true, active = true, requiresNumber = false, rowVersion = rv, selectorGroup = HotGroup, selectorFlagCode = h.W.Flag, selectorWhenFlag = false }, [template]);
        Assert.True(ex is CodedException { Status: 403 }, "AI flips the selector: " + R12Rec.Show(ex));
        Assert.Single(await R12Rec.AuditSinceAsync(fx, h.W.X.Org, seq));
        Assert.Equal("true", await fx.AsAppAsync(h.W.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT selector_when_flag::text FROM app.permit_template WHERE id = @t", ("t", template))));
    }

    [Fact] // SAF-50-AC7: with workorders.permit.cancelled refused for P-0030 (wait passed), Ivan's cancel fails: the permit stays current and its clock is unchanged
    public async Task SAF50_AC7_GivenAuditFails_WhenCancelled_ThenCurrentClockUnchanged()
    {
        var h = await SetupAsync("h-ac7b");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0030");
        await DbTimesAsync(fx, h.W.X.Org, p, -60, 360); // Run 12 Gate 4 (disclosed amendment, F1075): work_ended_at lies between the issue and now (F1058), so issued_at moves back first
        await R12Rec.CreatedAsync(await WorkEndedAsync(h.W.Ivan.Client, p, (await DbNowAsync(fx)).AddMinutes(-40)), "work ended");
        var clockBefore = await fx.AsAppAsync(h.W.X.Org, c => Sql.RowsAsync(c, "SELECT to_jsonb(k)::text FROM app.work_order_clock k WHERE subject_kind = 'permit' AND subject_id = @p", ("p", p)));
        var res = await WithAuditRefusedForAsync(fx, h.W.X.Org, Cancelled, p, () => CancelAsync(h.W.Ivan.Client, p, "Weld complete"));
        Assert.False(res.IsSuccessStatusCode, "the cancel fails with its audit row");
        Assert.Equal("current", await StatusAsync(fx, h.W.X.Org, p));
        Assert.Equal(clockBefore, await fx.AsAppAsync(h.W.X.Org, c => Sql.RowsAsync(c, "SELECT to_jsonb(k)::text FROM app.work_order_clock k WHERE subject_kind = 'permit' AND subject_id = @p", ("p", p))));
    }

    [Fact] // SAF-50-AC7: work_ended_at submitted twice with the same operation id: one entry, one work_ended row and exactly one clock row; the replay answers the first entry
    public async Task SAF50_AC7_GivenSameOperationId_WhenWorkEndedTwice_ThenOneClock()
    {
        var h = await SetupAsync("h-ac7c");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0030");
        await DbTimesAsync(fx, h.W.X.Org, p, -60, 360); // Run 12 Gate 4 (disclosed amendment, F1075): work_ended_at lies between the issue and now (F1058), so issued_at moves back first
        var ended = (await DbNowAsync(fx)).AddMinutes(-40);
        var op = Guid.CreateVersion7().ToString();
        var first = await R12Rec.CreatedAsync(await WorkEndedAsync(h.W.Ivan.Client, p, ended, op), "work ended");
        var again = await R9Calc.OkAsync(await WorkEndedAsync(h.W.Ivan.Client, p, ended, op), "replay");
        Assert.Equal(R9Calc.Id(first), R9Calc.Id(again));
        Assert.Equal(1L, await EntryCountAsync(fx, h.W.X.Org, p, "work_ended_at"));
        Assert.Equal(1L, await AuditNamingAsync(fx, h.W.X.Org, WorkEnded, p));
        Assert.Single(await ClocksAsync(fx, h.W.X.Org, p));
    }

    [Fact] // F502: an AI account recording work_ended_at (the anchor that opens the cancel) through the service is refused 403 regulated_action_person_only with one refusal row; no entry, no clock
    public async Task F502_GivenAiAccount_WhenRecordingAnchor_ThenPersonOnlyNoClock()
    {
        var h = await SetupAsync("h-f502");
        var p = await CurrentHotAsync(fx, h.W, h.Covered, h.Pump, "P-0030");
        _ = ServiceTypes;
        var seq = await R12Rec.SeqAsync(fx, h.W.X.Org);
        var ex = await R12Rec.InvokeAsync(h.W.X.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "PermitService", "AddEntryAsync",
            EntryBody("work_ended_at", Iso((await DbNowAsync(fx)).AddMinutes(-40))), [p]);
        Assert.True(R12Rec.IsPersonOnly(ex), "AI records work ended: " + R12Rec.Show(ex));
        await R12Rec.OneRefusalAsync(fx, h.W.X.Org, seq, "ai", "AI records work ended", "permit");
        Assert.Equal(0L, await EntryCountAsync(fx, h.W.X.Org, p));
        Assert.Empty(await ClocksAsync(fx, h.W.X.Org, p));
    }
}
