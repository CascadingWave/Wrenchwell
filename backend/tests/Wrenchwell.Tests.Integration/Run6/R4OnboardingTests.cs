using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R4Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R4a, PLT-54 (onboarding over the existing import wizard; r4_contract.md section 0 PLT-54, A10, C-11, digest R4.8): ONE
/// onboarding_progress row per organization (unique on org_id; a second start is 409 onboarding_sequence_exists), seven steps in ImportOrder
/// order, no people import (invitations stay manual), skip with a reason, completion refused while steps are open (409 onboarding_steps_open)
/// and audited imports.onboarding.done once every step is done or skipped; start and skip audit imports.onboarding.updated; GET needs
/// imports.view (403 otherwise); another organization sees none of it. R4Q1 routes; a step is addressed by its "id", else its "kind". Red until R4.
/// </summary>
public sealed class R4OnboardingTests(TestDatabase fx)
{
    private static Task<HttpResponseMessage> StartAsync(ApiClient c) => WriteAsync(c, Onboarding, new Dictionary<string, object?> { ["kinds"] = null });

    private static async Task<JsonObject> StateAsync(ApiClient c) => await Inv.StatusAsync(await c.GetAsync(Onboarding), HttpStatusCode.OK, "GET onboarding");

    private static JsonObject[] Steps(JsonObject state) => ItemsOf(state["steps"] ?? state["sequence"]?["steps"]);

    private static string StepRef(JsonObject step) => S(step, "id") ?? S(step, "kind") ?? throw new Xunit.Sdk.XunitException("a step carries an id or kind: " + step.ToJsonString());

    private static int? RowVersion(JsonObject state, JsonObject step) => I(step, "rowVersion") ?? I(state, "rowVersion") ?? I(state["sequence"], "rowVersion");

    [Fact] // PLT-54 / A10: starting creates exactly one onboarding_progress row; GET shows seven steps; imports.onboarding.updated is audited
    public async Task PLT54_A10_GivenAdministrator_WhenStarting_ThenOneRowSevenStepsAudited()
    {
        var (org, admin) = await FreshOrgAsync(fx, "qa-onb");
        await Ok2xxAsync(await StartAsync(admin), "start onboarding");
        Assert.Equal(1L, await fx.CountAsync(org.OrgId, "SELECT count(*) FROM app.onboarding_progress"));
        var steps = Steps(await StateAsync(admin));
        Assert.Equal(7, steps.Length);
        Assert.True(await fx.AuditCountAsync(org.OrgId, OnboardingUpdated) >= 1);
    }

