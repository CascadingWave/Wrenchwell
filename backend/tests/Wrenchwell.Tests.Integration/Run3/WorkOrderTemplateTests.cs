using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R4aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R4a, WOM-01 template path and work order templates (WorkOrders spec 7.1 "Start from template"; Checklists spec 4.1
/// work_order_template, 12 permissions; contract F60). The order made from a template records source template through the one
/// creation routine, copies the template's checklist, and keeps the approval guard. Red until the round exists. Assumptions C4
/// and C12 in R4aQa.cs. "Prefill" is a screen behaviour (scr-wom-add); the API stores what the form sends.
/// </summary>
public sealed class WorkOrderTemplateTests(TestDatabase fx)
{
    [Fact] // WOM-01 template path: a work order template is offered in the lookups; an order made from it records source template, copies its checklist and is a Draft; the created event names the source
    public async Task WOM01_GivenWorkOrderTemplate_WhenOrderCreatedFromIt_ThenSourceTemplateAndChecklistCopied()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-wot-path");
        var (checklist, version) = await PublishedAsync(x.Admin, Unique("Monthly pump checklist"), [Step("check", "Coupling guard secure"), Step("check", "No seal leak")]);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pln");
        var template = await WoTemplateAsync(pln.Client, NewWoTemplate(x, Unique("Monthly pump PM"), checklist));

        Assert.Contains(template, WoTemplateIds(await LookupsAsync(pln.Client)));
        var detail = await WoQa.OkAsync(await pln.Client.GetAsync($"{WoTemplates}/{template}"), "GET work order template");
        Assert.Equal("Monthly pump check", (string?)detail["title"]);
        Assert.Equal(checklist.ToString(), (string?)detail["checklistTemplateId"]);
        Assert.Equal(1.5m, (decimal)detail["estimatedHours"]!);

        var body = WoQa.NewWo(x, title: "Monthly pump check", type: x.TypeRoutinePm, estimatedHours: 1.5m);
        body["workOrderTemplateId"] = template;
        var view = await WoQa.CreateOkAsync(pln.Client, body);
        var wo = WoQa.Id(view);

        Assert.Equal("template", (string?)view["source"]);
        Assert.Equal("draft", (string?)view["status"]);
        var steps = await StepsAsync(pln.Client, wo);
        Assert.Equal(["Coupling guard secure", "No seal leak"], steps.Select(s => (string?)s["label"]).ToArray());
        Assert.All(steps, s => Assert.Equal(version.ToString(), (string?)s["sourceVersionId"]));
        Assert.Contains("template", await WoQa.AuditTextAsync(fx, x.Org, "workorders.workorder.created", wo), StringComparison.Ordinal);
        Assert.Equal(1L, await WoQa.AuditAsync(fx, x.Org, "checklists.workordertemplate.created", template));
    }

    [Fact] // F60 approval guard unchanged: an order from a template of a type that needs approval is a Draft that cannot be started before approval
    public async Task WOM01_GivenTemplateOfApprovalType_WhenOrderCreated_ThenDraftAndNoStart()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-wot-approval");
        await R3bQa.SetTypeAsync(x.Admin, x.TypeProject, approvalRequired: true);
        var template = await WoTemplateAsync(x.Admin, NewWoTemplate(x, Unique("Project template"), type: x.TypeProject, title: "Install new pump base"));
        var body = WoQa.NewWo(x, title: "Install new pump base", type: x.TypeProject);
        body["workOrderTemplateId"] = template;
        var view = await WoQa.CreateOkAsync(x.Admin, body);

        Assert.Equal("draft", (string?)view["status"]);
        Assert.DoesNotContain("start", WoQa.Allowed(view));
    }

    [Fact] // F60: a retired work order template is not offered and cannot be used (422 on workOrderTemplateId); the retire event is written; existing orders keep their source
    public async Task WOM01_GivenRetiredTemplate_WhenUsed_ThenNotOfferedAndRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-wot-retire");
        var template = await WoTemplateAsync(x.Admin, NewWoTemplate(x, Unique("To retire")));
        var body = WoQa.NewWo(x, title: "Monthly pump check");
        body["workOrderTemplateId"] = template;
        var before = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, body));

        var rv = WoQa.Rv(await WoQa.OkAsync(await x.Admin.GetAsync($"{WoTemplates}/{template}"), "GET"));
        await WoQa.OkAsync(await x.Admin.PostAsync($"{WoTemplates}/{template}/retire", new { reason = "Superseded by the new PM", rowVersion = rv }), "retire");

        Assert.DoesNotContain(template, WoTemplateIds(await LookupsAsync(x.Admin)));
        var again = WoQa.NewWo(x, title: "Monthly pump check");
        again["workOrderTemplateId"] = template;
        await WoQa.FieldErrorAsync(await WoQa.CreateAsync(x.Admin, again), "workOrderTemplateId", "retired template");
        Assert.Equal(1L, await WoQa.AuditAsync(fx, x.Org, "checklists.workordertemplate.retired", template));
        Assert.Equal("template", (string?)(await WoQa.ViewAsync(x.Admin, before))["source"]);
    }

    [Fact] // spec 12 / endpoint floor: technician (no checklists.edit) 403 on create; organization B 404 on read and as a workOrderTemplateId; unauthenticated 401
    public async Task WOM01_GivenOutsiders_WhenWorkOrderTemplatesUsed_Then403404401()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-wot-access");
        var b = await WoQa.SetupAsync(fx, "r4a-wot-access-b");
        var template = await WoTemplateAsync(x.Admin, NewWoTemplate(x, Unique("Access probe")));
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "tec");

        await WoQa.RefusedAsync(await tec.Client.PostAsync(WoTemplates, NewWoTemplate(x, Unique("Technician template"))), HttpStatusCode.Forbidden, null, "technician create");
        await WoQa.RefusedAsync(await b.Admin.GetAsync($"{WoTemplates}/{template}"), HttpStatusCode.NotFound, null, "org B read");
        var cross = WoQa.NewWo(b, title: "Cross-organization template order");
        cross["workOrderTemplateId"] = template;
        var res = await WoQa.CreateAsync(b.Admin, cross);
        Assert.True((int)res.StatusCode is 404 or 422, $"org B using org A's template: {(int)res.StatusCode} {await BodyAsync(res)}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).PostAsync(WoTemplates, NewWoTemplate(x, "Anonymous"))).StatusCode);
    }

    [Theory] // checklist floor: name missing, blank, over length; title blank; negative hours; another org's checklist -> 422 (or 404 for the foreign id); nothing created
    [InlineData("no-name")]
    [InlineData("blank-name")]
    [InlineData("long-name")]
    [InlineData("blank-title")]
    [InlineData("negative-hours")]
    [InlineData("foreign-checklist")]
    public async Task WOM01_GivenInvalidWorkOrderTemplate_WhenSaved_ThenRefusedAndNothingCreated(string variant)
    {
        var x = await WoQa.SetupAsync(fx, "r4a-wot-fields");
        var b = await WoQa.SetupAsync(fx, "r4a-wot-fields-b");
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_template");
        object body = variant switch
        {
            "no-name" => new { title = "Check", typeId = x.TypeRoutinePm, priorityId = x.PrioRoutine },
            "blank-name" => NewWoTemplate(x, "  "),
            "long-name" => NewWoTemplate(x, new string('n', 201)),
            "blank-title" => NewWoTemplate(x, Unique("Blank title"), title: "   "),
            "negative-hours" => NewWoTemplate(x, Unique("Negative hours"), estimatedHours: -1m),
            _ => NewWoTemplate(x, Unique("Foreign checklist"), checklist: (await PublishedAsync(b.Admin, Unique("Org B list"), [Step("check", "B")])).Template),
        };
        var res = await x.Admin.PostAsync(WoTemplates, body);
        Assert.True((int)res.StatusCode is 422 || (variant == "foreign-checklist" && res.StatusCode == HttpStatusCode.NotFound),
            $"{variant}: expected 422, got {(int)res.StatusCode}: {await BodyAsync(res)}");
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_template"));
    }

    [Fact] // F60: editing a work order template (PUT) changes what the next order is offered, not orders already made; the updated event is written
    public async Task WOM01_GivenTemplateEdited_WhenRead_ThenUpdatedAndEventWritten()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-wot-edit");
        var template = await WoTemplateAsync(x.Admin, NewWoTemplate(x, Unique("Editable")));
        var current = await WoQa.OkAsync(await x.Admin.GetAsync($"{WoTemplates}/{template}"), "GET");
        var body = JsonNode.Parse(current.ToJsonString())!.AsObject();
        body["title"] = "Quarterly pump check";
        body["estimatedHours"] = 3;
        var saved = await WoQa.OkAsync(await x.Admin.PutAsync($"{WoTemplates}/{template}", body), "PUT");
        Assert.Equal("Quarterly pump check", (string?)saved["title"]);
        Assert.Equal(1L, await WoQa.AuditAsync(fx, x.Org, "checklists.workordertemplate.updated", template));
        await WoQa.RefusedAsync(await x.Admin.PutAsync($"{WoTemplates}/{template}", body), HttpStatusCode.PreconditionFailed, null, "stale row version");
    }
}
