using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R2 review fix items (QA, red first; the orchestrator's review of the R2 head), integration part. The structural halves (the
/// Truncated flag that must accumulate across the reads of one run; the board, history and dismissal sources filtering the site set before
/// the 5000 bound and reporting truncation) are in Tests.Structural/Run13bFixR2Tests.
/// CONTRACT A: POST /healthcare/impairments with startAt more than 5 minutes after the server time is 422 errors.startAt and stores nothing (no
///   record, no clock); 4 minutes ahead is accepted. A startAt older than the late margin (healthcare.late_margin_minutes, default 60) without
///   lateReason is 422 late_reason_required naming the field lateReason (nothing stored); with lateReason 201; within the margin 201 with none.
/// CONTRACT B: InternalLimitNotices writes healthcare.impairment.internal_limit_passed ONLY when it tells somebody: with no named escalation
///   role the run writes no row and sends nothing (the pass is still told later); once healthcare.escalation_roles is approved, the next run
///   sends exactly one notice and writes exactly one row; a record whose pack is switched off at its site is never told.
/// CONTRACT C: NamedRoleRecipients (the internal limit notice and the life-safety request alert) counts a holder of the named role only when
///   the holder's role assignment covers the record's site (an organization-wide assignment, or one scoped to that site) and the role holds
///   healthcare view there; a holder scoped to ANOTHER site gets nothing.
/// CONTRACT D: POST /healthcare/impairments/{id}/sign-remote requires recordVersion (422 errors.recordVersion, no signature, nothing closed); a
///   stale recordVersion meets the slot service's stale-version refusal (409); the current one signs (F1545 revised; the R2 HCF24 tests send
///   it, disclosed).
/// CONTRACT nit: the final sign refuses a restoration_test link whose target is not a test or check record, or was created before the
///   restoration: 422 precondition_failed with precondition restoration_test; nothing signed.
/// </summary>
public sealed class HealthcareFixR2Tests(TestDatabase fx)
{
    private static readonly string[] RemoteVerbs = ["healthcare.view", "healthcare.verify_remote", "pack_records.view", "pack_records.sign"];

    private Task<long> LimitClocksAsync(Guid org) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_clock k JOIN app.clock_template t ON t.org_id = k.org_id AND t.id = k.clock_template_id WHERE t.code = @c",
            ("c", HR2.LimitClock));

    // ============================================================================ A: start time rules of the open

    [Fact] // FIX-A: a startAt 6 minutes after the server time is 422 errors.startAt; nothing stored (no record, no clock); 4 minutes ahead is accepted (control)
    public async Task FixA_GivenFutureStart_WhenOpened_Then422StartAtNothingStored()
    {
        var i = await HR2.ImpWorldAsync(fx, "fxa1");
        Now = At(6, 15, 8);
        var res = await HR2.OpenAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8, 6)));
        var body = await R9Calc.RefusedAsync(res, 422, null, null, "a start 6 minutes in the future");
        Assert.True((JsonNode.Parse(body)?["errors"] as JsonObject)?.Any(p => string.Equals(p.Key, "startAt", StringComparison.OrdinalIgnoreCase)) == true, "errors.startAt: " + body);
        Assert.Equal(0L, await HR2.ImpairmentsAsync(fx, i.Org));
        Assert.Equal(0L, await LimitClocksAsync(i.Org));
        await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8, 4)), "a start 4 minutes ahead (clock skew) is accepted");
    }

    [Fact] // FIX-A: 61 minutes back without lateReason is 422 late_reason_required naming lateReason and stores nothing; with lateReason 201 and late; 59 minutes back needs none
    public async Task FixA_GivenBackDatedStart_WhenNoLateReason_Then422LateReasonRequired()
    {
        var i = await HR2.ImpWorldAsync(fx, "fxa2");
        Now = At(6, 15, 9, 1);
        var res = await HR2.OpenAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8)));
        var body = await R9Calc.RefusedAsync(res, 422, "late_reason_required", null, "61 minutes back without a reason");
        Assert.Contains("lateReason", body, StringComparison.Ordinal);
        Assert.Equal(0L, await HR2.ImpairmentsAsync(fx, i.Org));
        Assert.Equal(0L, await LimitClocksAsync(i.Org));
        var late = await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8), lateReason: "Found on the shift change round"));
        Assert.True((await HR2.RowAsync(fx, i.Org, late)).Late, "late_entry true");
        var other = await HR2.SystemAsync(fx, i.W, i.Level3, "SP-E3B");
        Now = At(6, 15, 9, 59);
        await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 9), asset: other), "59 minutes back needs no reason");
    }

    // ============================================================================ B: internal limit notice only when somebody is told

    [Fact] // FIX-B: no named escalation role: the run sends nothing and writes NO internal_limit_passed row; after the setting is approved the next run sends one notice and writes one row; a third run adds nothing
    public async Task FixB_GivenNoRecipients_WhenSwept_ThenNoRowUntilSomebodyIsTold()
    {
        var i = await HR2.ImpWorldAsync(fx, "fxb1");
        await HR2.SettingOkAsync(i, HR2.InternalLimitKey, 6, "Our policy warns at 6 hours");
        Now = At(6, 15, 8, 2);
        var id = await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8)));
        await HR2.InternalLimitJobAsync(i.Org, At(6, 15, 14, 1));
        Assert.Equal(0L, await HR2.AuditAboutAsync(fx, i.Org, HR2.InternalPassed, id));
        Assert.Equal(0L, await R3Sig.NoticesAsync(fx, i.Org, HR2.InternalNotice, i.Tom.Id));

        Now = At(6, 15, 14, 3);
        await HR2.SettingOkAsync(i, HR2.EscalationRolesKey, new[] { HR2.EngineeringManager });
        await HR2.InternalLimitJobAsync(i.Org, At(6, 15, 14, 5));
        Assert.Equal(1L, await R3Sig.NoticesAsync(fx, i.Org, HR2.InternalNotice, i.Tom.Id));
        Assert.Equal(1L, await HR2.AuditAboutAsync(fx, i.Org, HR2.InternalPassed, id));
        await HR2.InternalLimitJobAsync(i.Org, At(6, 15, 14, 9));
        Assert.Equal(1L, await R3Sig.NoticesAsync(fx, i.Org, HR2.InternalNotice, i.Tom.Id));
        Assert.Equal(1L, await HR2.AuditAboutAsync(fx, i.Org, HR2.InternalPassed, id));
    }

    [Fact] // FIX-B: a record whose pack is switched off at its site (set-up SQL, the switch-off route refuses while it is open) gets no notice and no row
    public async Task FixB_GivenPackOffAtSite_WhenSwept_ThenNoNotice()
    {
        var i = await HR2.ImpWorldAsync(fx, "fxb2");
        await HR2.SettingOkAsync(i, HR2.EscalationRolesKey, new[] { HR2.EngineeringManager });
        await HR2.SettingOkAsync(i, HR2.InternalLimitKey, 6, "Our policy warns at 6 hours");
        Now = At(6, 15, 8, 2);
        var id = await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8)));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_switch SET state = 'off' WHERE org_id = @o AND pack_id = @p AND site_id = @s",
            ("o", i.Org), ("p", i.W.PackId), ("s", i.Site)); // set-up only, never asserted
        await HR2.InternalLimitJobAsync(i.Org, At(6, 15, 14, 1));
        Assert.Equal(0L, await R3Sig.NoticesAsync(fx, i.Org, HR2.InternalNotice, i.Tom.Id));
        Assert.Equal(0L, await HR2.AuditAboutAsync(fx, i.Org, HR2.InternalPassed, id));
    }

    // ============================================================================ C: named-role holders are counted at the record's site only

    [Fact] // FIX-C (internal limit): Sam holds engineering_manager scoped to South Campus only and gets nothing; Tom (North Campus) and Olu (organization-wide) get the notice
    public async Task FixC_GivenHolderAtAnotherSite_WhenInternalLimitPassed_ThenNotTold()
    {
        var i = await HR2.ImpWorldAsync(fx, "fxc1");
        var sam = await R2Pack.PersonAsync(fx, i.W.X, i.ManagerRole, "Sam", i.W.Plant2);
        var olu = await R2Pack.PersonAsync(fx, i.W.X, i.ManagerRole, "Olu");
        await HR2.SettingOkAsync(i, HR2.EscalationRolesKey, new[] { HR2.EngineeringManager });
        await HR2.SettingOkAsync(i, HR2.InternalLimitKey, 6, "Our policy warns at 6 hours");
        Now = At(6, 15, 8, 2);
        await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 8)));
        await HR2.InternalLimitJobAsync(i.Org, At(6, 15, 14, 1));
        Assert.Equal(0L, await R3Sig.NoticesAsync(fx, i.Org, HR2.InternalNotice, sam.Id));
        Assert.Equal(1L, await R3Sig.NoticesAsync(fx, i.Org, HR2.InternalNotice, i.Tom.Id));
        Assert.Equal(1L, await R3Sig.NoticesAsync(fx, i.Org, HR2.InternalNotice, olu.Id));
    }

    [Fact] // FIX-C (life-safety request alert): a life_safety_officer holder scoped to Plant 2 gets no request_safety_alert for a Plant 1 request; the Plant 1 holder and an organization-wide holder each get one
    public async Task FixC_GivenHolderAtAnotherSite_WhenLifeSafetyRequest_ThenNotAlerted()
    {
        var w = await WorldAsync(fx, "fxc2", At(5, 10, 9), alsoPlant2: true);
        var room = await RoomAsync(fx, w, "Ward 4 corridor");
        var category = await HR3.PackCategoryAsync(fx, w.Org);
        var role = await HR2.NamedRoleAsync(w.Dana, HR2.LifeSafetyOfficer, "healthcare.view", "requests.view", "assets.view");
        var away = await R2Pack.PersonAsync(fx, w.X, role, "RaviSouth", w.Plant2);
        var here = await R2Pack.PersonAsync(fx, w.X, role, "RaviNorth", w.Plant1);
        var everywhere = await R2Pack.PersonAsync(fx, w.X, role, "Olu");
        await HR3.SettingOkAsync(w, HR3.NotifyRolesKey, new[] { HR2.LifeSafetyOfficer }, reason: "Our escalation list (synthetic)");
        var lena = await R4P.PersonAsync(fx, w.X, "Lena", [w.Plant1], "requests.create", "requests.view");
        await HR3.SubmitOkAsync(lena.Client, HR3.RequestBody(w.Plant1, room, category));
        Assert.Equal(0L, await R3Sig.NoticesAsync(fx, w.Org, HR3.SafetyAlert, away.Id));
        Assert.Equal(1L, await R3Sig.NoticesAsync(fx, w.Org, HR3.SafetyAlert, here.Id));
        Assert.Equal(1L, await R3Sig.NoticesAsync(fx, w.Org, HR3.SafetyAlert, everywhere.Id));
    }

    // ============================================================================ D: the remote sign names the record version

    private async Task<(HR2.IW I, R2Pack.Person Priya, Guid Id)> RemoteReadyAsync(string key)
    {
        var i = await HR2.ImpWorldAsync(fx, key);
        var priya = await HR2.VerbPersonAsync(fx, i, "Priya", i.Site, RemoteVerbs);
        var id = await HR2.RestoredAsync(fx, i, At(6, 15, 8), At(6, 15, 17, 40));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.app_user SET status = 'deactivated', deactivated_at = now() WHERE org_id = @o AND status = 'active' AND NOT (id = ANY(@k))",
            ("o", i.Org), ("k", new[] { priya.Id, i.Dana.Id })); // set-up: no other eligible signer (the HCF24_AC3 pattern)
        Now = At(6, 15, 18, 12);
        return (i, priya, id);
    }

    private static Dictionary<string, object?> Remote(TestDatabase fx) => HR2.RemoteBody(fx, "video", "Only technician on site; verified by video of the flow switch test", At(6, 15, 18, 10));

    [Fact] // FIX-D: the remote sign without recordVersion is 422 errors.recordVersion; no signature; still restored
    public async Task FixD_GivenNoRecordVersion_WhenSigningRemote_Then422()
    {
        var (i, priya, id) = await RemoteReadyAsync("fxd1");
        var body = await R9Calc.RefusedAsync(await HR2.SignRemoteAsync(priya.Client, id, Remote(fx)), 422, null, null, "remote sign without recordVersion");
        Assert.True((JsonNode.Parse(body)?["errors"] as JsonObject)?.Any(p => string.Equals(p.Key, "recordVersion", StringComparison.OrdinalIgnoreCase)) == true, "errors.recordVersion: " + body);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, id));
        Assert.Equal("restored", (await HR2.RowAsync(fx, i.Org, id)).Status);
    }

    [Fact] // FIX-D: a stale recordVersion is the slot service's stale-version refusal 409, nothing signed; the current version signs and closes (control)
    public async Task FixD_GivenStaleThenCurrentVersion_WhenSigningRemote_Then409ThenSigned()
    {
        var (i, priya, id) = await RemoteReadyAsync("fxd2");
        var current = await HR2.VersionedAsync(priya.Client, id, Remote(fx));
        var stale = new Dictionary<string, object?>(current) { ["recordVersion"] = (int)current["recordVersion"]! - 1 };
        var res = await HR2.SignRemoteAsync(priya.Client, id, stale);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, id));
        Assert.Equal("restored", (await HR2.RowAsync(fx, i.Org, id)).Status);
        await R9Calc.OkAsync(await HR2.SignRemoteAsync(priya.Client, id, current), "the current version signs");
        Assert.Equal("closed", (await HR2.RowAsync(fx, i.Org, id)).Status);
    }

    // ============================================================================ nit: the restoration_test link target

    private async Task<(HR2.IW I, Guid Id)> RestoredUnlinkedAsync(string key)
    {
        var i = await HR2.ImpWorldAsync(fx, key, At(6, 15, 5));
        var id = await HR2.RestoredAsync(fx, i, At(6, 15, 6), At(6, 15, 7), link: false);
        return (i, id);
    }

    [Fact] // FIX-nit: a restoration_test link to a record that is not a test or check (another impairment) is refused at the sign-off: 422 precondition_failed restoration_test; nothing signed
    public async Task FixNit_GivenLinkToNonTestRecord_WhenSigned_ThenPreconditionFailed()
    {
        var (i, id) = await RestoredUnlinkedAsync("fxn1");
        var other = await HR2.SystemAsync(fx, i.W, i.Level3, "SP-E3C");
        Now = At(6, 15, 7, 10);
        var notATest = await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 7, 8), asset: other));
        await R9Calc.OkAsync(await HR2.LinkTestAsync(i.Admin, id, notATest), "link an impairment as the restoration test");
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, i.Ravi, id, 1), 422, "precondition_failed", "restoration_test", "a link to a record that is not a test");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, id));
    }

    [Fact] // FIX-nit: a restoration_test link to a test created BEFORE the restoration is refused at the sign-off (422 precondition_failed restoration_test); a test created after it signs (control)
    public async Task FixNit_GivenTestBeforeRestoration_WhenSigned_ThenPreconditionFailed()
    {
        var i = await HR2.ImpWorldAsync(fx, "fxn2", At(6, 15, 5));
        Now = At(6, 15, 6, 2);
        var id = await HR2.OpenOkAsync(i.Dana.Client, HR2.OpenBody(i, At(6, 15, 6)));
        Now = At(6, 15, 6, 40);
        var early = await HR2.ClosedTestAsync(fx, i, i.Sprinkler); // CSE-14 alignment: a test of the system asset
        Now = At(6, 15, 7, 2);
        await R9Calc.OkAsync(await HR2.RestoreAsync(i.Dana.Client, id, HR2.RestoreBody(At(6, 15, 7))), "record the restoration");
        await R9Calc.OkAsync(await HR2.LinkTestAsync(i.Admin, id, early), "link the earlier test");
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, i.Ravi, id, 1), 422, "precondition_failed", "restoration_test", "a test from before the restoration");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, i.Org, id));

        Now = At(6, 15, 7, 30);
        var (i2, id2) = await RestoredUnlinkedAsync("fxn2c");
        Now = At(6, 15, 7, 30);
        await R9Calc.OkAsync(await HR2.LinkTestAsync(i2.Admin, id2, await HR2.ClosedTestAsync(fx, i2, i2.Sprinkler)), "link a test made after the restoration"); // CSE-14 alignment
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, i2.Ravi, id2, 1), "the control signs");
    }
}
