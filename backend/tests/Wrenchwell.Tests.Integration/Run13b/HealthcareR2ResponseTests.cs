using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R2, the response record (HCF-22) and the fire watch log (HCF-23), red first: exactly two selectable choices (the third value
/// "not required, restored within limit" is derived, never sent), who decided and who carried out required, a correction supersedes and never
/// edits, a record closed over the limit with no response keeps limit_passed_no_response; the fire watch facade over TimedEntryService (spec
/// 3.6): a plan only when the licensee set the interval, missed-slot reminders once per slot, append-only entries with addenda, two devices on
/// one slot 409, the restoration ends the plan with reason "restored", renew ends the running plan and starts a new one (F1511).
/// </summary>
public sealed class HealthcareR2ResponseTests(TestDatabase fx)
{
    private static async Task<Guid> OpenAtEightAsync(IW i)
    {
        Now = At(6, 15, 8, 2);
        return await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
    }

    // ============================================================================ HCF-22

    [Fact] // HCF-22-AC1: restored 19:30 (11h30) with no response, Ravi signs: closed, limit_passed_no_response true and kept, response_value empty, the history row "no response recorded", no claim of adequacy
    public async Task HCF22_AC1_GivenOverLimitNoResponse_WhenSignedAndClosed_ThenFlagKept()
    {
        var i = await ImpWorldAsync(fx, "22a1");
        var id = await RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 19, 30));
        Now = At(6, 15, 19, 50);
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, i.Ravi, id, 1), "Ravi verifies the restoration");
        var row = await RowAsync(fx, i.Org, id);
        Assert.Equal("closed", row.Status);
        Assert.Equal("true", F(row.Fields, "limit_passed_no_response"));
        Assert.True(string.IsNullOrEmpty(F(row.Fields, "response_value")), "no response value: " + row.Fields.ToJsonString());
        Now = At(6, 16, 9);
        var history = RowOf(await RowsAsync(i.Ravi.Client, Query(History, i.Site)), id);
        Assert.Equal("true", R9Calc.S(history, "noResponseRecorded"));
        var text = (await ViewAsync(i.Ravi.Client, id)).ToJsonString() + history?.ToJsonString();
        NoClaim(text, "the closed impairment");
        Assert.DoesNotContain("adequate", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // HCF-22-AC2: restored at 14:00 (6 h) with no response, signed: response_value "not required, restored within limit", flag false; a request setting response_value or choice not_required is 422
    public async Task HCF22_AC2_GivenWithinLimit_WhenSigned_ThenThirdValueDerived()
    {
        var i = await ImpWorldAsync(fx, "22a2");
        var id = await RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 14));
        var sneak = ResponseBody(FireWatch, i.Ravi.Id, i.Dana.Id, At(6, 15, 13));
        sneak["response_value"] = NotRequired;
        sneak["responseValue"] = NotRequired;
        await R9Calc.RefusedAsync(await RespondAsync(i.Dana.Client, id, sneak), 422, null, null, "a request that sets response_value");
        await R9Calc.RefusedAsync(await RespondAsync(i.Dana.Client, id, ResponseBody("not_required", i.Ravi.Id, i.Dana.Id, At(6, 15, 13))), 422, null, null, "choice not_required");
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, i.Ravi, id, 1), "Ravi verifies");
        var row = await RowAsync(fx, i.Org, id);
        Assert.Equal(NotRequired, F(row.Fields, "response_value"));
        Assert.Equal("false", F(row.Fields, "limit_passed_no_response"));
        Assert.Empty(await EntryRowsAsync(fx, i.Org, id, "response"));
    }

    [Fact] // HCF-22-AC3: at 11 hours: evacuated without decided_by 422; with Ravi deciding and Dana carrying out at 18:20 recorded; "partial" 422; response_recorded audited; still over limit
    public async Task HCF22_AC3_GivenOpenOverLimit_WhenResponsesPosted_ThenTwoValuesWithWhoAndWhen()
    {
        var i = await ImpWorldAsync(fx, "22a3");
        var id = await OpenAtEightAsync(i);
        Now = At(6, 15, 19);
        await R9Calc.RefusedAsync(await RespondAsync(i.Dana.Client, id, ResponseBody(Evacuated, null, i.Dana.Id, At(6, 15, 18, 20))), 422, null, "decided_by", "no decided_by");
        await R9Calc.RefusedAsync(await RespondAsync(i.Dana.Client, id, ResponseBody(Evacuated, i.Ravi.Id, null, At(6, 15, 18, 20))), 422, null, "carried_out_by", "no carried_out_by");
        var ok = await RespondAsync(i.Dana.Client, id, ResponseBody(Evacuated, i.Ravi.Id, i.Dana.Id, At(6, 15, 18, 20)));
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        await R9Calc.RefusedAsync(await RespondAsync(i.Dana.Client, id, ResponseBody("partial", i.Ravi.Id, i.Dana.Id, At(6, 15, 18, 25))), 422, null, null, "a third value");
        await R9Calc.RefusedAsync(await RespondAsync(i.Dana.Client, id, ResponseBody(null, i.Ravi.Id, i.Dana.Id, At(6, 15, 18, 25))), 422, null, null, "no choice (no default)");
        var entries = await EntryRowsAsync(fx, i.Org, id, "response");
        var e = Assert.Single(entries);
        Assert.Contains("|recorded|", e, StringComparison.Ordinal);
        Assert.Contains(i.Ravi.Id.ToString(), e, StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAboutAsync(fx, i.Org, ResponseRecorded, id));
        Assert.True(B(await ElapsedOkAsync(i.Dana.Client, id), "over_limit"), "a response does not clear the over-limit flag");
    }

    [Fact] // HCF-22-AC4: a correction to fire_watch_established with a reason, replayed three times: the first entry superseded with its fields unchanged, one new recorded entry referencing it, one fire watch plan
    public async Task HCF22_AC4_GivenRecordedResponse_WhenCorrectedAndReplayed_ThenSupersededOnce()
    {
        var i = await ImpWorldAsync(fx, "22a4");
        await SettingOkAsync(i, FireWatchKey, 60);
        var id = await OpenAtEightAsync(i);
        Now = At(6, 15, 9);
        await R9Calc.OkAsync(await RespondAsync(i.Dana.Client, id, ResponseBody(Evacuated, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 50))), "the first response");
        var first = Assert.Single(await EntryRowsAsync(fx, i.Org, id, "response"));
        var firstId = Guid.Parse(first.Split('|')[0]);
        var firstFields = first.Split('|', 5)[4];

        var op = Guid.NewGuid().ToString();
        var body = ResponseBody(FireWatch, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 55), refEntry: firstId, reason: "Wrong option selected");
        for (var n = 0; n < 3; n++) await R9Calc.OkAsync(await RespondAsync(i.Dana.Client, id, body, op), $"correction send {n + 1}");

        var rows = await EntryRowsAsync(fx, i.Org, id, "response");
        Assert.Equal(2, rows.Count);
        var old = rows.Single(r => r.StartsWith(firstId.ToString(), StringComparison.Ordinal));
        Assert.Contains("|superseded|", old, StringComparison.Ordinal);
        Assert.Equal(firstFields, old.Split('|', 5)[4]);
        var fresh = rows.Single(r => !r.StartsWith(firstId.ToString(), StringComparison.Ordinal));
        Assert.Contains("|recorded|" + firstId, fresh, StringComparison.Ordinal);
        Assert.Single(await PlansAsync(fx, i.Org, id));
        Assert.Equal(1L, await AuditAboutAsync(fx, i.Org, ResponseSuperseded, id));
    }

    [Theory] // HCF-22-AC5: a rule and an AI caller posting a response on Alpha's record are refused 403 person-only with an own-transaction refusal row; nothing changes
    [InlineData(ActorKind.Rule, "rule", "rule")]
    [InlineData(ActorKind.Ai, "ai", "ai")]
    public async Task HCF22_AC5_GivenRuleOrAi_WhenResponding_ThenRefused(ActorKind kind, string source, string dbKind)
    {
        var i = await ImpWorldAsync(fx, "22a5" + source);
        var id = await OpenAtEightAsync(i);
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await InvokeHcAsync(i.Org, kind, Guid.CreateVersion7(), source, ResponseWords, ResponseBody(Evacuated, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 30)), [id]);
        IsPersonOnly(ex, source + " records a response");
        await OneHcRefusalAsync(fx, i.Org, seq, dbKind, source + " records a response");
        Assert.Empty(await EntryRowsAsync(fx, i.Org, id, "response"));
        Now = At(6, 15, 8, 31); // QA self-correction (r2g3): the control instant 08:30 must not be in the future of the API clock
        Assert.Equal(HttpStatusCode.Created, (await RespondAsync(i.Dana.Client, id, ResponseBody(Evacuated, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 30)))).StatusCode); // control: Dana 201
    }

    [Theory] // contract: the other non-person actors (import, sync, system, API key) are refused on the response too
    [InlineData(ActorKind.User, "import_batch", "user")]
    [InlineData(ActorKind.User, "sync", "user")]
    [InlineData(ActorKind.SystemJob, "job", "system_job")]
    [InlineData(ActorKind.ServiceAccount, "api", "service_account")]
    public async Task HCF22_AC5_GivenOtherNonPersons_WhenResponding_ThenRefused(ActorKind kind, string source, string dbKind)
    {
        var i = await ImpWorldAsync(fx, "22a5o" + K(source));
        var id = await OpenAtEightAsync(i);
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var ex = await InvokeHcAsync(i.Org, kind, ActorIdFor(kind, i), source, ResponseWords, ResponseBody(Evacuated, i.Ravi.Id, i.Dana.Id, At(6, 15, 8, 30)), [id]);
        IsPersonOnly(ex, source + " records a response");
        await OneHcRefusalAsync(fx, i.Org, seq, dbKind, source + " records a response");
        Assert.Empty(await EntryRowsAsync(fx, i.Org, id, "response"));
    }

    // ============================================================================ HCF-23

    private async Task<(IW I, Guid Record, Guid Plan)> WatchAsync(string key)
    {
        var i = await ImpWorldAsync(fx, key);
        await SettingOkAsync(i, FireWatchKey, 60);
        var id = await OpenAtEightAsync(i);
        Now = At(6, 15, 18, 22);
        await R9Calc.OkAsync(await RespondAsync(i.Dana.Client, id, ResponseBody(FireWatch, i.Ravi.Id, i.Dana.Id, At(6, 15, 18, 20))), "fire watch established");
        var plan = Assert.Single(await PlansAsync(fx, i.Org, id));
        return (i, id, Guid.Parse(plan.Split('|')[0]));
    }

    private Task<long> MissedClaimsAsync(Guid org, Guid plan, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @p AND recipient_user_id = @u", ("p", plan), ("u", user));

    [Fact] // HCF-23-AC1: interval 60, response at 18:20 carried out by Dana, no entry: Dana reminded once for slot 1 at 19:21 (strict sweep; not again at 19:25), once for slot 2 at 20:21; one claim each; plan running
    public async Task HCF23_AC1_GivenMissedSlots_WhenReminderRuns_ThenOncePerSlot()
    {
        var (i, id, plan) = await WatchAsync("23a1");
        // QA alignment (disclosed): the Run 6 reminder sweep is strict (missed when now > due + grace), so slot 1 (due 19:20, grace 0) is missed at 19:21
        await R6Q.TimedEntryJobAsync(i.Org, At(6, 15, 19, 21));
        Assert.Equal(1L, await MissedClaimsAsync(i.Org, plan, i.Dana.Id));
        await R6Q.TimedEntryJobAsync(i.Org, At(6, 15, 19, 25));
        Assert.Equal(1L, await MissedClaimsAsync(i.Org, plan, i.Dana.Id));
        await R6Q.TimedEntryJobAsync(i.Org, At(6, 15, 20, 21));
        Assert.Equal(2L, await MissedClaimsAsync(i.Org, plan, i.Dana.Id));
        Assert.Equal("running", await R6Q.PlanStateAsync(fx, i.Org, plan));
        Assert.Contains("|60|", Assert.Single(await PlansAsync(fx, i.Org, id)), StringComparison.Ordinal);
    }

    [Fact] // HCF-23-AC2: an entry for slot 1 (area, note) cannot be changed or deleted (DB guard), the original stays; an addendum with a reason is a separate row; the log shows both
    public async Task HCF23_AC2_GivenEntry_WhenEditedDeletedThenAddendum_ThenAppendOnly()
    {
        var (i, id, plan) = await WatchAsync("23a2");
        Now = At(6, 15, 19, 16);
        await R9Calc.OkAsync(await FwEntryAsync(i.Dana.Client, id, FwEntryBody(1, At(6, 15, 19, 15))), "the slot 1 entry");
        var entry = await fx.AsAppAsync(i.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_timed_entry WHERE plan_id = @p AND slot_no = 1", ("p", plan)));
        Assert.Equal("East Wing level 3 corridor", await fx.AsAppAsync(i.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(e)->>'area' FROM app.record_timed_entry e WHERE id = @e", ("e", entry))));
        var edit = await fx.AsAppAsync(i.Org, c => R9Calc.TryAsync(c, "UPDATE app.record_timed_entry SET note = 'Edited' WHERE id = @e", ("e", entry)));
        var areaEdit = await fx.AsAppAsync(i.Org, c => R9Calc.TryAsync(c, "UPDATE app.record_timed_entry SET area = 'Level 4 corridor' WHERE id = @e", ("e", entry)));
        var delete = await fx.AsAppAsync(i.Org, c => R9Calc.TryAsync(c, "DELETE FROM app.record_timed_entry WHERE id = @e", ("e", entry)));
        Assert.NotNull(edit);
        Assert.NotNull(areaEdit);
        Assert.NotNull(delete);
        await R9Calc.OkAsync(await FwAddendumAsync(i.Dana.Client, id, 1, At(6, 15, 19, 15), "Area should read level 4 corridor", "Wrong level written"), "the addendum");
        await R9Calc.RefusedAsync(await FwAddendumAsync(i.Dana.Client, id, 1, At(6, 15, 19, 15), "No reason given", null), 422, null, null, "an addendum without a reason");
        var rows = await R6Q.EntryRowsAsync(fx, i.Org, plan);
        Assert.Equal(2, rows.Count(r => r.StartsWith("1|", StringComparison.Ordinal)));
        Assert.Equal("No smoke, doors latched", await fx.AsAppAsync(i.Org, c => Sql.ScalarAsync<string>(c, "SELECT note FROM app.record_timed_entry WHERE id = @e", ("e", entry))));
        Assert.Equal(1L, await AuditAboutAsync(fx, i.Org, FwEntryRecorded, id));
    }

    [Fact] // HCF-23-AC3: interval unset: the fire_watch_established response is stored, no plan and no reminder, the view says "no reminder interval set by the licensee"
    public async Task HCF23_AC3_GivenNoInterval_WhenFireWatchResponse_ThenNoPlanNoInventedNumber()
    {
        var i = await ImpWorldAsync(fx, "23a3");
        var id = await OpenAtEightAsync(i);
        Now = At(6, 15, 18, 22);
        await R9Calc.OkAsync(await RespondAsync(i.Dana.Client, id, ResponseBody(FireWatch, i.Ravi.Id, i.Dana.Id, At(6, 15, 18, 20))), "fire watch established");
        Assert.Single(await EntryRowsAsync(fx, i.Org, id, "response"));
        Assert.Empty(await PlansAsync(fx, i.Org, id));
        await R6Q.TimedEntryJobAsync(i.Org, At(6, 15, 21));
        Assert.Equal(0L, await fx.CountAsync(i.Org, "SELECT count(*) FROM app.reminder_log WHERE recipient_user_id = @u", ("u", i.Dana.Id)));
        // QA self-correction (ruling 7, aligned): the server fact is no plan on the view plus the start refusal naming the missing interval; the screen
        // wording "no reminder interval set by the licensee" is a frontend string (owed by the frontend, not asserted here)
        Assert.True(V(await ViewAsync(i.Dana.Client, id), "fire_watch_plan_id") is null, "no fire watch plan on the view");
        await R9Calc.RefusedAsync(await FwStartAsync(i.Dana.Client, id), 422, null, "reminder interval is set", "starting a plan with no licensee interval");
    }

    [Fact] // HCF-23-AC4: two devices on slot 3 at once: one entry, the other 409 timed_entry_slot_taken; the restoration ends the plan with reason "restored", no reminder after it, plan_ended audited
    public async Task HCF23_AC4_GivenTwoDevicesAndRestoration_ThenOneEntryAndPlanEnded()
    {
        var (i, id, plan) = await WatchAsync("23a4");
        Now = At(6, 15, 21, 15);
        var both = await Task.WhenAll(FwEntryAsync(i.Dana.Client, id, FwEntryBody(3, At(6, 15, 21, 14))), FwEntryAsync(i.Dana.Client, id, FwEntryBody(3, At(6, 15, 21, 14), note: "Second device")));
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.Created);
        await R9Calc.RefusedAsync(both.Single(r => r.StatusCode != HttpStatusCode.Created), 409, SlotTaken, null, "the second device on slot 3");
        Assert.Single(await R6Q.EntryRowsAsync(fx, i.Org, plan), r => r.StartsWith("3|", StringComparison.Ordinal));

        Now = At(6, 15, 21, 30);
        await R9Calc.OkAsync(await RestoreAsync(i.Dana.Client, id, RestoreBody(At(6, 15, 21, 28))), "the restoration");
        var p = Assert.Single(await PlansAsync(fx, i.Org, id));
        Assert.StartsWith(plan + "|ended|", p, StringComparison.Ordinal);
        Assert.EndsWith("|restored", p, StringComparison.OrdinalIgnoreCase);
        var before = await fx.CountAsync(i.Org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @p", ("p", plan));
        await R6Q.TimedEntryJobAsync(i.Org, At(6, 16, 3));
        Assert.Equal(before, await fx.CountAsync(i.Org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @p", ("p", plan)));
        Assert.Equal(1L, await AuditAboutAsync(fx, i.Org, PlanEnded, id));
    }

    [Fact] // F1511 / spec 13 O3: renew ends the running plan and starts a new one; the start route refuses a second running plan (409); end ends it
    public async Task HCF23_O3_GivenRunningPlan_WhenRenewedThenStartedThenEnded_ThenOneRunningAtATime()
    {
        var (i, id, plan) = await WatchAsync("23o3");
        Now = At(6, 15, 22);
        await R9Calc.OkAsync(await FwRenewAsync(i.Dana.Client, id), "renew the plan");
        var plans = await PlansAsync(fx, i.Org, id);
        Assert.Equal(2, plans.Count);
        Assert.StartsWith(plan + "|ended|", plans[0], StringComparison.Ordinal);
        Assert.Contains("|running|", plans[1], StringComparison.Ordinal);
        await R9Calc.RefusedAsync(await FwStartAsync(i.Dana.Client, id), 409, null, null, "a second running plan");
        await R9Calc.OkAsync(await FwEndAsync(i.Dana.Client, id), "end the plan");
        Assert.All(await PlansAsync(fx, i.Org, id), r => Assert.Contains("|ended|", r, StringComparison.Ordinal));
        Assert.True(await AuditAboutAsync(fx, i.Org, PlanStarted, id) >= 2, "each plan start is audited");
    }

    [Fact] // spec 3.6: an evacuated response ends a running fire watch plan
    public async Task HCF23_GivenRunningPlan_WhenEvacuatedResponse_ThenPlanEnded()
    {
        var (i, id, plan) = await WatchAsync("23ev");
        Now = At(6, 15, 19);
        var fw = (await EntryRowsAsync(fx, i.Org, id, "response")).Single();
        await R9Calc.OkAsync(await RespondAsync(i.Dana.Client, id, ResponseBody(Evacuated, i.Ravi.Id, i.Dana.Id, At(6, 15, 18, 58), refEntry: Guid.Parse(fw.Split('|')[0]),
            reason: "Wing evacuated instead")), "the evacuation supersedes the fire watch");
        Assert.Equal("ended", await R6Q.PlanStateAsync(fx, i.Org, plan));
    }

    [Fact] // checklist: an entry area of 121 characters is 422; an entry with clientCapturedAt in the future is 422 captured_in_future
    public async Task HCF23_GivenLongAreaOrFutureCapture_WhenEntry_Then422()
    {
        var (i, id, _) = await WatchAsync("23chk");
        Now = At(6, 15, 19, 16);
        await R9Calc.RefusedAsync(await FwEntryAsync(i.Dana.Client, id, FwEntryBody(1, At(6, 15, 19, 15), area: new string('a', 121))), 422, null, null, "an area of 121 characters");
        await R9Calc.RefusedAsync(await FwEntryAsync(i.Dana.Client, id, FwEntryBody(1, At(6, 15, 19, 15), captured: At(6, 15, 21))), 422, CapturedInFuture, null, "a capture in the future");
    }
}
