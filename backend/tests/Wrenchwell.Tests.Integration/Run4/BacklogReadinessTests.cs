using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R6b;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R6b, the backlog (PLN-05 AC1-AC5) and the one readiness evaluator (PLN-06 AC1-AC5; Functional Spec Planning v1 sections 5, 7.3, 7.8,
/// 8, 13 E14/E16/E26; forks K120, K121). Assumptions Q1-Q3, Q8 in R6bSupport; every test owns its organization (exact counts, G1).
/// Not here: saved backlog filters (person_preference key scheduling.backlog.views; the frontend writes them through the existing
/// /me/preferences store, an E2E case) and the "interim v1" formula label (screen text, E2E).
/// Red until the round exists.
/// </summary>
public sealed class BacklogReadinessTests(TestDatabase fx)
{
    private static string Key(string test) => $"r4r6b-bkl-{test}";

    private static DateOnly Today => R6a.Today();

    private static DateOnly Tue => R6a.NextWeekday(Today.AddDays(7), DayOfWeek.Tuesday);

    /// <summary>
    /// Run 5 R2 disclosed edit (K214; PLN-06-R5): an order WITHOUT part lines now reads parts not_applicable, so these Run 4 scenarios
    /// (written when parts were always "not checked") give each order one text part line, which reads unknown "Some parts not checked"
    /// exactly as the Run 4 evaluator did. Shadows R6b.OrderAsync for this class only; the other Run 4 suites are unchanged.
    /// </summary>
    private static async Task<Guid> OrderAsync(R2Pm.Ctx c, Guid? template = null, decimal? hours = 2m, Guid? asset = null, Guid? location = null, string? title = null,
        bool site2 = false, Guid? type = null, Guid? priority = null)
    {
        var id = await R6b.OrderAsync(c, template, hours, asset, location, title, site2, type, priority);
        var res = await c.Admin.PostAsync($"/api/v1/work-orders/{id}/part-lines", new { description = "Seal kit (text line, QA R6b)", quantity = 1m, unit = "each" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return id;
    }

    // ============================================================================ PLN-06 readiness evaluator

    [Fact] // PLN-06-AC1/AC2 / E26 / K121: an order on an active asset with a checklist attached, no permit or qualification required: asset, checklist, permit, qualification and access are ok or not applicable, parts is unknown "Parts not checked", overall not_ready, not forced
    public async Task PLN06_AC2_GivenAllOkButParts_WhenReadinessRead_ThenPartsNotCheckedAndNotReady()
    {
        var c = await R6a.CtxAsync(fx, Key("parts"));
        var wo = await OrderAsync(c, await ChecklistAsync(c));
        await R6a.ScheduleOkAsync(c.Admin, wo, R6a.At(Tue, 9));

        var r = await ReadinessOkAsync(c.Admin, wo);

        Assert.Equal(NotReadyOverall, (string?)r["overall"]);
        Assert.False((bool?)r["forced"] ?? false);
        var parts = Component(r, "parts");
        Assert.Equal("unknown", R6a.S(parts, "state"));
        Assert.Contains("Parts not checked", R6a.S(parts, "reason") ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        foreach (var k in new[] { "asset", "qualification", "permit", "checklist", "access" })
            Assert.Contains(R6a.S(Component(r, k), "state") ?? string.Empty, new[] { "ok", "not_applicable" });
    }

    [Fact] // spec 7.8 / K121: a retired asset makes the asset component not_ok; an order without a checklist template makes checklist not ok or unknown (never ok)
    public async Task K121_GivenRetiredAssetOrNoChecklist_WhenReadinessRead_ThenComponentsNotOk()
    {
        var c = await R6a.CtxAsync(fx, Key("matrix"));
        var asset = await R3Pm.NewAssetAsync(c);
        var wo = await OrderAsync(c, await ChecklistAsync(c), asset: asset);
        var bare = await OrderAsync(c);
        await R2Pm.AssetStatusAsync(fx, asset, "retired");

        Assert.Equal("not_ok", R6a.S(Component(await ReadinessOkAsync(c.Admin, wo), "asset"), "state"));
        Assert.NotEqual("ok", R6a.S(Component(await ReadinessOkAsync(c.Admin, bare), "checklist"), "state"));
    }

    [Fact] // PLN-06 / K121 RS ruling: force ready with a reason (scheduling.edit) makes the order Ready (forced true, reason stored); without a reason 422; an Auditor (no scheduling.edit) 403 and nothing written; a reschedule clears the force (K119)
    public async Task PLN06_GivenForceReady_WhenForcedWithAndWithoutRight_ThenReadyOr403AndClearedOnReschedule()
    {
        var c = await R6a.CtxAsync(fx, Key("force"));
        var planner = await R6a.UserAsync(fx, c, "PLN", "pln");
        var auditor = await R6a.UserAsync(fx, c, "AUD", "aud");
        var wo = await OrderAsync(c, await ChecklistAsync(c));
        await R6a.ScheduleOkAsync(c.Admin, wo, R6a.At(Tue, 9));

        await R2Pm.ForbiddenAsync(await ForceAsync(auditor.Client, wo), "auditor force ready");
        await R1b.FieldErrorAsync(await ForceAsync(planner.Client, wo, reason: "  "), "force ready without a reason", "reason");
        Assert.Equal(NotReadyOverall, (string?)(await ReadinessOkAsync(c.Admin, wo))["overall"]);

        await ForceOkAsync(planner.Client, wo);

        var r = await ReadinessOkAsync(planner.Client, wo);
        Assert.Equal(ReadyOverall, (string?)r["overall"]);
        Assert.True((bool?)r["forced"]);
        var row = await R6a.OrderRowAsync(fx, c.Org, wo);
        Assert.Contains("storeroom", R6a.S(row, "readiness_forced_reason") ?? r.ToJsonString(), StringComparison.Ordinal);

        // R6b builder edit (data error): a later date than the original needs a reason (R6a SC7), so the reschedule gives one
        await R6a.ScheduleOkAsync(c.Admin, wo, R6a.At(Tue.AddDays(1), 9), reasonText: "Crew moved a day (synthetic)");
        Assert.False((bool?)(await ReadinessOkAsync(c.Admin, wo))["forced"] ?? false);
        Assert.Equal(NotReadyOverall, (string?)(await ReadinessOkAsync(c.Admin, wo))["overall"]);
    }

    [Fact] // PLN-06-AC3 / K121 / spec 7.8: a required permit that expires the day before the scheduled date: permit not_ok with "permit expires <date>", overall not ready even when forced (a not_ok permit is never overridden), and the Schedule-to preview shows it
    public async Task PLN06_AC3_GivenPermitExpiringBeforeDate_WhenScheduled_ThenNotReadyPermitExpiresAndPreviewShowsIt()
    {
        var c = await R6a.CtxAsync(fx, Key("permit"));
        var permit = await LegalPermitAsync(c);
        var wo = await PermitOrderAsync(c, permit);
        await AddPermitAsync(fx, c.Org, c.Admin, wo, permit.Id, R6a.At(Tue.AddDays(-1), 12)); // Run 9 Gate 4 K765 (disclosed): the expiry set by set-up SQL (H1)

        await R6a.ScheduleOkAsync(c.Admin, wo, R6a.At(Tue, 9));

        var r = await ReadinessOkAsync(c.Admin, wo);
        Assert.Equal(NotReadyOverall, (string?)r["overall"]);
        var p = Component(r, "permit");
        Assert.Equal("not_ok", R6a.S(p, "state"));
        Assert.Contains("permit expires", R6a.S(p, "reason") ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        var preview = await R1b.OkAsync(await R6a.PreviewAsync(c.Admin, wo, R6a.At(Tue, 9)), "schedule preview");
        Assert.Contains("permit expires", preview.ToJsonString(), StringComparison.OrdinalIgnoreCase);

        await ForceOkAsync(c.Admin, wo);
        Assert.Equal(NotReadyOverall, (string?)(await ReadinessOkAsync(c.Admin, wo))["overall"]);
    }

    [Fact] // PLN-06-AC3 control: the same permit valid past the scheduled date is ok
    public async Task PLN06_AC3_GivenPermitValidPastDate_WhenReadinessRead_ThenPermitOk()
    {
        var c = await R6a.CtxAsync(fx, Key("permitok"));
        var permit = await LegalPermitAsync(c);
        var wo = await PermitOrderAsync(c, permit);
        await AddPermitAsync(fx, c.Org, c.Admin, wo, permit.Id, R6a.At(Tue.AddDays(3), 12)); // Run 9 Gate 4 K765 (disclosed): the expiry set by set-up SQL (H1)
        await R6a.ScheduleOkAsync(c.Admin, wo, R6a.At(Tue, 9));

        Assert.Equal("ok", R6a.S(Component(await ReadinessOkAsync(c.Admin, wo), "permit"), "state"));
    }

    [Fact] // PLN-06-AC4 / WOM-11 / K121: the type requires a qualification the assignee lacks: scheduling to him saves (no confirm), the qualification component is a warning naming the type, and it never blocks (forced: Ready)
    public async Task PLN06_AC4_GivenMissingQualification_WhenAssignedAndScheduled_ThenSavesWarnsAndNeverBlocks()
    {
        var c = await R6a.CtxAsync(fx, Key("qual"));
        var name = "Pressure equipment " + Guid.NewGuid().ToString("N")[..4];
        var type = await R3bQa.QualTypeAsync(c.Admin, name);
        await R3bQa.SetTypeAsync(c.Admin, c.X.TypeCorrective, requiredQualifications: [type]);
        var tec = await R6a.UserAsync(fx, c, "TEC", "nocert", c.Site);
        var wo = await OrderAsync(c, await ChecklistAsync(c));

        await R6a.ScheduleOkAsync(c.Admin, wo, R6a.At(Tue, 9), assignee: tec.Id);

        var q = Component(await ReadinessOkAsync(c.Admin, wo), "qualification");
        Assert.NotEqual("ok", R6a.S(q, "state"));
        Assert.Contains(name, R6a.S(q, "reason") ?? string.Empty, StringComparison.Ordinal);
        await ForceOkAsync(c.Admin, wo);
        Assert.Equal(ReadyOverall, (string?)(await ReadinessOkAsync(c.Admin, wo))["overall"]);
    }

    [Fact] // PLN-06-AC5 / E14 / E13: a planner limited to the main site and another organization's administrator ask for the readiness (and the force) of a Second Depot order: 404, nothing written; control: the main-site order 200
    public async Task PLN06_AC5_GivenOutOfSiteOrOtherOrg_WhenReadinessRequested_Then404()
    {
        var c = await R6a.CtxAsync(fx, Key("iso"));
        var other = await R6a.CtxAsync(fx, Key("iso-other"));
        var siteA = await R6a.UserAsync(fx, c, "PLN", "sitea", c.Site);
        var depot = await OrderAsync(c, site2: true);
        var main = await OrderAsync(c);

        await R2Pm.NotFoundAsync(await ReadinessAsync(siteA.Client, depot), "out-of-site readiness");
        await R2Pm.NotFoundAsync(await ForceAsync(siteA.Client, depot), "out-of-site force");
        await R2Pm.NotFoundAsync(await ReadinessAsync(other.Admin, main), "other org readiness");
        await R2Pm.NotFoundAsync(await ForceAsync(other.Admin, main), "other org force");
        Assert.False((bool?)(await ReadinessOkAsync(c.Admin, depot))["forced"] ?? false);
        Assert.False((bool?)(await ReadinessOkAsync(c.Admin, main))["forced"] ?? false);
        await ReadinessOkAsync(siteA.Client, main);
    }

    [Fact] // K121: board cards carry the evaluated readiness (no longer "not_checked"): not_ready for an unforced order, ready once forced; the move's audit payload carries the readiness (spec 10 G-2, no new event)
    public async Task K121_GivenScheduledOrders_WhenBoardRead_ThenCardsCarryEvaluatedReadiness()
    {
        var c = await R6a.CtxAsync(fx, Key("card"));
        var plain = await OrderAsync(c, await ChecklistAsync(c));
        var forced = await OrderAsync(c, await ChecklistAsync(c));
        await R6a.ScheduleOkAsync(c.Admin, plain, R6a.At(Tue, 8));
        await R6a.ScheduleOkAsync(c.Admin, forced, R6a.At(Tue, 11));
        await ForceOkAsync(c.Admin, forced);

        var board = await R6a.BoardOkAsync(c.Admin, "week", Tue, "people", c.Site);

        Assert.Equal(NotReadyOverall, Overall(R6a.CardOf(board, plain)!["readiness"]));
        Assert.Equal(ReadyOverall, Overall(R6a.CardOf(board, forced)!["readiness"]));
        Assert.Contains("readiness", await R6a.OrderAuditTextAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, plain), StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ PLN-05 backlog

    [Fact] // PLN-05-AC1 / K120 / spec 7.3: five planned orders of which two are forced Ready and one on hold: Ready lists exactly the two, Planned the three not-ready (never the ready ones), On hold the held one; counts 2/3/1; every row carries the K120 fields and readiness
    public async Task PLN05_AC1_GivenOrdersOfWhichTwoReady_WhenBacklogTabsRead_ThenExactListsAndCounts()
    {
        var c = await R6a.CtxAsync(fx, Key("tabs"));
        var orders = new List<Guid>();
        for (var i = 0; i < 4; i++) orders.Add(await OrderAsync(c, await ChecklistAsync(c), title: $"Backlog order {i} (QA R6b)"));
        await ForceOkAsync(c.Admin, orders[0]);
        await ForceOkAsync(c.Admin, orders[1]);
        var (held, _) = await WoQa.OrderInAsync(fx, c.X, "on_hold", WoQa.NewWo(c.X, title: "Held for parts (QA R6b)", estimatedHours: 1m));

        var ready = await BacklogOkAsync(c.Admin, "ready");
        var planned = await BacklogOkAsync(c.Admin, "planned");
        var onHold = await BacklogOkAsync(c.Admin, "on_hold");

        Assert.Equal(new[] { orders[0], orders[1] }.Order(), Ids(ready).Order());
        Assert.Equal(new[] { orders[2], orders[3] }.Order(), Ids(planned).Where(orders.Contains).Order());
        Assert.DoesNotContain(orders[0], Ids(planned));
        Assert.DoesNotContain(held, Ids(planned));
        Assert.Contains(held, Ids(onHold));
        Assert.Equal(2, Count(ready, "ready"));
        Assert.Equal(1, Count(ready, "onHold"));
        Assert.Equal(Ids(planned).Length, Count(ready, "planned"));
        var row = ItemOf(ready, orders[0])!;
        foreach (var k in new[] { "number", "title", "assetLabel", "locationName", "type", "priority", "siteTzId", "agingBucket", "readiness", "hardMaxWarning", "rowVersion" })
            Assert.True(row.ContainsKey(k), $"the backlog row carries {k}: {row.ToJsonString()}");
        Assert.Equal(ReadyOverall, Overall(row["readiness"]));
        Assert.Equal(R6a.Chicago, R6a.S(row, "siteTzId"));
        Assert.Contains("Parts not checked", ItemOf(planned, orders[2])!["readiness"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PLN-05-AC1 / Q1 / spec 5: aging is rule data in site-local days: with the organization's buckets [2, 5, 9] each row's bucket names the bound its age falls under and never a default bound (7, 14, 30)
    public async Task PLN05_AC1_GivenOrganizationBuckets_WhenBacklogRead_ThenAgingFromRuleData()
    {
        var c = await R6a.CtxAsync(fx, Key("aging"));
        await OrgRulesAsync(fx, c, RsBacklog, ("aging_buckets_days", new[] { 2, 5, 9 }));
        var fresh = await OrderAsync(c);
        var old = await OrderAsync(c);
        await BackdateAsync(fx, old, 6);
        await R6a.ScheduleOkAsync(c.Admin, old, R6a.At(Today.AddDays(-4), 9));

        var planned = await BacklogOkAsync(c.Admin, "planned");

        foreach (var wo in new[] { fresh, old })
        {
            var row = ItemOf(planned, wo);
            Assert.True(row is not null, "the order is in the Planned tab");
            var bucket = R6a.S(row!, "agingBucket") ?? string.Empty;
            if (row!["plannedLocalDate"] is { } p)
            {
                var age = Math.Max(0, Today.DayNumber - R1b.ParseDay(p).DayNumber);
                Assert.Contains(BucketBound(age, [2, 5, 9]).ToString(System.Globalization.CultureInfo.InvariantCulture), bucket, StringComparison.Ordinal);
            }

            foreach (var d in new[] { "7", "14", "30" }) Assert.DoesNotContain(d, bucket, StringComparison.Ordinal);
        }

        Assert.True(ItemOf(planned, old)!["plannedLocalDate"] is not null, "the scheduled order has a planned date");
    }

    [Fact] // PLN-05-AC2 / PLN-06: a forced Ready order with a current required permit leaves Ready when the permit lapses (cancelled): it shows under Planned with the permit reason
    public async Task PLN05_AC2_GivenReadyOrderWhosePermitLapses_WhenReloaded_ThenPlannedWithReason()
    {
        var c = await R6a.CtxAsync(fx, Key("lapse"));
        var permit = await LegalPermitAsync(c);
        var wo = await PermitOrderAsync(c, permit);
        var p = await AddPermitAsync(fx, c.Org, c.Admin, wo, permit.Id, R6a.At(Tue.AddDays(5), 12)); // Run 9 Gate 4 K765 (disclosed): the expiry set by set-up SQL (H1)
        await R6a.ScheduleOkAsync(c.Admin, wo, R6a.At(Tue, 9));
        await ForceOkAsync(c.Admin, wo);
        Assert.Contains(wo, Ids(await BacklogOkAsync(c.Admin, "ready")));

        await R1b.OkAsync(await R4bQa.CancelPermitAsync(c.Admin, wo, p), "cancel the permit");

        Assert.DoesNotContain(wo, Ids(await BacklogOkAsync(c.Admin, "ready")));
        var row = ItemOf(await BacklogOkAsync(c.Admin, "planned"), wo);
        Assert.True(row is not null, "the order shows under Planned");
        Assert.Contains("permit", row!["readiness"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PLN-05-AC3 / E14 / E16: a planner limited to the main site: Second Depot rows are absent and the counts exclude them (admin counts minus the depot's); asking for site=Second Depot answers 404
    public async Task PLN05_AC3_GivenSiteLimitedPlanner_WhenBacklogRead_ThenRowsAndCountsScoped()
    {
        var c = await R6a.CtxAsync(fx, Key("scope"));
        var siteA = await R6a.UserAsync(fx, c, "PLN", "sitea", c.Site);
        var main = await OrderAsync(c);
        var depot1 = await OrderAsync(c, site2: true);
        var depot2 = await OrderAsync(c, site2: true);

        var all = await BacklogOkAsync(c.Admin, "planned");
        var mine = await BacklogOkAsync(siteA.Client, "planned");

        Assert.Contains(main, Ids(mine));
        Assert.DoesNotContain(depot1, Ids(mine));
        Assert.DoesNotContain(depot2, Ids(mine));
        Assert.Equal(Count(all, "planned") - 2, Count(mine, "planned"));
        Assert.Equal(Total(all) - 2, Total(mine));
        await R2Pm.NotFoundAsync(await BacklogAsync(siteA.Client, "planned", $"site={c.Site2}"), "out-of-site backlog filter");
    }

    [Fact] // PLN-05-AC4 / K120: a regulated PM order within regulated_pin_days_before_max (30) of its hard max is pinned first with its maximum shown, ahead of newer orders; a site with no planned orders answers an empty page with zero counts
    public async Task PLN05_AC4_GivenRegulatedNearMaxAndEmptySite_WhenBacklogRead_ThenPinnedFirstAndEmpty()
    {
        var c = await R6a.CtxAsync(fx, Key("pin"));
        var (_, pmWo, _) = await R6a.PmOrderAsync(fx, c);
        await R6a.SetHardMaxAsync(fx, c.Org, pmWo, Today.AddDays(10));
        Assert.Equal(HttpStatusCode.Created, (await c.Admin.PostAsync($"/api/v1/work-orders/{pmWo}/part-lines", new { description = "Seal kit (text line, QA R6b)", quantity = 1m, unit = "each" })).StatusCode); // K214
        for (var i = 0; i < 3; i++) await OrderAsync(c, title: $"Newer order {i} (QA R6b)");

        var planned = await BacklogOkAsync(c.Admin, "planned", $"site={c.Site}");

        Assert.Equal(pmWo, IdOf(Items(planned)[0]));
        var hm = Items(planned)[0]["hardMaxWarning"];
        Assert.True(hm is not null && hm.ToJsonString() is not ("false" or "null"), $"the pinned row shows its maximum: {Items(planned)[0].ToJsonString()}");
        Assert.Contains(R6a.Day(Today.AddDays(10)), Items(planned)[0].ToJsonString(), StringComparison.Ordinal);

        var empty = await BacklogOkAsync(c.Admin, "planned", $"site={c.Site2}");
        Assert.Empty(Items(empty));
        Assert.Equal(0, Total(empty));
        Assert.Equal(0, Count(empty, "planned"));
        Assert.Equal(0, Count(empty, "ready"));
    }

    [Fact] // PLN-05-AC5 / E13: another organization's administrator asking for this organization's site, or this order's readiness, gets 404; his own backlog carries none of this organization's rows or counts
    public async Task PLN05_AC5_GivenOtherOrganization_WhenBacklogRequested_Then404AndNoCounts()
    {
        var c = await R6a.CtxAsync(fx, Key("tenant"));
        var other = await R6a.CtxAsync(fx, Key("tenant-other"));
        var wo = await OrderAsync(c);

        await R2Pm.NotFoundAsync(await BacklogAsync(other.Admin, "planned", $"site={c.Site}"), "other org backlog site filter");
        await R2Pm.NotFoundAsync(await ReadinessAsync(other.Admin, wo), "other org readiness");
        var theirs = await BacklogOkAsync(other.Admin, "planned");
        Assert.DoesNotContain(wo, Ids(theirs));
        Assert.Equal(0, Count(theirs, "planned"));
        Assert.DoesNotContain(wo.ToString(), theirs.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // K120 / spec 8: a Technician (scheduling.view own orders only) gets 403 or 404 on the backlog; a missing or unknown tab answers 422
    public async Task K120_GivenTechnicianOrBadTab_WhenBacklogRequested_ThenRefused()
    {
        var c = await R6a.CtxAsync(fx, Key("perm"));
        var tec = await R6a.UserAsync(fx, c, "TEC", "tec");

        var res = await BacklogAsync(tec.Client, "planned");
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"technician backlog: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        await R1b.FieldErrorAsync(await BacklogAsync(c.Admin, "everything"), "unknown tab", "tab");
    }

    [Fact] // performance floor (role rule): 40 planned orders: the first page of 25 answers within 5 s with total 40 (server-paged, no full load)
    public async Task K120_GivenFortyOrders_WhenFirstPageRead_ThenPagedWithinThreshold()
    {
        var c = await R6a.CtxAsync(fx, Key("perf"));
        for (var i = 0; i < 40; i++) await OrderAsync(c, hours: 1m, title: $"Volume order {i} (QA R6b)");

        var sw = Stopwatch.StartNew();
        var page = await BacklogOkAsync(c.Admin, "planned", "page=1&pageSize=25");
        sw.Stop();

        Assert.Equal(25, Items(page).Length);
        Assert.Equal(40, Total(page));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"the first page took {sw.Elapsed}");
    }
}
