using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R7 PEN-53 (offline status cache for holds: the SERVER contract only; D26: the device cache and the "status unverified" display are Run 8
/// work, deferred because Run 8 has not merged, so no client test is written here), red first. Contract: R7Support.cs T1, T8. "Depot North" is
/// x.South, "Depot South" x.Main. Holds are placed and released on the mutable clock (the entries' 2027-04-02 instants); as_of is the DATABASE clock
/// and is asserted between two database reads. Synthetic data only.
/// </summary>
public sealed class R7HoldStatusTests(TestDatabase fx)
{
    private sealed record W(R9Calc.Ctx X, R6Q.AssetRef Truck12, R6Q.AssetRef Truck14, Guid Hold, R2Pack.Person Viewer);

    private async Task<W> DepotAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        var t12 = await R6Q.AssetAsync(fx, x, x.South, "Truck 12", "TRK-12");
        var t14 = await R6Q.AssetAsync(fx, x, x.South, "Truck 14", "TRK-14");
        var reason = await R5.ListValueAsync(fx, x, "Hold reason", R5.Sprinkler, "Sprinkler impairment");
        Now = Utc(2027, 4, 2, 13, 10);
        var hold = await R5.HoldAsync(x.AdminA, R5.HoldBody("asset", t12.Id, reason, "Brake light out, parked at the fence (QA)"));
        var viewer = await R4P.PersonAsync(fx, x, "Dex", [x.South], "assets.view", "locations.view");
        return new W(x, t12, t14, hold, viewer);
    }

    private static string List(Guid site, DateTimeOffset? since = null) =>
        $"{HoldStatus}?siteId={site}&site_id={site}" + (since is { } s ? $"&changedSince={Uri.EscapeDataString(s.ToString("O"))}&changed_since={Uri.EscapeDataString(s.ToString("O"))}" : string.Empty);

    [Fact] // PEN-53-AC1: at 2027-04-02T15:30Z the site list answers as_of (database clock at the read), staleness_limit_minutes 60, Truck 12 held since 13:10Z with the hold, Truck 14 none; the asset detail gains hold_status and hold_status_as_of
    public async Task PEN53_AC1_GivenHeldAndFreeAssets_WhenListRead_ThenAsOfLimitAndStatuses()
    {
        var w = await DepotAsync("r7h-ac1");
        Now = Utc(2027, 4, 2, 15, 30);
        var before = await DbNowAsync(fx);
        var body = await R9Calc.OkAsync(await w.Viewer.Client.GetAsync(List(w.X.South)), "GET /hold-status");
        var after = await DbNowAsync(fx);
        Assert.InRange(At(P(body, "as_of")), before.AddMilliseconds(-5), after.AddMilliseconds(5));
        Assert.Equal(60L, N(body, "staleness_limit_minutes"));
        var held = SubjectOf(body, w.Truck12.Id);
        Assert.Equal(("asset", "held"), (S(held, "subject_kind"), S(held, "status")));
        var h = Assert.Single(Arr(held, "holds"));
        Assert.Equal(w.Hold.ToString(), S(h, "hold_id"));
        Assert.Equal(Utc(2027, 4, 2, 13, 10), At(P(h, "since")));
        Assert.Equal("none", S(SubjectOf(body, w.Truck14.Id), "status"));
        Assert.Empty(Arr(SubjectOf(body, w.Truck14.Id), "holds"));

        var one = Subject(await R9Calc.OkAsync(await w.Viewer.Client.GetAsync($"{ApiV1}/assets/{w.Truck12.Id}/hold-status"), "GET one subject"));
        Assert.Equal("held", S(one, "status"));
        var detail = await R9Calc.OkAsync(await w.Viewer.Client.GetAsync($"{ApiV1}/assets/{w.Truck12.Id}"), "GET asset detail");
        Assert.Equal("held", S(detail, "hold_status"));
        Assert.NotNull(P(detail, "hold_status_as_of"));
    }

    [Fact] // PEN-53-AC2: the hold released at 16:00Z: a read with changed_since 15:30Z returns only Truck 12, status none, with a new as_of; Truck 14 is not returned
    public async Task PEN53_AC2_GivenReleaseAfterLastRead_WhenDeltaRead_ThenOnlyChangedSubjectCleared()
    {
        var w = await DepotAsync("r7h-ac2");
        Now = Utc(2027, 4, 2, 15, 30);
        var first = At(P(await R9Calc.OkAsync(await w.Viewer.Client.GetAsync(List(w.X.South)), "first read"), "as_of"));
        Now = Utc(2027, 4, 2, 16);
        await R9Calc.OkAsync(await R5.RestoreAsync(w.X.AdminA, w.Hold), "release (no clearance rule: cleared)");
        var delta = await R9Calc.OkAsync(await w.Viewer.Client.GetAsync(List(w.X.South, Utc(2027, 4, 2, 15, 30))), "delta read");
        var subjects = Arr(delta, "subjects");
        var only = Assert.Single(subjects);
        Assert.Equal((w.Truck12.Id.ToString(), "none"), (S(only, "subject_id"), S(only, "status")));
        Assert.True(At(P(delta, "as_of")) >= first, "a new as_of");
    }

    [Fact] // PEN-53-AC3 (negative): offline.status_staleness_minutes 2 and 5000 answer 422 staleness_limit_invalid and the value stays 60; a user without configuration.administer gets 403
    public async Task PEN53_AC3_GivenOutOfRangeLimit_WhenPut_Then422Unchanged()
    {
        var w = await DepotAsync("r7h-ac3");
        await R9Calc.RefusedAsync(await PutStalenessAsync(w.X.AdminA, 2), 422, StalenessInvalid, null, "limit 2");
        await R9Calc.RefusedAsync(await PutStalenessAsync(w.X.AdminA, 5000), 422, StalenessInvalid, null, "limit 5000");
        Assert.Equal(60L, N(await R9Calc.OkAsync(await w.Viewer.Client.GetAsync(List(w.X.South)), "read"), "staleness_limit_minutes"));
        var viewer = await R4P.PersonAsync(fx, w.X, "Cal", [w.X.South], "configuration.view", "assets.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await PutStalenessAsync(viewer.Client, 30)).StatusCode);
        await R9Calc.OkAsync(await PutStalenessAsync(w.X.AdminA, 5), "control: the boundary 5 is accepted");
    }

    [Fact] // PEN-53-AC4: Alpha's Depot North user asking for Bravo's held asset, Alpha's Depot South held asset, and the Depot South list: the unknown-id 404 each time and no list includes them; negative control: Bravo's and the Depot South users get 200
    public async Task PEN53_AC4_GivenOtherOrganizationAndOtherSite_WhenRead_Then404()
    {
        var bravo = await R2Pack.OrgAsync(fx, "r7h-ac4b"); // first: OrgAsync resets the clock to 2027-01-04, before the Alpha viewer's role date
        var w = await DepotAsync("r7h-ac4a");
        var bTruck = await R6Q.AssetAsync(fx, bravo, bravo.South, "Truck 77", "TRK-77");
        var bReason = await R5.ListValueAsync(fx, bravo, "Hold reason", R5.Sprinkler, "Sprinkler impairment");
        await R5.HoldAsync(bravo.AdminA, R5.HoldBody("asset", bTruck.Id, bReason, "Bravo hold (QA)"));
        var southTruck = await R6Q.AssetAsync(fx, w.X, w.X.Main, "Truck 20", "TRK-20");
        var reason = await R5.ListValueAsync(fx, w.X, "Hold reason", R5.Sprinkler, "Sprinkler impairment");
        await R5.HoldAsync(w.X.AdminA, R5.HoldBody("asset", southTruck.Id, reason, "Depot South hold (QA)"));
        var c = w.Viewer.Client;
        var unknown = $"{ApiV1}/assets/{Guid.CreateVersion7()}/hold-status";
        await SameAsUnknownAsync(c, $"{ApiV1}/assets/{bTruck.Id}/hold-status", unknown, "Bravo's truck");
        await SameAsUnknownAsync(c, $"{ApiV1}/assets/{southTruck.Id}/hold-status", unknown, "the Depot South truck");
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(List(w.X.Main))).StatusCode);
        var own = await TextAsync(await c.GetAsync(List(w.X.South)));
        foreach (var id in new[] { bTruck.Id, southTruck.Id }) Assert.DoesNotContain(id.ToString(), own, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await bravo.AdminA.GetAsync($"{ApiV1}/assets/{bTruck.Id}/hold-status")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.X.OutOfSite.GetAsync($"{ApiV1}/assets/{southTruck.Id}/hold-status")).StatusCode);
    }

    private static string Shape(JsonObject subject)
    {
        var copy = (JsonNode.Parse(subject.ToJsonString()) as JsonObject)!;
        foreach (var k in new[] { "subjectId", "subject_id", "asOf", "as_of" }) copy.Remove(k);
        return copy.ToJsonString();
    }

    [Fact] // PEN-53-AC5 (D14): a visibility rule hiding the hold record type from the Operator role: the Operator's read of the held asset says none, is shaped exactly like an asset without a hold, and no list reveals it; control: the administrator sees held
    public async Task PEN53_AC5_GivenHiddenHoldType_WhenOperatorReads_ThenLooksLikeNoHold()
    {
        var w = await DepotAsync("r7h-ac5");
        var operatorRole = await fx.RoleIdAsync(w.X.Org, BaselineRoles.OperatorDriver);
        await R4P.RuleOkAsync(w.X.AdminA, "record_type", "hold", null, operatorRole, "hide");
        var op = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.OperatorDriver, "Otto", w.X.South);
        Now = Utc(2027, 4, 2, 15, 30);
        var held = Subject(await R9Calc.OkAsync(await op.Client.GetAsync($"{ApiV1}/assets/{w.Truck12.Id}/hold-status"), "operator reads Truck 12"));
        var free = Subject(await R9Calc.OkAsync(await op.Client.GetAsync($"{ApiV1}/assets/{w.Truck14.Id}/hold-status"), "operator reads Truck 14"));
        Assert.Equal("none", S(held, "status"));
        Assert.Equal(Shape(free), Shape(held));
        var list = await R9Calc.OkAsync(await op.Client.GetAsync(List(w.X.South)), "operator list");
        Assert.Equal("none", S(SubjectOf(list, w.Truck12.Id), "status"));
        Assert.DoesNotContain(w.Hold.ToString(), list.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("held", S(Subject(await R9Calc.OkAsync(await w.X.AdminA.GetAsync($"{ApiV1}/assets/{w.Truck12.Id}/hold-status"), "admin reads")), "status")); // control
    }

    [Fact] // PEN-53-AC6: the limit set from 60 to 30 writes the existing rule-value change audit row (old 60, new 30, actor) in the same transaction and the next read answers 30; with that audit write refused the value stays
    public async Task PEN53_AC6_GivenLimitChange_WhenPut_ThenAuditedInSameTransaction()
    {
        var w = await DepotAsync("r7h-ac6");
        var mark = await fx.CountAsync(w.X.Org, "SELECT coalesce(max(seq), 0) FROM audit.audit_event");
        await R9Calc.OkAsync(await PutStalenessAsync(w.X.AdminA, 30), "limit 30");
        Assert.Equal(30L, N(await R9Calc.OkAsync(await w.Viewer.Client.GetAsync(List(w.X.South)), "read"), "staleness_limit_minutes"));
        var rows = await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, """
            SELECT action || '|' || actor_id::text || '|' || coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') FROM audit.audit_event
            WHERE seq > @s AND (coalesce(old_value::text, '') || coalesce(new_value::text, '')) LIKE '%offline.status_staleness_minutes%' ORDER BY seq
            """, ("s", mark)));
        var row = Assert.Single(rows);
        Assert.Contains(w.X.AdminAId.ToString(), row, StringComparison.Ordinal);
        Assert.Contains("60", row.Split('|')[2], StringComparison.Ordinal);
        Assert.Contains("30", row.Split('|')[2], StringComparison.Ordinal);
        var action = row.Split('|')[0];
        var refused = await R9Calc.WithAuditRefusedAsync(fx, w.X.Org, action, () => PutStalenessAsync(w.X.AdminA, 45));
        Assert.False(refused.IsSuccessStatusCode, "the change fails when its audit row cannot be written");
        Assert.Equal(30L, N(await R9Calc.OkAsync(await w.Viewer.Client.GetAsync(List(w.X.South)), "read after the refused change"), "staleness_limit_minutes"));
    }
}
