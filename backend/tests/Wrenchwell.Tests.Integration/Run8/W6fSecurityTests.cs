using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 GATE 4 FIX ROUND W6-F, SERVER side (QA Engineer, tests first, RED). Sources: register K8-108 (code review verify_882af6a)
/// and K8-109 (CSE MR8-26, cse_mr8_26.md). Facts reach the routes by URL and the database by SQL text, so this file compiles today
/// and each test fails at run time for the reason named on it.
/// CONTRACTS pinned here (for the implementer):
///  B4 (Tier-1 candidate). A pre-use occurredAt earlier than the start of the cycle's local due day (site time zone) is refused 422 on
///     "occurredAt" even WITH a late reason, and nothing is stored (a back-dated inspection record). Inside the day the late-margin
///     rule stands as it is (PMS23_R8 in W5bServerTests).
///  B3. POST /mobile/sync/conflicts on a record at a site the caller cannot view answers 404 - the same answer as a record that does
///     not exist (no cross-site existence oracle) - and writes no sync_conflict row.
///  B1. PUT /devices/push-settings enabling a provider that has no real sender behind it (expo, fcm_apns, cw_relay while only the
///     in-process fake is wired) is refused 422 on "provider" with a clear message; nothing is proposed. And a push sent while such a
///     setting is in force is never logged "sent" (fail closed: failed / provider_not_configured).
///  B2. (pinned: bounded) The in-process FakePushProvider keeps a BOUNDED record (a ring of the newest messages), never an unbounded
///     list for the life of the process; the newest message is always kept (the existing push tests read it).
///  K8-108 #4 (server half). Two raises with the same X-Client-Operation-Id leave ONE conflict; the second answer is the replay.
///  K8-108 #6. GET /mobile/sync/conflicts answers every OPEN conflict of the device however many newer resolved ones exist (the newest
///     200 cut-off is gone: open + recently resolved), each carrying its work-order number.
/// NOT RUN against the live stack: built to a side artifacts path and run from there. Synthetic data only.
/// </summary>
public sealed class W6fSecurityTests(TestDatabase fx)
{
    private const string Conflicts = "/api/v1/mobile/sync/conflicts";

    private sealed record Tech(WoQa.Ctx X, R8.MobileSession S, R3bQa.U Web);

