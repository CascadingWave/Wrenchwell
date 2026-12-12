using System.Net;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R7aQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7a, the planning seams WOM-07 (planned/unplanned, broke into the schedule; AC1-AC5) and WOM-45 (PM link and generated flag;
/// AC1-AC5). Spec 4.1, 7.4, 10.4; F128. Assumption H12 (R7aQa). Module B is absent: a generated or PM-linked order and a broke-in value
/// are set by fixture. Spec-accuracy notes: the entry's broke_into_week is the built broke_into_schedule; the override permission is the
/// contract's work_orders.override (the entry says work_orders.edit).
/// </summary>
public sealed class SeamTests(TestDatabase fx)
{
    private static readonly Guid Pm = Guid.CreateVersion7();

    // ============================================================================ WOM-07

    [Theory] // WOM-07-AC1: the planned flag chosen on create is stored, shown and carried by the created event
    [InlineData(true)]
    [InlineData(false)]
    public async Task WOM07_AC1_GivenPlannedChoice_WhenCreated_ThenStoredAndInCreatedEvent(bool planned)
    {
        var x = await SetupAsync(fx, "r7a-seam-ac1");
        var body = NewWo(x, title: "Planned flag " + Stamp(), type: x.TypeCorrective);
        body["plannedWork"] = planned;
        var view = await CreateOkAsync(x.Admin, body);

        Assert.Equal(planned, (bool)view["plannedWork"]!);
        Assert.Equal(planned.ToString().ToLowerInvariant(), await OrderColumnAsync(fx, x.Org, Id(view), "planned_work"));
        Assert.Matches(new Regex($"\"planned_work\":\\s*{planned.ToString().ToLowerInvariant()}"), await AuditTextAsync(fx, x.Org, "workorders.workorder.created", Id(view)));
    }

    [Fact] // WOM-07-AC3: broke-in is null on create and in the list and view ("Not evaluated" on screen, never false)
    public async Task WOM07_AC3_GivenNewOrder_WhenReadAndListed_ThenBrokeInNull()
    {
        var x = await SetupAsync(fx, "r7a-seam-ac3");
        var title = "Broke-in unknown " + Stamp();
        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, title: title)));

        var view = await ViewAsync(x.Admin, wo);
        Assert.True(view.ContainsKey("brokeIntoSchedule"), "the view exposes brokeIntoSchedule (F128)");
        Assert.Null(view["brokeIntoSchedule"]);
        Assert.Equal(string.Empty, await OrderColumnAsync(fx, x.Org, wo, "broke_into_schedule"));
        var item = Items(await ListOkAsync(x.Admin, ("q", title))).Single();
        Assert.True(item.ContainsKey("brokeIntoSchedule"));
        Assert.Null(item["brokeIntoSchedule"]);
    }

    [Fact] // WOM-07-AC4: without the override permission 403; blank reason 422 on reason; with a reason the value changes, who and why stored, audited with old, new and reason
    public async Task WOM07_AC4_GivenBrokeInSet_WhenOverridden_Then403Then422ThenChangedAndAudited()
    {
        var x = await SetupAsync(fx, "r7a-seam-ac4");
        var (wo, _) = await OrderInAsync(fx, x, "approved");
        await SetBrokeInAsync(fx, wo, true);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "r7abrk");
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "r7abrs");

        Assert.Equal(HttpStatusCode.Forbidden, (await BrokeInAsync(tec.Client, wo, false, "Was planned last week", rvFrom: x.Admin)).StatusCode);
        await FieldErrorAsync(await BrokeInAsync(sup.Client, wo, false, "  "), "reason", "override without a reason");
        Assert.Equal("true", await OrderColumnAsync(fx, x.Org, wo, "broke_into_schedule"));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, BrokeInOverridden, wo));

        var view = await OkAsync(await BrokeInAsync(sup.Client, wo, false, "Was on last week's schedule; the freeze point moved"), "override broke-in");
        Assert.False((bool)view["brokeIntoSchedule"]!);
        Assert.Equal("false", await OrderColumnAsync(fx, x.Org, wo, "broke_into_schedule"));
        Assert.Contains("freeze point moved", await OrderColumnAsync(fx, x.Org, wo, "broke_in_override_reason"), StringComparison.Ordinal);
        Assert.Equal(sup.Id.ToString(), await OrderColumnAsync(fx, x.Org, wo, "broke_in_overridden_by"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, BrokeInOverridden, wo));
        var text = await AuditTextAsync(fx, x.Org, BrokeInOverridden, wo);
        Assert.Contains("true", text, StringComparison.Ordinal);
        Assert.Contains("false", text, StringComparison.Ordinal);
        Assert.Contains("freeze point moved", text, StringComparison.Ordinal);
    }

    [Fact] // F128 fork "overriding null": an unknown (null) value may be set by an override with a reason (sticky), audited old null
    public async Task WOM07_AC4_GivenUnknownBrokeIn_WhenOverriddenWithReason_ThenSet()
    {
        var x = await SetupAsync(fx, "r7a-seam-null");
        var (wo, _) = await OrderInAsync(fx, x, "approved");
        var view = await OkAsync(await BrokeInAsync(x.Admin, wo, true, "Emergency inserted into the frozen week"), "override null");
        Assert.True((bool)view["brokeIntoSchedule"]!);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, BrokeInOverridden, wo));
    }

    [Fact] // WOM-07-AC5: organization B and an out-of-site user get 404 on the override; nothing changes; no session 401; stale row version 412
    public async Task WOM07_AC5_GivenOtherOrgOutOfSiteNoSessionStale_WhenOverridden_ThenRefused()
    {
        var x = await SetupAsync(fx, "r7a-seam-ac5");
        var b = await SetupAsync(fx, "r7a-seam-ac5-b");
        var (wo, _) = await OrderInAsync(fx, x, "approved", NewWo(x, type: x.TypeRoutinePm, location: x.S.Site2Room, assets: [x.Site2Asset]));
        await SetBrokeInAsync(fx, wo, true);
        var limited = await R3bQa.UserAsync(fx, x, "SUP", "r7abrl", x.O.Org.SiteId);

        Assert.Equal(HttpStatusCode.NotFound, (await BrokeInAsync(b.Admin, wo, false, "B tries", rvFrom: x.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await BrokeInAsync(limited.Client, wo, false, "Other site tries", rvFrom: x.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).PostAsync($"{WoQa.Base}/{wo}/broke-in", new { value = false, reason = "x", rowVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await x.Admin.PostAsync($"{WoQa.Base}/{wo}/broke-in", new { value = false, reason = "Stale", rowVersion = 999 })).StatusCode);
        Assert.Equal("true", await OrderColumnAsync(fx, x.Org, wo, "broke_into_schedule"));
    }

    [Fact] // WOM-07-AC2 / WOM-45-AC4: a generated order is planned and the planner cannot set it to No (refused, unchanged)
    public async Task WOM07_AC2_GivenGeneratedOrder_WhenPlannedSetToNo_ThenRefusedAndStillPlanned()
    {
        var x = await SetupAsync(fx, "r7a-seam-ac2");
        var (wo, _) = await OrderInAsync(fx, x, "approved");
        await SetGeneratedAsync(fx, wo, Pm);
        var planner = await R3bQa.UserAsync(fx, x, "PLN", "r7agen");

        var res = await PatchAsync(planner.Client, wo, new { plannedWork = false, rowVersion = await R3bQa.RvAsync(planner.Client, wo) });
        Assert.True(res.StatusCode is (HttpStatusCode)422 or HttpStatusCode.Conflict, $"No on a generated order is refused: {(int)res.StatusCode} {await BodyAsync(res)}");
        Assert.True((bool)(await ViewAsync(x.Admin, wo))["plannedWork"]!);
        Assert.Equal("true", await OrderColumnAsync(fx, x.Org, wo, "planned_work"));
    }

    [Fact] // regression: a manual (not generated) order may still change its planned flag by PATCH
    public async Task WOM07_GivenManualOrder_WhenPlannedPatched_ThenChanged()
    {
        var x = await SetupAsync(fx, "r7a-seam-manual");
        var (wo, _) = await OrderInAsync(fx, x, "approved");
        var to = !(bool)(await ViewAsync(x.Admin, wo))["plannedWork"]!;
        await OkAsync(await PatchAsync(x.Admin, wo, new { plannedWork = to, rowVersion = await R3bQa.RvAsync(x.Admin, wo) }), "PATCH plannedWork");
        Assert.Equal(to, (bool)(await ViewAsync(x.Admin, wo))["plannedWork"]!);
    }

    // ============================================================================ WOM-45

    [Fact] // WOM-45-AC1: the fixture link and flag show on the view; an order without a link shows neither
    public async Task WOM45_AC1_GivenGeneratedFixture_WhenViewed_ThenLinkAndFlag()
    {
        var x = await SetupAsync(fx, "r7a-seam-45a");
        var (gen, _) = await OrderInAsync(fx, x, "approved");
        var (plain, _) = await OrderInAsync(fx, x, "approved");
        await SetGeneratedAsync(fx, gen, Pm);

        var g = await ViewAsync(x.Admin, gen);
        Assert.True((bool)g["generated"]!);
        Assert.Equal(Pm.ToString(), (string?)g["pmScheduleId"]);
        Assert.True((bool)g["plannedWork"]!);
        var p = await ViewAsync(x.Admin, plain);
        Assert.False((bool)p["generated"]!);
        Assert.Null(p["pmScheduleId"]);
        Assert.Contains(gen, await IdsAsync(x.Admin, ("generated", true)));
        Assert.DoesNotContain(plain, await IdsAsync(x.Admin, ("generated", true)));
    }

    [Fact] // WOM-45-AC2: a manual create posting generated and a PM link stores neither (ignored, or refused 422); no event claims generation
    public async Task WOM45_AC2_GivenManualCreateClaimingGenerated_WhenPosted_ThenNeitherStored()
    {
        var x = await SetupAsync(fx, "r7a-seam-45b");
        var title = "Claims generated " + Stamp();
        var body = NewWo(x, title: title);
        body["generated"] = true;
        body["pmScheduleId"] = Pm;
        body["source"] = "pm";

        var res = await CreateAsync(x.Admin, body);
        if (res.StatusCode == (HttpStatusCode)422) return; // refusing the fields is the other allowed answer; nothing was created
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var id = Id(await OkJson(res));
        Assert.Equal("false", await OrderColumnAsync(fx, x.Org, id, "generated"));
        Assert.Equal(string.Empty, await OrderColumnAsync(fx, x.Org, id, "pm_schedule_id"));
        Assert.Equal("manual", await OrderColumnAsync(fx, x.Org, id, "source"));
        Assert.DoesNotMatch(new Regex("\"generated\":\\s*true"), await AuditTextAsync(fx, x.Org, "workorders.workorder.created", id));
    }

    [Fact] // WOM-45-AC3: the link survives later edits of the order (title, priority) unchanged
    public async Task WOM45_AC3_GivenGeneratedOrder_WhenEdited_ThenLinkUnchanged()
    {
        var x = await SetupAsync(fx, "r7a-seam-45c");
        var (wo, _) = await OrderInAsync(fx, x, "approved");
        await SetGeneratedAsync(fx, wo, Pm);
        await OkAsync(await PatchAsync(x.Admin, wo, new { title = "Quarterly lubrication, edited", rowVersion = await R3bQa.RvAsync(x.Admin, wo) }), "PATCH title");

        var v = await ViewAsync(x.Admin, wo);
        Assert.Equal(Pm.ToString(), (string?)v["pmScheduleId"]);
        Assert.True((bool)v["generated"]!);
    }

    [Fact] // WOM-45-AC5: organization B asking for a generated order by id gets 404 with no hint
    public async Task WOM45_AC5_GivenGeneratedOrder_WhenOtherOrgReads_Then404()
    {
        var x = await SetupAsync(fx, "r7a-seam-45e");
        var b = await SetupAsync(fx, "r7a-seam-45e-b");
        var (wo, _) = await OrderInAsync(fx, x, "approved");
        await SetGeneratedAsync(fx, wo, Pm);
        var res = await GetAsync(b.Admin, wo);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.DoesNotContain(Pm.ToString(), await BodyAsync(res), StringComparison.Ordinal);
        Assert.DoesNotContain(wo, await IdsAsync(b.Admin, ("generated", true)));
    }

    private static async Task<System.Text.Json.Nodes.JsonObject> OkJson(HttpResponseMessage res) =>
        (System.Text.Json.Nodes.JsonNode.Parse(await res.Content.ReadAsStringAsync()) as System.Text.Json.Nodes.JsonObject)!;
}
