using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6, REF-65 (QA H27, red first; REUSE): closed refrigerant records take addenda only. F1445: a regulated sealed record's reopen keeps
/// record_sealed_regulated (the spec's record_closed_use_addendum is accepted for the status route and the entry route). The pack-wide scan
/// (AC5) is structural (Run14RoundR6Tests). Rules: pack records are never rule subjects (R5 structural pin); the rule half here is the actor
/// path (a rule actor closing a regulated leak work order through CloseoutService.CloseAsync is refused), the saved-rule half is AC2-partial
/// (the automation rule body shape is not pinned by the spec; flagged).
/// </summary>
public sealed class RefrigerantR6Ref65Tests(TestDatabase fx)
{
    private static readonly string[] ClosedCodes = [UseAddendumRec, SealedRegulated, UseAddendumWo];

    private static async Task ClosedRefusalAsync(HttpResponseMessage res, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 409 && ClosedCodes.Any(c => body.Contains(c, StringComparison.Ordinal)), $"{what}: 409 {string.Join(" or ", ClosedCodes)}, got {(int)res.StatusCode}: {body}");
    }

    /// <summary>The exceedance with a held follow-up test, closed (the close route, or set-up SQL when the route does not close it: never asserted).</summary>
    private async Task<Sched> ClosedExAsync(string key)
    {
        var s = await SchedWorldAsync(fx, "6" + key);
        var close = await R2Pack.StatusAsync(s.L.Dana, s.Ex, "closed", "All leaks repaired and verified");
        if (!close.IsSuccessStatusCode)
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET status = 'closed', closed_at = now(), closed_by = created_by, sealed_regulated = true WHERE id = @r", ("r", s.Ex));
        return s;
    }

    [Fact] // REF-65-AC1 (source acceptance): the held follow-up test entry and the closed record cannot be set back to open: 409 (use addendum, or record_sealed_regulated, F1445), nothing changes, and one records.regulatedaction.refused per attempt in its own unit
    public async Task REF65_AC1_GivenClosedExceedanceWithHeldTest_WhenReopened_ThenRefusedAndLogged()
    {
        var s = await ClosedExAsync("65a1");
        var before = await R9Calc.AuditAsync(fx, s.Org, RegulatedRefused);
        await ClosedRefusalAsync(await LeakStatusAsync(s.L.Dana, fx, s.Org, s.Ex, s.FollowUp, "open", "Re-test needed"), "the held test back to open");
        await ClosedRefusalAsync(await R2Pack.StatusAsync(s.L.Dana, s.Ex, "open", "Reopen to fix a date"), "the record back to open (status route)");
        await ClosedRefusalAsync(await R2Pack.ReopenAsync(s.L.Dana, s.Ex), "the record back to open (reopen route)");
        Assert.Equal("closed", await StatusOfAsync(fx, s.Org, s.Ex));
        Assert.Contains("held", string.Join(" ", await EntryRowsAsync(fx, s.Org, s.Ex, "followup_test")), StringComparison.Ordinal);
        Assert.True(await R9Calc.AuditAsync(fx, s.Org, RegulatedRefused) - before >= 3, "one refusal row per attempt");
    }

    [Fact] // REF-65-AC2 (actor half): a rule actor closing the regulated leak work order is refused and the order stays as it is; the leak work-order types of the four templates are regulated (ref_repair is shipped NOT regulated: red)
    public async Task REF65_AC2_GivenRuleActor_WhenClosingLeakOrder_ThenRefused()
    {
        var c = await ChainWorldAsync(fx, "665a2");
        var wo = await LeakOrderAsync(c.L.Dana, c.Record, "ref_leak_repair");
        var status = await fx.AsAppAsync(c.L.Org, x => Sql.ScalarAsync<string>(x, "SELECT status FROM app.work_order WHERE id = @w", ("w", wo)));
        System.Reflection.Assembly.Load("Wrenchwell.Modules.Work"); // set-up: the by-name lookup loads the Work module first
        var ex = await R12Rec.InvokeAsync(c.L.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "CloseoutService", "CloseAsync", new { reason = "Auto close (QA rule)", rowVersion = (int)await fx.CountAsync(c.L.Org, "SELECT row_version FROM app.work_order WHERE id = @w", ("w", wo)) }, [wo]);
        Assert.True(ex is CodedException { Status: 403 or 409 }, $"the rule close is refused: {R12Rec.Show(ex)}");
        Assert.Equal(status, await fx.AsAppAsync(c.L.Org, x => Sql.ScalarAsync<string>(x, "SELECT status FROM app.work_order WHERE id = @w", ("w", wo))));
        var regulated = await fx.AsAppAsync(c.L.Org, x => Sql.ScalarAsync<string>(x, """
            SELECT coalesce((SELECT to_jsonb(s)->>'regulated' FROM app.work_order w JOIN app.work_order_type_setting s ON s.org_id = w.org_id AND s.type_value_id = w.type_id WHERE w.id = @w), '')
            """, ("w", wo)));
        Assert.Equal("true", regulated);
    }

    [Fact] // REF-65-AC3: on the open exceedance, rule, AI, API, import and sync sources editing status, adding an addendum or editing are refused 403 regulated_action_person_only (or the unknown 404 first for a user-backed import or sync, F1430) and nothing changes; the same status call by Dana succeeds
    public async Task REF65_AC3_GivenNonPersons_WhenActingOnOpenExceedance_ThenRefused()
    {
        var s = await SchedWorldAsync(fx, "665a3");
        var fields = await FieldAsync(fx, s.Org, s.Ex, "chain_state");
        // H28 (disclosed, F1463): the rule, AI, service-account and system-job actors act under an id holding grants at the record's site, so they see the
        // record (visibility first for every actor, F1064) and reach the person-only refusal
        var grantee = (await WithVerbsAsync(fx, s.L.W, "QaActor", [s.L.W.Plant1], "pack_records.view", "pack_records.create", "pack_records.edit", "refrigerant.view", "refrigerant.edit")).Id;
        // F1463 (disclosed, QA H27): the status move keeps base 486e86c1's order (visibility first), so a service account reaches the refusal only as a REAL
        // service account holding pack-record grants: it is proven through its key on the status route (403 person-only, one refusal row), never a 404
        await NonPersonsRefusedOrHiddenAsync(s.Org, "PackRecordService", "ChangeStatusAsync", new { toStatus = "closed", reason = "Auto close (QA)" }, [s.Ex], "status", grantee,
            skip: ActorKind.ServiceAccount);
        string[] scopes = ["pack_records.view", "pack_records.create", "pack_records.edit", "refrigerant.view", "refrigerant.edit"];
        var account = await R6.ServiceAccountAsync(s.L.Dana, s.L.W.DanaId, "QA refrigerant gateway " + R9Calc.Hex(4), scopes);
        var key = (string)(await R6.KeyAsync(s.L.Dana, account, DateOnly.FromDateTime(Now.UtcDateTime).AddDays(30), scopes))["key"]!;
        using var http = Host(fx).CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", key);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{R2Pack.PackRecords}/{s.Ex}/status") { Content = System.Net.Http.Json.JsonContent.Create(new { toStatus = "closed", reason = "Closed by the gateway" }) };
        req.Headers.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());
        var seq = await R12Rec.SeqAsync(fx, s.Org);
        await R9Calc.RefusedAsync(await http.SendAsync(req), 403, PersonOnly, null, "a real service account closes the exceedance");
        await R12Rec.OneRefusalAsync(fx, s.Org, seq, "service_account", "the service account closes", "pack_record");
        await NonPersonsRefusedOrHiddenAsync(s.Org, "PackRecordService", "AddAddendumAsync", new { fieldCode = "chain_state", newValue = "closed", reason = "Auto correction (QA)" }, [s.Ex], "addendum", grantee);
        await NonPersonsRefusedOrHiddenAsync(s.Org, "PackRecordService", "EditAsync", new { fields = new Dictionary<string, object?> { ["chain_state"] = "closed" }, rowVersion = 1 }, [s.Ex], "edit", grantee);
        Assert.Equal("open", await StatusOfAsync(fx, s.Org, s.Ex));
        Assert.Equal(fields, await FieldAsync(fx, s.Org, s.Ex, "chain_state"));
    }

    [Fact] // REF-65-AC4: a closed final plan takes a dated addendum with a reason beside the unchanged original; a reasonless addendum is 422; a direct SQL update of the closed row is refused by the M089 guard
    public async Task REF65_AC4_GivenClosedRecord_WhenAddendaAndSql_ThenOriginalKept()
    {
        var l = await LeakWorldAsync(fx, "665a4");
        var tanya = await TanyaAsync(fx, l);
        var rec = await InspectedAsync(fx, l, tanya, l.A, Date(3, 5)); // a final, locked regulated record (R5)
        var original = await FieldAsync(fx, l.Org, rec, "inspection_date");
        Now = T(Date(3, 20), 9);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(l.Dana, rec, "inspection_date", Ds(Date(3, 4)), "Date copied from the old plan"), "the addendum with a reason");
        Assert.Equal(original, await FieldAsync(fx, l.Org, rec, "inspection_date"));
        Assert.Equal(422, (int)(await R2Pack.AddendumAsync(l.Dana, rec, "inspection_date", Ds(Date(3, 3)), null)).StatusCode);
        Assert.NotNull(await Record.ExceptionAsync(() => fx.AsAppAsync(l.Org,
            c => Sql.ExecAsync(c, "UPDATE app.pack_record SET fields = jsonb_set(fields, '{inspection_date}', '\"2000-01-01\"') WHERE id = @r", ("r", rec)), commit: true)));
        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", rec)));
    }

    [Fact] // REF-65-AC6: a Bravo administrator's addendum on Alpha's closed record is the unknown 404; OP-21 five times stores one addendum; two persons adding addenda to the same field at once store two with distinct sequence numbers; a failing audit writer rolls the addendum back; NC1 Dana's addendum (200), NC2 Bravo on its own record (200)
    public async Task REF65_AC6_GivenBravoReplayRaceAndFailingAudit_WhenAddenda_ThenIsolatedOnceTwoAndRollback()
    {
        var l = await LeakWorldAsync(fx, "665a6");
        var tanya = await TanyaAsync(fx, l);
        var rec = await InspectedAsync(fx, l, tanya, l.A, Date(3, 5));
        Now = T(Date(3, 20), 9);
        var bravo = await BravoAsync(fx, "65a6");
        await SameNotFoundAsync(() => R2Pack.AddendumAsync(bravo.AdminA, Guid.CreateVersion7(), "inspection_date", Ds(Date(3, 4)), "Wrong date"),
            () => R2Pack.AddendumAsync(bravo.AdminA, rec, "inspection_date", Ds(Date(3, 4)), "Wrong date"), "Bravo's addendum");
        var op = Guid.NewGuid().ToString();
        for (var i = 0; i < 5; i++)
            Assert.True((await R9Calc.OpPostAsync(l.Dana, $"{R2Pack.PackRecords}/{rec}/addenda", new Dictionary<string, object?> { ["fieldCode"] = "inspection_date", ["newValue"] = Ds(Date(3, 4)), ["reason"] = "Date copied from the old plan" }, op)).IsSuccessStatusCode, "NC1 and its replays");
        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", rec)));
        var both = await Task.WhenAll(R2Pack.AddendumAsync(l.Dana, rec, "inspection_date", Ds(Date(3, 3)), "Second desk correction"), R2Pack.AddendumAsync(l.Ines, rec, "inspection_date", Ds(Date(3, 2)), "Third desk correction"));
        Assert.All(both, r => Assert.True(r.IsSuccessStatusCode, $"concurrent addendum: {(int)r.StatusCode}"));
        Assert.Equal(3L, await fx.CountAsync(l.Org, "SELECT count(DISTINCT seq) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", rec)));
        // H28 (disclosed test edit): the addendum event as built is records.packaddendum.added (PackRecordEvents.AddendumAdded; R14R5.AddendumAdded names another string)
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.Org, "records.packaddendum.added", () => R2Pack.AddendumAsync(l.Dana, rec, "inspection_date", Ds(Date(3, 1)), "Fourth correction"));
        Assert.False(res.IsSuccessStatusCode, $"the addendum fails with its audit row ({AddendumAdded}): {(int)res.StatusCode}");
        Assert.Equal(3L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", rec)));
        var bl = await LeakWorldAsync(fx, "6b65a6");
        var bt = await TanyaAsync(fx, bl);
        var brec = await InspectedAsync(fx, bl, bt, bl.A, Date(3, 5));
        Now = T(Date(3, 20), 9);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(bl.Dana, brec, "inspection_date", Ds(Date(3, 4)), "Date copied from the old plan"), "NC2");
    }
}
