using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R1b;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R1b carry-overs over HTTP: CO-1 reopen window from the FIRST close by site-local business date (CSE-15, F19); CO-2 remote verification
/// time bound and the verification mode set at start (CSE-16, I-6, fork K23); CO-3 server-derived signer role and execute at the ORDER's site
/// (CSE-12, OBS-1, fork K24); CO-4 AC1 ContactMailer failure log (CSE-17; here, not in the unit project: ContactMailer needs the tenant
/// AppDbContext and MailSettingsService, which have no database-free form); CO-5 broke-in override (R7a F128 regression) and bulk Change due
/// date (fork K22). Routes and codes are the existing ones (reopen, verify-remote, signatures, safety-flag, assets/remove, broke-in, bulk).
/// QA assumptions (one line each; the Developer rules at Gate 4 if they differ):
/// C1. The remote verification client time is the existing request field "at" (VerifyRemoteRequest.At); a refusal names the zone (IANA id or
///     its abbreviation) and the refused attempt writes an audit row whose action contains "refus" or "reject" on the order or its round.
/// C2. "Verification mode set at start" is observable as work_order.safety_flag staying true and the closeout round's verification_mode
///     separate_verifier; the "direct lower-mode request" is POST /work-orders/{id}/safety-flag {flag false} on a started order (409 or 422
///     with a stable code).
/// C3. A claimed signer role the user CAN hold (acknowledger) is ignored and replaced by the derived role (completer for the executing
///     technician); a claimed role the user cannot hold (verifier, without work_orders.verify) is refused with a stable code (403 or 422).
/// C4. Bulk change_due_date writes the existing workorders.workorder.field_changed per applied order (WorkOrderEvents has no due-date event).
/// Not built here: CO-5 AC4 (stale row per bulk row) is N/A - BulkRequest carries no row versions; CO-5 AC6 is a manual check (no
/// RetentionService change this round). Red until the round exists.
/// </summary>
public sealed class CarryOverR1Tests(TestDatabase fx)
{
    private static readonly Regex ZoneLabel = new("America/Chicago|\\bCST\\b|\\bCDT\\b|Central", RegexOptions.Compiled);

    private static DateTimeOffset Instant(JsonNode? n) => DateTimeOffset.Parse((string)n!, CultureInfo.InvariantCulture);

    // ============================================================================ CO-1 reopen window from the first close

