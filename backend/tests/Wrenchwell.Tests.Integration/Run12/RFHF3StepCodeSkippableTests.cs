using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster H, cluster-F delta item 3 (QA25, red first; head 9ffcec86): work\fixitems_r4b.txt "R4 cluster F delta review" item 3
/// (LOW). WorkOrderStepService.PackStepNotSkippableAsync matches the pack step by LABEL, so a renamed pack step escapes skippable false and a
/// licensee step that reuses a pack step's label inherits it. QA contract (each lives here once; the Developer honours it or raises it):
/// F3a. Skippability follows a STABLE pack step code copied at materialization (pack step -> template step at switch-on, carried to every
///      later draft of that template by the step's id, and to the order's step): the licensee publishes version 2 of the materialized crane
///      return confirmation with "Guards reinstalled" (pack step, skippable false) RENAMED "Guards refitted" (same step id) and a NEW step (no
///      id) labelled "Guards reinstalled"; on a new crane order (version 2 auto-attached) skipping "Guards refitted" with a reason is refused
///      422 step_not_skippable and the step stays pending; skipping the new "Guards reinstalled" is accepted (skipped).
/// F3b. Sibling (guard): the unchanged pack step "Safety devices reactivated" is still refused 422 step_not_skippable.
/// F3c. Cross-organization: Bravo's administrator recording Alpha's renamed pack step -> 404, the step pending.
/// SCHEMA: the code needs a home - a nullable pack_step_code on app.checklist_template_step (copied by the provisioner and by a new draft)
/// and either on app.work_order_step or a work_order_step -> template step reference; that is a migration (next free number) and a shipped
/// content change (a stable code per pack step, structure only, F552). Not built here (QA writes no product code); the red tests need no
/// skeleton. Also in the item (no behavioural test, a refactor): one helper for the name-versus-code fallback (PackItems.cs:49-53 and its two
/// duplicates); M127 has no backfill (no deployed database holds pack rows; note only).
/// Synthetic data only; R12Eq world; fixed dates (2027-05-04 Chicago).
/// </summary>
public sealed class RFHF3StepCodeSkippableTests(TestDatabase fx)
{
    private const string StepNotSkippable = "step_not_skippable";
    private const string Renamed = "Guards refitted";
    private const string Reused = "Guards reinstalled";

    private sealed record Steps(Eq E, Guid Crane, Guid Order, R2Pack.Person Rene);

