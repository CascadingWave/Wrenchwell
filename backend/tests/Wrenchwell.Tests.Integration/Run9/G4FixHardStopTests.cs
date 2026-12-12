using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 Gate 4 fix loop (QA, red first): the permit and clock hard-stop findings H1 to H8, L1 and L2 of gate4_cse_findings.md (H8 = K762 and
/// L2 = K763 by Orchestrator ruling). Synthetic data, deterministic. The DATABASE clock cannot be moved, so the host clock (IClock, R9Clk.Now) is
/// PINNED away from it: these worlds run the host in March 2027, months AHEAD of the database clock (the 2026 real date), and stored permit
/// instants are set relative to clock_timestamp() by set-up SQL. (Pinning the host BEHIND the database clock was tried first and refused every
/// request 403: the sessions and rights created at the database clock are not yet in force at an earlier host instant; host-ahead proves the
/// same rule from the other side: a permit the database clock says is current must read current although the host clock says it expired.)
/// Contracts (each lives here once; a difference is raised at Gate 4, never silently changed):
/// F1 (H1). POST /work-orders/{id}/permits WITHOUT permitTemplateVersionId on a template that has a published version answers 422
///     permit_version_required (validation problem naming permitTemplateVersionId accepted) and stores nothing. On a template without a
///     published version (the Run 3 route) the client issuedAt/expiresAt are ignored: issued_at is the database clock of the request and
///     expires_at = issued_at + the template's validity hours (never later). The web screen (wo-safety.ts) sends the versioned body (frontend half,
///     not tested here).
/// F2 (H2). A PENDING permit of a pack template blocks the pack switch-off like a current one (409 pack_switch_blocked, counts.open_permit);
///     activation of a pending permit by its last required slot calls the pack guard: with the pack off at the permit's site the signing answers
///     409 pack_not_active, nothing is stored and the permit stays pending.
/// F3 (H3). A permit slot whose signerRole is one of the signer roles (completer, verifier, inspector, approver, acknowledger) is signed only by a
///     person who may hold it (approver = work_orders.approve at the site, verifier = work_orders.verify, inspector = work_orders.execute):
///     otherwise 403 signature_role_not_held (fork K764: the step route's status for the same code; the finding asked 409), no
///     app.record_signature row. A free-text role outside that list (the R5 tests' "issuer") stays a label. The qualification requirements of the
///     permit's template (subjectKind permit_template, checkAt signing) are checked through IQualificationGate.CheckSigningAsync: a block row
///     the signer does not meet answers 409 qualification_required and nothing is stored.
/// F4 (H4 = K749). Every permit timing decision reads ONE database-clock instant per request (DbClock) as now: IsCurrent (detail current, status
///     items and status, safety panel current, start gate), the minimum wait of a cancel, PermitExpiryJobs (selection and expired_at) and
///     PermitReminderJobs (due leads). The host clock never decides.
/// F5 (H5). The start gate is evaluated at the start's occurredAt: a permit counts when issued_at &lt;= occurredAt &lt; expires_at, so a start
///     back-dated before the permit was issued answers 409 wo_gate_blocked.
/// F6 (H6). A permit LINKED to an order satisfies the gate only when it is at the order's site and its subject (when it has one) is one of the
///     order's assets or the order's location; otherwise 409 wo_gate_blocked.
/// F7 (H7). The gate reads the counted permit rows FOR SHARE: a start racing a cancel that holds the permit row waits for it and decides on the
///     committed (cancelled) row: 409 wo_gate_blocked, the order stays approved.
/// F8 (H8 = K762). PUT /work-orders/{id}/safety-items that removes a legally required permit item, or sets required false on it, answers 409
///     permit_item_legally_required and nothing changes (the item stays live and required).
/// F9 (L1). GET /permits/status verifiedUntil is never later than the earliest expiresAt of a current item.
/// F10 (L2 = K763). An approved version change that lengthens the due date does NOT return a breached deadline clock to running: deadline_status
///     stays breached and breached_at is kept.
/// </summary>
public sealed class G4FixHardStopTests(TestDatabase fx)
{
    private const string GateBlocked = "wo_gate_blocked";

    // ------------------------------------------------------------------------------------------- helpers

    private Task<DateTimeOffset> DbNowAsync() => R7.DbNowAsync(fx);

    private static void InWindow(DateTimeOffset at, DateTimeOffset from, DateTimeOffset to, string what) =>
        Assert.True(at >= from.AddMilliseconds(-5) && at <= to.AddMilliseconds(5), $"{what}: {at:O} is the database clock (window {from:O} .. {to:O}), not the host clock {Now:O}");

    /// <summary>Set-up SQL (never asserted): the permit's issue and expiry relative to the DATABASE clock (minutes; negative = in the past).</summary>
    private Task SetTimesAsync(Guid org, Guid permit, int issuedMinutes, int expiresMinutes) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, """
            UPDATE app.work_order_permit SET issued_at = clock_timestamp() + make_interval(mins => @i), expires_at = clock_timestamp() + make_interval(mins => @e),
                   row_version = row_version + 1 WHERE id = @p
            """, ("i", issuedMinutes), ("e", expiresMinutes), ("p", permit)), commit: true);

    /// <summary>Set-up SQL (never asserted): the permit's issue and expiry as given instants.</summary>
    private Task SetInstantsAsync(Guid org, Guid permit, DateTimeOffset issued, DateTimeOffset expires) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, "UPDATE app.work_order_permit SET issued_at = @i, expires_at = @e, row_version = row_version + 1 WHERE id = @p",
            ("i", issued.UtcDateTime), ("e", expires.UtcDateTime), ("p", permit)), commit: true);

    /// <summary>Set-up SQL: current by BOTH clocks (issued an hour before the database clock, expiring eight hours after the host clock).</summary>
    private Task CurrentByBothAsync(Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, "UPDATE app.work_order_permit SET issued_at = clock_timestamp() - interval '1 hour', expires_at = @e, row_version = row_version + 1 WHERE id = @p",
            ("e", Now.AddHours(8).UtcDateTime), ("p", permit)), commit: true);

    private async Task<DateTimeOffset?> ColumnAtAsync(Guid org, Guid permit, string column)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c,
            $"SELECT to_char({column} AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') FROM app.work_order_permit WHERE id = @p", ("p", permit)));
        return string.IsNullOrEmpty(text) ? null : R5.At(JsonValue.Create(text));
    }

    private sealed record GateWorld(R9Calc.Ctx X, Guid Wo, Guid Template, string Name, Guid Version, R6Q.AssetRef Asset);

    /// <summary>
    /// A test_pack organization with the host clock at 2027-03-10 15:00Z (ahead of the database clock); a hard-stop permit template with a published
    /// version (no slots, optional minimum wait and reminder leads); an Approved order on a South asset whose safety panel requires the permit,
    /// acknowledged by administrator A.
    /// </summary>
    private async Task<GateWorld> GateWorldAsync(string key, int maxMinutes = 60, int? minWait = null, string? earlyClose = null, int[]? leads = null)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = Utc(2027, 3, 10, 15);
        var (t, name) = await R5.TemplateAsync(x.AdminA, "Hot work", hardStop: true);
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(maxMinutes, minWait: minWait, earlyClose: earlyClose, leads: leads));
        var asset = await R6Q.AssetAsync(fx, x, x.South, "Transfer pump 2", "TP2");
        var wo = await R6Q.OrderOnAsync(fx, x, [asset]);
        await WoQa.OkAsync(await R4bQa.PutSafetyItemsAsync(x.AdminA, wo, [R4aQa.Safety("permit", name, permitTemplate: t)]), "the permit on the safety panel");
        await WoQa.StepAsync(x.AdminA, wo, "approve");
        await R4bQa.AckOkAsync(x.AdminA, wo);
        return new GateWorld(x, wo, t, name, v, asset);
    }

    private async Task AssertGateRefusedAsync(GateWorld g, string what, HttpResponseMessage? res = null)
    {
        var body = await WoQa.RefusedAsync(res ?? await R4bQa.StartAsync(g.X.AdminA, g.Wo), HttpStatusCode.Conflict, GateBlocked, what);
        Assert.Contains(g.Name, body!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("approved", await fx.DbStatusAsync(g.X.Org, g.Wo));
    }

    private static async Task<HttpResponseMessage> StartAtAsync(ApiClient c, Guid wo, DateTimeOffset occurredAt) =>
        await WoQa.MoveAsync(c, wo, new
        {
            transition = "start", rowVersion = await R3bQa.RvAsync(c, wo), reasonId = (Guid?)null, reasonText = (string?)null, occurredAt = (DateTimeOffset?)occurredAt,
            lateReason = (string?)"Entered after the shift from the paper log (QA)", scheduledStart = (DateTimeOffset?)null, gateReason = (string?)null,
        });

    // ============================================================================ H1

    [Fact] // H1 (F1): a version-less permit on a template WITH a published version is refused 422 permit_version_required; a back-dated one-year permit is not stored and the start stays blocked
    public async Task H1_GivenPublishedVersion_WhenVersionlessPermitBackdated_Then422AndGateStillBlocks()
    {
        var g = await GateWorldAsync("g4-h1a");
        var res = await R4bQa.AddPermitAsync(g.X.AdminA, g.Wo, R4bQa.PermitBody(g.Template, "HW-H1A", issuedAt: Now.AddDays(-365), expiresAt: Now.AddDays(365)));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 422, $"a version-less permit where a published version exists: expected 422, got {(int)res.StatusCode}: {text}");
        Assert.True(text.Contains("permit_version_required", StringComparison.Ordinal) || text.Contains("permitTemplateVersionId", StringComparison.Ordinal), text);
        Assert.Equal(0L, await fx.CountAsync(g.X.Org, "SELECT count(*) FROM app.work_order_permit WHERE work_order_id = @w", ("w", g.Wo)));
        await AssertGateRefusedAsync(g, "no permit was stored");
    }

    [Fact] // H1 (F1): on a template without a published version the client times are ignored: issued_at is the database clock and expires_at = issued_at + 8 validity hours (a one-year expiry is not stored)
    public async Task H1_GivenNoPublishedVersion_WhenVersionlessPermitWithClientTimes_ThenDatabaseClockAndCappedExpiry()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-h1b");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Confined space"); // R4aQa.NewPermitTemplate: validityHours 8
        var wo = await OrderAsync(fx, x);
        var from = await DbNowAsync();
        var created = await R3.CreatedJsonAsync(await R4bQa.AddPermitAsync(x.AdminA, wo, R4bQa.PermitBody(t, "CS-H1B", issuedAt: Now.AddDays(-365), expiresAt: Now.AddDays(365))));
        var to = await DbNowAsync();
        var p = WoQa.Id(created);
        var issued = (await ColumnAtAsync(x.Org, p, "issued_at"))!.Value;
        InWindow(issued, from, to, "issued_at of a version-less permit");
        Assert.Equal(issued.AddHours(8), (await ColumnAtAsync(x.Org, p, "expires_at"))!.Value);
    }

    // ============================================================================ H2

    /// <summary>A permit template of test_pack (pack_id stamped as the superuser, the R7 pattern) with a published version whose slot 1 is required.</summary>
    private async Task<(Guid Template, Guid Version)> PackSlottedTemplateAsync(R9Calc.Ctx x)
    {
        var (template, _) = await R5.TemplateAsync(x.AdminA, "Hot work (pack, slotted)");
        var version = await R5.PublishedVersionAsync(x.AdminA, template, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer")]));
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE app.permit_template SET pack_id = (SELECT id FROM platform.pack WHERE code = @c), row_version = row_version + 1 WHERE id = @t",
            ("c", R2Pack.PackCode), ("t", template)));
        return (template, version);
    }

    [Fact] // H2 (F2): a PENDING permit of a pack template blocks the switch-off (409 pack_switch_blocked, open_permit 1) and the switch rows do not change
    public async Task H2_GivenPendingPackPermit_WhenPackSwitchedOff_ThenBlocked()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-h2a");
        Now = Utc(2027, 3, 10, 15);
        var (_, v) = await PackSlottedTemplateAsync(x);
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        var p = R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(x.AdminA, v, "asset", pump, "HW-H2A"), "pending pack permit"));
        Assert.Equal("pending", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
        var pack = await R7.PackIdAsync(fx, R2Pack.PackCode);
        var before = await R7.SwitchRowsAsync(fx, x.Org, pack);
        var body = await R9Calc.RefusedAsync(await R7.SwitchAsync(x.AdminA, pack, "off"), 409, R7.Blocked, null, "switch-off with a pending permit");
        Assert.Equal(1L, R7.Count(JsonNode.Parse(body), "open_permit"));
        Assert.Equal(before, await R7.SwitchRowsAsync(fx, x.Org, pack));
    }

    [Fact] // H2 (F2): the last required slot does not activate a pack permit while the pack is off at its site: 409 pack_not_active, no signature, still pending
    public async Task H2_GivenPackOff_WhenLastSlotSigned_ThenPackNotActiveAndPending()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-h2b");
        Now = Utc(2027, 3, 10, 15);
        var (_, v) = await PackSlottedTemplateAsync(x);
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        var iris = await R5.PermitSignerAsync(fx, x, "Iris");
        var p = R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(x.AdminA, v, "asset", pump, "HW-H2B"), "pending pack permit"));
        // set-up (never asserted): the pack's switch rows of the organization set off (the route would be blocked by the pending permit, F2)
        Assert.True(await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_switch SET state = 'off', row_version = row_version + 1 WHERE org_id = @o AND pack_id = @k AND effective_to IS NULL",
            ("o", x.Org), ("k", await R7.PackIdAsync(fx, R2Pack.PackCode))) >= 1, "the pack switch row exists");
        Now = Utc(2027, 3, 10, 15, 5);
        await R9Calc.RefusedAsync(await R5.SignSlotAsync(fx, iris, p, 1), 409, R7.PackNotActive, null, "activation under a pack that is off");
        Assert.Equal("pending", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
        Assert.Equal(0L, await R5.PermitSignaturesAsync(fx, x.Org, p));
    }

    // ============================================================================ H3

    [Fact] // H3 (F3): a slot of signer role approver signed by a person without work_orders.approve: 409 signature_role_not_held, nothing stored; a person holding approve signs it (control)
    public async Task H3_GivenApproverSlot_WhenSignedWithoutApproveRight_Then409RoleNotHeld()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-h3a");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "approved", "approver")]));
        var wo = await OrderAsync(fx, x);
        var iris = await R5.PermitSignerAsync(fx, x, "Iris"); // view, execute, edit, sign: no approve
        var ava = await R4P.PersonAsync(fx, x, "Ava", [x.South], "work_orders.view", "work_orders.execute", "work_orders.edit", "work_orders.sign", "work_orders.approve");
        var p = await R5.WoPermitAsync(x.AdminA, wo, t, v, "HW-H3A");
        // Run 9 Gate 4 K764 (fork, disclosed): 403, the status the step signature route answers for the same code signature_role_not_held
        await R9Calc.RefusedAsync(await R5.SignSlotAsync(fx, iris, p, 1), 403, "signature_role_not_held", null, "approver slot without the approve right");
        Assert.Equal(0L, await R5.PermitSignaturesAsync(fx, x.Org, p));
        Assert.Equal("pending", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, ava, p, 1), "the approver signs");
        Assert.Equal("current", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
    }

    [Fact] // H3 (F3): a block qualification requirement on the permit template at signing: an unqualified signer is refused 409 qualification_required, nothing stored
    public async Task H3_GivenBlockQualificationOnPermitTemplate_WhenUnqualifiedSigns_Then409QualificationRequired()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-h3b");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer")]));
        var qual = await R4P.QualTypeAsync(x.AdminA, "Hot work issuer " + Hex(4));
        await R4P.ReqOkAsync(x.AdminA, R4P.ReqBody("permit_template", t, null, qual, enforcement: "block", checkAt: ["signing"], reason: "Site rule: issuers are trained (QA)"));
        var wo = await OrderAsync(fx, x);
        var iris = await R5.PermitSignerAsync(fx, x, "Iris");
        var p = await R5.WoPermitAsync(x.AdminA, wo, t, v, "HW-H3B");
        await R9Calc.RefusedAsync(await R5.SignSlotAsync(fx, iris, p, 1), 409, R4P.QualRequired, null, "unqualified permit signer");
        Assert.Equal(0L, await R5.PermitSignaturesAsync(fx, x.Org, p));
        Assert.Equal("pending", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
    }

    // ============================================================================ H4 (K749)

    [Fact] // H4 (F4): a permit issued at the database clock for 60 minutes, the host clock months ahead: detail, status, panel and gate all read it CURRENT and the start goes through
    public async Task H4_GivenCurrentByDbClock_WhenHostClockAhead_ThenCurrentEverywhereAndStarts()
    {
        var g = await GateWorldAsync("g4-h4a");
        var p = await R5.WoPermitAsync(g.X.AdminA, g.Wo, g.Template, g.Version, "HW-H4A");
        Assert.True((bool)(await R5.PermitAsync(g.X.AdminA, p))["current"]!, "GET /permits/{id}: current by the database clock");
        var status = await R9Calc.OkAsync(await g.X.AdminA.GetAsync($"{R5.PermitStatus}?workOrderId={g.Wo}"), "GET /permits/status");
        var item = R9Calc.Items(status).Single(i => R9Calc.G(i, "permitId") == p);
        Assert.True((bool)item["current"]!, "status item: current");
        Assert.Equal("current", R9Calc.S(item, "status"));
        Assert.True((bool)R4bQa.Permits(await WoQa.ViewAsync(g.X.AdminA, g.Wo)).Single(o => WoQa.Id(o) == p)["current"]!, "the safety panel: current");
        Assert.Equal("in_progress", (string?)(await WoQa.OkAsync(await R4bQa.StartAsync(g.X.AdminA, g.Wo), "start with a permit current by the database clock"))["status"]);
    }

    [Fact] // H4 (F4): the expiry sweep with the host clock months ahead leaves a permit current by the database clock alone; one past its DATABASE expiry is expired with expired_at = the database clock
    public async Task H4_GivenHostClockAhead_WhenSwept_ThenOnlyDbExpiredPermitExpires()
    {
        var g = await GateWorldAsync("g4-h4b");
        var live = await R5.WoPermitAsync(g.X.AdminA, g.Wo, g.Template, g.Version, "HW-H4B-1");
        var gone = await R5.WoPermitAsync(g.X.AdminA, g.Wo, g.Template, g.Version, "HW-H4B-2");
        await SetTimesAsync(g.X.Org, gone, -61, -1);
        var from = await DbNowAsync();
        await R5.PermitExpiryAsync(g.X.Org, Now);
        var to = await DbNowAsync();
        Assert.Equal("current", await R5.PermitColumnAsync(fx, g.X.Org, live, "status"));
        Assert.Equal("expired", await R5.PermitColumnAsync(fx, g.X.Org, gone, "status"));
        InWindow((await ColumnAtAsync(g.X.Org, gone, "expired_at"))!.Value, from, to, "expired_at");
    }

    [Fact] // H4 (F4): a permit issued at the database clock with a 60-minute minimum wait (block), the host clock months later: the cancel is refused 409 permit_minimum_wait_not_reached and the permit stays current
    public async Task H4_GivenMinimumWaitByDbClock_WhenHostClockAhead_ThenCancelRefused()
    {
        var g = await GateWorldAsync("g4-h4c", maxMinutes: 480, minWait: 60, earlyClose: "block");
        var p = await R5.WoPermitAsync(g.X.AdminA, g.Wo, g.Template, g.Version, "HW-H4C");
        await R9Calc.RefusedAsync(await R5.CancelAsync(g.X.AdminA, p, "Scope changed"), 409, R5.MinWait, null, "cancel inside the database-clock minimum wait");
        Assert.Equal("current", await R5.PermitColumnAsync(fx, g.X.Org, p, "status"));
    }

    [Fact] // H4 (F4): reminders are due by the DATABASE clock: lead 30 min, the permit expires 20 min after the database clock (the host clock months later): one claim "30"
    public async Task H4_GivenReminderLead_WhenHostClockAhead_ThenDueByDatabaseClock()
    {
        var g = await GateWorldAsync("g4-h4d", leads: [30]);
        var p = await R5.WoPermitAsync(g.X.AdminA, g.Wo, g.Template, g.Version, "HW-H4D");
        await SetTimesAsync(g.X.Org, p, -40, 20);
        await R5.PermitReminderAsync(g.X.Org, Now);
        Assert.Equal(["30"], await R5.ClaimsAsync(fx, g.X.Org, "work_order_permit", p));
    }

    // ============================================================================ H5

    [Fact] // H5 (F5): a start back-dated 90 minutes, before the only permit was issued (30 minutes ago): 409 wo_gate_blocked; a start back-dated 10 minutes (after the issue) succeeds (control)
    public async Task H5_GivenStartBackdatedBeforePermit_WhenStarting_ThenGateEvaluatedAtOccurred()
    {
        var g = await GateWorldAsync("g4-h5", maxMinutes: 480);
        var p = await R5.WoPermitAsync(g.X.AdminA, g.Wo, g.Template, g.Version, "HW-H5");
        await SetInstantsAsync(g.X.Org, p, Now.AddMinutes(-30), Now.AddHours(8));
        await AssertGateRefusedAsync(g, "a start back-dated before the permit", await StartAtAsync(g.X.AdminA, g.Wo, Now.AddMinutes(-90)));
        Assert.Equal("in_progress", (string?)(await WoQa.OkAsync(await StartAtAsync(g.X.AdminA, g.Wo, Now.AddMinutes(-10)), "start back-dated after the issue"))["status"]);
    }

    // ============================================================================ H6

    private async Task<Guid> LinkedSubjectPermitAsync(GateWorld g, Guid asset, string number)
    {
        var p = R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(g.X.AdminA, g.Version, "asset", asset, number), "subject permit " + number));
        await CurrentByBothAsync(g.X.Org, p);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(g.X.AdminA, $"{R5.Permits}/{p}/links", new { targetKind = "work_order", targetId = g.Wo, linkKind = "covers" }), "link " + number);
        return p;
    }

    [Fact] // H6 (F6): a current permit on an asset at ANOTHER site, linked to the order, does not satisfy its gate (409 wo_gate_blocked)
    public async Task H6_GivenLinkedPermitAtOtherSite_WhenStarting_ThenGateBlocked()
    {
        var g = await GateWorldAsync("g4-h6a", maxMinutes: 480);
        var mainAsset = await R2Pack.AssetAsync(fx, g.X, g.X.O.Org.SiteId, "Main plant press", "MPP");
        await LinkedSubjectPermitAsync(g, mainAsset, "HW-H6A");
        await AssertGateRefusedAsync(g, "a linked permit of another site");
    }

    [Fact] // H6 (F6): a linked permit on another asset of the same site does not satisfy the gate; a linked permit on the order's own asset does (control)
    public async Task H6_GivenLinkedPermitOnOtherAsset_WhenStarting_ThenBlockedUntilOwnAsset()
    {
        var g = await GateWorldAsync("g4-h6b", maxMinutes: 480);
        var other = await R2Pack.AssetAsync(fx, g.X, g.X.South, "Boiler 3", "BLR");
        await LinkedSubjectPermitAsync(g, other, "HW-H6B");
        await AssertGateRefusedAsync(g, "a linked permit of another asset");
        await LinkedSubjectPermitAsync(g, g.Asset.Id, "HW-H6C");
        Assert.Equal("in_progress", (string?)(await WoQa.OkAsync(await R4bQa.StartAsync(g.X.AdminA, g.Wo), "start with a linked permit on the order's asset"))["status"]);
    }

    // ============================================================================ H7

    [Fact] // H7 (F7, deterministic): a cancel holds the permit row (uncommitted); the start waits for it (a backend waits on a lock) and, once the cancel commits, is refused 409 wo_gate_blocked
    public async Task H7_GivenCancelHoldingPermitRow_WhenStartRaces_ThenStartWaitsAndIsRefused()
    {
        var g = await GateWorldAsync("g4-h7", maxMinutes: 480);
        var p = await R5.WoPermitAsync(g.X.AdminA, g.Wo, g.Template, g.Version, "HW-H7");
        await CurrentByBothAsync(g.X.Org, p);
        var rv = await R3bQa.RvAsync(g.X.AdminA, g.Wo);
        await using var cancel = await fx.OpenAsync(DbRole.App);
        await using var tx = await cancel.BeginTransactionAsync();
        await Sql.ExecAsync(cancel, "SELECT set_config('app.org_id', @o, true)", ("o", g.X.Org.ToString()));
        await Sql.ExecAsync(cancel, """
            UPDATE app.work_order_permit SET status = 'cancelled', cancelled_at = now(), cancelled_by = entered_by, cancel_reason = 'Scope changed (QA race)', row_version = row_version + 1
            WHERE id = @p
            """, ("p", p));
        var start = Task.Run(async () => await WoQa.MoveAsync(g.X.AdminA, g.Wo, new
        {
            transition = "start", rowVersion = rv, reasonId = (Guid?)null, reasonText = (string?)null, occurredAt = (DateTimeOffset?)null,
            lateReason = (string?)null, scheduledStart = (DateTimeOffset?)null, gateReason = (string?)null,
        }));
        var waited = false;
        await using (var watch = await fx.OpenAsync(DbRole.Super))
        {
            var until = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < until && !start.IsCompleted)
            {
                if (await Sql.ScalarAsync<long>(watch, """
                        SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query ILIKE '%work_order_permit%'
                        """) > 0)
                {
                    waited = true;
                    break;
                }

                await Task.Delay(50);
            }
        }

        await tx.CommitAsync();
        var res = await start;
        Assert.True(waited, $"the start waited for the permit row held by the cancel (FOR SHARE); it answered {(int)res.StatusCode} without waiting");
        await AssertGateRefusedAsync(g, "a start racing a cancel", res);
    }

    // ============================================================================ H8 (K762)

    private Task<string> PermitItemAsync(Guid org, Guid wo, Guid template) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg((removed_at IS NULL)::text || '|' || required::text, ','), '') FROM app.work_order_safety_item
            WHERE work_order_id = @w AND permit_template_id = @t
            """, ("w", wo), ("t", template)));

    [Fact] // H8 (F8): removing the legally required permit item from the panel is refused 409 permit_item_legally_required; the item stays live and required
    public async Task H8_GivenLegallyRequiredPermitItem_WhenRemoved_Then409AndUnchanged()
    {
        var g = await GateWorldAsync("g4-h8a");
        await WoQa.RefusedAsync(await R4bQa.PutSafetyItemsAsync(g.X.AdminA, g.Wo, []), HttpStatusCode.Conflict, "permit_item_legally_required", "remove the legal permit item");
        Assert.Equal("true|true", await PermitItemAsync(g.X.Org, g.Wo, g.Template));
    }

    [Fact] // H8 (F8): setting required false on the legally required permit item is refused 409 permit_item_legally_required; the item stays required
    public async Task H8_GivenLegallyRequiredPermitItem_WhenUnrequired_Then409AndUnchanged()
    {
        var g = await GateWorldAsync("g4-h8b");
        await WoQa.RefusedAsync(await R4bQa.PutSafetyItemsAsync(g.X.AdminA, g.Wo, [R4aQa.Safety("permit", g.Name, permitTemplate: g.Template, required: false)]),
            HttpStatusCode.Conflict, "permit_item_legally_required", "un-require the legal permit item");
        Assert.Equal("true|true", await PermitItemAsync(g.X.Org, g.Wo, g.Template));
    }

    // ============================================================================ L1

    [Fact] // L1 (F9): a current permit expiring 20 minutes after the database clock and a 60-minute staleness: verifiedUntil is no later than its expiresAt
    public async Task L1_GivenPermitExpiringBeforeStaleness_WhenStatusRead_ThenVerifiedUntilCapped()
    {
        var g = await GateWorldAsync("g4-l1", maxMinutes: 480);
        var p = await R5.WoPermitAsync(g.X.AdminA, g.Wo, g.Template, g.Version, "HW-L1");
        await SetTimesAsync(g.X.Org, p, -30, 20);
        var status = await R9Calc.OkAsync(await g.X.AdminA.GetAsync($"{R5.PermitStatus}?workOrderId={g.Wo}"), "GET /permits/status");
        var item = R9Calc.Items(status).Single(i => R9Calc.G(i, "permitId") == p);
        var expires = R5.At(item["expiresAt"]);
        var until = R5.At(status["verifiedUntil"]);
        Assert.True(until <= expires, $"verifiedUntil {until:O} is capped at the earliest expiresAt {expires:O}");
    }

    // ============================================================================ L2 (K763)

    [Fact] // L2 (F10): a 30-day clock started 2027-03-12 (due 2027-04-11) breaches; on 2027-04-20 an approved change to the 45-day version (due 2027-04-26) keeps it breached with its breached_at
    public async Task L2_GivenBreachedClock_WhenLengtheningChangeApproved_ThenStaysBreached()
    {
        var x = await CtxAsync(fx, "g4-l2", Utc(2027, 1, 1, 16));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30)));
        Now = Utc(2027, 3, 10, 16);
        await R9Calc.OkAsync(await PublishAsync(x.AdminA, t, Version(45, effectiveFrom: D(2027, 3, 15))), "publish version 2");
        var wo = await OrderAsync(fx, x);
        Now = Utc(2027, 3, 20, 16);
        var v2 = await VersionIdAsync(x.AdminA, t, 2);
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 3, 12, 16)));
        Now = Utc(2027, 4, 20, 16);
        await DailyBreachAsync(x.Org, Now);
        var before = await ClockRowAsync(fx, x.Org, clock);
        Assert.Equal("breached", (string?)before["deadline_status"]); // set-up control
        var change = R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(x.AdminA, clock, v2), "propose the 45-day version"));
        await R9Calc.OkAsync(await ApproveChangeAsync(x.AdminB, change), "another administrator approves");
        var after = await ClockRowAsync(fx, x.Org, clock);
        Assert.Equal(D(2027, 4, 26), LocalDate(JsonValue.Create(((string?)after["due_local_date"])?[..10])));
        Assert.Equal("breached", (string?)after["deadline_status"]);
        Assert.Equal((string?)before["breached_at"], (string?)after["breached_at"]);
    }
}
