using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R8;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R8, WOM-61 project entity (AC1-AC5) plus the spec 6.1 state table, spec 5.1 validation and spec 13 membership edge cases, against the
/// R8 contract J1-J9 in <see cref="R8"/> (R8Support.cs). Binding forks K147 (cross-project parent is refused 422, overruling spec E8's warning)
/// and K149 (close needs projects.administer). Synthetic data only.
/// </summary>
public sealed class ProjectTests(TestDatabase fx)
{
    private static string Ids(IEnumerable<Guid> ids) => string.Join(", ", ids);

    // ============================================================================ WOM-61-AC1 link orders

    [Fact] // WOM-61-AC1 / spec 6.1 MB1: a Planner (projects.edit) links five orders to an Active project; the project lists five members, the name shows on each order and one projects.membership.added row per link is written against the project
    public async Task WOM61_AC1_GivenActiveProject_WhenPlannerLinksFiveOrders_ThenFiveMembersNameOnEachAndFiveAuditRows()
    {
        var c = await CtxAsync(fx, "ac1-link");
        var pln = await UserAsync(fx, c, "PLN", "r8link");
        var name = Unique("Boiler shutdown");
        var p = await ProjectAsync(c, name: name, as_: pln.Client);
        var orders = new List<Guid>();
        for (var i = 0; i < 5; i++) orders.Add(await ApprovedAsync(c));

        await LinkOkAsync(pln.Client, p, [.. orders]);

        Assert.Equal(5L, await MembersAsync(fx, c.Org, p));
        Assert.Equal(5L, await AuditAsync(fx, c.Org, MemberAdded, p));
        var view = (await ViewAsync(pln.Client, p)).ToJsonString();
        foreach (var wo in orders)
        {
            Assert.Equal(p, await ProjectOfAsync(fx, c.Org, wo));
            Assert.Contains(name, (await WoQa.ViewAsync(pln.Client, wo)).ToJsonString(), StringComparison.Ordinal);
            Assert.True(view.Contains(wo.ToString(), StringComparison.OrdinalIgnoreCase) || view.Contains(await NumberAsync(c.Admin, wo), StringComparison.Ordinal),
                $"J9: the project view lists member {wo}");
        }
    }

    [Fact] // spec 6.1 MB2 / WOM-62-AC4 data: unlinking an order clears project_id and writes projects.membership.removed against the project; the order keeps every other value
    public async Task WOM61_GivenMember_WhenUnlinked_ThenProjectIdClearedAndRemovedAudited()
    {
        var c = await CtxAsync(fx, "unlink");
        var p = await ProjectAsync(c);
        var wo = await ApprovedAsync(c);
        await LinkOkAsync(c.Admin, p, wo);
        var status = await WoQa.DbStatusAsync(fx, c.Org, wo);
        var trail = await OrderTrailAsync(fx, c.Org, wo);

        var res = await UnlinkAsync(c.Admin, p, "Linked by mistake (synthetic)", wo);

        Assert.True(res.IsSuccessStatusCode, $"unlink: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Null(await ProjectOfAsync(fx, c.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, MemberRemoved, p));
        Assert.Equal(0L, await MembersAsync(fx, c.Org, p));
        Assert.Equal(status, await WoQa.DbStatusAsync(fx, c.Org, wo));
        Assert.Equal(trail, await OrderTrailAsync(fx, c.Org, wo)); // spec 6.1: no change to workorders.* events
    }

    // ============================================================================ WOM-61-AC2 cross-project parent (K147)

    [Fact] // WOM-61-AC2 / K147 (binding; overrules spec E8 "warning, not a block"): a child whose parent belongs to another project is refused 422 with a code and nothing changes; control: the same child links to its parent's project
    public async Task WOM61_AC2_GivenParentInOtherProject_WhenChildLinked_Then422AndNothingChanges_AndParentProjectAccepts()
    {
        var c = await CtxAsync(fx, "ac2-parent");
        var p1 = await ProjectAsync(c, name: Unique("Shutdown A"));
        var p2 = await ProjectAsync(c, name: Unique("Shutdown B"));
        var parent = await ApprovedAsync(c);
        var child = await ApprovedAsync(c);
        await LinkOkAsync(c.Admin, p1, parent);
        await ParentAsync(fx, child, parent);
        var before = await OrderTextAsync(fx, c.Org, child);

        await RefusedAsync(await LinkAsync(c.Admin, p2, child), "child of a parent in another project", (HttpStatusCode)422);

        Assert.Null(await ProjectOfAsync(fx, c.Org, child));
        Assert.Equal(before, await OrderTextAsync(fx, c.Org, child));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, MemberAdded, p2));

