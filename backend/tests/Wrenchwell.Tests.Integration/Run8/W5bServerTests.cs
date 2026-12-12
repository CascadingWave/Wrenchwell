using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 WIRING ROUND W5b, SERVER side (Developer, red first; K8-102 "SERVER WORK for W5b"; contracts in e2e-mobile/support-w5b.ts).
/// Every fact reaches the routes by URL, so this file compiles today and fails at runtime for the reason named on it.
/// CONTRACTS pinned here:
///  B1. Pre-use submit (POST /scheduling/inspections/preuse/{cycleId}/submit, the route the device uses) accepts occurredAt and
///      lateReason under the late-entry margin rule (workorders.timestamps / workorders.late_margin_minutes, as every other
///      occurredAt): a time beyond the margin with no reason answers 422 and stores nothing; with a reason the submission is stored
///      late (inspection_preuse_check.late_entry, late_reason, occurred_at) and PreuseCheckView carries lateEntry and lateReason.
///  B2. The work order detail on the download feed carries what the failure-code picker needs: closeoutRules.requiredFailureKinds
///      (the closeout view's RequiredFailureKinds) and failureCodes = one entry per required kind {kind, label, codes:[{id, code,
///      label}]}, the codes GET /work-orders/failure-codes offers for the order's asset class (the same rule source).
///  B3. The detail's asset line carries the asset id and code: assetLines [{lineId, assetId, code, name}] (the device renders
///      "code name") and assetId / assetCode of the first line.
///  B4. An asset collection row carries the Asset screen's details and a short history "as of": detail {name, location, className,
///      status, historyAsOf, history:[{occurredAt, eventType, summary}]} from the asset detail and timeline services, read as the
///      caller (an asset the caller may not view carries no detail).
/// NOT RUN against the live stack: run from a side artifacts path, never the default bin. Synthetic data only.
/// K8-109 / K8-110 (W6-F, disclosed QA edit): PMS23_R8 runs its pre-use requests on a host whose IClock is pinned to the later of now
/// and one hour into the cycle's local day (Chicago), so "40 minutes ago" is always inside the cycle day (the B4 ruling refuses a time before it) whatever
/// the wall clock - it no longer fails in the first minutes after local midnight.
/// </summary>
public sealed class W5bServerTests(TestDatabase fx)
{
    /// <summary>K8-110: IClock pinned to one instant (the PMS23_R8 host).</summary>
    private sealed class PinnedClock(DateTimeOffset at) : Wrenchwell.SharedKernel.IClock
    {
        public DateTimeOffset UtcNow => at;
    }

    private sealed record Tech(WoQa.Ctx X, R8.MobileUser U, R3bQa.U Web, R8.MobileSession S);

