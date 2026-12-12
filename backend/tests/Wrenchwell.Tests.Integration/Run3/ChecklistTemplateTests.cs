using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R4aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R4a, WOM-13 checklist templates and versions, copy at creation, attaching and choosing (Checklists spec 4, 4.2 TV1-TV5,
/// 5 copy at creation, 6 resolution order, 12 permissions; contract F54, F59). Red until the round exists. Assumptions C1-C5 and
/// C10 in R4aQa.cs. Discrepancies left to the Developer (Gate 3): WOM-13-AC2 names the event workorders.checklist.version_published;
/// the contract (binding) names checklists.template.published, which is what is asserted. The completion refusal code of a plain
/// checklist is not named by the contract; the status (409) and the step named in the body are asserted.
/// </summary>
public sealed class ChecklistTemplateTests(TestDatabase fx)
{
    private static List<Dictionary<string, object?>> NumberAndPhoto(Guid bar) =>
    [
        Step("number", "Discharge pressure", unit: bar, min: 0m, max: 10m),
        Step("photo", "Photo of nameplate", minCount: 1),
    ];

    // ============================================================================ WOM-13-AC1

    [Fact] // WOM-13-AC1: required number and photo steps show in order; completing with the photo missing is refused naming it; after the photo it completes
    public async Task WOM13_AC1_GivenRequiredNumberAndPhoto_WhenCompletingWithOneMissing_ThenStepsInOrderMissingNamedAndRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-ac1");
        var bar = await BarAsync(fx, x);
        var (t, _) = await PublishedAsync(x.Admin, Unique("Pump weekly check"), NumberAndPhoto(bar));
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));

        var steps = await StepsAsync(x.Admin, wo);
        Assert.Equal(["Discharge pressure", "Photo of nameplate"], steps.Select(s => (string?)s["label"]).ToArray());
        Assert.All(steps, s => Assert.Equal("pending", (string?)s["result"]));
        await RecordOkAsync(x.Admin, wo, WoQa.Id(steps[0]), "done", value: "4.2");

        var refused = await CompleteAsync(x.Admin, wo);
        var text = await BodyAsync(refused);
        Assert.True(refused.StatusCode == HttpStatusCode.Conflict, $"complete with a required step missing: expected 409, got {(int)refused.StatusCode}: {text}");
        Assert.Contains("Photo of nameplate", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Discharge pressure", text, StringComparison.Ordinal);
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));

        var photoStep = WoQa.Id(steps[1]);
        var photo = await PhotoAsync(x.Admin, wo, photoStep);
        await RecordOkAsync(x.Admin, wo, photoStep, "done", photos: [photo]);
        await WoQa.OkAsync(await CompleteAsync(x.Admin, wo), "complete with every required step done");
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
    }

    // ============================================================================ WOM-13-AC2

    [Fact] // WOM-13-AC2: a template auto-attached to an asset class is copied (v1) onto an order on an asset of that class; publishing v2 later leaves the order on v1 and writes the publish event; a new order takes v2
    public async Task WOM13_AC2_GivenClassAttachedTemplate_WhenV2PublishedAfterOrder_ThenOrderKeepsV1AndPublishEventsWritten()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-ac2");
        var (cls, asset, _) = await ClassAssetAsync(fx, x, "Forklift");
        var (t, v1) = await PublishedAsync(x.Admin, Unique("Forklift pre-use"), [Step("check", "Horn works"), Step("check", "Forks not cracked")],
            attachments: [Attach("asset_class", cls, autoAttach: true)]);

        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [asset]));
        var copied = await StepsAsync(x.Admin, wo);
        Assert.Equal(["Horn works", "Forks not cracked"], copied.Select(s => (string?)s["label"]).ToArray());
        Assert.All(copied, s => Assert.Equal(v1.ToString(), (string?)s["sourceVersionId"]));

        var v2 = await RepublishAsync(x.Admin, t, v1, [Step("check", "Horn and lights work"), Step("check", "Forks not cracked"), Step("check", "Seat belt latches")]);

        var after = await StepsAsync(x.Admin, wo);
        Assert.Equal(["Horn works", "Forks not cracked"], after.Select(s => (string?)s["label"]).ToArray()); // the order keeps v1 as copied
        Assert.All(after, s => Assert.Equal(v1.ToString(), (string?)s["sourceVersionId"]));
        Assert.Equal(2L, await StepRowsAsync(fx, x.Org, wo));
        Assert.Equal("superseded", await VersionStateAsync(fx, x.Org, v1));
        Assert.Equal("published", await VersionStateAsync(fx, x.Org, v2));
        Assert.Equal(2L, await TemplateAuditAsync(fx, x.Org, "checklists.template.published", t));
        Assert.Equal(1L, await TemplateAuditAsync(fx, x.Org, "checklists.template.superseded", t));
        Assert.True(await TemplateAuditAsync(fx, x.Org, "checklists.template.drafted", t) >= 2, "TV1 drafted for v1 and v2");

        var (next, _) = await WoQa.OrderInAsync(fx, x, "draft", WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [asset]));
        Assert.Equal(["Horn and lights work", "Forks not cracked", "Seat belt latches"], (await StepsAsync(x.Admin, next)).Select(s => (string?)s["label"]).ToArray());
    }

    [Fact] // spec 6 / WOM-13-AC2 "offers": a class template without auto-attach is offered in the lookups but never attached silently
    public async Task WOM13_AC2_GivenClassTemplateWithoutAutoAttach_WhenOrderMade_ThenOfferedNotAttached()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-offer");
        var (cls, asset, _) = await ClassAssetAsync(fx, x, "Chiller");
        var (t, _) = await PublishedAsync(x.Admin, Unique("Chiller round"), [Step("check", "Oil level in sight glass")], attachments: [Attach("asset_class", cls, autoAttach: false)]);

        Assert.Contains(t, Candidates(await LookupsAsync(x.Admin, x.TypeRoutinePm, asset)));
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "draft", WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [asset]));
        Assert.Equal(0L, await StepRowsAsync(fx, x.Org, wo));
    }

    [Fact] // spec 6: two non-auto candidates are both offered (the picker); an order made without a choice carries neither - no silent choice; an explicit choice is copied together with an auto-attached one
    public async Task WOM13_GivenTwoCandidatesAndAnAutoAttach_WhenOrdersMade_ThenNoSilentChoiceAndExplicitPlusAutoCopied()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-pick");
        var (cls, asset, _) = await ClassAssetAsync(fx, x, "Compressor");
        var (a, _) = await PublishedAsync(x.Admin, Unique("Compressor A"), [Step("check", "Belt tension A")], attachments: [Attach("asset_class", cls, false)]);
        var (b, _) = await PublishedAsync(x.Admin, Unique("Compressor B"), [Step("check", "Belt tension B")], attachments: [Attach("asset", asset, false)]);
        var (auto, _) = await PublishedAsync(x.Admin, Unique("Compressor auto"), [Step("check", "Drain condensate")], attachments: [Attach("asset_class", cls, true)]);

        var offered = Candidates(await LookupsAsync(x.Admin, x.TypeRoutinePm, asset));
        Assert.Contains(a, offered);
        Assert.Contains(b, offered);

        var (none, _) = await WoQa.OrderInAsync(fx, x, "draft", WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [asset]));
        Assert.Equal(["Drain condensate"], (await StepsAsync(x.Admin, none)).Select(s => (string?)s["label"]).ToArray());

        var (chosen, _) = await WoQa.OrderInAsync(fx, x, "draft", With(WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [asset]), b));
        var labels = (await StepsAsync(x.Admin, chosen)).Select(s => (string?)s["label"]).ToHashSet();
        Assert.Equal(new HashSet<string?> { "Belt tension B", "Drain condensate" }, labels);
        Assert.DoesNotContain("Belt tension A", labels);
        _ = auto;
    }

    [Fact] // spec 5 copy at creation: repeat_per_asset copies a step once per asset line; a step without it is copied once for the order
    public async Task WOM13_GivenRepeatPerAsset_WhenTwoAssetOrderCreated_ThenPerLineAndOrderLevelCopies()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-repeat");
        var (a1, _) = await AssetAsync(x, "Rooftop unit 1");
        var (a2, _) = await AssetAsync(x, "Rooftop unit 2");
        var (t, _) = await PublishedAsync(x.Admin, Unique("Rooftop round"),
            [Step("check", "Filter clean", repeatPerAsset: true), Step("text", "Roof access notes", required: false, maxLength: 200)]);

        var view = await WoQa.CreateOkAsync(x.Admin, With(WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [a1, a2]), t));
        var lines = Lines(view);
        var steps = await StepsAsync(x.Admin, WoQa.Id(view));
        Assert.Equal(3, steps.Length);
        foreach (var line in lines) Assert.Single(steps, s => (string?)s["label"] == "Filter clean" && (string?)s["workOrderAssetId"] == line.ToString());
        Assert.Single(steps, s => (string?)s["label"] == "Roof access notes" && s["workOrderAssetId"] is null);
        var progress = (await StepsViewAsync(x.Admin, WoQa.Id(view)))["progress"]!;
        Assert.Equal(0, (int)progress["done"]!);
        Assert.Equal(3, (int)progress["total"]!);
    }

    // ============================================================================ WOM-13-AC3

    [Fact] // WOM-13-AC3: a technician (checklists.view only) gets 403 on edit and publish; organization B gets 404 on read, edit and publish; nothing changes
    public async Task WOM13_AC3_GivenTechnicianAndOrgB_WhenEditingOrOpening_Then403And404AndNoStepChanged()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-ac3");
        var b = await WoQa.SetupAsync(fx, "r4a-chk-ac3-b");
        var (t, v) = await DraftAsync(x.Admin, Unique("Boiler room walk"), [Step("check", "Gauge glass clear")]);
        var before = (await VersionAsync(x.Admin, t, v))["steps"]!.ToJsonString();
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "tec");

        await WoQa.OkAsync(await tec.Client.GetAsync($"{Templates}/{t}"), "technician reads the template");
        await WoQa.RefusedAsync(await PutVersionAsync(tec.Client, t, v, [Step("check", "Hijacked step")], rvFrom: x.Admin), HttpStatusCode.Forbidden, null, "technician edit");
        await WoQa.RefusedAsync(await PublishAsync(tec.Client, t, v, rvFrom: x.Admin), HttpStatusCode.Forbidden, null, "technician publish");

        await WoQa.RefusedAsync(await b.Admin.GetAsync($"{Templates}/{t}"), HttpStatusCode.NotFound, null, "org B read");
        await WoQa.RefusedAsync(await b.Admin.GetAsync($"{Templates}/{t}/versions/{v}"), HttpStatusCode.NotFound, null, "org B read version");
        await WoQa.RefusedAsync(await PutVersionAsync(b.Admin, t, v, [Step("check", "Org B step")], rowVersion: 1), HttpStatusCode.NotFound, null, "org B edit");
        await WoQa.RefusedAsync(await b.Admin.PostAsync($"{Templates}/{t}/versions/{v}/publish", new { rowVersion = 1 }), HttpStatusCode.NotFound, null, "org B publish");
        await WoQa.RefusedAsync(await b.Admin.PostAsync($"{Templates}/{t}/withdraw", new { reason = "x", rowVersion = 1 }), HttpStatusCode.NotFound, null, "org B withdraw");
        Assert.DoesNotContain(t.ToString(), await BodyAsync(await b.Admin.GetAsync(Templates)), StringComparison.Ordinal);

        Assert.Equal(before, (await VersionAsync(x.Admin, t, v))["steps"]!.ToJsonString());
        Assert.Equal("draft", await VersionStateAsync(fx, x.Org, v));
    }

    [Fact] // WOM-13-AC3 / spec 4.1: organization B's template id on an order of organization A is not found; nothing is created
    public async Task WOM13_AC3_GivenOrgBTemplateId_WhenOrgACreatesOrder_ThenRefusedAndNothingCreated()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-xorg");
        var b = await WoQa.SetupAsync(fx, "r4a-chk-xorg-b");
        var (tb, _) = await PublishedAsync(b.Admin, Unique("Org B checklist"), [Step("check", "Org B only")]);
        var before = await WoQa.OrdersAsync(fx, x.Org);

        var res = await WoQa.CreateAsync(x.Admin, With(WoQa.NewWo(x, title: "Cross-organization template"), tb));
        Assert.True(res.StatusCode is HttpStatusCode.NotFound or (HttpStatusCode)422, $"expected 404 or 422, got {(int)res.StatusCode}: {await BodyAsync(res)}");
        Assert.Equal(before, await WoQa.OrdersAsync(fx, x.Org));
    }

    [Fact] // spec 12 role matrix: planner creates and edits but cannot publish (403) or withdraw (403); supervisor publishes; auditor cannot create (403); administrator withdraws
    public async Task WOM13_GivenRoleMatrix_WhenEachRoleActs_ThenOnlyPermittedActionsSucceed()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-roles");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pln");
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "sup");
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "aud");

        var (t, v) = await DraftAsync(pln.Client, Unique("Planner draft"), [Step("check", "Guard in place")]);
        await WoQa.OkAsync(await PutVersionAsync(pln.Client, t, v, [Step("check", "Guard in place"), Step("check", "Emergency stop tested")]), "planner edits the draft");
        await WoQa.RefusedAsync(await PublishAsync(pln.Client, t, v), HttpStatusCode.Forbidden, null, "planner publish (checklists.approve)");
        Assert.Equal("draft", await VersionStateAsync(fx, x.Org, v));
        await WoQa.OkAsync(await PublishAsync(sup.Client, t, v), "supervisor publishes");
        Assert.Equal("published", await VersionStateAsync(fx, x.Org, v));

        await WoQa.RefusedAsync(await CreateTemplateAsync(aud.Client, NewTemplate(Unique("Auditor template"))), HttpStatusCode.Forbidden, null, "auditor create");
        await WoQa.RefusedAsync(await WithdrawAsync(pln.Client, t), HttpStatusCode.Forbidden, null, "planner withdraw (checklists.administer)");
        await WoQa.RefusedAsync(await WithdrawAsync(sup.Client, t), HttpStatusCode.Forbidden, null, "supervisor withdraw (checklists.administer)");
        await WoQa.OkAsync(await WithdrawAsync(x.Admin, t), "administrator withdraws");
        Assert.Equal(1L, await TemplateAuditAsync(fx, x.Org, "checklists.template.withdrawn", t));
    }

    [Fact] // endpoint floor: unauthenticated calls answer 401 on list, read, create and publish
    public async Task WOM13_GivenNoSession_WhenTemplateRoutesCalled_Then401()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-anon");
        var (t, v) = await DraftAsync(x.Admin, Unique("Anon probe"), [Step("check", "Probe")]);
        var anon = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(Templates)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync($"{Templates}/{t}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync(Templates, NewTemplate("Anonymous"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync($"{Templates}/{t}/versions/{v}/publish", new { rowVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(PermitTemplates)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(WoTemplates)).StatusCode);
    }

    // ============================================================================ create and edit field rules

    [Theory] // checklist floor: name missing, empty, whitespace-only, over length; unknown kind -> 422; nothing created
    [InlineData("missing-name")]
    [InlineData("empty-name")]
    [InlineData("blank-name")]
    [InlineData("long-name")]
    [InlineData("bad-kind")]
    public async Task WOM13_GivenInvalidTemplate_WhenCreated_Then422AndNothingCreated(string variant)
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-fields");
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.checklist_template");
        object body = variant switch
        {
            "missing-name" => new { kind = "checklist", description = "x", attachments = Array.Empty<object>() },
            "empty-name" => NewTemplate(""),
            "blank-name" => NewTemplate("   "),
            "long-name" => NewTemplate(new string('n', 201)),
            _ => NewTemplate(Unique("Bad kind"), kind: "routine"),
        };
        var res = await CreateTemplateAsync(x.Admin, body);
        Assert.True((int)res.StatusCode == 422, $"{variant}: expected 422, got {(int)res.StatusCode}: {await BodyAsync(res)}");
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.checklist_template"));
    }

    [Theory] // spec 4.1 field limits on a step: label over 200, help text over 500, empty label, unknown step type -> 422; the draft keeps its steps
    [InlineData("label-201")]
    [InlineData("help-501")]
    [InlineData("label-blank")]
    [InlineData("bad-type")]
    public async Task WOM13_GivenInvalidStep_WhenDraftSaved_Then422AndDraftUnchanged(string variant)
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-stepfields");
        var (t, v) = await DraftAsync(x.Admin, Unique("Field rules"), [Step("check", "Valid step")]);
        var bad = variant switch
        {
            "label-201" => Step("check", new string('l', 201)),
            "help-501" => Step("check", "Help too long", helpText: new string('h', 501)),
            "label-blank" => Step("check", "   "),
            _ => Step("essay", "Unknown type"),
        };
        var res = await PutVersionAsync(x.Admin, t, v, [Step("check", "Valid step"), bad]);
        Assert.True((int)res.StatusCode == 422, $"{variant}: expected 422, got {(int)res.StatusCode}: {await BodyAsync(res)}");
        Assert.Equal(["Valid step"], (await VersionAsync(x.Admin, t, v))["steps"]!.AsArray().Select(s => (string?)s!["label"]).ToArray());
    }

    [Fact] // TV2: a stale row version on the draft answers 412 and nothing is written
    public async Task WOM13_TV2_GivenStaleRowVersion_WhenDraftSaved_Then412()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-tv2");
        var (t, v) = await DraftAsync(x.Admin, Unique("Concurrent draft"), [Step("check", "First")]);
        var stale = await VersionRvAsync(x.Admin, t, v);
        await WoQa.OkAsync(await PutVersionAsync(x.Admin, t, v, [Step("check", "Second")], rowVersion: stale), "first save");
        await WoQa.RefusedAsync(await PutVersionAsync(x.Admin, t, v, [Step("check", "Third")], rowVersion: stale), HttpStatusCode.PreconditionFailed, null, "stale save");
        Assert.Equal(["Second"], (await VersionAsync(x.Admin, t, v))["steps"]!.AsArray().Select(s => (string?)s!["label"]).ToArray());
        Assert.True(await TemplateAuditAsync(fx, x.Org, "checklists.template.edited", t) >= 1);
    }

    // ============================================================================ TV3 publish validation

    [Theory] // TV3 guards: number without unit, pick list with one choice, signature without meaning, before-start step without block mode, no steps -> refused (422) naming the step; the version stays draft
    [InlineData("number-no-unit", "Shaft runout")]
    [InlineData("picklist-one-choice", "Seal condition")]
    [InlineData("signature-no-meaning", "Technician signature")]
    [InlineData("before-start-no-block", "Isolation confirmed")]
    [InlineData("no-steps", null)]
    public async Task WOM13_TV3_GivenInvalidDraft_WhenPublished_ThenRefusedNamingStepAndStaysDraft(string variant, string? label)
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-tv3");
        List<Dictionary<string, object?>> steps = variant switch
        {
            "number-no-unit" => [Step("check", "Valid check"), Step("number", label!, min: 0m, max: 1m)],
            "picklist-one-choice" => [Step("pick_list", label!, choices: [Choice("good", "Good")])],
            "signature-no-meaning" => [Step("signature", label!)],
            "before-start-no-block" => [Step("check", label!, beforeStart: true)],
            _ => [],
        };
        var (t, v) = await DraftAsync(x.Admin, Unique("Invalid " + variant), steps);

        var res = await PublishAsync(x.Admin, t, v);
        var text = await BodyAsync(res);
        Assert.True((int)res.StatusCode == 422, $"{variant}: expected 422, got {(int)res.StatusCode}: {text}");
        if (label is not null) Assert.Contains(label, text, StringComparison.Ordinal);
        Assert.Equal("draft", await VersionStateAsync(fx, x.Org, v));
        Assert.Equal(0L, await TemplateAuditAsync(fx, x.Org, "checklists.template.published", t));
    }

    [Fact] // TV3 loto: a lockout/tagout item needs a pinned document revision of the same organization - none or another org's revision is refused; the org's own revision publishes and is kept on the version
    public async Task WOM13_TV3_GivenLotoItem_WhenPublished_ThenOwnPinnedRevisionRequired()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-loto");
        var b = await WoQa.SetupAsync(fx, "r4a-chk-loto-b");
        var own = await RevisionAsync(fx, x.Admin, x.Org, x.PlainAsset);
        var foreign = await RevisionAsync(fx, b.Admin, b.Org, b.PlainAsset);
        var steps = new List<Dictionary<string, object?>> { Step("check", "Energy isolated") };

        var (t1, v1) = await DraftAsync(x.Admin, Unique("Loto none"), steps, safety: [Safety("loto", "Lock out the feed")]);
        Assert.Equal(422, (int)(await PublishAsync(x.Admin, t1, v1)).StatusCode);

        var (t2, v2) = await DraftAsync(x.Admin, Unique("Loto foreign"), [Step("check", "Energy isolated")], safety: [Safety("loto", "Lock out the feed", revision: foreign)]);
        var crossRes = await PublishAsync(x.Admin, t2, v2);
        Assert.True((int)crossRes.StatusCode is 422 or 404, $"another org's revision: expected 422/404, got {(int)crossRes.StatusCode}");
        Assert.Equal("draft", await VersionStateAsync(fx, x.Org, v2));

        var (t3, v3) = await DraftAsync(x.Admin, Unique("Loto own"), [Step("check", "Energy isolated")], safety: [Safety("loto", "Lock out the feed", revision: own)]);
        await WoQa.OkAsync(await PublishAsync(x.Admin, t3, v3), "publish with the pinned revision");
        var item = (await VersionAsync(x.Admin, t3, v3))["safetyItems"]!.AsArray().Single()!;
        Assert.Equal(own.ToString(), (string?)item["documentRevisionId"]);
        _ = t1;
    }

    // ============================================================================ TV1, TV4, TV5, frozen versions

    [Fact] // TV1: one open draft per template - a second draft is refused (409); a published version is frozen - editing it is refused (409); the new draft copies every step
    public async Task WOM13_TV1_GivenPublishedVersion_WhenDraftedTwiceOrEdited_ThenOneOpenDraftAndPublishedFrozen()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-tv1");
        var (t, v1) = await PublishedAsync(x.Admin, Unique("Frozen"), [Step("check", "One"), Step("check", "Two")]);

        await WoQa.RefusedAsync(await PutVersionAsync(x.Admin, t, v1, [Step("check", "Changed")]), HttpStatusCode.Conflict, null, "edit a published version");
        var draft = await R3.CreatedJsonAsync(await NewDraftAsync(x.Admin, t, v1));
        var draftId = WoQa.Id(draft);
        Assert.Equal(["One", "Two"], (await VersionAsync(x.Admin, t, draftId))["steps"]!.AsArray().Select(s => (string?)s!["label"]).ToArray());
        Assert.Equal(2, (int)(await VersionAsync(x.Admin, t, draftId))["versionNo"]!);
        await WoQa.RefusedAsync(await NewDraftAsync(x.Admin, t, v1), HttpStatusCode.Conflict, null, "second open draft");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.checklist_template_version WHERE template_id = @t AND state = 'draft'", ("t", t)));
        Assert.Equal(["One", "Two"], (await VersionAsync(x.Admin, t, v1))["steps"]!.AsArray().Select(s => (string?)s!["label"]).ToArray());
    }

    [Fact] // TV4: abandoning a draft keeps it (never deleted) as abandoned with the event; an abandoned version cannot be published; a new draft may then be opened
    public async Task WOM13_TV4_GivenDraft_WhenAbandoned_ThenKeptAbandonedAndNotPublishable()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-tv4");
        var (t, v1) = await PublishedAsync(x.Admin, Unique("Abandon"), [Step("check", "Base")]);
        var draft = WoQa.Id(await R3.CreatedJsonAsync(await NewDraftAsync(x.Admin, t, v1)));

        await WoQa.OkAsync(await AbandonAsync(x.Admin, t, draft), "abandon");
        Assert.Equal("abandoned", await VersionStateAsync(fx, x.Org, draft));
        Assert.Equal(1L, await TemplateAuditAsync(fx, x.Org, "checklists.template.abandoned", t));
        await WoQa.RefusedAsync(await x.Admin.PostAsync($"{Templates}/{t}/versions/{draft}/publish", new { rowVersion = await VersionRvAsync(x.Admin, t, draft) }),
            HttpStatusCode.Conflict, null, "publish an abandoned version");
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.checklist_template_version WHERE template_id = @t", ("t", t)));
        await R3.CreatedJsonAsync(await NewDraftAsync(x.Admin, t, v1));
    }

    [Fact] // TV5 + scr-chk-template-list acceptance: a withdrawn template is not offered for new orders (lookups, explicit create refused) and open orders keep it
    public async Task WOM13_TV5_GivenWithdrawnTemplate_WhenNewOrdersMade_ThenNotOfferedAndOpenOrdersKeepIt()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-tv5");
        var (cls, asset, _) = await ClassAssetAsync(fx, x, "Press");
        var (t, _) = await PublishedAsync(x.Admin, Unique("Old press lockout"), [Step("check", "Ram blocked")], attachments: [Attach("asset_class", cls, false)]);
        var (open, _) = await WoQa.OrderInAsync(fx, x, "approved", With(WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [asset]), t));

        await WoQa.OkAsync(await WithdrawAsync(x.Admin, t), "withdraw");

        Assert.DoesNotContain(t, Candidates(await LookupsAsync(x.Admin, x.TypeRoutinePm, asset)));
        var before = await WoQa.OrdersAsync(fx, x.Org);
        await WoQa.FieldErrorAsync(await WoQa.CreateAsync(x.Admin, With(WoQa.NewWo(x, type: x.TypeRoutinePm, assets: [asset]), t)), "checklistTemplateIds", "explicit withdrawn template");
        Assert.Equal(before, await WoQa.OrdersAsync(fx, x.Org));
        Assert.Equal(["Ram blocked"], (await StepsAsync(x.Admin, open)).Select(s => (string?)s["label"]).ToArray());
        Assert.Equal("withdrawn", (string?)(await TemplateAsync(x.Admin, t))["status"]);
    }

    [Fact] // spec 5: a template with only a draft (never published) is not copied - copying takes the current published version only
    public async Task WOM13_GivenUnpublishedTemplate_WhenChosenExplicitly_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-unpub");
        var (t, _) = await DraftAsync(x.Admin, Unique("Never published"), [Step("check", "Draft only")]);
        await WoQa.FieldErrorAsync(await WoQa.CreateAsync(x.Admin, With(WoQa.NewWo(x, title: "Unpublished template order"), t)), "checklistTemplateIds", "draft-only template");
    }

    // ============================================================================ permit templates (configuration rows, F54)

    [Fact] // spec 4.1 / 12: permit templates are administered (checklists.administer): administrator creates and retires with events; planner create is 403; negative validity is 422; another org cannot read it
    public async Task WOM13_GivenPermitTemplates_WhenAdministered_ThenAdminOnlyAndValidated()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-permit");
        var b = await WoQa.SetupAsync(fx, "r4a-chk-permit-b");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pln");

        var created = await R3.CreatedJsonAsync(await x.Admin.PostAsync(PermitTemplates, NewPermitTemplate(Unique("Hot work permit"))));
        var id = WoQa.Id(created);
        Assert.True((bool)created["legallyRequired"]!);
        Assert.Equal(1L, await WoQa.AuditAsync(fx, x.Org, "checklists.permittemplate.created", id));

        await WoQa.RefusedAsync(await pln.Client.PostAsync(PermitTemplates, NewPermitTemplate(Unique("Planner permit"))), HttpStatusCode.Forbidden, null, "planner permit create");
        await WoQa.RefusedAsync(await x.Admin.PostAsync(PermitTemplates, NewPermitTemplate(Unique("Negative validity"), validityHours: -1)), (HttpStatusCode)422, null, "negative validity");
        await WoQa.RefusedAsync(await x.Admin.PostAsync(PermitTemplates, NewPermitTemplate("   ")), (HttpStatusCode)422, null, "blank name");
        await WoQa.RefusedAsync(await b.Admin.GetAsync($"{PermitTemplates}/{id}"), HttpStatusCode.NotFound, null, "org B read");
    }

    // ============================================================================ performance and contract shape

    [Fact] // performance floor: the template list with 30 templates answers within 2 seconds and every item carries id, name, kind and status
    public async Task WOM13_GivenThirtyTemplates_WhenListed_ThenFastAndShaped()
    {
        var x = await WoQa.SetupAsync(fx, "r4a-chk-perf");
        for (var i = 0; i < 30; i++) await R3.CreatedJsonAsync(await CreateTemplateAsync(x.Admin, NewTemplate(Unique($"Volume {i:00}"), i % 2 == 0 ? "checklist" : "inspection")));

        var watch = Stopwatch.StartNew();
        var res = await x.Admin.GetAsync($"{Templates}?pageSize=100");
        watch.Stop();
        var text = await BodyAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK, text);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"list took {watch.Elapsed.TotalMilliseconds} ms");
        var node = JsonNode.Parse(text);
        var items = (node is JsonArray arr ? arr : node!["items"]!.AsArray()).Select(n => n!.AsObject()).ToList();
        Assert.True(items.Count >= 30);
        Assert.All(items, i =>
        {
            Assert.NotNull(i["id"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)i["name"]));
            Assert.Contains((string?)i["kind"], new[] { "checklist", "inspection" });
            Assert.Contains((string?)i["status"], new[] { "active", "withdrawn" });
        });
        var inspections = await x.Admin.GetAsync($"{Templates}?kind=inspection&pageSize=100");
        var only = JsonNode.Parse(await BodyAsync(inspections));
        Assert.All((only is JsonArray a2 ? a2 : only!["items"]!.AsArray()).Select(n => (string?)n!["kind"]), k => Assert.Equal("inspection", k));
    }
}
