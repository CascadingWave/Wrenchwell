using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2b (QA, red first): SAF-48 the confined-space lifecycle (planner duration, cancel authority with the administer override, at-cancel
/// entries written before the status change in one transaction, print model and QR label, retention stamped at cancel, expired -> cancelled
/// including on a closed work order: S37, F526, F668), F525 (the work-order permit path has the same create and cancel rules) and F502 (a
/// non-person issue, sign or cancel is refused 403 regulated_action_person_only with one refusal row). Contract: R12PermitSupport.cs M1 to M7.
/// Instants of the permit are the database clock; durations are compared by difference. Synthetic data only.
/// </summary>
public sealed class R2PermitLifecycleTests(TestDatabase fx)
{
    // ============================================================================ AC1 duration

    [Fact] // SAF-48-AC1: Luis prepares P-0021 with requestedDurationMinutes 240 (duration_set_by Luis, duration_set_at the database clock, workorders.permit.duration_set); Dana signs: current, expires_at = issued_at + 240 minutes (not the template's 480), issued_at the database clock
    public async Task SAF48_AC1_GivenPlannerDuration_WhenSigned_ThenEndIsIssuePlusDuration()
    {
        var w = await WorldAsync(fx, "l-ac1");
        var v1 = await PublishedAsync(fx, w, Cse);
        var db = await DbNowAsync(fx);
        var p = await CseAsync(w, v1, "P-0021", duration: 240);
        var row = await RowAsync(fx, w.X.Org, p);
        Assert.Equal(240, (int?)row["requested_duration_minutes"]);
        Assert.Equal(w.Luis.Id.ToString(), (string?)row["duration_set_by"]);
        R12Rec.IsDbClock(Ts(row, "duration_set_at"), db, Now, "duration_set_at");
        Assert.Equal(1L, await AuditNamingAsync(fx, w.X.Org, DurationSet, p));

        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), "Dana signs slot 1");
        row = await RowAsync(fx, w.X.Org, p);
        Assert.Equal("current", (string?)row["status"]);
        R12Rec.IsDbClock(Ts(row, "issued_at"), await DbNowAsync(fx), Now, "issued_at");
        Assert.Equal(TimeSpan.FromMinutes(240), Ts(row, "expires_at")!.Value - Ts(row, "issued_at")!.Value);
    }

    [Fact] // SAF-48-AC1 negative: 600 minutes (template max 480) is 422 permit_duration_exceeds_template and no row; no duration on a duration_required template is 422 naming requestedDurationMinutes; 480 (the maximum) is accepted
    public async Task SAF48_AC1_GivenDurationOverMax_WhenCreated_Then422NoRow()
    {
        var w = await WorldAsync(fx, "l-ac1n");
        var v1 = await PublishedAsync(fx, w, Cse);
        await R9Calc.RefusedAsync(await CreateAsync(w.Luis.Client, PermitBody(v1, "asset", w.Tank, "P-0022", CseValues(w), 600)), 422, DurationExceeds, null, "600 minutes");
        await R9Calc.RefusedAsync(await CreateAsync(w.Luis.Client, PermitBody(v1, "asset", w.Tank, "P-0022", CseValues(w))), 422, "requestedDurationMinutes", null, "no duration");
        Assert.Equal(0L, await PermitsNumberedAsync(fx, w.X.Org, "P-0022"));
        await CseAsync(w, v1, "P-0023", duration: 480);
    }

    [Fact] // SAF-48-AC1 / F525: the work-order path refuses 600 minutes with the same 422 permit_duration_exceeds_template and stores 240 with duration_set_by
    public async Task SAF48_AC1_F525_GivenWorkOrderPath_WhenDurationOverMax_ThenSameRefusal()
    {
        var w = await WorldAsync(fx, "l-ac1w");
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        await R9Calc.RefusedAsync(await WoAddAsync(w.Luis.Client, wo, v1, "P-0024", CseValues(w), 600), 422, DurationExceeds, null, "work-order path, 600 minutes");
        Assert.Equal(0L, await PermitsNumberedAsync(fx, w.X.Org, "P-0024"));
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, v1, "P-0025", CseValues(w), 240), "work-order path, 240 minutes"));
        Assert.Equal(w.Luis.Id.ToString(), (string?)(await RowAsync(fx, w.X.Org, p))["duration_set_by"]);
    }

    [Fact] // SAF-48 design (d): before activation a PUT changing the duration by a user with execute records the new setter; after activation the duration is fixed (409 permit_duration_fixed)
    public async Task SAF48_AC1_GivenDurationChange_WhenPendingThenCurrent_ThenSetterThenFixed()
    {
        var w = await WorldAsync(fx, "l-ac1d");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CseAsync(w, v1, "P-0026");
        var view = await GetAsync(w.Dana.Client, p);
        await R9Calc.OkAsync(await PutAsync(w.Dana.Client, p, new Dictionary<string, object?>
        {
            ["fieldValues"] = CseValues(w), ["requestedDurationMinutes"] = 300, ["rowVersion"] = (int)view["rowVersion"]!,
        }), "Dana changes the duration before activation");
        var row = await RowAsync(fx, w.X.Org, p);
        Assert.Equal(300, (int?)row["requested_duration_minutes"]);
        Assert.Equal(w.Dana.Id.ToString(), (string?)row["duration_set_by"]);

        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), "Dana signs");
        view = await GetAsync(w.Dana.Client, p);
        await R9Calc.RefusedAsync(await PutAsync(w.Dana.Client, p, new Dictionary<string, object?> { ["requestedDurationMinutes"] = 420, ["rowVersion"] = (int)view["rowVersion"]! }),
            409, DurationFixed, null, "a longer duration after activation");
        Assert.Equal(300, (int?)(await RowAsync(fx, w.X.Org, p))["requested_duration_minutes"]);
    }

    // ============================================================================ AC2 cancel authority

    [Fact] // SAF-48-AC2: Pat (execute only) cancels: 403 permit_cancel_not_authorized with the text; Mei (permits.administer) without overrideReason: 422 override_reason_required; with it: cancelled, cancel_authority_basis administer, the override reason stored, workorders.permit.cancel_authority_override written
    public async Task SAF48_AC2_GivenCancelAuthority_WhenPatThenMei_ThenRefusedThenOverride()
    {
        var w = await WorldAsync(fx, "l-ac2");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0021");
        await R9Calc.RefusedAsync(await CancelAsync(w.Pat.Client, p, "Done"), 403, CancelNotAuthorized, "Only the entry supervisor or a permit administrator can cancel this permit", "Pat cancels");
        await R9Calc.RefusedAsync(await CancelAsync(w.Luis.Client, p, "Done"), 403, CancelNotAuthorized, null, "Luis (edit, no role) cancels");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));

        // Mei holds the entry_supervisor role in this world; a plain administrator stands for "permits.administer, no role" here
        var admin = await R4P.PersonAsync(fx, w.X, "Mina", [w.X.South], "work_orders.view", "work_orders.execute", "permits.administer");
        await R9Calc.RefusedAsync(await CancelAsync(admin.Client, p, "Work done, supervisor off shift"), 422, OverrideRequired, null, "administer without an override reason");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
        await R9Calc.OkAsync(await CancelAsync(admin.Client, p, "Work done, supervisor off shift", overrideReason: "Dana Reyes off shift since 17:00, lead confirmed space is clear"), "administer with an override reason");
        var row = await RowAsync(fx, w.X.Org, p);
        Assert.Equal("cancelled", (string?)row["status"]);
        Assert.Equal("administer", (string?)row["cancel_authority_basis"]);
        Assert.Equal("Dana Reyes off shift since 17:00, lead confirmed space is clear", (string?)row["cancel_override_reason"]);
        Assert.Equal(1L, await AuditNamingAsync(fx, w.X.Org, AuthorityOverride, p));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, Cancelled, p));
    }

    [Fact] // SAF-48-AC2 control: Dana (the template's cancel_signer_role entry_supervisor at Plant 1) cancels with basis role, no override row
    public async Task SAF48_AC2_GivenRoleHolder_WhenCancels_ThenBasisRole()
    {
        var w = await WorldAsync(fx, "l-ac2r");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0021");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Work complete"), "Dana cancels");
        Assert.Equal("role", (string?)(await RowAsync(fx, w.X.Org, p))["cancel_authority_basis"]);
        Assert.Equal(0L, await AuditNamingAsync(fx, w.X.Org, AuthorityOverride, p));
    }

    [Fact] // SAF-48-AC2 / F525: the work-order cancel route (PUT /work-orders/{id}/permits/{permitId} status cancelled, used by the web safety panel) refuses Pat 403 permit_cancel_not_authorized and the administrator without an override 422 override_reason_required; with the override it cancels with basis administer
    public async Task SAF48_AC2_F525_GivenWorkOrderCancelRoute_WhenNotAuthorized_ThenSameRules()
    {
        var w = await WorldAsync(fx, "l-ac2w");
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, v1, "P-0027", CseValues(w), 240), "work-order permit"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), "Dana signs");
        await R9Calc.RefusedAsync(await WoCancelAsync(fx, w.X.Org, w.Pat.Client, wo, p, "Done"), 403, CancelNotAuthorized, null, "Pat cancels on the work-order route");
        var admin = await R4P.PersonAsync(fx, w.X, "Mina", [w.X.South], "work_orders.view", "work_orders.execute", "permits.administer");
        await R9Calc.RefusedAsync(await WoCancelAsync(fx, w.X.Org, admin.Client, wo, p, "Done"), 422, OverrideRequired, null, "administer without an override (work-order route)");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
        await R9Calc.OkAsync(await WoCancelAsync(fx, w.X.Org, admin.Client, wo, p, "Done", "Supervisor off shift, lead confirmed the space is clear"), "with an override");
        Assert.Equal("administer", (string?)(await RowAsync(fx, w.X.Org, p))["cancel_authority_basis"]);
    }

    // ============================================================================ AC3 problems at cancel, retention

    [Fact] // SAF-48-AC3: Dana cancels P-0021 with reason "Work complete" and problems_noted: cancelled, cancelled_at the database clock, one permit_field_entry for problems_noted written before the status change, workorders.permit.cancelled once, retain-until = cancel day + 12 months
    public async Task SAF48_AC3_GivenProblemsAtCancel_WhenCancelled_ThenEntryCancelledStamped()
    {
        var w = await WorldAsync(fx, "l-ac3");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0021");
        var db = await DbNowAsync(fx);
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Work complete",
            [EntryBody("problems_noted", "Atmosphere alarm at 09:20, entrants exited, retested clear")]), "Dana cancels with a problem");
        var row = await RowAsync(fx, w.X.Org, p);
        Assert.Equal("cancelled", (string?)row["status"]);
        var cancelledAt = Ts(row, "cancelled_at");
        R12Rec.IsDbClock(cancelledAt, db, Now, "cancelled_at");
        Assert.Equal(1L, await EntryCountAsync(fx, w.X.Org, p, "problems_noted"));
        Assert.True(await EnteredAtAsync(fx, w.X.Org, p, "problems_noted", 1) <= cancelledAt, "the at-cancel entry is written before the status change");
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, Cancelled, p));
        // Run 12 R2c (disclosed amendment, F683): the stamp names the template's own record type of the pack (R12PermitR2cSupport.cs N10)
        // instead of subject_permit; the same period is asserted
        Assert.Equal([$"{w.Pack}_permit_{Cse}|{SiteDay(cancelledAt!.Value).AddMonths(12):yyyy-MM-dd}"], await StampsAsync(fx, w.X.Org, p));
    }

    [Fact] // spec 2.2 / 5: a required post_sign field (an administrator's template) empty at cancel is 422 permit_field_required_at_cancel naming it; nothing changes; given in the cancel body it cancels
    public async Task SAF48_AC3_GivenRequiredAtCancelMissing_WhenCancelled_Then422()
    {
        var w = await WorldAsync(fx, "l-ac3r");
        var (template, _) = await R5.TemplateAsync(w.X.AdminA, "Tank cleaning permit");
        var body = R5.VersionBody(480, [new { slotNo = 1, meaning = "Issued", signerRole = (string?)null, required = true, roleCode = RoleEntrySupervisor }],
            fields: [new { key = "area", label = "Area", type = "text", required = true }, new { key = "clearance_reading", label = "Clearance reading", type = "text", required = true, postSign = true }]);
        body["cancelSignerRole"] = RoleEntrySupervisor;
        var version = await R5.PublishedVersionAsync(w.X.AdminA, template, body);
        var p = await CreateOkAsync(w.Luis.Client, PermitBody(version, "asset", w.Tank, "P-0028", new Dictionary<string, object?> { ["area"] = "Tank T-4" }), "prepare P-0028");
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), "Dana signs");
        await R9Calc.RefusedAsync(await CancelAsync(w.Dana.Client, p, "Cleaning complete"), 422, FieldRequiredAtCancel, "Clearance reading", "cancel without the reading");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
        Assert.Equal(0L, await AuditAsync(fx, w.X.Org, Cancelled, p));
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Cleaning complete", [EntryBody("clearance_reading", "LEL 0, O2 20.9")]), "cancel with the reading");
        Assert.Equal(1L, await EntryCountAsync(fx, w.X.Org, p, "clearance_reading"));
    }

    // ============================================================================ AC4 expired -> cancelled

    [Fact] // SAF-48-AC4 / S37: P-0022 past its end is marked expired by the expiry job; Dana cancels "Forgot to close": cancelled with cancelled_at, expired_at kept; a second cancel is 409 permit_already_closed
    public async Task SAF48_AC4_GivenExpiredPermit_WhenCancelled_ThenCancelledThenAlreadyClosed()
    {
        var w = await WorldAsync(fx, "l-ac4");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0022");
        await DbTimesAsync(fx, w.X.Org, p, -241, -1);
        await R5.PermitExpiryAsync(w.X.Org, R5.Chi(2027, 3, 3, 12, 1));
        Assert.Equal("expired", await StatusAsync(fx, w.X.Org, p));
        Assert.Equal("expired", R9Calc.S(await GetAsync(w.Dana.Client, p), "status"));

        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Forgot to close"), "Dana cancels the expired permit");
        var row = await RowAsync(fx, w.X.Org, p);
        Assert.Equal("cancelled", (string?)row["status"]);
        Assert.NotNull(Ts(row, "cancelled_at"));
        Assert.NotNull(Ts(row, "expired_at"));
        await R9Calc.RefusedAsync(await CancelAsync(w.Dana.Client, p, "Again"), 409, AlreadyClosed, null, "a second cancel");
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, Cancelled, p));
    }

    [Fact] // F526 / F668 / S37: a current permit of a CLOSED work order is marked expired by the expiry job and then cancelled (the one transition the seal lets through); an entry or a field change on that permit stays refused and nothing else of the order changes
    public async Task SAF48_AC4_F526_GivenClosedOrder_WhenExpiredThenCancelled_ThenOnlyThatTransition()
    {
        var w = await WorldAsync(fx, "l-ac4c");
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, v1, "P-0029", CseValues(w), 240), "work-order permit"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), "Dana signs");
        await DbTimesAsync(fx, w.X.Org, p, -241, -1);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = 'closed' WHERE id = @w", ("w", wo)); // test setup: the order closed (sealed)

        await R5.PermitExpiryAsync(w.X.Org, R5.Chi(2027, 3, 3, 12, 1));
        Assert.Equal("expired", await StatusAsync(fx, w.X.Org, p));
        Assert.True(!(await EntryAsync(w.Dana.Client, p, EntryBody("problems_noted", "Late note"))).IsSuccessStatusCode, "no entry on a sealed order's expired permit");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Forgot to close before the order closed"), "Dana cancels the expired permit of the closed order");
        Assert.Equal("cancelled", await StatusAsync(fx, w.X.Org, p));
        Assert.Equal("closed", await fx.DbStatusAsync(w.X.Org, wo));
        Assert.Equal(0L, await EntryCountAsync(fx, w.X.Org, p));
    }

    // ============================================================================ AC5 print and QR

    [Fact] // SAF-48-AC5: GET /permits/{id}/print answers the print model (template name, version, every field, the entries, the signatures with signer and time, the end in America/Chicago, QR target /permits/{id}) and writes workorders.permit.printed once per print; GET /labels/permits/{id} answers the label
    public async Task SAF48_AC5_GivenCancelledPermit_WhenPrinted_ThenModelAndAudited()
    {
        var w = await WorldAsync(fx, "l-ac5");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0021");
        await R12Rec.CreatedAsync(await EntryAsync(w.Pat.Client, p, EntryBody("test_results", "O2 20.9 percent, LEL 0", "J.M.")), "a test result");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Work complete"), "Dana cancels");

        var res = await w.Dana.Client.GetAsync($"{Permits}/{p}/print");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"print: {(int)res.StatusCode} {text}");
        var model = JsonNode.Parse(text)!.AsObject();
        Assert.Equal($"/permits/{p}", R9Calc.S(model, "qrTarget"));
        foreach (var t in new[] { "Authorized entrants", "R. Diaz, K. Holt", "O2 20.9 percent, LEL 0", "J.M.", w.Dana.Name })
            Assert.True(text.Contains(t, StringComparison.Ordinal), $"the print model carries \"{t}\": {text}");
        var expires = Ts(await RowAsync(fx, w.X.Org, p), "expires_at")!.Value;
        Assert.True(text.Contains(LocalText(expires), StringComparison.Ordinal), $"the authorized end in site time ({LocalText(expires)}): {text}");
        Assert.Equal(1L, await AuditNamingAsync(fx, w.X.Org, Printed, p));
        await R9Calc.OkAsync(await w.Pat.Client.GetAsync($"{Permits}/{p}/print"), "a second print");
        Assert.Equal(2L, await AuditNamingAsync(fx, w.X.Org, Printed, p));

        var label = await w.Dana.Client.GetAsync($"{R12Prm.Labels}/{p}");
        Assert.True(label.StatusCode == HttpStatusCode.OK && (await label.Content.ReadAsByteArrayAsync()).Length > 0, $"the QR label: {(int)label.StatusCode}");
    }

    [Fact] // SAF-48-AC5: a Bravo user scanning the QR link and an Alpha user outside Plant 1 get 404 with the unknown-id body for the print, the label and the live view; no printed row; NC1 an Alpha user at Plant 1 opens the link (200)
    public async Task SAF48_AC5_GivenOutsiders_WhenPrintOrLabel_Then404()
    {
        var w = await WorldAsync(fx, "l-ac5i");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0021");
        var b = await BravoAsync(fx, "l-ac5i");
        var outsider = await R4P.PersonAsync(fx, w.X, "Olga", [w.X.Main], "work_orders.view");
        foreach (var (c, who) in new[] { (b.AdminA, "Bravo"), (outsider.Client, "outsider") })
        {
            var unknown = await R5.NotFoundAsync(await c.GetAsync($"{Permits}/{Guid.CreateVersion7()}/print"), $"{who} prints an unknown id");
            Assert.Equal(unknown, await R5.NotFoundAsync(await c.GetAsync($"{Permits}/{p}/print"), $"{who} prints P-0021"));
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"{R12Prm.Labels}/{p}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"{Permits}/{p}")).StatusCode);
        }

        Assert.Equal(0L, await AuditNamingAsync(fx, w.X.Org, Printed, p));
        await GetAsync(w.Pat.Client, p); // NC1
    }

    // ============================================================================ AC6 audit in the same transaction

    [Fact] // SAF-48-AC6: with workorders.permit.cancelled refused for P-0021, Dana's cancel with a problems entry fails: status stays current, no permit_field_entry, no retention stamp
    public async Task SAF48_AC6_GivenAuditFails_WhenCancelled_ThenNothingChanged()
    {
        var w = await WorldAsync(fx, "l-ac6");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0021");
        var res = await WithAuditRefusedForAsync(fx, w.X.Org, Cancelled, p, () => CancelAsync(w.Dana.Client, p, "Work complete", [EntryBody("problems_noted", "Alarm at 09:20")]));
        Assert.False(res.IsSuccessStatusCode, "the cancel fails with its audit row");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
        Assert.Equal(0L, await EntryCountAsync(fx, w.X.Org, p));
        Assert.Empty(await StampsAsync(fx, w.X.Org, p));
    }

    // ============================================================================ AC7 concurrency and replay

    [Fact] // SAF-48-AC7: two cancels of P-0021 in the same second with different operation ids: exactly one succeeds, the other 409 permit_already_closed; one workorders.permit.cancelled row
    public async Task SAF48_AC7_GivenConcurrentCancels_WhenProcessed_ThenOneWins()
    {
        var w = await WorldAsync(fx, "l-ac7");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0021");
        var results = await Task.WhenAll(CancelAsync(w.Dana.Client, p, "Work complete"), CancelAsync(w.Mei.Client, p, "Work complete"));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        var loser = results.Single(r => r.StatusCode != HttpStatusCode.OK);
        await R9Calc.RefusedAsync(loser, 409, AlreadyClosed, null, "the losing cancel");
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, Cancelled, p));
    }

    [Fact] // SAF-48 / A-replay: the same cancel sent twice with one operation id answers the first result and writes one cancelled row and one at-cancel entry
    public async Task SAF48_AC7_GivenSameOperationId_WhenCancelReplayed_ThenOnce()
    {
        var w = await WorldAsync(fx, "l-ac7r");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0021");
        var op = Guid.CreateVersion7().ToString();
        object[] entries = [EntryBody("problems_noted", "None")];
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Work complete", entries, op: op), "cancel");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Work complete", entries, op: op), "replay");
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, Cancelled, p));
        Assert.Equal(1L, await EntryCountAsync(fx, w.X.Org, p));
    }

    // ============================================================================ F502 person only

    [Fact] // F502 / S27 / spec 8: an AI account, a rule, an API service account, a system job, an import (job or user with source import_batch) and a sync replay cancelling P-0021 are each refused 403 regulated_action_person_only with exactly ONE records.regulatedaction.refused row; the permit stays current
    public async Task F502_GivenNonPersons_WhenCancelling_ThenPersonOnlyOneRowEach()
    {
        var w = await WorldAsync(fx, "l-f502c");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0021");
        _ = ServiceTypes;
        foreach (var (kind, source, dbKind) in R12Rec.NonPersons())
        {
            var actor = kind == ActorKind.User ? w.Dana.Id : kind == ActorKind.SystemJob ? SystemActor.Id : Guid.CreateVersion7();
            var seq = await R12Rec.SeqAsync(fx, w.X.Org);
            if (kind == ActorKind.ServiceAccount)
            {
                // Run 12 Gate 4 (disclosed amendment, F1076): under F1064 (the F880 order) the permit is loaded under site visibility first and a
                // service account is site-evaluated; this random service account sees no site, so it gets exactly the unknown-id answer and no
                // audit row (as F905); the AI, rule, system job, import and sync callers keep the person-only 403 with one refusal row
                var unknown = await R12Rec.InvokeAsync(w.X.Org, kind, actor, source, "PermitService", "CancelAsync", new { reason = "Machine close" }, [Guid.CreateVersion7()]);
                seq = await R12Rec.SeqAsync(fx, w.X.Org);
                var hidden = await R12Rec.InvokeAsync(w.X.Org, kind, actor, source, "PermitService", "CancelAsync", new { reason = "Machine close" }, [p]);
                Assert.True(hidden is not null && unknown is not null, $"both refused: {R12Rec.Show(hidden)} / {R12Rec.Show(unknown)}");
                Assert.Equal(R12Rec.Show(unknown), R12Rec.Show(hidden));
                Assert.Empty(await R12Rec.AuditSinceAsync(fx, w.X.Org, seq));
                continue;
            }

            var ex = await R12Rec.InvokeAsync(w.X.Org, kind, actor, source, "PermitService", "CancelAsync", new { reason = "Machine close" }, [p]);
            Assert.True(R12Rec.IsPersonOnly(ex), $"{kind}/{source} cancels: " + R12Rec.Show(ex));
            await R12Rec.OneRefusalAsync(fx, w.X.Org, seq, dbKind, $"{kind}/{source} cancels", "permit");
        }

        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
    }

    [Fact] // F502: an AI account issuing (creating) a permit, a rule signing slot 1 and an AI account cancelling through the work-order path are refused 403 regulated_action_person_only, one refusal row each; no permit, no signature, no cancel
    public async Task F502_GivenNonPersons_WhenIssueSignOrWorkOrderCancel_ThenPersonOnly()
    {
        var w = await WorldAsync(fx, "l-f502i");
        var v1 = await PublishedAsync(fx, w, Cse);
        _ = ServiceTypes;
        var seq = await R12Rec.SeqAsync(fx, w.X.Org);
        var create = await R12Rec.InvokeAsync(w.X.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "PermitService", "CreateAsync",
            PermitBody(v1, "asset", w.Tank, "P-AI1", CseValues(w), 240));
        Assert.True(R12Rec.IsPersonOnly(create), "AI issues a permit: " + R12Rec.Show(create));
        await R12Rec.OneRefusalAsync(fx, w.X.Org, seq, "ai", "AI issues", "permit");
        Assert.Equal(0L, await PermitsNumberedAsync(fx, w.X.Org, "P-AI1"));

        var pending = await CseAsync(w, v1, "P-0030");
        seq = await R12Rec.SeqAsync(fx, w.X.Org);
        var sign = await R12Rec.InvokeAsync(w.X.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "PermitService", "SignSlotAsync", new { rowVersion = 1 }, [pending], 1);
        Assert.True(R12Rec.IsPersonOnly(sign), "a rule signs slot 1: " + R12Rec.Show(sign));
        await R12Rec.OneRefusalAsync(fx, w.X.Org, seq, "rule", "a rule signs", "permit");
        Assert.Equal(0L, await SignaturesAsync(fx, w.X.Org, pending));

        var wo = await OrderAsync(fx, w, w.Tank);
        var onOrder = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, v1, "P-0031", CseValues(w), 240), "work-order permit"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, onOrder, 1), "Dana signs");
        seq = await R12Rec.SeqAsync(fx, w.X.Org);
        var woCancel = await R12Rec.InvokeAsync(w.X.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "WorkOrderService", "UpdatePermitAsync",
            new { status = "cancelled", reason = "AI closes" }, [wo, onOrder]);
        Assert.True(R12Rec.IsPersonOnly(woCancel), "AI cancels on the work-order path: " + R12Rec.Show(woCancel));
        await R12Rec.OneRefusalAsync(fx, w.X.Org, seq, "ai", "AI cancels (work-order path)", "permit");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, onOrder));
    }
}