    [Fact] // A10 negative: a second start is 409 onboarding_sequence_exists and the organization still has one row; the catalog holds a unique key on org_id alone
    public async Task PLT54_A10_GivenStarted_WhenStartedAgain_Then409AndStillOneRow()
    {
        var (org, admin) = await FreshOrgAsync(fx, "qa-onb");
        await Ok2xxAsync(await StartAsync(admin), "start onboarding");
        await RefusedAnyAsync(await StartAsync(admin), 409, "second start", "onboarding_sequence_exists");
        Assert.Equal(1L, await fx.CountAsync(org.OrgId, "SELECT count(*) FROM app.onboarding_progress"));
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM pg_index i JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = i.indkey[0]
            WHERE i.indrelid = 'app.onboarding_progress'::regclass AND i.indisunique AND i.indnkeyatts = 1 AND a.attname = 'org_id'
            """) >= 1, "a unique key on onboarding_progress (org_id)");
    }

    [Fact] // PLT-54-AC1 / AC5: the steps follow ImportOrder (classes and locations before assets, assets before parts and vendors) and none imports people or users
    public async Task PLT54_AC1_AC5_GivenSteps_WhenRead_ThenImportOrderAndNoPeopleImport()
    {
        var (_, admin) = await FreshOrgAsync(fx, "qa-onb");
        await Ok2xxAsync(await StartAsync(admin), "start onboarding");
        var kinds = Steps(await StateAsync(admin)).Select(s => S(s, "kind") ?? string.Empty).ToList();
        int Pos(string k) => kinds.FindIndex(x => x.Contains(k, StringComparison.OrdinalIgnoreCase));
        Assert.True(Pos("asset_class") >= 0 || Pos("class") >= 0, "a classes step: " + string.Join(", ", kinds));
        Assert.True(Pos("location") >= 0 && Pos("part") >= 0, "locations and parts steps: " + string.Join(", ", kinds));
        var assets = kinds.FindIndex(x => x.Equals("assets", StringComparison.OrdinalIgnoreCase) || x.Equals("asset", StringComparison.OrdinalIgnoreCase));
        Assert.True(assets > Pos("location") && assets > Pos("class") && Pos("part") > assets, "ImportOrder: classes, locations, assets, parts: " + string.Join(", ", kinds));
        var people = Steps(await StateAsync(admin)).Where(s => (S(s, "kind") ?? string.Empty).Contains("user", StringComparison.OrdinalIgnoreCase)
            || (S(s, "kind") ?? string.Empty).Contains("people", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.All(people, p => Assert.True(S(p, "batchId") is null && !p.ToJsonString().Contains("template", StringComparison.OrdinalIgnoreCase),
            "a people step only links to invitations (no import): " + p.ToJsonString()));
    }

    [Fact] // PLT-54 E-36 / AC7: completing with open steps is 409 onboarding_steps_open; after every step is skipped with a reason the completion is recorded and audited imports.onboarding.done once
    public async Task PLT54_AC7_GivenOpenSteps_WhenCompleted_Then409ThenDoneAfterSkips()
    {
        var (org, admin) = await FreshOrgAsync(fx, "qa-onb");
        await Ok2xxAsync(await StartAsync(admin), "start onboarding");
        await RefusedAnyAsync(await WriteAsync(admin, Onboarding + "/complete", new { }), 409, "complete with open steps", "onboarding_steps_open");
        Assert.Equal(0L, await fx.AuditCountAsync(org.OrgId, OnboardingDone));

        foreach (var step in Steps(await StateAsync(admin)))
        {
            var state = await StateAsync(admin);
            var current = Steps(state).Single(s => StepRef(s) == StepRef(step));
            if (S(current, "state") is "Committed" or "committed" or "Skipped" or "skipped" or "done" or "Done") continue;
            var res = await WriteAsync(admin, $"{Onboarding}/steps/{StepRef(step)}/skip", new { reason = "Entered by hand later (QA)", rowVersion = RowVersion(state, current) });
            if ((int)res.StatusCode is >= 200 and < 300) continue;
            Assert.True(res.StatusCode == HttpStatusCode.Conflict || (int)res.StatusCode == 422, $"skip {StepRef(step)}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }

        await Ok2xxAsync(await WriteAsync(admin, Onboarding + "/complete", new { }), "complete");
        Assert.Equal(1L, await fx.AuditCountAsync(org.OrgId, OnboardingDone));
        Assert.True(await fx.AuditCountAsync(org.OrgId, OnboardingUpdated) >= 2, "start and skips audited imports.onboarding.updated");
    }

    [Fact] // PLT-54-AC6: a user without imports.view gets 403 on GET /onboarding and on start; nothing is created
    public async Task PLT54_AC6_GivenUserWithoutImportsView_WhenOpening_Then403()
    {
        var (org, _) = await FreshOrgAsync(fx, "qa-onb");
        var email = $"tech.{Guid.NewGuid():N}"[..20] + $"@{org.Code}.test";
        await fx.CreateUserAsync(org.OrgId, "Tess Tech", email, BaselineRoles.Technician);
        var tech = await fx.SessionAsync(org.Code, email);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync(Onboarding)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await StartAsync(tech)).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(org.OrgId, "SELECT count(*) FROM app.onboarding_progress"));
    }

    [Fact] // PLT-54-AC9: organization B's administrator sees none of A's onboarding (B's GET has no sequence; A's step URL answers 404 for B)
    public async Task PLT54_AC9_GivenOtherOrganization_WhenReading_ThenNothingOfA()
    {
        var (_, a) = await FreshOrgAsync(fx, "qa-onb");
        var (_, b) = await FreshOrgAsync(fx, "qa-onb");
        await Ok2xxAsync(await StartAsync(a), "A starts");
        var stepA = Steps(await StateAsync(a)).First();
        var bState = await b.GetAsync(Onboarding);
        var bBody = await bState.Content.ReadAsStringAsync();
        Assert.True(bState.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound, $"B GET: {(int)bState.StatusCode}");
        if (bState.StatusCode == HttpStatusCode.OK) Assert.DoesNotContain(Steps(JsonNode.Parse(bBody) as JsonObject ?? []), s => S(s, "id") is { } sid && sid == S(stepA, "id"));
        if (S(stepA, "id") is { } id)
            Assert.Equal(HttpStatusCode.NotFound, (await WriteAsync(b, $"{Onboarding}/steps/{id}/skip", new { reason = "cross-org probe (QA)", rowVersion = 1 })).StatusCode);
    }
}
