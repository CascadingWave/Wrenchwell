using System.Diagnostics;
using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R7aQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7a, WOM-37 list search, filters, sort (AC1, AC4, AC5 server side), WOM-02 AC4 alias search and the WOM-40 leftovers (one custom
/// field filter at a time, custom columns). Contract F122; spec 7.9. Assumptions H1-H3 (R7aQa). Each test makes its own titles with a
/// stamp and filters on it, so rows of other tests never matter. Regressions: the status filter and the R6a awaiting-verification view.
/// </summary>
public sealed class WorkOrderListTests(TestDatabase fx)
{
    private async Task<Guid> OrderAsync(Ctx x, string title, string status = "draft", Guid? type = null, Guid? priority = null, Guid? location = null, Guid[]? assets = null,
        string? description = null) =>
        (await OrderInAsync(fx, x, status, NewWo(x, title: title, type: type ?? x.TypeRoutinePm, priority: priority, location: location, assets: assets, description: description))).Id;

    // ============================================================================ AC1 filter + server sort

    [Fact] // WOM-37-AC1: filter to In progress and sort by due date descending on the server; other statuses excluded; order follows the due dates
    public async Task WOM37_AC1_GivenOrdersInSeveralStatuses_WhenFilteredInProgressSortedDueDesc_ThenServerFilteredAndSorted()
    {
        var x = await SetupAsync(fx, "r7a-list-ac1");
        var tag = "AC1" + Stamp();
        var a = await OrderAsync(x, $"{tag} alpha", "in_progress");
        var b = await OrderAsync(x, $"{tag} bravo", "in_progress");
        var c = await OrderAsync(x, $"{tag} charlie", "in_progress");
        var draft = await OrderAsync(x, $"{tag} draft");
        var held = await OrderAsync(x, $"{tag} held", "on_hold");
        await SetDueAsync(fx, a, new DateOnly(2026, 11, 10));
        await SetDueAsync(fx, b, new DateOnly(2026, 12, 24));
        await SetDueAsync(fx, c, new DateOnly(2026, 11, 20));

        var ids = await IdsAsync(x.Admin, ("q", tag), ("status", "in_progress"), ("sort", "due"), ("dir", "desc"));

        Assert.Equal(new[] { b, c, a }, ids);
        Assert.DoesNotContain(draft, ids);
        Assert.DoesNotContain(held, ids);
        Assert.Equal(new[] { a, c, b }, await IdsAsync(x.Admin, ("q", tag), ("status", "in_progress"), ("sort", "due"), ("dir", "asc")));
    }

    [Fact] // F122: sort by number ascending and by priority rank; nulls (no due date) last in both directions
    public async Task WOM37_GivenSortKeys_WhenNumberPriorityAndDueWithNulls_ThenServerOrder()
    {
        var x = await SetupAsync(fx, "r7a-list-sort");
        var tag = "SRT" + Stamp();
        var low = await OrderAsync(x, $"{tag} low", priority: x.PrioLow);
        var emergency = await OrderAsync(x, $"{tag} emergency", priority: x.PrioEmergency);
        var routine = await OrderAsync(x, $"{tag} routine", priority: x.PrioRoutine);

        Assert.Equal(new[] { low, emergency, routine }, await IdsAsync(x.Admin, ("q", tag), ("sort", "number"), ("dir", "asc"))); // numbers rise with creation
        var ranks = await RanksAsync(x.Admin);
        var byPriority = await IdsAsync(x.Admin, ("q", tag), ("sort", "priority"), ("dir", "asc"));
        var prio = new Dictionary<Guid, Guid> { [low] = x.PrioLow, [emergency] = x.PrioEmergency, [routine] = x.PrioRoutine };
        Assert.Equal(byPriority.Select(i => ranks[prio[i]]).Order().ToArray(), byPriority.Select(i => ranks[prio[i]]).ToArray());

        await SetDueAsync(fx, low, new DateOnly(2026, 11, 5));
        await SetDueAsync(fx, routine, new DateOnly(2026, 11, 6));
        Assert.Equal(emergency, (await IdsAsync(x.Admin, ("q", tag), ("sort", "due"), ("dir", "asc"))).Last());
        Assert.Equal(emergency, (await IdsAsync(x.Admin, ("q", tag), ("sort", "due"), ("dir", "desc"))).Last());
    }

    [Theory] // negative (checklist floor): an unknown sort key or direction is a field error, not a silent default
    [InlineData("sort", "title; drop", "sort")]
    [InlineData("dir", "down", "dir")]
    public async Task WOM37_GivenUnknownSortOrDir_WhenListed_Then422(string key, string value, string field)
    {
        var x = await SetupAsync(fx, "r7a-list-badsort");
        (string, object?)[] p = key == "sort" ? [("sort", value)] : [("sort", "due"), ("dir", value)];
        await FieldErrorAsync(await ListAsync(x.Admin, p), field, $"list with {key}={value}");
    }

    [Fact] // F122 filters: type, priority, safety flag, planned, location, created range - each narrows the stamped set as stated
    public async Task WOM37_GivenFilters_WhenEachApplied_ThenOnlyMatchingRows()
    {
        var x = await SetupAsync(fx, "r7a-list-filters");
        var tag = "FLT" + Stamp();
        var corrective = await OrderAsync(x, $"{tag} corrective", type: x.TypeCorrective, priority: x.PrioUrgent);
        var inspection = await OrderAsync(x, $"{tag} inspection", type: x.TypeInspection, location: x.S.Room2);
        var safety = await OrderAsync(x, $"{tag} safety", assets: [x.SafetyAsset]);

        Assert.Equal(new[] { corrective }, await IdsAsync(x.Admin, ("q", tag), ("typeId", x.TypeCorrective)));
        Assert.Equal(new[] { corrective }, await IdsAsync(x.Admin, ("q", tag), ("priorityId", x.PrioUrgent)));
        Assert.Equal(new[] { safety }, await IdsAsync(x.Admin, ("q", tag), ("safety", true)));
        Assert.Equal(new[] { inspection }, await IdsAsync(x.Admin, ("q", tag), ("locationId", x.S.Room2)));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.Equal(3, (await IdsAsync(x.Admin, ("q", tag), ("createdFrom", today.AddDays(-1)), ("createdTo", today.AddDays(1)))).Length);
        Assert.Empty(await IdsAsync(x.Admin, ("q", tag), ("createdFrom", today.AddDays(2))));
        var plannedFlags = (await ListOkAsync(x.Admin, ("q", tag), ("planned", true), ("pageSize", 200)));
        Assert.All(Items(plannedFlags), i => Assert.True((bool)i["plannedWork"]!));
    }

    // ============================================================================ search (WOM-02-AC4, F122)

    [Fact] // WOM-02-AC4: a provisional alias (fixture: nothing sets it in this release) finds the order; the view shows the alias next to the number
    public async Task WOM02_AC4_GivenProvisionalAlias_WhenSearched_ThenFoundAndViewCarriesAlias()
    {
        var x = await SetupAsync(fx, "r7a-list-alias");
        var wo = await OrderAsync(x, "Alias carrier " + Stamp());
        var alias = "TMP-" + Stamp().ToUpperInvariant();
        await SetAliasAsync(fx, wo, alias);

        Assert.Equal(new[] { wo }, await IdsAsync(x.Admin, ("q", alias)));
        Assert.Equal(new[] { wo }, await IdsAsync(x.Admin, ("q", alias.ToLowerInvariant()))); // case-insensitive
        Assert.Equal(alias, (string?)(await ViewAsync(x.Admin, wo))["provisionalAlias"]);
        Assert.Equal(alias, (string?)Items(await ListOkAsync(x.Admin, ("q", alias))).Single()["provisionalAlias"]);
    }

    [Fact] // spec 7.9 search: description and the asset's tag and name find the order (number and title already did)
    public async Task WOM37_GivenDescriptionAndAsset_WhenSearched_ThenFound()
    {
        var x = await SetupAsync(fx, "r7a-list-search");
        var word = "Zq" + Stamp();
        var byDescription = await OrderAsync(x, "Search by description", description: $"Coupling {word} worn");
        var tag = (string)(await R4Assets.DetailAsync(x.Admin, x.Site2Asset))["tag"]!;
        var onSite2 = await OrderAsync(x, "Search by asset " + Stamp(), location: x.S.Site2Room, assets: [x.Site2Asset]);

        Assert.Equal(new[] { byDescription }, await IdsAsync(x.Admin, ("q", word)));
        Assert.Contains(onSite2, await IdsAsync(x.Admin, ("q", tag)));
        Assert.Contains(onSite2, await IdsAsync(x.Admin, ("q", "Depot compressor")));
    }

    // ============================================================================ custom field filter and column (WOM-40 leftovers)

    [Fact] // WOM-40 (R7 part): one custom field at a time - choice equals, text contains, number range, date range; the column carries the value
    public async Task WOM40_GivenCustomFieldValues_WhenFilteredAndColumnShown_ThenMatchingRowsWithValues()
    {
        var x = await SetupAsync(fx, "r7a-list-cf");
        var tag = "CF" + Stamp();
        var (choice, _) = await Rb.CreateWoFieldAsync(x.Admin, "Cost centre", "choice", ["CC-100 Utilities", "CC-210 Maintenance"]);
        var (text, _) = await Rb.CreateWoFieldAsync(x.Admin, "Contractor", "text");
        var (number, _) = await Rb.CreateWoFieldAsync(x.Admin, "Runtime hours", "number");
        var (date, _) = await Rb.CreateWoFieldAsync(x.Admin, "Warranty end", "date");
        async Task<Guid> With(string name, string cc, string who, decimal hours, string until)
        {
            var body = Rb.WoWithValues(x, x.TypeRoutinePm, CustomValues((choice, cc), (text, who), (number, hours), (date, until)));
            body["title"] = $"{tag} {name}";
            return Id(await CreateOkAsync(x.Admin, body));
        }

        var one = await With("one", "CC-100 Utilities", "Northfield Pumps Ltd", 12m, "2026-12-31");
        var two = await With("two", "CC-210 Maintenance", "Acme Lifts", 250m, "2027-06-30");

        Assert.Equal(new[] { two }, await IdsAsync(x.Admin, ("q", tag), ("customFieldId", choice), ("customValue", "CC-210 Maintenance")));
        Assert.Equal(new[] { one }, await IdsAsync(x.Admin, ("q", tag), ("customFieldId", text), ("customValue", "northfield")));
        Assert.Equal(new[] { two }, await IdsAsync(x.Admin, ("q", tag), ("customFieldId", number), ("customMin", 100)));
        Assert.Equal(new[] { one }, await IdsAsync(x.Admin, ("q", tag), ("customFieldId", number), ("customMax", "12"))); // inclusive
        Assert.Equal(new[] { one }, await IdsAsync(x.Admin, ("q", tag), ("customFieldId", date), ("customFrom", "2026-12-01"), ("customTo", "2026-12-31")));

        var page = await ListOkAsync(x.Admin, ("q", tag), ("columns", $"{choice},{number}"), ("sort", "number"), ("dir", "asc"));
        var items = Items(page);
        Assert.Equal("CC-100 Utilities", CustomValue(items.Single(i => Id(i) == one), choice));
        Assert.Equal("250", CustomValue(items.Single(i => Id(i) == two), number)?.TrimEnd('0').TrimEnd('.'));
    }

    [Fact] // negative (F122): a custom value without the field, and a field of another organization, are 422 on customFieldId; nothing hints at B's field
    public async Task WOM40_GivenBadCustomFilter_WhenListed_Then422OnCustomFieldId()
    {
        var x = await SetupAsync(fx, "r7a-list-cfbad");
        var b = await SetupAsync(fx, "r7a-list-cfbad-b");
        var (bField, _) = await Rb.CreateWoFieldAsync(b.Admin, "B only", "text");

        await FieldErrorAsync(await ListAsync(x.Admin, ("customValue", "x")), "customFieldId", "value without field");
        await FieldErrorAsync(await ListAsync(x.Admin, ("customFieldId", bField), ("customValue", "x")), "customFieldId", "another organization's field");
        await FieldErrorAsync(await ListAsync(x.Admin, ("customFieldId", Guid.CreateVersion7()), ("customValue", "x")), "customFieldId", "unknown field");
    }

    // ============================================================================ AC4 permission and tenant

    [Fact] // WOM-37-AC4: no work_orders.view -> 403; organization B sees none of A's rows (no count leak); a site-limited user sees only their site
    public async Task WOM37_AC4_GivenNoViewOtherOrgAndSiteLimited_WhenListed_Then403NoRowsAndOwnSiteOnly()
    {
        var x = await SetupAsync(fx, "r7a-list-ac4");
        var b = await SetupAsync(fx, "r7a-list-ac4-b");
        var tag = "AC4" + Stamp();
        var site1 = await OrderAsync(x, $"{tag} site one");
        var site2 = await OrderAsync(x, $"{tag} site two", location: x.S.Site2Room, assets: [x.Site2Asset]);

        var requester = await R3bQa.UserAsync(fx, x, "REQ", "r7alst");
        Assert.Equal(HttpStatusCode.Forbidden, (await ListAsync(requester.Client, ("q", tag))).StatusCode);

        var bPage = await ListOkAsync(b.Admin, ("q", tag));
        Assert.Empty(Items(bPage));
        Assert.Equal(0, (int)bPage["total"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(b.Admin, site1)).StatusCode);

        var limited = await R3bQa.UserAsync(fx, x, "PLN", "r7alim", x.O.Org.SiteId);
        var mine = await ListOkAsync(limited.Client, ("q", tag), ("pageSize", 200));
        Assert.Equal(new[] { site1 }, Ids(mine));
        Assert.Equal(1, (int)mine["total"]!);
        Assert.Empty(await IdsAsync(limited.Client, ("q", tag), ("siteId", x.S.Site2))); // naming the other site gives no rows, no error hint
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(limited.Client, site2)).StatusCode);
    }

    [Fact] // checklist floor: no session 401; a malformed id filter 400 or 422
    public async Task WOM37_GivenNoSessionOrMalformedFilter_WhenListed_Then401Or4xx()
    {
        var x = await SetupAsync(fx, "r7a-list-401");
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync($"{Base}?q=x")).StatusCode);
        var res = await ListAsync(x.Admin, ("typeId", "not-a-guid"));
        Assert.True(res.StatusCode is HttpStatusCode.BadRequest or (HttpStatusCode)422, $"malformed typeId: {(int)res.StatusCode}");
    }

    // ============================================================================ regressions

    [Fact] // regression (R1a): the status comma filter still works with the new query
    public async Task WOM37_Regression_GivenStatusList_WhenListed_ThenOnlyThoseStatuses()
    {
        var x = await SetupAsync(fx, "r7a-list-reg");
        var tag = "REG" + Stamp();
        var draft = await OrderAsync(x, $"{tag} draft");
        var approved = await OrderAsync(x, $"{tag} approved", "approved");
        var progress = await OrderAsync(x, $"{tag} progress", "in_progress");

        var ids = await IdsAsync(x.Admin, ("q", tag), ("status", "draft,approved"));
        Assert.Equal(new[] { approved, draft }.Order(), ids.Order());
        Assert.DoesNotContain(progress, ids);
        Assert.Equal(new[] { progress, approved, draft }, await IdsAsync(x.Admin, ("q", tag))); // default order unchanged: newest first
    }

    [Fact] // regression (R6a F100): the awaiting-verification view still lists Completed orders awaiting a verifier, and an unknown view is still 422
    public async Task WOM37_Regression_GivenAwaitingVerificationView_WhenListed_ThenStillWorks()
    {
        var x = await SetupAsync(fx, "r7a-list-awv");
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "r7aawv", x.O.Org.SiteId);
        var wo = await R6aQa.SafetyCompletedAsync(fx, x, tec);

        Assert.Contains(wo, await IdsAsync(x.Admin, ("view", "awaiting_verification")));
        await FieldErrorAsync(await ListAsync(x.Admin, ("view", "no_such_view")), "view", "unknown view");
    }

    // ============================================================================ performance floor

    [Fact] // performance floor (list endpoint with real volume): 120 orders, a filtered, sorted, searched page answers within 3 seconds
    public async Task WOM37_Performance_GivenManyOrders_WhenFilteredSortedSearched_ThenWithinThreshold()
    {
        var x = await SetupAsync(fx, "r7a-list-perf");
        var tag = "PRF" + Stamp();
        await using (var c = await fx.OpenAsync(DbRole.Super))
        {
            // 120 copies of one created order (numbers and qr codes unique), inserted in one statement: data volume, not behaviour
            var seed = await OrderAsync(x, $"{tag} seed");
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order (org_id, id, number, title, status, site_id, location_id, type_id, closeout_level, priority_id, safety_flag, planned_work,
                  source, qr_code, requester_user_id, contact_user_id, created_by, updated_by)
                SELECT w.org_id, uuidv7(), w.number || '-' || g, w.title || ' ' || g, w.status, w.site_id, w.location_id, w.type_id, w.closeout_level, w.priority_id,
                  w.safety_flag, w.planned_work, w.source, substr(md5(random()::text), 1, 12), w.requester_user_id, w.contact_user_id, w.created_by, w.updated_by
                FROM app.work_order w, generate_series(1, 120) g WHERE w.id = @w
                """, ("w", seed));
        }

        var sw = Stopwatch.StartNew();
        var page = await ListOkAsync(x.Admin, ("q", tag), ("status", "draft"), ("sort", "due"), ("dir", "desc"), ("pageSize", 50));
        sw.Stop();
        Assert.True((int)page["total"]! >= 121, $"total {(int)page["total"]!}");
        Assert.Equal(50, Items(page).Length);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"list answered in {sw.Elapsed.TotalMilliseconds} ms");
    }
}
