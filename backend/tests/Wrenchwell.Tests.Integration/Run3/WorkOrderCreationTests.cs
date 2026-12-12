using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2b work order creation sources (WOM-01 AC2-AC5; AC1 "from an approved request" lands with conversion in R3; contract F37;
/// WorkOrders spec 7.1). One NET-NEW WorkOrderCreation routine serves POST /work-orders (source manual) now; the source is
/// immutable (database trigger) and every path obeys the approval guard on the transition.
/// WOM-01-AC4 fixture: "an order with source pm (test fixture)": no API creates a PM order in this release (spec 7.4), so the test
/// copies a manual order row as the application role with source pm and generated true (jsonb_populate_record over the row,
/// new id, number and QR code). Stated here because it is persisted setup; Database Engineer may replace it with a shared helper.
/// </summary>
public sealed class WorkOrderCreationTests(TestDatabase fx)
{
    /// <summary>Copies an order as a PM-generated draft (source pm, generated true) and returns the new id.</summary>
    private static async Task<Guid> PmCopyAsync(TestDatabase db, Ctx x, Guid source)
    {
        var id = Guid.CreateVersion7();
        var number = "WO-PM" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var qr = Guid.NewGuid().ToString("N")[..12];
        await db.AsAppAsync(x.Org, c => Sql.ExecAsync(c, """
            INSERT INTO app.work_order
            SELECT (jsonb_populate_record(NULL::app.work_order, to_jsonb(w) || jsonb_build_object(
                'id', @id::text, 'number', @n::text, 'qr_code', @q::text, 'source', 'pm', 'generated', true, 'status', 'draft', 'row_version', 1))).*
            FROM app.work_order w WHERE w.id = @s
            """, ("id", id), ("n", number), ("q", qr), ("s", source)), commit: true);
        return id;
    }

    // ============================================================================ AC2

    [Fact] // WOM-01-AC2: a Planner saves a blank order with title, type and asset -> Draft, source manual, creator recorded, created audited with the source
    public async Task WOM01_AC2_GivenPlanner_WhenCreatingFromScratch_ThenDraftManualCreatorAndAudited()
    {
        var x = await SetupAsync(fx, "r2b-woc-ac2");
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "wocpln");
        var view = await CreateOkAsync(planner.Client, NewWo(x, title: "Grease conveyor bearings", type: x.TypeCorrective, assets: [x.PlainAsset]));
        var id = Id(view);

        Assert.Equal("draft", (string?)view["status"]);
        Assert.Equal("manual", (string?)view["source"]);
        Assert.Equal(planner.Id, Guid.Parse((string)view["createdBy"]!));
        Assert.Equal("manual", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT source FROM app.work_order WHERE id = @w", ("w", id))));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.created", id));
        Assert.Contains("manual", await fx.AuditTextAsync(x.Org, "workorders.workorder.created", id), StringComparison.Ordinal);
    }

    [Fact] // F37: the client cannot choose the source: a create body carrying source "pm" (or "request") is stored as manual, generated false
    public async Task WOM01_GivenSourceInCreateBody_WhenCreated_ThenManualRegardless()
    {
        var x = await SetupAsync(fx, "r2b-woc-src");
        foreach (var claimed in new[] { "pm", "request", "template" })
        {
            var body = NewWo(x);
            body["source"] = claimed;
            body["generated"] = true;
            var res = await CreateAsync(x.Admin, body);
            if (res.StatusCode == HttpStatusCode.Created)
            {
                var view = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
                Assert.Equal("manual", (string?)view["source"]);
                Assert.False((bool)view["generated"]!);
            }
            else
            {
                Assert.True((int)res.StatusCode == 422, $"source {claimed}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            }
        }

        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE source <> 'manual'"));
    }

    // ============================================================================ AC3

    [Theory] // WOM-01-AC3: a Requester and an Operator (no work_orders.create) calling create get 403 and nothing is stored
    [InlineData("REQ")]
    [InlineData("OPR")]
    [InlineData("AUD")]
    public async Task WOM01_AC3_GivenRoleWithoutCreate_WhenCreating_Then403AndNothingStored(string role)
    {
        var x = await SetupAsync(fx, "r2b-woc-ac3");
        var u = await fx.WoUserAsync(x.O, Roles(role), "woc" + role.ToLowerInvariant());
        var before = await fx.OrdersAsync(x.Org);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAsync(u.Client, NewWo(x))).StatusCode);
        Assert.Equal(before, await fx.OrdersAsync(x.Org));
    }

    [Fact] // WOM-01-AC3 (create half; the conversion half is R3): the same client id sent twice gives one order (MOB-08 replay through the creation routine)
    public async Task WOM01_AC3_GivenSameClientId_WhenCreatedTwice_ThenOneOrder()
    {
        var x = await SetupAsync(fx, "r2b-woc-idem");
        var clientId = Guid.CreateVersion7();
        var body = NewWo(x, id: clientId, title: "Replay through the routine");
        using (ApiClient.FlowScope(ApiClient.Op(clientId.ToString(), "X-Client-Operation-Id"))) // FX13b-7: never the shared Headers
        {
            var first = await CreateOkAsync(x.Admin, body);
            var again = await CreateAsync(x.Admin, body);
            Assert.True(again.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"replay: {(int)again.StatusCode}");
            Assert.Equal(clientId, Id(first));
            Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @i", ("i", clientId)));
            Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.created", clientId));
        }
    }

    // ============================================================================ AC4

    [Fact] // WOM-01-AC4: a PM-sourced order (fixture) of a type needing approval: an edit keeps source pm; In progress is refused until approved (start 409, approve 409 approval_required); submit is the way in
    public async Task WOM01_AC4_GivenPmOrderNeedingApproval_WhenEditedAndMovedToInProgress_ThenSourceKeptAndRefused()
    {
        var x = await SetupAsync(fx, "r2b-woc-ac4");
        await SetTypeAsync(x.Admin, x.TypeCorrective, approvalRequired: true);
        var template = Id(await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeCorrective)));
        var pm = await PmCopyAsync(fx, x, template);

        var view = await ViewAsync(x.Admin, pm);
        Assert.Equal("pm", (string?)view["source"]);
        Assert.True((bool)view["generated"]!);

        // edit (title) and an attempt to change the source through PATCH: the source stays pm
        var patched = await OkAsync(await PatchAsync(x.Admin, pm, new { rowVersion = Rv(view), title = "Quarterly lubrication (edited)" }), "PATCH title");
        Assert.Equal("pm", (string?)patched["source"]);
        var sourcePatch = await PatchAsync(x.Admin, pm, new { rowVersion = Rv(patched), source = "manual" });
        Assert.True((int)sourcePatch.StatusCode is 200 or 422, $"PATCH source: {(int)sourcePatch.StatusCode}");
        Assert.Equal("pm", (string?)(await ViewAsync(x.Admin, pm))["source"]);

        // In progress is refused while unapproved
        var current = await ViewAsync(x.Admin, pm);
        var start = await MoveAsync(x.Admin, pm, Transition("start", Rv(current)));
        Assert.True((int)start.StatusCode is 409 or 403, $"start an unapproved PM order: {(int)start.StatusCode} {await start.Content.ReadAsStringAsync()}");
        await RefusedAsync(await MoveAsync(x.Admin, pm, Transition("approve", Rv(current))), HttpStatusCode.Conflict, "approval_required", "approve without submit");
        Assert.Equal("draft", await fx.DbStatusAsync(x.Org, pm));
        Assert.DoesNotContain("start", Allowed(await ViewAsync(x.Admin, pm)));

        var submitted = await StepAsync(x.Admin, pm, "submit");
        Assert.Equal("pending_approval", (string?)submitted["status"]);
        var again = await MoveAsync(x.Admin, pm, Transition("start", Rv(submitted)));
        Assert.True((int)again.StatusCode is 409 or 403, $"start a pending PM order: {(int)again.StatusCode}");
        Assert.Equal("pm", (string?)(await ViewAsync(x.Admin, pm))["source"]);
    }

    [Fact] // F37 (database): the source column is immutable for the application role (tg_immutable_keys or a trigger), for a manual and a PM order
    public async Task WOM01_AC4_GivenStoredOrder_WhenSourceUpdatedInDatabase_ThenRejected()
    {
        var x = await SetupAsync(fx, "r2b-woc-imm");
        var manual = Id(await CreateOkAsync(x.Admin, NewWo(x)));
        var pm = await PmCopyAsync(fx, x, manual);
        foreach (var (id, to) in new[] { (manual, "pm"), (pm, "manual") })
        {
            var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.work_order SET source = @s, row_version = row_version + 1 WHERE id = @w", ("s", to), ("w", id)));
            Assert.NotNull(ex);
        }

        Assert.Equal("manual", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT source FROM app.work_order WHERE id = @w", ("w", manual))));
        Assert.Equal("pm", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT source FROM app.work_order WHERE id = @w", ("w", pm))));
    }

    // ============================================================================ AC5

    [Fact] // WOM-01-AC5 (server half): an organization B user opening or editing the new order id gets 404, identical to an unknown id
    public async Task WOM01_AC5_GivenOrganizationB_WhenOpeningNewOrder_Then404()
    {
        var x = await SetupAsync(fx, "r2b-woc-iso");
        var b = await SetupAsync(fx, "r2b-woc-iso-b");
        var view = await CreateOkAsync(x.Admin, NewWo(x));
        var id = Id(view);
        var res = await GetAsync(b.Admin, id);
        var unknown = await GetAsync(b.Admin, Guid.CreateVersion7());
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(await RqQa.NeutralBodyAsync(unknown), await RqQa.NeutralBodyAsync(res));
        Assert.Equal(HttpStatusCode.NotFound, (await PatchAsync(b.Admin, id, new { rowVersion = Rv(view), title = "Taken over" })).StatusCode);
        Assert.Equal((string?)view["title"], (string?)(await ViewAsync(x.Admin, id))["title"]);
    }
}