        await LinkOkAsync(c.Admin, p1, child); // negative control
        Assert.Equal(p1, await ProjectOfAsync(fx, c.Org, child));
    }

    // ============================================================================ WOM-61-AC3 close lists open orders

    [Fact] // WOM-61-AC3 / spec 6.1 PJ6, 7.4, 5.1, 9: a Supervisor closes a project with two open orders: the answer lists both, the project is Closed with open_orders_at_close 2, no order row or trail changes, projects.project.closed is audited once
    public async Task WOM61_AC3_GivenOpenMembers_WhenSupervisorCloses_ThenWarningListsThemClosedAndNoOrderChanges()
    {
        var c = await CtxAsync(fx, "ac3-close");
        var sup = await UserAsync(fx, c, "SUP", "r8close");
        var p = await ProjectAsync(c);
        var a = await ApprovedAsync(c);
        var b = await OrderInAsync(fx, c, "on_hold");
        await LinkOkAsync(c.Admin, p, a, b);
        var rows = new Dictionary<Guid, string> { [a] = await OrderTextAsync(fx, c.Org, a), [b] = await OrderTextAsync(fx, c.Org, b) };
        var trails = new Dictionary<Guid, long> { [a] = await OrderTrailAsync(fx, c.Org, a), [b] = await OrderTrailAsync(fx, c.Org, b) };

        var text = await TransitionOkAsync(sup.Client, p, "closed");

        foreach (var wo in new[] { a, b })
        {
            Assert.True(text.Contains(wo.ToString(), StringComparison.OrdinalIgnoreCase) || text.Contains(await NumberAsync(c.Admin, wo), StringComparison.Ordinal),
                $"the close answer lists open order {wo}: {text}");
            Assert.Equal(rows[wo], await OrderTextAsync(fx, c.Org, wo));
            Assert.Equal(trails[wo], await OrderTrailAsync(fx, c.Org, wo));
            Assert.Equal(p, await ProjectOfAsync(fx, c.Org, wo)); // members stay linked
        }

        Assert.Equal("closed", State(await ViewAsync(c.Admin, p)));
        Assert.Equal("closed", await DbStateAsync(fx, c.Org, p));
        Assert.Equal(2, (int?)(await ProjectRowAsync(fx, c.Org, p))["open_orders_at_close"]);
        Assert.Equal(1L, await AuditAsync(fx, c.Org, Closed, p));
        Assert.Contains("2", await AuditTextAsync(fx, c.Org, Closed, p), StringComparison.Ordinal);
    }

    // ============================================================================ WOM-61-AC4 permission and site scope

    [Fact] // WOM-61-AC4 / spec 8: a Technician (no projects.*) calling create gets 403 and nothing is stored; control: the administrator's same body creates
    public async Task WOM61_AC4_GivenTechnician_WhenCreatingProject_Then403AndNothingStored()
    {
        var c = await CtxAsync(fx, "ac4-tec");
        var tec = await UserAsync(fx, c, "TEC", "r8tec", c.Site);
        var name = Unique("Technician attempt");
        var before = await ProjectCountAsync(fx, c.Org);

        await R1b.StatusAsync(await CreateAsync(tec.Client, Body(c, name: name)), HttpStatusCode.Forbidden, "technician create");
        await R1b.StatusAsync(await ListAsync(tec.Client), HttpStatusCode.Forbidden, "technician list");

        Assert.Equal(before, await ProjectCountAsync(fx, c.Org));
        await CreateOkAsync(c.Admin, Body(c, name: name)); // control
        Assert.Equal(before + 1, await ProjectCountAsync(fx, c.Org));
    }

    [Fact] // WOM-61-AC4 / spec 3.1, 10 scr-prj-list: a Planner limited to Site A gets 404 on a Site B-only project (detail, rollup, progress, edit, transition, link) and never sees it in the list; control: a Site A project answers 200 and is listed
    public async Task WOM61_AC4_GivenSiteAPlanner_WhenOpeningSiteBProject_Then404Everywhere_AndSiteAProjectVisible()
    {
        var c = await CtxAsync(fx, "ac4-site");
        var pln = await UserAsync(fx, c, "PLN", "r8sitea", c.Site);
        var siteB = await ProjectAsync(c, siteIds: [c.Site2]);
        var siteA = await ProjectAsync(c, siteIds: [c.Site]);
        var woB = await ApprovedAsync(c, site2: true);
        var rv = Rv(await ViewAsync(c.Admin, siteB));

        await R1b.StatusAsync(await GetAsync(pln.Client, siteB), HttpStatusCode.NotFound, "site B project");
        await R1b.StatusAsync(await RollupAsync(pln.Client, siteB), HttpStatusCode.NotFound, "site B rollup");
        await R1b.StatusAsync(await ProgressAsync(pln.Client, siteB), HttpStatusCode.NotFound, "site B progress");
        await R1b.StatusAsync(await PutAsync(pln.Client, siteB, Body(c, siteIds: [c.Site2]), rv), HttpStatusCode.NotFound, "site B edit");
        await R1b.StatusAsync(await TransitionAsync(pln.Client, siteB, "on_hold", rowVersion: rv), HttpStatusCode.NotFound, "site B transition");
        await R1b.StatusAsync(await LinkAsync(pln.Client, siteB, woB), HttpStatusCode.NotFound, "site B link");
        Assert.Null(await ProjectOfAsync(fx, c.Org, woB));
        Assert.Equal(rv, Rv(await ViewAsync(c.Admin, siteB)));

        var listed = (await ListOkAsync(pln.Client)).Select(v => R1b.Id(v)).ToList();
        Assert.DoesNotContain(siteB, listed);
        Assert.Contains(siteA, listed); // control
        await ViewAsync(pln.Client, siteA);
    }

    [Fact] // spec 10 scr-prj-detail negative / E2: a Site A planner on a two-site project adding a Site B order by id gets 404 and nothing changes; control: a Site A order links
    public async Task WOM61_GivenSiteAPlannerOnTwoSiteProject_WhenAddingSiteBOrder_Then404_AndSiteAOrderLinks()
    {
        var c = await CtxAsync(fx, "site-b-add");
        var pln = await UserAsync(fx, c, "PLN", "r8addb", c.Site);
        var p = await ProjectAsync(c, siteIds: [c.Site, c.Site2]);
        var woB = await ApprovedAsync(c, site2: true);
        var woA = await ApprovedAsync(c);

        await R1b.StatusAsync(await LinkAsync(pln.Client, p, woB), HttpStatusCode.NotFound, "add a site B order");
        Assert.Null(await ProjectOfAsync(fx, c.Org, woB));

        await LinkOkAsync(pln.Client, p, woA);
        Assert.Equal(p, await ProjectOfAsync(fx, c.Org, woA));
    }

    // ============================================================================ WOM-61-AC5 tenant isolation

    [Fact] // WOM-61-AC5 / spec 3.1, E1: an organization B administrator gets 404 on every route for an A project and never lists it; nothing changes on A; control: A's administrator reads it
    public async Task WOM61_AC5_GivenOrgBUser_WhenRequestingOrgAProject_Then404OnEveryRoute()
    {
        var a = await CtxAsync(fx, "ac5-a");
        var b = await CtxAsync(fx, "ac5-b");
        var p = await ProjectAsync(a);
        var wo = await ApprovedAsync(a);
        await LinkOkAsync(a.Admin, p, wo);
        var woB = await ApprovedAsync(b);
        var rv = Rv(await ViewAsync(a.Admin, p));

        await R1b.StatusAsync(await GetAsync(b.Admin, p), HttpStatusCode.NotFound, "B GET");
        await R1b.StatusAsync(await PutAsync(b.Admin, p, Body(b), rv), HttpStatusCode.NotFound, "B PUT");
        await R1b.StatusAsync(await TransitionAsync(b.Admin, p, "closed", rowVersion: rv), HttpStatusCode.NotFound, "B transition");
        await R1b.StatusAsync(await LinkAsync(b.Admin, p, woB), HttpStatusCode.NotFound, "B link");
        await R1b.StatusAsync(await UnlinkAsync(b.Admin, p, "QA", wo), HttpStatusCode.NotFound, "B unlink");
        await R1b.StatusAsync(await RollupAsync(b.Admin, p), HttpStatusCode.NotFound, "B rollup");
        await R1b.StatusAsync(await ProgressAsync(b.Admin, p), HttpStatusCode.NotFound, "B progress");
        Assert.DoesNotContain(p, (await ListOkAsync(b.Admin)).Select(v => R1b.Id(v)));

        var view = await ViewAsync(a.Admin, p); // control
        Assert.Equal(rv, Rv(view));
        Assert.Equal("active", State(view));
        Assert.Equal(p, await ProjectOfAsync(fx, a.Org, wo));
        Assert.Null(await ProjectOfAsync(fx, b.Org, woB));
    }

    // ============================================================================ create, idempotency, validation (spec 5.1, 10 scr-prj-form, E15, E16)

    [Fact] // spec 10 scr-prj-form / 6.1 PJ1: name, owner and one site create a Draft with a PRJ- code and one projects.project.created row; the same create sent twice (same client id) leaves one project and one audit row
    public async Task WOM61_GivenValidBody_WhenCreatedTwiceWithSameId_ThenOneDraftWithPrjCodeAndOneAudit()
    {
        var c = await CtxAsync(fx, "create");
        var id = Guid.CreateVersion7();
        var name = Unique("Cooling tower overhaul");
        var body = Body(c, name: name, id: id, plannedStart: Today().AddDays(7), plannedEnd: Today().AddDays(21), plannedBudgetCost: 12000m, plannedHours: 80m,
            budgetRef: "CAPEX-2026-07");

        var first = await CreateOkAsync(c.Admin, body);
        var second = await CreateAsync(c.Admin, body);

        Assert.True(second.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"retried create: {(int)second.StatusCode} {await second.Content.ReadAsStringAsync()}");
        Assert.Equal(id, R1b.Id(first));
        Assert.Equal("draft", State(first));
        Assert.Matches(@"^PRJ-\d{4,}$", (string?)first["code"] ?? string.Empty);
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.project WHERE name = @n", ("n", name)));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, Created, id));
        var row = await ProjectRowAsync(fx, c.Org, id);
        Assert.Equal(AdminId(c).ToString(), (string?)row["owner_user_id"]);
        Assert.Contains(c.Site.ToString(), row["site_ids"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(c.Org.ToString(), (string?)row["org_id"]);
    }

    public static TheoryData<string, string> Invalid => new()
    {
        { "missing name", "name" },
        { "whitespace name", "name" },
        { "name of 2", "name" },
        { "name of 121", "name" },
        { "description of 2001", "description" },
        { "no site", "siteIds" },
        { "null sites", "siteIds" },
        { "no owner", "ownerUserId" },
        { "end before start", "plannedEnd" },
        { "negative budget", "plannedBudgetCost" },
        { "budget ref of 61", "budgetRef" },
    };

    [Theory] // spec 5.1 / checklist floor (null, whitespace, max+1, empty list, date order, negative): each invalid create answers 422 with a field error and nothing is stored
    [MemberData(nameof(Invalid))]
    public async Task WOM61_GivenInvalidBody_WhenCreated_Then422FieldErrorAndNothingStored(string @case, string field)
    {
        var c = await CtxAsync(fx, "invalid");
        var before = await ProjectCountAsync(fx, c.Org);
        var body = Body(c);
        switch (@case)
        {
            case "missing name": body["name"] = null; break;
            case "whitespace name": body["name"] = "   "; break;
            case "name of 2": body["name"] = "AB"; break;
            case "name of 121": body["name"] = new string('n', 121); break;
            case "description of 2001": body["description"] = new string('d', 2001); break;
            case "no site": body["siteIds"] = Array.Empty<Guid>(); break;
            case "null sites": body["siteIds"] = null; break;
            case "no owner": body["ownerUserId"] = null; break;
            case "end before start": body["plannedStart"] = R1b.Day(Today().AddDays(10)); body["plannedEnd"] = R1b.Day(Today().AddDays(9)); break;
            case "negative budget": body["plannedBudgetCost"] = -1m; break;
            case "budget ref of 61": body["budgetRef"] = new string('b', 61); break;
        }

        await R1b.FieldErrorAsync(await CreateAsync(c.Admin, body), @case, field);
        Assert.Equal(before, await ProjectCountAsync(fx, c.Org));
    }

    [Fact] // checklist floor: a malformed payload (wrong types) answers 400 (422 accepted) and nothing is stored; an unauthenticated call answers 401 on every route
    public async Task WOM61_GivenMalformedOrAnonymous_WhenCalled_Then400Or401()
    {
        var c = await CtxAsync(fx, "malformed");
        var before = await ProjectCountAsync(fx, c.Org);
        var res = await c.Admin.PostAsync(Projects, new { name = 42, siteIds = "everywhere", ownerUserId = "nobody", plannedStart = "soon" });
        Assert.True(res.StatusCode is HttpStatusCode.BadRequest or (HttpStatusCode)422, $"malformed: {(int)res.StatusCode}");
        Assert.Equal(before, await ProjectCountAsync(fx, c.Org));

        var p = await ProjectAsync(c);
        var anon = new ApiClient(fx.Api);
        foreach (var path in new[] { Projects, $"{Projects}/{p}", $"{Projects}/{p}/rollup", $"{Projects}/{p}/progress" })
            await R1b.StatusAsync(await anon.GetAsync(path), HttpStatusCode.Unauthorized, $"anonymous GET {path}");
        await R1b.StatusAsync(await CreateAsync(anon, Body(c)), HttpStatusCode.Unauthorized, "anonymous create");
        await R1b.StatusAsync(await TransitionAsync(anon, p, "closed", rowVersion: 1), HttpStatusCode.Unauthorized, "anonymous transition");
        await R1b.StatusAsync(await LinkAsync(anon, p, Guid.CreateVersion7()), HttpStatusCode.Unauthorized, "anonymous link");
        Assert.Equal(before + 1, await ProjectCountAsync(fx, c.Org));
    }

    [Fact] // E16: a second non-cancelled project with the same name (case-insensitive) is refused (409 or 422) and not stored
    public async Task WOM61_GivenExistingName_WhenCreatedAgainInOtherCase_ThenRefused()
    {
        var c = await CtxAsync(fx, "dup-name");
        var name = Unique("Pump house refit");
        await CreateOkAsync(c.Admin, Body(c, name: name));

        var res = await CreateAsync(c.Admin, Body(c, name: name.ToUpperInvariant()));

        Assert.True(res.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422, $"duplicate name: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.project WHERE lower(name) = lower(@n)", ("n", name)));
    }

    // ============================================================================ edit (spec 6.1 PJ2, E14)

    [Fact] // spec 6.1 PJ2 / E14: an edit with the current rowVersion renames and writes projects.project.edited with before and after; a stale rowVersion answers 412 and nothing changes
    public async Task WOM61_GivenEdit_WhenCurrentThenStaleRowVersion_ThenEditedAuditedThen412()
    {
        var c = await CtxAsync(fx, "edit");
        var p = await ProjectAsync(c, activate: false);
        var stale = Rv(await ViewAsync(c.Admin, p));
        var renamed = Unique("Renamed shutdown");

        await R1b.OkAsync(await PutAsync(c.Admin, p, Body(c, name: renamed), stale), "edit");
        var audit = await AuditTextAsync(fx, c.Org, Edited, p);

        Assert.Equal(1L, await AuditAsync(fx, c.Org, Edited, p));
        Assert.Contains(renamed, audit, StringComparison.Ordinal);
        await R1b.StatusAsync(await PutAsync(c.Admin, p, Body(c, name: Unique("Lost update")), stale), HttpStatusCode.PreconditionFailed, "stale edit");
        Assert.Equal(renamed, (string?)(await ViewAsync(c.Admin, p))["name"]);
        Assert.Equal(1L, await AuditAsync(fx, c.Org, Edited, p));
    }

    [Fact] // spec 6.1 PJ2 / E17: removing a site while a member order sits there is refused (409 or 422) and the sites stay
    public async Task WOM61_GivenMemberAtSite_WhenSiteRemoved_ThenRefused()
    {
        var c = await CtxAsync(fx, "site-removal");
        var p = await ProjectAsync(c, siteIds: [c.Site, c.Site2]);
        var woB = await ApprovedAsync(c, site2: true);
        await LinkOkAsync(c.Admin, p, woB);
        var view = await ViewAsync(c.Admin, p);

        var res = await PutAsync(c.Admin, p, Body(c, name: (string?)view["name"], siteIds: [c.Site]), Rv(view));

        Assert.True(res.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422, $"site removal with members: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Contains(c.Site2.ToString(), (await ProjectRowAsync(fx, c.Org, p))["site_ids"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ state table (spec 6.1, WOM-61 state table)

    [Fact] // spec 6.1 PJ3, PJ4, PJ5, PJ7: activate (activated), hold needs a reason (422 without; held with), resume (activated again), cancel needs a reason (422 without; cancelled with); every step audited once
    public async Task WOM61_GivenDraft_WhenWalkingTheStateTable_ThenEachTransitionAuditedAndReasonsRequired()
    {
        var c = await CtxAsync(fx, "states");
        var sup = await UserAsync(fx, c, "SUP", "r8states");
        var p = await ProjectAsync(c, activate: false, as_: sup.Client);

        await TransitionOkAsync(sup.Client, p, "active");
        Assert.Equal("active", await DbStateAsync(fx, c.Org, p));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, Activated, p));

        await R1b.FieldErrorAsync(await TransitionAsync(sup.Client, p, "on_hold", reason: null), "hold without a reason", "reason", "holdReason");
        await R1b.FieldErrorAsync(await TransitionAsync(sup.Client, p, "on_hold", reason: "   "), "hold with a blank reason", "reason", "holdReason");
        Assert.Equal("active", await DbStateAsync(fx, c.Org, p));
        await TransitionOkAsync(sup.Client, p, "on_hold", "Waiting for the vendor (synthetic)");
        Assert.Equal("on_hold", await DbStateAsync(fx, c.Org, p));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, Held, p));

        await TransitionOkAsync(sup.Client, p, "active");
        Assert.Equal(2L, await AuditAsync(fx, c.Org, Activated, p));

        await R1b.FieldErrorAsync(await TransitionAsync(sup.Client, p, "cancelled", reason: null), "cancel without a reason", "reason", "cancelReason");
        Assert.Equal("active", await DbStateAsync(fx, c.Org, p));
        await TransitionOkAsync(sup.Client, p, "cancelled", "Shutdown moved to next year (synthetic)");
        Assert.Equal("cancelled", await DbStateAsync(fx, c.Org, p));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, Cancelled, p));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, Created, p));
    }

    public static TheoryData<string, string> Refused => new()
    {
        { "draft", "closed" }, // spec 6.1: Draft to Closed is not permitted (cancel it)
        { "draft", "on_hold" },
        { "closed", "active" }, // Closed is terminal (R-J4)
        { "closed", "on_hold" },
        { "cancelled", "active" },
        { "cancelled", "closed" },
    };

    [Theory] // spec 6.1 "Not permitted" / J4: transitions outside the table answer 409 (422 accepted), the state stays and no audit row is written for the refused step
    [MemberData(nameof(Refused))]
    public async Task WOM61_GivenState_WhenTransitionOutsideTable_ThenRefusedAndStateKept(string from, string to)
    {
        var c = await CtxAsync(fx, "refused");
        var p = await ProjectAsync(c, activate: from != "draft");
        if (from == "closed") await TransitionOkAsync(c.Admin, p, "closed");
        if (from == "cancelled") await TransitionOkAsync(c.Admin, p, "cancelled", "Superseded (synthetic)");
        var audits = await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @p", ("p", p));

        await RefusedAsync(await TransitionAsync(c.Admin, p, to, "QA refused step (synthetic)"), $"{from} to {to}", HttpStatusCode.Conflict, (HttpStatusCode)422);

        Assert.Equal(from, await DbStateAsync(fx, c.Org, p));
        Assert.Equal(audits, await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @p", ("p", p)));
    }

    [Fact] // spec 6.1 PJ2: Closed and Cancelled projects are read-only: an edit answers 409 (422 accepted) and the name stays
    public async Task WOM61_GivenClosedProject_WhenEdited_ThenRefused()
    {
        var c = await CtxAsync(fx, "closed-edit");
        var p = await ProjectAsync(c);
        await TransitionOkAsync(c.Admin, p, "closed");
        var view = await ViewAsync(c.Admin, p);

        await RefusedAsync(await PutAsync(c.Admin, p, Body(c, name: Unique("After close")), Rv(view)), "edit a Closed project", HttpStatusCode.Conflict, (HttpStatusCode)422);

        Assert.Equal((string?)view["name"], (string?)(await ViewAsync(c.Admin, p))["name"]);
    }

    // ============================================================================ membership refusals (spec 6.1 MB1, 13 E5-E7)

    [Fact] // spec 13 E5: an order already in another project is refused (409 per spec, 422 accepted) and stays in its project (one project per order)
    public async Task WOM61_GivenOrderInOtherProject_WhenLinked_ThenRefusedAndStays()
    {
        var c = await CtxAsync(fx, "other-project");
        var p1 = await ProjectAsync(c);
        var p2 = await ProjectAsync(c);
        var wo = await ApprovedAsync(c);
        await LinkOkAsync(c.Admin, p1, wo);

        await RefusedAsync(await LinkAsync(c.Admin, p2, wo), "order in another project", HttpStatusCode.Conflict, (HttpStatusCode)422);

        Assert.Equal(p1, await ProjectOfAsync(fx, c.Org, wo));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, MemberAdded, p2));
    }

    [Fact] // spec 13 E6: an order at a site that is not in the project's sites is refused (409 or 422); nothing changes
    public async Task WOM61_GivenOrderOutsideProjectSites_WhenLinked_ThenRefused()
    {
        var c = await CtxAsync(fx, "outside-sites");
        var p = await ProjectAsync(c, siteIds: [c.Site]);
        var woB = await ApprovedAsync(c, site2: true);

        await RefusedAsync(await LinkAsync(c.Admin, p, woB), "order outside the project sites", HttpStatusCode.Conflict, (HttpStatusCode)422);

        Assert.Null(await ProjectOfAsync(fx, c.Org, woB));
    }

    [Fact] // spec 5.2, 13 E7: a Closed or Cancelled order cannot be linked (409 or 422; the freeze trigger seals Closed); nothing changes
    public async Task WOM61_GivenClosedOrCancelledOrder_WhenLinked_ThenRefused()
    {
        var c = await CtxAsync(fx, "sealed-order");
        var p = await ProjectAsync(c);
        var closed = await OrderInAsync(fx, c, "completed");
        await CloseOrderInDbAsync(fx, c, closed);
        var cancelled = await OrderInAsync(fx, c, "cancelled");

        await RefusedAsync(await LinkAsync(c.Admin, p, closed), "link a Closed order", HttpStatusCode.Conflict, (HttpStatusCode)422);
        await RefusedAsync(await LinkAsync(c.Admin, p, cancelled), "link a Cancelled order", HttpStatusCode.Conflict, (HttpStatusCode)422);

        Assert.Null(await ProjectOfAsync(fx, c.Org, closed));
        Assert.Null(await ProjectOfAsync(fx, c.Org, cancelled));
    }

    [Fact] // spec 6.1 PJ4, E11: new members are blocked while On hold and after cancel (409 or 422); existing members stay linked
    public async Task WOM61_GivenOnHoldOrCancelledProject_WhenLinking_ThenRefusedAndExistingMembersStay()
    {
        var c = await CtxAsync(fx, "blocked-links");
        var p = await ProjectAsync(c);
        var member = await ApprovedAsync(c);
        await LinkOkAsync(c.Admin, p, member);
        await TransitionOkAsync(c.Admin, p, "on_hold", "Waiting for permits (synthetic)");
        var wo = await ApprovedAsync(c);

        await RefusedAsync(await LinkAsync(c.Admin, p, wo), "link while On hold", HttpStatusCode.Conflict, (HttpStatusCode)422);
        await TransitionOkAsync(c.Admin, p, "cancelled", "Scope dropped (synthetic)");
        await RefusedAsync(await LinkAsync(c.Admin, p, wo), "link after cancel", HttpStatusCode.Conflict, (HttpStatusCode)422);

        Assert.Null(await ProjectOfAsync(fx, c.Org, wo));
        Assert.Equal(p, await ProjectOfAsync(fx, c.Org, member));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, MemberAdded, p));
    }

    [Fact] // spec 6.1 MB1 / 8: linking needs projects.edit: an Auditor (projects.view only) gets 403 and nothing changes; the Auditor can read the project
    public async Task WOM61_GivenAuditor_WhenLinking_Then403ButCanRead()
    {
        var c = await CtxAsync(fx, "auditor");
        var aud = await UserAsync(fx, c, "AUD", "r8aud");
        var p = await ProjectAsync(c);
        var wo = await ApprovedAsync(c);

        await R1b.StatusAsync(await LinkAsync(aud.Client, p, wo), HttpStatusCode.Forbidden, "auditor link");
        await R1b.StatusAsync(await CreateAsync(aud.Client, Body(c)), HttpStatusCode.Forbidden, "auditor create");

        Assert.Null(await ProjectOfAsync(fx, c.Org, wo));
        await ViewAsync(aud.Client, p);
    }

    [Fact] // performance floor (role file): the list answers within 3 s with 30 projects in the organization
    public async Task WOM61_GivenThirtyProjects_WhenListed_ThenWithinThreshold()
    {
        var c = await CtxAsync(fx, "volume");
        for (var i = 0; i < 30; i++) await CreateOkAsync(c.Admin, Body(c, name: Unique($"Volume project {i:00}")));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var items = await ListOkAsync(c.Admin);
        sw.Stop();

        Assert.True(items.Length >= 20, $"the list answers the projects ({items.Length}); Ids: {Ids(items.Take(3).Select(v => R1b.Id(v)))}");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"list took {sw.Elapsed}");
    }
}