    /// <summary>Sets the order's first and last close (row and status events) and its reopen event times (set-up only, A4).</summary>
    private Task SetCloseTimesAsync(Guid wo, DateTimeOffset firstClose, DateTimeOffset lastClose, DateTimeOffset? reopen = null) =>
        fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.work_order SET first_closed_at = @f, last_closed_at = @l WHERE id = @w;
            WITH c AS (SELECT id, row_number() OVER (ORDER BY occurred_at, id) AS n, count(*) OVER () AS total
                       FROM app.work_order_status_event WHERE work_order_id = @w AND to_status = 'closed')
            UPDATE app.work_order_status_event e SET occurred_at = CASE WHEN c.n = 1 THEN @f ELSE @l END, recorded_at = CASE WHEN c.n = 1 THEN @f ELSE @l END
            FROM c WHERE e.id = c.id;
            UPDATE app.work_order_status_event SET occurred_at = @r, recorded_at = @r
            WHERE work_order_id = @w AND transition = 'reopen';
            """, ("f", firstClose), ("l", lastClose), ("r", reopen ?? lastClose), ("w", wo));

    private async Task CloseAgainAsync(R6bQa.Closed c)
    {
        await R6aQa.CompleteOkAsync(c.Tec.Client, c.Wo, await R6aQa.CloseoutBodyForAsync(c.Tec.Client, c.Wo));
        if (await fx.DbStatusAsync(c.X.Org, c.Wo) != "closed") await WoQa.OkAsync(await R6aQa.CloseAsync(c.X.Admin, c.Wo), "second close");
        Assert.Equal("closed", await fx.DbStatusAsync(c.X.Org, c.Wo));
    }

    [Fact] // CO-1-AC1: first closed 9 days ago, reopened, closed again yesterday: the reopen is refused (409 wo_reopen_window) because the window ended first close + 7 days (site-local date); the message names that date and the zone; the second close did not restart the window
    public async Task CO1_AC1_GivenReopenedAndClosedAgain_WhenFirstCloseOutsideWindow_ThenRefusedNamingLastAllowedLocalDateAndZone()
    {
        var c = await R6bQa.ClosedAsync(fx, "r4b-co1-ac1");
        var x = c.X;
        await R6bQa.ReopenOkAsync(x.Admin, c.Wo);
        await CloseAgainAsync(c);
        var now = DateTimeOffset.UtcNow;
        var first = now.AddDays(-9);
        await SetCloseTimesAsync(c.Wo, first, now.AddDays(-1), now.AddDays(-5));
        var lastAllowed = SiteDateMath.ToSiteLocalDate(first, Chicago).AddDays(7);

        var text = await R6bQa.RefusedWithAsync(await R6bQa.ReopenAsync(x.Admin, c.Wo), HttpStatusCode.Conflict, R6bQa.ReopenWindowCode, "reopen after the first-close window",
            Day(lastAllowed));

        Assert.Matches(ZoneLabel, text);
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, c.Wo));
        Assert.Equal(1L, await R6bQa.AuditAsync(fx, x.Org, R6bQa.WoReopened, c.Wo)); // only the first reopen
    }

    [Theory] // CO-1-AC2: first closed at 23:50 local (UTC already the next day): with the last allowed local date today the reopen is allowed; with it yesterday it is refused naming yesterday's LOCAL date (an exact-hours or UTC-date window would name today)
    [InlineData(7, true)]
    [InlineData(8, false)]
    public async Task CO1_AC2_GivenFirstCloseAt2350Local_WhenReopened_ThenBusinessDateInSiteZoneDecides(int daysBack, bool allowed)
    {
        var c = await R6bQa.ClosedAsync(fx, $"r4b-co1-ac2-{daysBack}");
        var today = LocalToday(Chicago);
        var first = SiteDateMath.ResolveLocalTime(today.AddDays(-daysBack), new TimeOnly(23, 50), Chicago);
        await SetCloseTimesAsync(c.Wo, first, first);

        var res = await R6bQa.ReopenAsync(c.X.Admin, c.Wo);

        if (allowed)
        {
            await WoQa.OkAsync(res, "reopen on the last allowed local date");
            return;
        }

        var text = await R6bQa.RefusedWithAsync(res, HttpStatusCode.Conflict, R6bQa.ReopenWindowCode, "reopen the day after", Day(today.AddDays(-1)));
        Assert.Matches(ZoneLabel, text);
    }

    [Fact] // CO-1-AC3: closed 3 days ago, reopened with a reason by a work_orders.reopen holder at the order's site: back In progress, workorders.workorder.reopened with actor and reason, first-close date unchanged
    public async Task CO1_AC3_GivenClosedThreeDaysAgo_WhenReopenedWithReason_ThenInProgressAuditedFirstCloseKept()
    {
        var c = await R6bQa.ClosedAsync(fx, "r4b-co1-ac3");
        var x = c.X;
        var closed = DateTimeOffset.UtcNow.AddDays(-3);
        await SetCloseTimesAsync(c.Wo, closed, closed);
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "co1sup", x.O.Org.SiteId);
        var before = await R6aQa.OrderRowAsync(fx, x.Org, c.Wo);

        var view = await R6bQa.ReopenOkAsync(sup.Client, c.Wo, "Leak returned after restart");

        Assert.Equal("in_progress", (string?)view["status"]);
        Assert.Equal((string?)before["first_closed_at"], (string?)(await R6aQa.OrderRowAsync(fx, x.Org, c.Wo))["first_closed_at"]);
        Assert.Equal(1L, await R6bQa.AuditAsync(fx, x.Org, R6bQa.WoReopened, c.Wo));
        Assert.Contains("Leak returned after restart", await R6bQa.AuditTextAsync(fx, x.Org, R6bQa.WoReopened, c.Wo), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u", ("a", R6bQa.WoReopened), ("u", sup.Id)));
    }

    [Fact] // CO-1-AC5: a supervisor at another site and organization B's administrator get 404; a planner (no work_orders.reopen) 403; no status event is written
    public async Task CO1_AC5_GivenOtherSiteOtherOrgOrNoPermission_WhenReopened_Then404Or403AndNoStatusEvent()
    {
        var c = await R6bQa.ClosedAsync(fx, "r4b-co1-ac5");
        var x = c.X;
        var b = await WoQa.SetupAsync(fx, "r4b-co1-ac5-b");
        var far = await R3bQa.UserAsync(fx, x, "SUP", "co1far", x.S.Site2);
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "co1pln");

        await WoQa.RefusedAsync(await R6bQa.ReopenAsync(far.Client, c.Wo, rvFrom: x.Admin), HttpStatusCode.NotFound, null, "out-of-site supervisor");
        await WoQa.RefusedAsync(await R6bQa.ReopenAsync(b.Admin, c.Wo, rvFrom: x.Admin), HttpStatusCode.NotFound, null, "organization B");
        await WoQa.RefusedAsync(await R6bQa.ReopenAsync(planner.Client, c.Wo), HttpStatusCode.Forbidden, null, "planner");

        Assert.Equal(0L, await fx.StatusEventsAsync(x.Org, c.Wo, "reopen"));
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, c.Wo));
    }

    // ============================================================================ CO-2 remote verification time and mode

    private sealed record Remote(WoQa.Ctx X, R3bQa.U OnCall, Guid Wo, DateTimeOffset CompletedAt);

    /// <summary>The Run 3 WOM-28-AC3 one-person shift: a safety order completed by the technician, no other eligible verifier at the site, an on-call supervisor.</summary>
    private async Task<Remote> RemoteReadyAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "co2tec", x.O.Org.SiteId);
        var onCall = await R6aQa.SignerAsync(fx, x, "SUP", "co2call");
        var wo = await R6aQa.SafetyInProgressAsync(fx, x, tec);
        await R5aQa.AddTimeOkAsync(await fx.Admin2Async(x.O), wo, 0.5m); // the second administrator helped: in the doer set
        await R6aQa.CompleteOkAsync(tec.Client, wo, R6aQa.Closeout("nothing_found"));
        var completed = Instant((await R6aQa.OrderRowAsync(fx, x.Org, wo))["last_completed_at"]);
        return new Remote(x, onCall, wo, completed);
    }

    private static async Task<HttpResponseMessage> VerifyRemoteAtAsync(ApiClient c, Guid wo, DateTimeOffset at) =>
        await R6aQa.WithOp(c, null, async () => await c.PostAsync($"{Wo}/{wo}/verify-remote", new
        {
            method = "phone", at, reason = "One-person night shift; the on-call supervisor reviewed by phone", signature = R6aQa.Sig("Verified"),
            rowVersion = await R3bQa.RvAsync(c, wo),
        }));

    private Task<long> RefusalAuditsAsync(Guid org, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE (action LIKE '%refus%' OR action LIKE '%reject%')
            AND (entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_closeout WHERE work_order_id = @w))
            """, ("w", wo));

    [Theory] // Developer sibling-path test (CO-2 fix kept local): the 2-minute clock-skew tolerance applies at the completion end too; 1 minute before the completion is accepted, 3 minutes before is refused
    [InlineData(-1, true)]
    [InlineData(-3, false)]
    public async Task CO2_Sibling_GivenTimeNearCompletion_WhenVerifiedRemotely_ThenToleranceDecides(int minutes, bool accepted)
    {
        var r = await RemoteReadyAsync($"r4b-co2-tol{(accepted ? "a" : "r")}");
        var res = await VerifyRemoteAtAsync(r.OnCall.Client, r.Wo, r.CompletedAt.AddMinutes(minutes));
        if (accepted) await WoQa.OkAsync(res, "inside the tolerance");
        else await FieldErrorAsync(res, "outside the tolerance", "at");
    }

    [Fact] // CO-2-AC1: a verification time between the completion and now is stored as entered, with the server time of record and the actor; verified_remote audited
    public async Task CO2_AC1_GivenTimeInsideBound_WhenVerifiedRemotely_ThenEnteredTimeAndServerTimeStored()
    {
        var r = await RemoteReadyAsync("r4b-co2-ac1");
        var at = r.CompletedAt.AddSeconds(1) < DateTimeOffset.UtcNow ? r.CompletedAt.AddSeconds(1) : r.CompletedAt;

        await WoQa.OkAsync(await VerifyRemoteAtAsync(r.OnCall.Client, r.Wo, at), "remote verification inside the bound");

        var round = await R6aQa.CloseoutRowAsync(fx, r.X.Org, r.Wo);
        Assert.Equal("remote_verified", (string?)round["state"]);
        Assert.Equal(r.OnCall.Id.ToString(), (string?)round["verifier_user_id"]);
        Assert.True((Instant(round["remote_at"]) - at).Duration() < TimeSpan.FromSeconds(1), "the entered time is stored");
        var recorded = Instant(round["verified_recorded_at"]);
        Assert.True((recorded - DateTimeOffset.UtcNow).Duration() < TimeSpan.FromMinutes(2), "the server time of record");
        Assert.True(recorded >= at.AddSeconds(-1));
        Assert.Equal(1L, await R6aQa.AuditAsync(fx, r.X.Org, R6aQa.CloseoutVerifiedRemote, r.Wo));
    }

    [Theory] // CO-2-AC2 / K23: a time before the completion or in the future (beyond the clock-skew tolerance) is refused 422 on "at" naming the allowed range in site time with the zone; nothing stored (never clamped); the refused attempt is audited
    [InlineData("before_completion")]
    [InlineData("tomorrow")]
    public async Task CO2_AC2_GivenTimeOutsideBound_WhenVerifiedRemotely_Then422OnAtNothingStoredAttemptAudited(string when)
    {
        var r = await RemoteReadyAsync($"r4b-co2-ac2-{when[..3]}"); // Developer fix: the organization code length limit
        var at = when == "before_completion" ? r.CompletedAt.AddHours(-1) : DateTimeOffset.UtcNow.AddDays(1);
        var refusalsBefore = await RefusalAuditsAsync(r.X.Org, r.Wo);

        var text = await FieldErrorAsync(await VerifyRemoteAtAsync(r.OnCall.Client, r.Wo, at), $"remote verification {when}", "at", "verifiedAt");

        Assert.Matches(ZoneLabel, text);
        Assert.Equal("completed", await fx.DbStatusAsync(r.X.Org, r.Wo));
        var round = await R6aQa.CloseoutRowAsync(fx, r.X.Org, r.Wo);
        Assert.Equal("awaiting_verification", (string?)round["state"]);
        Assert.Null((string?)round["remote_at"]);
        Assert.Equal(0L, await R6aQa.CloseoutSignaturesAsync(fx, r.X.Org, r.Wo, "verifier"));
        Assert.True(await RefusalAuditsAsync(r.X.Org, r.Wo) > refusalsBefore, "the refused attempt is audited");
    }

    [Fact] // CO-2-AC3 / I-6: an order started with a safety-critical asset (stricter mode) keeps the mode when that asset line is removed: the removal is audited, the flag stays, completion still asks for a separate verifier
    public async Task CO2_AC3_GivenStartedInStricterMode_WhenSafetyAssetLineRemoved_ThenModeKept()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-co2-ac3");
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "co2mode", x.O.Org.SiteId);
        var wo = await R6aQa.InProgressAsync(fx, x, tec, x.TypeRoutinePm, [x.PlainAsset, x.SafetyAsset]);
        Assert.True((bool)(await R6aQa.OrderRowAsync(fx, x.Org, wo))["safety_flag"]!, "control: the order started in the stricter mode");
        var line = R5aQa.LineOf(await WoQa.ViewAsync(x.Admin, wo), x.SafetyAsset);

        await WoQa.OkAsync(await x.Admin.PostAsync($"{Wo}/{wo}/assets/{line}/remove", new { reason = "Boiler feed pump not part of this job" }), "remove the safety asset line");

        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.workorderasset.removed' AND entity_id = @l", ("l", line)));
        Assert.True((bool)(await R6aQa.OrderRowAsync(fx, x.Org, wo))["safety_flag"]!, "the mode set at start survives the removal");
        await R6aQa.CompleteOkAsync(tec.Client, wo, await R6aQa.CloseoutBodyForAsync(tec.Client, wo));
        var round = await R6aQa.CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("separate_verifier", (string?)round["verification_mode"]);
        Assert.Equal("awaiting_verification", (string?)round["state"]);
    }

    [Fact] // CO-2-AC4: adding then removing asset lines never lowers the mode; sending the lower mode directly (safety flag off on a started order) is refused with a stable code, the order is unchanged and the refusal is audited
    public async Task CO2_AC4_GivenStricterMode_WhenLinesAddedRemovedOrLowerModeSentDirectly_ThenRefusedAndUnchanged()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-co2-ac4");
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "co2low", x.O.Org.SiteId);
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "co2sup", x.O.Org.SiteId);
        var wo = await R6aQa.SafetyInProgressAsync(fx, x, tec);
        var added = await x.Admin.PostAsync($"{Wo}/{wo}/assets", new { assetId = x.PlainAsset });
        Assert.True(added.IsSuccessStatusCode, $"add a line: {(int)added.StatusCode} {await added.Content.ReadAsStringAsync()}");
        var view = await WoQa.ViewAsync(x.Admin, wo);
        await WoQa.OkAsync(await x.Admin.PostAsync($"{Wo}/{wo}/assets/{R5aQa.LineOf(view, x.PlainAsset)}/remove", new { reason = "Added by mistake" }), "remove added line");
        await WoQa.OkAsync(await x.Admin.PostAsync($"{Wo}/{wo}/assets/{R5aQa.LineOf(view, x.SafetyAsset)}/remove", new { reason = "Wrong pump" }), "remove safety line");
        Assert.True((bool)(await R6aQa.OrderRowAsync(fx, x.Org, wo))["safety_flag"]!, "lines added and removed never lower the mode");
        var before = await R5bQa.OrderRowAsync(fx, x.Org, wo);
        var refusals = await RefusalAuditsAsync(x.Org, wo);

        var res = await sup.Client.PostAsync($"{Wo}/{wo}/safety-flag", new { flag = false, reason = "Lower it", rowVersion = await R3bQa.RvAsync(sup.Client, wo) });

        Assert.True(res.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, $"direct lower mode: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        var code = (string?)(JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)?["code"];
        Assert.False(string.IsNullOrWhiteSpace(code), "a stable error code");
        Assert.Equal(before, await R5bQa.OrderRowAsync(fx, x.Org, wo));
        Assert.True(await RefusalAuditsAsync(x.Org, wo) > refusals, "the refusal is audited");
    }

    [Fact] // CO-2-AC5: a technician (no work_orders.verify_remote) gets 403, a supervisor at another site and organization B 404; no verification row
    public async Task CO2_AC5_GivenNoPermissionOtherSiteOrOrg_WhenVerifiedRemotely_Then403Or404AndNothingStored()
    {
        var r = await RemoteReadyAsync("r4b-co2-ac5");
        var b = await WoQa.SetupAsync(fx, "r4b-co2-ac5-b");
        var far = await R6aQa.SignerAsync(fx, r.X, "SUP", "co2far", r.X.S.Site2);
        var at = r.CompletedAt;

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await VerifyRemoteAtAsync(await fx.TechAsync(r.X.O), r.Wo, at));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await VerifyRemoteAtAsync(far.Client, r.Wo, at));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await VerifyRemoteAtAsync(b.Admin, r.Wo, at));

        Assert.Equal("awaiting_verification", (string?)(await R6aQa.CloseoutRowAsync(fx, r.X.Org, r.Wo))["state"]);
        Assert.Equal(0L, await R6aQa.CloseoutSignaturesAsync(fx, r.X.Org, r.Wo, "verifier"));
    }

    // ============================================================================ CO-3 signer role and execute at the order's site

    private const string SigStep = "Technician sign-off";

    private async Task<(WoQa.Ctx X, R4bQa.Person Tec, Guid Wo, Guid Step)> SignableAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await R4bQa.SignatureRulesAsync(fx, x, throttleCount: 10, throttleSeconds: 60, noticeCount: 10);
        var tec = await R4bQa.PersonAsync(fx, x, "TEC", "co3tec", false, x.O.Org.SiteId);
        var (t, _) = await R4bQa.TemplateAsync(x, "CO3 signoff " + key, [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", SigStep, meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start by the assignee");
        return (x, tec, wo, await R4aQa.StepIdAsync(x.Admin, wo, SigStep));
    }

    private static Task<HttpResponseMessage> SignAsRoleAsync(ApiClient c, Guid step, string? role, string? credential = null, string? pin = null) =>
        R4bQa.SignAsync(c, R4bQa.SignBody("work_order_step", step, credential: credential, pin: pin, signerRole: role));

    private Task<string> SignerRoleAsync(Guid org, Guid step) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(string_agg(signer_role, ','), '') FROM app.signature WHERE subject_id = @s", ("s", step)));

    [Fact] // CO-3-AC1 / K24: the technician signs the step and the body carries a different role (acknowledger): the stored signature and the workorders.signature.signed audit carry the role the server derived (completer); the client value is ignored
    public async Task CO3_AC1_GivenClientRoleInBody_WhenTechnicianSigns_ThenServerDerivedRoleStoredAndAudited()
    {
        var (x, tec, wo, step) = await SignableAsync("r4b-co3-ac1");

        var sig = await R4bQa.SignedAsync(await SignAsRoleAsync(tec.Client, step, "acknowledger"), "sign with a client role");

        Assert.Equal("completer", (string?)sig["signerRole"]);
        Assert.Equal("completer", await SignerRoleAsync(x.Org, step));
        var audit = await R4bQa.AuditTextAsync(fx, x.Org, R4bQa.Signed, wo);
        Assert.Contains("completer", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("acknowledger", audit, StringComparison.Ordinal);
    }

    [Fact] // CO-3-AC2: a technician claiming the verifier role (no work_orders.verify) is refused with a stable code; nothing stored; the refusal is audited without the credential
    public async Task CO3_AC2_GivenForgedRole_WhenSigning_ThenRefusedStableCodeNothingStoredAuditedWithoutCredential()
    {
        var (x, tec, _, step) = await SignableAsync("r4b-co3-ac2");
        const string sql = "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'workorders.signature.%' AND (entity_id = @s OR actor_id = @u)";
        var before = await fx.CountAsync(x.Org, sql, ("s", step), ("u", tec.Id));

        var res = await SignAsRoleAsync(tec.Client, step, "verifier", credential: fx.Password);

        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity, $"forged role: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.False(string.IsNullOrWhiteSpace((string?)(JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)?["code"]), "a stable error code");
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, x.Org, step));
        Assert.StartsWith("pending", await R4bQa.StepSignatureAsync(fx, x.Org, step), StringComparison.Ordinal);
        Assert.True(await fx.CountAsync(x.Org, sql, ("s", step), ("u", tec.Id)) > before, "the refusal is audited");
        var text = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | '), '')
            FROM audit.audit_event WHERE action LIKE 'workorders.signature.%' AND (entity_id = @s OR actor_id = @u)
            """, ("s", step), ("u", tec.Id)));
        Assert.DoesNotContain(fx.Password, text, StringComparison.Ordinal);
    }

    [Fact] // CO-3-AC3 / OBS-1: an assignee with work_orders.sign at Site A but work_orders.execute only at Site B is refused on Site A's order (nothing stored); once execute is granted at Site A the same request is accepted
    public async Task CO3_AC3_GivenExecuteOnlyAtOtherSite_WhenSigning_ThenRefusedUntilExecuteGrantedAtOrderSite()
    {
        var (x, _, wo, step) = await SignableAsync("r4b-co3-ac3");
        static object RoleBody(string name, string[] permissions) =>
            new { name = $"{name} {Guid.NewGuid():N}"[..28], description = "R1b QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null };
        var signRole = WoQa.Id(await Rb.CreatedAsync(await x.Admin.PostAsync("/api/v1/roles", RoleBody("QA co3 sign", ["work_orders.view", "work_orders.sign", "checklists.view"])), "sign role"));
        var execRole = WoQa.Id(await Rb.CreatedAsync(await x.Admin.PostAsync("/api/v1/roles", RoleBody("QA co3 exec", ["work_orders.view", "work_orders.execute"])), "execute role"));
        var email = $"co3split.{Guid.NewGuid():N}"[..24] + $"@{x.O.Org.Code}.test";
        var user = await fx.CreateUserWithRoleAsync(x.Org, "Sita Split " + Guid.NewGuid().ToString("N")[..4], email, signRole, [x.O.Org.SiteId]);
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/users/{user}/role-assignments", new { roleId = execRole, allSites = false, siteIds = new[] { x.S.Site2 }, reason = "Execute at Site B only" }));
        await R3bQa.AssignOkAsync(x.Admin, wo, [user], ack: true, reason: "QA set-up: execute site split");
        var client = await fx.SessionAsync(x.O.Org.Code, email);

        var refused = await SignAsRoleAsync(client, step, null);
        Assert.True(refused.StatusCode == HttpStatusCode.Forbidden, $"execute only at Site B: {(int)refused.StatusCode} {await refused.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, x.Org, step));

        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/users/{user}/role-assignments", new { roleId = execRole, allSites = false, siteIds = new[] { x.O.Org.SiteId }, reason = "Execute at Site A" }));
        await R4bQa.SignedAsync(await SignAsRoleAsync(client, step, null), "execute granted at the order's site");
        Assert.Equal(1L, await R4bQa.SignatureRowsAsync(fx, x.Org, step));
    }

    [Fact] // CO-3-AC4: a signer limited to another site and a technician of organization B get 404 with no hint; no signature row
    public async Task CO3_AC4_GivenOutOfSiteOrOtherOrgSigner_WhenSigning_Then404NoSignature()
    {
        var (x, _, _, step) = await SignableAsync("r4b-co3-ac4");
        var b = await WoQa.SetupAsync(fx, "r4b-co3-ac4-b");
        var far = await R4bQa.PersonAsync(fx, x, "TEC", "co3far", false, x.S.Site2);
        var other = await R4bQa.PersonAsync(fx, b, "TEC", "co3b", false);

        var res1 = await SignAsRoleAsync(far.Client, step, null);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, res1);
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await SignAsRoleAsync(other.Client, step, null));
        Assert.DoesNotContain(SigStep, await res1.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, x.Org, step));
    }

    [Fact] // CO-3-AC5 (sibling path): a badge holder with the PIN signer custom role on a shared device signs with the right PIN: accepted, role derived (completer), method pin; no new prompt
    public async Task CO3_AC5_GivenBadgeHolderOnSharedDevice_WhenSigningWithPin_ThenAcceptedWithDerivedRole()
    {
        const string pin = "2580";
        var x = await WoQa.SetupAsync(fx, "r4b-co3-ac5");
        await R4bQa.SignatureRulesAsync(fx, x, throttleCount: 5, throttleSeconds: 60, noticeCount: 50);
        var email = $"co3pin.{Guid.NewGuid():N}"[..21] + $"@{x.O.Org.Code}.test";
        var user = await fx.OperatorAsync(x.Org, "Otto Operator " + Guid.NewGuid().ToString("N")[..4], email);
        await fx.PasswordAsync(x.Org, user);
        await R5Labels.IssueBadgeAsync(x.Admin, user, pin);
        var role = WoQa.Id(await Rb.CreatedAsync(await x.Admin.PostAsync("/api/v1/roles", new
        {
            name = $"QA co3 pin {Guid.NewGuid():N}"[..28], description = "R1b QA PIN signer", sessionTimeoutOverrideMinutes = (int?)null,
            permissions = new[] { "work_orders.view", "work_orders.execute", "work_orders.sign", "checklists.view" }, rowVersion = (int?)null,
        }), "PIN signer role"));
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/users/{user}/role-assignments", new { roleId = role, allSites = true, siteIds = (Guid[]?)null, reason = "R1b QA PIN signer" }));
        var client = await SharedSessionAsync(x, email);
        var (t, _) = await R4bQa.TemplateAsync(x, "CO3 PIN sign-off", [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", "Operator sign-off", meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, user);
        await WoQa.OkAsync(await R4bQa.StartAsync(x.Admin, wo), "start");
        var step = await R4aQa.StepIdAsync(x.Admin, wo, "Operator sign-off");

        var sig = await R4bQa.SignedAsync(await SignAsRoleAsync(client, step, null, pin: pin), "right PIN on a shared device"); // Developer fix: the badge path sends no role (a claimed verifier role is refused by CO-3 AC2)

        Assert.Equal("pin", (string?)sig["authMethod"]);
        Assert.Equal("shared", (string?)sig["deviceClass"]);
        Assert.Equal("completer", (string?)sig["signerRole"]);
        Assert.Equal(1L, await R4bQa.SignatureRowsAsync(fx, x.Org, step));
    }

    /// <summary>A password sign-in declared on a shared device (D5) through the first MFA enrolment (the Gate4ReviewFixTests pattern).</summary>
    private async Task<ApiClient> SharedSessionAsync(WoQa.Ctx x, string email)
    {
        var c = new ApiClient(fx.Api);
        var body = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/sign-in", R4bQa.SignInBody(x, email, fx.Password, shared: true)));
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        var ticket = (string)body["ticket"]!;
        var start = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var stepMs = Totp.StepSeconds * 1000L;
        var into = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % stepMs;
        if (into > stepMs - 4000) await Task.Delay(TimeSpan.FromMilliseconds(stepMs - into + 500));
        var confirm = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/confirm",
            new { ticket, enrolmentId = (string)start["enrolmentId"]!, code = Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow)) }));
        Assert.True((bool)confirm["signedIn"]!);
        return c;
    }

    // ============================================================================ CO-4 AC1 ContactMailer failure log

    private sealed class FailingTransport : IMailTransport
    {
        public Task SendAsync(MailServer server, OutgoingMail mail, CancellationToken ct = default) =>
            throw new MailDeliveryException($"550 5.1.1 <{mail.ToAddress}>: Recipient address rejected: User unknown in virtual mailbox table");
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var structured = state is IEnumerable<KeyValuePair<string, object?>> kv ? string.Join(" ", kv.Select(p => $"{p.Key}={p.Value}")) : string.Empty;
            Lines.Add($"{logLevel}: {formatter(state, exception)} {structured} {exception}");
        }
    }

    [Fact] // CO-4-AC1 / CSE-17: a transport failing with a reply that contains the recipient address: ContactMailer answers "failed" and its log line carries the organization id and no email address and no SMTP reply text
    public async Task CO4_AC1_GivenTransportReplyWithAddress_WhenContactMailFails_ThenLogHasNoAddressAndNoReplyText()
    {
        var o = await R2.OrgAsync(fx, "r4b-co4-ac1");
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(await fx.AdminAsync(o), sink); // mail is configured, so the transport is reached
        var log = new ListLogger<ContactMailer>();
        const string address = "victim.person@example.test";

        var outcome = await fx.RunAsync(o.Org.OrgId, sp =>
            new ContactMailer(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<MailSettingsService>(), new FailingTransport(), log)
                .SendAsync(new ContactMail(address, "Vic Person", "Your request was received", "Thank you"), CancellationToken.None));

        Assert.Equal("failed", outcome);
        var text = string.Join("\n", log.Lines);
        Assert.NotEmpty(log.Lines);
        Assert.Contains(o.Org.OrgId.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain(address, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(new Regex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}"), text);
        Assert.DoesNotContain("Recipient address rejected", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("550 5.1.1", text, StringComparison.Ordinal);
    }

    // ============================================================================ CO-5 broke-in override and bulk change due date

    [Fact] // CO-5-AC1 (R7a F128 regression): a Planner (no work_orders.override) gets 403; a Supervisor with an empty reason gets 422 on reason; with a reason workorders.workorder.broke_in_overridden records old, new and reason
    public async Task CO5_AC1_GivenBrokeInValue_WhenPlannerThenSupervisorOverride_Then403Then422ThenAudited()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-co5-ac1");
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved");
        await R7aQa.SetBrokeInAsync(fx, wo, true);
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "co5pln");
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "co5sup");

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await R7aQa.BrokeInAsync(planner.Client, wo, false, "Planner says it was planned"));
        await WoQa.FieldErrorAsync(await R7aQa.BrokeInAsync(sup.Client, wo, false, ""), "reason", "supervisor without a reason");
        Assert.Equal(0L, await R6bQa.AuditAsync(fx, x.Org, R7aQa.BrokeInOverridden, wo));

        await WoQa.OkAsync(await R7aQa.BrokeInAsync(sup.Client, wo, false, "Planned in last week's schedule review"), "override with reason");

        Assert.Equal(1L, await R6bQa.AuditAsync(fx, x.Org, R7aQa.BrokeInOverridden, wo));
        var text = await R6bQa.AuditTextAsync(fx, x.Org, R7aQa.BrokeInOverridden, wo);
        Assert.Contains("Planned in last week's schedule review", text, StringComparison.Ordinal);
        Assert.Contains("true", text, StringComparison.Ordinal);
        Assert.Contains("false", text, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u", ("a", R7aQa.BrokeInOverridden), ("u", sup.Id)));
    }

    private static object DueParams(string? dueDate, string? reason) => new Dictionary<string, object?> { ["dueDate"] = dueDate, ["reason"] = reason };

    private Task<string?> DueAsync(Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, "SELECT due_date::text FROM app.work_order WHERE id = @w", ("w", wo)));

    private Task<long> FieldChangedAsync(Guid org, Guid wo) => R6bQa.AuditAsync(fx, org, "workorders.workorder.field_changed", wo);

    [Fact] // CO-5-AC2 / K22: a Planner selects 4 open and 2 closed orders at Site A and sets a new due date with a reason: 4 applied, 2 refused per row with a code and reason; each applied order writes the update audit with old date, new date and reason; nothing hides the applied rows
    public async Task CO5_AC2_GivenOpenAndClosedOrders_WhenBulkDueDateChanged_ThenPerRowResultsAndAuditPerAppliedOrder()
    {
        const string key = "r4b-co5-ac2";
        var x = await WoQa.SetupAsync(fx, key);
        var today = await fx.TodayAsync(x.Org);
        var oldDue = today.AddDays(5);
        var newDue = today.AddDays(30);
        var open = new List<Guid>();
        for (var i = 0; i < 4; i++) open.Add((await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: $"Bulk due {i}", type: x.TypeRoutinePm, dueDate: oldDue))).Id);
        var closed = new List<Guid> { (await R6bQa.ClosedAsync(fx, key)).Wo, (await R6bQa.ClosedAsync(fx, key)).Wo };
        var closedDue = new List<string?>();
        foreach (var c in closed) closedDue.Add(await DueAsync(x.Org, c));
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "co5bulk");

        var bulk = await R7aQa.BulkOkAsync(planner.Client, "change_due_date", [.. open, .. closed], DueParams(Day(newDue), "Shutdown moved to month end"));

        Assert.Equal(6, R7aQa.Results(bulk).Length);
        Assert.Equal(open.Order(), R7aQa.Applied(bulk).Order());
        Assert.Equal(closed.Order(), R7aQa.RefusedIds(bulk).Order());
        for (var i = 0; i < closed.Count; i++)
        {
            var row = R7aQa.ResultOf(bulk, closed[i]);
            Assert.False(string.IsNullOrWhiteSpace((string?)row["reason"]), "a closed order is refused with a reason");
            Assert.False(string.IsNullOrWhiteSpace((string?)row["code"]), "a closed order is refused with a code");
            Assert.Equal(closedDue[i], await DueAsync(x.Org, closed[i]));
            Assert.Equal(0L, await FieldChangedAsync(x.Org, closed[i]));
        }

        foreach (var id in open)
        {
            Assert.Equal(Day(newDue), await DueAsync(x.Org, id));
            Assert.Equal(1L, await FieldChangedAsync(x.Org, id));
            var text = await R6bQa.AuditTextAsync(fx, x.Org, "workorders.workorder.field_changed", id);
            Assert.Contains(Day(oldDue), text, StringComparison.Ordinal);
            Assert.Contains(Day(newDue), text, StringComparison.Ordinal);
            Assert.Contains("Shutdown moved to month end", text, StringComparison.Ordinal);
        }
    }

    [Theory] // CO-5-AC3: an empty date, an impossible date (31 April) or no reason is refused 422 before any change; nothing changes, no audit
    [InlineData("no_date")]
    [InlineData("impossible_date")]
    [InlineData("no_reason")]
    public async Task CO5_AC3_GivenMalformedInput_WhenBulkDueDateChanged_Then422AndNothingChanged(string shape)
    {
        var x = await WoQa.SetupAsync(fx, "r4b-co5-ac3");
        var oldDue = (await fx.TodayAsync(x.Org)).AddDays(5);
        var ids = new List<Guid>();
        for (var i = 0; i < 2; i++) ids.Add((await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: $"Bulk bad {shape} {i}", type: x.TypeRoutinePm, dueDate: oldDue))).Id);
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "co5bad");
        var (p, field) = shape switch
        {
            "no_date" => (DueParams(null, "Shutdown moved"), "dueDate"),
            "impossible_date" => (DueParams($"{oldDue.Year + 1}-04-31", "Shutdown moved"), "dueDate"),
            _ => (DueParams(Day(oldDue.AddDays(20)), null), "reason"),
        };

        await FieldErrorAsync(await R7aQa.BulkAsync(planner.Client, "change_due_date", ids, p), $"bulk {shape}", field);

        foreach (var id in ids)
        {
            Assert.Equal(Day(oldDue), await DueAsync(x.Org, id));
            Assert.Equal(0L, await FieldChangedAsync(x.Org, id));
        }
    }

    [Fact] // CO-5-AC5: ids of an order at a site outside the Planner's sites and of organization B are refused in the result list as not found with the same reason (no hint); the in-scope order changes; a Technician (no work_orders.edit) is refused 403 on the whole call
    public async Task CO5_AC5_GivenOutOfSiteAndOtherOrgIds_WhenBulkDueDateChanged_ThenNotFoundRowsAndInScopeApplied()
    {
        var x = await WoQa.SetupAsync(fx, "r4b-co5-ac5");
        var b = await WoQa.SetupAsync(fx, "r4b-co5-ac5-b");
        var oldDue = (await fx.TodayAsync(x.Org)).AddDays(5);
        var newDue = oldDue.AddDays(10);
        var mine = (await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: "Bulk in scope", type: x.TypeRoutinePm, dueDate: oldDue))).Id;
        var site2 = (await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: "Bulk site 2", type: x.TypeRoutinePm, location: x.S.Site2Room, assets: [x.Site2Asset], dueDate: oldDue))).Id;
        var foreign = (await WoQa.OrderInAsync(fx, b, "approved", WoQa.NewWo(b, title: "Bulk org B", type: b.TypeRoutinePm, dueDate: oldDue))).Id;
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "co5site", x.O.Org.SiteId);

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await R7aQa.BulkAsync(await fx.TechAsync(x.O), "change_due_date", [mine], DueParams(Day(newDue), "Tech tries")));
        var bulk = await R7aQa.BulkOkAsync(planner.Client, "change_due_date", [mine, site2, foreign], DueParams(Day(newDue), "Contractor rebooked"));

        Assert.Equal(new[] { mine }, R7aQa.Applied(bulk));
        var a = R7aQa.ResultOf(bulk, site2);
        var c = R7aQa.ResultOf(bulk, foreign);
        Assert.Equal("refused", (string?)a["outcome"]);
        Assert.Equal("refused", (string?)c["outcome"]);
        Assert.Equal("not_found", (string?)a["code"]);
        Assert.Equal("not_found", (string?)c["code"]);
        Assert.Equal((string?)a["reason"], (string?)c["reason"]); // the same answer for both: no hint of existence
        Assert.Equal(Day(newDue), await DueAsync(x.Org, mine));
        Assert.Equal(Day(oldDue), await DueAsync(x.Org, site2));
        Assert.Equal(Day(oldDue), await DueAsync(b.Org, foreign));
    }
}
