using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5a, per-asset outcomes and asset lines on an open order (WOM-12 AC1/AC2/AC5, WOM-19 AC3, WOM-08 AC3; WorkOrders spec 4.2;
/// contract F72, F74). The asset line holds the outcome and failure time (unknown is a flag, never blank); lines are added and removed
/// (marked removed with a reason, never deleted; refused when the line has work); the derived safety flag is recomputed on add and
/// remove and never silently clears an override. Routes: <see cref="R5aQa"/> E12, E13.
/// Not covered here: WOM-12-AC4 "All pass" (no route in the R5a contract; Gate 3) and the closeout roll-up of WOM-12-AC1 (R6).
/// </summary>
public sealed class AssetOutcomeTests(TestDatabase fx)
{
    [Fact] // WOM-12-AC1 (R5a part) / F72: an outcome on each of five lines is stored on its own line; the view carries each line's outcome
    public async Task WOM12_AC1_GivenFiveAssetRound_WhenOutcomeOnEachLine_ThenFiveOutcomesOnTheirLines()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-out-round");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "rnd", x.O.Org.SiteId);
        var assets = new List<Guid>();
        for (var i = 0; i < 5; i++) assets.Add((await R4aQa.AssetAsync(x, $"Round fan {i + 1}")).Asset);
        var wo = await InProgressAsync(fx, x, tec, [.. assets]);
        var view = await WoQa.ViewAsync(tec.Client, wo);

        foreach (var a in assets) await WoQa.OkAsync(await OutcomeAsync(fx, tec.Client, x.Org, wo, LineOf(view, a), "done"), "outcome done");

        var lines = Lines(await WoQa.ViewAsync(x.Admin, wo));
        Assert.Equal(5, lines.Length);
        Assert.All(lines, l => Assert.Equal("done", (string?)l["outcome"]));
        Assert.Equal(5L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_asset WHERE work_order_id = @w AND outcome = 'done'", ("w", wo)));
        Assert.Equal(5L, await AuditAsync(fx, x.Org, OutcomeRecorded, wo));
    }

    [Fact] // WOM-12-AC2: failure data on one line of five attaches to that line only; one outcome_recorded event names the line
    public async Task WOM12_AC2_GivenFiveLines_WhenOneFails_ThenFailureOnThatLineOnly()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-out-fail");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "fai", x.O.Org.SiteId);
        var assets = new List<Guid>();
        for (var i = 0; i < 5; i++) assets.Add((await R4aQa.AssetAsync(x, $"Failure fan {i + 1}")).Asset);
        var wo = await InProgressAsync(fx, x, tec, [.. assets]);
        var line = LineOf(await WoQa.ViewAsync(tec.Client, wo), assets[2]);
        var failedAt = DateTimeOffset.UtcNow.AddHours(-6);

        await WoQa.OkAsync(await OutcomeAsync(fx, tec.Client, x.Org, wo, line, "failed", failedAt, notes: "Bearing seized"), "failed");

        Assert.Equal("failed|true|false|Bearing seized", await LineRowAsync(fx, x.Org, line));
        Assert.Equal(4L, await fx.CountAsync(x.Org,
            "SELECT count(*) FROM app.work_order_asset WHERE work_order_id = @w AND id <> @l AND outcome IS NULL AND failure_occurred_at IS NULL AND NOT failure_time_unknown", ("w", wo), ("l", line)));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, OutcomeRecorded, wo));
        Assert.Contains(line.ToString(), await AuditTextAsync(fx, x.Org, OutcomeRecorded, wo) + " " + await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(entity_id::text, ','), '') FROM audit.audit_event WHERE action = @a", ("a", OutcomeRecorded))), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // WOM-19-AC3 / F72: failed with no time and not unknown is refused (422 failureOccurredAt); with unknown it is stored as the flag, not a blank time
    public async Task WOM19_AC3_GivenFailureTimeUnknown_WhenSaved_ThenFlagStoredNeverBlank()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-out-unknown");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "unk", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var line = LineOf(await WoQa.ViewAsync(tec.Client, wo), x.PlainAsset);

        await WoQa.FieldErrorAsync(await OutcomeAsync(fx, tec.Client, x.Org, wo, line, "failed"), "failureOccurredAt", "failed with no time");
        Assert.Equal("|false|false|", await LineRowAsync(fx, x.Org, line));

        await WoQa.OkAsync(await OutcomeAsync(fx, tec.Client, x.Org, wo, line, "failed", failureTimeUnknown: true, notes: "Found next morning"), "unknown");
        Assert.Equal("failed|false|true|Found next morning", await LineRowAsync(fx, x.Org, line));
        var seen = Lines(await WoQa.ViewAsync(tec.Client, wo)).Single();
        Assert.True((bool)seen["failureTimeUnknown"]!);
    }

    [Fact] // F72 / checklist floor: an unknown outcome value 422; a failure time in the future 422; a stale line row version 412; nothing stored
    public async Task WOM12_GivenBadOutcomeInput_WhenSaved_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-out-bad");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "bad", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var line = LineOf(await WoQa.ViewAsync(tec.Client, wo), x.PlainAsset);
        var rv = await LineRvAsync(fx, tec.Client, x.Org, wo, line);

        await WoQa.FieldErrorAsync(await OutcomeAsync(fx, tec.Client, x.Org, wo, line, "exploded"), "outcome", "unknown outcome");
        await WoQa.FieldErrorAsync(await OutcomeAsync(fx, tec.Client, x.Org, wo, line, "failed", DateTimeOffset.UtcNow.AddDays(2)), "failureOccurredAt", "future failure");
        Assert.Equal((HttpStatusCode)412, (await OutcomeAsync(fx, tec.Client, x.Org, wo, line, "done", rowVersion: rv + 5)).StatusCode);
        Assert.Equal("|false|false|", await LineRowAsync(fx, x.Org, line));
    }

    [Fact] // WOM-12-AC5: without work_orders.edit adding a line is refused (403); the auditor cannot record an outcome (403); org B gets 404; an asset of another site outside the editor's scope 404; unauthenticated 401
    public async Task WOM12_AC5_GivenNoPermissionOtherOrgOrForeignSite_WhenChangingLines_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-out-perm");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "opm", x.O.Org.SiteId);
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "aud");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pln", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var line = LineOf(await WoQa.ViewAsync(tec.Client, wo), x.PlainAsset);
        var (extra, _) = await R4aQa.AssetAsync(x, "Extra pump");

        await WoQa.RefusedAsync(await AddLineAsync(tec.Client, wo, extra), HttpStatusCode.Forbidden, null, "technician adds a line");
        await WoQa.RefusedAsync(await OutcomeAsync(fx, aud.Client, x.Org, wo, line, "done"), HttpStatusCode.Forbidden, null, "auditor outcome");
        await WoQa.RefusedAsync(await AddLineAsync(pln.Client, wo, x.Site2Asset), HttpStatusCode.NotFound, null, "asset outside the planner's sites");
        var other = await WoQa.SetupAsync(fx, "r5a-out-perm-b");
        await WoQa.RefusedAsync(await AddLineAsync(other.Admin, wo, other.PlainAsset), HttpStatusCode.NotFound, null, "org B add");
        await WoQa.RefusedAsync(await OutcomeAsync(fx, other.Admin, x.Org, wo, line, "done", rowVersion: 1), HttpStatusCode.NotFound, null, "org B outcome");
        await WoQa.RefusedAsync(await AddLineAsync(x.Admin, wo, other.PlainAsset), HttpStatusCode.NotFound, null, "org B's asset");
        Assert.Equal(HttpStatusCode.Unauthorized, (await AddLineAsync(new ApiClient(fx.Api), wo, extra)).StatusCode);
        Assert.Single(Lines(await WoQa.ViewAsync(x.Admin, wo)));
        Assert.Equal("|false|false|", await LineRowAsync(fx, x.Org, line));
    }

    [Fact] // F72: a planner adds a line to an open order (added audited) and removes it with a reason: the row is marked removed (never deleted), it leaves the view, removed audited; a blank reason 422; no DELETE route
    public async Task WOM12_GivenOpenOrder_WhenLineAddedAndRemoved_ThenMarkedRemovedWithReason()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-out-lines");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "lin", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pln", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var (extra, _) = await R4aQa.AssetAsync(x, "Added pump");

        await CreatedOrOkAsync(await AddLineAsync(pln.Client, wo, extra), "add line");
        var line = LineOf(await WoQa.ViewAsync(pln.Client, wo), extra);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, LineAdded, wo));

        await WoQa.FieldErrorAsync(await RemoveLineAsync(pln.Client, wo, line, "  "), "reason", "blank reason");
        var delete = await pln.Client.SendAsync(HttpMethod.Delete, $"{Base}/{wo}/assets/{line}", null);
        Assert.True(delete.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"no DELETE route: {(int)delete.StatusCode}");

        await WoQa.OkAsync(await RemoveLineAsync(pln.Client, wo, line, "Wrong pump chosen"), "remove line");
        Assert.DoesNotContain(Lines(await WoQa.ViewAsync(pln.Client, wo)), l => (string?)l["lineId"] == line.ToString());
        Assert.Equal("true|Wrong pump chosen|true", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT (removed_at IS NOT NULL)::text || '|' || coalesce(removal_reason, '') || '|' || (removed_by IS NOT NULL)::text FROM app.work_order_asset WHERE id = @l", ("l", line))));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, LineRemoved, wo));
    }

    [Fact] // F72: a line with recorded downtime is refused removal (409 asset_line_has_work) and stays on the order
    public async Task WOM12_GivenLineWithDowntime_WhenRemoved_ThenRefusedHasWork()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-out-haswork");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "hwk", x.O.Org.SiteId);
        var (a1, _) = await R4aQa.AssetAsync(x, "Work pump A");
        var (a2, _) = await R4aQa.AssetAsync(x, "Work pump B");
        var wo = await InProgressAsync(fx, x, tec, [a1, a2]);
        await DowntimeOkAsync(tec.Client, wo, a2, true, reasonId: await ReasonAsync(fx, x.Org));
        var line = LineOf(await WoQa.ViewAsync(x.Admin, wo), a2);

        await WoQa.RefusedAsync(await RemoveLineAsync(x.Admin, wo, line), HttpStatusCode.Conflict, LineHasWork, "remove a line with downtime");
        Assert.Equal(2, Lines(await WoQa.ViewAsync(x.Admin, wo)).Length);
    }

    [Fact] // WOM-08-AC3 / F72: two assets, one safety-critical -> flagged; removing the flagged asset re-derives the flag (cleared, safety_unflagged audited)
    public async Task WOM08_AC3_GivenFlaggedAssetRemoved_WhenNoOverride_ThenFlagRederivedAndUnflaggedAudited()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-out-safety");
        var (wo, view) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, assets: [x.PlainAsset, x.SafetyAsset]));
        Assert.True((bool)view["safetyFlag"]!);

        await WoQa.OkAsync(await RemoveLineAsync(x.Admin, wo, LineOf(view, x.SafetyAsset), "Boiler pump not part of this job"), "remove safety line");
        Assert.False((bool)(await WoQa.ViewAsync(x.Admin, wo))["safetyFlag"]!);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, SafetyUnflagged, wo));

        await CreatedOrOkAsync(await AddLineAsync(x.Admin, wo, x.SafetyAsset), "add it back");
        Assert.True((bool)(await WoQa.ViewAsync(x.Admin, wo))["safetyFlag"]!);
        Assert.True(await WoQa.AuditAsync(fx, x.Org, "workorders.workorder.safety_flagged", wo) >= 2, "the re-derived flag is audited again");
    }

    [Fact] // WOM-08-AC3 "unless an override exists": an overridden flag is not silently cleared when the flagged asset is removed
    public async Task WOM08_AC3_GivenOverriddenFlag_WhenFlaggedAssetRemoved_ThenFlagKept()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-out-override");
        var (wo, view) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, assets: [x.PlainAsset, x.SafetyAsset]));
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "ovr", x.O.Org.SiteId); // the requester (x.Admin) may not override its own order (spec 7.2)
        view = await WoQa.OkAsync(await sup.Client.PostAsync($"{Base}/{wo}/safety-flag", new { flag = true, reason = "Confined space entry on this job", rowVersion = WoQa.Rv(view) }), "override on");
        Assert.True((bool)view["safetyFlagOverridden"]!);

        await WoQa.OkAsync(await RemoveLineAsync(x.Admin, wo, LineOf(view, x.SafetyAsset), "Boiler pump not part of this job"), "remove safety line");
        var after = await WoQa.ViewAsync(x.Admin, wo);
        Assert.True((bool)after["safetyFlag"]!);
        Assert.True((bool)after["safetyFlagOverridden"]!);
        Assert.Equal(0L, await AuditAsync(fx, x.Org, SafetyUnflagged, wo));
    }
}
