using System.Text.Json.Nodes;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4a, the push channel on the notification service. RED FIRST, authored before the Developer builds it.
/// Covers: PLT-27-R8-AC2 (payload minimisation, wo_number mode), PLT-27-R8-AC3 as AMENDED by K8-45 (push defers to the
/// quiet-hours end with delivery log 'deferred'; emergency overrides; the shipped in-app deferral is NOT asserted here),
/// PLT-27-R8-AC4 + K8-46 (claim-send-record: an Accepted push is never re-sent, a 'sending' push past its lease is never
/// reclaimed, OutboxDelivery never takes a push row down the email branch), WOM-33-R8-AC1/AC4 + R8-46 (push only with the
/// organization enabled AND a live registration), K8-53 (push suppressed outside production like email; fake provider
/// only), the provider answers (InvalidToken invalidates the registration, RetryLater retries) and the Run 6 lesson (the
/// job evaluates the recipient's access: a deactivated person gets no push).
/// Contract: R8Push P1, P3, P10, P11 in <see cref="R8Push"/> (push registration route, push-settings proposal + second
/// approver, PushDispatchJob.RunAsync, FakePushProvider.Sent with token-prefix answers, payload keys text/notificationId/type).
/// Not tested here: PLT-27-R8-AC1 (CHECK widening - the DB Engineer's M203 tests), AC5 (the existing structural no-egress
/// tests stand unchanged).
/// </summary>
public sealed class R4aPushChannelTests(TestDatabase fx)
{
    private const string Assigned = "work_order_assigned";
    private const string Emergency = "work_order_emergency";

