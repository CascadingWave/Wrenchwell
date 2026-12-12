using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R7;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R7: automation rule definition, templates, versions and permission (PLT-55, PLT-56 AC3, PLT-59; Functional Spec Automation v1 sections
/// 4.1, 4.2, 6.2, 6.9, 7.1, 8, 10, 13 E15/E20/E22/E23; forks K131, K134-K137, K141). Contract and assumptions: <see cref="R7"/> Q1-Q11.
/// Every test owns its organization (Q8). Red until the round exists.
/// </summary>
public sealed class AutomationRuleTests(TestDatabase fx)
{
    private static string Norm(string key) => Regex.Replace(key, @"[^a-z0-9]", string.Empty, RegexOptions.IgnoreCase).ToLowerInvariant();

    /// <summary>422 (400 accepted) with "errors" whose keys contain one of <paramref name="fragments"/> (so "actions[3].params.userId" matches "actions" or "userId").</summary>
    private static async Task<string> RefusedAsync(HttpResponseMessage res, string what, params string[] fragments)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, $"{what}: expected 422, got {(int)res.StatusCode}: {text}");
        var errors = (JsonNode.Parse(text) as JsonObject)?["errors"] as JsonObject;
        Assert.True(errors is not null && errors.Count > 0, $"{what}: errors by field expected: {text}");
        var keys = errors!.Select(kv => Norm(kv.Key)).ToList();
        Assert.True(fragments.Any(f => keys.Any(k => k.Contains(Norm(f), StringComparison.Ordinal))), $"{what}: expected a field error on {string.Join(" or ", fragments)}: {text}");
        return text;
    }

    private async Task<(R2Pm.Ctx C, Guid SupRole, R3bQa.U Sup)> SetupAsync(string key)
    {
        var c = await CtxAsync(fx, key);
        var sup = await UserAsync(fx, c, "SUP", "r7sup", c.Site);
        return (c, await SupervisorRoleAsync(fx, c), sup);
    }

    // ============================================================================ PLT-55 templates and save disabled

    [Fact] // PLT-55-AC1 / spec 6.9 / RU1 / K141: six starter templates; "Overdue N days, notify supervisor" creates a DRAFT rule (never enabled), code R-nnnn, a readable summary, automation.rule.created audited by the person
    public async Task PLT55_AC1_GivenTemplateGallery_WhenOverdueTemplatePicked_ThenDisabledDraftWithSummaryAndAudit()
    {
        var (c, _, _) = await SetupAsync("tpl");

        var templates = await TemplatesOkAsync(c.Admin);
        Assert.Equal(6, templates.Length);
        Assert.All(templates, t => Assert.False(string.IsNullOrWhiteSpace(S(t, "code")), $"every template has a code: {t.ToJsonString()}"));
        var overdue = templates.FirstOrDefault(t => Text(t).Contains("overdue", StringComparison.OrdinalIgnoreCase));
        Assert.True(overdue is not null, "a template about overdue orders is offered (spec 6.9 (1))");

        var view = await R6a.OkAsync(await FromTemplateAsync(c.Admin, S(overdue!, "code")!, new() { ["days"] = 2 }, Unique("Overdue 2 days notify supervisor"), [c.Site]),
            "create from template");
        var id = R1b.Id(view);

        Assert.Equal("draft", S(view, "state"));
        Assert.Null(view["enabledVersion"]);
        Assert.Matches(@"^R-\d{4}$", S(view, "code"));
        Assert.False(string.IsNullOrWhiteSpace(S(view, "summary")), $"a readable summary sentence: {view.ToJsonString()}");
        var row = await RuleRowAsync(fx, c.Org, id);
        Assert.Equal("draft", S(row, "state"));
        Assert.Null(row["enabled_version"]);
        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RuleCreated, id, "user"));
        Assert.Empty(await RunRowsAsync(fx, c.Org, id));
    }

    [Fact] // spec 4.1 / RU1: a rule created from the form is Draft (saved disabled), version 1 is stored, enabled_version is null; GET versions lists version 1
    public async Task PLT55_GivenValidRule_WhenSaved_ThenDraftVersionOneAndNotEnabled()
    {
        var (c, sup, _) = await SetupAsync("save");

        var view = await CreateRuleOkAsync(c.Admin, OnCreated(c, [NotifyRole(sup)], "corrective"));
        var id = R1b.Id(view);

        Assert.Equal("draft", S(view, "state"));
        Assert.Equal(1, (int?)view["currentVersion"]);
        var versions = await VersionRowsAsync(fx, c.Org, id);
        Assert.Single(versions);
        Assert.Equal(EvCreated, S(versions[0], "trigger_event"));
        var listed = R5Ins.ItemsOf(JsonNode.Parse(await R1b.StatusAsync(await VersionsAsync(c.Admin, id), HttpStatusCode.OK, "GET versions")));
        Assert.Single(listed);
    }

    public static TheoryData<string> BadShapes => ["no_action", "four_actions", "script_action", "no_trigger", "unknown_trigger"];

    [Theory] // PLT-55-AC2 (negative) / spec 4.2 / K135: no action, a fourth action, a free-text script, no event or an event outside the registry are refused 422 by field and nothing is saved
    [MemberData(nameof(BadShapes))]
    public async Task PLT55_AC2_GivenInvalidRuleShape_WhenSaved_Then422AndNothingSaved(string shape)
    {
        var (c, sup, _) = await SetupAsync("shape");
        var name = Unique("Bad shape " + shape);
        var n = NotifyRole(sup);
        var body = shape switch
        {
            "no_action" => Rule(name, EvCreated, [], [], [c.Site]),
            "four_actions" => Rule(name, EvCreated, [], [n, NotifyRole(sup, "second"), NotifyRole(sup, "third"), NotifyRole(sup, "fourth")], [c.Site]),
            "script_action" => Rule(name, EvCreated, [], [Act("script", new() { ["code"] = "order.Close()" })], [c.Site]),
            "no_trigger" => Rule(name, null, [], [n], [c.Site]),
            "unknown_trigger" => Rule(name, "workorders.workorder.teleported", [], [n], [c.Site]),
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };

        var fragment = shape is "no_trigger" or "unknown_trigger" ? "triggerEvent" : "actions";
        var audited = await OrgAuditAsync(fx, c.Org, RuleCreated);
        await RefusedAsync(await CreateRuleAsync(c.Admin, body), shape, fragment, "trigger", "kind");

        Assert.Equal(0L, await RuleCountByNameAsync(fx, c.Org, name));
        Assert.Equal(audited, await OrgAuditAsync(fx, c.Org, RuleCreated));
    }

    public static TheoryData<string> BadConditions => ["unknown_field", "unknown_op", "unknown_value", "or_nesting"];

    [Theory] // K134 / spec 6.2: an unknown condition field, an unknown operator, a value outside the live list (priority code) and an OR/nested clause are refused 422 at save
    [MemberData(nameof(BadConditions))]
    public async Task K134_GivenInvalidCondition_WhenSaved_Then422AndNothingSaved(string kind)
    {
        var (c, sup, _) = await SetupAsync("cond");
        var name = Unique("Bad condition " + kind);
        var cond = kind switch
        {
            "unknown_field" => Cond("cost_center", "eq", "A1"),
            "unknown_op" => Cond("priority", "matches", "emergency"),
            "unknown_value" => Cond("priority", "eq", "bogus_priority_code"),
            "or_nesting" => new Dictionary<string, object?> { ["or"] = new[] { Cond("priority", "eq", "emergency"), Cond("priority", "eq", "urgent") } },
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        await RefusedAsync(await CreateRuleAsync(c.Admin, Rule(name, EvCreated, [cond], [NotifyRole(sup)], [c.Site])), kind, "conditions", "field", "op", "value");

        Assert.Equal(0L, await RuleCountByNameAsync(fx, c.Org, name));
    }

    public static TheoryData<string> DeniedActions => ["assign_person", "webhook", "set_status", "set_field_status", "set_field_due_date", "approve", "close", "sign"];

    [Theory] // PLT-56-AC3 (negative) / K135 / K138 / E20 / E21: assigning to a named person, a webhook, a status change, setting status or a due date, approve, close or sign are refused 422 at save; nothing saved
    [MemberData(nameof(DeniedActions))]
    public async Task PLT56_AC3_GivenDeniedAction_WhenSaved_Then422AndNothingSaved(string kind)
    {
        var (c, _, sup) = await SetupAsync("deny");
        var name = Unique("Denied " + kind);
        var action = kind switch
        {
            "assign_person" => Act("assign", new() { ["userId"] = sup.Id }),
            "webhook" => Act("webhook", new() { ["url"] = "https://example.test/hook" }),
            "set_status" => Act("set_status", new() { ["status"] = "closed" }),
            "set_field_status" => Act("set_field", new() { ["field"] = "status", ["value"] = "closed" }),
            "set_field_due_date" => Act("set_field", new() { ["field"] = "due_date", ["value"] = "2031-01-01" }),
            "approve" => Act("approve", new()),
            "close" => Act("close", new()),
            "sign" => Act("sign", new()),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        await RefusedAsync(await CreateRuleAsync(c.Admin, Rule(name, EvCreated, [], [action], [c.Site])), kind, "actions", "kind", "field", "userId", "params");

        Assert.Equal(0L, await RuleCountByNameAsync(fx, c.Org, name));
    }

    [Fact] // E23 / spec 4.1: a second non-retired rule with the same name (case-insensitive) is refused 422 on name
    public async Task E23_GivenExistingName_WhenSecondRuleSaved_Then422()
    {
        var (c, sup, _) = await SetupAsync("dupname");
        var name = Unique("Duplicate name");
        await CreateRuleOkAsync(c.Admin, OnCreated(c, [NotifyRole(sup)], name: name));

        await RefusedAsync(await CreateRuleAsync(c.Admin, OnCreated(c, [NotifyRole(sup)], name: name.ToUpperInvariant())), "duplicate name", "name");

        Assert.Equal(1L, await RuleCountByNameAsync(fx, c.Org, name));
    }

    // ============================================================================ PLT-55-AC3 versions (K136)

    [Fact] // PLT-55-AC3 / K136 (RS): editing an enabled rule stores version 2 (version 1 unchanged), audits automation.rule.edited with before and after; the rule stays enabled on version 1 (v1 keeps running, v2 does not) until enabled again
    public async Task PLT55_AC3_GivenEnabledRule_WhenEdited_ThenNewVersionAndOldEnabledVersionKeepsRunning()
    {
        var (c, sup, _) = await SetupAsync("version");
        var v1 = OnCreated(c, [NotifyRole(sup)], "corrective");
        var view = await EnabledAsync(c, v1);
        var id = R1b.Id(view);

        var v2 = new Dictionary<string, object?>(v1) { ["conditions"] = new[] { Cond("type", "eq", "inspection") } };
        var edited = await PutRuleOkAsync(c.Admin, id, v2);

        Assert.Equal(2, (int?)edited["currentVersion"]);
        Assert.Equal(1, (int?)edited["enabledVersion"]);
        Assert.Equal("enabled", S(edited, "state"));
        var versions = await VersionRowsAsync(fx, c.Org, id);
        Assert.Equal(2, versions.Length);
        Assert.Contains("corrective", Text(versions[0]["conditions"]), StringComparison.Ordinal);
        Assert.Contains("inspection", Text(versions[1]["conditions"]), StringComparison.Ordinal);
        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RuleEdited, id, "user"));
        var audit = await AuditTextAsync(fx, c.Org, RuleEdited, id);
        Assert.Contains("corrective", audit, StringComparison.Ordinal);
        Assert.Contains("inspection", audit, StringComparison.Ordinal);

        var corrective = await DraftAsync(c);
        var inspection = await DraftAsync(c, type: c.X.TypeInspection);
        await CyclesAsync(c.Org, 2);
        var ran = Assert.Single(await RunsOfAsync(fx, c.Org, id, Executed));
        Assert.Equal(corrective, SubjectId(ran));
        Assert.Equal(1, VersionOf(ran));
        Assert.Empty(await RunsOfAsync(fx, c.Org, id, Executed, inspection));

        var reenabled = await TransitionOkAsync(c.Admin, id, "enable");
        Assert.Equal(2, (int?)reenabled["enabledVersion"]);
        await JobAsync(c.Org);
        var second = await DraftAsync(c, type: c.X.TypeInspection);
        await CyclesAsync(c.Org, 2);
        var v2run = Assert.Single(await RunsOfAsync(fx, c.Org, id, Executed, second));
        Assert.Equal(2, VersionOf(v2run));
    }

    [Fact] // E22 / spec 2.5: a save with a stale rowVersion answers 412 and stores no version
    public async Task E22_GivenStaleRowVersion_WhenEdited_Then412AndNoNewVersion()
    {
        var (c, sup, _) = await SetupAsync("stale");
        var body = OnCreated(c, [NotifyRole(sup)]);
        var view = await CreateRuleOkAsync(c.Admin, body);
        var id = R1b.Id(view);
        await PutRuleOkAsync(c.Admin, id, new Dictionary<string, object?>(body) { ["description"] = "First edit (synthetic)" });

        var res = await PutRuleAsync(c.Admin, id, new Dictionary<string, object?>(body) { ["description"] = "Stale edit (synthetic)" }, Rv(view));

        await R1b.StatusAsync(res, HttpStatusCode.PreconditionFailed, "stale edit");
        Assert.Equal(2, (await VersionRowsAsync(fx, c.Org, id)).Length);
    }

    // ============================================================================ PLT-55-AC4 needs attention

    [Fact] // PLT-55-AC4 / E15: an enabled rule whose action names a team that is later retired shows "needs attention" and does not run (no executed run; a logged row, if any, is skipped needs_attention)
    public async Task PLT55_AC4_GivenRetiredTeamReference_WhenListLoads_ThenNeedsAttentionAndNoRun()
    {
        var (c, _, _) = await SetupAsync("attention");
        var team = await TeamAsync(c);
        var view = await EnabledAsync(c, OnCreated(c, [AssignTeam(team)]));
        var id = R1b.Id(view);

        await Rb.RetireTeamAsync(c.Admin, team);

        var after = await RuleViewAsync(c.Admin, id);
        Assert.True((bool?)after["needsAttention"] ?? false, $"the rule shows needs attention: {after.ToJsonString()}");
        var list = await ListOkAsync(c.Admin, R7.Rules);
        Assert.True((bool?)list.Single(r => S(r, "id") == id.ToString())["needsAttention"] ?? false, "the list flags the rule");

        var wo = await DraftAsync(c);
        await CyclesAsync(c.Org, 2);
        Assert.Empty(await RunsOfAsync(fx, c.Org, id, Executed));
        Assert.All(await RunsOfAsync(fx, c.Org, id, subject: wo), r => Assert.Equal("needs_attention", Reason(r)));
        Assert.Equal(0L, await TeamAssignmentsAsync(fx, c.Org, wo, team));
    }

    // ============================================================================ PLT-55-AC5 / PLT-59-AC1 / PLT-59-AC5 scope and isolation

    [Fact] // PLT-55-AC5 / PLT-59-AC1 (negative) / E7: an editor holding every automation verb at Site A only gets 404 opening, editing, enabling or testing a Site B rule and does not see it listed; nothing changes
    public async Task PLT59_AC1_GivenSiteAEditor_WhenOpeningSiteBRule_Then404AndNothingChanges()
    {
        var (c, sup, _) = await SetupAsync("sitescope");
        var siteB = await CreateRuleOkAsync(c.Admin, OnCreated(c, [NotifyRole(sup)], sites: [c.Site2]));
        var id = R1b.Id(siteB);
        var editor = await RoleUserAsync(fx, c, "siteaedit", [c.Site], AllVerbs);

        await R1b.StatusAsync(await GetRuleAsync(editor.Client, id), HttpStatusCode.NotFound, "GET Site B rule");
        await R1b.StatusAsync(await PutRuleAsync(editor.Client, id, OnCreated(c, [NotifyRole(sup)], sites: [c.Site2]), Rv(siteB)), HttpStatusCode.NotFound, "PUT Site B rule");
        await R1b.StatusAsync(await editor.Client.PostAsync($"{R7.Rules}/{id}/enable", new { rowVersion = Rv(siteB), reason = "QA" }), HttpStatusCode.NotFound, "enable Site B rule");
        await R1b.StatusAsync(await DryRunAsync(editor.Client, id, subjectId: await DraftAsync(c, site2: true)), HttpStatusCode.NotFound, "test Site B rule");
        await R1b.StatusAsync(await VersionsAsync(editor.Client, id), HttpStatusCode.NotFound, "versions of Site B rule");
        var list = await ListOkAsync(editor.Client, R7.Rules);
        Assert.DoesNotContain(list, r => S(r, "id") == id.ToString());

        Assert.Single(await VersionRowsAsync(fx, c.Org, id));
        Assert.Equal("draft", S(await RuleRowAsync(fx, c.Org, id), "state"));

        // control: the same editor opens a Site A rule and an organization-wide rule needs the all-sites grant (K132 site_ids null)
        var siteA = R1b.Id(await CreateRuleOkAsync(c.Admin, OnCreated(c, [NotifyRole(sup)], sites: [c.Site])));
        await R1b.OkAsync(await GetRuleAsync(editor.Client, siteA), "GET Site A rule");
        var orgWide = new Dictionary<string, object?>(OnCreated(c, [NotifyRole(sup)], name: Unique("Org wide"))) { ["siteIds"] = null };
        var refused = await CreateRuleAsync(editor.Client, orgWide);
        Assert.True(refused.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity or HttpStatusCode.NotFound,
            $"an organization-wide rule from a one-site editor is refused: {(int)refused.StatusCode} {await refused.Content.ReadAsStringAsync()}");
    }

    [Fact] // PLT-55-AC5 / PLT-59-AC5 / PLT-61-AC6: a Bravo Administrator requesting an Alpha rule (view, edit, enable, versions, test) gets 404; control: Alpha's own administrator reads it
    public async Task PLT59_AC5_GivenOtherOrgAdministrator_WhenRequestingRule_Then404()
    {
        var (a, sup, _) = await SetupAsync("iso-a");
        var b = await CtxAsync(fx, "iso-b");
        var view = await CreateRuleOkAsync(a.Admin, OnCreated(a, [NotifyRole(sup)]));
        var id = R1b.Id(view);

        await R1b.StatusAsync(await GetRuleAsync(b.Admin, id), HttpStatusCode.NotFound, "Bravo GET Alpha rule");
        await R1b.StatusAsync(await PutRuleAsync(b.Admin, id, OnCreated(b, [NotifyRole(sup)]), Rv(view)), HttpStatusCode.NotFound, "Bravo PUT Alpha rule");
        await R1b.StatusAsync(await b.Admin.PostAsync($"{R7.Rules}/{id}/enable", new { rowVersion = Rv(view), reason = "QA" }), HttpStatusCode.NotFound, "Bravo enable Alpha rule");
        await R1b.StatusAsync(await VersionsAsync(b.Admin, id), HttpStatusCode.NotFound, "Bravo versions of Alpha rule");
        await R1b.StatusAsync(await DryRunAsync(b.Admin, id, subjectId: await DraftAsync(b)), HttpStatusCode.NotFound, "Bravo test Alpha rule");
        Assert.DoesNotContain(await ListOkAsync(b.Admin, R7.Rules), r => S(r, "id") == id.ToString());

        await R1b.OkAsync(await GetRuleAsync(a.Admin, id), "Alpha GET own rule"); // control
        Assert.Equal("draft", S(await RuleRowAsync(fx, a.Org, id), "state"));
    }

    // ============================================================================ PLT-59 audit and verbs

    [Fact] // PLT-59-AC2 / RU4 / RU5: enable records who, when, old and new state (automation.rule.enabled, actor user, the enabler's name); disable writes automation.rule.disabled; retire writes automation.rule.retired and the state is final
    public async Task PLT59_AC2_GivenRule_WhenEnabledDisabledRetired_ThenEachAudited()
    {
        var (c, sup, _) = await SetupAsync("audit");
        var id = R1b.Id(await CreateRuleOkAsync(c.Admin, OnCreated(c, [NotifyRole(sup)])));
        var admin2 = await R2Pm.Admin2Async(fx, c);

        var enabled = await TransitionOkAsync(admin2, id, "enable");
        Assert.Equal("enabled", S(enabled, "state"));
        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RuleEnabled, id, "user"));
        var text = await AuditTextAsync(fx, c.Org, RuleEnabled, id);
        Assert.Contains("draft", text, StringComparison.Ordinal);
        Assert.Contains("enabled", text, StringComparison.Ordinal);
        Assert.Contains(R2.Admin2Name, text, StringComparison.Ordinal);

        var disabled = await TransitionOkAsync(c.Admin, id, "disable");
        Assert.Equal("disabled", S(disabled, "state"));
        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RuleDisabled, id, "user"));

        var retired = await TransitionOkAsync(c.Admin, id, "retire");
        Assert.Equal("retired", S(retired, "state"));
        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RuleRetired, id, "user"));
        var again = await TransitionAsync(c.Admin, id, "enable");
        Assert.True(again.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, $"Retired is final: {(int)again.StatusCode} {await again.Content.ReadAsStringAsync()}");
        Assert.Equal("retired", S(await RuleRowAsync(fx, c.Org, id), "state"));
    }

    [Fact] // PLT-59 decision / spec 8 / PLT-61-AC5: author and enabler are separate verbs: create+edit without enable cannot enable (403); enable without administer cannot retire or pause (403); nothing changes
    public async Task PLT59_GivenSeparateVerbs_WhenEnableOrRetireWithoutTheVerb_Then403()
    {
        var (c, sup, _) = await SetupAsync("verbs");
        var author = await RoleUserAsync(fx, c, "author", [], "automation.view", "automation.create", "automation.edit");
        var enabler = await RoleUserAsync(fx, c, "enabler", [], "automation.view", "automation.enable");
        var id = R1b.Id(await CreateRuleOkAsync(author.Client, OnCreated(c, [NotifyRole(sup)])));

        await R1b.StatusAsync(await TransitionAsync(author.Client, id, "enable"), HttpStatusCode.Forbidden, "enable without automation.enable");
        Assert.Equal("draft", S(await RuleRowAsync(fx, c.Org, id), "state"));

        await TransitionOkAsync(enabler.Client, id, "enable");
        await TransitionOkAsync(enabler.Client, id, "disable");
        await R1b.StatusAsync(await TransitionAsync(enabler.Client, id, "retire"), HttpStatusCode.Forbidden, "retire without automation.administer");
        await R1b.StatusAsync(await SetEngineAsync(enabler.Client, true), HttpStatusCode.Forbidden, "pause without automation.administer");
        Assert.Equal("disabled", S(await RuleRowAsync(fx, c.Org, id), "state"));
        Assert.Equal(0L, await OrgAuditAsync(fx, c.Org, EnginePaused));
    }

    [Fact] // PLT-59-AC3 / K137 (RS) / E14: a rule created and enabled by a user who is then deactivated keeps running as the system actor; the owner shows "former user"
    public async Task PLT59_AC3_GivenAuthorDeactivated_WhenNextEventArrives_ThenRuleStillRunsAndOwnerIsFormerUser()
    {
        var (c, sup, _) = await SetupAsync("author");
        var author = await RoleUserAsync(fx, c, "leaver", [], [.. AllVerbs, "work_orders.view"]);
        var view = await EnabledAsync(c, OnCreated(c, [NotifyRole(sup)]), author.Client);
        var id = R1b.Id(view);

        await R3Pm.DeactivateAsync(c.Admin, author.Id);
        var wo = await DraftAsync(c);
        await CyclesAsync(c.Org, 2);

        Assert.Single(await RunsOfAsync(fx, c.Org, id, Executed, wo));
        var owner = await RuleViewAsync(c.Admin, id);
        Assert.Contains("former user", owner.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(author.Name, owner.ToJsonString(), StringComparison.Ordinal);
    }

    public static TheoryData<string, int, int> RoleMatrix => new()
    {
        // role, expected on reads, expected on writes (spec 8: Administrator all, Auditor view; Planner/Supervisor 403; Technician 404 on every route, K141)
        { "PLN", 403, 403 },
        { "SUP", 403, 403 },
        { "TEC", 404, 404 },
        { "AUD", 200, 403 },
    };

    [Theory] // spec 8 / K131 / K141 (RS roles): the baseline matrix on every route group: rules list and view, templates, catalog, versions, runs, engine state (reads); create, enable, test, pause (writes)
    [MemberData(nameof(RoleMatrix))]
    public async Task Spec8_GivenBaselineRole_WhenCallingAutomationRoutes_ThenMatrix(string role, int read, int write)
    {
        var (c, sup, _) = await SetupAsync("matrix-" + role.ToLowerInvariant());
        var view = await CreateRuleOkAsync(c.Admin, OnCreated(c, [NotifyRole(sup)]));
        var id = R1b.Id(view);
        var u = await UserAsync(fx, c, role, "r7" + role.ToLowerInvariant());
        var wo = await DraftAsync(c);

        foreach (var path in new[] { R7.Rules, $"{R7.Rules}/{id}", $"{R7.Rules}/{id}/versions", Templates, Catalog, Runs, Engine })
            await R1b.StatusAsync(await u.Client.GetAsync(path), (HttpStatusCode)read, $"{role} GET {path}");

        await R1b.StatusAsync(await CreateRuleAsync(u.Client, OnCreated(c, [NotifyRole(sup)])), (HttpStatusCode)write, $"{role} create rule");
        await R1b.StatusAsync(await u.Client.PostAsync($"{R7.Rules}/{id}/enable", new { rowVersion = Rv(view), reason = "QA" }), (HttpStatusCode)write, $"{role} enable");
        await R1b.StatusAsync(await DryRunAsync(u.Client, id, subjectId: wo), (HttpStatusCode)write, $"{role} test");
        await R1b.StatusAsync(await SetEngineAsync(u.Client, true), (HttpStatusCode)write, $"{role} pause");

        Assert.Equal("draft", S(await RuleRowAsync(fx, c.Org, id), "state"));
        Assert.Equal(0L, await OrgAuditAsync(fx, c.Org, EnginePaused));
        Assert.Empty(await RunRowsAsync(fx, c.Org, id));
    }

    [Fact] // spec 8: the Administrator holds every automation verb (all five routes groups answer 2xx); an anonymous call answers 401
    public async Task Spec8_GivenAdministratorAndAnonymous_WhenCalling_ThenAllowedAnd401()
    {
        var (c, _, _) = await SetupAsync("adm");
        foreach (var path in new[] { R7.Rules, Templates, Catalog, Runs, Engine })
            await R1b.StatusAsync(await c.Admin.GetAsync(path), HttpStatusCode.OK, $"Administrator GET {path}");

        var anon = new ApiClient(fx.Api);
        foreach (var path in new[] { R7.Rules, Runs, Engine })
            await R1b.StatusAsync(await anon.GetAsync(path), HttpStatusCode.Unauthorized, $"anonymous GET {path}");
    }

    // ============================================================================ PLT-56 catalog

    [Fact] // PLT-56 / K133-K135 / K141: GET catalog drives the form: the registry events (work order created, synthetic overdue), the K134 operators, exactly the four actions (no webhook, no status change) and the settable fields from rule data (priority)
    public async Task PLT56_GivenCatalog_WhenRead_ThenFixedEventsOperatorsActionsAndSettableFields()
    {
        var (c, _, _) = await SetupAsync("catalog");

        var catalog = await R1b.OkAsync(await CatalogAsync(c.Admin), "GET catalog");
        var text = catalog.ToJsonString();

        Assert.Contains(EvCreated, text, StringComparison.Ordinal);
        Assert.Contains(EvOverdue, text, StringComparison.Ordinal);
        foreach (var op in new[] { "eq", "ne", "in", "not_in", "gt", "gte", "lt", "lte", "is_null", "is_not_null" }) Assert.Contains($"\"{op}\"", text, StringComparison.Ordinal);
        foreach (var kind in new[] { "notify", "assign", "set_field", "create_work_order" }) Assert.Contains($"\"{kind}\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("webhook", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("set_status", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"priority\"", text, StringComparison.Ordinal);
        foreach (var field in new[] { "overdue_days", "estimated_cost", "safety" }) Assert.Contains(field, text, StringComparison.Ordinal);
    }
}
