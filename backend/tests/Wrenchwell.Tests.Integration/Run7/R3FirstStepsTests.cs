using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run6;
using static Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R3, ONB-R7-4 first-steps read model (live facts, nothing stored), red first. Seam: GET /onboarding/first-steps answers
/// {asOf, steps:[{id, state, count, link, needs}]} with the nine ids site, classes, locations, assets, labels, people, schedules, mail,
/// import_sequence and state done | todo | blocked. Gate 3: shown only to imports.administer on all sites (403 otherwise); computed from the
/// caller's organization only; booleans and counts, no names or emails. The AC1 fixture "no classes, ten assets" is impossible
/// (asset_class_id NOT NULL), so it is "no PM schedules, ten assets": the ten assets sit directly at the site node (so the locations step
/// stays todo), which makes site, classes, assets, people (the seeded technician is an active user besides the first administrator) and
/// mail done: 5 of 9. The card itself is frontend (AC5, AC7).
/// </summary>
public sealed class R3FirstStepsTests(TestDatabase fx)
{
    private static readonly string[] Nine = ["site", "classes", "locations", "assets", "labels", "people", "schedules", "mail", "import_sequence"];

    private static async Task<Dictionary<string, JsonObject>> StepsAsync(ApiClient c)
    {
        var body = await OkAsync(await c.GetAsync(FirstSteps), "GET first steps");
        var steps = (body["steps"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        return steps.ToDictionary(s => S(s, "id") ?? string.Empty, StringComparer.Ordinal);
    }

    private static string State(Dictionary<string, JsonObject> s, string id) => S(s[id], "state") ?? string.Empty;

    private async Task<(ApprovalOrg O, ApiClient Admin)> OrgWithTenAssetsAsync(string key)
    {
        var (o, admin) = await OrgAsync(fx, key);
        await MailOnAsync(admin);
        var cls = await fx.ClassAsync(o.Org.OrgId, "Pump " + Hex(4));
        for (var i = 0; i < 10; i++) await fx.AssetAsync(o.Org.OrgId, cls, o.Org.SiteId, $"FS-{Hex(6)}");
        return (o, admin);
    }

    [Fact] // ONB-R7-4-AC1 (red, Gate 3 fixture): one site, a class, ten assets at the site, no label, one other active user, mail configured, no sequence, no PM schedule: site, classes, assets, people, mail done; locations, labels, schedules, import_sequence todo; each step carries a link and a count; the read stores nothing
    public async Task ONB_R7_4_AC1_GivenFacts_WhenRead_ThenStatesFollowFactsAndNothingStored()
    {
        var (o, admin) = await OrgWithTenAssetsAsync("r3fs-ac1");
        var seq = await SeqAsync(fx, o.Org.OrgId);
        var assets = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset");

        var steps = await StepsAsync(admin);

        Assert.Equal(Nine, steps.Keys.ToArray());
        foreach (var id in new[] { "site", "classes", "assets", "people", "mail" }) Assert.True(State(steps, id) == "done", $"{id} done: {steps[id].ToJsonString()}");
        foreach (var id in new[] { "locations", "labels", "schedules", "import_sequence" }) Assert.True(State(steps, id) == "todo", $"{id} todo: {steps[id].ToJsonString()}");
        Assert.Equal(5, steps.Values.Count(s => S(s, "state") == "done"));
        Assert.All(steps.Values, s => Assert.False(string.IsNullOrWhiteSpace(S(s, "link")), "each step links to its screen: " + s.ToJsonString()));
        Assert.Equal(10m, R3Fix.FindNumber(steps["assets"], "count"));
        Assert.Equal(seq, await SeqAsync(fx, o.Org.OrgId));
        Assert.Equal(assets, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset"));
        var text = string.Join(" ", steps.Values.Select(s => s.ToJsonString()));
        Assert.DoesNotContain("@", text, StringComparison.Ordinal); // no emails
        Assert.DoesNotContain("Theo Tech", text, StringComparison.Ordinal); // no names
    }

    [Fact] // ONB-R7-4-AC2 (red): a location label printed, a location below the site and the Run 6 sequence completed turn labels, locations and import_sequence done on the next read; no row records the change (no audit row from the reads)
    public async Task ONB_R7_4_AC2_GivenNewFacts_WhenReadAgain_ThenStepsTurnDone()
    {
        var (o, admin) = await OrgWithTenAssetsAsync("r3fs-ac2");
        Assert.Equal("todo", State(await StepsAsync(admin), "labels"));

        var room = await fx.LocationAsync(o.Org.OrgId, o.Org.SiteId, "Room FS " + Hex(4));
        var qr = await R5Labels.FormatIdAsync(admin, "label_printer", "qr");
        await OkAsync(await admin.PostAsync($"{LocationLabels}/print", new { locationIds = new[] { room }, formatId = qr, copies = 1, output = "html" }), "print a location label");
        await R4Fix.Ok2xxAsync(await Rpt.WriteAsync(admin, R4Fix.Onboarding, new Dictionary<string, object?> { ["kinds"] = null }), "start onboarding");
        foreach (var step in R4Fix.ItemsOf((await R2.OkJsonAsync(await admin.GetAsync(R4Fix.Onboarding)))["steps"]))
        {
            var state = await R2.OkJsonAsync(await admin.GetAsync(R4Fix.Onboarding));
            var current = R4Fix.ItemsOf(state["steps"]).Single(s => (S(s, "id") ?? S(s, "kind")) == (S(step, "id") ?? S(step, "kind")));
            if ((S(current, "state") ?? string.Empty).ToLowerInvariant() is "committed" or "skipped" or "done") continue;
            await Rpt.WriteAsync(admin, $"{R4Fix.Onboarding}/steps/{S(step, "id") ?? S(step, "kind")}/skip",
                new { reason = "Entered by hand (QA R3)", rowVersion = Rpt.I(current, "rowVersion") ?? Rpt.I(state, "rowVersion") });
        }

        await R4Fix.Ok2xxAsync(await Rpt.WriteAsync(admin, R4Fix.Onboarding + "/complete", new { }), "complete onboarding");
        var seq = await SeqAsync(fx, o.Org.OrgId);

        var steps = await StepsAsync(admin);

        foreach (var id in new[] { "labels", "locations", "import_sequence" }) Assert.True(State(steps, id) == "done", $"{id} done: {steps[id].ToJsonString()}");
        Assert.Equal(8, steps.Values.Count(s => S(s, "state") == "done"));
        Assert.Equal(seq, await SeqAsync(fx, o.Org.OrgId));
    }

    [Fact] // ONB-R7-4-AC3 (red): a Planner and a Site A administrator holding imports.administer at Site A only get 403; the all-sites administrator gets 200
    public async Task ONB_R7_4_AC3_GivenSiteLimitedOrPlanner_WhenRead_Then403()
    {
        var (o, admin) = await OrgAsync(fx, "r3fs-ac3");
        var plannerEmail = $"planner.{Hex(8)}@{o.Org.Code}.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Pat Planner", plannerEmail, BaselineRoles.Planner);
        var plannerClient = await fx.SessionAsync(o.Org.Code, plannerEmail);
        var siteAdmin = await PersonAsync(fx, o, admin, "r3fssitea", [o.Org.SiteId], "imports.view", "imports.create", "imports.administer");

        await StatusAsync(await plannerClient.GetAsync(FirstSteps), HttpStatusCode.Forbidden, "planner");
        await StatusAsync(await siteAdmin.Client.GetAsync(FirstSteps), HttpStatusCode.Forbidden, "Site A administrator");
        await OkAsync(await admin.GetAsync(FirstSteps), "all-sites administrator");
    }

    [Fact] // ONB-R7-4-AC4 (red): an all-sites imports.administer holder without scheduling.create sees the schedules step blocked with needs naming "scheduling create" and no link; other steps unaffected
    public async Task ONB_R7_4_AC4_GivenNoSchedulingCreate_WhenRead_ThenSchedulesBlocked()
    {
        var (o, admin) = await OrgAsync(fx, "r3fs-ac4");
        var p = await PersonAsync(fx, o, admin, "r3fsnosch", [], "imports.view", "imports.create", "imports.administer", "assets.view", "assets.create",
            "asset_classes.view", "asset_classes.create", "locations.view", "locations.create", "users.view", "users.create", "labels.view", "labels.create", "scheduling.view");

        var steps = await StepsAsync(p.Client);

        Assert.Equal("blocked", State(steps, "schedules"));
        Assert.Contains("scheduling create", S(steps["schedules"], "needs") ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.True(string.IsNullOrEmpty(S(steps["schedules"], "link")), "a blocked step has no link");
        Assert.NotEqual("blocked", State(steps, "assets"));
    }

    [Fact] // ONB-R7-4-AC6 (red): organization A with ten assets, organization B with none: B's administrator sees assets todo with count 0 and no A id
    public async Task ONB_R7_4_AC6_GivenOtherOrganizationAssets_WhenBReads_ThenOwnCountsOnly()
    {
        var (a, _) = await OrgWithTenAssetsAsync("r3fs-ac6-a");
        var (_, adminB) = await OrgAsync(fx, "r3fs-ac6-b");

        var steps = await StepsAsync(adminB);

        Assert.Equal("todo", State(steps, "assets"));
        Assert.Equal(0m, R3Fix.FindNumber(steps["assets"], "count") ?? 0m);
        var text = string.Join(" ", steps.Values.Select(s => s.ToJsonString()));
        Assert.DoesNotContain(a.Org.OrgId.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // NC1_ (negative control for AC6): A's own administrator sees its ten assets (count 10, done)
    public async Task NC1_ONB_R7_4_AC6_GivenOwnOrganization_WhenRead_ThenTenAssets()
    {
        var (_, adminA) = await OrgWithTenAssetsAsync("r3fs-nc1");
        var steps = await StepsAsync(adminA);
        Assert.Equal("done", State(steps, "assets"));
        Assert.Equal(10m, R3Fix.FindNumber(steps["assets"], "count"));
    }
}
