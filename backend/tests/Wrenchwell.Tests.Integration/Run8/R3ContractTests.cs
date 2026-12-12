using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R3 review round (verify_779a03b A1, A2, finding 4): the owed WW_CONTRACT WRITE-SIDE subset, server half
/// (QA Engineer, tests first). Each fact sends the EXACT JSON body the mobile op builders emit
/// (mobile/src/ops/builders.ts, mobile/src/auth/signing.ts: undefined members are dropped by JSON.stringify, so they
/// are simply absent here) on the mobile BEARER path with X-Client-Operation-Id = the op id, as a mobile-enrolled
/// technician, and asserts the REAL route accepts it and the record persists. A wrong field name or vocabulary on the
/// device is a 422 at sync, which is what the offline queue exists to prevent - the RNTL "wiring" tests prove an op
/// reaches the queue, only this file proves the server takes it.
///
/// What this file found against the contract list handed to QA (each is pinned by a fact below, none is "fixed" here):
///  C1. CreateRequest needs locationId as well as siteId (RequestService.CreateAsync: "Choose where the problem is.").
///      A request with siteId alone is 422. Pinned by MR819_GivenRequestWithSiteButNoLocation_Then422LocationId.
///  C2. CompleteCloseoutRequest needs `signature` at EVERY level (CloseoutService OrderFacts.SignatureRequired => true;
///      "the 3-tap Confirm on a personal device is that signature"). The body {finding, whatWasDone, occurredAt,
///      lateReason} alone is 422 errors.signature. With `signature: {meaning}` a simple-level mobile session is
///      accepted and the signature stores auth_method 'session' (NOT device_pin_offline) with occurred_at = the
///      server's now. Whether an OFFLINE closeout may carry that signature is an Orchestrator ruling (regulated
///      record); the facts below pin the server's behaviour only.
///  C3. Every route that takes occurredAt enforces the late margin (workorders.late_margin_minutes, default 15):
///      a replay older than the margin WITHOUT lateReason is 422 late_reason_required. buildTransitionOp and
///      buildStepResultOp have no lateReason member, and the checklist screen passes none to buildSafetyAckOp.
///      Pinned by R3_GivenOpsOlderThanTheLateMargin_WhenReplayedWithoutLateReason_Then422_AndWithOneAccepted.
///  C4. StartTimerRequest carries only {id}: the server stamps the start at APPLY time. An offline start + stop pair
///      replayed at sync therefore has endedAt (device time) BEFORE the start, and the stop is 422 errors.endedAt.
///      Pinned inside MOB04_GivenTimerAndManualTimeOps_...
///  C5. The count line route needs inventory.count; the baseline Technician holds inventory.view only
///      (TenantProvisioning), so a technician's count op is 403. Pinned by MOB05_GivenTechnicianWithoutCount_Then403.
///  C6. buildCountLineOp uses the op id "{countId}:{lineId}". The header accepts it (any printable text up to 200),
///      but (a) a RE-count of the same line with another quantity under the same id is refused by the idempotency
///      record (same id, different request), and (b) ReconcileRequest.OpIds is a list of Guid, so that op id cannot
///      be reconciled. (a) is pinned in MOB05_GivenCountLineOp_...; (b) is reported, not pinned.
/// Not covered here (reported): the part issue op (covered on the cookie path by Run5 R2PartLineTests, same
/// {quantity, binId} body) and the note op (Run8 R1aClientIdRouteTests).
/// NOT RUN at authoring time (the test database is shared with other runs): compiled only, with a side OutputPath.
/// Synthetic data only.
/// </summary>
public sealed class R3ContractTests(TestDatabase fx)
{
    private const string CheckLabel = "Guard refitted";
    private const string SignLabel = "Technician sign-off";
    private const string LateReason = "Entered offline; synced when back in coverage";

    private sealed record Tech(WoQa.Ctx X, R8.MobileUser U, R3bQa.U Web, R8.MobileSession S, DateTimeOffset At);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Tech? _tech;