    [Fact] // PLT-27-R8-AC2 + R8-45 + WOM-33-R8-AC1: enabled org + live registration -> a push outbox row; the fake records ONE message with exactly the generic keys and no identifying text
    public async Task PLT27R8_AC2_GivenAssignment_WhenDispatched_ThenOneGenericMessageWithoutIdentifyingText()
    {
        var o = await R2.OrgAsync(fx, "r8-push-ch");
        await R8Push.EnablePushAsync(fx, o);
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "pc1");

        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, Assigned, u.Id);
        var rows = await R8Push.PushRowsAsync(fx, o.Org.OrgId, n);
        Assert.Single(rows); // WOM-33-R8-AC1: a push outbox row exists in addition to the in-app notice
        Assert.Equal(1L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.notification WHERE id = @n", ("n", n))));

        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        var sent = R8Push.SentFor(fx, n);
        Assert.Single(sent);
        var payload = R8Push.Payload(sent[0]);
        Assert.Equal(R8Push.MinimalKeys, payload.Select(kv => kv.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(R8Push.GenericLine, (string?)payload["text"]);
        Assert.Equal(Assigned, (string?)payload["type"]);
        Assert.True(Guid.TryParse((string?)payload["notificationId"], out var pid) && pid == n, "the opaque notification id");
        var text = sent[0].ToJsonString();
        foreach (var bad in R8Push.Forbidden.Append("WO-2026-001482")) Assert.DoesNotContain(bad, text, StringComparison.OrdinalIgnoreCase);

        // the outcome is recorded: outbox 'sent' and a delivery log entry for the push channel (WOM-33-R8-AC1)
        Assert.StartsWith("sent|", (await R8Push.PushRowsAsync(fx, o.Org.OrgId, n))[0], StringComparison.Ordinal);
        Assert.Contains("sent|push", await R8Push.LogRowsAsync(fx, o.Org.OrgId, n));
    }

    [Fact] // PLT-27-R8-AC2 (licensee allows the number) + D17: payload_mode wo_number adds the work order NUMBER only
    public async Task PLT27R8_AC2_GivenWoNumberMode_WhenDispatched_ThenOnlyTheNumberIsAdded()
    {
        var o = await R2.OrgAsync(fx, "r8-push-wonum");
        await R8Push.EnablePushAsync(fx, o, payloadMode: "wo_number");
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "pn1");

        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, Assigned, u.Id);
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        var sent = R8Push.SentFor(fx, n);
        Assert.Single(sent);
        var payload = R8Push.Payload(sent[0]);
        Assert.Equal(R8Push.MinimalKeys.Append("number").Order(StringComparer.Ordinal).ToArray(), payload.Select(kv => kv.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("WO-2026-001482", (string?)payload["number"]);
        Assert.Equal(R8Push.GenericLine, (string?)payload["text"]);
        foreach (var bad in R8Push.Forbidden) Assert.DoesNotContain(bad, sent[0].ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PLT-27-R8-AC3 as amended by K8-45: in quiet hours a normal push is DEFERRED (log deferred, sent at the window end); an emergency push goes at once
    public async Task PLT27R8_AC3_GivenQuietHours_WhenNormalAndEmergency_ThenNormalDeferredEmergencyImmediate()
    {
        var o = await R2.OrgAsync(fx, "r8-push-quiet");
        await R8Push.EnablePushAsync(fx, o);
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "pq1");
        var prefs = await R2.OkJsonAsync(await u.Web.GetAsync("/api/v1/notifications/preferences"));
        var now = await fx.LocalTimeAsync((string)prefs["timeZone"]!);
        await R2.OkJsonAsync(await u.Web.PutAsync("/api/v1/notifications/preferences", new
        {
            types = Array.Empty<object>(), quietStart = now.AddHours(-1).ToString("HH:mm"), quietEnd = now.AddHours(1).ToString("HH:mm"),
            quietDays = Array.Empty<int>(), digest = "none", version = (int)prefs["version"]!,
        }));

        var normal = await R8Push.NotifyAsync(fx, o.Org.OrgId, Assigned, u.Id);
        var emergency = await R8Push.NotifyAsync(fx, o.Org.OrgId, Emergency, u.Id);
        Assert.Contains("deferred|push", await R8Push.LogRowsAsync(fx, o.Org.OrgId, normal));
        Assert.Single(await R8Push.PushRowsAsync(fx, o.Org.OrgId, normal)); // queued for the window end, not dropped

        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        Assert.Single(R8Push.SentFor(fx, emergency)); // emergency overrides quiet hours
        Assert.Empty(R8Push.SentFor(fx, normal)); // not before the window ends

        // quiet hours end (the test stands in for the clock): the deferred push is sent exactly once
        await R8Push.MakePushDueAsync(fx, o.Org.OrgId);
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        Assert.Single(R8Push.SentFor(fx, normal));
        Assert.Single(R8Push.SentFor(fx, emergency));
    }

    [Fact] // PLT-27-R8-AC4 + K8-46 (claim-send-record): an Accepted push is never re-sent, even when its lease time passes and every job runs again
    public async Task PLT27R8_AC4_GivenAcceptedPush_WhenJobsRunAgainAfterLease_ThenNeverResent()
    {
        var o = await R2.OrgAsync(fx, "r8-push-lease");
        await R8Push.EnablePushAsync(fx, o);
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "pl1");
        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, Assigned, u.Id);
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        Assert.Single(R8Push.SentFor(fx, n));

        // the lease time passes; push job, outbox delivery and the whole notification step run again
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.outbox_message SET locked_until = now() - interval '1 hour', next_attempt_at = now() - interval '1 hour' WHERE org_id = @o AND notification_id = @n AND channel = 'push'",
            ("o", o.Org.OrgId), ("n", n));
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        await fx.DeliverAsync(o.Org.OrgId);
        await fx.NotificationCycleAsync(o.Org.OrgId);
        Assert.Single(R8Push.SentFor(fx, n));
    }

    [Fact] // PLT-27-R8-AC4 literal: provider answered Accepted, the worker died before the outcome write (row left 'sending', lease expired) -> not re-sent
    public async Task PLT27R8_AC4_GivenCrashAfterProviderCall_WhenJobRunsAgain_ThenSendingRowNotReclaimed()
    {
        var o = await R2.OrgAsync(fx, "r8-push-crash");
        await R8Push.EnablePushAsync(fx, o);
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "pk1");
        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, Assigned, u.Id);
        Assert.Single(await R8Push.PushRowsAsync(fx, o.Org.OrgId, n)); // detector: the push row exists
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.outbox_message SET status = 'sending', locked_by = 'qa-crashed-worker', locked_until = now() - interval '10 minutes', attempts = 1 WHERE org_id = @o AND notification_id = @n AND channel = 'push'",
            ("o", o.Org.OrgId), ("n", n));

        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        await fx.DeliverAsync(o.Org.OrgId); // the email path's lease reclaim must not take it either
        Assert.Empty(R8Push.SentFor(fx, n));
        Assert.DoesNotContain(await R8Push.LogRowsAsync(fx, o.Org.OrgId, n), l => l.EndsWith("|email", StringComparison.Ordinal) && l.StartsWith("sent", StringComparison.Ordinal));
    }

    [Fact] // K8-46: OutboxDelivery's claim never picks a push row (channel filter in_app, email) - the push row is untouched and gets no email/in-app log
    public async Task K846_GivenDuePushRow_WhenOutboxDeliveryRuns_ThenPushRowUntouched()
    {
        var o = await R2.OrgAsync(fx, "r8-push-outbox");
        await R8Push.EnablePushAsync(fx, o);
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "po1");
        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, Assigned, u.Id);
        var before = await R8Push.PushRowsAsync(fx, o.Org.OrgId, n);
        Assert.Single(before);

        await fx.DeliverAsync(o.Org.OrgId);
        Assert.Equal(before, await R8Push.PushRowsAsync(fx, o.Org.OrgId, n));
        var pushRowLogs = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c, """
            SELECT count(*) FROM app.delivery_log_entry l JOIN app.outbox_message m ON m.id = l.outbox_message_id
            WHERE m.notification_id = @n AND m.channel = 'push' AND l.channel <> 'push'
            """, ("n", n)));
        Assert.Equal(0L, pushRowLogs);
        Assert.Empty(R8Push.SentFor(fx, n));
    }

    [Fact] // WOM-33-R8-AC4 + R8-46: push not enabled for the organization -> in-app and email paths work, no push row; enabled but no registration -> no push row
    public async Task WOM33R8_AC4_GivenOrgDisabledOrNoRegistration_WhenEmergency_ThenNoPushRow()
    {
        Assert.Contains("push", Channels.All); // the channel exists at all (K8-44: Channels.All gains Push)
        Assert.DoesNotContain("sms", Channels.All); // WOM-33-R8-AC3: no SMS anywhere

        var off = await R2.OrgAsync(fx, "r8-push-off");
        var (u, _, _) = await R8Push.PushUserAsync(fx, off, "pf1"); // registered, but the organization never enabled push
        var n = await R8Push.NotifyAsync(fx, off.Org.OrgId, Emergency, u.Id);
        Assert.Empty(await R8Push.PushRowsAsync(fx, off.Org.OrgId, n));
        var logs = await R8Push.LogRowsAsync(fx, off.Org.OrgId, n);
        Assert.Contains(logs, l => l.EndsWith("|in_app", StringComparison.Ordinal));
        Assert.Contains(logs, l => l.EndsWith("|email", StringComparison.Ordinal)); // the email path ran (sent or not_configured)

        var on = await R2.OrgAsync(fx, "r8-push-noreg");
        await R8Push.EnablePushAsync(fx, on);
        var bare = await R8.EnrolledUserAsync(fx, on.Org.OrgId, on.Org.Code, "pf2"); // no device, no registration
        var n2 = await R8Push.NotifyAsync(fx, on.Org.OrgId, Emergency, bare.Id);
        Assert.Empty(await R8Push.PushRowsAsync(fx, on.Org.OrgId, n2));

        // control (NC): in the enabled org a REGISTERED person does get a push row - the detector can see one
        var (reg, _, _) = await R8Push.PushUserAsync(fx, on, "pf3");
        var n3 = await R8Push.NotifyAsync(fx, on.Org.OrgId, Emergency, reg.Id);
        Assert.Single(await R8Push.PushRowsAsync(fx, on.Org.OrgId, n3));
    }

    [Fact] // provider answers: InvalidToken invalidates the registration (invalid_at set, no further sends); RetryLater leaves the row retrying and a later run tries again
    public async Task PLT27R8_GivenProviderAnswers_WhenInvalidOrRetryLater_ThenRegistrationInvalidatedOrRetried()
    {
        var o = await R2.OrgAsync(fx, "r8-push-answers");
        await R8Push.EnablePushAsync(fx, o);

        var (bad, badSession, _) = await R8Push.PushUserAsync(fx, o, "pa1", tokenPrefix: "invalid");
        var n1 = await R8Push.NotifyAsync(fx, o.Org.OrgId, Assigned, bad.Id);
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        Assert.NotNull(await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<DateTime?>(c,
            $"SELECT {R8Push.Db.InvalidColumn} FROM {R8Push.Db.Registration} WHERE device_id = @d ORDER BY registered_at DESC LIMIT 1", ("d", badSession.DeviceId))));
        Assert.DoesNotContain("sent|push", await R8Push.LogRowsAsync(fx, o.Org.OrgId, n1));
        Assert.Contains(await R8Push.LogRowsAsync(fx, o.Org.OrgId, n1), l => l == "failed|push");
        // the next notification finds no live registration: no push row at all
        var n1b = await R8Push.NotifyAsync(fx, o.Org.OrgId, Assigned, bad.Id);
        Assert.Empty(await R8Push.PushRowsAsync(fx, o.Org.OrgId, n1b));

        var (slow, _, _) = await R8Push.PushUserAsync(fx, o, "pa2", tokenPrefix: "retry");
        var n2 = await R8Push.NotifyAsync(fx, o.Org.OrgId, Assigned, slow.Id);
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        Assert.StartsWith("retrying|", (await R8Push.PushRowsAsync(fx, o.Org.OrgId, n2)).Single(), StringComparison.Ordinal);
        await R8Push.MakePushDueAsync(fx, o.Org.OrgId);
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        Assert.Equal(2, R8Push.SentFor(fx, n2).Count); // tried twice
        Assert.EndsWith("|2", (await R8Push.PushRowsAsync(fx, o.Org.OrgId, n2)).Single(), StringComparison.Ordinal);
    }

    [Fact] // Run 6 lesson (PH-4): the job evaluates the recipient's access explicitly - a person deactivated after the notice was queued gets no push
    public async Task PLT27R8_GivenRecipientDeactivated_WhenJobRuns_ThenNoPush()
    {
        var o = await R2.OrgAsync(fx, "r8-push-deact");
        await R8Push.EnablePushAsync(fx, o);
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "pd1");
        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, Assigned, u.Id);
        Assert.Single(await R8Push.PushRowsAsync(fx, o.Org.OrgId, n)); // detector
        await R8.DeactivateAsync(fx, o, u.Id, "QA leaver");

        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        Assert.Empty(R8Push.SentFor(fx, n));
        Assert.DoesNotContain("sent|push", await R8Push.LogRowsAsync(fx, o.Org.OrgId, n));
    }

    [Fact] // K8-53: push follows the email sandbox rule - a sandbox organization sends nothing (row suppressed or absent), the fake records nothing
    public async Task K853_GivenSandboxOrganization_WhenNotified_ThenPushSuppressed()
    {
        var o = await R2.OrgAsync(fx, "r8-push-sandbox");
        await R8Push.EnablePushAsync(fx, o);
        var (u, _, _) = await R8Push.PushUserAsync(fx, o, "ps1");
        // control: before the switch the organization does queue a push row (the rule, not a missing feature, suppresses below)
        var control = await R8Push.NotifyAsync(fx, o.Org.OrgId, Emergency, u.Id);
        Assert.Single(await R8Push.PushRowsAsync(fx, o.Org.OrgId, control));
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);

        await fx.SuperExecWithoutTriggersAsync("UPDATE platform.organization SET org_kind = 'sandbox', sandbox_seed_state = 'ready' WHERE id = @o", ("o", o.Org.OrgId));
        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, Emergency, u.Id);
        var rows = await R8Push.PushRowsAsync(fx, o.Org.OrgId, n);
        Assert.All(rows, r => Assert.StartsWith("suppressed|", r, StringComparison.Ordinal));
        await R8Push.MakePushDueAsync(fx, o.Org.OrgId);
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        Assert.Empty(R8Push.SentFor(fx, n));
    }

    [Fact] // WOM-33-R8-AC1 end to end: a REAL work order assigned to a registered technician queues and sends one push (the module's own notice path)
    public async Task WOM33R8_AC1_GivenRealAssignment_WhenWorkOrderAssigned_ThenPushSent()
    {
        var x = await Run3.WoQa.SetupAsync(fx, "r8-push-wo");
        await R8Push.EnablePushAsync(fx, x.O);
        var (u, _, _) = await R8Push.PushUserAsync(fx, x.O, "pw1");
        var wo = await Run3.R5bQa.AssignedOrderAsync(fx, x, u.Id, title: "QA push boiler leak");

        var n = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT n.id FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE n.recipient_user_id = @u AND t.code = 'work_order_assigned' AND n.subject_record_id = @w ORDER BY n.created_at DESC LIMIT 1
            """, ("u", u.Id), ("w", wo)));
        Assert.NotEqual(Guid.Empty, n);
        Assert.Single(await R8Push.PushRowsAsync(fx, x.Org, n));
        await R8Push.RunPushJobAsync(fx, x.Org);
        var sent = R8Push.SentFor(fx, n);
        Assert.Single(sent);
        Assert.DoesNotContain("QA push boiler leak", sent[0].ToJsonString(), StringComparison.Ordinal);
    }
}