    private async Task<Tech> TechAsync(string key, string who = "tec", IReadOnlyList<Guid>? sites = null)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, who, WoQa.Roles("TEC"), sites);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, s, new R3bQa.U(u.Id, u.Web, "Mo Bile " + who, u.Email));
    }

    private static string Op() => Guid.CreateVersion7().ToString();

    private Task<long> ConflictCountAsync(Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.sync_conflict WHERE record_id = @r", ("r", record));

    // ============================================================================ B4 back-dated pre-use check (Tier-1 candidate)

    [Fact] // K8-109 B4: an occurredAt days before the cycle's own day is refused 422 even with a late reason; nothing stored
    public async Task B4_GivenPreuseOccurredAtBeforeTheCycleDay_WhenSubmittedWithALateReason_Then422AndNothingStored()
    {
        var c = await R3Pm.CtxAsync(fx, "r8-w6f-b4");
        await R5Ins.AllDaysWorkingAsync(c.Admin, c.Site);
        var asset = await R3Pm.NewAssetAsync(c);
        var pm = await R5Ins.PreusePmAsync(c, asset, await R5Ins.PreuseChecklistAsync(c));
        await R5Ins.SweepAsync(c.Org);
        var op = await R2Pm.UserAsync(fx, c, "OPR", "w6fop", c.Site);
        var today = R1b.Day(R1b.LocalToday(R5Ins.Chicago));
        var cycle = (await R5Ins.CycleRowsAsync(fx, c.Org, pm)).Single(x => (string?)x["cycle_key"] == today);
        var cycleId = Guid.Parse((string)cycle["id"]!);
        var view = await R5Ins.PreuseCheckOkAsync(op.Client, cycleId);

        var body = R5Ins.PreuseBody(view);
        body["occurredAt"] = DateTimeOffset.UtcNow.AddDays(-3); // three days before today's cycle (a back-dated record)
        body["lateReason"] = "Back-dating probe (synthetic)";
        var res = await R5Ins.SubmitPreuseAsync(op.Client, cycleId, body);
        var text = await res.Content.ReadAsStringAsync();
        // RED today: InspectionService.PreuseTimingAsync refuses only a future time; any earlier time with a reason is stored late
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"an occurredAt before the cycle's day is refused 422 ({(int)res.StatusCode}: {text})");
        Assert.NotNull(JsonNode.Parse(text)!["errors"]?["occurredAt"]); // the field error names occurredAt
        Assert.Empty(await R5Ins.PreuseRowsAsync(fx, c.Org, pm)); // nothing stored
    }

    // ============================================================================ B3 conflict raise is site-scoped

    [Fact] // K8-109 B3: a technician limited to the main site raising a conflict on a Second Depot order -> 404, nothing written
    public async Task B3_GivenARecordAtASiteTheCallerCannotView_WhenAConflictIsRaised_Then404AndNoRow()
    {
        var x = await WoQa.SetupAsync(fx, "r8-w6f-b3");
        var t = await TechAsync("r8-w6f-b3", "tecb3", [x.O.Org.SiteId]); // main site only
        var (depot, _) = await WoQa.OrderInAsync(fx, x, "approved",
            WoQa.NewWo(x, title: "W6f other-site order (synthetic)", type: x.TypeCorrective, location: x.S.Site2Room, assets: [x.Site2Asset]));

        var raise = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, Conflicts,
            new { recordType = "work_order", recordId = depot, field = "status", deviceValue = "in_progress", serverValue = "on_hold", reason = "probe", decision = "keep_theirs" },
            operationId: Op());
        var body = await raise.Content.ReadAsStringAsync();
        var missing = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, Conflicts,
            new { recordType = "work_order", recordId = Guid.CreateVersion7(), field = "status", deviceValue = "in_progress", serverValue = "on_hold", decision = "keep_theirs" },
            operationId: Op());

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode); // control: a record that does not exist answers 404
        // RED today: MobileConflictService.RaiseAsync checks only that the record exists in the organization -> 200 and a row
        Assert.True(raise.StatusCode == HttpStatusCode.NotFound, $"a record at a site the caller cannot view answers 404, like a missing one ({(int)raise.StatusCode}: {body})");
        Assert.Equal(0L, await ConflictCountAsync(x.Org, depot)); // nothing written against the other site's record
    }

    // ============================================================================ B1 push provider with no sender (fail closed)

    [Fact] // K8-109 B1: enabling fcm_apns (credential given) while only the fake can send is refused 422 on provider; no proposal
    public async Task B1_GivenAProviderWithNoSender_WhenEnabled_Then422WithAClearMessageAndNothingProposed()
    {
        var o = await R2.OrgAsync(fx, "r8-w6f-b1a");
        var admin = await fx.AdminAsync(o);
        var res = await admin.PutAsync(R8Push.PushSettings,
            new { provider = "fcm_apns", payloadMode = "minimal", enabled = true, credential = "synthetic-fcm-credential-w6f", hostedExceptionAcknowledged = false });
        var text = await res.Content.ReadAsStringAsync();
        // RED today: PushSettingsService.SaveAsync accepts it (a proposal awaiting a second administrator); the dispatcher would then
        // send through FakePushProvider, which answers Accepted, so every push is logged "sent" while nothing reaches a phone
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"a provider with no sender is refused 422 ({(int)res.StatusCode}: {text})");
        var message = (string?)JsonNode.Parse(text)!["errors"]?["provider"]?[0];
        Assert.False(string.IsNullOrWhiteSpace(message), $"the refusal says why, on provider: {text}");
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, $"SELECT count(*) FROM {R8Push.Db.Setting} WHERE provider = 'fcm_apns'"));
    }

    [Fact] // K8-109 B1: a setting already in force for a provider with no sender never logs a push "sent" (fail closed)
    public async Task B1_GivenAProviderWithNoSenderInForce_WhenAPushIsDispatched_ThenItIsNeverLoggedSent()
    {
        var o = await R2.OrgAsync(fx, "r8-w6f-b1b");
        // an fcm_apns setting in force, as an organization that enabled it before the fix holds it (seeded: the API refuses it after
        // the fix); proposed by the administrator, approved by the second one, with a (synthetic) stored credential
        await fx.SuperExecAsync($"""
            INSERT INTO {R8Push.Db.Setting} (org_id, id, version, provider, {R8Push.Db.CredentialColumn}, payload_mode, enabled, proposed_by, proposed_at,
              approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, 1, 'fcm_apns', decode(repeat('ab', 32), 'hex'), 'minimal', true, @a, now() - interval '1 minute', @b, now(), @a, @a)
            """, ("o", o.Org.OrgId), ("id", Guid.CreateVersion7()), ("a", o.Org.AdminId), ("b", o.Admin2Id));
        var u = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, "w6fb1");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, u);
        await R8Push.RegisterAsync(fx, s, R8Push.Token(), provider: "fcm_apns");

        var n = await R8Push.NotifyAsync(fx, o.Org.OrgId, "work_order_assigned", u.Id);
        Assert.Single(await R8Push.PushRowsAsync(fx, o.Org.OrgId, n)); // precondition: a push is due (not a vacuous pass)
        await R8Push.RunPushJobAsync(fx, o.Org.OrgId);
        var log = await R8Push.LogRowsAsync(fx, o.Org.OrgId, n);
        // RED today: the fake answers Accepted for the fcm_apns message, so the delivery log says sent|push
        Assert.DoesNotContain("sent|push", log);
    }

    // ============================================================================ B2 the fake provider's record is bounded

    [Fact] // K8-109 B2: the in-process fake keeps a bounded record of the newest messages, never every payload for the process life
    public async Task B2_GivenManyPushes_WhenTheFakeProviderRecords_ThenItsRecordIsBoundedAndKeepsTheNewest()
    {
        var type = R8Push.FindType("FakePushProvider");
        Assert.NotNull(type);
        var fake = (IPushProvider)Activator.CreateInstance(type!)!;
        const int Sends = 20_000;
        var last = Guid.Empty;
        for (var i = 0; i < Sends; i++)
        {
            last = Guid.CreateVersion7();
            await fake.SendAsync(new PushMessage(last, "fake", "android", "qa-w6f-b2", new Dictionary<string, string> { ["notificationId"] = last.ToString() }));
        }

        var sent = ((System.Collections.ICollection)type!.GetProperty("Sent")!.GetValue(fake)!);
        // RED today: FakePushProvider._sent grows without limit (20,000 records held)
        Assert.True(sent.Count < Sends, $"the fake's record is bounded (holds {sent.Count} of {Sends})");
        var newest = sent.Cast<object>().Last();
        Assert.Equal(last, (Guid)newest.GetType().GetProperty("MessageId")!.GetValue(newest)!); // the newest is always kept
    }

    // ============================================================================ K8-108 #4 server half: one conflict per operation id

    [Fact] // K8-108 #4: the same raise sent twice under ONE operation id (a lost answer, then Keep mine again) leaves ONE conflict
    public async Task K8108_4_GivenTheSameOperationIdTwice_WhenAConflictIsRaised_ThenOneConflictAndTheSecondIsTheReplay()
    {
        var t = await TechAsync("r8-w6f-dedupe");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W6f conflict dedupe probe");
        var op = Op();
        var body = new { recordType = "work_order", recordId = wo, field = "status", deviceValue = "in_progress", serverValue = "on_hold", reason = "Started before the change", decision = "keep_mine" };
        var first = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, Conflicts, body, operationId: op);
        var second = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, Conflicts, body, operationId: op);
        Assert.True(first.IsSuccessStatusCode, $"first raise ({(int)first.StatusCode}: {await first.Content.ReadAsStringAsync()})");
        Assert.True(second.IsSuccessStatusCode, $"second raise ({(int)second.StatusCode}: {await second.Content.ReadAsStringAsync()})");
        Assert.Equal(1L, await ConflictCountAsync(t.X.Org, wo));
        Assert.True(second.Headers.TryGetValues("Idempotent-Replayed", out var v) && v.Contains("true"), "the second answer is the stored replay");
        Assert.Equal((string?)(await R8.JsonAsync(first))["id"], (string?)(await R8.JsonAsync(second))["id"]);
    }

    // ============================================================================ K8-108 #6 device conflict list

    [Fact] // K8-108 #6: an open conflict older than 200 newer (long-resolved) ones on the same device is still delivered, with its number
    public async Task K8108_6_GivenAnOldOpenConflictBehind200NewerResolvedOnes_WhenTheDeviceLists_ThenTheOpenOneIsDeliveredWithItsNumber()
    {
        var t = await TechAsync("r8-w6f-list");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "W6f device conflict list probe");
        var number = (string?)(await WoQa.ViewAsync(t.X.Admin, wo))["number"];
        var open = Guid.CreateVersion7();
        var resolved = Enumerable.Range(0, 200).Select(_ => Guid.CreateVersion7()).ToArray();
        await fx.AsAppAsync(t.X.Org, async c =>
        {
            await Sql.ExecAsync(c, """
                INSERT INTO app.sync_conflict (org_id, id, record_type, record_id, field, device_value, server_value, raised_by_user_id, device_id, status, created_at, created_by, updated_by)
                VALUES (@o, @id, 'work_order', @wo, 'status', '"in_progress"', '"on_hold"', @u, @d, 'open', now() - interval '60 days', @u, @u)
                """, ("o", t.X.Org), ("id", open), ("wo", wo), ("u", t.Web.Id), ("d", t.S.DeviceId));
            await Sql.ExecAsync(c, """
                INSERT INTO app.sync_conflict (org_id, id, record_type, record_id, field, device_value, server_value, raised_by_user_id, device_id, status,
                  resolved_by, resolved_at, resolution_reason, created_at, created_by, updated_by)
                SELECT @o, (@ids)[g], 'work_order', @wo, 'status', '"in_progress"', '"on_hold"', @u, @d, 'resolved_server',
                  @u, now() - interval '40 days', 'Resolved long ago (synthetic)', now() - interval '40 days' + g * interval '1 second', @u, @u
                FROM generate_series(1, 200) g
                """, ("o", t.X.Org), ("ids", resolved), ("wo", wo), ("u", t.Web.Id), ("d", t.S.DeviceId));
            return true;
        }, commit: true);

        var res = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, Conflicts);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"device list ({(int)res.StatusCode}: {text})");
        var items = (JsonNode.Parse(text)!["items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var mine = items.SingleOrDefault(i => (string?)i["id"] == open.ToString());
        // RED today: DeviceListAsync answers the newest 200 for the device, so the waiting (open) conflict is cut off for ever
        Assert.True(mine is not null, $"the open conflict is delivered ({items.Count} rows answered)");
        Assert.Equal("open", (string?)mine!["status"]);
        Assert.Equal(number, (string?)mine["workOrderNumber"]);
    }
}