    /// <summary>
    /// ONE mobile-enrolled technician for the class, signed in on the bearer path (device registered). Cached so the
    /// class pays one TOTP step, and renewed after five minutes so a slow run never rides an expired access token.
    /// </summary>
    private async Task<Tech> TechAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_tech is { } hit && DateTimeOffset.UtcNow - hit.At < TimeSpan.FromMinutes(5)) return hit;
            var x = await WoQa.SetupAsync(fx, "r8-r3-contract");
            var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "tec", WoQa.Roles("TEC"));
            var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
            _tech = new Tech(x, u, new R3bQa.U(u.Id, u.Web, "Mo Bile tec", u.Email), s, DateTimeOffset.UtcNow);
            return _tech;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string Op() => Guid.CreateVersion7().ToString();

    private static string Iso(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture); // Date.toISOString()

    /// <summary>The queue's send: bearer, the standard mobile headers, X-Client-Operation-Id = the op id.</summary>
    private Task<HttpResponseMessage> SendAsync(R8.MobileSession s, HttpMethod method, string path, object body, string? op = null) =>
        R8.BearerAsync(fx, s.AccessToken, method, path, body, operationId: op ?? Op());

    private static async Task<JsonObject> AcceptedAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is >= 200 and < 300, $"{what}: the server must ACCEPT the mobile op body, got {(int)res.StatusCode}: {text}");
        return (string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject) ?? new JsonObject();
    }

    /// <summary>An order carrying a check step and a signature step, Approved and assigned to the technician; started by them when asked.</summary>
    private async Task<(Guid Wo, Guid Check, Guid Sign)> OrderAsync(Tech t, string name, bool started)
    {
        var (template, _) = await R4bQa.TemplateAsync(t.X, "R3 contract " + name, [R4aQa.Step("check", CheckLabel), R4aQa.Step("signature", SignLabel, meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, t.X, template, t.U.Id, title: "R3 contract " + name);
        if (started) await WoQa.OkAsync(await R4bQa.StartAsync(t.Web.Client, wo), "start by the assignee");
        return (wo, await R4aQa.StepIdAsync(t.X.Admin, wo, CheckLabel), await R4aQa.StepIdAsync(t.X.Admin, wo, SignLabel));
    }

    // ============================================================================ WOM-36 transition (buildTransitionOp)

    [Fact] // WOM-36-AC2 at sync: {transition: "start", rowVersion, occurredAt} - a NAMED transition and the order's row version
    public async Task WOM36_GivenTransitionOpWithNamedTransitionAndRowVersion_WhenReplayed_ThenAcceptedAndInProgress()
    {
        var t = await TechAsync();
        var (wo, _, _) = await OrderAsync(t, "transition", started: false);
        var rowVersion = await R3bQa.RvAsync(t.Web.Client, wo);

        await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/transitions",
            new { transition = "start", rowVersion, occurredAt = Iso(DateTimeOffset.UtcNow) }), "transition op");

        Assert.Equal("in_progress", await fx.DbStatusAsync(t.X.Org, wo));
        Assert.Equal(1L, await fx.StatusEventsAsync(t.X.Org, wo, "start"));
    }

    [Fact] // negative: the OLD device shape {toStatus} (no transition, no rowVersion) is what the server refuses - nothing moves
    public async Task WOM36_GivenOldToStatusShape_WhenReplayed_Then422AndStatusUnchanged()
    {
        var t = await TechAsync();
        var (wo, _, _) = await OrderAsync(t, "transition old shape", started: false);

        var res = await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/transitions", new { toStatus = "in_progress", occurredAt = Iso(DateTimeOffset.UtcNow) });

        Assert.Equal((HttpStatusCode)422, res.StatusCode);
        Assert.Equal("approved", await fx.DbStatusAsync(t.X.Org, wo));
    }

    // ============================================================================ MOB-04 step result (buildStepResultOp)

    [Fact] // MOB-04-AC1 at sync: PUT {result: "passed", note, rowVersion, occurredAt}; the device word "pass" is NOT the server's
    public async Task MOB04_GivenStepResultOpWithServerVocabulary_WhenReplayed_ThenAcceptedAndStored_AndDeviceWordRefused()
    {
        var t = await TechAsync();
        var (wo, check, _) = await OrderAsync(t, "step", started: true);
        var rowVersion = await R4aQa.StepRvAsync(t.Web.Client, wo, check);

        // negative first (nothing stored): the pre-fix device vocabulary
        var old = await SendAsync(t.S, HttpMethod.Put, $"/api/v1/work-orders/{wo}/steps/{check}",
            new { result = "pass", note = "ok", rowVersion, occurredAt = Iso(DateTimeOffset.UtcNow) });
        Assert.Equal((HttpStatusCode)422, old.StatusCode);

        await AcceptedAsync(await SendAsync(t.S, HttpMethod.Put, $"/api/v1/work-orders/{wo}/steps/{check}",
            new { result = "passed", note = "ok", rowVersion, occurredAt = Iso(DateTimeOffset.UtcNow) }), "step result op");

        Assert.StartsWith("passed|", await R4aQa.StepRowAsync(fx, t.X.Org, check), StringComparison.Ordinal);
    }

    // ============================================================================ MOB-04 time (buildTimeStartOp / StopOp / AddOp)

    [Fact] // MOB-04-AC2 at sync: start {id}, stop {endedAt}, add {hours, note, occurredAt, id}; C4: an offline start+stop pair cannot replay
    public async Task MOB04_GivenTimerAndManualTimeOps_WhenReplayed_ThenAccepted_AndStopBeforeApplyTimeStartRefused()
    {
        var t = await TechAsync();
        var (wo, _, _) = await OrderAsync(t, "time", started: true);

        // start: StartTimerRequest {id} - the client id IS the entry id the stop op rides
        var entry = Guid.CreateVersion7();
        var started = await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/time/start", new { id = entry }, entry.ToString()), "timer start op");
        Assert.Equal(entry, WoQa.Id(started));

        // C4 (negative, nothing changes): the stop the device queued 2 hours ago ends BEFORE the start the server stamped at apply
        var offlineStop = await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/time/{entry}/stop", new { endedAt = Iso(DateTimeOffset.UtcNow.AddHours(-2)) });
        await WoQa.FieldErrorAsync(offlineStop, "endedAt", "an offline stop older than the apply-time start");

        // the stop body shape itself: StopTimerRequest {endedAt}, accepted once the start precedes it
        await R5aQa.BackdateStartAsync(fx, t.X.Org, entry, hours: 1);
        var stopped = await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/time/{entry}/stop",
            new { endedAt = Iso(DateTimeOffset.UtcNow.AddMinutes(-1)) }), "timer stop op");
        Assert.Equal(entry, WoQa.Id(stopped));

        // manual time: AddTimeRequest {hours, note, occurredAt, id}; a replay after the idempotency window resolves to ONE row
        var manual = Guid.CreateVersion7();
        var body = new { hours = 1.5m, note = "Seal replaced", occurredAt = Iso(DateTimeOffset.UtcNow.AddMinutes(-2)), id = manual };
        Assert.Equal(manual, WoQa.Id(await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/time", body, manual.ToString()), "manual time op")));
        Assert.Equal(manual, WoQa.Id(await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/time", body), "manual time op replayed")));
        Assert.Equal(2L, await R5aQa.TimeRowsAsync(fx, t.X.Org, wo)); // the timer entry and ONE manual entry
    }

    // ============================================================================ MOB-04 reading (buildReadingOp)

    [Fact] // MOB-04-AC4 at sync: {id, value, observedAt, sourceRef, clientTime, deviceId} - observedAt (not occurredAt) keeps the time taken; sourceRef dedupes
    public async Task MOB04_GivenReadingOpWithObservedAtAndSourceRef_WhenReplayedTwice_ThenStoredOnceAtTheObservedTime()
    {
        var t = await TechAsync();
        var unit = await fx.ListValueAsync(t.X.Org, "Meter unit", "hours");
        var meter = await R5Meters.CreateMeterAsync(t.X.Admin, t.X.PlainAsset, R5Meters.Meter(R4aQa.Unique("Run hours"), unit));
        var id = Guid.CreateVersion7();
        var observed = DateTimeOffset.UtcNow.AddHours(-2); // taken offline, synced later
        var body = new
        {
            id, value = 71.5m, observedAt = Iso(observed), sourceRef = $"mob:{meter}:{Iso(observed)}:71.5",
            clientTime = Iso(DateTimeOffset.UtcNow), deviceId = t.S.DeviceId.ToString(),
        };

        var first = await SendAsync(t.S, HttpMethod.Post, $"/api/v1/meters/{meter}/readings", body, id.ToString());
        Assert.True(first.StatusCode == HttpStatusCode.Created, $"reading op: expected 201, got {(int)first.StatusCode}: {await first.Content.ReadAsStringAsync()}");
        Assert.Equal("accepted", (string?)(await R8.JsonAsync(first))["outcome"]);

        // a retry after the idempotency key is gone (a NEW op id): the SourceRef answers duplicate, nothing doubles
        var again = await SendAsync(t.S, HttpMethod.Post, $"/api/v1/meters/{meter}/readings", body);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("duplicate", (string?)(await R8.JsonAsync(again))["outcome"]);

        var rows = await R5Meters.ReadingsAsync(t.X.Admin, meter);
        Assert.Single(rows);
        Assert.Equal(71.5m, (decimal)rows[0]!["value"]!); // never converted (R8-37)
        var stored = DateTimeOffset.Parse((string)rows[0]!["observedAt"]!);
        Assert.True(Math.Abs((stored - observed).TotalSeconds) < 2, $"observedAt is the time the reading was TAKEN, not the sync time (stored {stored:O}, taken {observed:O})");
    }

    [Fact] // negative (verify A2): the OLD shape {occurredAt} without observedAt is accepted but stamped at SYNC time - the wrong time on a PM trigger input
    public async Task MOB04_GivenReadingOpWithOccurredAtInsteadOfObservedAt_WhenReplayed_ThenStampedAtSyncTimeNotTheTimeTaken()
    {
        var t = await TechAsync();
        var unit = await fx.ListValueAsync(t.X.Org, "Meter unit", "hours");
        var meter = await R5Meters.CreateMeterAsync(t.X.Admin, t.X.PlainAsset, R5Meters.Meter(R4aQa.Unique("Run hours old shape"), unit));
        var taken = DateTimeOffset.UtcNow.AddHours(-2);

        await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/meters/{meter}/readings",
            new { id = Guid.CreateVersion7(), value = 12m, occurredAt = Iso(taken), sourceRef = $"mob:{meter}:{Iso(taken)}:12" }), "old-shape reading");

        var rows = await R5Meters.ReadingsAsync(t.X.Admin, meter);
        var stored = DateTimeOffset.Parse((string)Assert.Single(rows)!["observedAt"]!);
        Assert.True(stored - taken > TimeSpan.FromHours(1.5), "occurredAt is not a RecordReading member: the server falls back to now, which is why the builder must send observedAt");
    }

    // ============================================================================ MOB-05 safety acknowledgement (buildSafetyAckOp)

    [Fact] // MOB-05-AC3 at sync: {occurredAt} (no stepId - SafetyAckRequest has none)
    public async Task MOB05_GivenSafetyAckOp_WhenReplayed_ThenAcceptedAndOneAcknowledgementStored()
    {
        var t = await TechAsync();
        var (wo, _, _) = await OrderAsync(t, "safety ack", started: true);
        var before = await R4bQa.AcksAsync(fx, t.X.Org, wo);

        await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/safety-ack", new { occurredAt = Iso(DateTimeOffset.UtcNow) }), "safety ack op");

        Assert.Equal(before + 1, await R4bQa.AcksAsync(fx, t.X.Org, wo));
        Assert.StartsWith(t.U.Id.ToString(), await R4bQa.AckRowAsync(fx, t.X.Org, wo), StringComparison.Ordinal);
    }

    // ============================================================================ C3 the late margin applies to every replayed op

    [Fact] // C3 (MOB-10): an op older than the late margin needs lateReason - transition, step result and safety ack alike
    public async Task R3_GivenOpsOlderThanTheLateMargin_WhenReplayedWithoutLateReason_Then422_AndWithOneAccepted()
    {
        var t = await TechAsync();
        var (wo, check, _) = await OrderAsync(t, "late replay", started: false);
        var old = Iso(DateTimeOffset.UtcNow.AddHours(-2)); // queued offline two hours ago

        // transition: the shape buildTransitionOp emits today has NO lateReason member
        var rv = await R3bQa.RvAsync(t.Web.Client, wo);
        await WoQa.RefusedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/transitions", new { transition = "start", rowVersion = rv, occurredAt = old }),
            (HttpStatusCode)422, "late_reason_required", "late transition without a reason");
        Assert.Equal("approved", await fx.DbStatusAsync(t.X.Org, wo));
        await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/transitions",
            new { transition = "start", rowVersion = rv, occurredAt = old, lateReason = LateReason }), "late transition with its reason");

        // step result: buildStepResultOp has NO lateReason member either
        var stepRv = await R4aQa.StepRvAsync(t.Web.Client, wo, check);
        await WoQa.RefusedAsync(await SendAsync(t.S, HttpMethod.Put, $"/api/v1/work-orders/{wo}/steps/{check}", new { result = "passed", rowVersion = stepRv, occurredAt = old }),
            (HttpStatusCode)422, "late_reason_required", "late step result without a reason");
        await AcceptedAsync(await SendAsync(t.S, HttpMethod.Put, $"/api/v1/work-orders/{wo}/steps/{check}",
            new { result = "passed", rowVersion = stepRv, occurredAt = old, lateReason = LateReason }), "late step result with its reason");

        // safety ack: the builder takes lateReason, the checklist screen passes none
        var acks = await R4bQa.AcksAsync(fx, t.X.Org, wo);
        await WoQa.RefusedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/safety-ack", new { occurredAt = old }),
            (HttpStatusCode)422, "late_reason_required", "late safety ack without a reason");
        Assert.Equal(acks, await R4bQa.AcksAsync(fx, t.X.Org, wo));
        await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/safety-ack", new { occurredAt = old, lateReason = LateReason }), "late safety ack with its reason");
    }

    // ============================================================================ MOB-24-R8 closeout (buildCloseoutOp)

    [Fact] // MOB-24-R8 at sync, C2: finding nothing_found + whatWasDone are the right names, and the completer's signature is REQUIRED at every level
    public async Task MOB24R8_GivenCloseoutOp_WhenReplayed_ThenRefusedWithoutSignature_AndAcceptedWithTheConfirmSignature()
    {
        var t = await TechAsync();
        var wo = await R6aQa.InProgressAsync(fx, t.X, t.Web, t.X.TypeRoutinePm, [t.X.PlainAsset], title: "R3 contract closeout");
        var at = Iso(DateTimeOffset.UtcNow);

        // the body buildCloseoutOp emits today: every NAME is right, but there is no signature member
        var bare = await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/closeout",
            new { finding = "nothing_found", whatWasDone = "Routine PM done", occurredAt = at, lateReason = "Closed offline; synced when back in coverage" });
        await WoQa.FieldErrorAsync(bare, "signature", "closeout op without the completer's signature");
        Assert.Equal("in_progress", await fx.DbStatusAsync(t.X.Org, wo)); // nothing stored

        // the same body with the Confirm signature (CloseoutSignatureInput; simple level on a personal device needs no factor)
        await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/closeout", new
        {
            finding = "nothing_found", whatWasDone = "Routine PM done", occurredAt = at, lateReason = "Closed offline; synced when back in coverage",
            signature = new { meaning = "Completed" },
        }), "closeout op with the completer's signature");

        Assert.Equal("completed", await fx.DbStatusAsync(t.X.Org, wo));
        var view = await R6aQa.CloseoutOkAsync(t.X.Admin, wo);
        Assert.Contains("Routine PM done", view.ToJsonString(), StringComparison.Ordinal); // whatWasDone landed (workDone would have been dropped)
    }

    [Fact] // negative (verify A2): the OLD device shape {finding: free text, workDone} is refused on the finding vocabulary
    public async Task MOB24R8_GivenOldCloseoutShape_WhenReplayed_Then422OnFindingAndNothingStored()
    {
        var t = await TechAsync();
        var wo = await R6aQa.InProgressAsync(fx, t.X, t.Web, t.X.TypeRoutinePm, [t.X.PlainAsset], title: "R3 contract closeout old shape");

        var res = await SendAsync(t.S, HttpMethod.Post, $"/api/v1/work-orders/{wo}/closeout",
            new { finding = "No defect found", workDone = "Routine PM done", occurredAt = Iso(DateTimeOffset.UtcNow), signature = new { meaning = "Completed" } });

        await WoQa.FieldErrorAsync(res, "finding", "closeout with a free-text finding");
        Assert.Equal("in_progress", await fx.DbStatusAsync(t.X.Org, wo));
    }

    // ============================================================================ MOB-05 cycle count (buildCountLineOp)

    private sealed record Counter(Inv.Ctx X, R8.MobileUser U, R8.MobileSession S, Guid Sheet, Guid Line);

    /// <summary>An ad hoc count sheet In progress with one line, planned and started by a mobile-enrolled Storeroom user (holds inventory.count).</summary>
    private async Task<Counter> CountAsync()
    {
        var x = await Inv.CtxAsync(fx, "r8r3c");
        var (part, room, _) = await Inv.StockedAsync(fx, x, x.SiteA, 20m);
        var (u, s) = await CounterSessionAsync(x);
        var sheet = await Inv.PlannedCountAsync(u.Web, room, part);
        await Inv.OkAsync(await Inv.CountActionAsync(u.Web, sheet, "start"), "start count");
        var line = Inv.Id(Assert.Single(await Inv.CountLinesAsync(u.Web, sheet)));
        return new Counter(x, u, s, sheet, line);
    }

    private static (R8.MobileUser U, R8.MobileSession S, DateTimeOffset At)? _counter;

    /// <summary>The Storeroom user's bearer session, cached like the technician's (one TOTP step for the class).</summary>
    private async Task<(R8.MobileUser U, R8.MobileSession S)> CounterSessionAsync(Inv.Ctx x)
    {
        await Gate.WaitAsync();
        try
        {
            if (_counter is { } hit && DateTimeOffset.UtcNow - hit.At < TimeSpan.FromMinutes(5)) return (hit.U, hit.S);
            var u = await R8.EnrolledUserAsync(fx, x.Org, x.Code, "str", WoQa.Roles("STR"));
            var s = await R8.MobileSignInAsync(fx, x.Code, u);
            _counter = (u, s, DateTimeOffset.UtcNow);
            return (u, s);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static decimal? Counted(JsonObject[] lines, Guid line) =>
        lines.Single(l => Inv.Id(l) == line)["countedQuantity"] is { } n ? (decimal)n : (decimal?)null;

    [Fact] // MOB-05-AC4 at sync: PUT /inventory/counts/{id}/lines/{lineId} {countedQuantity}, one op per line, op id "{count}:{line}" (C6)
    public async Task MOB05_GivenCountLineOp_WhenReplayed_ThenCountedQuantityStored_AndRecountUnderTheSameOpIdRefused()
    {
        var c = await CountAsync();
        var path = $"/api/v1/inventory/counts/{c.Sheet}/lines/{c.Line}";
        var opId = $"{c.Sheet}:{c.Line}"; // buildCountLineOp's deterministic op id, sent as X-Client-Operation-Id

        await AcceptedAsync(await SendAsync(c.S, HttpMethod.Put, path, new { countedQuantity = 12 }, opId), "count line op");
        Assert.Equal(12m, Counted(await Inv.CountLinesAsync(c.U.Web, c.Sheet), c.Line));

        // the same op again (a lost answer): replayed, still 12
        await AcceptedAsync(await SendAsync(c.S, HttpMethod.Put, path, new { countedQuantity = 12 }, opId), "count line op replayed");

        // C6(a): a RE-count of the line with another quantity under the SAME op id is a different request for a used id
        var recount = await SendAsync(c.S, HttpMethod.Put, path, new { countedQuantity = 9 }, opId);
        Assert.Equal((HttpStatusCode)422, recount.StatusCode);
        Assert.Equal(12m, Counted(await Inv.CountLinesAsync(c.U.Web, c.Sheet), c.Line));

        // under a fresh op id the re-count is taken
        await AcceptedAsync(await SendAsync(c.S, HttpMethod.Put, path, new { countedQuantity = 9 }), "re-count under a fresh op id");
        Assert.Equal(9m, Counted(await Inv.CountLinesAsync(c.U.Web, c.Sheet), c.Line));
    }

    [Fact] // negative, no route to the OLD shape (verify A2): POST .../lines {lines:[...]} does not exist; and the line route REQUIRES the op id
    public async Task MOB05_GivenOldBulkCountShapeOrNoOperationId_WhenSent_ThenRefusedAndNothingCounted()
    {
        var c = await CountAsync();

        var bulk = await SendAsync(c.S, HttpMethod.Post, $"/api/v1/inventory/counts/{c.Sheet}/lines", new { lines = new[] { new { lineId = c.Line, countedQuantity = 12 } } });
        Assert.True(bulk.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"the bulk count route does not exist, got {(int)bulk.StatusCode}");

        var noOp = await R8.BearerAsync(fx, c.S.AccessToken, HttpMethod.Put, $"/api/v1/inventory/counts/{c.Sheet}/lines/{c.Line}", new { countedQuantity = 12 });
        Assert.Equal(HttpStatusCode.BadRequest, noOp.StatusCode); // operation_id_required

        Assert.Null(Counted(await Inv.CountLinesAsync(c.U.Web, c.Sheet), c.Line));
    }

    [Fact] // C5 (unauthorized): the baseline Technician holds inventory.view only - a technician's count op is 403 and nothing is counted
    public async Task MOB05_GivenTechnicianWithoutCount_WhenCountLineOpReplayed_Then403AndNothingCounted()
    {
        var c = await CountAsync();
        var tec = await R8.EnrolledUserAsync(fx, c.X.Org, c.X.Code, "tec", WoQa.Roles("TEC"));
        var s = await R8.MobileSignInAsync(fx, c.X.Code, tec);

        var res = await SendAsync(s, HttpMethod.Put, $"/api/v1/inventory/counts/{c.Sheet}/lines/{c.Line}", new { countedQuantity = 12 });

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Null(Counted(await Inv.CountLinesAsync(c.U.Web, c.Sheet), c.Line));
    }

    // ============================================================================ MR8-19 request and work order (buildRequestOp / buildWorkOrderOp)

    [Fact] // MR8-19 at sync: {id, siteId, locationId, assetId (a Guid), description, safetyConcern}; a replay resolves to ONE request by the client id
    public async Task MR819_GivenRequestOpWithSiteLocationAndAssetId_WhenReplayedTwice_ThenOneRequestWithTheClientId()
    {
        var t = await TechAsync();
        var id = Guid.CreateVersion7();
        var body = new
        {
            id, siteId = t.X.O.Org.SiteId, locationId = t.X.S.Room1, assetId = t.X.PlainAsset,
            description = "Gas smell near compressor " + id.ToString()[..8], safetyConcern = true, // suggestedUrgency undefined on the device: absent
        };

        var first = await SendAsync(t.S, HttpMethod.Post, "/api/v1/requests", body, id.ToString());
        Assert.True(first.StatusCode == HttpStatusCode.Created, $"request op: expected 201, got {(int)first.StatusCode}: {await first.Content.ReadAsStringAsync()}");
        Assert.Equal(id, WoQa.Id(await R8.JsonAsync(first)));

        var again = await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, "/api/v1/requests", body), "request op replayed after the idempotency window");
        Assert.Equal(id, WoQa.Id(again));
        Assert.Equal(1L, await fx.CountAsync(t.X.Org, "SELECT count(*) FROM app.work_request WHERE id = @i", ("i", id)));
    }

    [Fact] // C1 (missing required): siteId alone is NOT enough - the server also requires locationId; and the old shape (no siteId) names both
    public async Task MR819_GivenRequestWithSiteButNoLocation_WhenReplayed_Then422LocationIdAndNothingStored()
    {
        var t = await TechAsync();
        var id = Guid.CreateVersion7();

        var siteOnly = await SendAsync(t.S, HttpMethod.Post, "/api/v1/requests",
            new { id, siteId = t.X.O.Org.SiteId, assetId = t.X.PlainAsset, description = "Valve leaking in the basement", safetyConcern = false });
        await WoQa.FieldErrorAsync(siteOnly, "locationId", "request op with a site and no location");

        var oldShape = await SendAsync(t.S, HttpMethod.Post, "/api/v1/requests",
            new { id, description = "Valve leaking in the basement", assetCode = "AST-000091", urgency = "normal", safetyConcern = false, occurredAt = Iso(DateTimeOffset.UtcNow) });
        await WoQa.FieldErrorAsync(oldShape, "siteId", "the old request op shape");

        Assert.Equal(0L, await fx.CountAsync(t.X.Org, "SELECT count(*) FROM app.work_request WHERE id = @i", ("i", id)));
    }

    [Fact] // MR8-19 at sync: {id, title, siteId, locationId, typeId, priorityId, assetIds}; siteId is not a CreateWorkOrder member (site comes from the location) and must not break the bind
    public async Task MR819_GivenWorkOrderOp_WhenReplayedTwice_ThenOneWorkOrderWithTheClientId()
    {
        var t = await TechAsync();
        var id = Guid.CreateVersion7();
        var body = new
        {
            id, title = "Replace seal " + id.ToString()[..8], siteId = t.X.O.Org.SiteId, locationId = t.X.S.Room1,
            typeId = t.X.TypeCorrective, priorityId = t.X.PrioRoutine, assetIds = new[] { t.X.PlainAsset },
        };

        var first = await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, "/api/v1/work-orders", body, id.ToString()), "work order op");
        Assert.Equal(id, WoQa.Id(first));
        Assert.Equal(t.X.O.Org.SiteId.ToString(), (string?)first["siteId"]);

        var again = await AcceptedAsync(await SendAsync(t.S, HttpMethod.Post, "/api/v1/work-orders", body), "work order op replayed after the idempotency window");
        Assert.Equal(id, WoQa.Id(again));
        Assert.Equal(1L, await fx.CountAsync(t.X.Org, "SELECT count(*) FROM app.work_order WHERE id = @i", ("i", id)));
    }

    // ============================================================================ MOB-18 / WOM-51-R8 signature (buildSignatureOp)

    [Fact] // MOB-18-AC1 at sync (verify A1 + finding 4): work_order_step subject, a STEP id, the session's DEVICE ROW id, and the late reason
    public async Task MOB18_GivenSignatureOpAsTheSignScreenBuildsIt_WhenReplayedTwoHoursLater_ThenDevicePinOfflineSignatureStored()
    {
        var t = await TechAsync();
        var (wo, _, sign) = await OrderAsync(t, "signature", started: true);
        // Run 9 Gate 4 K766 (disclosed): S2 (K757) makes a device-attested signing an offline capture, so the server's first-online rule applies
        // (the first signing of a session is online, 409 signature_first_online_required). The session signs one step online first (another order),
        // so the negatives below still meet the refusal they name (the late reason 422) and the attested op still lands as device_pin_offline.
        var (_, _, onlineStep) = await OrderAsync(t, "signature online first", started: true);
        await R4bQa.SignedAsync(await SendAsync(t.S, HttpMethod.Post, R4bQa.Signatures,
            new { subjectType = "work_order_step", subjectId = onlineStep, meaning = "Completed" }), "the session's first signing, online");
        var signedAt = DateTimeOffset.UtcNow.AddHours(-2);
        var id = Guid.CreateVersion7();
        object Body(string subjectType, Guid subjectId, Guid deviceId, string? lateReason) => new
        {
            id, subjectType, subjectId, meaning = "Completed", occurredAt = Iso(signedAt), lateReason,
            deviceAttestation = new { method = "device_pin", deviceId = deviceId.ToString(), verifiedAt = Iso(signedAt) },
        };

        // negatives first, each storing nothing: the three pre-fix defects, one at a time
        var wholeOrder = await SendAsync(t.S, HttpMethod.Post, R4bQa.Signatures, Body("work_order", wo, t.S.DeviceId, "Signed offline; synced when back in coverage"));
        Assert.True(wholeOrder.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound, $"a whole-work-order subject has no route to land on, got {(int)wholeOrder.StatusCode}");
        var installId = await SendAsync(t.S, HttpMethod.Post, R4bQa.Signatures, Body("work_order_step", sign, t.S.InstallId, "Signed offline; synced when back in coverage"));
        Assert.Equal(HttpStatusCode.Forbidden, installId.StatusCode); // the INSTALL id is not the device row id
        var noReason = await SendAsync(t.S, HttpMethod.Post, R4bQa.Signatures, Body("work_order_step", sign, t.S.DeviceId, null));
        Assert.Equal((HttpStatusCode)422, noReason.StatusCode); // late_reason_required: an offline signature is always late at sync
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, t.X.Org, sign));

        // the op the corrected sign screen queues
        var sig = await R4bQa.SignedAsync(await SendAsync(t.S, HttpMethod.Post, R4bQa.Signatures,
            Body("work_order_step", sign, t.S.DeviceId, "Signed offline; synced when back in coverage"), id.ToString()), "device-attested signature op");

        Assert.Equal(id, WoQa.Id(sig));
        Assert.Equal("device_pin_offline", (string?)sig["authMethod"]);
        Assert.Equal("simple", (string?)sig["level"]);
        Assert.Equal(t.U.Id.ToString(), (string?)sig["signerUserId"]);
        Assert.True(Math.Abs((DateTimeOffset.Parse((string)sig["occurredAt"]!) - signedAt).TotalMinutes) < 1, "occurred_at is the time the technician signed");
        Assert.Equal(1L, await R4bQa.SignatureRowsAsync(fx, t.X.Org, sign));
        Assert.Equal("device_pin_offline", (await R4bQa.SignatureRowAsync(fx, t.X.Org, id)).Split('|')[2]);
    }

    // ============================================================================ unauthenticated floor

    [Fact] // every replayed route refuses a caller without a valid bearer (401), before any body is read
    public async Task R3_GivenNoValidBearer_WhenEachMobileOpRouteIsCalled_Then401()
    {
        var any = Guid.CreateVersion7();
        (HttpMethod Method, string Path)[] routes =
        [
            (HttpMethod.Post, $"/api/v1/work-orders/{any}/transitions"), (HttpMethod.Put, $"/api/v1/work-orders/{any}/steps/{any}"),
            (HttpMethod.Post, $"/api/v1/work-orders/{any}/time/start"), (HttpMethod.Post, $"/api/v1/work-orders/{any}/time/{any}/stop"),
            (HttpMethod.Post, $"/api/v1/work-orders/{any}/time"), (HttpMethod.Post, $"/api/v1/meters/{any}/readings"),
            (HttpMethod.Post, $"/api/v1/work-orders/{any}/safety-ack"), (HttpMethod.Post, $"/api/v1/work-orders/{any}/closeout"),
            (HttpMethod.Put, $"/api/v1/inventory/counts/{any}/lines/{any}"), (HttpMethod.Post, "/api/v1/requests"),
            (HttpMethod.Post, "/api/v1/work-orders"), (HttpMethod.Post, R4bQa.Signatures),
        ];
        foreach (var (method, path) in routes)
        {
            var res = await R8.BearerAsync(fx, "not-a-token", method, path, new { }, operationId: Op());
            Assert.True(res.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path}: expected 401 without a valid bearer, got {(int)res.StatusCode}");
        }
    }
}