    private async Task<Tech> TechAsync(string key, string who = "tec")
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, who, WoQa.Roles("TEC"), null);
        var web = new R3bQa.U(u.Id, u.Web, "Mo Bile " + who, u.Email);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, u, web, s);
    }

    private async Task<JsonObject[]> ChangesAsync(string access, string collection)
    {
        var res = await R8.BearerAsync(fx, access, HttpMethod.Get, $"/api/v1/mobile/sync/changes?collection={collection}");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"changes {collection}: expected 200, got {(int)res.StatusCode}: {text}");
        return JsonNode.Parse(text)!["items"] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];
    }

    private static JsonObject Obj(JsonNode? node, string what)
    {
        Assert.True(node is JsonObject, $"{what} is an object: {node?.ToJsonString() ?? "null"}");
        return node!.AsObject();
    }

    private static JsonObject[] Arr(JsonObject o, string key)
    {
        Assert.True(o[key] is JsonArray, $"'{key}' is an array: {o.ToJsonString()}");
        return [.. o[key]!.AsArray().Select(n => n!.AsObject())];
    }

    // ============================================================================ B1 pre-use late entry

    [Fact] // K8-102 (2) / MOB pre-use: an occurredAt beyond the late margin needs a reason (422, nothing stored); with one the submission is stored late and the view says so
    public async Task PMS23_R8_GivenLateOccurredAt_WhenPreuseSubmitted_ThenReasonRequiredAndStoredLate()
    {
        var c = await R3Pm.CtxAsync(fx, "r8-w5b-preuse");
        await R5Ins.AllDaysWorkingAsync(c.Admin, c.Site);
        var asset = await R3Pm.NewAssetAsync(c);
        var pm = await R5Ins.PreusePmAsync(c, asset, await R5Ins.PreuseChecklistAsync(c));
        await R5Ins.SweepAsync(c.Org);
        var localDay = R1b.LocalToday(R5Ins.Chicago);
        var today = R1b.Day(localDay);
        var cycle = (await R5Ins.CycleRowsAsync(fx, c.Org, pm)).Single(x => (string?)x["cycle_key"] == today);
        var cycleId = Guid.Parse((string)cycle["id"]!);

        // K8-110 (W6-F, disclosed edit): the host's IClock is pinned to the later of now and one hour into the cycle's local day, so
        // "40 minutes ago" is beyond the 15-minute margin (rule data) and never before the start of the cycle's own day (the B4
        // ruling) at any wall-clock time. Not midday: a pin earlier than now puts the operator's role grant, made moments ago, in the
        // pinned clock's future (403). The operator signs in on the real-clock host (the TOTP enrolment code is computed on the wall
        // clock) and the session is carried to the pinned host; its expiries are moved past the pin so it never reads as expired.
        var dayStart = SiteDateMath.StartOfLocalDay(localDay, R5Ins.Chicago);
        var signedIn = await R2Pm.UserAsync(fx, c, "OPR", "w5bop", c.Site); // before the pin: its role grant is never in the pin's future
        var now = DateTimeOffset.UtcNow;
        var at = now > dayStart.AddHours(1) ? now : dayStart.AddHours(1);
        await using var pinned = fx.Api.WithWebHostBuilder(b => Microsoft.AspNetCore.TestHost.WebHostBuilderExtensions.ConfigureTestServices(b,
            s => s.AddSingleton<Wrenchwell.SharedKernel.IClock>(new PinnedClock(at))));
        var until = at.AddDays(1);
        await fx.SuperExecAsync("UPDATE app.session SET idle_expires_at = @t, absolute_expires_at = @t, row_version = row_version + 1 WHERE user_id = @u AND ended_at IS NULL",
            ("t", until), ("u", signedIn.Id));
        var op = new { Client = signedIn.Client.Clone(pinned) };
        var view = await R5Ins.PreuseCheckOkAsync(op.Client, cycleId);

        var occurred = at.AddMinutes(-40);
        var body = R5Ins.PreuseBody(view);
        body["occurredAt"] = occurred;
        var refused = await R5Ins.SubmitPreuseAsync(op.Client, cycleId, body);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode); // RED today: occurredAt is ignored and the check is stored on time
        Assert.Empty(await R5Ins.PreuseRowsAsync(fx, c.Org, pm));

        body["lateReason"] = "No signal in the yard (synthetic)";
        var stored = await R5Ins.SubmitPreuseOkAsync(op.Client, cycleId, body);
        Assert.True((bool?)stored["lateEntry"] == true, $"the view says late: {stored.ToJsonString()}");
        Assert.Equal("No signal in the yard (synthetic)", (string?)stored["lateReason"]);
        var row = Assert.Single(await R5Ins.PreuseRowsAsync(fx, c.Org, pm));
        Assert.True((bool?)row["late_entry"] == true, $"the row is stored late: {row.ToJsonString()}");
        var again = await R5Ins.PreuseCheckOkAsync(op.Client, cycleId);
        Assert.True((bool?)again["lateEntry"] == true);
    }

    // ============================================================================ B2 + B3 failure codes and the asset line on the detail

    [Fact] // K8-102 (4) / MOB-24-R8-AC2: the downloaded detail carries the required failure kinds and their offered codes, and the asset line's id and code
    public async Task MOB24_R8_AC2_GivenFailureRequiredOrder_WhenDetailDownloaded_ThenRequiredKindsCodesAndAssetLine()
    {
        var t = await TechAsync("r8-w5b-failure");
        var x = t.X;
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: "W5b breakdown on the pump", type: x.TypeCorrective, assets: [x.PlainAsset]));
        await R3bQa.AssignOkAsync(x.Admin, wo, [t.U.Id], ack: true, reason: "QA W5b set-up");

        var closeout = await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/work-orders/{wo}/closeout"));
        var required = (closeout["requiredFailureKinds"] as JsonArray ?? []).Select(n => (string)n!).ToArray();
        Assert.True((bool?)closeout["failureRequired"] == true && required.Length > 0, $"precondition: a corrective order requires failure codes: {closeout.ToJsonString()}");

        var row = (await ChangesAsync(t.S.AccessToken, "work_order")).SingleOrDefault(r => (string?)r["id"] == wo.ToString());
        Assert.NotNull(row);
        var detail = Obj(row!["detail"], "detail");
        var rules = Obj(detail["closeoutRules"], "closeoutRules");
        Assert.True(rules["requiredFailureKinds"] is JsonArray, $"RED today: closeoutRules carries requiredFailureKinds: {rules.ToJsonString()}");
        Assert.Equal(required, rules["requiredFailureKinds"]!.AsArray().Select(n => (string)n!).ToArray());
        var codes = Arr(detail, "failureCodes");
        Assert.Equal(required, codes.Select(k => (string)k["kind"]!).ToArray());
        var offered = await R2.OkJsonAsync(await x.Admin.GetAsync("/api/v1/work-orders/failure-codes"));
        foreach (var kind in codes)
        {
            Assert.False(string.IsNullOrEmpty((string?)kind["label"]));
            var mine = Arr(kind, "codes").Select(cd => (string)cd["id"]!).ToHashSet();
            Assert.NotEmpty(mine);
            var server = (offered["items"] as JsonArray ?? []).OfType<JsonObject>().Where(o => (string?)o["kind"] == (string?)kind["kind"]).Select(o => (string)o["id"]!).ToHashSet();
            Assert.True(server.SetEquals(mine), $"kind {kind["kind"]}: the detail offers exactly the server's codes");
        }

        // B3: the asset line
        var lines = Arr(detail, "assetLines");
        var line = Assert.Single(lines);
        Assert.Equal(x.PlainAsset.ToString(), (string?)line["assetId"]);
        Assert.False(string.IsNullOrEmpty((string?)line["code"]));
        Assert.False(string.IsNullOrEmpty((string?)line["name"]));
        Assert.NotNull(line["lineId"]);
        Assert.Equal(x.PlainAsset.ToString(), (string?)detail["assetId"]);
        Assert.Equal((string?)line["code"], (string?)detail["assetCode"]);
    }

    // ============================================================================ B4 asset details and history

    [Fact] // K8-102 / scr-mob-asset: an in-scope asset row carries the details and a short history "as of" (from the asset services)
    public async Task MOB12_GivenAssetInScope_WhenAssetsDownloaded_ThenDetailsAndHistoryAsOf()
    {
        var t = await TechAsync("r8-w5b-asset");
        var x = t.X;
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: "W5b order on the pump", type: x.TypeCorrective, assets: [x.PlainAsset]));
        await R3bQa.AssignOkAsync(x.Admin, wo, [t.U.Id], ack: true, reason: "QA W5b set-up");
        var server = await R2.OkJsonAsync(await x.Admin.GetAsync($"/api/v1/assets/{x.PlainAsset}"));

        var row = (await ChangesAsync(t.S.AccessToken, "asset")).SingleOrDefault(r => (string?)r["id"] == x.PlainAsset.ToString());
        Assert.NotNull(row);
        var detail = Obj(row!["detail"], "RED today: the asset row's detail");
        Assert.Equal((string?)server["name"], (string?)detail["name"]);
        Assert.Equal((string?)server["className"], (string?)detail["className"]);
        Assert.Equal((string?)server["locationPath"], (string?)detail["location"]);
        Assert.Equal((string?)server["status"], (string?)detail["status"]);
        Assert.NotNull(detail["historyAsOf"]);
        Assert.True(detail["history"] is JsonArray, $"history is an array: {detail.ToJsonString()}");

        // the fetch answers the same detail
        var fetched = await R8.JsonAsync(await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/sync/fetch",
            new { collection = "asset", ids = new[] { x.PlainAsset } }));
        var one = Assert.Single((fetched["items"] as JsonArray ?? []).OfType<JsonObject>());
        Assert.Equal((string?)server["className"], (string?)Obj(one["detail"], "fetched detail")["className"]);
    }
}
