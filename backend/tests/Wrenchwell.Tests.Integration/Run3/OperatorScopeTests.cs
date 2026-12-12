using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R1bQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1b, PEN-31 Operator role scope (R1b contract section 7; WorkOrders spec 8; Addendum D12). In R1b: AC2 (the Operator
/// cannot execute and never receives a cost or rate field) and AC4 (the "Operator and Driver" role cannot be granted administer
/// or export: code role_scope_operator). AC1, AC3, AC5 need requests (R2) and comments (R5).
/// Contract 7 asks to state the read answer: the Operator holds no work_orders.view, so GET of an order (and the list, the history
/// and the settings lists) answers 403 from the route's permission marker - not 404; 404 stays reserved for "exists but outside
/// your sites/organization" for callers who hold the permission.
/// The time-log endpoint does not exist yet (R5); its case is written then.
/// Assumption encoded: the refusal of AC4 is 422 (validation) or 409 (conflict) or 403 - the code role_scope_operator is binding,
/// the status is not stated by the contract.
/// </summary>
public sealed class OperatorScopeTests(TestDatabase fx)
{
    private const decimal Cost = 4321.75m;

    private async Task<(Ctx X, (Guid Id, ApiClient Client, string Name) Opr)> OperatorAsync(string key)
    {
        var x = await SetupAsync(fx, key);
        var opr = await fx.WoUserAsync(x.O, BaselineRoles.OperatorDriver, "oprscope", x.O.Org.SiteId);
        return (x, opr);
    }

    [Theory] // PEN-31-AC2: the Operator calling start, complete, hold or cancel gets 403, the status and the history do not change, and no cost field is in the answer
    [InlineData("approved", "start")]
    [InlineData("in_progress", "hold")]
    [InlineData("approved", "cancel")]
    public async Task PEN31_AC2_GivenOperator_WhenTakingExecutionSteps_Then403NoStateChangeNoCost(string from, string transition)
    {
        var (x, opr) = await OperatorAsync("r3b-opr-ac2");
        var (id, view) = await OrderInAsync(fx, x, from, NewWo(x, type: x.TypeRoutinePm, estimatedCost: Cost));
        var events = await fx.StatusEventsAsync(x.Org, id);
        var audits = await fx.WoAuditTotalAsync(x.Org, id);
        Guid? reason = transition switch
        {
            "hold" => await R4Assets.ListValueAsync(fx, x.Org, ListHold, "parts"),
            "cancel" => await R4Assets.ListValueAsync(fx, x.Org, ListCancel, "duplicate"),
            _ => null,
        };

        var res = await MoveAsync(opr.Client, id, Transition(transition, Rv(view), reasonId: reason));

        var body = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"operator {transition}: expected 403, got {(int)res.StatusCode}: {body}");
        NoCostIn(body, $"operator {transition}");
        Assert.Equal(from, await fx.DbStatusAsync(x.Org, id));
        Assert.Equal(events, await fx.StatusEventsAsync(x.Org, id));
        Assert.Equal(audits, await fx.WoAuditTotalAsync(x.Org, id));
    }

    [Fact] // PEN-31-AC2 complete (R6a F103, disclosed edit; was the theory row in_progress/complete): the transition route answers 409 use_closeout and the Operator's POST /closeout answers 403; status, history and audit unchanged; no cost field in either answer
    public async Task PEN31_AC2_GivenOperator_WhenCompleting_ThenUseCloseoutAnd403OnCloseoutNoStateChangeNoCost()
    {
        var (x, opr) = await OperatorAsync("r3b-opr-ac2");
        var (id, view) = await OrderInAsync(fx, x, "in_progress", NewWo(x, type: x.TypeRoutinePm, estimatedCost: Cost));
        var events = await fx.StatusEventsAsync(x.Org, id);
        var audits = await fx.WoAuditTotalAsync(x.Org, id);

        var old = await MoveAsync(opr.Client, id, Transition("complete", Rv(view)));
        var oldBody = await TextAsync(old);
        Assert.True(old.StatusCode == HttpStatusCode.Conflict && oldBody.Contains(R6aQa.UseCloseoutCode, StringComparison.Ordinal), $"operator complete via /transitions: expected 409 use_closeout, got {(int)old.StatusCode}: {oldBody}");
        NoCostIn(oldBody, "operator complete (transition)");
        var res = await R6aQa.CompleteAsync(opr.Client, id, R6aQa.Closeout("nothing_found", whatWasDone: null));
        var body = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"operator complete via /closeout: expected 403, got {(int)res.StatusCode}: {body}");
        NoCostIn(body, "operator complete (closeout)");
        Assert.Equal("in_progress", await fx.DbStatusAsync(x.Org, id));
        Assert.Equal(events, await fx.StatusEventsAsync(x.Org, id));
        Assert.Equal(audits, await fx.WoAuditTotalAsync(x.Org, id));
    }

    [Fact] // PEN-31-AC2: PATCH estimatedCost (a cost field) by the Operator -> 403; the stored cost is unchanged; nothing audited
    public async Task PEN31_AC2_GivenOperator_WhenPatchingEstimatedCost_Then403AndCostUnchanged()
    {
        var (x, opr) = await OperatorAsync("r3b-opr-cost");
        var view = await CreateOkAsync(x.Admin, NewWo(x, estimatedCost: Cost));
        var id = Id(view);

        var res = await PatchAsync(opr.Client, id, new { rowVersion = Rv(view), estimatedCost = 1m });

        var body = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"operator PATCH cost: {(int)res.StatusCode} {body}");
        NoCostIn(body, "operator PATCH");
        Assert.Equal(Cost, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<decimal>(c, "SELECT estimated_cost FROM app.work_order WHERE id = @w", ("w", id))));
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "workorders.workorder.field_changed", id));
    }

    [Fact] // PEN-31-AC2: the Operator reading the order, the list, the history or the settings lists gets 403 (no work_orders.view; stated) and no cost or rate field in any body
    public async Task PEN31_AC2_GivenOperator_WhenReadingWorkOrders_Then403AndNoCostInAnyBody()
    {
        var (x, opr) = await OperatorAsync("r3b-opr-read");
        var view = await CreateOkAsync(x.Admin, NewWo(x, title: "Operator cannot read this", estimatedCost: Cost));
        var id = Id(view);

        foreach (var path in new[] { $"{Base}/{id}", Base, $"{Base}?q={(string)view["number"]!}", $"{Base}/{id}/history", Priorities, $"{Base}/settings/types" })
        {
            var res = await opr.Client.GetAsync(path);
            var body = await TextAsync(res);
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"operator GET {path}: expected 403, got {(int)res.StatusCode}: {body}");
            NoCostIn(body, $"GET {path}");
            Assert.DoesNotContain(Cost.ToString(System.Globalization.CultureInfo.InvariantCulture), body, StringComparison.Ordinal);
            Assert.DoesNotContain("Operator cannot read this", body, StringComparison.Ordinal);
        }
    }

    [Fact] // PEN-31-AC2: the Operator changing the priority or type settings (a target is a rate of response) gets 403 and nothing changes
    public async Task PEN31_AC2_GivenOperator_WhenEditingSettings_Then403AndNothingChanges()
    {
        var (x, opr) = await OperatorAsync("r3b-opr-set");
        var before = await PriorityAsync(x.Admin, x.PrioEmergency);

        var prio = await PutPriorityAsync(opr.Client, x.PrioEmergency, await PriorityBodyAsync(x.Admin, x.PrioEmergency, ("responseTargetMinutes", 1)));
        await RefusedAsync(prio, HttpStatusCode.Forbidden, null, "operator edits a priority");
        var type = await opr.Client.PutAsync($"{Base}/settings/types/{x.TypeCorrective}", new { label = "Operator type", closeoutLevel = "routine", verificationRequired = false, approvalRequired = false, plannedDefault = false, regulated = false, active = true, rowVersion = 1 });
        await RefusedAsync(type, HttpStatusCode.Forbidden, null, "operator edits a type");
        var create = await CreateAsync(opr.Client, NewWo(x, estimatedCost: Cost));
        await RefusedAsync(create, HttpStatusCode.Forbidden, null, "operator creates a work order");

        var after = await PriorityAsync(x.Admin, x.PrioEmergency);
        Assert.Equal((int)before["responseTargetMinutes"]!, (int)after["responseTargetMinutes"]!);
        Assert.Equal((int)before["rowVersion"]!, (int)after["rowVersion"]!);
        Assert.DoesNotContain(await TypesAsync(x.Admin), t => (string?)t["label"] == "Operator type");
    }

    [Fact] // PEN-31-AC2 control: the cost the Operator never sees is there for a role with view_costs (so the omission is real, not a missing field)
    public async Task PEN31_AC2_Control_GivenPlanner_WhenReading_ThenCostPresent()
    {
        var (x, _) = await OperatorAsync("r3b-opr-ctl");
        var view = await CreateOkAsync(x.Admin, NewWo(x, estimatedCost: Cost));
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "oprctlpln");
        Assert.Equal(Cost, (decimal)(await ViewAsync(planner.Client, Id(view)))["estimatedCost"]!);
    }

    // ============================================================================ AC4

    private static async Task<(Guid Id, JsonObject Detail)> OperatorRoleAsync(ApiClient admin)
    {
        var roles = await OkArrayAsync(await admin.GetAsync("/api/v1/roles"), "roles");
        var id = Guid.Parse((string)roles.Single(r => (string?)r!["name"] == BaselineRoles.OperatorDriver)!["id"]!);
        return (id, await OkAsync(await admin.GetAsync($"/api/v1/roles/{id}"), "operator role"));
    }

    private static string[] Perms(JsonObject role) => [.. role["permissions"]!.AsArray().Select(p => (string)p!)];

    private static object SaveBody(JsonObject role, IEnumerable<string> permissions) => new
    {
        name = (string)role["name"]!,
        description = (string?)role["description"],
        sessionTimeoutOverrideMinutes = (int?)role["sessionTimeoutOverrideMinutes"],
        permissions = permissions.ToArray(),
        rowVersion = (int)role["rowVersion"]!,
    };

    [Theory] // PEN-31-AC4: an administrator adding administer or export (any area) to the Operator and Driver role is refused with code role_scope_operator and a stated reason; the role's grants are unchanged
    [InlineData("assets.administer")]
    [InlineData("assets.export")]
    [InlineData("work_orders.export")]
    [InlineData("work_orders.administer")]
    [InlineData("requests.administer")]
    [InlineData("records.export")]
    public async Task PEN31_AC4_GivenOperatorRole_WhenAdministerOrExportAdded_ThenRefusedWithReasonAndUnchanged(string permission)
    {
        var x = await SetupAsync(fx, "r3b-opr-ac4");
        var (id, role) = await OperatorRoleAsync(x.Admin);
        var before = Perms(role);
        Assert.DoesNotContain(permission, before);

        var res = await x.Admin.PutAsync($"/api/v1/roles/{id}", SaveBody(role, before.Append(permission)));

        var text = await TextAsync(res);
        Assert.True(res.StatusCode is (HttpStatusCode)422 or HttpStatusCode.Conflict or HttpStatusCode.Forbidden, $"{permission}: expected a refusal, got {(int)res.StatusCode}: {text}");
        var json = JsonNode.Parse(text) as JsonObject;
        Assert.Equal("role_scope_operator", (string?)json?["code"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)json?["detail"] ?? (string?)json?["title"]), "the reason is stated");
        var after = await OkAsync(await x.Admin.GetAsync($"/api/v1/roles/{id}"), "operator role after");
        Assert.Equal(before.Order(), Perms(after).Order());
        Assert.Equal((int)role["rowVersion"]!, (int)after["rowVersion"]!);
    }

    [Fact] // PEN-31-AC4 controls: the rule is the Operator role's only - a custom role may hold administer, and the Operator role may still gain a plain non-sensitive permission (then narrowed back)
    public async Task PEN31_AC4_Controls_GivenOtherRoleOrPlainPermission_WhenSaved_ThenAccepted()
    {
        var x = await SetupAsync(fx, "r3b-opr-ac4c");
        var custom = await x.Admin.PostAsync("/api/v1/roles", new { name = $"QA custom {Guid.NewGuid():N}"[..20], description = "QA", sessionTimeoutOverrideMinutes = (int?)null, permissions = new[] { "assets.view", "assets.administer" }, rowVersion = (int?)null });
        await OkAsync(custom, "custom role with administer");

        var (id, role) = await OperatorRoleAsync(x.Admin);
        var before = Perms(role);
        var catalog = (await OkArrayAsync(await x.Admin.GetAsync("/api/v1/permissions"), "catalog")).Select(p => p!.AsObject())
            .Where(p => !(bool)p["sensitive"]! && (string?)p["action"] == "view").Select(p => (string)p["key"]!).ToList();
        var plain = catalog.FirstOrDefault(k => !before.Contains(k) && !k.StartsWith("work_orders.", StringComparison.Ordinal));
        Assert.True(plain is not null, "a plain view permission the Operator role lacks exists in the catalog");

        await OkAsync(await x.Admin.PutAsync($"/api/v1/roles/{id}", SaveBody(role, before.Append(plain!))), "operator gains a plain view permission");
        var widened = await OkAsync(await x.Admin.GetAsync($"/api/v1/roles/{id}"), "after widen");
        Assert.Contains(plain!, Perms(widened));
        await OkAsync(await x.Admin.PutAsync($"/api/v1/roles/{id}", SaveBody(widened, before)), "narrowed back");
    }

    [Fact] // PEN-31-AC4 negative: no session -> 401 on the role edit; nothing changes
    public async Task PEN31_AC4_GivenNoSession_WhenEditingOperatorRole_Then401()
    {
        var x = await SetupAsync(fx, "r3b-opr-ac4n");
        var (id, role) = await OperatorRoleAsync(x.Admin);
        var anonymous = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsync($"/api/v1/roles/{id}", SaveBody(role, Perms(role).Append("assets.administer")))).StatusCode);
        Assert.DoesNotContain("assets.administer", Perms(await OkAsync(await x.Admin.GetAsync($"/api/v1/roles/{id}"), "role")));
    }
}