    /// <summary>
    /// The R12Eq world; administrator A publishes version 2 of the materialized return confirmation (the pack step "Guards reinstalled" renamed
    /// "Guards refitted" keeping its id, a new step "Guards reinstalled" added); a crane order (version 2 auto-attached) assigned to Rene, started.
    /// </summary>
    private async Task<Steps> RenamedOrderAsync(string key)
    {
        var e = await WorldAsync(fx, "rfhf3" + key, Chi(2027, 5, 4, 8));
        var admin = e.X.AdminA;
        var template = await TemplateAsync(fx, e.Org, ReturnConfirmation);
        var published = WoQa.Id(R4aQa.Versions(await R4aQa.TemplateAsync(admin, template)).Single(v => (string?)v["state"] == "published"));
        await R3.CreatedJsonAsync(await R4aQa.NewDraftAsync(admin, template, published));
        var draft = R4aQa.DraftId(await R4aQa.TemplateAsync(admin, template));
        var existing = (await R4aQa.VersionAsync(admin, template, draft))["steps"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.True(existing.Any(s => (string?)s["label"] == Reused), "set-up: the draft copies the pack step " + Reused);
        var steps = existing.Select(s =>
        {
            var label = (string?)s["label"] == Reused ? Renamed : (string)s["label"]!;
            var d = R4aQa.Step("check", label);
            d["id"] = (string?)s["id"];
            return d;
        }).ToList();
        steps.Add(R4aQa.Step("check", Reused));
        await WoQa.OkAsync(await R4aQa.PutVersionAsync(admin, template, draft, steps, changeNote: "Licensee renames a step and adds one (QA)"), "set-up: version 2 steps");
        await WoQa.OkAsync(await R4aQa.PublishAsync(admin, template, draft), "set-up: publish version 2");

        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-71", "CR71");
        var rene = await BaselineAsync(fx, e, BaselineRoles.Technician, "Rene");
        await HoldsAsync(admin, rene.Id, await QualTypeAsync(fx, e.Org, DesignatedPerson), "2026-12-01", "2028-12-01");
        var wo = await OrderAsync(fx, e, crane, "Crane work CR-71");
        var assign = await R12Proc.AssignAsync(admin, wo, rene.Id);
        if (assign.StatusCode == HttpStatusCode.Conflict) assign = await R12Proc.AssignAsync(admin, wo, rene.Id, ack: true, reason: "Crane crew");
        await R9Calc.OkAsync(assign, "set-up: assign Rene");
        await R6Q.StartAsync(admin, wo);
        Now = Chi(2027, 5, 4, 9);
        var labels = (await StepsAsync(fx, e.Org, wo)).Select(s => s.Label).ToList();
        Assert.True(labels.Contains(Renamed) && labels.Contains(Reused), $"set-up: the order carries version 2: {string.Join(", ", labels)}");
        return new Steps(e, crane, wo, rene);
    }

    private Task<string> ResultAsync(Guid org, Guid step) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT result FROM app.work_order_step WHERE id = @s", ("s", step)));

    [Fact] // F3a (red): the renamed pack step "Guards refitted" skipped with a reason -> 422 step_not_skippable, pending (today 200: the label no longer matches)
    public async Task F3_GivenRenamedPackStep_WhenSkipped_ThenRefused()
    {
        var s = await RenamedOrderAsync("a");
        var step = await StepAsync(fx, s.E.Org, s.Order, Renamed);
        await R9Calc.RefusedAsync(await R6Q.RecordStepAsync(s.Rene.Client, s.Order, step, "skipped", skipReason: "Guard not reachable today"), 422, StepNotSkippable, null,
            "skip the renamed pack step");
        Assert.Equal("pending", await ResultAsync(s.E.Org, step));
    }

    [Fact] // F3a (red): the licensee's new step reusing the label "Guards reinstalled" skipped with a reason -> 200 skipped (today 422: it inherits the pack flag by label)
    public async Task F3_GivenLicenseeStepReusingPackLabel_WhenSkipped_ThenSkipped()
    {
        var s = await RenamedOrderAsync("b");
        var step = await StepAsync(fx, s.E.Org, s.Order, Reused);
        await R9Calc.OkAsync(await R6Q.RecordStepAsync(s.Rene.Client, s.Order, step, "skipped", skipReason: "Second guard check done on the next shift"), "skip the licensee step");
        Assert.Equal("skipped", await ResultAsync(s.E.Org, step));
    }

    [Fact] // F3b sibling (guard): the unchanged pack step "Safety devices reactivated" skipped -> 422 step_not_skippable, pending
    public async Task F3_Sibling_GivenUnchangedPackStep_WhenSkipped_ThenRefused()
    {
        var s = await RenamedOrderAsync("s");
        var step = await StepAsync(fx, s.E.Org, s.Order, "Safety devices reactivated");
        await R9Calc.RefusedAsync(await R6Q.RecordStepAsync(s.Rene.Client, s.Order, step, "skipped", skipReason: "Not reachable today"), 422, StepNotSkippable, null,
            "skip an unchanged pack step");
        Assert.Equal("pending", await ResultAsync(s.E.Org, step));
    }

    [Fact] // F3c cross-org: Bravo's administrator recording Alpha's renamed pack step -> 404, the step pending
    public async Task F3_CrossOrg_GivenOtherOrganization_WhenRecordsStep_ThenNotFound()
    {
        var s = await RenamedOrderAsync("x");
        var step = await StepAsync(fx, s.E.Org, s.Order, Renamed);
        var bravo = await BravoAsync(fx, "rfhf3x");
        var res = await bravo.PutAsync($"{WorkOrders}/{s.Order}/steps/{step}", new { result = "skipped", skipReason = "Bravo", rowVersion = 1 });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal("pending", await ResultAsync(s.E.Org, step));
    }
}
