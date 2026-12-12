using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6a API gaps the frontend surfaced (Developer request after Gate 3; QA, red first): the closeout settings endpoint (F90, F92,
/// F97, F98 as rule data), the remote verification methods in the lookups (F95), the failure data and the completer's signature on
/// each closeout round, the Awaiting verification list view (F100), and the implicit start through the existing "nothing found" step
/// route (F99, Checklists ST4). Shapes: <see cref="R6aQa"/> H20-H24.
/// </summary>
public sealed class CloseoutApiGapTests(TestDatabase fx)
{
    private const string Settings = "/api/v1/work-orders/settings/closeout";

    private static object SettingsBody(JsonObject current, int? reopen = null, bool? creator = null, int? fields = null, int? rank = null) => new
    {
        reopenWindowDays = reopen ?? (int)current["reopenWindowDays"]!,
        verifierMayBeCreator = creator ?? (bool)current["verifierMayBeCreator"]!,
        failureFieldsMax = fields ?? (int)current["failureFieldsMax"]!,
        lowRiskExcludedRankMax = rank ?? (int)current["lowRiskExcludedRankMax"]!,
        rowVersion = (int?)current["rowVersion"] ?? 0,
    };

    private Task<long> RuleValueAsync(WoQa.Ctx x, string key, decimal value) =>
        fx.CountAsync(x.Org, """
            SELECT count(*) FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
            WHERE s.org_id = @o AND s.name = 'workorders.closeout' AND v.rule_key = @k AND v.value_number = @v
            """, ("o", x.Org), ("k", key), ("v", value));

    /// <summary>
    /// Run 7 CO-R7-3 (F114, disclosed test amendment): a closeout settings PUT is now a draft that a DIFFERENT administrator approves. The save
    /// is followed, when the answer carries a pending draft, by the approval of the organization's second administrator before any read-back.
    /// </summary>
    private async Task<JsonObject> SaveApprovedAsync(WoQa.Ctx x, ApiClient by, object body, string what)
    {
        var saved = await WoQa.OkAsync(await by.PutAsync(Settings, body), what);
        if (saved["pendingDraft"]?["id"] is { } id)
        {
            var second = await fx.SessionAsync(x.O.Org.Code, x.O.Admin2Email);
            var res = await second.PostAsync($"{Settings}/{(string)id!}/approve", new { });
            Assert.True((int)res.StatusCode is >= 200 and < 300, $"{what}: the second administrator approves the draft, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        }

        return saved;
    }

    private Task<long> SettingsAuditsAsync(WoQa.Ctx x) =>
        fx.CountAsync(x.Org, """
            SELECT count(*) FROM audit.audit_event
            WHERE (action LIKE 'rules.%' OR action LIKE 'workorders.%') AND (coalesce(new_value::text, '') LIKE '%reopen%' OR coalesce(new_value::text, '') LIKE '%closeout%')
            """);

    // ============================================================================ 1. closeout settings

    [Fact] // gap 1 (F90/F92/F97/F98): GET answers the platform defaults (7, false, 6, 1); an administrator's PUT is written as the organization's rule data (workorders.closeout) and audited; a later GET reflects it
    public async Task WOM28_GivenAdministrator_WhenCloseoutSettingsSaved_ThenOrgRuleDataAuditedAndReflected()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-gap-settings");
        var current = await WoQa.OkAsync(await x.Admin.GetAsync(Settings), "GET closeout settings");
        Assert.Equal(7, (int)current["reopenWindowDays"]!);
        Assert.False((bool)current["verifierMayBeCreator"]!);
        Assert.Equal(6, (int)current["failureFieldsMax"]!);
        Assert.Equal(1, (int)current["lowRiskExcludedRankMax"]!);
        var audits = await SettingsAuditsAsync(x);

        await SaveApprovedAsync(x, x.Admin, SettingsBody(current, reopen: 14, creator: true, fields: 5, rank: 2), "PUT closeout settings"); // Run 7 CO-R7-3: approve-then-read

        var after = await WoQa.OkAsync(await x.Admin.GetAsync(Settings), "GET after PUT");
        Assert.Equal(14, (int)after["reopenWindowDays"]!);
        Assert.True((bool)after["verifierMayBeCreator"]!);
        Assert.Equal(5, (int)after["failureFieldsMax"]!);
        Assert.Equal(2, (int)after["lowRiskExcludedRankMax"]!);
        Assert.True(await RuleValueAsync(x, KeyReopenWindow, 14m) >= 1, "the reopen window is the organization's rule data");
        Assert.True(await RuleValueAsync(x, KeyFailureFieldsMax, 5m) >= 1);
        Assert.True(await SettingsAuditsAsync(x) > audits, "the change is audited");
    }

    [Theory] // gap 1 ranges: reopen window 1-365, failure fields 1-6; out of range is a 422 on that field and nothing changes
    [InlineData("reopenWindowDays", 0)]
    [InlineData("reopenWindowDays", 366)]
    [InlineData("failureFieldsMax", 0)]
    [InlineData("failureFieldsMax", 7)]
    public async Task WOM28_GivenOutOfRangeSetting_WhenSaved_Then422OnTheFieldAndUnchanged(string field, int value)
    {
        var x = await WoQa.SetupAsync(fx, "r6a-gap-ranges");
        var current = await WoQa.OkAsync(await x.Admin.GetAsync(Settings), "GET closeout settings");
        var body = field == "reopenWindowDays" ? SettingsBody(current, reopen: value) : SettingsBody(current, fields: value);

        await WoQa.FieldErrorAsync(await x.Admin.PutAsync(Settings, body), field, $"{field} = {value}");

        var after = await WoQa.OkAsync(await x.Admin.GetAsync(Settings), "GET after the refusal");
        Assert.Equal((int)current[field]!, (int)after[field]!);
    }

    [Theory] // gap 1 boundaries: the edges of each range are accepted
    [InlineData(1, 1)]
    [InlineData(365, 6)]
    public async Task WOM28_GivenRangeEdges_WhenSaved_ThenAccepted(int reopen, int fields)
    {
        var x = await WoQa.SetupAsync(fx, $"r6a-gap-edges-{reopen}");
        var current = await WoQa.OkAsync(await x.Admin.GetAsync(Settings), "GET closeout settings");

        await SaveApprovedAsync(x, x.Admin, SettingsBody(current, reopen: reopen, fields: fields), "PUT range edges"); // Run 7 CO-R7-3: approve-then-read

        var after = await WoQa.OkAsync(await x.Admin.GetAsync(Settings), "GET after PUT");
        Assert.Equal(reopen, (int)after["reopenWindowDays"]!);
        Assert.Equal(fields, (int)after["failureFieldsMax"]!);
    }

    [Fact] // gap 1 permission and isolation: a planner (no work_orders.administer) gets 403 on PUT and nothing changes; another organization's PUT never changes A's settings and A's change never shows in B's GET (the route carries no id, so isolation is per organization, not a 404)
    public async Task WOM28_GivenPlannerAndOrgB_WhenSavingSettings_Then403AndIsolated()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-gap-perm");
        var b = await WoQa.SetupAsync(fx, "r6a-gap-perm-b");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pln");
        var current = await WoQa.OkAsync(await x.Admin.GetAsync(Settings), "GET A");

        await WoQa.RefusedAsync(await pln.Client.PutAsync(Settings, SettingsBody(current, reopen: 30)), HttpStatusCode.Forbidden, null, "planner PUT");
        Assert.Equal(0L, await RuleValueAsync(x, KeyReopenWindow, 30m));

        await SaveApprovedAsync(x, x.Admin, SettingsBody(current, reopen: 21), "A PUT"); // Run 7 CO-R7-3: approve-then-read
        var bCurrent = await WoQa.OkAsync(await b.Admin.GetAsync(Settings), "GET B");
        Assert.Equal(7, (int)bCurrent["reopenWindowDays"]!);
        await SaveApprovedAsync(b, b.Admin, SettingsBody(bCurrent, reopen: 40), "B PUT"); // Run 7 CO-R7-3: B's change approved too; A stays unchanged
        Assert.Equal(21, (int)(await WoQa.OkAsync(await x.Admin.GetAsync(Settings), "GET A again"))["reopenWindowDays"]!);
    }

    // ============================================================================ 2. lookups

    [Fact] // gap 2 (F95): GET /work-orders/lookups carries remoteVerificationMethods [{valueId, code, label}] with phone, video, message, in_person
    public async Task WOM28_GivenLookups_WhenRead_ThenRemoteVerificationMethods()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-gap-lookups");
        var lk = await R4aQa.LookupsAsync(x.Admin);
        var methods = lk["remoteVerificationMethods"] is JsonArray a ? a.Select(n => n!.AsObject()).ToList() : [];

        foreach (var code in new[] { "phone", "video", "message", "in_person" })
        {
            var m = Assert.Single(methods, v => (string?)v["code"] == code);
            Assert.Equal(await R4Assets.ListValueAsync(fx, x.Org, RemoteMethodList, code), Guid.Parse((string)m["valueId"]!));
            Assert.False(string.IsNullOrWhiteSpace((string?)m["label"]));
        }
    }

    // ============================================================================ 3. failure data and completer signature on the round

    [Fact] // gap 3: after a breakdown completion each round carries assetFailures per line (ids, labels, other text, failure time or unknown) and completerSignature {signerName, meaning, signedAt}
    public async Task WOM20_GivenBreakdownCompletion_WhenCloseoutRead_ThenRoundCarriesFailuresAndCompleterSignature()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-gap-round");
        var tec = await SignerAsync(fx, x, "TEC", "rnd", x.O.Org.SiteId);
        var (asset, _) = await R4aQa.AssetAsync(x, "Round pump");
        var wo = await InProgressAsync(fx, x, tec, x.TypeCorrective, [asset]);
        var line = R5aQa.LineOf(await WoQa.ViewAsync(x.Admin, wo), asset);
        var picks = await PicksAsync(tec.Client, x.S.PumpClass);
        await CompleteOkAsync(tec.Client, wo, Closeout(failures: [Failure(line, picks, otherText: new() { ["cause"] = "Supplier changed the gasket" })]));

        var view = await CloseoutOkAsync(x.Admin, wo);
        var round = Current(view) ?? (view["rounds"] as JsonArray)?.FirstOrDefault()?.AsObject();
        Assert.NotNull(round);
        var failures = round!["assetFailures"] is JsonArray fa ? fa.Select(n => n!.AsObject()).ToList() : [];
        var f = Assert.Single(failures, v => (string?)v["lineId"] == line.ToString());
        Assert.Equal(picks.First["observed_failure"].ToString(), (string?)f["observedFailureId"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)f["observedFailureLabel"]));
        Assert.Equal(picks.Other["cause"].ToString(), (string?)f["causeId"]);
        Assert.Equal("Supplier changed the gasket", (string?)f["causeOtherText"]);
        foreach (var kind in new[] { "failedComponent", "howDetected", "remedy" })
        {
            Assert.NotNull((string?)f[kind + "Id"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)f[kind + "Label"]), $"{kind}Label");
        }

        Assert.Null((string?)f["mechanismId"]);
        Assert.True((bool?)f["failureTimeUnknown"] ?? false);
        Assert.Null((string?)f["failureOccurredAt"]);

        var sig = round["completerSignature"] as JsonObject;
        Assert.NotNull(sig);
        Assert.Equal(tec.Name, (string?)sig!["signerName"]);
        Assert.Contains("complet", (string?)sig["meaning"] ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull((string?)sig["signedAt"]);
    }

    [Fact] // gap 3: a routine completion's round carries no failure entries (an empty list, not empty rows)
    public async Task WOM20_GivenRoutineCompletion_WhenCloseoutRead_ThenNoFailureEntries()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-gap-round-routine");
        var tec = await SignerAsync(fx, x, "TEC", "rr", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [await LowRiskAssetAsync(fx, x)]);
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found", whatWasDone: null));

        var round = Current(await CloseoutOkAsync(x.Admin, wo));
        Assert.NotNull(round);
        Assert.True(round!["assetFailures"] is null || round["assetFailures"] is JsonArray { Count: 0 }, $"no failure entries: {round.ToJsonString()}");
        Assert.NotNull(round["completerSignature"]);
    }

    // ============================================================================ 4. awaiting verification list view

    [Fact] // gap 4 (F100): view=awaiting_verification lists only Completed orders whose current round awaits verification, within the caller's sites; a mode-none Completed order, an In progress order, another site's and another organization's orders never appear
    public async Task WOM28_GivenOrders_WhenAwaitingVerificationListed_ThenOnlyAwaitingWithinSites()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-gap-awaiting");
        var tec1 = await SignerAsync(fx, x, "TEC", "aw1", x.O.Org.SiteId);
        var awaiting = await SafetyCompletedAsync(fx, x, tec1);
        var none = await InProgressAsync(fx, x, tec1, x.TypeRoutinePm, [await LowRiskAssetAsync(fx, x)], title: "Grease fan bearings");
        await CompleteOkAsync(tec1.Client, none, Closeout("nothing_found", whatWasDone: null));
        var open = await InProgressAsync(fx, x, tec1, x.TypeRoutinePm, [x.SafetyAsset], title: "Still in progress");

        var siteTwoTec = await SignerAsync(fx, x, "TEC", "aw2");
        var body = WoQa.NewWo(x, title: "Depot compressor guard", type: x.TypeSafety, location: x.S.Site2Room, assets: [x.Site2Asset]);
        body["plannedWork"] = true;
        var (other, _) = await WoQa.OrderInAsync(fx, x, "approved", body);
        await R3bQa.AssignOkAsync(x.Admin, other, [siteTwoTec.Id], ack: true, reason: "QA set-up");
        await WoQa.OkAsync(await R4bQa.StartAsync(siteTwoTec.Client, other), "start at site 2");
        await CompleteOkAsync(siteTwoTec.Client, other, Closeout("nothing_found", whatWasDone: "Guard refitted"));
        Assert.Equal("awaiting_verification", (string?)(await CloseoutRowAsync(fx, x.Org, other))["state"]);

        var b = await WoQa.SetupAsync(fx, "r6a-gap-awaiting-b");
        var bTec = await SignerAsync(fx, b, "TEC", "awb", b.O.Org.SiteId);
        var bAwaiting = await SafetyCompletedAsync(fx, b, bTec);

        var siteOneSup = await R3bQa.UserAsync(fx, x, "SUP", "aws", x.O.Org.SiteId);
        var mine = await AwaitingAsync(siteOneSup.Client);
        Assert.Contains(awaiting, mine);
        Assert.DoesNotContain(other, mine); // another site
        Assert.DoesNotContain(none, mine);  // Completed, mode none (recorded)
        Assert.DoesNotContain(open, mine);  // In progress
        Assert.DoesNotContain(bAwaiting, mine); // organization B

        var all = await AwaitingAsync(x.Admin);
        Assert.Contains(awaiting, all);
        Assert.Contains(other, all);
        Assert.DoesNotContain(none, all);
        Assert.DoesNotContain(bAwaiting, all);

        await VerifyOkAsync((await SignerAsync(fx, x, "SUP", "awv")).Client, awaiting);
        Assert.DoesNotContain(awaiting, await AwaitingAsync(x.Admin)); // closed: no longer awaiting
    }

    private static async Task<Guid[]> AwaitingAsync(ApiClient c)
    {
        var node = await R5aQa.OkNodeAsync(await c.GetAsync($"{Base}?view=awaiting_verification&pageSize=100"), "GET awaiting verification");
        return [.. R5aQa.Items(node).Select(WoQa.Id)];
    }

    // ============================================================================ 5. implicit start through "nothing found"

    [Theory] // gap 5 (F99, ST4): "nothing found" on an Approved, Planned or Scheduled order the caller holds, with nothing to acknowledge, starts it (started event flagged implicit_start) and stores every pass/fail result
    [InlineData("approved")]
    [InlineData("planned")]
    [InlineData("scheduled")]
    public async Task MOB24_GivenReadyOrderHeld_WhenNothingFound_ThenImplicitStartAndResultsStored(string status)
    {
        var x = await WoQa.SetupAsync(fx, "r6a-gap-nf");
        var tec = await SignerAsync(fx, x, "TEC", "nf", x.O.Org.SiteId);
        var (t, _) = await R4aQa.PublishedAsync(x.Admin, R4aQa.Unique("Fan check"), [R4aQa.Step("check", "Belt tension ok"), R4aQa.Step("check", "Guard in place")]);
        var wo = await AssignedAsync(fx, x, tec, x.TypeRoutinePm, [await LowRiskAssetAsync(fx, x)], template: t);
        if (status != "approved") await WoQa.StepAsync(x.Admin, wo, status == "planned" ? "plan" : "schedule");
        Assert.Equal(status, await WoQa.DbStatusAsync(fx, x.Org, wo));

        await WoQa.OkAsync(await R4aQa.NothingFoundAsync(tec.Client, wo), "nothing found");

        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(1L, await fx.CountAsync(x.Org,
            "SELECT count(*) FROM app.work_order_status_event WHERE work_order_id = @w AND transition = 'start' AND implicit_start AND from_status = @f", ("w", wo), ("f", status)));
        // Checklists ST4 stores the explicit finding "nothing_found" (WorkOrderStepTests.cs:206 accepts it too); disclosed edit at R6a
        Assert.All(await R4aQa.StepsAsync(tec.Client, wo), s => Assert.Contains((string?)s["result"], new[] { "nothing_found", "passed" }));
    }

    [Fact] // gap 5: a technician who does not hold the order still gets the existing refusal; nothing starts and no result is stored
    public async Task MOB24_GivenOrderNotHeld_WhenNothingFound_ThenExistingRefusalNoStart()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-gap-nf-other");
        var tec = await SignerAsync(fx, x, "TEC", "nfh", x.O.Org.SiteId);
        var stranger = await SignerAsync(fx, x, "TEC", "nfs", x.O.Org.SiteId);
        var (t, _) = await R4aQa.PublishedAsync(x.Admin, R4aQa.Unique("Fan check"), [R4aQa.Step("check", "Belt tension ok")]);
        var wo = await AssignedAsync(fx, x, tec, x.TypeRoutinePm, [await LowRiskAssetAsync(fx, x)], template: t);

        var res = await R4aQa.NothingFoundAsync(stranger.Client, wo);

        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict or HttpStatusCode.NotFound, $"not held: {(int)res.StatusCode} {await BodyAsync(res)}");
        Assert.Equal("approved", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(0L, await fx.StatusEventsAsync(x.Org, wo, "start"));
        Assert.All(await R4aQa.StepsAsync(x.Admin, wo), s => Assert.Equal("pending", (string?)s["result"]));
    }
}
