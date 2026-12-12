using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1a settings surfaces (contract 4 "Settings"; spec 5): work order types and closeout levels (WOM-03), status
/// visibility and labels (WOM-04-AC4), hold/cancel/decline reason lists (WOM-05). work_orders.administer to change, view to read.
/// Tests that change an organization's settings use their own organization key. Red until the Work module exists.
/// </summary>
public sealed class WorkOrderSettingsTests(TestDatabase fx)
{
    private const string Types = Base + "/settings/types";
    private const string Statuses = Base + "/settings/statuses";
    private const string Reasons = Base + "/settings/reasons";

    // ============================================================================ types (WOM-03)

    [Fact] // spec 5: the seeded types with their default levels: routine_pm->routine, corrective->breakdown, inspection->regulated_inspection, project->routine, safety_critical->safety_critical; approval off; verification only for safety-critical and inspection
    public async Task WOM03_GivenNewOrganization_WhenReadingTypes_ThenStartingSetWithDefaultLevels()
    {
        var x = await SetupAsync(fx, "r3-set-types");
        var types = await TypesAsync(x.Admin);
        var byCode = types.ToDictionary(t => (string)t["code"]!);

        Assert.Equal(new[] { "corrective", "inspection", "project", "routine_pm", "safety_critical" }, byCode.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("routine", (string?)byCode["routine_pm"]["closeoutLevel"]);
        Assert.Equal("breakdown", (string?)byCode["corrective"]["closeoutLevel"]);
        Assert.Equal("regulated_inspection", (string?)byCode["inspection"]["closeoutLevel"]);
        Assert.Equal("routine", (string?)byCode["project"]["closeoutLevel"]);
        Assert.Equal("safety_critical", (string?)byCode["safety_critical"]["closeoutLevel"]);
        Assert.All(types, t => Assert.False((bool)t["approvalRequired"]!));
        Assert.All(types, t => Assert.True((bool)t["active"]!));
        Assert.Equal(new[] { "inspection", "safety_critical" }, types.Where(t => (bool)t["verificationRequired"]!).Select(t => (string)t["code"]!).Order(StringComparer.Ordinal));
        Assert.Equal(x.TypeCorrective, Guid.Parse((string)byCode["corrective"]["valueId"]!));
        Assert.All(types, t => Assert.NotNull(t["inUse"]));
    }

    [Fact] // WOM-03-AC1: an administrator adds a type mapped to a closeout level: 201, the level is stored, the type is offered on create (an order of it snapshots the level), one workorders.type.created event
    public async Task WOM03_AC1_GivenAdministrator_WhenAddingTypeWithLevel_Then201OfferedOnCreateAndAudited()
    {
        var x = await SetupAsync(fx, "r3-set-add");
        var label = "Pressure equipment " + Guid.NewGuid().ToString("N")[..4];

        var res = await x.Admin.PostAsync(Types, new { label, closeoutLevel = "breakdown", verificationRequired = false, approvalRequired = false, plannedDefault = false, regulated = false });
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"add type: {(int)res.StatusCode} {text}");
        var created = (JsonNode.Parse(text) as JsonObject)!;
        var valueId = Guid.Parse((string)created["valueId"]!);
        Assert.Equal("breakdown", (string?)created["closeoutLevel"]);

        Assert.Contains(await TypesAsync(x.Admin), t => (string?)t["label"] == label && (string?)t["closeoutLevel"] == "breakdown");
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.type.created", valueId));
        var order = await CreateOkAsync(x.Admin, NewWo(x, type: valueId));
        Assert.Equal("breakdown", (string?)order["closeoutLevel"]);
        Assert.Equal(label, (string?)order["typeLabel"]);
    }

    [Theory] // WOM-03 / contract: closeout levels are the four fixed codes; anything else -> 422 closeoutLevel; an empty label -> 422 label
    [InlineData("Quick", "quick", "closeoutLevel")]
    [InlineData("Signed level", "standard", "closeoutLevel")]
    [InlineData("", "routine", "label")]
    public async Task WOM03_GivenInvalidTypeInput_WhenAdding_Then422FieldError(string label, string level, string field)
    {
        var x = await SetupAsync(fx, "r3-set-bad");
        await FieldErrorAsync(await x.Admin.PostAsync(Types, new { label, closeoutLevel = level, verificationRequired = false, approvalRequired = false, plannedDefault = false, regulated = false }),
            field, $"{label}/{level}");
    }

