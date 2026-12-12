using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run9.R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R5 PEN-34 (permit engine; D15, K532, K533, K545), red first. Contract: R5Support.cs T1 to T5. The entries' instants run on the mutable
/// clock (R9Clk.CtxAsync at the instant); the start gate (AC2) runs on the real-clock Run 3 world. Synthetic data only.
/// </summary>
public sealed class R5PermitTests(TestDatabase fx)
{
    private async Task<(R9Calc.Ctx X, Guid Template, string Name)> SetupAsync(string key, DateTimeOffset at, bool hardStop = true)
    {
        var x = await CtxAsync(fx, key, at);
        var (t, name) = await TemplateAsync(x.AdminA, "Hot work", hardStop);
        return (x, t, name);
    }

    /// <summary>
    /// Run 9 Gate 4 K765 (disclosed): set-up SQL placing a permit's issue and expiry relative to the DATABASE clock (minutes; negative = past). The
    /// Gate 4 H4 fix (K749) decides every permit timing by the database clock, so moving the host clock (R9Clk.Now) no longer ages a permit.
    /// </summary>
    private Task DbTimesAsync(Guid org, Guid permit, int issuedMinutes, int expiresMinutes) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, """
            UPDATE app.work_order_permit SET issued_at = clock_timestamp() + make_interval(mins => @i), expires_at = clock_timestamp() + make_interval(mins => @e),
                   row_version = row_version + 1 WHERE id = @p
            """, ("i", issuedMinutes), ("e", expiresMinutes), ("p", permit)), commit: true);

    // ============================================================================ AC1

    [Fact] // PEN-34-AC1: activated 2027-03-13 22:00 Chicago (04:00Z) with max 480 minutes: expiresAt is 12:00Z (eight real hours across the DST change); at 12:00Z the order's gate already reads it not current before the sweep; the sweep stamps expired_at once and writes workorders.permit.expired once
    public async Task PEN34_AC1_GivenPermitAcrossDst_WhenClockReachesExpiry_ThenExpiredOnTimeOnce()
    {
        // Run 13 FX13-1 (disclosed): the evening before the DST start of the scenario year (was 2027-03-13, the day before 2027-03-14)
        var eve = DstStartY(yearOffset: 1).AddDays(-1);
        var (x, t, _) = await SetupAsync("p34-ac1", Chi(eve.Year, eve.Month, eve.Day, 20));
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480));
        var wo = await OrderAsync(fx, x);
        Now = Chi(eve.Year, eve.Month, eve.Day, 22);
        var dst = DstStartY(yearOffset: 1);
        Assert.Equal(new DateTimeOffset(dst.Year, dst.Month, dst.Day, 4, 0, 0, TimeSpan.Zero), Now); // detector control: 22:00 CST is 04:00Z
        var dbFrom = await R7.DbNowAsync(fx); // Run 9 R6-FIX (disclosed amendment, register K745): K742 makes the activation time the database clock
        var p = await WoPermitAsync(x.AdminA, wo, t, v, "HW-0412");
        var dbTo = await R7.DbNowAsync(fx);
        var view = await PermitAsync(x.AdminA, p);
        Assert.Equal("current", R9Calc.S(view, "status"));
        // Run 9 R6-FIX (disclosed amendment, register K745): K742 (issued_at is the database clock), was expiresAt == 2027-03-14 12:00Z
        Assert.InRange(At(view["issuedAt"]), dbFrom.AddMilliseconds(-5), dbTo.AddMilliseconds(5));
        Assert.Equal(At(view["issuedAt"]).AddMinutes(480), At(view["expiresAt"]));

        // Run 9 R6-FIX (disclosed amendment, register K745): K742 moves the expiry to the database clock, so every later instant is taken from the
        // returned expiresAt (was 2027-03-14 11:59Z and 12:00Z): one minute before it is still current, at it the gate reads it not current
        // Run 9 Gate 4 K765 (disclosed): H4 (K749) decides "current" and the sweep by the DATABASE clock, so the permit's eight hours are placed
        // relative to it by set-up SQL (was: the host clock moved to one minute before and to the returned expiresAt)
        DateTimeOffset expires;
        await DbTimesAsync(x.Org, p, -479, 1);
        Assert.True((bool)R4bQa.Permits(await WoQa.ViewAsync(x.AdminA, wo)).Single(o => R9Calc.Id(o) == p)["current"]!, "still current one minute before");
        await DbTimesAsync(x.Org, p, -480, 0);
        expires = At(await PermitColumnAsync(fx, x.Org, p, "expires_at"));
        Assert.False((bool)R4bQa.Permits(await WoQa.ViewAsync(x.AdminA, wo)).Single(o => R9Calc.Id(o) == p)["current"]!, "the gate reads expiry at read time, before any sweep");
        Assert.Equal("current", await PermitColumnAsync(fx, x.Org, p, "status")); // not swept yet

        await PermitExpiryAsync(x.Org, Now);
        await PermitExpiryAsync(x.Org, Now.AddMinutes(5), times: 2);
        Assert.Equal("expired", await PermitColumnAsync(fx, x.Org, p, "status"));
        // Run 9 R6-FIX (disclosed amendment, register K745): was StartsWith("2027-03-14T12:0"): expired_at is stamped once, at the expiry sweep
        // (Run 9 Gate 4 K765: by the database clock, at or after the database-clock expiry)
        Assert.InRange(At(await PermitColumnAsync(fx, x.Org, p, "expired_at")), expires, (await R7.DbNowAsync(fx)).AddMilliseconds(5));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PermitExpired, p));
    }

    [Fact] // K533 (SAF-R9-44): a permit with no work order (subject asset) is swept like an order permit: expired once, its expiry audited once
    public async Task PEN34_K533_GivenSubjectPermit_WhenSwept_ThenExpiredOnce()
    {
        var (x, t, _) = await SetupAsync("p34-k533", ChiY(12, 10, 8));
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(60));
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        Now = ChiY(12, 10, 9);
        var p = R9Calc.Id(await R9Calc.OkAsync(await SubjectPermitAsync(x.AdminA, v, "asset", pump, "HW-K533"), "permit on the pump"));
        await DbTimesAsync(x.Org, p, -61, -1); // Run 9 Gate 4 K765 (disclosed): the 60 minutes are past by the DATABASE clock (H4, K749); was the host clock at 10:01
        await PermitExpiryAsync(x.Org, ChiY(12, 10, 10, 1), times: 2);
        Assert.Equal("expired", await PermitColumnAsync(fx, x.Org, p, "status"));
        Assert.Null(await PermitColumnAsync(fx, x.Org, p, "work_order_id"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PermitExpired, p));
    }

    // ============================================================================ AC2 (real-clock start gate)

    private sealed record Gate(WoQa.Ctx X, R3bQa.U Tec, Guid Wo, Guid Template, string Name);

    private async Task<Gate> GateAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "gus", x.O.Org.SiteId);
        var (pt, name) = await R4bQa.PermitTemplateAsync(x.Admin, "Hot work permit", true);
        var (t, _) = await R4bQa.TemplateAsync(x, "Gate " + key, [R4aQa.Step("check", "Seal seated")], [R4aQa.Safety("hazard", "Hot surface"), R4aQa.Safety("permit", name, permitTemplate: pt)]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await R4bQa.AckOkAsync(tec.Client, wo);
        return new Gate(x, tec, wo, pt, name);
    }

    private async Task AssertRefusedNamingAsync(Gate g, string what)
    {
        var body = await WoQa.RefusedAsync(await R4bQa.StartAsync(g.Tec.Client, g.Wo), HttpStatusCode.Conflict, GateBlocked, what);
        Assert.Contains(g.Name, body!.ToJsonString(), StringComparison.Ordinal);
        var again = await WoQa.RefusedAsync(await R4bQa.StartAsync(g.Tec.Client, g.Wo, gateReason: "Permit office closed"), HttpStatusCode.Conflict, GateBlocked, what + " (no override)");
        Assert.Contains(g.Name, again!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("approved", await fx.DbStatusAsync(g.X.Org, g.Wo));
    }

    [Fact] // PEN-34-AC2: hard-stop permit missing (guard, Run 3), then PENDING (a version with an unsigned required slot), then expired: each start refused 409 wo_gate_blocked naming the permit, no override; a current permit lets the start through
    public async Task PEN34_AC2_GivenHardStopPermitMissingPendingExpired_WhenStarting_ThenRefusedThenCurrentStarts()
    {
        var g = await GateAsync("r5-p34-ac2");
        await AssertRefusedNamingAsync(g, "missing permit");

        var v = await PublishedVersionAsync(g.X.Admin, g.Template, VersionBody(480, [Slot(1, "issued", "issuer")]));
        var pending = R9Calc.Id(await R9Calc.OkAsync(await AddWoPermitAsync(g.Tec.Client, g.Wo, WoPermitBody(g.Template, v, "HW-P1")), "a pending permit"));
        Assert.Equal("pending", await PermitColumnAsync(fx, g.X.Org, pending, "status"));
        Assert.Null(await PermitColumnAsync(fx, g.X.Org, pending, "issued_at")); // K532: issued_at and expires_at null while pending
        await AssertRefusedNamingAsync(g, "pending permit");

        // Run 9 Gate 4 K765 (disclosed): H1 refuses a version-less permit once the template has a published version (422
        // permit_version_required), so the expired and the current permit are entered under a published version without slots (was the
        // Run 3 version-less body)
        var open = await PublishedVersionAsync(g.X.Admin, g.Template, VersionBody(480));
        var old = await WoPermitAsync(g.Tec.Client, g.Wo, g.Template, open, "HW-0001");
        await R4bQa.ExpirePermitInDbAsync(fx, g.X.Org, old);
        await AssertRefusedNamingAsync(g, "expired permit");

        await WoPermitAsync(g.Tec.Client, g.Wo, g.Template, open, "HW-0098");
        Assert.Equal("in_progress", (string?)(await WoQa.OkAsync(await R4bQa.StartAsync(g.Tec.Client, g.Wo), "start with a current permit"))["status"]);
    }

    [Fact] // PEN-34-AC2 (fail closed, PD4): when the permit status cannot be read the start answers 409 with "Cannot confirm the permit, try again" and the order stays approved; once readable the same start succeeds
    public async Task PEN34_AC2_GivenPermitReadFailing_WhenStarting_ThenFailClosedMessage()
    {
        var g = await GateAsync("r5-p34-ac2f");
        await R4bQa.PermitAsync(g.Tec.Client, g.Wo, g.Template, "HW-0098");
        var fn = "qa_r5_permit_fail_" + Hex(8);
        await fx.SuperExecAsync($"""
            CREATE FUNCTION public.{fn}(o uuid) RETURNS boolean LANGUAGE plpgsql AS $$
            BEGIN
              IF o = '{g.X.Org}'::uuid THEN RAISE EXCEPTION 'qa: permit status unavailable'; END IF;
              RETURN true;
            END $$
            """);
        await fx.SuperExecAsync($"GRANT EXECUTE ON FUNCTION public.{fn}(uuid) TO ww_app");
        await fx.SuperExecAsync($"CREATE POLICY {fn} ON app.work_order_permit AS RESTRICTIVE FOR SELECT TO ww_app USING (public.{fn}(org_id))");
        try
        {
            var res = await R4bQa.StartAsync(g.Tec.Client, g.Wo);
            var body = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"fail closed: expected 409, got {(int)res.StatusCode}: {body}");
            Assert.Contains(GateUnavailable, body, StringComparison.Ordinal);
        }
        finally
        {
            await fx.SuperExecAsync($"DROP POLICY IF EXISTS {fn} ON app.work_order_permit");
            await fx.SuperExecAsync($"DROP FUNCTION IF EXISTS public.{fn}(uuid)");
        }

        Assert.Equal("approved", await fx.DbStatusAsync(g.X.Org, g.Wo));
        Assert.Equal("in_progress", (string?)(await WoQa.OkAsync(await R4bQa.StartAsync(g.Tec.Client, g.Wo), "start once readable"))["status"]);
    }

    // ============================================================================ AC3

    [Fact] // PEN-34-AC3: P-77 issued under the first published version keeps its version (number, max duration, slots) after a newer version with a shorter maximum is published on 2026-12-09; P-78 takes the newer one; a PUT of a published version is refused 409 permit_template_version_frozen and nothing changes (a draft stays editable: control)
    public async Task PEN34_AC3_GivenNewerVersionPublished_WhenReadAndIssued_ThenOldPermitKeepsItsVersionAndPublishedFrozen()
    {
        var (x, t, _) = await SetupAsync("p34-ac3", ChiY(12, 8, 8));
        var v2 = await PublishedVersionAsync(x.AdminA, t, VersionBody(480));
        var wo = await OrderAsync(fx, x);
        Now = ChiY(12, 8, 9);
        var p77 = await WoPermitAsync(x.AdminA, wo, t, v2, "P-77");
        Now = ChiY(12, 9, 8);
        var v3 = await PublishedVersionAsync(x.AdminA, t, VersionBody(240));
        Now = ChiY(12, 9, 9);
        var p78 = await WoPermitAsync(x.AdminA, wo, t, v3, "P-78");

        var a = await PermitAsync(x.AdminA, p77);
        var b = await PermitAsync(x.AdminA, p78);
        Assert.Equal(v2, R9Calc.G(a, "permitTemplateVersionId"));
        Assert.Equal(v3, R9Calc.G(b, "permitTemplateVersionId"));
        Assert.Equal((int)a["versionNo"]! + 1, (int)b["versionNo"]!);
        Assert.Equal(480, (int)a["maxDurationMinutes"]!);
        Assert.Equal(240, (int)b["maxDurationMinutes"]!);
        Assert.Equal(At(a["issuedAt"]).AddMinutes(480), At(a["expiresAt"])); // P-77 was not rewritten by the newer version

        var seen = await VersionAsync(x.AdminA, v2);
        var body = VersionBody(120);
        body["rowVersion"] = (int)seen["rowVersion"]!;
        await R9Calc.RefusedAsync(await x.AdminA.PutAsync($"{PermitVersions}/{v2}", body), 409, VersionFrozen, null, "edit a published version");
        Assert.Equal(480, (int)(await VersionAsync(x.AdminA, v2))["maxDurationMinutes"]!);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, VersionPublished, v3));

        var draft = R9Calc.Id(await R9Calc.OkAsync(await DraftVersionAsync(x.AdminA, t, VersionBody(300)), "a draft"));
        var d = VersionBody(200);
        d["rowVersion"] = (int)(await VersionAsync(x.AdminA, draft))["rowVersion"]!;
        Assert.Equal(200, (int)(await R9Calc.OkAsync(await x.AdminA.PutAsync($"{PermitVersions}/{draft}", d), "edit the draft"))["maxDurationMinutes"]!);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, VersionDrafted, draft));
    }

    [Fact] // PEN-34-AC3 (database floor): an owner-context UPDATE of a published version's content is refused by the freeze trigger (WW001); published -> retired is allowed
    public async Task PEN34_AC3_GivenPublishedVersionRow_WhenContentUpdated_ThenWW001()
    {
        var (x, t, _) = await SetupAsync("p34-ac3db", ChiY(12, 8, 8));
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480));
        await using (var super = await fx.OpenAsync(DbRole.Super))
        await using (var tx = await super.BeginTransactionAsync())
        {
            var ex = await R9Calc.TryAsync(super, "UPDATE app.permit_template_version SET max_duration_minutes = 60, row_version = row_version + 1 WHERE id = @v", ("v", v));
            Assert.True(ex?.SqlState == "WW001", $"published content is frozen: {ex?.SqlState} {ex?.MessageText}");
            Assert.Null(await R9Calc.TryAsync(super, "UPDATE app.permit_template_version SET state = 'retired', row_version = row_version + 1 WHERE id = @v", ("v", v)));
            await tx.RollbackAsync();
        }
    }

    // ============================================================================ AC4

    private Task<long> ClaimsToAsync(Guid org, Guid permit, string threshold, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.reminder_log WHERE item_type = 'work_order_permit' AND item_id = @p AND threshold = @t AND recipient_user_id = @u",
            ("p", permit), ("t", threshold), ("u", user));

    [Fact] // PEN-34-AC4: leads [240, 60], expiry 2026-12-10 18:00 Chicago: the job at 14:00, at 14:01 and two workers at once claim the 240 lead once (one notice, one reminder_sent); at 17:00 the 60 lead once more; no claim duplicated
    public async Task PEN34_AC4_GivenTwoLeadTimes_WhenJobRunsRepeatedlyAndConcurrently_ThenOnceEach()
    {
        var (x, t, _) = await SetupAsync("p34-ac4", ChiY(12, 10, 8));
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480, leads: [240, 60]));
        var wo = await OrderAsync(fx, x);
        Now = ChiY(12, 10, 10);
        var dbFrom = await R7.DbNowAsync(fx); // Run 9 R6-FIX (disclosed amendment, register K745): K742 makes the activation time the database clock
        var p = await WoPermitAsync(x.AdminA, wo, t, v, "HW-AC4");
        var dbTo = await R7.DbNowAsync(fx);
        // Run 9 R6-FIX (disclosed amendment, register K745): K742 (issued_at is the database clock), was expiresAt == 2026-12-10 18:00 Chicago
        var issued = await PermitAsync(x.AdminA, p);
        Assert.InRange(At(issued["issuedAt"]), dbFrom.AddMilliseconds(-5), dbTo.AddMilliseconds(5));
        Assert.Equal(At(issued["issuedAt"]).AddMinutes(480), At(issued["expiresAt"]));

        // Run 9 R6-FIX (disclosed amendment, register K745): K742 moves the expiry to the database clock, so the sweep instants are relative to the
        // returned expiresAt (was 13:59, 14:00, 14:01 and 17:00 Chicago for an expiry at 18:00): 241, 240, 239 and 60 minutes before it
        // Run 9 Gate 4 K765 (disclosed): H4 (K749) makes the leads due by the DATABASE clock, so the expiry is placed relative to it by set-up
        // SQL (was: the host clock at 241, 240 and 239 minutes before the returned expiresAt): 241 minutes ahead (no lead due), then 61 (inside
        // the 240 lead only), then 59 (the 60 lead); 61 and 59 are two minutes apart so the claims' site-local due date stays the same
        await DbTimesAsync(x.Org, p, -239, 241);
        await PermitReminderAsync(x.Org, Now);
        Assert.Empty(await ClaimsAsync(fx, x.Org, "work_order_permit", p)); // not yet inside the 240 lead
        // Run 13 Gate 4 (F1292, orchestrator ruling; disclosed existing-test change): the two placements inside the 240 lead (was 61 minutes) and
        // inside the 60 lead (was 59 minutes) are chosen from the database's seconds to the site midnight so both expiries fall on one site date
        // (the claim key's due_local_date): a run near site midnight no longer claims the 240 lead twice. The assertions are unchanged.
        var e = await F1292Placement.ChooseAsync(fx, x.Org, p, s =>
            F1292Placement.OneSiteDate(s, 3660, 3540) ? [3660, 3540]
            : s >= 3632 && F1292Placement.OneSiteDate(s, (int)s - 16, 3000) ? [(int)s - 16, 3000]
            : s <= 3559 && F1292Placement.OneSiteDate(s, 3660, (int)s + 26) ? [3660, (int)s + 26]
            : null);
        await F1292Placement.PlaceAsync(fx, x.Org, p, e[0] - 480 * 60, e[0]);
        await PermitReminderAsync(x.Org, Now);
        await PermitReminderAsync(x.Org, Now, times: 2);
        Assert.Equal(1L, await ClaimsToAsync(x.Org, p, "240", x.AdminAId));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, ReminderNotice, x.AdminAId));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, ReminderSent, p));

        await F1292Placement.PlaceAsync(fx, x.Org, p, e[1] - 480 * 60, e[1]); // Run 13 Gate 4 (F1292): inside the 60 lead, on the same site date (was -421, 59 minutes)
        await PermitReminderAsync(x.Org, Now, times: 2); // Run 9 R6-FIX (disclosed amendment, register K745): was 17:00 Chicago
        Assert.Equal(1L, await ClaimsToAsync(x.Org, p, "60", x.AdminAId));
        Assert.Equal(1L, await ClaimsToAsync(x.Org, p, "240", x.AdminAId));
        Assert.Equal(2L, await NoticesAsync(fx, x.Org, ReminderNotice, x.AdminAId));
        Assert.Equal(2L, await AuditNamingAsync(fx, x.Org, ReminderSent, p));
    }

    // ============================================================================ AC5

    [Fact] // PEN-34-AC5: slots 1 issuer, 2 safety supervisor: slot 2 first is refused 409 permit_slot_order naming Slot 1; after slot 1 two supervisors sign slot 2 at once: one succeeds, the other 409 permit_slot_already_signed; the permit activates once (issuedAt = the activating instant); each success wrote slot_signed and an R3 signature row
    public async Task PEN34_AC5_GivenTwoSlots_WhenOutOfOrderThenConcurrent_ThenOrderedOneWinnerActivatesOnce()
    {
        var (x, t, _) = await SetupAsync("p34-ac5", ChiY(12, 10, 7));
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480, [Slot(1, "issued", "issuer"), Slot(2, "approved", "safety_supervisor")]));
        var wo = await OrderAsync(fx, x);
        var iris = await PermitSignerAsync(fx, x, "Iris");
        var sam = await PermitSignerAsync(fx, x, "Sam");
        var sue = await PermitSignerAsync(fx, x, "Sue");
        Now = ChiY(12, 10, 8);
        var p = await WoPermitAsync(x.AdminA, wo, t, v, "HW-AC5");
        Assert.Equal("pending", R9Calc.S(await PermitAsync(x.AdminA, p), "status"));

        var early = await R9Calc.RefusedAsync(await SignSlotAsync(fx, sam, p, 2), 409, SlotOrder, null, "slot 2 before slot 1");
        Assert.Contains("Slot 1", early, StringComparison.Ordinal);
        Assert.Equal(0L, await PermitSignaturesAsync(fx, x.Org, p));

        Now = ChiY(12, 10, 8, 5);
        await R9Calc.OkAsync(await SignSlotAsync(fx, iris, p, 1), "issuer signs slot 1");
        Assert.Equal("pending", R9Calc.S(await PermitAsync(x.AdminA, p), "status"));
        Now = ChiY(12, 10, 8, 10);
        var dbFrom = await R7.DbNowAsync(fx); // Run 9 R6-FIX (disclosed amendment, register K745): K742 makes the activation time the database clock
        var both = await Task.WhenAll(SignSlotAsync(fx, sam, p, 2), SignSlotAsync(fx, sue, p, 2));
        var dbTo = await R7.DbNowAsync(fx);
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        var loser = both.Single(r => !r.IsSuccessStatusCode);
        // Run 9 Gate 4 K769 (disclosed): rowVersion now required on permit slot signing (review R1-2); the loser read the permit before the
        // winner's activation changed it, so it may be refused as a stale read (record_version_changed) instead of slot_already_signed: 409 either way
        var loserBody = await loser.Content.ReadAsStringAsync();
        Assert.True(loser.StatusCode == System.Net.HttpStatusCode.Conflict
                    && (loserBody.Contains(SlotAlreadySigned, StringComparison.Ordinal) || loserBody.Contains("record_version_changed", StringComparison.Ordinal)),
            $"the second supervisor: expected 409 {SlotAlreadySigned} or record_version_changed, got {(int)loser.StatusCode} {loserBody}");

        var view = await PermitAsync(x.AdminA, p);
        Assert.Equal("current", R9Calc.S(view, "status"));
        // Run 9 R6-FIX (disclosed amendment, register K745): K742 (issued_at is the database clock of the activating request), was issuedAt == Now
        Assert.InRange(At(view["issuedAt"]), dbFrom.AddMilliseconds(-5), dbTo.AddMilliseconds(5));
        Assert.Equal(At(view["issuedAt"]).AddMinutes(480), At(view["expiresAt"]));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Activated, p));
        Assert.Equal(2L, await AuditNamingAsync(fx, x.Org, SlotSigned, p));
        Assert.Equal(2L, await PermitSignaturesAsync(fx, x.Org, p));
    }

    [Fact] // PEN-34-AC5 (D11 separation): the issuer of slot 1 cannot also sign slot 2 (4xx, nothing stored); the permit stays pending
    public async Task PEN34_AC5_GivenSameSignerOnBothSlots_WhenSigningSlot2_ThenRefused()
    {
        var (x, t, _) = await SetupAsync("p34-ac5sod", ChiY(12, 10, 7));
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480, [Slot(1, "issued", "issuer"), Slot(2, "approved", "safety_supervisor")]));
        var wo = await OrderAsync(fx, x);
        var iris = await PermitSignerAsync(fx, x, "Iris");
        Now = ChiY(12, 10, 8);
        var p = await WoPermitAsync(x.AdminA, wo, t, v, "HW-SOD");
        await R9Calc.OkAsync(await SignSlotAsync(fx, iris, p, 1), "slot 1");
        Now = ChiY(12, 10, 8, 5);
        var res = await SignSlotAsync(fx, iris, p, 2);
        Assert.True((int)res.StatusCode is >= 400 and < 500, $"one person signs both slots: expected 4xx, got {(int)res.StatusCode}: {await TextAsync(res)}");
        Assert.Equal(1L, await PermitSignaturesAsync(fx, x.Org, p));
        Assert.Equal("pending", R9Calc.S(await PermitAsync(x.AdminA, p), "status"));
    }

    // ============================================================================ AC6

    [Fact] // PEN-34-AC6: a permit on asset PUMP-12 (no work order) with min wait 60 and early_close block activated 09:00: cancel at 09:30 refused 409 permit_minimum_wait_not_reached naming 10:00; at 10:05 it cancels
    public async Task PEN34_AC6_GivenSubjectPermitWithMinimumWaitBlock_WhenCancelledEarlyThenLater_ThenRefusedThenCancelled()
    {
        var (x, t, _) = await SetupAsync("p34-ac6", ChiY(12, 10, 8));
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480, minWait: 60, earlyClose: "block"));
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        Now = ChiY(12, 10, 9);
        var created = await R9Calc.OkAsync(await SubjectPermitAsync(x.AdminA, v, "asset", pump, "HW-AC6"), "permit on PUMP-12");
        var p = R9Calc.Id(created);
        var view = await PermitAsync(x.AdminA, p);
        Assert.Equal("asset", R9Calc.S(view, "subjectKind"));
        Assert.Equal(pump, R9Calc.G(view, "subjectId"));
        Assert.Null(R9Calc.G(view, "workOrderId"));
        Assert.Equal("current", R9Calc.S(view, "status"));

        // Run 9 R6-FIX (disclosed amendment, register K745): K742 makes issued_at the database clock, so the cancels are placed relative to the
        // returned issuedAt (was 09:30 and 10:05 for an activation at 09:00): 30 minutes after (inside the 60-minute wait) and 65 minutes after
        var issued = At(view["issuedAt"]);
        var earliest = TimeZoneInfo.ConvertTime(issued.AddMinutes(60), Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ResolveZone(Chicago))
            .ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture); // was the literal "10:00"
        Now = issued.AddMinutes(30);
        var body = await R9Calc.RefusedAsync(await CancelAsync(x.AdminA, p, "Job finished early"), 409, MinWait, null, "cancel 30 minutes after issue");
        Assert.Contains(earliest, body, StringComparison.Ordinal);
        Assert.Equal("current", await PermitColumnAsync(fx, x.Org, p, "status"));
        Now = issued.AddMinutes(65);
        await DbTimesAsync(x.Org, p, -65, 415); // Run 9 Gate 4 K765 (disclosed): the minimum wait is judged by the DATABASE clock (H4, K749): issued 65 minutes before it
        await R9Calc.OkAsync(await CancelAsync(x.AdminA, p, "Job finished"), "cancel at 10:05");
        Assert.Equal("cancelled", await PermitColumnAsync(fx, x.Org, p, "status"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PermitCancelled, p));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, CancelledEarly, p));
    }

    [Fact] // PEN-34-AC6: with early_close reason the 09:30 cancel needs a reason (a blank one is refused, nothing changes) and with one it cancels and writes workorders.permit.cancelled_early
    public async Task PEN34_AC6_GivenEarlyCloseReason_WhenCancelledEarly_ThenReasonRequiredAndCancelledEarlyAudited()
    {
        var (x, t, _) = await SetupAsync("p34-ac6r", ChiY(12, 10, 8));
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480, minWait: 60, earlyClose: "reason"));
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        Now = ChiY(12, 10, 9);
        var p = R9Calc.Id(await R9Calc.OkAsync(await SubjectPermitAsync(x.AdminA, v, "asset", pump, "HW-AC6R"), "permit"));
        // Run 9 R6-FIX (disclosed amendment, register K745): K742 makes issued_at the database clock; the early cancel is 30 minutes after the
        // returned issuedAt (inside the 60-minute wait), was 09:30 for an activation at 09:00
        Now = At((await PermitAsync(x.AdminA, p))["issuedAt"]).AddMinutes(30);
        var blank = await CancelAsync(x.AdminA, p, "  ");
        Assert.True((int)blank.StatusCode is >= 400 and < 500, $"a blank reason before the wait ends: expected 4xx, got {(int)blank.StatusCode}");
        Assert.Equal("current", await PermitColumnAsync(fx, x.Org, p, "status"));
        await R9Calc.OkAsync(await CancelAsync(x.AdminA, p, "Wind picked up, hot work stopped"), "early cancel with a reason");
        Assert.Equal("cancelled", await PermitColumnAsync(fx, x.Org, p, "status"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CancelledEarly, p));
    }

    // ============================================================================ AC7

    public static TheoryData<ActorKind, string> NonPersons() => new()
    {
        { ActorKind.Ai, "qa_ai" }, { ActorKind.Rule, "automation" }, { ActorKind.SystemJob, "import_batch" }, { ActorKind.ServiceAccount, "qa_service" },
    };

    [Theory] // PEN-34-AC7 (RS): an AI, an automation rule, an import and a service actor setting legallyRequired through the template service are refused 403 protected_attribute_person_only; nothing changes
    [MemberData(nameof(NonPersons))]
    public async Task PEN34_AC7_GivenNonPersonActor_WhenChangingHardStop_ThenRefusedNothingChanges(ActorKind kind, string source)
    {
        var (x, t, name) = await SetupAsync("p34-ac7-" + kind.ToString().ToLowerInvariant(), ChiY(12, 10, 8));
        var rv = (int)(await R9Calc.OkAsync(await x.AdminA.GetAsync($"{PermitTemplates}/{t}"), "GET template"))["rowVersion"]!;
        var ex = await R4P.AsActorAsync(x.Org, kind, source, "WorkOrderTemplateService", "UpdatePermitAsync", t,
            new { id = t, name, legallyRequired = false, validityHours = 8, requiresNumber = true, active = true, rowVersion = rv });
        Assert.True(ex is CodedException { Status: 403 } c && c.Code == ProtectedPersonOnly, $"{kind}: expected 403 {ProtectedPersonOnly}, got {ex?.GetType().Name} {ex?.Message}");
        Assert.True(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<bool>(c, "SELECT legally_required FROM app.permit_template WHERE id = @t", ("t", t))));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, HardStopChanged, t));
    }

    [Fact] // PEN-34-AC7: an administrator person changes legallyRequired true -> false: 200, checklists.permittemplate.hard_stop_changed records old true and new false
    public async Task PEN34_AC7_GivenAdministratorPerson_WhenChangingHardStop_ThenAuditedOldAndNew()
    {
        var (x, t, name) = await SetupAsync("p34-ac7p", ChiY(12, 10, 8));
        // Run 13 R5 FX13-4 CSE-21 (ruling RS-20; disclosed existing-test change): the LegallyRequired flag is changed by a second person, never the
        // template's last editor (administrator A made it); administrator B clears it, every assertion unchanged
        var rv = (int)(await R9Calc.OkAsync(await x.AdminB.GetAsync($"{PermitTemplates}/{t}"), "GET template"))["rowVersion"]!;
        await R9Calc.OkAsync(await x.AdminB.PutAsync($"{PermitTemplates}/{t}", new { id = t, name, legallyRequired = false, validityHours = 8, requiresNumber = true, active = true, rowVersion = rv }),
            "administrator clears the hard stop");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, HardStopChanged, t));
        var text = await AuditTextAsync(fx, x.Org, HardStopChanged, t);
        Assert.Contains("true", text, StringComparison.Ordinal);
        Assert.Contains("false", text, StringComparison.Ordinal);
    }

    // ============================================================================ AC9 and links

    [Fact] // PEN-34-AC9: staleness rule 30 minutes, status read at 09:00 Chicago: asOf 09:00 (15:00Z), verifiedUntil 09:30, stalenessMinutes 30; at 09:31 the read is past verifiedUntil; the hard-stop permit item carries hardStop true (default 60 without the rule: control)
    public async Task PEN34_AC9_GivenStalenessRule_WhenStatusRead_ThenVerifiedUntilAsOfPlusLimit()
    {
        var (x, t, _) = await SetupAsync("p34-ac9", ChiY(12, 10, 8));
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480));
        var wo = await OrderAsync(fx, x);
        Now = ChiY(12, 10, 8, 30);
        var p = await WoPermitAsync(x.AdminA, wo, t, v, "HW-AC9");
        // Run 9 R6-FIX (disclosed amendment, register K745): K742 makes issued_at the database clock; the status is read 30 minutes after the
        // returned issuedAt (was 09:00 for an activation at 08:30) so the permit is current at the read; asOf and verifiedUntil follow that read
        var readAt = At((await PermitAsync(x.AdminA, p))["issuedAt"]).AddMinutes(30);
        Now = readAt;
        var dflt = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{PermitStatus}?workOrderId={wo}"), "status with the default limit");
        Assert.Equal(60, (int)dflt["stalenessMinutes"]!);
        await RuleNumberAsync(fx, x, "platform.offline_status", "permit_status_staleness_minutes", 30, "minutes");
        var dbFrom = await R7.DbNowAsync(fx);
        var s = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{PermitStatus}?workOrderId={wo}"), "status");
        var dbTo = await R7.DbNowAsync(fx);
        // Run 9 Gate 4 K765 (disclosed): H4 (K749) makes asOf the DATABASE clock of the read (was readAt, the host clock); verifiedUntil follows it
        readAt = At(s["asOf"]);
        Assert.InRange(readAt, dbFrom.AddMilliseconds(-5), dbTo.AddMilliseconds(5)); // Run 9 R6-FIX (K745): was Chi(2026, 12, 10, 9)
        Assert.Equal(readAt.AddMinutes(30), At(s["verifiedUntil"])); // Run 9 R6-FIX (K745): was Chi(2026, 12, 10, 9, 30)
        Assert.Equal(30, (int)s["stalenessMinutes"]!);
        var item = R9Calc.Items(s).Single(i => R9Calc.G(i, "permitId") == p);
        Assert.True((bool)item["hardStop"]!);
        Assert.Equal("current", R9Calc.S(item, "status"));
        Assert.True(readAt.AddMinutes(31) > At(s["verifiedUntil"]), "31 minutes after the read is past the verified-until instant: the client shows status unverified (client half deferred, D26)");
    }

    [Fact] // PEN-34 links: a permit on the pump linked to work order WO counts for that order's gate view (read through the open link); ending the link removes it; linked and link_ended audited
    public async Task PEN34_Links_GivenPermitLinkedToOrder_WhenEnded_ThenOrderViewFollowsLink()
    {
        var (x, t, _) = await SetupAsync("p34-link", ChiY(12, 10, 8));
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480));
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        var wo = await OrderAsync(fx, x);
        Now = ChiY(12, 10, 9);
        var p = R9Calc.Id(await R9Calc.OkAsync(await SubjectPermitAsync(x.AdminA, v, "asset", pump, "HW-LINK"), "permit"));
        var link = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{Permits}/{p}/links", new { targetKind = "work_order", targetId = wo, linkKind = "covers" }), "link"));
        Assert.Contains(R4bQa.Permits(await WoQa.ViewAsync(x.AdminA, wo)), o => R9Calc.Id(o) == p);
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, Linked, p));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{Permits}/{p}/links/{link}/end", new { }), "end the link");
        Assert.DoesNotContain(R4bQa.Permits(await WoQa.ViewAsync(x.AdminA, wo)), o => R9Calc.Id(o) == p);
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, LinkEnded, p));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.permit_link WHERE id = @l AND ended_at IS NOT NULL", ("l", link))); // ended, not deleted
    }

    [Fact] // PEN-34 negatives (floor): POST /permits without a version or with an unknown subject kind is 422 and stores nothing; unauthenticated is 401
    public async Task PEN34_Negative_GivenBadSubjectPermit_WhenPosted_Then422Or401()
    {
        var (x, t, _) = await SetupAsync("p34-neg", ChiY(12, 10, 8));
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480));
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_permit");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await R9Calc.OpPostAsync(x.AdminA, Permits, new { permitNumber = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SubjectPermitAsync(x.AdminA, v, "vehicle_fleet", Guid.CreateVersion7(), "X2")).StatusCode);
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_permit"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(Host(fx)).GetAsync($"{PermitStatus}?workOrderId={Guid.CreateVersion7()}")).StatusCode);
    }
}