    [Fact] // WOM-03: PUT a type changes its level (workorders.type.updated); an existing order keeps its snapshot; a stale rowVersion -> 412
    public async Task WOM03_GivenTypeInUse_WhenLevelChanged_ThenUpdatedAuditedSnapshotKeptAndStale412()
    {
        var x = await SetupAsync(fx, "r3-set-put");
        var old = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeInspection));
        var before = (await TypesAsync(x.Admin)).Single(t => Guid.Parse((string)t["valueId"]!) == x.TypeInspection);
        Assert.True((bool)before["inUse"]!);

        await SetTypeAsync(x.Admin, x.TypeInspection, closeoutLevel: "breakdown");

        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.type.updated", x.TypeInspection));
        Assert.Equal("regulated_inspection", (string?)(await ViewAsync(x.Admin, Id(old)))["closeoutLevel"]);
        var stale = await x.Admin.PutAsync($"{Types}/{x.TypeInspection}", new
        {
            label = (string?)before["label"], closeoutLevel = "routine", verificationRequired = true, approvalRequired = false, plannedDefault = false, regulated = true, active = true,
            rowVersion = (int)before["rowVersion"]!,
        });
        await RefusedAsync(stale, HttpStatusCode.PreconditionFailed, null, "stale type");
    }

    [Fact] // WOM-03-AC4: a retired (inactive) type: an old order still shows it; new orders cannot choose it (422 typeId); organization B sees only its own types and gets 404 on A's type id
    public async Task WOM03_AC4_GivenRetiredType_WhenOpeningOldOrderAndCreatingNew_ThenHistoryKeptNewRefusedAndOrgB404()
    {
        var x = await SetupAsync(fx, "r3-set-retire");
        var b = await SetupAsync(fx, "r3-set-retire-b");
        var old = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeProject));
        var label = (string?)old["typeLabel"];

        await SetTypeAsync(x.Admin, x.TypeProject, active: false);

        Assert.Equal(label, (string?)(await ViewAsync(x.Admin, Id(old)))["typeLabel"]);
        Assert.Equal(x.TypeProject, Guid.Parse((string)(await ViewAsync(x.Admin, Id(old)))["typeId"]!));
        await FieldErrorAsync(await CreateAsync(x.Admin, NewWo(x, type: x.TypeProject)), "typeId", "retired type");

        var bTypes = await TypesAsync(b.Admin);
        Assert.DoesNotContain(bTypes, t => Guid.Parse((string)t["valueId"]!) == x.TypeProject);
        await RefusedAsync(await b.Admin.PutAsync($"{Types}/{x.TypeProject}", new { label = "Hijack", closeoutLevel = "routine", verificationRequired = false, approvalRequired = false, plannedDefault = false, regulated = false, active = true, rowVersion = 1 }),
            HttpStatusCode.NotFound, null, "org B PUT A's type");
    }

    [Fact] // permissions: a Planner (work_orders.view, no administer) reads types, statuses and reasons but gets 403 on every change; an Auditor too; nothing is audited
    public async Task WOM03_GivenPlannerOrAuditor_WhenChangingSettings_Then403AndReadsAllowed()
    {
        var x = await SetupAsync(fx, "r3-set-perm");
        foreach (var role in new[] { BaselineRoles.Planner, BaselineRoles.Auditor })
        {
            var u = await fx.WoUserAsync(x.O, role, "setperm");
            Assert.NotEmpty(await TypesAsync(u.Client));
            Assert.NotEmpty(await StatusesAsync(u.Client));
            Assert.NotEmpty(await ReasonsAsync(u.Client, "hold"));
            await RefusedAsync(await u.Client.PostAsync(Types, new { label = "Not allowed", closeoutLevel = "routine", verificationRequired = false, approvalRequired = false, plannedDefault = false, regulated = false }),
                HttpStatusCode.Forbidden, null, $"{role} add type");
            await RefusedAsync(await u.Client.PutAsync($"{Statuses}/planned", new { hidden = true, rowVersion = 1 }), HttpStatusCode.Forbidden, null, $"{role} hide status");
            await RefusedAsync(await u.Client.PostAsync(Reasons, new { kind = "hold", label = "Not allowed" }), HttpStatusCode.Forbidden, null, $"{role} add reason");
            var parts = await R4Assets.ListValueAsync(fx, x.Org, ListHold, "parts");
            await RefusedAsync(await u.Client.PostAsync($"{Reasons}/{parts}/retire", null), HttpStatusCode.Forbidden, null, $"{role} retire reason");
        }

        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action IN ('workorders.type.created','workorders.status.hidden','workorders.reason.retired')"));
        var requester = await fx.WoUserAsync(x.O, BaselineRoles.Requester, "setreq");
        await RefusedAsync(await requester.Client.GetAsync(Types), HttpStatusCode.Forbidden, null, "requester reads types");
    }

    // ============================================================================ statuses (WOM-04-AC4)

    [Fact] // spec 5 Statuses: all 11 listed with label, hidden false; draft, in_progress, closed, cancelled always needed (neededBy set)
    public async Task WOM04_GivenNewOrganization_WhenReadingStatuses_ThenElevenVisibleWithAlwaysNeededMarked()
    {
        var x = await SetupAsync(fx, "r3-set-st");
        var statuses = await StatusesAsync(x.Admin);
        Assert.Equal(new[] { "approved", "cancelled", "closed", "completed", "declined", "draft", "in_progress", "on_hold", "pending_approval", "planned", "scheduled" },
            statuses.Select(s => (string)s["status"]!).Order(StringComparer.Ordinal));
        Assert.All(statuses, s => Assert.False((bool)s["hidden"]!));
        Assert.All(statuses, s => Assert.False(string.IsNullOrWhiteSpace((string?)s["label"])));
        foreach (var always in new[] { "draft", "in_progress", "closed", "cancelled" })
        {
            Assert.False(string.IsNullOrWhiteSpace((string?)statuses.Single(s => (string?)s["status"] == always)["neededBy"]), $"{always} neededBy");
        }

        Assert.Equal("Cancelled", (string?)statuses.Single(s => (string?)s["status"] == "cancelled")["label"]); // never "canceled"
        Assert.Equal("Declined", (string?)statuses.Single(s => (string?)s["status"] == "declined")["label"]); // never "Rejected"
    }

    [Fact] // WOM-04-AC4: approvals on (a type requires approval): hiding Pending approval is blocked with 409 status_needed and the reason; hiding an unused status (Planned) succeeds with workorders.status.hidden; showing it again writes workorders.status.shown
    public async Task WOM04_AC4_GivenApprovalsOn_WhenHidingPendingApproval_Then409StatusNeeded_AndHidingUnusedStatusSucceeds()
    {
        var x = await SetupAsync(fx, "r3-set-hide");
        await SetTypeAsync(x.Admin, x.TypeProject, approvalRequired: true);
        var pending = (await StatusesAsync(x.Admin)).Single(s => (string?)s["status"] == "pending_approval");
        Assert.False(string.IsNullOrWhiteSpace((string?)pending["neededBy"]));

        var blocked = await RefusedAsync(await x.Admin.PutAsync($"{Statuses}/pending_approval", new { hidden = true, rowVersion = (int)pending["rowVersion"]! }),
            HttpStatusCode.Conflict, "status_needed", "hide pending approval");
        Assert.False(string.IsNullOrWhiteSpace((string?)blocked!["reason"]));
        Assert.False((bool)(await StatusesAsync(x.Admin)).Single(s => (string?)s["status"] == "pending_approval")["hidden"]!);

        var planned = (await StatusesAsync(x.Admin)).Single(s => (string?)s["status"] == "planned");
        var hidden = await OkAsync(await x.Admin.PutAsync($"{Statuses}/planned", new { hidden = true, rowVersion = (int)planned["rowVersion"]! }), "hide planned");
        Assert.True((bool)hidden["hidden"]!);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.status.hidden' AND (coalesce(new_value::text,'') || coalesce(old_value::text,'')) LIKE '%planned%'"));

        var shown = await OkAsync(await x.Admin.PutAsync($"{Statuses}/planned", new { hidden = false, rowVersion = (int)hidden["rowVersion"]! }), "show planned");
        Assert.False((bool)shown["hidden"]!);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.status.shown'"));
    }

    [Theory] // spec 5: needed statuses: draft/in_progress/closed/cancelled always; on_hold while a hold reason is active; completed while a type requires verification (seeded: inspection, safety-critical)
    [InlineData("draft")]
    [InlineData("in_progress")]
    [InlineData("closed")]
    [InlineData("cancelled")]
    [InlineData("on_hold")]
    [InlineData("completed")]
    public async Task WOM04_AC4_GivenNeededStatus_WhenHiding_Then409StatusNeeded(string status)
    {
        var x = await SetupAsync(fx, "r3-set-need");
        var s = (await StatusesAsync(x.Admin)).Single(v => (string?)v["status"] == status);
        var res = await x.Admin.PutAsync($"{Statuses}/{status}", new { hidden = true, rowVersion = (int)s["rowVersion"]! });
        var problem = await RefusedAsync(res, HttpStatusCode.Conflict, "status_needed", status);
        Assert.False(string.IsNullOrWhiteSpace((string?)problem!["reason"]));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.status.hidden'"));
    }

    [Fact] // spec 5: relabelling a status writes workorders.status.relabelled and the new label is served; an empty label -> 422; a stale rowVersion -> 412
    public async Task WOM04_GivenStatus_WhenRelabelled_ThenAuditedAndServed()
    {
        var x = await SetupAsync(fx, "r3-set-label");
        var s = (await StatusesAsync(x.Admin)).Single(v => (string?)v["status"] == "planned");

        var relabelled = await OkAsync(await x.Admin.PutAsync($"{Statuses}/planned", new { label = "Ready to schedule", rowVersion = (int)s["rowVersion"]! }), "relabel");
        Assert.Equal("Ready to schedule", (string?)relabelled["label"]);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.status.relabelled'"));

        await FieldErrorAsync(await x.Admin.PutAsync($"{Statuses}/planned", new { label = " ", rowVersion = (int)relabelled["rowVersion"]! }), "label", "blank label");
        await RefusedAsync(await x.Admin.PutAsync($"{Statuses}/planned", new { label = "Stale", rowVersion = (int)s["rowVersion"]! }), HttpStatusCode.PreconditionFailed, null, "stale status");
        await RefusedAsync(await x.Admin.PutAsync($"{Statuses}/teleported", new { hidden = true, rowVersion = 1 }), HttpStatusCode.NotFound, null, "unknown status");
    }

    [Fact] // contract: a hold whose prior status is hidden later still returns to it on release (hiding never deletes)
    public async Task WOM04_AC3_GivenPriorStatusHiddenDuringHold_WhenReleased_ThenStillReturnsToIt()
    {
        var x = await SetupAsync(fx, "r3-set-hidden-prior");
        var view = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeRoutinePm));
        var id = Id(view);
        await StepAsync(x.Admin, id, "approve");
        await StepAsync(x.Admin, id, "schedule");
        await StepAsync(x.Admin, id, "hold", reasonId: await R4Assets.ListValueAsync(fx, x.Org, ListHold, "parts"));
        var scheduled = (await StatusesAsync(x.Admin)).Single(v => (string?)v["status"] == "scheduled");
        await OkAsync(await x.Admin.PutAsync($"{Statuses}/scheduled", new { hidden = true, rowVersion = (int)scheduled["rowVersion"]! }), "hide scheduled");

        Assert.Equal("scheduled", (string?)(await StepAsync(x.Admin, id, "release"))["status"]);
    }

    // ============================================================================ reasons (WOM-05)

    [Theory] // spec 5: seeded hold, cancel and decline lists; each holds a system-defined "other"; an unknown kind -> 422
    [InlineData("hold", "parts")]
    [InlineData("cancel", "duplicate")]
    [InlineData("decline", "over_budget")]
    public async Task WOM05_GivenNewOrganization_WhenReadingReasons_ThenSeededListsWithSystemOther(string kind, string sample)
    {
        var x = await SetupAsync(fx, "r3-set-rs");
        var list = await ReasonsAsync(x.Admin, kind);
        Assert.Contains(list, r => (string?)r["code"] == sample && (bool)r["active"]!);
        Assert.Contains(list, r => (string?)r["code"] == "other" && (bool)r["systemDefined"]!);
        await RefusedAsync(await x.Admin.GetAsync($"{Reasons}?kind=teleport"), (HttpStatusCode)422, null, "unknown kind");
    }

    [Fact] // WOM-05: an administrator adds a hold reason (201) and it is offered for holds; an empty label -> 422
    public async Task WOM05_GivenAdministrator_WhenAddingReason_Then201AndUsableForHold()
    {
        var x = await SetupAsync(fx, "r3-set-radd");
        var label = "Waiting for crane " + Guid.NewGuid().ToString("N")[..4];
        var res = await x.Admin.PostAsync(Reasons, new { kind = "hold", label });
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"add reason: {(int)res.StatusCode} {text}");
        var valueId = Guid.Parse((string)JsonNode.Parse(text)!["valueId"]!);

        Assert.Contains(await ReasonsAsync(x.Admin, "hold"), r => (string?)r["label"] == label && (bool)r["active"]!);
        var (id, _) = await OrderInAsync(fx, x, "in_progress");
        Assert.Equal("on_hold", (string?)(await StepAsync(x.Admin, id, "hold", reasonId: valueId))["status"]);
        await FieldErrorAsync(await x.Admin.PostAsync(Reasons, new { kind = "hold", label = "" }), "label", "empty label");
    }

    [Fact] // WOM-05-AC3: retiring "waiting for parts": the old order's history still shows the reason; a new hold with it is refused (422); workorders.reason.retired is audited; the list shows it inactive
    public async Task WOM05_AC3_GivenReasonUsedThenRetired_WhenReadingHistoryAndHoldingAgain_ThenHistoryKeptAndNewHoldRefused()
    {
        var x = await SetupAsync(fx, "r3-set-rret");
        var parts = await R4Assets.ListValueAsync(fx, x.Org, ListHold, "parts");
        var (oldId, _) = await OrderInAsync(fx, x, "in_progress");
        await StepAsync(x.Admin, oldId, "hold", reasonId: parts);
        var labelBefore = (string?)(await OkArrayAsync(await x.Admin.GetAsync($"{Base}/{oldId}/history"), "history"))[0]!["reasonLabel"];

        await OkAsync(await x.Admin.PostAsync($"{Reasons}/{parts}/retire", null), "retire");

        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.reason.retired", parts));
        Assert.False((bool)(await ReasonsAsync(x.Admin, "hold")).Single(r => Guid.Parse((string)r["valueId"]!) == parts)["active"]!);
        Assert.Equal(labelBefore, (string?)(await OkArrayAsync(await x.Admin.GetAsync($"{Base}/{oldId}/history"), "history"))[0]!["reasonLabel"]);
        var (newId, newView) = await OrderInAsync(fx, x, "in_progress");
        await RefusedAsync(await MoveAsync(x.Admin, newId, Transition("hold", Rv(newView), reasonId: parts)), (HttpStatusCode)422, null, "hold with retired reason");
        Assert.Equal("in_progress", await fx.DbStatusAsync(x.Org, newId));
    }

    [Fact] // spec 5 / contract: the system "other" cannot be retired: 409 reason_system
    public async Task WOM05_GivenSystemOther_WhenRetiring_Then409ReasonSystem()
    {
        var x = await SetupAsync(fx, "r3-set-rother");
        var other = await R4Assets.ListValueAsync(fx, x.Org, ListHold, "other");
        await RefusedAsync(await x.Admin.PostAsync($"{Reasons}/{other}/retire", null), HttpStatusCode.Conflict, "reason_system", "retire other");
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "workorders.reason.retired", other));
    }

    [Fact] // WOM-05-AC4: organization B retiring or reading an A reason id gets 404; B's list never shows A's values
    public async Task WOM05_AC4_GivenOrgBUser_WhenRetiringAReason_Then404()
    {
        var x = await SetupAsync(fx, "r3-set-riso");
        var b = await SetupAsync(fx, "r3-set-riso-b");
        var parts = await R4Assets.ListValueAsync(fx, x.Org, ListHold, "parts");

        await RefusedAsync(await b.Admin.PostAsync($"{Reasons}/{parts}/retire", null), HttpStatusCode.NotFound, null, "org B retire");
        Assert.DoesNotContain(await ReasonsAsync(b.Admin, "hold"), r => Guid.Parse((string)r["valueId"]!) == parts);
        Assert.True((bool)(await ReasonsAsync(x.Admin, "hold")).Single(r => Guid.Parse((string)r["valueId"]!) == parts)["active"]!);
    }
}
